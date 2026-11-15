using System.Collections;
using System.Net;
using System.Reflection;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class FinalAuditSaveDriveTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-final-save-drive-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory]
    [InlineData("package","application/octet-stream")]
    [InlineData("orphan-package","application/octet-stream")]
    [InlineData("cloud-state","application/json")]
    [InlineData("commit","application/json")]
    public async Task ConditionalRepairPreservesTheResourceMediaTypeAndExactContent(string type,string expectedMime)
    {
        var bytes=new byte[]{0x50,0x4b,0,1,0xff,0,0x7f};string? actualMime=null;byte[]? actualBytes=null;
        using var http=new HttpClient(new Handler(async(request,ct)=>
        {
            Assert.Equal("\"strong\"",request.Headers.GetValues("If-Match").Single());
            var parts=Assert.IsAssignableFrom<MultipartContent>(request.Content).ToArray();
            Assert.Equal(2,parts.Length);actualMime=parts[1].Headers.ContentType?.MediaType;actualBytes=await parts[1].ReadAsByteArrayAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));
        var api=Client(http);
        await api.WriteConditionalAsync("synthetic-file",bytes,new Dictionary<string,string>{{"gshType",type}},"\"strong\"",CancellationToken.None);
        Assert.Equal(bytes,actualBytes);Assert.Equal(expectedMime,actualMime);
    }

    [Fact]
    public async Task WeakConditionalRevisionIsRejectedBeforeAnyHttpWrite()
    {
        var calls=0;using var http=new HttpClient(new Handler((_,_)=>{calls++;return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));}));
        var error=await Record.ExceptionAsync(()=>Client(http).WriteConditionalAsync("synthetic-file","candidate"u8.ToArray(),new Dictionary<string,string>{{"gshType","cloud-state"}},"W/\"weak\"",CancellationToken.None));
        Assert.Equal(0,calls);Assert.IsType<InvalidDataException>(error);
    }

    [Theory]
    [InlineData("parent")]
    [InlineData("mime")]
    [InlineData("trashed")]
    [InlineData("game")]
    [InlineData("save-set")]
    [InlineData("commit")]
    public async Task CommitInventoryRejectsReassignmentAfterListingWithoutChangingBytes(string change)
    {
        var f=await CommitFixture();
        f.Api.AfterList=async()=>
        {
            var item=(await f.Api.Inner.GetAsync(f.Id))!;var properties=new Dictionary<string,string>(item.AppProperties);
            if(change=="parent")await f.Api.Inner.MoveAsync(item.Id,"user-data",item.Name,properties);
            else if(change is "mime" or "trashed")f.Api.Inner.RestorePayload((item with{MimeType=change=="mime"?"text/plain":item.MimeType,Trashed=change=="trashed",ETag=item.ETag+"-changed"},f.Bytes));
            else{properties[change=="game"?"gshGame":change=="save-set"?"gshSaveSet":"gshCommit"]=Guid.NewGuid().ToString("N");await f.Api.Inner.UpdateMetadataAsync(item.Id,properties);}
        };
        var error=await Record.ExceptionAsync(()=>f.Store.ListCommitsAsync(f.Commit.GameId));
        Assert.Equal(f.Bytes,await f.Api.Inner.DownloadAsync(f.Id));Assert.Single(f.Api.Inner.Items);Assert.Single(f.Api.Inner.UploadRequests);
        Assert.IsType<InvalidDataException>(error);
    }

    [Fact]
    public async Task UnchangedCommitInventoryPreservesExactBytesAndDoesNotWrite()
    {
        var f=await CommitFixture();var commit=Assert.Single(await f.Store.ListCommitsAsync(f.Commit.GameId));
        Assert.Equal(f.Commit.CommitId,commit.CommitId);Assert.Equal(f.Commit.PackageId,commit.PackageId);
        Assert.Equal(f.Bytes,await f.Api.Inner.DownloadAsync(f.Id));Assert.Single(f.Api.Inner.UploadRequests);
    }

    [Fact]
    public async Task ExactLegacyJsonPackageNormalizesItsMimeWithoutNewUploadOrMetadataLoss()
    {
        var f=await PackageFixture();var before=(await f.Api.Inner.GetAsync(f.Id))!;
        await f.Store.PutPackageAsync(f.Package);
        var after=(await f.Api.Inner.GetAsync(f.Id))!;
        Assert.Equal(f.Bytes,await f.Api.Inner.DownloadAsync(f.Id));Assert.Equal("application/octet-stream",after.MimeType);
        Assert.Equal(before.Id,after.Id);Assert.Equal(before.Name,after.Name);Assert.Equal(before.Parents,after.Parents);
        Assert.Equal(before.AppProperties.OrderBy(x=>x.Key),after.AppProperties.OrderBy(x=>x.Key));
        Assert.Equal(1,f.Api.ConditionalWrites);Assert.Single(f.Api.Inner.Items);Assert.Single(f.Api.Inner.UploadRequests);
    }

    [Theory]
    [InlineData("body")]
    [InlineData("text")]
    [InlineData("folder")]
    [InlineData("game")]
    [InlineData("save-set")]
    [InlineData("operation")]
    [InlineData("hash")]
    [InlineData("parent")]
    public async Task LegacyMimeNormalizationNeverChangesUnverifiedOrReassignedResources(string change)
    {
        var f=await PackageFixture();var before=(await f.Api.Inner.GetAsync(f.Id))!;var properties=new Dictionary<string,string>(before.AppProperties);var bytes=f.Bytes.ToArray();
        if(change=="body"){bytes[bytes.Length/2]^=0x55;f.Api.Inner.RestorePayload((before,bytes));}
        else if(change is "text" or "folder")f.Api.Inner.RestorePayload((before with{MimeType=change=="text"?"text/plain":"application/vnd.google-apps.folder"},bytes));
        else if(change=="parent")f.Api.AfterList=()=>f.Api.Inner.MoveAsync(f.Id,"user-data",before.Name,properties);
        else{properties[change=="game"?"gshGame":change=="save-set"?"gshSaveSet":change=="operation"?"gshOperation":"gshSha256"]=Guid.NewGuid().ToString("N");await f.Api.Inner.UpdateMetadataAsync(f.Id,properties);}
        var error=await Record.ExceptionAsync(()=>f.Store.PutPackageAsync(f.Package));
        Assert.Equal(bytes,await f.Api.Inner.DownloadAsync(f.Id));Assert.Equal(0,f.Api.ConditionalWrites);
        Assert.Single(f.Api.Inner.Items);Assert.Single(f.Api.Inner.UploadRequests);Assert.IsType<InvalidDataException>(error);
    }

    [Theory]
    [InlineData("application/x-zip")]
    [InlineData("application/zip")]
    public async Task ExactDriveInferredZipPackageIsAcceptedWithoutRewritingBytesOrProperties(string mime)
    {
        var f=await PackageFixture();var before=(await f.Api.Inner.GetAsync(f.Id))!;
        f.Api.Inner.RestorePayload((before with{MimeType=mime},f.Bytes));await f.Store.PutPackageAsync(f.Package);
        var after=(await f.Api.Inner.GetAsync(f.Id))!;Assert.Equal(mime,after.MimeType);
        Assert.Equal(f.Bytes,await f.Api.Inner.DownloadAsync(f.Id));Assert.Equal(before.Id,after.Id);Assert.Equal(before.Parents,after.Parents);
        Assert.Equal(before.AppProperties.OrderBy(x=>x.Key),after.AppProperties.OrderBy(x=>x.Key));Assert.Equal(0,f.Api.ConditionalWrites);Assert.Single(f.Api.Inner.UploadRequests);
    }

    [Theory]
    [InlineData("application/x-zip","body")]
    [InlineData("application/x-zip","game")]
    [InlineData("application/x-zip","parent")]
    [InlineData("application/zip","body")]
    [InlineData("application/zip","game")]
    [InlineData("application/zip","parent")]
    public async Task InferredZipMimeNeverAuthorizesNormalizingChangedContentOrOwnership(string mime,string change)
    {
        var f=await PackageFixture();var item=(await f.Api.Inner.GetAsync(f.Id))!;var bytes=f.Bytes.ToArray();var properties=new Dictionary<string,string>(item.AppProperties);
        if(change=="body")bytes[bytes.Length/2]^=0x5a;if(change=="game")properties["gshGame"]=Guid.NewGuid().ToString("N");
        f.Api.Inner.RestorePayload((item with{MimeType=mime,AppProperties=properties},bytes));
        if(change=="parent")f.Api.AfterList=()=>f.Api.Inner.MoveAsync(f.Id,"foreign-parent",item.Name,properties);
        var error=await Record.ExceptionAsync(()=>f.Store.PutPackageAsync(f.Package));Assert.True(error is InvalidDataException or JsonException,error?.ToString()??"Invalid package was accepted.");
        Assert.Equal(0,f.Api.ConditionalWrites);Assert.Equal(bytes,await f.Api.Inner.DownloadAsync(f.Id));Assert.Single(f.Api.Inner.UploadRequests);
    }

    private GoogleDriveApiClient Client(HttpClient http)
    {
        var paths=new AppPaths(false,explicitDataRoot:Path.Combine(root,Guid.NewGuid().ToString("N")));paths.EnsureDirectories();
        var endpoints=GoogleApiEndpoints.ForTest(new Uri("http://127.0.0.1:43871/"),paths);
        var tokens=new GoogleAccessTokenProvider(new MemoryCredentialStore(),new GoogleOAuthService(http,new NoCallbackBrowser(),endpoints));tokens.SetTransient("synthetic-token",DateTimeOffset.UtcNow.AddHours(1));
        return new(http,tokens,endpoints,new GoogleUploadSessionStore(paths));
    }

    private async Task<(CommitApi Api,GoogleDriveImmutableCloudStore Store,RemoteCommit Commit,string Id,byte[] Bytes)> CommitFixture()
    {
        var game=Guid.NewGuid();var commit=new RemoteCommit{GameId=game,SaveSetId=CloudIdentity.SaveSetId(game),CommitId=Guid.NewGuid().ToString("N"),PackageId=Guid.NewGuid().ToString("N"),OperationId=Guid.NewGuid(),DeviceId=Guid.NewGuid()};
        var bytes=JsonSerializer.SerializeToUtf8Bytes(commit);var path=Path.Combine(root,"commit.json");Directory.CreateDirectory(root);await File.WriteAllBytesAsync(path,bytes);
        var properties=new Dictionary<string,string>{{"gshType","commit"},{"gshGame",game.ToString("N")},{"gshSaveSet",commit.SaveSetId.ToString("N")},{"gshCommit",commit.CommitId},{"gshPackage",commit.PackageId},{"gshParent","initial"},{"gshSchema","12"}};
        var api=new CommitApi();var item=await api.Inner.UploadAsync(new(commit.OperationId,"commits","commit.json",path,"application/json",properties));
        var store=new GoogleDriveImmutableCloudStore(api,null!,new SavePackageCodec(),new AppPaths(false,Path.Combine(root,"store")));
        var cache=typeof(GoogleDriveImmutableCloudStore).GetField("cache",BindingFlags.Instance|BindingFlags.NonPublic)!;
        ((IDictionary)cache.GetValue(store)!)[game]=Activator.CreateInstance(cache.FieldType.GetGenericArguments()[1],"data","state","commits","recovery","saves")!;
        return (api,store,commit,item.Id,bytes);
    }

    private async Task<(CommitApi Api,GoogleDriveImmutableCloudStore Store,SavePackageRecord Package,string Id,byte[] Bytes)> PackageFixture()
    {
        var source=Directory.CreateDirectory(Path.Combine(root,"source")).FullName;await File.WriteAllBytesAsync(Path.Combine(source,"slot.sav"),new byte[]{0,0xff,0x7f,0x13,0});
        var game=Guid.NewGuid();var codec=new SavePackageCodec();var package=await codec.CreateAsync(source,Path.Combine(root,"save.gshpack"),game,CloudIdentity.SaveSetId(game),Guid.NewGuid(),null,Guid.NewGuid());
        var bytes=await File.ReadAllBytesAsync(package.LocalPath);
        var properties=new Dictionary<string,string>{{"gshType","package"},{"gshGame",game.ToString("N")},{"gshSaveSet",package.SaveSetId.ToString("N")},{"gshPackage",package.PackageId},{"gshOperation",package.OperationId.ToString("N")},{"gshSha256",package.PackageHash},{"gshSchema","12"},{"userNote","preserve exactly"}};
        var api=new CommitApi();var item=await api.Inner.UploadAsync(new(package.OperationId,"data",package.PackageId+".gshpack",package.LocalPath,"application/json",properties));
        var store=new GoogleDriveImmutableCloudStore(api,null!,codec,new AppPaths(false,Path.Combine(root,"store")));
        var cache=typeof(GoogleDriveImmutableCloudStore).GetField("cache",BindingFlags.Instance|BindingFlags.NonPublic)!;
        ((IDictionary)cache.GetValue(store)!)[game]=Activator.CreateInstance(cache.FieldType.GetGenericArguments()[1],"data","state","commits","recovery","saves")!;
        return (api,store,package,item.Id,bytes);
    }

    private sealed class Handler(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> respond):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){Assert.True(request.RequestUri!.IsLoopback);return respond(request,ct);}
    }

    private sealed class CommitApi:IGoogleDriveApi,IGoogleDriveCasApi
    {
        public FakeGoogleDriveApi Inner{get;}=new();public Func<Task>? AfterList;public int ConditionalWrites;
        public async Task<IReadOnlyList<GoogleDriveItem>> ListAsync(string? parent,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default){var items=await Inner.ListAsync(parent,properties,ct);var hook=AfterList;AfterList=null;if(hook is not null)await hook();return items;}
        public Task<GoogleDriveItem?> GetAsync(string id,CancellationToken ct=default)=>Inner.GetAsync(id,ct);
        public Task<byte[]> DownloadAsync(string id,CancellationToken ct=default)=>Inner.DownloadAsync(id,ct);
        public async Task<string> ReadETagAsync(string id,CancellationToken ct)=>(await Inner.GetAsync(id,ct))!.ETag!;
        public Task<GoogleDriveIdentity> GetIdentityAsync(CancellationToken ct=default)=>Inner.GetIdentityAsync(ct);
        public Task<GoogleDriveItem> CreateFolderAsync(string parent,string name,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)=>Inner.CreateFolderAsync(parent,name,properties,ct);
        public Task<GoogleDriveItem> UploadAsync(GoogleDriveUploadRequest request,CancellationToken ct=default)=>Inner.UploadAsync(request,ct);
        public Task DeleteAsync(string id,CancellationToken ct=default)=>Inner.DeleteAsync(id,ct);
        public Task<GoogleDriveItem> UpdateContentAsync(string id,ReadOnlyMemory<byte> bytes,string mime,string? etag,CancellationToken ct=default)=>Inner.UpdateContentAsync(id,bytes,mime,etag,ct);
        public Task<GoogleDriveItem> UpdateMetadataAsync(string id,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)=>Inner.UpdateMetadataAsync(id,properties,ct);
        public Task<GoogleDriveItem> MoveAsync(string id,string parent,string name,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)=>Inner.MoveAsync(id,parent,name,properties,ct);
        public async Task WriteConditionalAsync(string id,byte[] content,IReadOnlyDictionary<string,string> properties,string etag,CancellationToken ct)
        {
            var mime=properties.GetValueOrDefault("gshType") is "package" or "orphan-package"?"application/octet-stream":"application/json";
            var updated=await Inner.UpdateContentAsync(id,content,mime,etag,ct);
            Inner.RestorePayload((updated with{MimeType=mime,AppProperties=new Dictionary<string,string>(properties)},content));ConditionalWrites++;
        }
        public Task<GoogleDriveItem> EnsureStateSlotAsync(string folder,IReadOnlyDictionary<string,string> properties,CancellationToken ct)=>throw new NotSupportedException();
    }
}
