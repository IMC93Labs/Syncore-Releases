using System.Reflection;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class QueueAndLaunchAudit3Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-queue-launch-audit3-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact]
    public async Task ConcurrentQueueWorkersCannotBypassBackoffAfterTheFirstWorkerFails()
    {
        var f=await Fixture.Create(root);var operation=await f.Seal("B");
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Network.BeforeUpload=async _=>{entered.TrySetResult();await release.Task;throw new HttpRequestException("offline during upload");};
        var first=f.Engine().ProcessRemoteQueueAsync();await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second=f.Engine().ProcessRemoteQueueAsync();Assert.False(second.IsCompleted);release.TrySetResult();await Task.WhenAll(first,second).WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(1,f.Network.UploadCalls);Assert.Equal(CloudOperationStage.Interrupted,(await f.Repository.GetOperationAsync(operation.OperationId))!.Stage);
        var retries=new CloudRepairRetryJournal(Path.Combine(f.Paths.CloudJournalDirectory,"repair-retries"),f.Clock);
        Assert.Equal(1,(await retries.ReadAsync("queue:"+operation.OperationId))!.Attempts);
        f.Network.BeforeUpload=null;f.Clock.Advance(TimeSpan.FromMinutes(121));await f.Engine().ProcessRemoteQueueAsync();
        Assert.Equal(CloudOperationStage.Completed,(await f.Repository.GetOperationAsync(operation.OperationId))!.Stage);
    }

    [Fact]
    public async Task ALocallySealingPackageCannotBePublishedByTheBackgroundQueue()
    {
        var f=await Fixture.Create(root);var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine=f.Engine(new HoldAt(CloudFaultPoint.AfterPackage,entered,release));
        Assert.True((await engine.PrepareForPlayLocalAsync(f.Game)).Success);await File.WriteAllTextAsync(f.Save,"B");
        var session=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;
        var sealing=engine.SealSessionForBackgroundAsync(f.Game,session);await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var operation=Assert.Single(await f.Repository.GetIncompleteOperationsAsync());
        var queue=f.Engine().ProcessRemoteQueueAsync();
        try
        {
            Assert.Empty(await queue.WaitAsync(TimeSpan.FromSeconds(2)));
            Assert.Null((await f.Repository.GetOperationAsync(operation.OperationId))!.LocalSealCompletedUtc);Assert.Equal(0,f.Network.UploadCalls);
            Assert.Equal(session,(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!.ActiveSessionId);
        }
        finally{release.TrySetResult();await sealing.WaitAsync(TimeSpan.FromSeconds(5));await queue.WaitAsync(TimeSpan.FromSeconds(5));}
        Assert.True((await sealing).Success);await f.Engine().ProcessRemoteQueueAsync();Assert.Equal(CloudOperationStage.Completed,(await f.Repository.GetOperationAsync(operation.OperationId))!.Stage);
    }

    [Theory]
    [InlineData(CloudEngineState.DownloadPending)]
    [InlineData(CloudEngineState.RecoveryRequired)]
    [InlineData(CloudEngineState.Conflict)]
    public async Task LocalLaunchRevalidatesTheStateAfterWaitingForItsLock(CloudEngineState blocked)
    {
        var f=await Fixture.Create(root);var engine=f.Engine();var owner=await Lock(engine,f.Set);
        var launch=engine.PrepareForPlayLocalAsync(f.Game);Assert.False(launch.IsCompleted);
        var state=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;state.State=blocked;await f.Repository.UpsertSaveSetAsync(state);await owner.DisposeAsync();
        var result=await launch.WaitAsync(TimeSpan.FromSeconds(5));Assert.False(result.Success);Assert.False(result.CanPlay);
        Assert.Equal(blocked,(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!.State);Assert.Empty(await f.Repository.GetInterruptedSessionsAsync());Assert.Equal("A",await File.ReadAllTextAsync(f.Save));
    }

    [Fact]
    public async Task MissingSqliteSessionIsRebuiltFromItsVerifiedDurableJournal()
    {
        var f=await Fixture.Create(root);var operation=await f.Seal("B");
        await using(var connection=f.Database.CreateConnection())
        {
            await connection.OpenAsync();await using var command=connection.CreateCommand();command.CommandText="DELETE FROM CloudSessionJournals WHERE SessionId=$id";command.Parameters.AddWithValue("$id",operation.SessionId!.Value.ToString());Assert.Equal(1,await command.ExecuteNonQueryAsync());
        }
        await f.Engine().ProcessRemoteQueueAsync();Assert.NotNull(await f.Repository.GetSessionAsync(operation.SessionId!.Value));
        Assert.Equal(CloudOperationStage.Completed,(await f.Repository.GetOperationAsync(operation.OperationId))!.Stage);Assert.Equal("B",await File.ReadAllTextAsync(f.Save));
    }

    [Fact]
    public async Task OneUnreadableSessionCannotStopAnotherGamesUpload()
    {
        var f=await Fixture.Create(root);var bad=await f.Seal("B");var good=await f.AddOtherGame();
        await using(var connection=f.Database.CreateConnection())
        {
            await connection.OpenAsync();await using var command=connection.CreateCommand();command.CommandText="DELETE FROM CloudSessionJournals WHERE SessionId=$id";command.Parameters.AddWithValue("$id",bad.SessionId!.Value.ToString());Assert.Equal(1,await command.ExecuteNonQueryAsync());
        }
        var file=Path.Combine(f.Paths.CloudJournalDirectory,"sessions",bad.SessionId!.Value.ToString("N")+".json");await File.WriteAllTextAsync(file,"{damaged session");await File.WriteAllTextAsync(file+".previous","{damaged backup");
        var results=await f.Engine().ProcessRemoteQueueAsync();Assert.Contains(results,value=>value.Success&&value.PackageId==good.PackageId);
        Assert.Equal(CloudOperationStage.Completed,(await f.Repository.GetOperationAsync(good.OperationId))!.Stage);Assert.NotEqual(CloudOperationStage.Completed,(await f.Repository.GetOperationAsync(bad.OperationId))!.Stage);
        Assert.Equal("B",await File.ReadAllTextAsync(f.Save));Assert.Equal("{damaged session",await File.ReadAllTextAsync(file));
    }

    private static async Task<IAsyncDisposable> Lock(ResilientCloudEngine engine,Guid id)
    {
        var method=typeof(ResilientCloudEngine).GetMethod("AcquireLockAsync",BindingFlags.NonPublic|BindingFlags.Instance)!;
        var task=(Task)method.Invoke(engine,[id,".lock",CancellationToken.None])!;await task;
        return (IAsyncDisposable)task.GetType().GetProperty("Result")!.GetValue(task)!;
    }
    private sealed class HoldAt(CloudFaultPoint point,TaskCompletionSource entered,TaskCompletionSource release):ICloudFaultInjector
    {public async Task HitAsync(CloudFaultPoint value,Guid operation,CancellationToken ct=default){if(value==point){entered.TrySetResult();await release.Task.WaitAsync(ct);}}}
    private sealed class ThrowAt(CloudFaultPoint target):ICloudFaultInjector
    {public Task HitAsync(CloudFaultPoint point,Guid operationId,CancellationToken ct=default)=>point==target?Task.FromException(new IOException("shutdown at "+point)):Task.CompletedTask;}
    public class NetworkProxy:DispatchProxy
    {
        public IImmutableCloudStore Inner=null!;public bool Offline;public Func<RemoteCloudState,Task>? BeforeStateWrite;public Func<SavePackageRecord,Task>? BeforeUpload;public int UploadCalls;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(method!.Name==nameof(IImmutableCloudStore.PutPackageAsync)){UploadCalls++;if(BeforeUpload is not null)return BeforeUpload((SavePackageRecord)args![0]!);}
            if(Offline)throw new HttpRequestException("network disconnected");
            if(method!.Name==nameof(IImmutableCloudStore.WriteStateAsync)&&BeforeStateWrite is not null)return BeforeStateWrite((RemoteCloudState)args![0]!);
            try{return method!.Invoke(Inner,args);}catch(TargetInvocationException error)when(error.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();throw;}
        }
    }
    private sealed record Fixture(AppPaths Paths,CloudStateRepository Repository,SqliteDatabase Database,SavePackageCodec Codec,FileImmutableCloudStore Store,IImmutableCloudStore Remote,NetworkProxy Network,Guid Game,string Active,RepairTestClock Clock)
    {
        public Guid Set=>CloudIdentity.SaveSetId(Game);public string Save=>Path.Combine(Active,"slot.sav");
        public ResilientCloudEngine Engine(ICloudFaultInjector? fault=null)=>new(Repository,new(Paths),new(),Codec,Remote,Paths,new AuditTrailService(Paths,Database),fault,repairClock:Clock);
        public static async Task<Fixture> Create(string root)
        {
            var paths=new AppPaths(false,Path.Combine(root,Guid.NewGuid().ToString("N")),deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var repository=new CloudStateRepository(db);var codec=new SavePackageCodec();
            var store=new FileImmutableCloudStore(Path.Combine(paths.Root,"remote"),codec);var remote=DispatchProxy.Create<IImmutableCloudStore,NetworkProxy>();var network=(NetworkProxy)(object)remote;network.Inner=store;var game=Guid.NewGuid();var active=Directory.CreateDirectory(Path.Combine(paths.CloudGamesDirectory,game.ToString("N"),"ActiveSave")).FullName;
            var f=new Fixture(paths,repository,db,codec,store,remote,network,game,active,new());await File.WriteAllTextAsync(f.Save,"A");
            var baseline=await f.Package("A",null,paths.CurrentDeviceId);await repository.UpsertPackageAsync(baseline);await repository.UpsertCommitAsync(await f.Commit(baseline));await f.Publish(baseline);
            await repository.UpsertSaveSetAsync(new(){Id=f.Set,GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.Synced,BaseCommitId=baseline.CommitId,CurrentCommitId=baseline.CommitId,CurrentPackageId=baseline.PackageId,HasValidLocalCopy=true,RemoteProtocolVersion=RemoteProtocolVersion.ResilientPackageV2,LegacyMigrationState=LegacyMigrationState.ResilientActive,ResilientActivationVerified=true,Sources=[new(){SaveSetId=f.Set,ActivePath=active,OriginalPath=@"%APPDATA%\SYNCORE-QueueReplica-Synthetic",Verified=true}]});return f;
        }
        public async Task<CloudSyncOperation> Seal(string content)
        {
            var play=await Engine().PrepareForPlayLocalAsync(Game);Assert.True(play.Success,play.Message);await File.WriteAllTextAsync(Save,content);var session=(await Repository.GetSaveSetAsync(Game,Paths.CurrentDeviceId))!.ActiveSessionId!.Value;
            var result=await Engine().SealSessionForBackgroundAsync(Game,session);Assert.True(result.Success,result.Message);
            return (await Repository.GetIncompleteOperationsAsync()).Where(value=>value.PackageId==result.PackageId).Single();
        }
        public async Task<SavePackageRecord> Package(string content,string? parent,Guid device)
        {
            var temporary=Directory.CreateDirectory(Path.Combine(Paths.TempDirectory,Guid.NewGuid().ToString("N"))).FullName;await File.WriteAllTextAsync(Path.Combine(temporary,"slot.sav"),content);
            return await Codec.CreateAsync(temporary,Path.Combine(Paths.CloudPackageDirectory,Guid.NewGuid().ToString("N")+".gshpack"),Game,Set,device,parent,Guid.NewGuid());
        }
        public async Task<CloudSyncOperation> AddOtherGame()
        {
            var game=Guid.NewGuid();var set=CloudIdentity.SaveSetId(game);var active=Directory.CreateDirectory(Path.Combine(Paths.CloudGamesDirectory,game.ToString("N"),"ActiveSave")).FullName;await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"other-game");
            await Repository.UpsertSaveSetAsync(new(){Id=set,GameId=game,DeviceId=Paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new(){SaveSetId=set,ActivePath=active,OriginalPath=active,Verified=true}]});
            Assert.True((await Engine().PrepareForPlayLocalAsync(game)).Success);var session=(await Repository.GetSaveSetAsync(game,Paths.CurrentDeviceId))!.ActiveSessionId!.Value;
            Assert.True((await Engine().SealSessionForBackgroundAsync(game,session)).Success);
            return Assert.Single(await Repository.GetIncompleteOperationsAsync(),value=>value.GameId==game);
        }
        public async Task<RemoteCommit> Commit(SavePackageRecord package)
        {
            var validation=await Codec.ValidateAsync(package.LocalPath,Game,Set);var m=validation.Manifest;
            return new(){CommitId=m.CommitId,ParentCommitId=m.ParentCommitId,PackageId=m.PackageId,PackageHash=validation.PackageHash,ManifestHash=m.ManifestHash,GameId=Game,SaveSetId=Set,DeviceId=m.DeviceId,OperationId=m.OperationId,FileCount=m.FileCount,TotalBytes=m.TotalBytes,CreatedUtc=m.CreatedUtc};
        }
        public async Task Publish(SavePackageRecord package)
        {
            var previous=await Store.ReadStateAsync(Game);await Store.PutPackageAsync(package);await Store.PutCommitAsync(await Commit(package));
            await Store.WriteStateAsync(new(){GameId=Game,SaveSetId=Set,CurrentCommitId=package.CommitId,CurrentPackageId=package.PackageId,PreviousCommitId=previous?.CurrentCommitId,PreviousPackageId=previous?.CurrentPackageId,Sequence=(previous?.Sequence??0)+1,OperationId=package.OperationId,UpdatedUtc=DateTimeOffset.UtcNow});
        }
    }
}
