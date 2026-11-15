using System.Collections;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class AutoRecoveryFlowEngineTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-recovery-flow-engine-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory]
    [InlineData(false,false,null)]
    [InlineData(true,false,null)]
    [InlineData(false,true,null)]
    [InlineData(false,false,"current")]
    [InlineData(false,false,"previous")]
    public async Task BackgroundRepairClosesItsPendingFlagWithoutRestoringOverLocalProgress(bool playing,bool missingSource,string? changedHead)
    {
        var f=await Fixture.Create(root);var d=await f.Device("A");await d.Initialize();HeadView? view=null;IImmutableCloudStore? remote=null;if(changedHead is not null){var wrapped=DispatchProxy.Create<IRepairableRemote,HeadView>();view=(HeadView)(object)wrapped;view.Inner=d.Store;view.Change=changedHead;remote=wrapped;}var engine=d.Engine(remote);await engine.BackfillManualRecoveryAsync();var before=(await d.Store.ReadStateAsync(f.Game))!;
        var exact=Path.Combine(root,"exact-B");Directory.CreateDirectory(exact);await File.WriteAllTextAsync(Path.Combine(exact,"slot.sav"),"remote-B");
        var operation=Guid.NewGuid();var package=await f.Codec.CreateAsync(exact,Path.Combine(d.Paths.CloudPackageDirectory,operation.ToString("N")+".gshpack"),f.Game,CloudIdentity.SaveSetId(f.Game),Guid.NewGuid(),before.CurrentCommitId,operation);
        await d.Repository.UpsertPackageAsync(package);var validation=await f.Codec.ValidateAsync(package.LocalPath,f.Game,package.SaveSetId);var m=validation.Manifest;
        var commit=new RemoteCommit{CommitId=m.CommitId,ParentCommitId=m.ParentCommitId,PackageId=m.PackageId,PackageHash=package.PackageHash,ManifestHash=m.ManifestHash,GameId=m.GameId,SaveSetId=m.SaveSetId,DeviceId=m.DeviceId,OperationId=m.OperationId,FileCount=m.FileCount,TotalBytes=m.TotalBytes,CreatedUtc=m.CreatedUtc};
        await d.Store.PutPackageAsync(package);await d.Store.PutCommitAsync(commit);await d.Store.WriteStateAsync(new(){Revision=before.Revision,GameId=f.Game,SaveSetId=package.SaveSetId,CurrentCommitId=commit.CommitId,CurrentPackageId=package.PackageId,PreviousCommitId=before.CurrentCommitId,PreviousPackageId=before.CurrentPackageId,OperationId=operation,Sequence=before.Sequence+1});
        var remoteFile=Assert.Single(f.Server.Inner.Items,x=>x.AppProperties.GetValueOrDefault("gshType")=="package"&&x.AppProperties.GetValueOrDefault("gshPackage")==package.PackageId);
        var bytes=await File.ReadAllBytesAsync(package.LocalPath);var damaged=bytes.ToArray();damaged[damaged.Length/2]^=0x5A;
        await f.Server.Inner.UpdateContentAsync(remoteFile.Id,damaged,remoteFile.MimeType,null);
        var launch=await engine.PrepareForPlayAsync(f.Game);Assert.True(launch.CanPlay,launch.Message);
        var detected=(await d.Repository.GetSaveSetAsync(f.Game,d.Paths.CurrentDeviceId))!;Assert.True(detected.RemoteRepairPending);var session=detected.ActiveSessionId!.Value;
        Assert.Equal("initial-A",await File.ReadAllTextAsync(d.Save));
        if(playing)
        {
            using var current=System.Diagnostics.Process.GetCurrentProcess();await engine.UpdateSessionProcessAsync(f.Game,session,"Flow-test",Environment.ProcessPath,current.Id,new DateTimeOffset(current.StartTime));
        }
        else Assert.True((await engine.CompleteSessionAsync(f.Game,session)).Success);
        var protectedLocal=(await d.Repository.GetSaveSetAsync(f.Game,d.Paths.CurrentDeviceId))!;
        if(missingSource)File.Delete(package.LocalPath);
        var changes=new List<Guid>();engine.RecoveryStateChanged+=ids=>changes.AddRange(ids);
        await engine.ProcessDeferredHistoryAuditsAsync();await engine.BackfillManualRecoveryAsync();
        var after=(await d.Repository.GetSaveSetAsync(f.Game,d.Paths.CurrentDeviceId))!;
        Assert.Equal("initial-A",await File.ReadAllTextAsync(d.Save));Assert.Equal(protectedLocal.CurrentCommitId,after.CurrentCommitId);Assert.Equal(protectedLocal.CurrentPackageId,after.CurrentPackageId);
        Assert.Equal(protectedLocal.State,after.State);Assert.Equal(protectedLocal.ActiveSessionId,after.ActiveSessionId);
        if(missingSource){Assert.True(after.RemoteRepairPending);Assert.Equal(damaged,await f.Server.Inner.DownloadAsync(remoteFile.Id));return;}
        Assert.Equal(bytes,await f.Server.Inner.DownloadAsync(remoteFile.Id));
        if(view is not null)
        {
            Assert.True(after.RemoteRepairPending);Assert.True(view.Changes>0);view.Change=null;
            await engine.ProcessDeferredHistoryAuditsAsync();await engine.BackfillManualRecoveryAsync();after=(await d.Repository.GetSaveSetAsync(f.Game,d.Paths.CurrentDeviceId))!;
        }
        Assert.False(after.RemoteRepairPending);Assert.Null(after.RemoteRepairMessage);Assert.Contains(f.Game,changes);
        if(!playing){Assert.False(after.ManualRecoveryPending);Assert.True(await d.Store.IsManualRecoveryCurrentAsync(f.Game,package.PackageId,before.CurrentPackageId,after.Sources.Single().OriginalPath));}
        var writes=f.Server.Inner.Items.Count;await engine.ProcessDeferredHistoryAuditsAsync();await engine.BackfillManualRecoveryAsync();Assert.Equal(writes,f.Server.Inner.Items.Count);
    }

    public interface IRepairableRemote:IImmutableCloudStore,ICloudPackageRepairStore,ICloudRepairAuthorizationEpoch {}
    public class HeadView:DispatchProxy
    {
        public GoogleDriveImmutableCloudStore Inner=null!;public string? Change;public int Changes;private bool sawVerified;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            try{var result=method!.Invoke(Inner,args);return method.Name==nameof(IImmutableCloudStore.ReadStateAsync)?Observe((Task<RemoteCloudState?>)result!):result;}
            catch(TargetInvocationException error)when(error.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();throw;}
        }
        private async Task<RemoteCloudState?> Observe(Task<RemoteCloudState?> read)
        {
            var state=await read;if(state?.HistoryAuditState==HistoryAuditStage.Verified)sawVerified=true;
            if(sawVerified&&Change is not null&&state?.HistoryAuditState==HistoryAuditStage.Completed){if(Change=="current")state.CurrentPackageId="unvalidated-current";else state.PreviousPackageId="unvalidated-previous";Changes++;}
            return state;
        }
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
        public ResilientCloudEngine Engine(IImmutableCloudStore? remote=null)=>new(Repository,new(Paths),new(),Fixture.Codec,remote??Store,Paths,new AuditTrailService(Paths,Database),repairClock:Clock);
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
        public bool Offline=false;public string? Fault=null;public bool FaultConsumed;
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
