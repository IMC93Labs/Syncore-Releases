using SynCore.Infrastructure;
using System.Text.Json;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class RecoverableCorruptionAutoRepairTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-auto-repair-"+Guid.NewGuid().ToString("N"));
    private readonly AutoRepairIdentity identity=new(Guid.NewGuid(),Guid.NewGuid(),"revision-n", "revision-n-1");
    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}
    private AutoRepairSource Good(string id="sealed-local")=>new(id,identity,"HASH-N",true);
    private AutoRepairRequest Request(AutoRepairTargetKind kind=AutoRepairTargetKind.Current,IReadOnlyList<AutoRepairSource>? sources=null,bool currentHealthy=false)=>new(Guid.NewGuid(),kind,identity,sources??[Good()],currentHealthy);
    private readonly RepairTestClock clock=new();
    private RecoverableCorruptionAutoRepairService Service(FakeBackend backend)=>new(root,backend,clock);

    [Fact] public async Task T1_healthy_target_does_no_repair_work(){var b=new FakeBackend{Healthy=true};var r=await Service(b).RepairAsync(Request());Assert.Equal(AutoRepairDisposition.AlreadyHealthy,r.Disposition);Assert.Equal(0,b.RepairCount);Assert.Equal(1,b.HealthChecks);}
    [Fact] public async Task T2_historical_corruption_repairs_reaudits_without_repair_required(){var b=new FakeBackend();var r=await Service(b).RepairAsync(Request(AutoRepairTargetKind.History));Assert.True(r.Repaired&&r.AuditCompleted);Assert.False(r.RepairRequired);}
    [Fact] public async Task T3_current_same_revision_is_repaired_verified_and_retried(){var b=new FakeBackend();var r=await Service(b).RepairAsync(Request());Assert.True(r.Repaired);Assert.True(b.HealthChecks>=2);Assert.Equal(1,b.RepairCount);}
    [Fact] public void T4_previous_revision_never_causes_silent_rollback(){var previous=Good() with{Identity=identity with{RevisionId="revision-n-1",ParentRevisionId="revision-n-2"}};var d=RecoverableCorruptionAutoRepairService.Decide(Request(sources:[previous]));Assert.Equal(AutoRepairDisposition.NoGoodSource,d.Disposition);}
    [Fact] public async Task T5_repairable_metadata_is_auto_repaired(){var b=new FakeBackend();Assert.True((await Service(b).RepairAsync(Request(AutoRepairTargetKind.Metadata))).Repaired);}
    [Fact] public async Task T6_repairable_missing_object_is_auto_repaired(){var b=new FakeBackend();Assert.True((await Service(b).RepairAsync(Request(AutoRepairTargetKind.Missing))).Repaired);}
    [Fact] public async Task T7_offline_is_durable_retry_later(){var b=new FakeBackend{RepairError=new IOException("offline")};var request=Request();var r=await Service(b).RepairAsync(request);Assert.Equal(AutoRepairDisposition.RetryLater,r.Disposition);var journal=JsonSerializer.Deserialize<AutoRepairJournal>(await File.ReadAllTextAsync(Path.Combine(root,request.RepairId.ToString("N")+".json")));Assert.Equal(AutoRepairJournalStage.RetryPending,journal!.Stage);}
    [Fact] public async Task T8_restart_resumes_durable_repair(){var b=new FakeBackend{RepairError=new IOException("restart")};var request=Request();await Service(b).RepairAsync(request);b.RepairError=null;clock.Advance(TimeSpan.FromMinutes(3));var resumed=await Service(b).ResumePendingAsync();Assert.Single(resumed);Assert.True(resumed[0].Repaired);}
    [Fact] public async Task T9_lost_response_is_reconciled_without_duplicate(){var b=new FakeBackend{ThrowAfterRepair=true};var r=await Service(b).RepairAsync(Request());Assert.True(r.AuditCompleted);Assert.Equal(1,b.RepairCount);}
    [Fact] public async Task T10_applied_repair_with_pending_journal_is_idempotent(){var b=new FakeBackend{RepairError=new IOException("offline")};var request=Request();await Service(b).RepairAsync(request);var repairsBeforeResume=b.RepairCount;b.RepairError=null;b.Healthy=true;clock.Advance(TimeSpan.FromMinutes(3));var resumed=await Service(b).ResumePendingAsync();Assert.Single(resumed);Assert.Equal(repairsBeforeResume,b.RepairCount);}
    [Fact] public async Task T11_all_sources_corrupt_fail_safe(){var b=new FakeBackend();var bad=Good() with{Verified=false};var r=await Service(b).RepairAsync(Request(sources:[bad]));Assert.True(r.RepairRequired);Assert.Equal(0,b.RepairCount);}
    [Fact] public async Task T12_ambiguous_progress_is_not_auto_selected(){var b=new FakeBackend();var other=Good("other") with{ContentHash="OTHER"};var r=await Service(b).RepairAsync(Request(sources:[Good(),other]));Assert.Equal(AutoRepairDisposition.Ambiguous,r.Disposition);Assert.Equal(0,b.RepairCount);}
    [Fact] public async Task T13_historical_corruption_repairs_in_background_without_blocking_healthy_current(){var b=new FakeBackend();var r=await Service(b).RepairAsync(Request(AutoRepairTargetKind.History,currentHealthy:true));Assert.True(r.Repaired);Assert.True(r.CanPlaySafely);}
    [Fact] public async Task T14_completed_repair_enables_watermark_and_gc_contract(){var b=new FakeBackend();var r=await Service(b).RepairAsync(Request(AutoRepairTargetKind.History));Assert.True(r.AuditCompleted);Assert.True(b.WatermarkAdvanced);Assert.True(b.GcEnabled);}

    [Fact] public async Task HealthyReadbackWithoutCompletedAuditNeverAnnouncesSuccess()
    {
        var b=new FakeBackend{Healthy=true,ReauditResult=false};var r=await Service(b).RepairAsync(Request());Assert.False(r.AuditCompleted);Assert.Equal(AutoRepairDisposition.RetryLater,r.Disposition);Assert.Equal(0,b.RepairCount);
    }

    [Fact] public async Task RevokedAccessRequiresAuthorizationWithoutDiscardingVerifiedSource()
    {
        var b=new FakeBackend{RepairError=new GoogleDriveApiException(SynCore.Core.SaveSyncErrorCode.AccessDenied,"revoked",System.Net.HttpStatusCode.Forbidden)};
        var request=Request();var r=await Service(b).RepairAsync(request);Assert.True(r.RepairRequired);Assert.False(r.AuditCompleted);clock.Advance(TimeSpan.FromDays(2));Assert.Empty(await Service(b).ResumePendingAsync());Assert.True(request.Sources[0].Verified);
    }

    private sealed class FakeBackend:IRecoverableCorruptionRepairBackend
    {
        public bool Healthy;public int RepairCount;public int HealthChecks;public Exception? RepairError;public bool ThrowAfterRepair;public bool WatermarkAdvanced;public bool GcEnabled;public bool ReauditResult=true;
        public Task<bool> IsTargetHealthyAsync(AutoRepairRequest request,CancellationToken ct=default){HealthChecks++;return Task.FromResult(Healthy);}
        public Task RepairFromSourceAsync(AutoRepairRequest request,AutoRepairSource source,CancellationToken ct=default){RepairCount++;if(RepairError is not null)throw RepairError;Healthy=true;if(ThrowAfterRepair)throw new IOException("response lost");return Task.CompletedTask;}
        public Task<bool> ReauditAsync(AutoRepairRequest request,CancellationToken ct=default){WatermarkAdvanced=ReauditResult;GcEnabled=ReauditResult;return Task.FromResult(ReauditResult);}
    }
}
