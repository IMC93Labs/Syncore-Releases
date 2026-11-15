using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DriveAdversarialTransportTests
{
    // Drive requires an empty status PUT after an interrupted/503 content PUT:
    // https://developers.google.com/workspace/drive/api/guides/manage-uploads#resume-upload
    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    public async Task AmbiguousChunkReplyProbesSessionBeforeSendingMoreContent(bool disconnect,bool completedBeforeReply)
    {
        var server=new AmbiguousUploadServer(disconnect,completedBeforeReply);
        using var fixture=new Fixture(server.RespondAsync);var upload=fixture.UploadRequest();
        var item=await fixture.Api.UploadAsync(upload).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("remote-file",item.Id);Assert.Equal(1,server.Sessions);Assert.Equal(1,server.StatusQueries);
        Assert.Equal(completedBeforeReply?new long[]{0}:new long[]{0,262_144},server.ChunkStarts);
        Assert.Equal(fixture.Bytes,server.StoredBytes);Assert.False(fixture.Center.Current.HasError);
        Assert.Equal("remote-file",(await fixture.Api.UploadAsync(upload)).Id);
        Assert.Equal(1,server.Sessions);Assert.Equal(1,server.StatusQueries);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AmbiguousChunkWithExpiredSessionRecreatesOnceWithoutReplayingOldRange(bool disconnect)
    {
        var server=new AmbiguousUploadServer(disconnect,false){ExpireFirstSession=true};
        using var fixture=new Fixture(server.RespondAsync);
        Assert.Equal("remote-file",(await fixture.Api.UploadAsync(fixture.UploadRequest()).WaitAsync(TimeSpan.FromSeconds(10))).Id);
        Assert.Equal(2,server.Sessions);Assert.Equal(1,server.StatusQueries);Assert.Equal(new long[]{0,0},server.ChunkStarts);
        Assert.Equal(fixture.Bytes,server.StoredBytes);Assert.False(fixture.Center.Current.HasError);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AmbiguousChunkStatusQueryCanRetryTransientFailureWithoutResendingPayload(bool disconnect)
    {
        var server=new AmbiguousUploadServer(disconnect,false){FailFirstStatus=true};
        using var fixture=new Fixture(server.RespondAsync);
        Assert.Equal("remote-file",(await fixture.Api.UploadAsync(fixture.UploadRequest()).WaitAsync(TimeSpan.FromSeconds(10))).Id);
        Assert.Equal(1,server.Sessions);Assert.Equal(2,server.StatusQueries);Assert.Equal(new long[]{0,262_144},server.ChunkStarts);
        Assert.Equal(fixture.Bytes,server.StoredBytes);
    }

    [Fact]
    public async Task CancellationDuringAmbiguousChunkStatusQueryPreservesSessionForNextAttempt()
    {
        var server=new AmbiguousUploadServer(false,false){BlockStatus=true};
        using var fixture=new Fixture(server.RespondAsync);var upload=fixture.UploadRequest();using var cancellation=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var pending=fixture.Api.UploadAsync(upload,cancellation.Token);
        var first=await Task.WhenAny(server.StatusEntered.Task,pending).WaitAsync(TimeSpan.FromSeconds(5));
        if(first==pending)await pending;
        Assert.Same(server.StatusEntered.Task,first);cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>pending.WaitAsync(TimeSpan.FromSeconds(5)));
        server.BlockStatus=false;
        Assert.Equal("remote-file",(await fixture.Api.UploadAsync(upload).WaitAsync(TimeSpan.FromSeconds(5))).Id);
        Assert.Equal(1,server.Sessions);Assert.Equal(new long[]{0,262_144},server.ChunkStarts);Assert.Equal(fixture.Bytes,server.StoredBytes);
    }

    [Fact]
    public async Task SuccessfulUploadNeedsNoStatusProbe()
    {
        var server=new AmbiguousUploadServer(false,false){LoseFirstReply=false};
        using var fixture=new Fixture(server.RespondAsync);
        Assert.Equal("remote-file",(await fixture.Api.UploadAsync(fixture.UploadRequest())).Id);
        Assert.Equal(1,server.Sessions);Assert.Equal(0,server.StatusQueries);Assert.Equal(new long[]{0},server.ChunkStarts);Assert.Equal(fixture.Bytes,server.StoredBytes);
    }

    [Fact]
    public async Task AlreadyPersistedSessionResumesServerOffsetWithoutRecreating()
    {
        var server=new AmbiguousUploadServer(false,false){LoseFirstReply=false};
        server.SeedPrefix(262_144);using var fixture=new Fixture(server.RespondAsync);var upload=fixture.UploadRequest();await fixture.SeedSessionAsync(upload,0);
        Assert.Equal("remote-file",(await fixture.Api.UploadAsync(upload)).Id);
        Assert.Equal(0,server.Sessions);Assert.Equal(1,server.StatusQueries);Assert.Equal(new long[]{262_144},server.ChunkStarts);Assert.Equal(fixture.Bytes,server.StoredBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnrequestedPartialDownloadCannotBeReturnedAsCompleteContent(bool validJson)
    {
        var bytes=validJson?"{}"u8.ToArray():"save"u8.ToArray();
        using var fixture=new Fixture((request,_)=>
        {
            Assert.Null(request.Headers.Range);var content=new ByteArrayContent(bytes);content.Headers.ContentRange=new ContentRangeHeaderValue(0,bytes.Length-1,bytes.Length+100);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent){Content=content});
        });
        await Assert.ThrowsAsync<HttpRequestException>(()=>fixture.Api.DownloadAsync("payload"));
        Assert.Contains(fixture.Center.Current.Operations,item=>item.Stage==TransferStage.OfflinePending);
    }

    [Fact]
    public async Task CompleteDownloadStillReturnsExactContent()
    {
        var bytes="complete-save"u8.ToArray();using var fixture=new Fixture((_,_)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(bytes)}));
        Assert.Equal(bytes,await fixture.Api.DownloadAsync("payload"));Assert.False(fixture.Center.Current.HasError);
    }

    private sealed class AmbiguousUploadServer(bool disconnect,bool completedBeforeReply)
    {
        private readonly byte[] stored=new byte[350_000];private int committed;private bool replyLost;
        public bool LoseFirstReply{get;init;}=true;public bool ExpireFirstSession{get;init;}public bool FailFirstStatus{get;init;}public bool BlockStatus{get;set;}
        public int Sessions{get;private set;}public int StatusQueries{get;private set;}public List<long> ChunkStarts{get;}=[];
        public byte[] StoredBytes=>stored;public TaskCompletionSource StatusEntered{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void SeedPrefix(int length){committed=length;for(var index=0;index<length;index++)stored[index]=(byte)(index%251);}
        public async Task<HttpResponseMessage> RespondAsync(HttpRequestMessage request,CancellationToken ct)
        {
            if(request.Method==HttpMethod.Post){Sessions++;if(Sessions>1){committed=0;Array.Clear(stored);}return Session();}
            if(request.Method==HttpMethod.Get)return Completed();
            Assert.Equal(HttpMethod.Put,request.Method);var range=request.Content!.Headers.ContentRange!;
            if(range.From is null)
            {
                StatusQueries++;StatusEntered.TrySetResult();if(BlockStatus)await Task.Delay(Timeout.Infinite,ct);
                if(ExpireFirstSession&&Sessions==1)return new(HttpStatusCode.NotFound){Content=new StringContent("{}")};
                if(FailFirstStatus&&StatusQueries==1)return Transient();
                return committed==stored.Length?Completed():Incomplete(committed);
            }
            ChunkStarts.Add(range.From.Value);
            // A stale Content-Range is rejected instead of silently appending duplicate bytes.
            if(range.From!=committed)return new(HttpStatusCode.BadRequest){Content=new StringContent("{\"error\":{\"message\":\"Content-Range does not match received bytes\"}}")};
            var body=await request.Content.ReadAsByteArrayAsync(ct);var accepted=LoseFirstReply&&!replyLost&&!(ExpireFirstSession&&Sessions>1)?(completedBeforeReply?body.Length:262_144):body.Length;
            body.AsSpan(0,accepted).CopyTo(stored.AsSpan(committed));committed+=accepted;
            if(LoseFirstReply&&!replyLost){replyLost=true;if(disconnect)throw new HttpRequestException("Synthetic connection lost after Drive accepted bytes.");return Transient();}
            return Completed();
        }
        private static HttpResponseMessage Session(){var response=new HttpResponseMessage(HttpStatusCode.OK);response.Headers.Location=new Uri("http://127.0.0.1:43871/session/adversarial");return response;}
        private static HttpResponseMessage Transient(){var response=new HttpResponseMessage(HttpStatusCode.ServiceUnavailable){Content=new StringContent("{}")};response.Headers.RetryAfter=new RetryConditionHeaderValue(TimeSpan.Zero);return response;}
        private static HttpResponseMessage Incomplete(int length){var response=new HttpResponseMessage((HttpStatusCode)308);if(length>0)response.Headers.TryAddWithoutValidation("Range",$"bytes=0-{length-1}");return response;}
        private static HttpResponseMessage Completed()=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(new{id="remote-file",name="save.bin",mimeType="application/octet-stream",parents=new[]{"parent"},appProperties=new Dictionary<string,string>(),size=350_000}),Encoding.UTF8,"application/json")};
    }

    private sealed class Fixture:IDisposable
    {
        private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-drive-adversarial-"+Guid.NewGuid().ToString("N"));private readonly HttpClient http;private readonly GoogleUploadSessionStore sessions;
        public byte[] Bytes{get;}=Enumerable.Range(0,350_000).Select(index=>(byte)(index%251)).ToArray();public GoogleDriveApiClient Api{get;}public TransferCenterService Center{get;}=new();
        public Fixture(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> respond)
        {
            Directory.CreateDirectory(root);var paths=new AppPaths(false,explicitDataRoot:root);paths.EnsureDirectories();http=new(new Handler(respond));var endpoints=GoogleApiEndpoints.ForTest(new Uri("http://127.0.0.1:43871/"),paths);
            var tokens=new GoogleAccessTokenProvider(new MemoryCredentialStore(),new GoogleOAuthService(http,new NoCallbackBrowser(),endpoints));tokens.SetTransient("synthetic-token",DateTimeOffset.UtcNow.AddHours(1));sessions=new(paths);Api=new(http,tokens,endpoints,sessions,Center);
        }
        public GoogleDriveUploadRequest UploadRequest(){var file=Path.Combine(root,"save.bin");File.WriteAllBytes(file,Bytes);return new(Guid.NewGuid(),"parent","save.bin",file,"application/octet-stream",new Dictionary<string,string>());}
        public Task SeedSessionAsync(GoogleDriveUploadRequest request,long bytesSent){var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.Name)))[..16];return sessions.SaveAsync(new(request.OperationId,key,"http://127.0.0.1:43871/session/adversarial",null,bytesSent,Bytes.LongLength,Convert.ToHexString(SHA256.HashData(Bytes)),0,DateTimeOffset.UtcNow),CancellationToken.None);}
        public void Dispose(){http.Dispose();if(Directory.Exists(root))Directory.Delete(root,true);}
    }
    private sealed class Handler(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> respond):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){ct.ThrowIfCancellationRequested();Assert.True(request.RequestUri!.IsLoopback);return respond(request,ct);}
    }
}
