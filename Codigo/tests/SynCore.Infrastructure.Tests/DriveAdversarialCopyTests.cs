using System.Net;
using System.Text;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DriveAdversarialCopyTests
{
    [Theory]
    [InlineData("none")]
    [InlineData("disconnect")]
    [InlineData("503")]
    public async Task ManualRecoveryCanResumeAfterServerCopyReplyIsLost(string failure)
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-drive-copy-adversarial-"+Guid.NewGuid().ToString("N"));
        try
        {
            var paths=new AppPaths(false,explicitDataRoot:root);paths.EnsureDirectories();using var api=new CopyBridge(paths);var credentials=new MemoryCredentialStore();
            var driveRoot=await api.CreateFolderAsync("root","Synthetic copy recovery",new Dictionary<string,string>());await credentials.SaveCredentialAsync(new(){RootFolderId=driveRoot.Id,AccountId="fixture",RefreshToken="fixture"});
            var game=Guid.NewGuid();var set=Guid.NewGuid();var previous=Directory.CreateDirectory(Path.Combine(root,"previous")).FullName;var current=Directory.CreateDirectory(Path.Combine(root,"current")).FullName;
            await File.WriteAllTextAsync(Path.Combine(previous,"slot.sav"),"previous-progress");await File.WriteAllTextAsync(Path.Combine(current,"slot.sav"),"current-progress");
            var codec=new SavePackageCodec();var previousPackage=await codec.CreateAsync(previous,Path.Combine(root,"previous.gshpack"),game,set,paths.CurrentDeviceId,null,Guid.NewGuid());
            var currentPackage=await codec.CreateAsync(current,Path.Combine(root,"current.gshpack"),game,set,paths.CurrentDeviceId,previousPackage.CommitId,Guid.NewGuid());
            var before=new ManualRecoverySnapshot(game,set,"Copy recovery",previous,null,"Save","%APPDATA%",root,"Recovery",previousPackage.PackageId,PortablePath:@"%APPDATA%\Save");
            await new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths).PublishManualRecoveryAsync(before);
            var primary=new GoogleDriveImmutableCloudStore(api,credentials,codec,paths);await primary.PutPackageAsync(previousPackage);await primary.PutPackageAsync(currentPackage);
            await primary.WriteStateAsync(new(){GameId=game,SaveSetId=set,CurrentPackageId=currentPackage.PackageId,CurrentCommitId=currentPackage.CommitId,PreviousPackageId=previousPackage.PackageId,PreviousCommitId=previousPackage.CommitId,OperationId=Guid.NewGuid()});
            var after=before with{CurrentSource=current,PreviousSource=previous,CurrentPackageId=currentPackage.PackageId,PreviousPackageId=previousPackage.PackageId};api.Failure=failure;
            Exception? pending=null;
            for(var attempt=0;attempt<3;attempt++)
            {
                try{await new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths).PublishManualRecoveryAsync(after);pending=null;break;}
                catch(Exception ex)when(ex is HttpRequestException or InvalidDataException){pending=ex;}
            }
            Assert.Null(pending);Assert.True(api.CopyRequests>0);
            var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);
            Assert.True(await store.IsManualRecoveryCurrentAsync(game,after.CurrentPackageId!,after.PreviousPackageId,after.PortablePath));
            var live=Assert.Single(api.Inner.Items,item=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");
            var inventory=new List<(string Path,byte[] Bytes)>();
            async Task ReadTree(string parent,string prefix)
            {
                foreach(var item in await api.ListAsync(parent,new Dictionary<string,string>()))
                {
                    var relative=prefix.Length==0?item.Name:prefix+"/"+item.Name;
                    if(item.MimeType=="application/vnd.google-apps.folder")await ReadTree(item.Id,relative);
                    else inventory.Add((relative,await api.DownloadAsync(item.Id)));
                }
            }
            await ReadTree(live.Id,"");Assert.Equal(inventory.Count,inventory.Select(value=>value.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            Assert.Equal("current-progress",Encoding.UTF8.GetString(Assert.Single(inventory,item=>item.Path.EndsWith("/slot.sav",StringComparison.Ordinal)&&!item.Path.StartsWith("Anterior/",StringComparison.Ordinal)).Bytes));
            Assert.Equal("previous-progress",Encoding.UTF8.GetString(Assert.Single(inventory,item=>item.Path.EndsWith("/slot.sav",StringComparison.Ordinal)&&item.Path.StartsWith("Anterior/",StringComparison.Ordinal)).Bytes));
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    private sealed class CopyBridge:IGoogleDriveApi,IGoogleDriveContentCopyApi,IGoogleDriveConditionalMetadataApi,IDisposable
    {
        private readonly HttpClient http;private readonly GoogleDriveApiClient transport;private bool replyLost;
        public FakeGoogleDriveApi Inner{get;}=new();public string Failure{get;set;}="none";public int CopyRequests{get;private set;}
        public CopyBridge(AppPaths paths)
        {
            http=new(new Handler(RespondAsync));var endpoints=GoogleApiEndpoints.ForTest(new Uri("http://127.0.0.1:43871/"),paths);var tokens=new GoogleAccessTokenProvider(new MemoryCredentialStore(),new GoogleOAuthService(http,new NoCallbackBrowser(),endpoints));tokens.SetTransient("synthetic-token",DateTimeOffset.UtcNow.AddHours(1));transport=new(http,tokens,endpoints,new GoogleUploadSessionStore(paths));
        }
        private async Task<HttpResponseMessage> RespondAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Assert.True(request.RequestUri!.IsLoopback);var segments=request.RequestUri.AbsolutePath.Split('/',StringSplitOptions.RemoveEmptyEntries);
            if(request.Method==HttpMethod.Post&&segments[^1]=="copy")
            {
                CopyRequests++;using var json=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));var body=json.RootElement;
                var props=body.GetProperty("appProperties").EnumerateObject().ToDictionary(p=>p.Name,p=>p.Value.GetString()!);
                var item=await Inner.CopyAsync(segments[^2],body.GetProperty("parents")[0].GetString()!,body.GetProperty("name").GetString()!,props,ct);
                if(Failure!="none"&&!replyLost){replyLost=true;if(Failure=="disconnect")throw new HttpRequestException("Copy applied; response lost.");var failure=new HttpResponseMessage(HttpStatusCode.ServiceUnavailable){Content=new StringContent("{}")};failure.Headers.RetryAfter=new(TimeSpan.Zero);return failure;}
                return Json(item);
            }
            if(request.Method==HttpMethod.Get)return Json(await Inner.GetAsync(segments[^1],ct)??throw new InvalidDataException("Unexpected metadata request."));
            throw new InvalidDataException("Unexpected copy transport request.");
        }
        private static HttpResponseMessage Json(GoogleDriveItem item)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(item,new JsonSerializerOptions{PropertyNamingPolicy=JsonNamingPolicy.CamelCase}),Encoding.UTF8,"application/json")};
        public Task<GoogleDriveItem> CopyAsync(string id,string parent,string name,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)=>transport.CopyAsync(id,parent,name,props,ct);
        public Task<GoogleDriveIdentity> GetIdentityAsync(CancellationToken ct=default)=>Inner.GetIdentityAsync(ct);
        public Task<GoogleDriveItem?> GetAsync(string id,CancellationToken ct=default)=>Inner.GetAsync(id,ct);
        public Task<IReadOnlyList<GoogleDriveItem>> ListAsync(string? parent,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)=>Inner.ListAsync(parent,props,ct);
        public Task<GoogleDriveItem> CreateFolderAsync(string parent,string name,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)=>Inner.CreateFolderAsync(parent,name,props,ct);
        public Task<GoogleDriveItem> UploadAsync(GoogleDriveUploadRequest request,CancellationToken ct=default)=>Inner.UploadAsync(request,ct);
        public Task<byte[]> DownloadAsync(string id,CancellationToken ct=default)=>Inner.DownloadAsync(id,ct);
        public Task DeleteAsync(string id,CancellationToken ct=default)=>Inner.DeleteAsync(id,ct);
        public Task<GoogleDriveItem> UpdateContentAsync(string id,ReadOnlyMemory<byte> content,string mime,string? etag,CancellationToken ct=default)=>Inner.UpdateContentAsync(id,content,mime,etag,ct);
        public Task<GoogleDriveItem> UpdateMetadataAsync(string id,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)=>Inner.UpdateMetadataAsync(id,props,ct);
        public Task<GoogleDriveItem> MoveAsync(string id,string parent,string name,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)=>Inner.MoveAsync(id,parent,name,props,ct);
        public async Task<string> ReadETagAsync(string id,CancellationToken ct)=>(await Inner.GetAsync(id,ct))!.ETag!;
        public async Task PatchMetadataConditionalAsync(string id,IReadOnlyDictionary<string,string?> changes,string etag,CancellationToken ct)
        {
            var item=(await Inner.GetAsync(id,ct))!;if(item.ETag!=etag)throw new GoogleDriveApiException(SaveSyncErrorCode.GenerationMismatch,"Concurrent metadata",HttpStatusCode.PreconditionFailed);
            var props=new Dictionary<string,string>(item.AppProperties);foreach(var change in changes)if(change.Value is null)props.Remove(change.Key);else props[change.Key]=change.Value;await Inner.UpdateMetadataAsync(id,props,ct);
        }
        public void Dispose()=>http.Dispose();
    }
    private sealed class Handler(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> respond):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>respond(request,ct);
    }
}
