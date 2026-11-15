using System.Collections;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DriveAdversarialConcurrencyTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-drive-adversarial-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory]
    [InlineData(0,false)]
    [InlineData(1,false)]
    [InlineData(0,true)]
    [InlineData(1,true)]
    public async Task TwoPcsReachPublicationWithTheSameRevisionAndPreserveTheLosingBranch(int winner,bool loseReply)
    {
        var (f,devices,operations,initial)=await Prepare();
        var release=new[]{new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)};
        for(var i=0;i<2;i++){devices[i].Api.StateEntered=new(TaskCreationOptions.RunContinuationsAsynchronously);devices[i].Api.StateRelease=release[i].Task;}
        if(loseReply)devices[winner].Api.Fault="after-state";
        using var bound=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var tasks=devices.Select(d=>d.Engine().ProcessRemoteQueueAsync(bound.Token)).ToArray();
        try
        {
            await Task.WhenAll(devices.Select(d=>d.Api.StateEntered!.Task)).WaitAsync(TimeSpan.FromSeconds(10));
            release[winner].TrySetResult();await tasks[winner];release[1-winner].TrySetResult();await tasks[1-winner];
        }
        finally{foreach(var signal in release)signal.TrySetResult();}
        await Verify(f,devices,operations,initial,winner);
        if(loseReply)Assert.True(devices[winner].Api.FaultConsumed);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task CancellationAtTwoSimultaneousPublicationsConvergesAfterRestart(int cancelMask)
    {
        var (f,devices,operations,initial)=await Prepare();
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        for(var i=0;i<2;i++){devices[i].Api.StateEntered=new(TaskCreationOptions.RunContinuationsAsynchronously);devices[i].Api.StateRelease=release.Task;}
        using var first=new CancellationTokenSource(TimeSpan.FromSeconds(20));using var second=new CancellationTokenSource(TimeSpan.FromSeconds(20));var cancellation=new[]{first,second};
        var tasks=Enumerable.Range(0,2).Select(i=>devices[i].Engine().ProcessRemoteQueueAsync(cancellation[i].Token)).ToArray();
        try
        {
            await Task.WhenAll(devices.Select(d=>d.Api.StateEntered!.Task)).WaitAsync(TimeSpan.FromSeconds(10));
            for(var i=0;i<2;i++)if((cancelMask&(1<<i))!=0)cancellation[i].Cancel();
            release.TrySetResult();await Task.WhenAll(tasks);
        }
        finally{release.TrySetResult();}
        foreach(var device in devices){device.Clock.Advance(TimeSpan.FromHours(3));await device.Engine().RecoverAsync();}
        var remote=(await devices[0].Store.ReadStateAsync(f.Game))!;var winner=Array.FindIndex(operations,o=>o.CommitId==remote.CurrentCommitId);Assert.InRange(winner,0,1);
        await Verify(f,devices,operations,initial,winner);
    }

    private async Task<(Fixture Fixture,Device[] Devices,CloudSyncOperation[] Operations,RemoteCloudState Initial)> Prepare()
    {
        var f=await Fixture.Create(root);var devices=new[]{await f.Device("A"),await f.Device("B")};await devices[0].Initialize();
        Assert.True((await devices[1].Engine().PrepareForPlayAsync(f.Game)).Success);var set=(await devices[1].Repository.GetSaveSetAsync(f.Game,devices[1].Paths.CurrentDeviceId))!;Assert.True((await devices[1].Engine().CompleteSessionAsync(f.Game,set.ActiveSessionId!.Value)).Success);
        var initial=(await devices[0].Store.ReadStateAsync(f.Game))!;
        var operations=new[]{await devices[0].Seal("branch-A"),await devices[1].Seal("branch-B")};return(f,devices,operations,initial);
    }

    private static async Task Verify(Fixture f,Device[] devices,CloudSyncOperation[] operations,RemoteCloudState initial,int winner)
    {
        var remote=(await devices[0].Store.ReadStateAsync(f.Game))!;Assert.Equal(operations[winner].CommitId,remote.CurrentCommitId);Assert.Equal(initial.CurrentCommitId,remote.PreviousCommitId);
        Assert.Equal(CloudOperationStage.Completed,(await devices[winner].Repository.GetOperationAsync(operations[winner].OperationId))!.Stage);
        Assert.Equal(CloudOperationStage.Blocked,(await devices[1-winner].Repository.GetOperationAsync(operations[1-winner].OperationId))!.Stage);Assert.Single(await devices[1-winner].Repository.GetOpenConflictsAsync(f.Game));
        for(var i=0;i<2;i++)
        {
            Assert.Equal(i==0?"branch-A":"branch-B",await File.ReadAllTextAsync(devices[i].Save));Assert.True(File.Exists(PackagePath(devices[i],operations[i])));
            Assert.Single(f.Server.Inner.Items,x=>x.AppProperties.GetValueOrDefault("gshType")=="package"&&x.AppProperties.GetValueOrDefault("gshPackage")==operations[i].PackageId);
            Assert.Single(await devices[i].Store.ListCommitsAsync(f.Game),x=>x.CommitId==operations[i].CommitId);
        }
        var third=await f.Device("C");var play=await third.Engine().PrepareForPlayAsync(f.Game);Assert.True(play.Success,play.Message);Assert.Equal(winner==0?"branch-A":"branch-B",await File.ReadAllTextAsync(third.Save));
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
        public bool Offline=false;public string? Fault;public bool FaultConsumed;
        public TaskCompletionSource? StateEntered;public Task? StateRelease;private bool stateHookConsumed;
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
        public async Task WriteConditionalAsync(string id,byte[] bytes,IReadOnlyDictionary<string,string> props,string etag,CancellationToken ct)
        {
            if(!stateHookConsumed&&StateEntered is not null){stateHookConsumed=true;StateEntered.TrySetResult();await StateRelease!.WaitAsync(ct);}
            await Call("state",async()=>{await server.Inner.UpdateContentAsync(id,bytes,"application/json",etag,ct);await server.Inner.UpdateMetadataAsync(id,props,ct);},ct);
        }
        public Task<GoogleDriveItem> EnsureStateSlotAsync(string folder,IReadOnlyDictionary<string,string> props,CancellationToken ct)=>Call("slot",async()=>
        {var existing=await server.Inner.ListAsync(folder,props,ct);if(existing.Count>0)return Assert.Single(existing);var path=server.Temp("null");return await server.Inner.UploadAsync(new(Guid.NewGuid(),folder,"state.json",path,"application/json",props),ct);},ct);
        public Task DeleteConditionalAsync(string id,string etag,CancellationToken ct)=>Call("delete-cas",async()=>{var item=await server.Inner.GetAsync(id,ct);if(item is not null&&item.ETag!=etag)throw Precondition();await server.Inner.DeleteAsync(id,ct);},ct);
        public Task PatchMetadataConditionalAsync(string id,IReadOnlyDictionary<string,string?> changes,string etag,CancellationToken ct)=>Call("metadata-cas",async()=>
        {var item=(await server.Inner.GetAsync(id,ct))??throw new FileNotFoundException(id);if(item.ETag!=etag)throw Precondition();var props=new Dictionary<string,string>(item.AppProperties);foreach(var entry in changes)if(entry.Value is null)props.Remove(entry.Key);else props[entry.Key]=entry.Value;await server.Inner.UpdateMetadataAsync(id,props,ct);},ct);
        private static GoogleDriveApiException Precondition()=>new(SaveSyncErrorCode.GenerationMismatch,"synthetic CAS race",System.Net.HttpStatusCode.PreconditionFailed);
    }
}
