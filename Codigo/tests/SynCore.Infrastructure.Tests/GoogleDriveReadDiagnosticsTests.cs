using System.Net;
using System.Text;
using Microsoft.Extensions.Logging;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class GoogleDriveReadDiagnosticsTests
{
    [Fact]
    public async Task InternalJsonReadsStayQuietWhileRealDownloadRemainsVisible()
    {
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var realRelease=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var payload="{\"synthetic\":true}"u8.ToArray();
        var (api,center,logs,root)=Create(async request=>{if(request.RequestUri!.AbsolutePath.EndsWith("/internal",StringComparison.Ordinal)){entered.TrySetResult();await release.Task;}else await realRelease.Task;return new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(payload)};});
        var visible=0;center.Changed+=(_,snapshot)=>{if(snapshot.CompactStatus=="Descargando datos...")Interlocked.Increment(ref visible);};
        try
        {
            var quiet=Task.Run(async()=>{using var scope=((IGoogleDriveInternalReadScopeApi)api).EnterInternalReadScope();return await api.DownloadAsync("internal");});
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(center.Current.Operations);
            var real=api.DownloadAsync("save-package");
            await Task.Delay(TimeSpan.FromMilliseconds(1200));Assert.True(visible>0);
            realRelease.TrySetResult();Assert.Equal(payload,await real);
            release.TrySetResult();Assert.Equal(payload,await quiet);
            Assert.True(visible>0);Assert.Empty(center.Current.Operations);
            Assert.Contains(logs.Messages,value=>value.Contains("FileId=internal",StringComparison.Ordinal)&&value.Contains($"ContentBytes={payload.Length}",StringComparison.Ordinal));
            Assert.Contains(logs.Messages,value=>value.Contains("FileId=internal",StringComparison.Ordinal)&&value.Contains("FooterOperation=",StringComparison.Ordinal)&&value.Contains("FooterStage=None",StringComparison.Ordinal));
        }
        finally{release.TrySetResult();realRelease.TrySetResult();Directory.Delete(root,true);}
    }

    [Fact]
    public async Task FailedInternalReadStillShowsActionableError()
    {
        var (api,center,logs,root)=Create(_=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden){Content=new StringContent("denied")}));
        try
        {
            using var scope=((IGoogleDriveInternalReadScopeApi)api).EnterInternalReadScope();
            await Assert.ThrowsAnyAsync<Exception>(()=>api.DownloadAsync("internal"));
            Assert.True(center.Current.HasError);
            Assert.Contains(logs.Messages,value=>value.Contains("FileId=internal",StringComparison.Ordinal)&&value.Contains("Result=",StringComparison.Ordinal)&&!value.Contains("Result=Success",StringComparison.Ordinal));
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task RepeatedUnchangedInternalReadsDoNotActivateFooter()
    {
        var calls=0;var payload="{\"state\":1}"u8.ToArray();
        var (api,center,logs,root)=Create(_=>{Interlocked.Increment(ref calls);return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(payload)});});
        var activations=0;center.Changed+=(_,snapshot)=>{if(snapshot.CompactStatus=="Descargando datos...")Interlocked.Increment(ref activations);};
        try
        {
            for(var cycle=0;cycle<2;cycle++)
                for(var candidate=0;candidate<2;candidate++)
                    using(((IGoogleDriveInternalReadScopeApi)api).EnterInternalReadScope())Assert.Equal(payload,await api.DownloadAsync("unchanged-json"));
            Assert.Equal(4,calls);Assert.Equal(0,activations);Assert.Empty(center.Current.Operations);
            Assert.Equal(4,logs.Messages.Count(value=>value.Contains("Drive read END",StringComparison.Ordinal)&&value.Contains($"ContentBytes={payload.Length}",StringComparison.Ordinal)));
        }
        finally{Directory.Delete(root,true);}
    }
    [Fact]
    public async Task MetadataAndListDoNotClaimContentDownload()
    {
        var game=Guid.NewGuid();var set=Guid.NewGuid();
        var (api,center,logs,root)=Create(request=>Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("/files/file-a",StringComparison.Ordinal)
            ? Json($"{{\"id\":\"file-a\",\"name\":\"state.json\",\"mimeType\":\"application/json\",\"appProperties\":{{\"gshGame\":\"{game:N}\",\"gshSaveSet\":\"{set:N}\"}}}}")
            : Json("{\"files\":[],\"nextPageToken\":null}")));
        try
        {
            Assert.NotNull(await api.GetAsync("file-a"));Assert.Empty(await api.ListAsync("root",new Dictionary<string,string>{{"gshGame",game.ToString("N")},{"gshSaveSet",set.ToString("N")}}));
            Assert.Empty(center.Current.Operations);
            Assert.Equal(2,logs.Messages.Count(value=>value.Contains("Drive read START",StringComparison.Ordinal)));
            Assert.Equal(2,logs.Messages.Count(value=>value.Contains("Drive read END",StringComparison.Ordinal)));
            Assert.All(logs.Messages.Where(value=>value.Contains("Drive read END",StringComparison.Ordinal)),value=>Assert.Contains("ContentBytes=0",value));
            Assert.DoesNotContain(logs.Messages,value=>value.Contains("Kind=Content",StringComparison.Ordinal));
            Assert.Contains(logs.Messages,value=>value.Contains($"GameId={game}",StringComparison.Ordinal)&&value.Contains($"SaveSetId={set}",StringComparison.Ordinal));
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task ContentDownloadRecordsActualBytesAndCorrelation()
    {
        var payload=Encoding.UTF8.GetBytes("synthetic save bytes");var (api,center,logs,root)=Create(_=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(payload)}));
        try
        {
            Assert.Equal(payload,await api.DownloadAsync("file-b"));Assert.Empty(center.Current.Operations);
            var start=Assert.Single(logs.Messages,value=>value.Contains("Drive read START",StringComparison.Ordinal));
            var end=Assert.Single(logs.Messages,value=>value.Contains("Drive read END",StringComparison.Ordinal));
            Assert.Contains("Kind=Content",start);Assert.Contains("FileId=file-b",start);Assert.Contains($"ContentBytes={payload.Length}",end);
            Assert.Equal(Field(start,"CorrelationId"),Field(end,"CorrelationId"));Assert.Contains("Result=Success",end);
            Assert.DoesNotContain("Component=UnknownCaller",start);Assert.DoesNotContain(logs.Messages,value=>value.Contains("synthetic-token",StringComparison.Ordinal));
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task ConcurrentReadsOfSameFileRemainIndependent()
    {
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var count=0;
        var (api,center,logs,root)=Create(async _=>{if(Interlocked.Increment(ref count)==2)entered.TrySetResult();await release.Task;return new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent("x"u8.ToArray())};});
        try
        {
            var first=api.DownloadAsync("same-file");var second=api.DownloadAsync("same-file");await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(2,center.Current.Operations.Count);Assert.Equal(2,center.Current.Operations.Select(value=>value.OperationId).Distinct().Count());
            release.TrySetResult();await Task.WhenAll(first,second);Assert.Empty(center.Current.Operations);
            var starts=logs.Messages.Where(value=>value.Contains("Drive read START",StringComparison.Ordinal)).ToArray();var ends=logs.Messages.Where(value=>value.Contains("Drive read END",StringComparison.Ordinal)).ToArray();
            Assert.Equal(2,starts.Length);Assert.Equal(2,ends.Length);Assert.Equal(2,starts.Select(value=>Field(value,"CorrelationId")).Distinct().Count());
            Assert.Equal(starts.Select(value=>Field(value,"CorrelationId")).Order(),ends.Select(value=>Field(value,"CorrelationId")).Order());
        }
        finally{release.TrySetResult();Directory.Delete(root,true);}
    }

    [Fact]
    public async Task FooterReportsDownloadThenReturnsToIdle()
    {
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var footerLogs=new ReadLogger<TransferCenterService>();var centerWithLogger=new TransferCenterService(logger:footerLogs);
        var (api,center,_,root)=Create(async _=>{entered.TrySetResult();await release.Task;return new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent("ok"u8.ToArray())};},centerWithLogger);
        var shown=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var idle=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        center.Changed+=(_,value)=>{if(value.CompactStatus=="Descargando datos...")shown.TrySetResult();if(shown.Task.IsCompleted&&value.CompactStatus=="Todo sincronizado")idle.TrySetResult();};
        try
        {
            var download=api.DownloadAsync("file-c");await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));await shown.Task.WaitAsync(TimeSpan.FromSeconds(5));
            release.TrySetResult();await download;await idle.Task.WaitAsync(TimeSpan.FromSeconds(5));Assert.Empty(center.Current.Operations);
            Assert.Contains(footerLogs.Messages,value=>value.Contains("To=Descargando datos...",StringComparison.Ordinal));
            Assert.Contains(footerLogs.Messages,value=>value.Contains("To=Todo sincronizado",StringComparison.Ordinal));
        }
        finally{release.TrySetResult();Directory.Delete(root,true);}
    }

    private static (GoogleDriveApiClient Api,TransferCenterService Center,ReadLogger<GoogleDriveApiClient> Logs,string Root) Create(Func<HttpRequestMessage,Task<HttpResponseMessage>> respond,TransferCenterService? center=null)
    {
        var root=Path.Combine(Path.GetTempPath(),"gsh-read-diagnostics-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        var paths=new AppPaths(false,explicitDataRoot:root);var http=new HttpClient(new Handler(respond));var credentials=new MemoryCredentialStore();
        var tokens=new GoogleAccessTokenProvider(credentials,new GoogleOAuthService(http,new SystemExternalBrowserLauncher(),GoogleApiEndpoints.Official));tokens.SetTransient("synthetic-token",DateTimeOffset.UtcNow.AddHours(1));
        center??=new TransferCenterService();var logs=new ReadLogger<GoogleDriveApiClient>();
        return(new GoogleDriveApiClient(http,tokens,GoogleApiEndpoints.Official,new GoogleUploadSessionStore(paths),center,logs),center,logs,root);
    }
    private static HttpResponseMessage Json(string value)=>new(HttpStatusCode.OK){Content=new StringContent(value,Encoding.UTF8,"application/json")};
    private static string Field(string message,string key)
    {
        var marker=key+"=";var start=message.IndexOf(marker,StringComparison.Ordinal);Assert.True(start>=0,message);
        start+=marker.Length;var end=message.IndexOf(';',start);return message[start..(end<0?message.Length:end)].Trim();
    }
    private sealed class Handler(Func<HttpRequestMessage,Task<HttpResponseMessage>> respond):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)=>respond(request);
    }
    private sealed class ReadLogger<T>:ILogger<T>
    {
        public List<string> Messages {get;}=[];
        public IDisposable BeginScope<TState>(TState state) where TState:notnull=>new Noop();
        public bool IsEnabled(LogLevel level)=>true;
        public void Log<TState>(LogLevel level,EventId eventId,TState state,Exception? exception,Func<TState,Exception?,string> formatter){lock(Messages)Messages.Add(formatter(state,exception));}
        private sealed class Noop:IDisposable{public void Dispose(){}}
    }
}
