using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class AutoRecoveryFlowHistoryTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-auto-recovery-history-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact] public async Task Healthy_full_history_control_uses_real_background_caller_without_touching_playing_save()
    {
        var f=await CreateAsync();
        var result=Assert.Single(await f.Engine().ProcessDeferredHistoryAuditsAsync());
        Assert.Equal(HistoryAuditStage.Completed,result.State);Assert.Equal(f.Head.CommitId,result.AuditedThrough);
        Assert.Equal(f.Packages.Select(value=>value.PackageId).Order(),f.Store.Inspections.Distinct().Order());
        Assert.Empty(f.Store.PackageWrites);Assert.Empty(f.Store.CommitWrites);await AssertPlayingUnchangedAsync(f);
        var writes=f.Store.StateWrites;Assert.Equal(HistoryAuditStage.Completed,Assert.Single(await f.Engine().ProcessDeferredHistoryAuditsAsync()).State);
        Assert.Equal(writes,f.Store.StateWrites);await AssertRemoteBytesAsync(f);
    }

    [Fact] public async Task Partial_package_progress_survives_restart_backoff_and_converges_while_playing()
    {
        var f=await CreateAsync();var first=f.Packages[1];var last=f.Packages[0];
        f.Store.DamagePackage(first.PackageId);f.Store.DamagePackage(last.PackageId);f.Store.TransientRepair=last.PackageId;
        var result=Assert.Single(await f.Engine().ProcessDeferredHistoryAuditsAsync());
        Assert.Equal(HistoryAuditStage.Pending,result.State);Assert.Equal(1,f.Store.PackageWrites.GetValueOrDefault(first.PackageId));
        Assert.Equal(await File.ReadAllBytesAsync(first.LocalPath),f.Store.PackageBytes[first.PackageId]);
        Assert.NotEqual(last.PackageHash,Hash(f.Store.PackageBytes[last.PackageId]));Assert.Null(f.Store.State.HistoryAuditedThrough);
        await AssertPlayingUnchangedAsync(f);
        var attempts=f.Store.RepairAttempts;Assert.Empty(await f.Engine().ProcessDeferredHistoryAuditsAsync());Assert.Equal(attempts,f.Store.RepairAttempts);
        f.Store.TransientRepair=null;f.Clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal(HistoryAuditStage.Completed,Assert.Single(await f.Engine().ProcessDeferredHistoryAuditsAsync()).State);
        Assert.Equal(1,f.Store.PackageWrites.GetValueOrDefault(first.PackageId));Assert.Equal(1,f.Store.PackageWrites.GetValueOrDefault(last.PackageId));
        Assert.Equal(f.Head.CommitId,f.Store.State.HistoryAuditedThrough);await AssertRemoteBytesAsync(f);await AssertPlayingUnchangedAsync(f);
    }

    [Fact] public async Task More_than_six_provider_deferrals_keep_history_retryable_and_converge_after_recovery()
    {
        var f=await CreateAsync();var victim=f.Packages[0];f.Store.DamagePackage(victim.PackageId);f.Store.TransientRepair=victim.PackageId;
        var outer=new CloudRepairRetryJournal(Path.Combine(f.Paths.CloudJournalDirectory,"repair-retries"),f.Clock);
        for(var attempt=0;attempt<7;attempt++)
        {
            Assert.Equal(HistoryAuditStage.Pending,Assert.Single(await f.Engine().ProcessDeferredHistoryAuditsAsync()).State);
            var budget=await outer.ReadAsync("history:"+f.Game);Assert.NotNull(budget);Assert.False(budget.RequiresAttention);Assert.True(budget.Retryable);Assert.Equal(attempt+1,budget.Attempts);
            var writes=f.Store.RepairAttempts;Assert.Empty(await f.Engine().ProcessDeferredHistoryAuditsAsync());Assert.Equal(writes,f.Store.RepairAttempts);
            Assert.Empty(f.Store.PackageWrites);Assert.Null(f.Store.State.HistoryAuditedThrough);await AssertPlayingUnchangedAsync(f);
            f.Clock.Advance(TimeSpan.FromHours(3));
        }
        var journal=await ReadRepairJournalAsync(f);var inner=new CloudRepairRetryJournal(Path.Combine(f.Paths.CloudJournalDirectory,"auto-repair","retry-policy"),f.Clock);
        var innerBudget=await inner.ReadAsync(journal.RepairId.ToString("N"));Assert.NotNull(innerBudget);Assert.True(innerBudget.Attempts>=7);Assert.False(innerBudget.RequiresAttention);
        f.Store.TransientRepair=null;
        Assert.Equal(HistoryAuditStage.Completed,Assert.Single(await f.Engine().ProcessDeferredHistoryAuditsAsync()).State);
        Assert.Null(await outer.ReadAsync("history:"+f.Game));Assert.Equal(1,f.Store.PackageWrites.GetValueOrDefault(victim.PackageId));
        await AssertRemoteBytesAsync(f);await AssertPlayingUnchangedAsync(f);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task External_exact_restoration_of_history_without_local_source_rearms_parent_audit_once(bool consumeAtStartup)
    {
        var f=await CreateAsync();var victim=f.Packages[0];var exact=await File.ReadAllBytesAsync(victim.LocalPath);
        f.Store.DamagePackage(victim.PackageId);File.Delete(victim.LocalPath);
        Assert.Equal(HistoryAuditStage.Pending,Assert.Single(await f.Engine().ProcessDeferredHistoryAuditsAsync()).State);
        var outer=new CloudRepairRetryJournal(Path.Combine(f.Paths.CloudJournalDirectory,"repair-retries"),f.Clock);
        Assert.True((await outer.ReadAsync("history:"+f.Game))!.RequiresAttention);
        var journal=await ReadRepairJournalAsync(f);Assert.Equal(AutoRepairJournalStage.RepairRequired,journal.Stage);Assert.False(Assert.Single(journal.Request.Sources).Available);
        var inner=new CloudRepairRetryJournal(Path.Combine(f.Paths.CloudJournalDirectory,"auto-repair","retry-policy"),f.Clock);
        var jobBudget=await inner.ReadAsync(journal.RepairId.ToString("N"));Assert.Null(jobBudget);
        var inspections=f.Store.Inspections.Count;Assert.Empty(await f.Engine().ProcessDeferredHistoryAuditsAsync());Assert.Equal(inspections,f.Store.Inspections.Count);
        f.Store.PackageBytes[victim.PackageId]=exact.ToArray();f.Clock.Advance(TimeSpan.FromMinutes(3));
        if(consumeAtStartup)await f.Engine().RecoverAsync();
        Assert.Equal(HistoryAuditStage.Completed,Assert.Single(await f.Engine().ProcessDeferredHistoryAuditsAsync()).State);
        Assert.Null(await outer.ReadAsync("history:"+f.Game));Assert.Equal(jobBudget,await inner.ReadAsync(journal.RepairId.ToString("N")));
        Assert.Equal(AutoRepairJournalStage.Completed,(await ReadRepairJournalAsync(f)).Stage);Assert.False(File.Exists(victim.LocalPath));
        Assert.Equal(exact,f.Store.PackageBytes[victim.PackageId]);Assert.Empty(f.Store.PackageWrites);Assert.Equal(0,f.Store.RepairAttempts);await AssertPlayingUnchangedAsync(f);
        var stateWrites=f.Store.StateWrites;Assert.Equal(HistoryAuditStage.Completed,Assert.Single(await f.Engine().ProcessDeferredHistoryAuditsAsync()).State);
        Assert.Equal(stateWrites,f.Store.StateWrites);Assert.Empty(f.Store.PackageWrites);
    }

    [Fact] public async Task Partial_metadata_reconstruction_followed_by_EOF_resumes_without_rewriting_verified_commits()
    {
        var f=await CreateAsync();var first=f.Commits[0];var second=f.Commits[1];
        f.Store.DamageCommit(first.CommitId);f.Store.DamageCommit(second.CommitId);f.Store.EofAfterCommitRepair=true;
        Assert.Equal(HistoryAuditStage.Pending,Assert.Single(await f.Engine().ProcessDeferredHistoryAuditsAsync()).State);
        Assert.Equal(1,f.Store.CommitWrites.GetValueOrDefault(first.CommitId));Assert.Equal(Serialize(first),f.Store.CommitBytes[first.CommitId]);
        Assert.Null(f.Store.State.HistoryAuditedThrough);Assert.Equal(f.Head.CommitId,f.Store.State.CurrentCommitId);await AssertPlayingUnchangedAsync(f);
        Assert.Empty(await f.Engine().ProcessDeferredHistoryAuditsAsync());
        f.Clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal(HistoryAuditStage.Completed,Assert.Single(await f.Engine().ProcessDeferredHistoryAuditsAsync()).State);
        Assert.Equal(1,f.Store.CommitWrites.GetValueOrDefault(first.CommitId));Assert.Equal(1,f.Store.CommitWrites.GetValueOrDefault(second.CommitId));
        Assert.Empty(f.Store.PackageWrites);await AssertRemoteBytesAsync(f);await AssertPlayingUnchangedAsync(f);
    }

    [Fact] public async Task Cancellation_after_first_repair_preserves_progress_and_restart_finishes_remaining_history()
    {
        var f=await CreateAsync();var first=f.Packages[1];var second=f.Packages[0];
        f.Store.DamagePackage(first.PackageId);f.Store.DamagePackage(second.PackageId);
        using var cancelled=new CancellationTokenSource();f.Store.AfterPackageWrite=package=>{if(package==first.PackageId)cancelled.Cancel();};
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>f.Engine().ProcessDeferredHistoryAuditsAsync(cancelled.Token));
        Assert.Equal(1,f.Store.PackageWrites.GetValueOrDefault(first.PackageId));Assert.Equal(await File.ReadAllBytesAsync(first.LocalPath),f.Store.PackageBytes[first.PackageId]);
        Assert.Null(f.Store.State.HistoryAuditedThrough);await AssertPlayingUnchangedAsync(f);f.Store.AfterPackageWrite=null;
        Assert.Equal(HistoryAuditStage.Completed,Assert.Single(await f.Engine().ProcessDeferredHistoryAuditsAsync()).State);
        Assert.Equal(1,f.Store.PackageWrites.GetValueOrDefault(first.PackageId));Assert.Equal(1,f.Store.PackageWrites.GetValueOrDefault(second.PackageId));
        await AssertRemoteBytesAsync(f);await AssertPlayingUnchangedAsync(f);
    }

    [Fact] public async Task Exact_backend_authorization_restoration_rearms_historical_repair_without_changing_local_HEAD()
    {
        var f=await CreateAsync();var victim=f.Packages[0];f.Store.DamagePackage(victim.PackageId);f.Store.Revoked=true;
        Assert.Equal(HistoryAuditStage.Pending,Assert.Single(await f.Engine().ProcessDeferredHistoryAuditsAsync()).State);
        Assert.Empty(f.Store.PackageWrites);Assert.Null(f.Store.State.HistoryAuditedThrough);var attempts=f.Store.RepairAttempts;
        Assert.Empty(await f.Engine().ProcessDeferredHistoryAuditsAsync());Assert.Equal(attempts,f.Store.RepairAttempts);
        f.Store.Revoked=false;f.Store.AuthorizationEpoch="backend-restored-B";
        Assert.Equal(HistoryAuditStage.Completed,Assert.Single(await f.Engine().ProcessDeferredHistoryAuditsAsync()).State);
        Assert.Equal(1,f.Store.PackageWrites.GetValueOrDefault(victim.PackageId));await AssertRemoteBytesAsync(f);await AssertPlayingUnchangedAsync(f);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Metadata_identity_changing_after_byte_validation_cannot_certify_unvalidated_HEAD(bool previous)
    {
        var f=await CreateAsync();var changed=false;
        f.Store.AfterInspection=package=>
        {
            if(changed||package!=f.Packages[0].PackageId)return;
            changed=true;
            if(previous){f.Store.State.PreviousCommitId="unvalidated-previous";f.Store.State.PreviousPackageId="unvalidated-previous-package";}
            else f.Store.State.CurrentPackageId="unvalidated-current-package";
        };
        Assert.Equal(HistoryAuditStage.Pending,Assert.Single(await f.Engine().ProcessDeferredHistoryAuditsAsync()).State);
        Assert.True(changed);Assert.Null(f.Store.State.HistoryAuditedThrough);Assert.DoesNotContain(HistoryAuditStage.Completed,f.Store.WrittenStages);
        Assert.Empty(f.Store.PackageWrites);Assert.Empty(f.Store.CommitWrites);await AssertPlayingUnchangedAsync(f);
        f.Store.AfterInspection=null;f.Store.State.CurrentPackageId=f.Head.PackageId;
        f.Store.State.PreviousCommitId=f.Commits[1].CommitId;f.Store.State.PreviousPackageId=f.Packages[1].PackageId;
        f.Clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal(HistoryAuditStage.Completed,Assert.Single(await f.Engine().ProcessDeferredHistoryAuditsAsync()).State);await AssertRemoteBytesAsync(f);
    }

    [Fact] public async Task Cancelled_unknown_local_preservation_retries_with_exact_current_bytes_and_one_conflict()
    {
        var f=await CreateAsync();var service=new SafeRemoteSaveRecoveryService(f.Store,f.Repository,new StableSnapshotService(),f.Paths);
        var health=new SaveHealthResult(f.Game,SaveHealthState.RequiresAttention,"unknown local",f.Active,Path.Combine(f.Paths.Root,"missing-cache"),null,false,"Current",SaveHealthRepairKind.UnknownLocalConflict,f.Head.CommitId,f.Head.PackageId,f.Packages[1].PackageId);
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>service.PreserveUnknownLocalAsync(health,cancelled.Token));
        Assert.Empty(await f.Repository.GetOpenConflictsAsync(f.Game));await AssertPlayingUnchangedAsync(f);
        Assert.True((await new SafeRemoteSaveRecoveryService(f.Store,f.Repository,new StableSnapshotService(),f.Paths).PreserveUnknownLocalAsync(health)).Success);
        var directory=Path.Combine(f.Paths.RecoveryDirectory,f.Game.ToString("N"),"unknown-local");var snapshot=Assert.Single(Directory.GetDirectories(directory));
        Assert.Equal(f.LiveBytes,await File.ReadAllBytesAsync(Path.Combine(snapshot,"slot.sav")));
        Assert.True((await service.PreserveUnknownLocalAsync(health)).Success);Assert.Single(Directory.GetDirectories(directory));
        Assert.Single(await f.Repository.GetOpenConflictsAsync(f.Game));Assert.Equal(f.LiveBytes,await File.ReadAllBytesAsync(Path.Combine(f.Active,"slot.sav")));
        var set=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;Assert.Equal(CloudEngineState.NeedsAttention,set.State);Assert.False(set.HasValidLocalCopy);
        Assert.Empty(f.Store.PackageWrites);Assert.Empty(f.Store.CommitWrites);await AssertRemoteBytesAsync(f);
    }

    private async Task<Fixture> CreateAsync()
    {
        var paths=new AppPaths(false,Path.Combine(root,Guid.NewGuid().ToString("N")),deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();
        var database=new SqliteDatabase(paths);await database.InitializeAsync();var repository=new CloudStateRepository(database);
        var game=Guid.NewGuid();var set=CloudIdentity.SaveSetId(game);var codec=new SavePackageCodec();
        var packages=new List<SavePackageRecord>();var commits=new List<RemoteCommit>();
        for(var index=0;index<3;index++)
        {
            var source=Directory.CreateDirectory(Path.Combine(paths.Root,"generation-"+index)).FullName;
            await File.WriteAllBytesAsync(Path.Combine(source,"slot.sav"),Enumerable.Range(0,4096).Select(value=>(byte)(value+index)).ToArray());
            var parent=commits.LastOrDefault()?.CommitId;
            var package=await codec.CreateAsync(source,Path.Combine(paths.CloudPackageDirectory,"generation-"+index+".gshpack"),game,set,paths.CurrentDeviceId,parent,Guid.NewGuid());
            var commit=new RemoteCommit{GameId=game,SaveSetId=set,CommitId=package.CommitId,ParentCommitId=parent,PackageId=package.PackageId,PackageHash=package.PackageHash,ManifestHash=package.ManifestHash,DeviceId=paths.CurrentDeviceId,OperationId=package.OperationId};
            packages.Add(package);commits.Add(commit);await repository.UpsertPackageAsync(package);await repository.UpsertCommitAsync(commit);
        }
        var active=Directory.CreateDirectory(Path.Combine(paths.Root,"live-save")).FullName;byte[] live=[0,255,16,32,48,64,80,96,112,128];
        await File.WriteAllBytesAsync(Path.Combine(active,"slot.sav"),live);
        await repository.UpsertSaveSetAsync(new(){Id=set,GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.Playing,ResilientActivationVerified=true,CurrentCommitId=commits[2].CommitId,BaseCommitId=commits[2].CommitId,CurrentPackageId=packages[2].PackageId,PreviousPackageId=packages[1].PackageId,HasLocalChanges=true,HasValidLocalCopy=true,Sources=[new(){SaveSetId=set,OriginalPath=active,ActivePath=active,Verified=true}]});
        var store=new Store(game,set,commits,packages);
        foreach(var package in packages)store.PackageBytes[package.PackageId]=await File.ReadAllBytesAsync(package.LocalPath);
        return new(paths,database,repository,game,active,live,packages,commits,store);
    }

    private static async Task AssertPlayingUnchangedAsync(Fixture f)
    {
        var set=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;
        Assert.Equal(CloudEngineState.Playing,set.State);Assert.True(set.HasLocalChanges);Assert.True(set.HasValidLocalCopy);
        Assert.Equal(f.Head.CommitId,set.CurrentCommitId);Assert.Equal(f.Head.CommitId,set.BaseCommitId);Assert.Equal(f.Head.PackageId,set.CurrentPackageId);
        Assert.Equal(f.LiveBytes,await File.ReadAllBytesAsync(Path.Combine(f.Active,"slot.sav")));
    }
    private static async Task AssertRemoteBytesAsync(Fixture f)
    {
        foreach(var package in f.Packages)Assert.Equal(await File.ReadAllBytesAsync(package.LocalPath),f.Store.PackageBytes[package.PackageId]);
        foreach(var commit in f.Commits)Assert.Equal(Serialize(commit),f.Store.CommitBytes[commit.CommitId]);
        Assert.Equal(f.Head.CommitId,f.Store.State.CurrentCommitId);Assert.Equal(f.Head.PackageId,f.Store.State.CurrentPackageId);
        Assert.Equal(f.Commits[1].CommitId,f.Store.State.PreviousCommitId);Assert.Equal(f.Packages[1].PackageId,f.Store.State.PreviousPackageId);
    }
    private static async Task<AutoRepairJournal> ReadRepairJournalAsync(Fixture f)
    {
        var path=Assert.Single(Directory.GetFiles(Path.Combine(f.Paths.CloudJournalDirectory,"auto-repair"),"*.json"));
        return JsonSerializer.Deserialize<AutoRepairJournal>(await File.ReadAllBytesAsync(path))!;
    }
    private static byte[] Serialize(RemoteCommit commit)=>JsonSerializer.SerializeToUtf8Bytes(commit);
    private static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    private sealed record Fixture(AppPaths Paths,SqliteDatabase Database,CloudStateRepository Repository,Guid Game,string Active,byte[] LiveBytes,IReadOnlyList<SavePackageRecord> Packages,IReadOnlyList<RemoteCommit> Commits,Store Store)
    {
        public RepairTestClock Clock { get; }=new();
        public RemoteCommit Head=>Commits[2];
        public ResilientCloudEngine Engine()=>new(Repository,new DurableCloudJournalStore(Paths),new StableSnapshotService(),new SavePackageCodec(),Store,Paths,new AuditTrailService(Paths,Database),repairClock:Clock);
    }

    private sealed class Store:IImmutableCloudStore,ICloudPackageRepairStore,IHistoricalCommitRepairStore,ICloudRepairAuthorizationEpoch
    {
        private readonly Guid game,set;private readonly IReadOnlyList<RemoteCommit> commits;private readonly Dictionary<string,SavePackageRecord> packages;
        private readonly Dictionary<string,int> revisions=[];
        public Dictionary<string,byte[]> PackageBytes { get; }=[];
        public Dictionary<string,byte[]> CommitBytes { get; }=[];
        public Dictionary<string,int> PackageWrites { get; }=[];
        public Dictionary<string,int> CommitWrites { get; }=[];
        public List<string> Inspections { get; }=[];
        public List<HistoryAuditStage> WrittenStages { get; }=[];
        public RemoteCloudState State;
        public int StateWrites,RepairAttempts;
        public bool EofAfterCommitRepair,Revoked;
        public string AuthorizationEpoch="backend-authorized-A";
        public string? TransientRepair;
        public Action<string>? AfterPackageWrite,AfterInspection;
        public Store(Guid game,Guid set,IReadOnlyList<RemoteCommit> commits,IReadOnlyList<SavePackageRecord> packages)
        {
            this.game=game;this.set=set;this.commits=commits;this.packages=packages.ToDictionary(value=>value.PackageId);
            foreach(var commit in commits)CommitBytes[commit.CommitId]=Serialize(commit);
            State=new(){GameId=game,SaveSetId=set,CurrentCommitId=commits[2].CommitId,CurrentPackageId=packages[2].PackageId,PreviousCommitId=commits[1].CommitId,PreviousPackageId=packages[1].PackageId,HistoryAuditState=HistoryAuditStage.Pending,HistoryAuditTarget=commits[2].CommitId};
        }
        public void DamagePackage(string id){PackageBytes[id][^1]^=0x5A;revisions[id]=revisions.GetValueOrDefault(id)+1;}
        public void DamageCommit(string id)=>CommitBytes[id]=[0,1,2,255];
        public Task<string> GetRepairAuthorizationEpochAsync(CancellationToken ct=default){ct.ThrowIfCancellationRequested();return Task.FromResult(AuthorizationEpoch);}
        public Task<RemoteCloudState?> ReadStateAsync(Guid id,CancellationToken ct=default){ct.ThrowIfCancellationRequested();return Task.FromResult<RemoteCloudState?>(JsonSerializer.Deserialize<RemoteCloudState>(JsonSerializer.Serialize(State))!);}
        public Task WriteStateAsync(RemoteCloudState state,CancellationToken ct=default){ct.ThrowIfCancellationRequested();State=JsonSerializer.Deserialize<RemoteCloudState>(JsonSerializer.Serialize(state))!;StateWrites++;WrittenStages.Add(state.HistoryAuditState);return Task.CompletedTask;}
        public Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid id,CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            if(commits.Any(value=>!CommitBytes[value.CommitId].AsSpan().SequenceEqual(Serialize(value))))throw new InvalidDataException("Historical commit metadata is damaged.");
            return Task.FromResult<IReadOnlyList<RemoteCommit>>(commits.Select(value=>JsonSerializer.Deserialize<RemoteCommit>(CommitBytes[value.CommitId])!).ToArray());
        }
        public async Task<bool> RepairHistoricalCommitsAsync(Guid id,ICloudStateRepository repository,CancellationToken ct=default)
        {
            var repaired=false;
            foreach(var expected in commits)
            {
                ct.ThrowIfCancellationRequested();var source=await repository.GetCommitAsync(expected.CommitId,ct);
                if(source is null||source.GameId!=game||source.SaveSetId!=set||source.PackageHash!=expected.PackageHash)continue;
                var exact=Serialize(source);if(CommitBytes[expected.CommitId].AsSpan().SequenceEqual(exact))continue;
                CommitBytes[expected.CommitId]=exact;CommitWrites[expected.CommitId]=CommitWrites.GetValueOrDefault(expected.CommitId)+1;repaired=true;
                if(EofAfterCommitRepair){EofAfterCommitRepair=false;throw new EndOfStreamException("EOF after one durable historical commit repair.");}
            }
            return repaired;
        }
        public Task<CloudPackageObservation?> InspectPackageAsync(Guid id,string packageId,CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();Inspections.Add(packageId);var source=packages[packageId];var bytes=PackageBytes[packageId];
            var observation=new CloudPackageObservation("file-"+packageId,"E"+revisions.GetValueOrDefault(packageId),bytes.Length,Hash(bytes),new Dictionary<string,string>{{"gshType","package"},{"gshPackage",packageId},{"gshGame",game.ToString("N")},{"gshSaveSet",set.ToString("N")},{"gshSha256",source.PackageHash}});
            AfterInspection?.Invoke(packageId);return Task.FromResult<CloudPackageObservation?>(observation);
        }
        public async Task<CloudPackageRepairResult> RepairCorruptPackageAsync(CloudPackageRepairTarget target,SavePackageRecord replacement,CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();RepairAttempts++;
            if(Revoked)throw new GoogleDriveApiException(SaveSyncErrorCode.AccessRevoked,"Backend authorization revoked.",HttpStatusCode.Forbidden);
            if(TransientRepair==target.PackageId)throw new HttpRequestException("Temporary provider failure.",null,HttpStatusCode.ServiceUnavailable);
            if(target.GameId!=game||target.SaveSetId!=set||target.FileId!="file-"+target.PackageId||target.ObservedETag!="E"+revisions.GetValueOrDefault(target.PackageId)||target.ObservedCorruptSha256!=Hash(PackageBytes[target.PackageId]))return new(CloudPackageRepairStatus.StaleTarget);
            var exact=await File.ReadAllBytesAsync(replacement.LocalPath,ct);
            if(Hash(exact)!=target.ExpectedSha256||exact.Length!=target.ExpectedSize)throw new InvalidDataException("Replacement bytes changed.");
            PackageBytes[target.PackageId]=exact;revisions[target.PackageId]=revisions.GetValueOrDefault(target.PackageId)+1;
            PackageWrites[target.PackageId]=PackageWrites.GetValueOrDefault(target.PackageId)+1;AfterPackageWrite?.Invoke(target.PackageId);
            return new(CloudPackageRepairStatus.Repaired);
        }
        public Task<Stream> OpenPackageAsync(Guid id,string packageId,CancellationToken ct=default){ct.ThrowIfCancellationRequested();return Task.FromResult<Stream>(new MemoryStream(PackageBytes[packageId],false));}
        public Task PutPackageAsync(SavePackageRecord package,CancellationToken ct=default)=>throw new InvalidOperationException("Background history audit must not publish packages.");
        public Task PutCommitAsync(RemoteCommit commit,CancellationToken ct=default)=>throw new InvalidOperationException("Background history audit must not publish commits.");
        public Task<SessionLease?> ReadLeaseAsync(Guid id,CancellationToken ct=default)=>Task.FromResult<SessionLease?>(null);
        public Task WriteLeaseAsync(SessionLease lease,CancellationToken ct=default)=>throw new InvalidOperationException("History repair must not replace the playing session.");
        public Task<IReadOnlyList<string>> CollectGarbageAsync(Guid id,IReadOnlySet<string> retained,DateTimeOffset olderThan,CancellationToken ct=default)=>throw new InvalidOperationException("History audit must not collect packages.");
    }
}
