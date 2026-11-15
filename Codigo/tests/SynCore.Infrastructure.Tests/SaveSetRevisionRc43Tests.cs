using SynCore.Core;
using SynCore.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SaveSetRevisionRc43Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-rc43-revision-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact]
    public async Task SlowBackfillFailureCannotDegradeNewerSyncedRecovery()
    {
        var fixture=await CreateAsync("backfill-failure");var remote=new PausedBackfillStore(fail:true);var engine=Engine(fixture,remote);var backfill=engine.BackfillManualRecoveryAsync();await remote.Entered;
        await PersistNewerSyncedAsync(fixture);remote.Release();await backfill;
        var final=(await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!;Assert.Equal(CloudEngineState.Synced,final.State);Assert.False(final.ManualRecoveryPending);Assert.Null(final.ManualRecoveryMessage);Assert.True(final.Revision>=3);
    }

    [Fact]
    public async Task SlowBackfillSuccessCannotOverwriteNewerFields()
    {
        var fixture=await CreateAsync("backfill-success");var remote=new PausedBackfillStore(fail:false);var engine=Engine(fixture,remote);var backfill=engine.BackfillManualRecoveryAsync();await remote.Entered;
        await PersistNewerSyncedAsync(fixture);remote.Release();await backfill;
        var final=(await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!;Assert.Equal(CloudEngineState.Synced,final.State);Assert.Equal("commit-new",final.CurrentCommitId);Assert.False(final.ManualRecoveryPending);
    }

    [Fact]
    public async Task RestartRetriesDurableManualRecoveryPendingAndClearsItAfterVerification()
    {
        var fixture=await CreateAsync("pending-restart");var pending=(await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!;pending.ManualRecoveryPending=true;pending.ManualRecoveryMessage="offline";await fixture.Repository.UpsertSaveSetAsync(pending);
        var remote=new PausedBackfillStore(fail:false);var backfill=Engine(fixture,remote).BackfillManualRecoveryAsync();await remote.Entered;remote.Release();await backfill;
        var final=(await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!;Assert.False(final.ManualRecoveryPending);Assert.Null(final.ManualRecoveryMessage);
    }

    [Fact]
    public async Task DelayedWritersUseCompareAndSwapAndNewestRevisionWins()
    {
        var fixture=await CreateAsync("writer-order");var first=(await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!;var second=(await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!;var newest=(await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!;
        newest.State=CloudEngineState.Synced;newest.CurrentCommitId="newest";Assert.True(await fixture.Repository.TryUpsertSaveSetAsync(newest));
        first.State=CloudEngineState.Downloading;second.State=CloudEngineState.NeedsAttention;Assert.False(await fixture.Repository.TryUpsertSaveSetAsync(first));Assert.False(await fixture.Repository.TryUpsertSaveSetAsync(second));
        var final=(await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!;Assert.Equal(CloudEngineState.Synced,final.State);Assert.Equal("newest",final.CurrentCommitId);Assert.Equal(newest.Revision,final.Revision);
    }

    [Fact]
    public async Task DurableStateRemainsIdempotentAcrossThreeReopens()
    {
        var fixture=await CreateAsync("reopen");await PersistNewerSyncedAsync(fixture);long? revision=null;
        for(var boot=0;boot<3;boot++)
        {
            var database=new SqliteDatabase(fixture.Paths);await database.InitializeAsync();var loaded=(await new CloudStateRepository(database).GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!;Assert.Equal(CloudEngineState.Synced,loaded.State);Assert.False(loaded.ManualRecoveryPending);Assert.Equal("commit-new",loaded.CurrentCommitId);revision??=loaded.Revision;Assert.Equal(revision,loaded.Revision);
        }
    }

    [Fact]
    public async Task TerminalOperationAndSessionCannotBeRegressedByStaleBackgroundWrite()
    {
        var fixture=await CreateAsync("terminal");var operation=new CloudSyncOperation{GameId=fixture.Game,SaveSetId=CloudIdentity.SaveSetId(fixture.Game),Stage=CloudOperationStage.Completed,Sequence=8};await fixture.Repository.UpsertOperationAsync(operation);var staleOperation=new CloudSyncOperation{OperationId=operation.OperationId,GameId=fixture.Game,SaveSetId=operation.SaveSetId,Stage=CloudOperationStage.Interrupted,Sequence=7};await fixture.Repository.UpsertOperationAsync(staleOperation);Assert.Equal(CloudOperationStage.Completed,(await fixture.Repository.GetOperationAsync(operation.OperationId))!.Stage);
        var session=new CloudSessionJournal{GameId=fixture.Game,SaveSetId=operation.SaveSetId,DeviceId=fixture.Paths.CurrentDeviceId,State=CloudEngineState.Synced,Sequence=8};await fixture.Repository.UpsertSessionAsync(session);var staleSession=new CloudSessionJournal{SessionId=session.SessionId,GameId=fixture.Game,SaveSetId=operation.SaveSetId,DeviceId=fixture.Paths.CurrentDeviceId,State=CloudEngineState.Downloading,Sequence=7};await fixture.Repository.UpsertSessionAsync(staleSession);Assert.DoesNotContain(await fixture.Repository.GetInterruptedSessionsAsync(),value=>value.SessionId==session.SessionId);
    }

    private static ResilientCloudEngine Engine(Fixture fixture,IImmutableCloudStore remote)=>new(fixture.Repository,new DurableCloudJournalStore(fixture.Paths),new StableSnapshotService(),new SavePackageCodec(),remote,fixture.Paths,new AuditTrailService(fixture.Paths,fixture.Database));
    private static async Task PersistNewerSyncedAsync(Fixture fixture)
    {
        var current=(await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!;current.State=CloudEngineState.Downloading;await fixture.Repository.UpsertSaveSetAsync(current);current.State=CloudEngineState.Synced;current.CurrentCommitId="commit-new";current.CurrentPackageId="package-new";current.HasLocalChanges=false;current.HasValidLocalCopy=true;current.ManualRecoveryPending=false;current.ManualRecoveryMessage=null;await fixture.Repository.UpsertSaveSetAsync(current);
    }
    private async Task<Fixture> CreateAsync(string name)
    {
        var paths=new AppPaths(false,Path.Combine(root,name));var database=new SqliteDatabase(paths);await database.InitializeAsync();var repository=new CloudStateRepository(database);var game=Guid.NewGuid();var active=Directory.CreateDirectory(Path.Combine(paths.CloudGamesDirectory,game.ToString("N"),"ActiveSave")).FullName;await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"A");var set=new GameSaveSet{Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,CurrentCommitId="commit-a",CurrentPackageId="package-a",HasValidLocalCopy=true,ResilientActivationVerified=true,Sources=[new SaveSource{SaveSetId=CloudIdentity.SaveSetId(game),OriginalPath=active,ActivePath=active,Verified=true}]};await repository.UpsertSaveSetAsync(set);return new(paths,database,repository,game);
    }

    private sealed record Fixture(AppPaths Paths,SqliteDatabase Database,CloudStateRepository Repository,Guid Game);
    private sealed class PausedBackfillStore(bool fail):IImmutableCloudStore
    {
        private readonly TaskCompletionSource entered=new(TaskCreationOptions.RunContinuationsAsynchronously);private readonly TaskCompletionSource released=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Entered=>entered.Task;public void Release()=>released.TrySetResult();
        public Task<RemoteCloudState?> ReadStateAsync(Guid gameId,CancellationToken ct=default)=>Task.FromResult<RemoteCloudState?>(new(){GameId=gameId,SaveSetId=CloudIdentity.SaveSetId(gameId),CurrentCommitId="commit-a",CurrentPackageId="package-a"});
        public async Task<bool> IsManualRecoveryCurrentAsync(Guid gameId,string currentPackageId,string? previousPackageId,string? portablePath=null,CancellationToken ct=default){entered.TrySetResult();await released.Task.WaitAsync(ct);if(fail)throw new IOException("Drive unavailable after recovery completed.");return true;}
        public Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid gameId,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<RemoteCommit>>([]);public Task PutPackageAsync(SavePackageRecord package,CancellationToken ct=default)=>Task.CompletedTask;public Task<Stream> OpenPackageAsync(Guid gameId,string packageId,CancellationToken ct=default)=>throw new NotSupportedException();public Task PutCommitAsync(RemoteCommit commit,CancellationToken ct=default)=>Task.CompletedTask;public Task WriteStateAsync(RemoteCloudState state,CancellationToken ct=default)=>Task.CompletedTask;public Task<SessionLease?> ReadLeaseAsync(Guid gameId,CancellationToken ct=default)=>Task.FromResult<SessionLease?>(null);public Task WriteLeaseAsync(SessionLease lease,CancellationToken ct=default)=>Task.CompletedTask;public Task<IReadOnlyList<string>> CollectGarbageAsync(Guid gameId,IReadOnlySet<string> retainedPackageIds,DateTimeOffset olderThan,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<string>>([]);
    }
}
