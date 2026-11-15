using System.Collections;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DriveSimulationEngineTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-drive-simulation-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory]
    [InlineData("before-package")]
    [InlineData("after-package")]
    [InlineData("before-commit")]
    [InlineData("after-commit")]
    [InlineData("before-state")]
    [InlineData("after-state")]
    public async Task LostResponsesAndDisconnectsKeepOneImmutableGenerationAndConvergeAfterRestart(string fault)
    {
        var f=await Fixture.Create(root);var a=await f.Device("A");await a.Initialize();
        var initial=(await a.Store.ReadStateAsync(f.Game))!;var operation=await a.Seal("progress-B");
        a.Api.Fault=fault;await a.Engine().ProcessRemoteQueueAsync();Assert.True(a.Api.FaultConsumed);
        Assert.Equal("progress-B",await File.ReadAllTextAsync(a.Save));Assert.True(File.Exists(PackagePath(a,operation)));
        var original=Hash(await File.ReadAllBytesAsync(PackagePath(a,operation)));
        for(var retry=0;retry<4&&(await a.Repository.GetOperationAsync(operation.OperationId))!.Stage!=CloudOperationStage.Completed;retry++)
        {a.Clock.Advance(TimeSpan.FromHours(3));await a.Engine().RecoverAsync();}
        Assert.Equal(CloudOperationStage.Completed,(await a.Repository.GetOperationAsync(operation.OperationId))!.Stage);
        Assert.Empty(await a.Repository.GetIncompleteOperationsAsync());Assert.Equal(original,Hash(await File.ReadAllBytesAsync(PackagePath(a,operation))));
        var state=(await a.Store.ReadStateAsync(f.Game))!;Assert.Equal(operation.CommitId,state.CurrentCommitId);Assert.Equal(initial.CurrentCommitId,state.PreviousCommitId);
        Assert.Single(f.Server.Inner.Items,x=>x.AppProperties.GetValueOrDefault("gshType")=="package"&&x.AppProperties.GetValueOrDefault("gshPackage")==operation.PackageId);
        Assert.Single(await a.Store.ListCommitsAsync(f.Game),x=>x.CommitId==operation.CommitId);
        var b=await f.Device("B");Assert.True((await b.Engine().PrepareForPlayAsync(f.Game)).Success);Assert.Equal("progress-B",await File.ReadAllTextAsync(b.Save));
    }

    [Theory]
    [InlineData(71)]
    [InlineData(911)]
    [InlineData(4203)]
    [InlineData(8108)]
    public async Task AlternatingTwoPcsWithSeededNetworkFailuresRetainTheExactPublishedTree(int seed)
    {
        var f=await Fixture.Create(root);var devices=new[]{await f.Device("A"),await f.Device("B")};await devices[0].Initialize();
        var random=new Random(seed);var faults=new[]{"before-package","after-package","before-commit","after-commit","before-state","after-state"};
        for(var generation=0;generation<6;generation++)
        {
            var d=devices[generation%2];var play=await d.Engine().PrepareForPlayAsync(f.Game);Assert.True(play.Success,play.Message);
            var content=$"seed={seed};generation={generation}";await File.WriteAllTextAsync(d.Save,content);
            var bytes=new byte[2048+random.Next(2048)];random.NextBytes(bytes);await File.WriteAllBytesAsync(Path.Combine(d.Active,"profile.bin"),bytes);
            var state=(await d.Repository.GetSaveSetAsync(f.Game,d.Paths.CurrentDeviceId))!;
            Assert.True((await d.Engine().SealSessionForBackgroundAsync(f.Game,state.ActiveSessionId!.Value)).Success);
            var operation=Assert.Single(await d.Repository.GetIncompleteOperationsAsync());d.Api.FaultConsumed=false;d.Api.Fault=faults[random.Next(faults.Length)];
            await d.Engine().ProcessRemoteQueueAsync();Assert.True(d.Api.FaultConsumed);
            for(var retry=0;retry<4&&(await d.Repository.GetOperationAsync(operation.OperationId))!.Stage!=CloudOperationStage.Completed;retry++)
            {d.Clock.Advance(TimeSpan.FromHours(3));await d.Engine().RecoverAsync();}
            Assert.Equal(CloudOperationStage.Completed,(await d.Repository.GetOperationAsync(operation.OperationId))!.Stage);
            Assert.Equal(content,await File.ReadAllTextAsync(d.Save));Assert.Equal(bytes,await File.ReadAllBytesAsync(Path.Combine(d.Active,"profile.bin")));
            var remote=(await d.Store.ReadStateAsync(f.Game))!;Assert.Equal(operation.PackageId,remote.CurrentPackageId);
            var download=Path.Combine(d.Paths.TempDirectory,"remote-check-"+Guid.NewGuid().ToString("N")+".gshpack");
            await using(var input=await d.Store.OpenPackageAsync(f.Game,remote.CurrentPackageId!))await using(var output=File.Create(download))await input.CopyToAsync(output);
            var extraction=Path.Combine(d.Paths.TempDirectory,"exact-check-"+Guid.NewGuid().ToString("N"));await f.Codec.ExtractVerifiedAsync(download,extraction,f.Game,CloudIdentity.SaveSetId(f.Game));
            Assert.Equal(content,await File.ReadAllTextAsync(Path.Combine(extraction,"slot.sav")));Assert.Equal(bytes,await File.ReadAllBytesAsync(Path.Combine(extraction,"profile.bin")));
            Assert.Empty(await d.Repository.GetIncompleteOperationsAsync());
        }
    }

    [Fact]
    public async Task TwoOfflinePcsProduceAVisibleConflictWithoutOverwritingEitherLocalTree()
    {
        var f=await Fixture.Create(root);var a=await f.Device("A");var b=await f.Device("B");await a.Initialize();
        Assert.True((await b.Engine().PrepareForPlayAsync(f.Game)).Success);var bSession=(await b.Repository.GetSaveSetAsync(f.Game,b.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;
        Assert.True((await b.Engine().CompleteSessionAsync(f.Game,bSession)).Success);
        var aOperation=await a.Seal("offline-A");var bOperation=await b.Seal("offline-B");a.Api.Offline=true;b.Api.Offline=true;
        await a.Engine().ProcessRemoteQueueAsync();await b.Engine().ProcessRemoteQueueAsync();Assert.Equal("offline-A",await File.ReadAllTextAsync(a.Save));Assert.Equal("offline-B",await File.ReadAllTextAsync(b.Save));
        a.Api.Offline=false;b.Api.Offline=false;a.Clock.Advance(TimeSpan.FromHours(3));b.Clock.Advance(TimeSpan.FromHours(3));
        await a.Engine().ProcessRemoteQueueAsync();var winner=(await a.Store.ReadStateAsync(f.Game))!;await b.Engine().ProcessRemoteQueueAsync();
        Assert.Equal(aOperation.CommitId,winner.CurrentCommitId);Assert.Equal(winner.CurrentCommitId,(await b.Store.ReadStateAsync(f.Game))!.CurrentCommitId);
        Assert.Equal(CloudOperationStage.Blocked,(await b.Repository.GetOperationAsync(bOperation.OperationId))!.Stage);Assert.Single(await b.Repository.GetOpenConflictsAsync(f.Game));
        Assert.Equal("offline-A",await File.ReadAllTextAsync(a.Save));Assert.Equal("offline-B",await File.ReadAllTextAsync(b.Save));
        Assert.True(File.Exists(PackagePath(a,aOperation)));Assert.True(File.Exists(PackagePath(b,bOperation)));
    }

    private static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    private static string PackagePath(Device d,CloudSyncOperation op)=>Path.Combine(d.Paths.CloudPackageDirectory,op.OperationId.ToString("N")+".gshpack");

    private sealed record Fixture(string Root,Guid Game,SavePackageCodec Codec,Server Server)
    {
        public static Task<Fixture> Create(string root){Directory.CreateDirectory(root);return Task.FromResult(new Fixture(root,Guid.NewGuid(),new(),new(root)));}
        public async Task<Device> Device(string name)
        {
            var paths=new AppPaths(false,Path.Combine(Root,name),deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var repository=new CloudStateRepository(db);
            var active=Directory.CreateDirectory(Path.Combine(paths.CloudGamesDirectory,Game.ToString("N"),"ActiveSave")).FullName;await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"initial-A");
            await repository.UpsertSaveSetAsync(new(){Id=CloudIdentity.SaveSetId(Game),GameId=Game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new(){SaveSetId=CloudIdentity.SaveSetId(Game),ActivePath=active,OriginalPath=@"%APPDATA%\SYNCORE-DriveSimulation-Synthetic\Save",Verified=true}]});
            var credentials=new MemoryCredentialStore();await credentials.SaveCredentialAsync(new(){RootFolderId="synthetic-root",AccountId="fake-account",RefreshToken="synthetic",AuthorizedUtc=DateTimeOffset.UtcNow});
            var api=new Endpoint(Server);var store=new GoogleDriveImmutableCloudStore(api,credentials,Codec,paths);var field=typeof(GoogleDriveImmutableCloudStore).GetField("cache",BindingFlags.NonPublic|BindingFlags.Instance)!;
            ((IDictionary)field.GetValue(store)!)[Game]=Activator.CreateInstance(field.FieldType.GetGenericArguments()[1],new object[]{"data","state","commits","recovery","saves"})!;
            return new(this,paths,db,repository,store,api,active,new());
        }
    }
    private sealed record Device(Fixture Fixture,AppPaths Paths,SqliteDatabase Database,CloudStateRepository Repository,GoogleDriveImmutableCloudStore Store,Endpoint Api,string Active,RepairTestClock Clock)
    {
        public string Save=>Path.Combine(Active,"slot.sav");
        public ResilientCloudEngine Engine()=>new(Repository,new(Paths),new(),Fixture.Codec,Store,Paths,new AuditTrailService(Paths,Database),repairClock:Clock);
        public async Task Initialize(){var result=await Engine().ProtectInitialAsync(Fixture.Game);Assert.True(result.Success,result.Message);}
        public async Task<CloudSyncOperation> Seal(string content)
        {
            var result=await Engine().PrepareForPlayLocalAsync(Fixture.Game);Assert.True(result.Success,result.Message);await File.WriteAllTextAsync(Save,content);
            var set=(await Repository.GetSaveSetAsync(Fixture.Game,Paths.CurrentDeviceId))!;Assert.True((await Engine().SealSessionForBackgroundAsync(Fixture.Game,set.ActiveSessionId!.Value)).Success);
            return Assert.Single(await Repository.GetIncompleteOperationsAsync());
        }
    }
    private sealed class Server(string root)
    {
        public readonly FakeGoogleDriveApi Inner=new();public readonly SemaphoreSlim Gate=new(1,1);
        public string Temp(string text){var file=Path.Combine(root,Guid.NewGuid().ToString("N")+".json");File.WriteAllText(file,text);return file;}
    }
    private sealed class Endpoint(Server server):IGoogleDriveApi,IGoogleDriveCasApi,IGoogleDriveConditionalMetadataApi,IGoogleDriveContentCopyApi,IGoogleDriveConditionalDeleteApi
    {
        public bool Offline;public string? Fault;public bool FaultConsumed;
        private async Task<T> Call<T>(string kind,Func<Task<T>> action,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();if(Offline)throw new HttpRequestException("synthetic disconnection");
            if(Fault=="before-"+kind){Fault=null;FaultConsumed=true;throw new HttpRequestException("synthetic request not delivered: "+kind);}
            T value;await server.Gate.WaitAsync(ct);try{value=await action();}finally{server.Gate.Release();}
            if(Fault=="after-"+kind){Fault=null;FaultConsumed=true;throw new HttpRequestException("synthetic response lost after durable mutation: "+kind);}
            return value;
        }
        private Task Call(string kind,Func<Task> action,CancellationToken ct)=>Call(kind,async()=>{await action();return true;},ct);
        public Task<GoogleDriveIdentity> GetIdentityAsync(CancellationToken ct=default)=>Call("identity",()=>server.Inner.GetIdentityAsync(ct),ct);
        public Task<GoogleDriveItem?> GetAsync(string id,CancellationToken ct=default)=>Call("get",()=>server.Inner.GetAsync(id,ct),ct);
        public Task<IReadOnlyList<GoogleDriveItem>> ListAsync(string? parent,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)=>Call("list",()=>server.Inner.ListAsync(parent,props,ct),ct);
        public Task<byte[]> DownloadAsync(string id,CancellationToken ct=default)=>Call("download",()=>server.Inner.DownloadAsync(id,ct),ct);
        public Task<GoogleDriveItem> CreateFolderAsync(string parent,string name,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)=>Call("folder",()=>server.Inner.CreateFolderAsync(parent,name,props,ct),ct);
        public Task<GoogleDriveItem> UploadAsync(GoogleDriveUploadRequest request,CancellationToken ct=default)=>Call(request.AppProperties.GetValueOrDefault("gshType") switch{"package"=>"package","commit"=>"commit",_=>"upload"},()=>server.Inner.UploadAsync(request,ct),ct);
        public Task DeleteAsync(string id,CancellationToken ct=default)=>Call("delete",()=>server.Inner.DeleteAsync(id,ct),ct);
        public Task<GoogleDriveItem> UpdateContentAsync(string id,ReadOnlyMemory<byte> bytes,string mime,string? etag,CancellationToken ct=default)=>Call("content",()=>server.Inner.UpdateContentAsync(id,bytes,mime,etag,ct),ct);
        public Task<GoogleDriveItem> UpdateMetadataAsync(string id,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)=>Call("metadata",()=>server.Inner.UpdateMetadataAsync(id,props,ct),ct);
        public Task<GoogleDriveItem> MoveAsync(string id,string parent,string name,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)=>Call("move",()=>server.Inner.MoveAsync(id,parent,name,props,ct),ct);
        public Task<GoogleDriveItem> CopyAsync(string id,string parent,string name,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)=>Call("copy",()=>server.Inner.CopyAsync(id,parent,name,props,ct),ct);
        public Task<string> ReadETagAsync(string id,CancellationToken ct)=>Call("etag",async()=>(await server.Inner.GetAsync(id,ct))?.ETag??throw new FileNotFoundException(id),ct);
        public Task WriteConditionalAsync(string id,byte[] bytes,IReadOnlyDictionary<string,string> props,string etag,CancellationToken ct)=>Call("state",async()=>{await server.Inner.UpdateContentAsync(id,bytes,"application/json",etag,ct);await server.Inner.UpdateMetadataAsync(id,props,ct);},ct);
        public Task<GoogleDriveItem> EnsureStateSlotAsync(string folder,IReadOnlyDictionary<string,string> props,CancellationToken ct)=>Call("slot",async()=>
        {var existing=await server.Inner.ListAsync(folder,props,ct);if(existing.Count>0)return Assert.Single(existing);var path=server.Temp("null");return await server.Inner.UploadAsync(new(Guid.NewGuid(),folder,"state.json",path,"application/json",props),ct);},ct);
        public Task DeleteConditionalAsync(string id,string etag,CancellationToken ct)=>Call("delete-cas",async()=>{var item=await server.Inner.GetAsync(id,ct);if(item is not null&&item.ETag!=etag)throw Precondition();await server.Inner.DeleteAsync(id,ct);},ct);
        public Task PatchMetadataConditionalAsync(string id,IReadOnlyDictionary<string,string?> changes,string etag,CancellationToken ct)=>Call("metadata-cas",async()=>
        {var item=(await server.Inner.GetAsync(id,ct))??throw new FileNotFoundException(id);if(item.ETag!=etag)throw Precondition();var props=new Dictionary<string,string>(item.AppProperties);foreach(var entry in changes)if(entry.Value is null)props.Remove(entry.Key);else props[entry.Key]=entry.Value;await server.Inner.UpdateMetadataAsync(id,props,ct);},ct);
        private static GoogleDriveApiException Precondition()=>new(SaveSyncErrorCode.GenerationMismatch,"synthetic CAS race",System.Net.HttpStatusCode.PreconditionFailed);
    }
}
