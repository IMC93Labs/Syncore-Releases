using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class VanishedRemoteHeadTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-vanished-head-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();try{Directory.Delete(root,true);}catch{}}

    // Returns a missing remote state on the Nth read after Arm(): the second read of an upload is the one made right before publishing.
    private sealed class VanishingStore(IImmutableCloudStore inner):IImmutableCloudStore
    {
        private int armedReads=-1;private int vanishOnRead;
        public void Arm(int onRead){armedReads=0;vanishOnRead=onRead;}
        public void Disarm()=>armedReads=-1;
        public Task<RemoteCloudState?> ReadStateAsync(Guid gameId,CancellationToken ct=default)
        {
            if(armedReads>=0&&++armedReads==vanishOnRead)return Task.FromResult<RemoteCloudState?>(null);
            return inner.ReadStateAsync(gameId,ct);
        }
        public Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid gameId,CancellationToken ct=default)=>inner.ListCommitsAsync(gameId,ct);
        public Task PutPackageAsync(SavePackageRecord package,CancellationToken ct=default)=>inner.PutPackageAsync(package,ct);
        public Task<Stream> OpenPackageAsync(Guid gameId,string packageId,CancellationToken ct=default)=>inner.OpenPackageAsync(gameId,packageId,ct);
        public Task PutCommitAsync(RemoteCommit commit,CancellationToken ct=default)=>inner.PutCommitAsync(commit,ct);
        public Task WriteStateAsync(RemoteCloudState state,CancellationToken ct=default)=>inner.WriteStateAsync(state,ct);
        public Task<SessionLease?> ReadLeaseAsync(Guid gameId,CancellationToken ct=default)=>inner.ReadLeaseAsync(gameId,ct);
        public Task WriteLeaseAsync(SessionLease lease,CancellationToken ct=default)=>inner.WriteLeaseAsync(lease,ct);
        public Task<IReadOnlyList<string>> CollectGarbageAsync(Guid gameId,IReadOnlySet<string> retainedPackageIds,DateTimeOffset olderThan,CancellationToken ct=default)=>inner.CollectGarbageAsync(gameId,retainedPackageIds,olderThan,ct);
    }

    [Fact]
    public async Task Remote_head_vanishing_during_upload_keeps_the_sealed_save_and_never_creates_a_conflict()
    {
        var game=Guid.NewGuid();var paths=new AppPaths(false,Path.Combine(root,"local"),deviceIdOverride:Guid.NewGuid());var db=new SqliteDatabase(paths);await db.InitializeAsync();var repo=new CloudStateRepository(db);
        var active=Directory.CreateDirectory(Path.Combine(root,"active")).FullName;var slot=Path.Combine(active,"slot.sav");await File.WriteAllTextAsync(slot,"A");
        await repo.UpsertSaveSetAsync(new GameSaveSet{Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new SaveSource{SaveSetId=CloudIdentity.SaveSetId(game),ActivePath=active,OriginalPath=active,Verified=true}]});
        var store=new VanishingStore(new FileImmutableCloudStore(Path.Combine(root,"remote"),new SavePackageCodec()));
        var engine=new ResilientCloudEngine(repo,new DurableCloudJournalStore(paths),new StableSnapshotService(),new SavePackageCodec(),store,paths,new AuditTrailService(paths,db));
        Assert.True((await engine.ProtectInitialAsync(game)).Success);Assert.True((await engine.PrepareForPlayAsync(game)).Success);
        var session=(await repo.GetSaveSetAsync(game,paths.CurrentDeviceId))!.ActiveSessionId!.Value;await File.WriteAllTextAsync(slot,"B");

        store.Arm(onRead:2);var result=await engine.CompleteSessionAsync(game,session);store.Disarm();

        var errors=(await repo.GetOperationsForGameAsync(game)).Select(value=>value.Error??"").ToArray();Assert.Contains(errors,value=>value.Contains("El estado remoto desapareció"));Assert.DoesNotContain(errors,value=>value.Contains("Object reference"));
        Assert.NotEqual(CloudEngineState.Conflict,result.State);Assert.Empty(await repo.GetOpenConflictsAsync(game));Assert.Equal("B",await File.ReadAllTextAsync(slot));
        // Once the remote head is readable again the sealed generation is published without any manual step.
        await engine.RecoverAsync();await engine.ProcessRemoteQueueAsync();
        var state=await new FileImmutableCloudStore(Path.Combine(root,"remote"),new SavePackageCodec()).ReadStateAsync(game);
        Assert.NotNull(state);Assert.Equal(2,(await new FileImmutableCloudStore(Path.Combine(root,"remote"),new SavePackageCodec()).ListCommitsAsync(game)).Count);Assert.Equal("B",await File.ReadAllTextAsync(slot));
    }
}
