using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class RetentionGcProductiveTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-gc-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
    [Fact] public async Task Protected_current_previous_and_any_historical_reference_are_never_eligible()
    {
        var f=await FixtureAsync();Assert.False(RetentionGcService.Eligible(f.Store.State,f.Store.Commits,f.Candidate with{PackageId="pkg-n1"}));Assert.False(RetentionGcService.Eligible(f.Store.State,f.Store.Commits,f.Candidate with{PackageId="pkg-n"}));f.Store.Commits.Add(new(){CommitId="other",PackageId="orphan",PackageHash=Hash([9]),GameId=f.Game,SaveSetId=f.Set});Assert.False(RetentionGcService.Eligible(f.Store.State,f.Store.Commits,f.Candidate));Assert.Equal(0,(await f.Gc.RunAsync(f.Game)).Deleted);Assert.Equal(0,f.Store.DeleteCalls);
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Parseable_but_invalid_gc_journal_blocks_delete_without_aborting_maintenance(bool missingCandidate)
    {
        var f=await FixtureAsync();Directory.CreateDirectory(f.Journals);var file=Path.Combine(f.Journals,$"{f.Game:N}-broken.json");
        var value=new RetentionGcJournal(f.Game,missingCandidate?null!:f.Candidate,missingCandidate?RetentionGcStage.Prepared:(RetentionGcStage)999,0,null);
        var json=JsonSerializer.Serialize(value);await File.WriteAllTextAsync(file,json);
        var result=await f.Gc.RunAsync(f.Game);Assert.Equal(0,result.Deleted);Assert.Equal(1,result.Blocked);Assert.Equal(0,f.Store.DeleteCalls);Assert.Equal(json,await File.ReadAllTextAsync(file));
    }
    [Fact] public async Task Pending_audit_corruption_and_young_archive_block_delete()
    {
        var f=await FixtureAsync();f.Store.Corrupt=true;Assert.Equal(0,(await f.Gc.RunAsync(f.Game)).Deleted);Assert.DoesNotContain("orphan",f.Store.State.GcRetiredPackageIds);Assert.Equal(0,f.Store.DeleteCalls);f.Store.Corrupt=false;f.Store.Candidate=f.Candidate with{ArchivedUtc=DateTimeOffset.UtcNow.AddDays(-1)};Assert.Equal(0,(await f.Gc.RunAsync(f.Game)).Deleted);
    }
    [Fact] public async Task Selective_delete_requires_fresh_audit_and_remote_retirement()
    {
        var f=await FixtureAsync();var result=await f.Gc.RunAsync(f.Game);Assert.Equal(1,result.Deleted);Assert.Equal(0,result.Blocked);Assert.Equal(1,f.Store.DeleteCalls);Assert.False(f.Store.Present);Assert.Contains("orphan",f.Store.State.GcRetiredPackageIds);Assert.Equal("N1",f.Store.State.CurrentCommitId);Assert.Equal("N",f.Store.State.PreviousCommitId);Assert.Equal("N1",f.Store.State.HistoryAuditedThrough);Assert.True(f.Store.AuditWrites>=3);
    }
    [Fact] public async Task Lost_response_after_delete_reconciles_after_restart_without_duplicate_delete()
    {
        var f=await FixtureAsync();f.Store.LoseDeleteResponse=true;var first=await f.Gc.RunAsync(f.Game);Assert.Equal(1,first.Blocked);Assert.False(f.Store.Present);var restarted=new RetentionGcService(f.Store,new DeferredHistoryAuditService(f.Store,f.Repo,f.Jobs),f.Journals);var second=await restarted.RunAsync(f.Game);Assert.Equal(1,second.Deleted);Assert.Equal(0,second.Blocked);Assert.Equal(1,f.Store.DeleteCalls);
    }
    [Fact] public async Task Lost_response_after_retirement_reconciles_remote_tombstone()
    {
        var f=await FixtureAsync();f.Store.LoseRetireResponse=true;Assert.Equal(1,(await f.Gc.RunAsync(f.Game)).Blocked);Assert.True(f.Store.Present);Assert.Contains("orphan",f.Store.State.GcRetiredPackageIds);var restarted=new RetentionGcService(f.Store,new DeferredHistoryAuditService(f.Store,f.Repo,f.Jobs),f.Journals);Assert.Equal(1,(await restarted.RunAsync(f.Game)).Deleted);Assert.Equal(1,f.Store.DeleteCalls);
    }
    [Fact] public async Task Crash_after_delete_before_checkpoint_reconciles_without_second_delete()
    {
        var f=await FixtureAsync();f.Store.CrashAfterDelete=true;await Assert.ThrowsAsync<OperationCanceledException>(()=>f.Gc.RunAsync(f.Game));Assert.False(f.Store.Present);var restarted=new RetentionGcService(f.Store,new DeferredHistoryAuditService(f.Store,f.Repo,f.Jobs),f.Journals);Assert.Equal(1,(await restarted.RunAsync(f.Game)).Deleted);Assert.Equal(1,f.Store.DeleteCalls);
    }
    [Fact] public async Task Offline_keeps_journal_and_retries_after_reconnect()
    {
        var f=await FixtureAsync();f.Store.Offline=true;Assert.Equal(0,(await f.Gc.RunAsync(f.Game)).Deleted);Assert.True(f.Store.Present);f.Store.Offline=false;Assert.Equal(1,(await new RetentionGcService(f.Store,new DeferredHistoryAuditService(f.Store,f.Repo,f.Jobs),f.Journals).RunAsync(f.Game)).Deleted);
    }
    [Fact] public async Task Multi_pc_stale_writer_cannot_delete_or_publish_retired_package()
    {
        var f=await FixtureAsync();f.Store.AdvanceDuringRetirement=true;Assert.Equal(0,(await f.Gc.RunAsync(f.Game)).Deleted);Assert.True(f.Store.Present);Assert.Equal("N2",f.Store.State.CurrentCommitId);Assert.Equal(0,f.Store.DeleteCalls);f.Store.AdvanceDuringRetirement=false;f.Store.State.CurrentCommitId="N1";f.Store.State.CurrentPackageId="pkg-n1";f.Store.State.PreviousCommitId="N";f.Store.State.PreviousPackageId="pkg-n";f.Store.State.HistoryAuditState=HistoryAuditStage.Pending;Assert.Equal(1,(await f.Gc.RunAsync(f.Game)).Deleted);var stale=f.Store.CloneState();stale.CurrentPackageId="orphan";await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.WriteStateAsync(stale));Assert.False(f.Store.Present);
    }
    [Fact] public async Task Repeat_gc_is_idempotent()
    {
        var f=await FixtureAsync();Assert.Equal(1,(await f.Gc.RunAsync(f.Game)).Deleted);Assert.Equal(0,(await f.Gc.RunAsync(f.Game)).Deleted);Assert.Equal(1,f.Store.DeleteCalls);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task New_revision_of_same_orphan_restarts_retirement_and_recovers_after_restart(bool alreadyRetired)
    {
        var f=await FixtureAsync();f.Store.LoseRetireResponse=true;Assert.Equal(1,(await f.Gc.RunAsync(f.Game)).Blocked);Assert.True(f.Store.Present);
        if(alreadyRetired)
        {
            var file=Assert.Single(Directory.GetFiles(f.Journals,"*.json"));var prior=JsonSerializer.Deserialize<RetentionGcJournal>(await File.ReadAllTextAsync(file))!;
            await File.WriteAllTextAsync(file,JsonSerializer.Serialize(prior with{Stage=RetentionGcStage.Retired}));
        }
        f.Store.Candidate=f.Candidate with{ETag="E-new"};
        var restarted=new RetentionGcService(f.Store,new DeferredHistoryAuditService(f.Store,f.Repo,f.Jobs),f.Journals);
        var result=await restarted.RunAsync(f.Game);Assert.Equal(1,result.Deleted);Assert.Equal(0,result.Blocked);Assert.Equal(1,f.Store.DeleteCalls);Assert.False(f.Store.Present);
        var journal=JsonSerializer.Deserialize<RetentionGcJournal>(await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(f.Journals,"*.json"))))!;
        Assert.Equal("E-new",journal.Candidate.ETag);Assert.Equal(RetentionGcStage.Completed,journal.Stage);
    }
    [Theory]
    [InlineData("package")]
    [InlineData("parent")]
    [InlineData("age")]
    [InlineData("weak-etag")]
    public async Task Changed_orphan_identity_or_weak_revision_never_refreshes_delete_intent(string change)
    {
        var f=await FixtureAsync();f.Store.LoseRetireResponse=true;Assert.Equal(1,(await f.Gc.RunAsync(f.Game)).Blocked);
        f.Store.Candidate=change switch
        {
            "package"=>f.Candidate with{ETag="E-new",PackageId="different-package"},
            "parent"=>f.Candidate with{ETag="E-new",ParentId="different-parent"},
            "age"=>f.Candidate with{ETag="E-new",ArchivedUtc=f.Candidate.ArchivedUtc.AddSeconds(1)},
            _=>f.Candidate with{ETag="W/E-new"}
        };
        var result=await f.Gc.RunAsync(f.Game);Assert.Equal(0,result.Deleted);Assert.True(result.Blocked>0);Assert.True(f.Store.Present);Assert.Equal(0,f.Store.DeleteCalls);
        var journal=JsonSerializer.Deserialize<RetentionGcJournal>(await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(f.Journals,"*.json"))))!;
        Assert.Equal(f.Candidate,journal.Candidate);
    }
    [Fact] public async Task Reappeared_object_after_recorded_delete_cannot_refresh_old_delete_intent()
    {
        var f=await FixtureAsync();Assert.Equal(1,(await f.Gc.RunAsync(f.Game)).Deleted);
        var file=Assert.Single(Directory.GetFiles(f.Journals,"*.json"));var journal=JsonSerializer.Deserialize<RetentionGcJournal>(await File.ReadAllTextAsync(file))!;
        await File.WriteAllTextAsync(file,JsonSerializer.Serialize(journal with{Stage=RetentionGcStage.Deleted}));
        f.Store.Present=true;f.Store.Candidate=f.Candidate with{ETag="E-reappeared"};
        var result=await f.Gc.RunAsync(f.Game);Assert.Equal(0,result.Deleted);Assert.Equal(1,result.Blocked);Assert.True(f.Store.Present);Assert.Equal(1,f.Store.DeleteCalls);
        Assert.Equal(f.Candidate,JsonSerializer.Deserialize<RetentionGcJournal>(await File.ReadAllTextAsync(file))!.Candidate);
    }
    [Fact] public async Task Several_candidates_and_later_gc_reuse_verified_bytes_but_recheck_remote_revisions()
    {
        var f=await FixtureAsync();f.Store.OtherCandidates.Add(f.Candidate with{FileId="file-orphan-2",PackageId="orphan-2"});
        Assert.Equal(2,(await f.Gc.RunAsync(f.Game)).Deleted);
        Assert.Equal(2,f.Store.ContentReadCount);Assert.Equal(2,f.Store.ContentBytesRead); // one byte per referenced synthetic package
        Assert.Equal(8,f.Store.CommitListReadCount); // forced audit + inventory + three fresh reads per candidate
        var commitBytesPerRead=f.Store.Commits.Sum(value=>JsonSerializer.SerializeToUtf8Bytes(value).Length);
        Assert.Equal(8*commitBytesPerRead,f.Store.CommitJsonBytesRead); // prior path: 10 reads / 10*commitBytesPerRead
        Console.WriteLine($"GC synthetic commit JSON: before=10 reads/{10*commitBytesPerRead} bytes; after={f.Store.CommitListReadCount} reads/{f.Store.CommitJsonBytesRead} bytes. State reads avoided=2");
        var revisions=f.Store.RevisionReadCount;var stateReads=f.Store.StateReadCount;Assert.True(revisions>=2);Assert.True(stateReads>=5); // fresh checks around both deletes
        Assert.Equal(0,(await new RetentionGcService(f.Store,new DeferredHistoryAuditService(f.Store,f.Repo,f.Jobs),f.Journals).RunAsync(f.Game)).Deleted);
        Assert.Equal(10,f.Store.CommitListReadCount);Assert.Equal(10*commitBytesPerRead,f.Store.CommitJsonBytesRead);Assert.Equal(2,f.Store.ContentReadCount);Assert.Equal(2,f.Store.ContentBytesRead);Assert.True(f.Store.RevisionReadCount>revisions);
    }
    [Fact] public async Task Change_after_retirement_is_detected_before_delete()
    {
        var f=await FixtureAsync();f.Store.ReferenceAfterRetirement=true;
        var result=await f.Gc.RunAsync(f.Game);
        Assert.Equal(0,result.Deleted);Assert.Equal(1,result.Blocked);Assert.Equal(0,f.Store.DeleteCalls);
        Assert.True(f.Store.Present);Assert.Contains("orphan",f.Store.State.GcRetiredPackageIds);
    }
    [Fact] public async Task Changed_package_revision_after_retirement_blocks_delete()
    {
        var f=await FixtureAsync();f.Store.ReviseAfterRetirement=true;
        var result=await f.Gc.RunAsync(f.Game);
        Assert.Equal(0,result.Deleted);Assert.Equal(1,result.Blocked);Assert.Equal(0,f.Store.DeleteCalls);Assert.True(f.Store.Present);
    }
    [Fact] public async Task Changed_revision_forces_new_content_verification_and_corruption_blocks_gc()
    {
        var f=await FixtureAsync();Assert.Equal(1,(await f.Gc.RunAsync(f.Game)).Deleted);Assert.Equal(2,f.Store.ContentReadCount);
        f.Store.RevisionN="E2";Assert.Equal(0,(await f.Gc.RunAsync(f.Game)).Deleted);Assert.Equal(3,f.Store.ContentReadCount);
        f.Store.RevisionN="E3";f.Store.Corrupt=true;f.Store.OtherCandidates.Add(f.Candidate with{FileId="file-new",PackageId="new"});
        Assert.Equal(0,(await f.Gc.RunAsync(f.Game)).Deleted);Assert.Equal(0,f.Store.DeleteCallsFor("file-new"));
    }
    [Fact] public async Task Offline_revision_check_fails_closed_without_delete()
    {
        var f=await FixtureAsync();Assert.Equal(1,(await f.Gc.RunAsync(f.Game)).Deleted);
        f.Store.OtherCandidates.Add(f.Candidate with{FileId="file-new",PackageId="new"});f.Store.Offline=true;
        Assert.Equal(0,(await f.Gc.RunAsync(f.Game)).Deleted);Assert.Equal(0,f.Store.DeleteCallsFor("file-new"));
    }
    [Fact] public async Task Concurrent_audits_of_same_packages_download_each_only_once()
    {
        var f=await FixtureAsync();f.Store.State.HistoryAuditState=HistoryAuditStage.Completed;f.Store.State.HistoryAuditedThrough="N1";
        var other=new DeferredHistoryAuditService(f.Store,f.Repo,f.Jobs);
        var results=await Task.WhenAll(new DeferredHistoryAuditService(f.Store,f.Repo,f.Jobs).RevalidateForGcAsync(f.Game),other.RevalidateForGcAsync(f.Game));
        Assert.All(results,Assert.True);Assert.Equal(2,f.Store.ContentReadCount);
    }
    [Fact] public async Task Changed_metadata_or_unreadable_durable_attestation_never_authorizes_delete()
    {
        var f=await FixtureAsync();Assert.Equal(1,(await f.Gc.RunAsync(f.Game)).Deleted);
        f.Store.OtherCandidates.Add(f.Candidate with{FileId="file-new",PackageId="new"});
        f.Store.MetadataCorrupt=true;Assert.Equal(0,(await f.Gc.RunAsync(f.Game)).Deleted);Assert.Equal(0,f.Store.DeleteCallsFor("file-new"));
        f.Store.MetadataCorrupt=false;
        foreach(var file in Directory.GetFiles(f.Jobs,"*.dat",SearchOption.AllDirectories))await File.WriteAllBytesAsync(file,[1,2,3]);
        Assert.Equal(1,(await f.Gc.RunAsync(f.Game)).Deleted);Assert.True(f.Store.ContentReadCount>=4);
    }
    [Fact] public async Task Unreadable_durable_journal_blocks_all_delete()
    {
        var f=await FixtureAsync();Directory.CreateDirectory(f.Journals);await File.WriteAllTextAsync(Path.Combine(f.Journals,$"{f.Game:N}-broken.json"),"{");var result=await f.Gc.RunAsync(f.Game);Assert.Equal(0,result.Deleted);Assert.Equal(1,result.Blocked);Assert.True(f.Store.Present);Assert.Equal(0,f.Store.DeleteCalls);
    }
    [Fact] public async Task Concurrent_instances_do_not_run_gc_for_the_same_game()
    {
        var f=await FixtureAsync();var reached=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first=new RetentionGcService(f.Store,new DeferredHistoryAuditService(f.Store,f.Repo,f.Jobs),f.Journals,afterDelete:async _=>{reached.SetResult();await release.Task;});
        var running=first.RunAsync(f.Game);await reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second=await f.Gc.RunAsync(f.Game);Assert.Equal(1,second.Blocked);Assert.Equal(0,second.Deleted);Assert.Equal(1,f.Store.DeleteCalls);
        release.SetResult();Assert.Equal(1,(await running).Deleted);
    }
    private async Task<(Guid Game,Guid Set,CloudStateRepository Repo,FakeStore Store,ArchivedPackageCandidate Candidate,RetentionGcService Gc,string Jobs,string Journals)> FixtureAsync()
    {
        var game=Guid.NewGuid();var set=CloudIdentity.SaveSetId(game);var paths=new AppPaths(false,Path.Combine(root,"db"),deviceIdOverride:Guid.NewGuid());var db=new SqliteDatabase(paths);await db.InitializeAsync();var repo=new CloudStateRepository(db);var candidate=new ArchivedPackageCandidate("file-orphan","orphan","recovery","E-orphan",DateTimeOffset.UtcNow.AddDays(-40));var store=new FakeStore(game,set,candidate);var jobs=Path.Combine(root,"repair");var journals=Path.Combine(root,"gc");var gc=new RetentionGcService(store,new DeferredHistoryAuditService(store,repo,jobs),journals);return(game,set,repo,store,candidate,gc,jobs,journals);
    }
    private static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    private sealed class FakeStore(Guid game,Guid set,ArchivedPackageCandidate original):IImmutableCloudStore,IRetentionGcStore,ICloudPackageRepairStore,ICloudPackageRevisionStore
    {
        private int revision=1;public bool Present=true,Corrupt,MetadataCorrupt,Offline,LoseDeleteResponse,LoseRetireResponse,CrashAfterDelete,AdvanceDuringRetirement,ReferenceAfterRetirement,ReviseAfterRetirement;public int DeleteCalls,AuditWrites,ContentReadCount,ContentBytesRead,RevisionReadCount,StateReadCount,CommitListReadCount,CommitJsonBytesRead;public string RevisionN="E1",RevisionN1="E1";public ArchivedPackageCandidate Candidate=original;public readonly List<ArchivedPackageCandidate> OtherCandidates=[];private readonly Dictionary<string,int> deleteCounts=new(StringComparer.Ordinal);public int DeleteCallsFor(string id)=>deleteCounts.GetValueOrDefault(id);public readonly List<RemoteCommit> Commits=[new(){CommitId="N",PackageId="pkg-n",PackageHash=Hash([1]),GameId=game,SaveSetId=set},new(){CommitId="N1",ParentCommitId="N",PackageId="pkg-n1",PackageHash=Hash([2]),GameId=game,SaveSetId=set}];
        public RemoteCloudState State=new(){GameId=game,SaveSetId=set,CurrentCommitId="N1",CurrentPackageId="pkg-n1",PreviousCommitId="N",PreviousPackageId="pkg-n",HistoryAuditState=HistoryAuditStage.Pending,HistoryAuditTarget="N1"};
        public RemoteCloudState CloneState(){var value=JsonSerializer.Deserialize<RemoteCloudState>(JsonSerializer.Serialize(State))!;value.Revision=new("state","E"+revision);return value;}
        public Task<RemoteCloudState?> ReadStateAsync(Guid id,CancellationToken ct=default){if(Offline)throw new IOException("offline");StateReadCount++;return Task.FromResult<RemoteCloudState?>(CloneState());}
        public Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid id,CancellationToken ct=default){if(Offline)throw new IOException("offline");CommitListReadCount++;CommitJsonBytesRead+=Commits.Sum(value=>JsonSerializer.SerializeToUtf8Bytes(value).Length);return Task.FromResult<IReadOnlyList<RemoteCommit>>(Commits.ToArray());}
        public Task<Stream> OpenPackageAsync(Guid id,string package,CancellationToken ct=default){if(Offline)throw new IOException("offline");return Task.FromResult<Stream>(new MemoryStream(package=="pkg-n"&&Corrupt?[8]:package=="pkg-n"?[1]:[2],false));}
        private IReadOnlyDictionary<string,string> PackageMetadata(string package)=>new Dictionary<string,string>{{"gshGame",MetadataCorrupt?Guid.NewGuid().ToString("N"):game.ToString("N")},{"gshSaveSet",set.ToString("N")},{"gshPackage",package},{"gshSha256",Commits.Single(value=>value.PackageId==package).PackageHash}};
        public Task<CloudPackageRevision?> ReadPackageRevisionAsync(Guid id,string package,CancellationToken ct=default){if(Offline)throw new IOException("offline");RevisionReadCount++;return Task.FromResult<CloudPackageRevision?>(new("file-"+package,package=="pkg-n"?RevisionN:RevisionN1,PackageMetadata(package)));}
        public Task<CloudPackageObservation?> InspectPackageAsync(Guid id,string package,CancellationToken ct=default){if(Offline)throw new IOException("offline");ContentReadCount++;var bytes=package=="pkg-n"&&Corrupt?new byte[]{8}:package=="pkg-n"?new byte[]{1}:new byte[]{2};ContentBytesRead+=bytes.Length;return Task.FromResult<CloudPackageObservation?>(new("file-"+package,package=="pkg-n"?RevisionN:RevisionN1,bytes.Length,Hash(bytes),PackageMetadata(package)));}
        public Task<CloudPackageRepairResult> RepairCorruptPackageAsync(CloudPackageRepairTarget target,SavePackageRecord replacement,CancellationToken ct=default)=>Task.FromResult(new CloudPackageRepairResult(CloudPackageRepairStatus.Missing));
        public Task WriteStateAsync(RemoteCloudState value,CancellationToken ct=default)
        {
            if(Offline)throw new IOException("offline");if(AdvanceDuringRetirement&&value.GcRetiredPackageIds.Contains("orphan")){AdvanceDuringRetirement=false;State.CurrentCommitId="N2";State.CurrentPackageId="pkg-n2";revision++;}
            if(value.Revision?.ETag!="E"+revision)throw new IOException("CAS stale");value.GcRetiredPackageIds=State.GcRetiredPackageIds.Concat(value.GcRetiredPackageIds).Distinct(StringComparer.Ordinal).ToList();if(value.GcRetiredPackageIds.Contains(value.CurrentPackageId??"",StringComparer.Ordinal)||value.GcRetiredPackageIds.Contains(value.PreviousPackageId??"",StringComparer.Ordinal))throw new InvalidDataException("retired package");State=JsonSerializer.Deserialize<RemoteCloudState>(JsonSerializer.Serialize(value))!;revision++;if(value.HistoryAuditState is HistoryAuditStage.Running or HistoryAuditStage.Verified or HistoryAuditStage.Completed)AuditWrites++;if(ReferenceAfterRetirement&&value.GcRetiredPackageIds.Contains("orphan")){ReferenceAfterRetirement=false;Commits.Add(new(){CommitId="concurrent",PackageId="orphan",PackageHash=Hash([9]),GameId=game,SaveSetId=set});}if(ReviseAfterRetirement&&value.GcRetiredPackageIds.Contains("orphan")){ReviseAfterRetirement=false;RevisionN="E2";Corrupt=true;}if(LoseRetireResponse&&value.GcRetiredPackageIds.Contains("orphan")){LoseRetireResponse=false;throw new IOException("retirement response lost");}return Task.CompletedTask;
        }
        public Task<IReadOnlyList<ArchivedPackageCandidate>> ListArchivedPackagesAsync(Guid id,CancellationToken ct=default){if(Offline)throw new IOException("offline");return Task.FromResult<IReadOnlyList<ArchivedPackageCandidate>>(Present?[Candidate,..OtherCandidates]:OtherCandidates.ToArray());}
        public Task<bool> DeleteArchivedPackageAsync(Guid id,ArchivedPackageCandidate candidate,CancellationToken ct=default){if(Offline)throw new IOException("offline");if(candidate.FileId==Candidate.FileId&&!Present||candidate.FileId!=Candidate.FileId&&OtherCandidates.All(value=>value.FileId!=candidate.FileId))return Task.FromResult(true);if(!State.GcRetiredPackageIds.Contains(candidate.PackageId)||State.HistoryAuditState!=HistoryAuditStage.Completed)throw new InvalidDataException();DeleteCalls++;deleteCounts[candidate.FileId]=DeleteCallsFor(candidate.FileId)+1;if(candidate.FileId==Candidate.FileId)Present=false;else OtherCandidates.RemoveAll(value=>value.FileId==candidate.FileId);if(CrashAfterDelete){CrashAfterDelete=false;throw new OperationCanceledException("crash boundary");}if(LoseDeleteResponse){LoseDeleteResponse=false;throw new IOException("response lost");}return Task.FromResult(true);}
        public Task PutPackageAsync(SavePackageRecord package,CancellationToken ct=default)=>Task.CompletedTask;public Task PutCommitAsync(RemoteCommit commit,CancellationToken ct=default)=>Task.CompletedTask;public Task<SessionLease?> ReadLeaseAsync(Guid id,CancellationToken ct=default)=>Task.FromResult<SessionLease?>(null);public Task WriteLeaseAsync(SessionLease lease,CancellationToken ct=default)=>Task.CompletedTask;public Task<IReadOnlyList<string>> CollectGarbageAsync(Guid id,IReadOnlySet<string> ids,DateTimeOffset olderThan,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<string>>([]);
    }
}
