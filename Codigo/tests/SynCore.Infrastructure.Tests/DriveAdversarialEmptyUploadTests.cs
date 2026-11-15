using System.Net;
using System.Net.Http.Headers;
using System.Text;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DriveAdversarialEmptyUploadTests
{
    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    public async Task EmptyUploadProbesAmbiguousReplyAndResendsOnlyWhenIncomplete(bool disconnect,bool accepted)
    {
        using var fixture=new Fixture(disconnect,accepted);
        Assert.Equal("empty-remote",(await fixture.Api.UploadAsync(fixture.Request).WaitAsync(TimeSpan.FromSeconds(5))).Id);
        Assert.Equal(1,fixture.Sessions);Assert.Equal(1,fixture.Probes);Assert.Equal(accepted?1:2,fixture.EmptyPuts);
        Assert.False(fixture.Center.Current.HasError);
    }

    [Fact]
    public async Task EmptyUploadWithoutFailureNeedsOneContentPutAndNoProbe()
    {
        using var fixture=new Fixture(false,true){LoseReply=false};
        Assert.Equal("empty-remote",(await fixture.Api.UploadAsync(fixture.Request)).Id);
        Assert.Equal(1,fixture.Sessions);Assert.Equal(0,fixture.Probes);Assert.Equal(1,fixture.EmptyPuts);Assert.False(fixture.Center.Current.HasError);
    }

    [Fact]
    public async Task RepeatedIncompleteEmptyUploadStopsAsRecoverableErrorWithinTwoSessions()
    {
        using var fixture=new Fixture(false,false){LoseReply=false,AlwaysIncomplete=true};
        await Assert.ThrowsAnyAsync<HttpRequestException>(()=>fixture.Api.UploadAsync(fixture.Request).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(2,fixture.Sessions);Assert.Equal(6,fixture.EmptyPuts);
        Assert.Contains(fixture.Center.Current.Operations,item=>item.Stage==TransferStage.OfflinePending);
    }

    private sealed class Fixture:IDisposable
    {
        private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-drive-empty-adversarial-"+Guid.NewGuid().ToString("N"));private readonly HttpClient http;private readonly bool disconnect,accepted;private bool replyLost;
        public bool LoseReply{get;init;}=true;public bool AlwaysIncomplete{get;init;}public int Sessions{get;private set;}public int Probes{get;private set;}public int EmptyPuts{get;private set;}
        public GoogleDriveApiClient Api{get;}public GoogleDriveUploadRequest Request{get;}public TransferCenterService Center{get;}=new();
        public Fixture(bool disconnect,bool accepted)
        {
            this.disconnect=disconnect;this.accepted=accepted;Directory.CreateDirectory(root);var paths=new AppPaths(false,explicitDataRoot:root);paths.EnsureDirectories();
            var file=Path.Combine(root,"empty.bin");File.WriteAllBytes(file,[]);Request=new(Guid.NewGuid(),"parent","empty.bin",file,"application/octet-stream",new Dictionary<string,string>());
            http=new(new Handler(RespondAsync));var endpoints=GoogleApiEndpoints.ForTest(new Uri("http://127.0.0.1:43871/"),paths);
            var tokens=new GoogleAccessTokenProvider(new MemoryCredentialStore(),new GoogleOAuthService(http,new NoCallbackBrowser(),endpoints));tokens.SetTransient("synthetic-token",DateTimeOffset.UtcNow.AddHours(1));Api=new(http,tokens,endpoints,new GoogleUploadSessionStore(paths),Center);
        }
        private async Task<HttpResponseMessage> RespondAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Assert.True(request.RequestUri!.IsLoopback);
            if(request.Method==HttpMethod.Post){Sessions++;var response=new HttpResponseMessage(HttpStatusCode.OK);response.Headers.Location=new Uri("http://127.0.0.1:43871/session/empty");return response;}
            Assert.Equal(HttpMethod.Put,request.Method);Assert.Empty(await request.Content!.ReadAsByteArrayAsync(ct));Assert.Equal(0,request.Content.Headers.ContentRange!.Length);Assert.Null(request.Content.Headers.ContentRange.From);
            if(request.Content.Headers.ContentType is null){Probes++;return accepted?Completed():Incomplete();}
            EmptyPuts++;if(AlwaysIncomplete)return Incomplete();
            if(LoseReply&&!replyLost){replyLost=true;if(disconnect)throw new HttpRequestException("Empty PUT reply lost.");var response=new HttpResponseMessage(HttpStatusCode.ServiceUnavailable){Content=new StringContent("{}")};response.Headers.RetryAfter=new RetryConditionHeaderValue(TimeSpan.Zero);return response;}
            return Completed();
        }
        private static HttpResponseMessage Incomplete()=>new((HttpStatusCode)308){Content=new ByteArrayContent([])};
        private static HttpResponseMessage Completed()=>new(HttpStatusCode.OK){Content=new StringContent("{\"id\":\"empty-remote\",\"name\":\"empty.bin\",\"mimeType\":\"application/octet-stream\",\"parents\":[\"parent\"],\"appProperties\":{},\"size\":0}",Encoding.UTF8,"application/json")};
        public void Dispose(){http.Dispose();if(Directory.Exists(root))Directory.Delete(root,true);}
    }
    private sealed class Handler(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> respond):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>respond(request,ct);
    }
}
