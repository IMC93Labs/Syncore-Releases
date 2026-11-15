using SynCore.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DriveSelfHealLocalFirstTests : IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-self-heal-"+Guid.NewGuid().ToString("N"));

    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact]
    public async Task MissingManagedRemoteReferenceKeepsHealthyLocalProtectionPlayable()
    {
        var fixture=await CreateAsync(new MissingLeaseStore());
        var result=await fixture.Engine.PrepareForPlayAsync(fixture.Game);
        var saved=await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId);
        Assert.True(result.Success,result.Message);Assert.True(result.CanPlay);Assert.Equal(CloudEngineState.OfflinePending,result.State);Assert.True(saved!.RemoteRepairPending);
    }

    [Fact]
    public async Task PermanentManualRecoveryFailureIsDeferredOnlyOnce()
    {
        var remote=new MissingManualPackageStore();var fixture=await CreateAsync(remote,resilient:true);
        await fixture.Engine.BackfillManualRecoveryAsync();await fixture.Engine.BackfillManualRecoveryAsync();
        var saved=await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId);
        Assert.True(saved!.ManualRecoveryPending);Assert.False(saved.RemoteRepairPending);Assert.Equal(1,remote.OpenCalls);
    }

    private async Task<Fixture> CreateAsync(IImmutableCloudStore remote,bool resilient=false)
    {
        var game=Guid.NewGuid();var paths=new AppPaths(false,Path.Combine(root,game.ToString("N")));var db=new SqliteDatabase(paths);await db.InitializeAsync();var repository=new CloudStateRepository(db);var active=Path.Combine(paths.CloudGamesDirectory,game.ToString("N"),"Active");Directory.CreateDirectory(active);await File.WriteAllTextAsync(Path.Combine(active,"save.dat"),"safe");
        await repository.UpsertSaveSetAsync(new GameSaveSet{Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.Synced,HasValidLocalCopy=true,ResilientActivationVerified=resilient,CurrentPackageId=resilient?"current":null,Sources=[new SaveSource{SaveSetId=CloudIdentity.SaveSetId(game),OriginalPath=active,ActivePath=active,Verified=true,JunctionRequired=false}]});
        return new(game,paths,repository,new ResilientCloudEngine(repository,new DurableCloudJournalStore(paths),new StableSnapshotService(),new SavePackageCodec(),remote,paths,new AuditTrailService(paths,db)));
    }

    private sealed record Fixture(Guid Game,AppPaths Paths,CloudStateRepository Repository,ResilientCloudEngine Engine);
    private abstract class Store : IImmutableCloudStore
    {
        protected static Task<T> Missing<T>()=>Task.FromException<T>(new FileNotFoundException("Recurso gestionado ausente en Google Drive."));
        public virtual Task<RemoteCloudState?> ReadStateAsync(Guid gameId,CancellationToken ct=default)=>Task.FromResult<RemoteCloudState?>(null);
        public virtual Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid gameId,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<RemoteCommit>>([]);
        public Task PutPackageAsync(SavePackageRecord package,CancellationToken ct=default)=>Missing<bool>();public virtual Task<Stream> OpenPackageAsync(Guid gameId,string packageId,CancellationToken ct=default)=>Missing<Stream>();public Task PutCommitAsync(RemoteCommit commit,CancellationToken ct=default)=>Missing<bool>();public Task WriteStateAsync(RemoteCloudState state,CancellationToken ct=default)=>Missing<bool>();
        public virtual Task<SessionLease?> ReadLeaseAsync(Guid gameId,CancellationToken ct=default)=>Task.FromResult<SessionLease?>(null);public Task WriteLeaseAsync(SessionLease lease,CancellationToken ct=default)=>Missing<bool>();public Task<IReadOnlyList<string>> CollectGarbageAsync(Guid gameId,IReadOnlySet<string> retained,DateTimeOffset olderThan,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<string>>([]);
        public virtual Task<bool> IsManualRecoveryCurrentAsync(Guid gameId,string current,string? previous,CancellationToken ct=default)=>Task.FromResult(false);
    }
    private sealed class MissingLeaseStore:Store{public override Task<SessionLease?> ReadLeaseAsync(Guid gameId,CancellationToken ct=default)=>Missing<SessionLease?>();}
    private sealed class MissingManualPackageStore:Store
    {
        public int OpenCalls{get;private set;}
        public override Task<RemoteCloudState?> ReadStateAsync(Guid gameId,CancellationToken ct=default)=>Task.FromResult<RemoteCloudState?>(new(){GameId=gameId,SaveSetId=CloudIdentity.SaveSetId(gameId),CurrentPackageId="current"});
        public override Task<Stream> OpenPackageAsync(Guid gameId,string packageId,CancellationToken ct=default){OpenCalls++;return Missing<Stream>();}
    }
}
