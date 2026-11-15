using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DriveSimulationTransportTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(8)]
    public async Task DownloadRejectsBodyWhoseLengthDiffersFromDeclaredLength(int declaredLength)
    {
        using var fixture=new Fixture((_,_,_)=>
        {
            var content=new ByteArrayContent("save"u8.ToArray());content.Headers.ContentLength=declaredLength;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=content});
        });
        await Assert.ThrowsAsync<HttpRequestException>(()=>fixture.Api.DownloadAsync("payload"));
        Assert.Contains(fixture.Center.Current.Operations,item=>item.Stage==TransferStage.OfflinePending&&!string.IsNullOrWhiteSpace(item.Error));
        Assert.DoesNotContain(fixture.Center.Current.Operations,item=>item.Stage==TransferStage.Downloading);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public async Task DownloadAcceptsExactDeclaredLength(int length)
    {
        var bytes=new byte[length];using var fixture=new Fixture((_,_,_)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(bytes)}));
        Assert.Equal(bytes,await fixture.Api.DownloadAsync("payload"));Assert.False(fixture.Center.Current.HasError);
    }

    [Fact]
    public async Task DownloadAcceptsBodyWithoutContentLength()
    {
        var bytes="chunked-save"u8.ToArray();using var fixture=new Fixture((_,_,_)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new UnknownLengthContent(new MemoryStream(bytes))}));
        Assert.Equal(bytes,await fixture.Api.DownloadAsync("payload"));Assert.False(fixture.Center.Current.HasError);
    }

    [Fact]
    public async Task DownloadCancellationDuringBodyDoesNotCompleteTransfer()
    {
        var stream=new BlockingReadStream();using var fixture=new Fixture((_,_,_)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new UnknownLengthContent(stream)}));
        using var cancellation=new CancellationTokenSource(TimeSpan.FromSeconds(5));var pending=fixture.Api.DownloadAsync("payload",cancellation.Token);
        await stream.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>pending.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.DoesNotContain(fixture.Center.Current.Operations,item=>item.Stage is TransferStage.Downloading or TransferStage.Verifying);
    }

    [Fact]
    public async Task ListCollectsEveryPageIncludingEmptyPageAndEscapesToken()
    {
        const string token="page+/=&";using var fixture=new Fixture((request,call,_)=>
        {
            if(call==1)return Task.FromResult(Json(new{files=new[]{new{id="a"}},nextPageToken=token,incompleteSearch=false}));
            Assert.Equal(call==2?token:"last",Query(request,"pageToken"));
            return Task.FromResult(call==2?Json(new{files=Array.Empty<object>(),nextPageToken="last"}):Json(new{files=new[]{new{id="b"}}}));
        });
        var items=await fixture.Api.ListAsync("parent",new Dictionary<string,string>()).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(new[]{"a","b"},items.Select(item=>item.Id));Assert.Equal(3,fixture.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ListRejectsIncompleteSearchInsteadOfReturningPartialInventory(bool onLaterPage)
    {
        using var fixture=new Fixture((request,call,_)=>
        {
            // Google only returns this flag when it is included in the fields projection.
            var flagRequested=Query(request,"fields").Contains("incompleteSearch",StringComparison.Ordinal);
            if(onLaterPage&&call==1)return Task.FromResult(Json(new{files=new[]{new{id="a"}},nextPageToken="last"}));
            return Task.FromResult(Json(new{files=new[]{new{id="partial"}},incompleteSearch=flagRequested}));
        });
        await Assert.ThrowsAsync<HttpRequestException>(()=>fixture.Api.ListAsync("parent",new Dictionary<string,string>()).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(onLaterPage?2:1,fixture.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ListRejectsRepeatedOrCyclicPageTokensWithinBoundedRequests(bool cycle)
    {
        using var fixture=new Fixture((_,call,_)=>
        {
            if(call>4)throw new InvalidOperationException("Synthetic request limit: pagination did not terminate.");
            return Task.FromResult(Json(new{files=Array.Empty<object>(),nextPageToken=cycle&&call==2?"b":"a"}));
        });
        await Assert.ThrowsAsync<HttpRequestException>(()=>fixture.Api.ListAsync("parent",new Dictionary<string,string>()).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(cycle?3:2,fixture.Calls);
    }

    [Fact]
    public async Task ListCancellationDoesNotReturnFirstPageAsCompleteInventory()
    {
        using var cancellation=new CancellationTokenSource(TimeSpan.FromSeconds(5));using var fixture=new Fixture((_,call,ct)=>
        {
            if(call==2){cancellation.Cancel();ct.ThrowIfCancellationRequested();}
            return Task.FromResult(Json(new{files=new[]{new{id="partial"}},nextPageToken="next"}));
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>fixture.Api.ListAsync("parent",new Dictionary<string,string>(),cancellation.Token));
        Assert.Equal(2,fixture.Calls);
    }

    [Fact]
    public async Task TruncatedListJsonDoesNotBecomeAnEmptyInventory()
    {
        using var fixture=new Fixture((_,_,_)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("{\"files\":[",Encoding.UTF8,"application/json")}));
        await Assert.ThrowsAnyAsync<JsonException>(()=>fixture.Api.ListAsync("parent",new Dictionary<string,string>()));Assert.Equal(1,fixture.Calls);
    }

    [Theory]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    public async Task MetadataRetriesTransientResponsesThenSucceeds(int status)
    {
        using var fixture=new Fixture((_,call,_)=>Task.FromResult(call<3?Retry(status):Completed(4)));
        Assert.Equal("remote-file",(await fixture.Api.GetAsync("remote-file"))!.Id);Assert.Equal(3,fixture.Calls);
    }

    [Theory]
    [InlineData(429,SaveSyncErrorCode.RateLimited)]
    [InlineData(503,SaveSyncErrorCode.ProviderUnavailable)]
    public async Task PersistentTransientResponsesStopAfterFourAttempts(int status,SaveSyncErrorCode expected)
    {
        using var fixture=new Fixture((_,_,_)=>Task.FromResult(Retry(status)));
        var error=await Assert.ThrowsAsync<GoogleDriveApiException>(()=>fixture.Api.GetAsync("remote-file"));
        Assert.Equal(expected,error.ErrorCode);Assert.Equal(4,fixture.Calls);
    }

    [Fact]
    public async Task PermissionDeniedDoesNotRetryOrReportSuccess()
    {
        using var fixture=new Fixture((_,_,_)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden){Content=new StringContent("{\"error\":{\"errors\":[{\"reason\":\"insufficientFilePermissions\"}]}}",Encoding.UTF8,"application/json")}));
        var error=await Assert.ThrowsAsync<GoogleDriveApiException>(()=>fixture.Api.GetAsync("remote-file"));Assert.Equal(SaveSyncErrorCode.AccessDenied,error.ErrorCode);Assert.Equal(1,fixture.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LostCasResponseRetriesOriginalRevisionAndCannotOverwriteWinner(bool disconnect)
    {
        var revisions=new List<string>();var writes=0;using var fixture=new Fixture(async(request,call,ct)=>
        {
            revisions.Add(request.Headers.GetValues("If-Match").Single());
            var body=await request.Content!.ReadAsStringAsync(ct);Assert.Contains("gshOperation",body);Assert.Contains("candidate",body);
            if(call==1){writes++;if(disconnect)throw new HttpRequestException("Synthetic lost response after applied write.");return Retry(503);}
            return new HttpResponseMessage(HttpStatusCode.PreconditionFailed){Content=new StringContent("{}")};
        });
        var error=await Assert.ThrowsAsync<GoogleDriveApiException>(()=>fixture.Api.WriteConditionalAsync("state","\"candidate\""u8.ToArray(),new Dictionary<string,string>{{"gshOperation","operation"}},"\"original\"",CancellationToken.None));
        Assert.Equal(SaveSyncErrorCode.GenerationMismatch,error.ErrorCode);Assert.Equal(1,writes);Assert.Equal(new[]{"\"original\"","\"original\""},revisions);
    }

    [Theory]
    [InlineData(null,0L)]
    [InlineData(262143L,262144L)]
    public async Task ResumedUploadUsesServerConfirmedOffsetIncludingNoRange(long? lastByte,long expectedStart)
    {
        long? actualStart=null;var statuses=0;using var fixture=new Fixture((request,_,_)=>
        {
            Assert.Equal(HttpMethod.Put,request.Method);var range=request.Content!.Headers.ContentRange!;
            if(range.From is null){statuses++;return Task.FromResult(Incomplete(lastByte));}
            actualStart=range.From;return Task.FromResult(Completed(range.Length!.Value));
        });
        var upload=fixture.UploadRequest(350_000);await fixture.SeedSessionAsync(upload,262_144);
        Assert.Equal("remote-file",(await fixture.Api.UploadAsync(upload).WaitAsync(TimeSpan.FromSeconds(5))).Id);
        Assert.Equal(expectedStart,actualStart);Assert.Equal(1,statuses);Assert.Equal(2,fixture.Calls);
    }

    [Fact]
    public async Task CompletedResumableSessionAfterLostReplyIsNotUploadedAgain()
    {
        var statusQueries=0;var metadataReads=0;using var fixture=new Fixture((request,_,_)=>
        {
            if(request.Method==HttpMethod.Get)metadataReads++;
            else{Assert.Equal(HttpMethod.Put,request.Method);Assert.Null(request.Content!.Headers.ContentRange!.From);statusQueries++;}
            return Task.FromResult(Completed(350_000));
        });
        var upload=fixture.UploadRequest(350_000);await fixture.SeedSessionAsync(upload,262_144);
        Assert.Equal("remote-file",(await fixture.Api.UploadAsync(upload)).Id);Assert.Equal("remote-file",(await fixture.Api.UploadAsync(upload)).Id);
        Assert.Equal(1,statusQueries);Assert.Equal(1,metadataReads);Assert.Equal(2,fixture.Calls);
    }

    [Theory]
    [InlineData(429)]
    [InlineData(503)]
    public async Task UploadRetriesTransientChunkResponseWithoutCreatingAnotherSession(int status)
    {
        var chunks=0;var sessions=0;var probes=0;using var fixture=new Fixture(async(request,_,ct)=>
        {
            if(request.Method==HttpMethod.Post){sessions++;return Session();}
            if(request.Content!.Headers.ContentRange!.From is null){probes++;Assert.Equal(0,request.Content.Headers.ContentLength);return Incomplete(null);}
            chunks++;Assert.Equal(0,request.Content!.Headers.ContentRange!.From);
            var bytes=await request.Content.ReadAsByteArrayAsync(ct);Assert.Equal(128_000,bytes.Length);Assert.True(bytes.SequenceEqual(Enumerable.Range(0,128_000).Select(index=>(byte)(index%251))));
            return chunks==1?Retry(status):Completed(128_000);
        });
        Assert.Equal("remote-file",(await fixture.Api.UploadAsync(fixture.UploadRequest(128_000))).Id);Assert.Equal(2,chunks);Assert.Equal(1,sessions);Assert.Equal(1,probes);
    }

    [Fact]
    public async Task CancelledChunkResumesPersistedProgressAndKeepsOneRemoteFile()
    {
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var recovery=false;var starts=new List<long>();var sessions=0;var completed=0;
        using var fixture=new Fixture(async(request,_,ct)=>
        {
            if(request.Method==HttpMethod.Post){sessions++;return Session();}
            var range=request.Content!.Headers.ContentRange!;if(range.From is null)return Incomplete(262_143);
            starts.Add(range.From.Value);if(range.From==0)return Incomplete(262_143);
            if(!recovery){entered.TrySetResult();await Task.Delay(Timeout.Infinite,ct);}
            completed++;return Completed(350_000);
        });
        var upload=fixture.UploadRequest(350_000);using var cancellation=new CancellationTokenSource(TimeSpan.FromSeconds(5));var pending=fixture.Api.UploadAsync(upload,cancellation.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));cancellation.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>pending);
        recovery=true;Assert.Equal("remote-file",(await fixture.Api.UploadAsync(upload).WaitAsync(TimeSpan.FromSeconds(5))).Id);
        Assert.Equal(new long[]{0,262_144,262_144},starts);Assert.Equal(1,sessions);Assert.Equal(1,completed);Assert.False(fixture.Center.Current.HasError);
    }

    private static string Query(HttpRequestMessage request,string key)=>request.RequestUri!.Query.TrimStart('?').Split('&').Select(item=>item.Split('=',2)).Where(item=>item.Length==2&&Uri.UnescapeDataString(item[0])==key).Select(item=>Uri.UnescapeDataString(item[1])).Single();
    private static HttpResponseMessage Json(object value)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(value),Encoding.UTF8,"application/json")};
    private static HttpResponseMessage Completed(long size)=>Json(new{id="remote-file",name="save.bin",mimeType="application/octet-stream",parents=new[]{"parent"},appProperties=new Dictionary<string,string>(),size,version=1});
    private static HttpResponseMessage Incomplete(long? lastByte){var response=new HttpResponseMessage((HttpStatusCode)308);if(lastByte.HasValue)response.Headers.TryAddWithoutValidation("Range",$"bytes=0-{lastByte.Value}");return response;}
    private static HttpResponseMessage Session(){var response=new HttpResponseMessage(HttpStatusCode.OK);response.Headers.Location=new Uri("http://127.0.0.1:43871/session/synthetic");return response;}
    private static HttpResponseMessage Retry(int status){var response=new HttpResponseMessage((HttpStatusCode)status){Content=new StringContent("{}")};response.Headers.RetryAfter=new RetryConditionHeaderValue(TimeSpan.Zero);return response;}

    private sealed class Fixture:IDisposable
    {
        private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-drive-simulation-"+Guid.NewGuid().ToString("N"));
        private readonly HttpClient http;private readonly Handler handler;private readonly GoogleUploadSessionStore sessions;
        public GoogleDriveApiClient Api{get;}public TransferCenterService Center{get;}=new();public int Calls=>handler.Calls;
        public Fixture(Func<HttpRequestMessage,int,CancellationToken,Task<HttpResponseMessage>> respond)
        {
            Directory.CreateDirectory(root);var paths=new AppPaths(false,explicitDataRoot:root);paths.EnsureDirectories();handler=new(respond);http=new(handler);var endpoints=GoogleApiEndpoints.ForTest(new Uri("http://127.0.0.1:43871/"),paths);
            var tokens=new GoogleAccessTokenProvider(new MemoryCredentialStore(),new GoogleOAuthService(http,new NoCallbackBrowser(),endpoints));tokens.SetTransient("synthetic-token",DateTimeOffset.UtcNow.AddHours(1));sessions=new(paths);Api=new(http,tokens,endpoints,sessions,Center);
        }
        public GoogleDriveUploadRequest UploadRequest(int length)
        {
            var file=Path.Combine(root,"synthetic.bin");File.WriteAllBytes(file,Enumerable.Range(0,length).Select(index=>(byte)(index%251)).ToArray());return new(Guid.NewGuid(),"parent","save.bin",file,"application/octet-stream",new Dictionary<string,string>());
        }
        public async Task SeedSessionAsync(GoogleDriveUploadRequest request,long bytesSent)
        {
            var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(request.Name)))[..16];var bytes=await File.ReadAllBytesAsync(request.LocalPath);
            await sessions.SaveAsync(new(request.OperationId,key,"http://127.0.0.1:43871/session/synthetic",null,bytesSent,bytes.LongLength,Convert.ToHexString(SHA256.HashData(bytes)),0,DateTimeOffset.UtcNow),CancellationToken.None);
        }
        public void Dispose(){http.Dispose();if(Directory.Exists(root))Directory.Delete(root,true);}
    }
    private sealed class Handler(Func<HttpRequestMessage,int,CancellationToken,Task<HttpResponseMessage>> respond):HttpMessageHandler
    {
        public int Calls{get;private set;}
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){ct.ThrowIfCancellationRequested();Assert.True(request.RequestUri!.IsLoopback);return respond(request,++Calls,ct);}
    }
    private sealed class UnknownLengthContent(Stream stream):HttpContent
    {
        protected override bool TryComputeLength(out long length){length=0;return false;}
        protected override Task SerializeToStreamAsync(Stream output,TransportContext? context)=>stream.CopyToAsync(output);
        protected override Task<Stream> CreateContentReadStreamAsync()=>Task.FromResult(stream);
        protected override void Dispose(bool disposing){if(disposing)stream.Dispose();base.Dispose(disposing);}
    }
    private sealed class BlockingReadStream:MemoryStream
    {
        public TaskCompletionSource Entered{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default){Entered.TrySetResult();await Task.Delay(Timeout.Infinite,ct);return 0;}
    }
}
