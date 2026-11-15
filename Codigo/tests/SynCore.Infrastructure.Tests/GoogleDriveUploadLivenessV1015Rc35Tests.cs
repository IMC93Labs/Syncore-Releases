using System.Net;
using System.Net.Http.Headers;
using System.Text;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class GoogleDriveUploadLivenessV1015Rc35Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"GSH-RC35-Drive",Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Repeated308WithoutConfirmedProgressTerminatesAsRecoverableError()
    {
        var handler=new ResumableHandler(UploadScenario.NoProgress);var (api,center,file)=Create(handler,350_000);
        var task=api.UploadAsync(Request(file));
        var error=await Assert.ThrowsAnyAsync<HttpRequestException>(()=>task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Contains("progreso",error.Message,StringComparison.OrdinalIgnoreCase);Assert.Equal(2,handler.SessionsStarted);Assert.Equal(6,handler.ChunkRequests);Assert.DoesNotContain(center.Current.Operations,value=>value.Stage==TransferStage.Uploading);
    }

    [Fact]
    public async Task InterruptedUploadResumesFromDriveConfirmedRangeAndCompletes()
    {
        var handler=new ResumableHandler(UploadScenario.Interrupted);var (api,center,file)=Create(handler,350_000);var request=Request(file);
        await Assert.ThrowsAnyAsync<HttpRequestException>(()=>api.UploadAsync(request));
        handler.AllowRecovery=true;
        var item=await api.UploadAsync(request).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("remote-file",item.Id);Assert.True(handler.StatusQueries>=1);Assert.Contains(262_144,handler.ChunkStarts);Assert.Equal("Todo sincronizado",center.Current.GlobalStatus);
    }

    [Fact]
    public async Task ExpiredResumableSessionIsRecreatedOnceAndCompletes()
    {
        var handler=new ResumableHandler(UploadScenario.ExpiredSession);var (api,center,file)=Create(handler,128_000);
        var item=await api.UploadAsync(Request(file)).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("remote-file",item.Id);Assert.Equal(2,handler.SessionsStarted);Assert.Equal("Todo sincronizado",center.Current.GlobalStatus);
    }

    [Fact]
    public async Task PackageBelowTenMiBUsesOneResumablePutWithoutLosingResumeSemantics()
    {
        const int packageBytes=8_846_750;var handler=new ResumableHandler(UploadScenario.Complete);var (api,center,file)=Create(handler,packageBytes);
        var item=await api.UploadAsync(Request(file)).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("remote-file",item.Id);Assert.Equal(1,handler.SessionsStarted);Assert.Equal(1,handler.ChunkRequests);Assert.Equal([packageBytes],handler.ChunkLengths);Assert.Equal("Todo sincronizado",center.Current.GlobalStatus);
    }

    private (GoogleDriveApiClient Api,TransferCenterService Center,string File) Create(HttpMessageHandler handler,int bytes)
    {
        Directory.CreateDirectory(root);var paths=new AppPaths(false,explicitDataRoot:root);paths.EnsureDirectories();var baseUri=new Uri("http://127.0.0.1:43871/");var endpoints=GoogleApiEndpoints.ForTest(baseUri,paths);var oauth=new GoogleOAuthService(new HttpClient(handler),new NoCallbackBrowser(),endpoints);var tokens=new GoogleAccessTokenProvider(new MemoryCredentialStore(),oauth);tokens.SetTransient("synthetic-token",DateTimeOffset.UtcNow.AddHours(1));var center=new TransferCenterService();var file=Path.Combine(root,"synthetic-save.bin");File.WriteAllBytes(file,Enumerable.Range(0,bytes).Select(index=>(byte)(index%251)).ToArray());return(new(new HttpClient(handler),tokens,endpoints,new GoogleUploadSessionStore(paths),center),center,file);
    }
    private static GoogleDriveUploadRequest Request(string file)=>new(Guid.NewGuid(),"synthetic-parent","save-package.bin",file,"application/octet-stream",new Dictionary<string,string>{{"gshType","synthetic-save"},{"gshGame",Guid.NewGuid().ToString("N")}});
    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}

    private enum UploadScenario { Complete,NoProgress,Interrupted,ExpiredSession }
    private sealed class ResumableHandler(UploadScenario scenario):HttpMessageHandler
    {
        private int sessions,chunkRequests,statusQueries;public bool AllowRecovery { get; set; }public int SessionsStarted=>sessions;public int ChunkRequests=>chunkRequests;public int StatusQueries=>statusQueries;public List<long> ChunkStarts { get; }=[];public List<int> ChunkLengths { get; }=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            if(request.Method==HttpMethod.Post)
            {
                var session=Interlocked.Increment(ref sessions);var response=new HttpResponseMessage(HttpStatusCode.OK);response.Headers.Location=new Uri($"http://127.0.0.1:43871/session/{session}");return Task.FromResult(response);
            }
            var range=request.Content?.Headers.ContentRange;if(range?.From is null){Interlocked.Increment(ref statusQueries);return Task.FromResult(ResumeIncomplete(262_143));}
            Interlocked.Increment(ref chunkRequests);ChunkStarts.Add(range.From.Value);ChunkLengths.Add(checked((int)(range.To!.Value-range.From.Value+1)));
            if(scenario==UploadScenario.NoProgress)return Task.FromResult(ResumeIncomplete(null));
            if(scenario==UploadScenario.ExpiredSession&&sessions==1)return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound){Content=new StringContent("{\"error\":{\"message\":\"expired\"}}",Encoding.UTF8,"application/json")});
            if(scenario==UploadScenario.Interrupted&&!AllowRecovery)
            {
                if(range.From==0)return Task.FromResult(ResumeIncomplete(262_143));
                throw new HttpRequestException("synthetic interruption");
            }
            return Task.FromResult(Completed(range.Length??350_000));
        }
        private static HttpResponseMessage ResumeIncomplete(long? lastByte){var response=new HttpResponseMessage((HttpStatusCode)308);if(lastByte.HasValue)response.Headers.TryAddWithoutValidation("Range",$"bytes=0-{lastByte.Value}");return response;}
        private static HttpResponseMessage Completed(long size)=>new(HttpStatusCode.OK){Content=new StringContent($"{{\"id\":\"remote-file\",\"name\":\"save-package.bin\",\"mimeType\":\"application/octet-stream\",\"parents\":[\"synthetic-parent\"],\"appProperties\":{{}},\"trashed\":false,\"size\":{size},\"version\":1}}",Encoding.UTF8,"application/json")};
    }
}
