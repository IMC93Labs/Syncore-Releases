using System.Security.Cryptography;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DeferredHistoryProductiveTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-history-production-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact] public async Task Healthy_history_advances_durable_watermark_and_restart_is_idempotent()
    {
        var f=await FixtureAsync();var audit=new DeferredHistoryAuditService(f.Store,f.Repository,f.Jobs);Assert.False(await audit.CanRunGcAsync(f.Game));var result=await audit.RunAsync(f.Game);Assert.Equal(HistoryAuditStage.Completed,result.State);Assert.Equal("N1",result.AuditedThrough);Assert.True(await audit.CanRunGcAsync(f.Game));Assert.Equal("N1",f.Store.State.HistoryAuditedThrough);Assert.Equal("N",f.Store.State.PreviousCommitId);Assert.Equal(3,f.Store.AuditStateWrites);
        var restarted=new DeferredHistoryAuditService(f.Store,new CloudStateRepository(f.Database),f.Jobs);Assert.Equal(HistoryAuditStage.Completed,(await restarted.RunAsync(f.Game)).State);Assert.Equal(3,f.Store.AuditStateWrites);Assert.Equal(0,f.Store.GcCalls);
    }

    [Fact] public async Task Corrupt_history_blocks_watermark_and_GC_while_Current_Previous_remain_usable()
    {
        var f=await FixtureAsync();f.Store.CorruptHistorical();var audit=new DeferredHistoryAuditService(f.Store,f.Repository,f.Jobs);var failed=await audit.RunAsync(f.Game);Assert.Equal(HistoryAuditStage.Pending,failed.State);Assert.Null(f.Store.State.HistoryAuditedThrough);Assert.False(await audit.CanRunGcAsync(f.Game));Assert.Equal("N1",f.Store.State.CurrentCommitId);Assert.Equal("N",f.Store.State.PreviousCommitId);Assert.Equal(f.Store.CurrentBytes,await ReadAsync(await f.Store.OpenPackageAsync(f.Game,"pkg-n1")));Assert.Equal(0,f.Store.GcCalls);
        f.Store.RestoreHistorical();var restarted=new DeferredHistoryAuditService(f.Store,new CloudStateRepository(f.Database),f.Jobs);Assert.Equal(HistoryAuditStage.Completed,(await restarted.RunAsync(f.Game)).State);Assert.True(await restarted.CanRunGcAsync(f.Game));
    }

    [Fact] public async Task Exact_local_source_repairs_history_after_offline_restart_without_rollback()
    {
        var f=await FixtureAsync();var clock=new RepairTestClock();var path=Path.Combine(root,"exact.gshpack");Directory.CreateDirectory(root);await File.WriteAllBytesAsync(path,f.Store.HistoricalBytes);await f.Repository.UpsertPackageAsync(new(){PackageId="pkg-n",CommitId="N",GameId=f.Game,SaveSetId=f.Set,DeviceId=Guid.NewGuid(),OperationId=Guid.NewGuid(),LocalPath=path,PackageHash=Hash(f.Store.HistoricalBytes),Size=f.Store.HistoricalBytes.Length,Verified=true});f.Store.CorruptHistorical();f.Store.Offline=true;var audit=new DeferredHistoryAuditService(f.Store,f.Repository,f.Jobs){RepairClock=clock};Assert.Equal(HistoryAuditStage.Pending,(await audit.RunAsync(f.Game)).State);Assert.Equal(0,f.Store.RepairWrites);f.Store.Offline=false;
        var restarted=new DeferredHistoryAuditService(f.Store,new CloudStateRepository(f.Database),f.Jobs){RepairClock=clock};Assert.Equal(HistoryAuditStage.Pending,(await restarted.RunAsync(f.Game)).State);Assert.Equal(0,f.Store.RepairWrites);clock.Advance(TimeSpan.FromMinutes(3));var completed=await restarted.RunAsync(f.Game);Assert.Equal(HistoryAuditStage.Completed,completed.State);Assert.True(completed.Repaired);Assert.Equal(1,f.Store.RepairWrites);Assert.Equal("N1",f.Store.State.CurrentCommitId);Assert.Equal("N",f.Store.State.PreviousCommitId);Assert.True(await restarted.CanRunGcAsync(f.Game));Assert.Equal(HistoryAuditStage.Completed,(await restarted.RunAsync(f.Game)).State);Assert.Equal(1,f.Store.RepairWrites);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Missing_historical_package_is_recreated_from_exact_local_copy(bool driveReturns404)
    {
        var f=await FixtureAsync();var path=Path.Combine(root,"local-n.gshpack");Directory.CreateDirectory(root);await File.WriteAllBytesAsync(path,f.Store.HistoricalBytes);
        await f.Repository.UpsertPackageAsync(new(){PackageId="pkg-n",CommitId="N",GameId=f.Game,SaveSetId=f.Set,DeviceId=Guid.NewGuid(),OperationId=Guid.NewGuid(),LocalPath=path,PackageHash=Hash(f.Store.HistoricalBytes),Size=f.Store.HistoricalBytes.Length,Verified=true});
        f.Store.MissingHistorical=true;f.Store.Missing404=driveReturns404;
        var audit=new DeferredHistoryAuditService(f.Store,f.Repository,f.Jobs);var result=await audit.RunAsync(f.Game);
        Assert.Equal(HistoryAuditStage.Completed,result.State);Assert.True(result.Repaired);Assert.Equal(1,f.Store.PutCalls);Assert.Equal("N1",f.Store.State.HistoryAuditedThrough);Assert.Equal("N1",f.Store.State.CurrentCommitId);Assert.Equal("N",f.Store.State.PreviousCommitId);Assert.True(await audit.CanRunGcAsync(f.Game));
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Missing_historical_package_without_matching_local_copy_stays_pending_and_uploads_nothing(bool driveReturns404)
    {
        var f=await FixtureAsync();f.Store.MissingHistorical=true;f.Store.Missing404=driveReturns404;
        var noLocal=await new DeferredHistoryAuditService(f.Store,f.Repository,f.Jobs).RunAsync(f.Game);Assert.Equal(HistoryAuditStage.Pending,noLocal.State);Assert.Equal(0,f.Store.PutCalls);Assert.Null(f.Store.State.HistoryAuditedThrough);
        var path=Path.Combine(root,"wrong-n.gshpack");Directory.CreateDirectory(root);await File.WriteAllBytesAsync(path,[9,9,9,9]);
        await f.Repository.UpsertPackageAsync(new(){PackageId="pkg-n",CommitId="N",GameId=f.Game,SaveSetId=f.Set,DeviceId=Guid.NewGuid(),OperationId=Guid.NewGuid(),LocalPath=path,PackageHash=Hash(f.Store.HistoricalBytes),Size=4,Verified=true});
        var wrong=await new DeferredHistoryAuditService(f.Store,f.Repository,f.Jobs).RunAsync(f.Game);Assert.Equal(HistoryAuditStage.Pending,wrong.State);Assert.Equal(0,f.Store.PutCalls);Assert.Null(f.Store.State.HistoryAuditedThrough);
    }

    [Fact] public async Task Missing_exact_source_does_not_repair_or_advance_watermark()
    {
        var f=await FixtureAsync();f.Store.CorruptHistorical();var result=await new DeferredHistoryAuditService(f.Store,f.Repository,f.Jobs).RunAsync(f.Game);Assert.Equal(HistoryAuditStage.Pending,result.State);Assert.Equal(0,f.Store.RepairWrites);Assert.Null(f.Store.State.HistoryAuditedThrough);
    }

    [Fact] public async Task Broken_parent_chain_never_completes_and_does_not_change_Current()
    {
        var f=await FixtureAsync();f.Store.Commits["N"].ParentCommitId="missing";var result=await new DeferredHistoryAuditService(f.Store,f.Repository,f.Jobs).RunAsync(f.Game);Assert.Equal(HistoryAuditStage.Pending,result.State);Assert.False(await new DeferredHistoryAuditService(f.Store,f.Repository,f.Jobs).CanRunGcAsync(f.Game));Assert.Equal("N1",f.Store.State.CurrentCommitId);
    }

    [Fact] public async Task Current_advancing_during_audit_cannot_complete_stale_watermark()
    {
        var f=await FixtureAsync();f.Store.AdvanceCurrentDuringInspection=true;var audit=new DeferredHistoryAuditService(f.Store,f.Repository,f.Jobs);var result=await audit.RunAsync(f.Game);Assert.Equal(HistoryAuditStage.Pending,result.State);Assert.Equal("N2",f.Store.State.CurrentCommitId);Assert.Equal("N2",f.Store.State.HistoryAuditTarget);Assert.Null(f.Store.State.HistoryAuditedThrough);Assert.False(await audit.CanRunGcAsync(f.Game));
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)]
    public async Task Metadata_CAS_conflict_restarts_verified_audit_and_restart_is_idempotent(int write)
    {
        var f=await FixtureAsync();f.Store.ConflictAtWrite=write;Exception? failure=null;
        var result=await new DeferredHistoryAuditService(f.Store,f.Repository,f.Jobs).RunAsync(f.Game,failureObserver:ex=>failure=ex);
        Assert.Equal(HistoryAuditStage.Completed,result.State);Assert.Null(failure);
        Assert.Equal("N1",f.Store.State.CurrentCommitId);Assert.Equal("N",f.Store.State.PreviousCommitId);
        var writes=f.Store.AuditStateWrites;
        for(var i=0;i<2;i++)Assert.Equal(HistoryAuditStage.Completed,(await new DeferredHistoryAuditService(f.Store,f.Repository,f.Jobs).RunAsync(f.Game)).State);
        Assert.Equal(writes,f.Store.AuditStateWrites);Assert.Equal(0,f.Store.RepairWrites);
    }

    [Fact] public async Task Repeated_CAS_conflicts_are_bounded_and_use_persistent_backoff()
    {
        var f=await FixtureAsync();f.Store.AlwaysConflict=true;Exception? failure=null;
        var result=await new DeferredHistoryAuditService(f.Store,f.Repository,f.Jobs).RunAsync(f.Game,failureObserver:ex=>failure=ex);
        Assert.Equal(HistoryAuditStage.Pending,result.State);Assert.IsType<IOException>(failure);
        Assert.Equal(3,f.Store.WriteAttempts);Assert.Equal(0,f.Store.AuditStateWrites);Assert.Null(f.Store.State.HistoryAuditedThrough);
        var retry=new CloudRepairRetryJournal(Path.Combine(root,"retry"));var entry=await retry.FailedAsync("history:"+f.Game,"revision",failure!);
        Assert.False(entry.RequiresAttention);Assert.False(await new CloudRepairRetryJournal(Path.Combine(root,"retry")).CanAttemptAsync("history:"+f.Game,"revision"));
    }

    [Fact] public async Task Concurrent_new_generation_is_not_overwritten_or_certified_by_old_audit()
    {
        var f=await FixtureAsync();f.Store.ConflictAtWrite=2;f.Store.PublishNewGenerationOnConflict=true;
        var result=await new DeferredHistoryAuditService(f.Store,f.Repository,f.Jobs).RunAsync(f.Game);
        Assert.Equal(HistoryAuditStage.Pending,result.State);Assert.Equal("external",f.Store.State.CurrentCommitId);
        Assert.Equal("external-package",f.Store.State.CurrentPackageId);Assert.Equal("N1",f.Store.State.PreviousCommitId);
        Assert.Null(f.Store.State.HistoryAuditedThrough);Assert.Equal(0,f.Store.RepairWrites);
    }

    [Fact] public async Task Agent_and_retention_share_one_audit_gate_for_the_same_store()
    {
        var f=await FixtureAsync();f.Store.ListEntered=new(TaskCreationOptions.RunContinuationsAsynchronously);f.Store.ListRelease=new(TaskCreationOptions.RunContinuationsAsynchronously);
        var first=new DeferredHistoryAuditService(f.Store,f.Repository,f.Jobs).RunAsync(f.Game);
        await f.Store.ListEntered.Task;
        try{Assert.Equal(HistoryAuditStage.Running,(await new DeferredHistoryAuditService(f.Store,f.Repository,f.Jobs).RunAsync(f.Game,force:true).WaitAsync(TimeSpan.FromSeconds(2))).State);Assert.Equal(1,f.Store.AuditStateWrites);}
        finally{f.Store.ListRelease.TrySetResult();}
        Assert.Equal(HistoryAuditStage.Completed,(await first).State);
    }

    private async Task<(Guid Game,Guid Set,SqliteDatabase Database,CloudStateRepository Repository,Store Store,string Jobs)> FixtureAsync()
    {
        var game=Guid.NewGuid();var set=CloudIdentity.SaveSetId(game);var paths=new AppPaths(false,Path.Combine(root,"db"),deviceIdOverride:Guid.NewGuid());var db=new SqliteDatabase(paths);await db.InitializeAsync();var repo=new CloudStateRepository(db);var store=new Store(game,set);return(game,set,db,repo,store,Path.Combine(paths.CloudJournalDirectory,"auto-repair"));
    }
    private static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    private static async Task<byte[]> ReadAsync(Stream stream){await using(stream){using var output=new MemoryStream();await stream.CopyToAsync(output);return output.ToArray();}}

    private sealed class Store:IImmutableCloudStore,ICloudPackageRepairStore
    {
        private readonly Guid game;private readonly Guid set;private byte[] historical;private string etag="E1";public readonly byte[] HistoricalBytes=[1,2,3,4];public readonly byte[] CurrentBytes=[5,6,7,8];public bool Offline;public bool AdvanceCurrentDuringInspection;public int RepairWrites;public int AuditStateWrites;public int GcCalls;public readonly Dictionary<string,RemoteCommit> Commits;
        public RemoteCloudState State;
        public int ConflictAtWrite,WriteAttempts;public bool AlwaysConflict,PublishNewGenerationOnConflict;
        public TaskCompletionSource? ListEntered,ListRelease;
        public Store(Guid game,Guid set){this.game=game;this.set=set;historical=HistoricalBytes.ToArray();Commits=new(){["N"]=new(){CommitId="N",PackageId="pkg-n",PackageHash=Hash(HistoricalBytes),GameId=game,SaveSetId=set},["N1"]=new(){CommitId="N1",ParentCommitId="N",PackageId="pkg-n1",PackageHash=Hash(CurrentBytes),GameId=game,SaveSetId=set}};State=new(){GameId=game,SaveSetId=set,CurrentCommitId="N1",CurrentPackageId="pkg-n1",PreviousCommitId="N",PreviousPackageId="pkg-n",HistoryAuditTarget="N1",HistoryAuditState=HistoryAuditStage.Pending};}
        public void CorruptHistorical()=>historical[0]^=0x55;public void RestoreHistorical()=>historical=HistoricalBytes.ToArray();
        public Task<RemoteCloudState?> ReadStateAsync(Guid id,CancellationToken ct=default)=>Task.FromResult<RemoteCloudState?>(Clone(State));
        public async Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid id,CancellationToken ct=default){ListEntered?.TrySetResult();if(ListRelease is not null)await ListRelease.Task.WaitAsync(ct);return Commits.Values.ToArray();}
        public Task<Stream> OpenPackageAsync(Guid id,string packageId,CancellationToken ct=default)=>Task.FromResult<Stream>(new MemoryStream(packageId=="pkg-n"?historical:CurrentBytes,false));
        public Task WriteStateAsync(RemoteCloudState state,CancellationToken ct=default)
        {
            WriteAttempts++;
            if(AlwaysConflict||ConflictAtWrite==WriteAttempts)
            {
                if(PublishNewGenerationOnConflict){State.CurrentCommitId="external";State.CurrentPackageId="external-package";State.PreviousCommitId="N1";State.PreviousPackageId="pkg-n1";}
                throw new GoogleDriveApiException(SaveSyncErrorCode.GenerationMismatch,"CAS changed",System.Net.HttpStatusCode.PreconditionFailed);
            }
            State=Clone(state);AuditStateWrites++;return Task.CompletedTask;
        }
        public bool MissingHistorical,Missing404;public int PutCalls;
        public Task<CloudPackageObservation?> InspectPackageAsync(Guid id,string packageId,CancellationToken ct=default){if(packageId=="pkg-n"&&MissingHistorical){if(Missing404)throw new GoogleDriveApiException(SaveSyncErrorCode.InvalidManifest,"El recurso gestionado de Google Drive ya no existe.",System.Net.HttpStatusCode.NotFound);return Task.FromResult<CloudPackageObservation?>(null);}if(AdvanceCurrentDuringInspection){AdvanceCurrentDuringInspection=false;State.CurrentCommitId="N2";State.CurrentPackageId="pkg-n2";State.PreviousCommitId="N1";State.PreviousPackageId="pkg-n1";State.HistoryAuditState=HistoryAuditStage.Pending;State.HistoryAuditTarget="N2";}var bytes=packageId=="pkg-n"?historical:CurrentBytes;return Task.FromResult<CloudPackageObservation?>(new(packageId=="pkg-n"?"file-n":"file-n1",etag,bytes.Length,Hash(bytes),new Dictionary<string,string>{{"gshType","package"},{"gshPackage",packageId},{"gshGame",game.ToString("N")},{"gshSaveSet",set.ToString("N")},{"gshSha256",packageId=="pkg-n"?Hash(HistoricalBytes):Hash(CurrentBytes)}}));}
        public async Task<CloudPackageRepairResult> RepairCorruptPackageAsync(CloudPackageRepairTarget target,SavePackageRecord source,CancellationToken ct=default){if(Offline)throw new IOException("offline");if(target.ObservedETag!=etag)return new(CloudPackageRepairStatus.StaleTarget);var bytes=await File.ReadAllBytesAsync(source.LocalPath,ct);if(Hash(bytes)!=target.ExpectedSha256)throw new InvalidDataException("source corrupt");historical=bytes;etag="E2";RepairWrites++;return new(CloudPackageRepairStatus.Repaired,await InspectPackageAsync(game,"pkg-n",ct));}
        public Task PutPackageAsync(SavePackageRecord package,CancellationToken ct=default){PutCalls++;if(package.PackageId=="pkg-n"){historical=File.ReadAllBytes(package.LocalPath);MissingHistorical=false;}return Task.CompletedTask;}public Task PutCommitAsync(RemoteCommit commit,CancellationToken ct=default)=>Task.CompletedTask;public Task<SessionLease?> ReadLeaseAsync(Guid id,CancellationToken ct=default)=>Task.FromResult<SessionLease?>(null);public Task WriteLeaseAsync(SessionLease lease,CancellationToken ct=default)=>Task.CompletedTask;public Task<IReadOnlyList<string>> CollectGarbageAsync(Guid id,IReadOnlySet<string> retained,DateTimeOffset olderThan,CancellationToken ct=default){GcCalls++;return Task.FromResult<IReadOnlyList<string>>([]);}
        private static RemoteCloudState Clone(RemoteCloudState value)=>JsonSerializer.Deserialize<RemoteCloudState>(JsonSerializer.Serialize(value))!;
    }
}
