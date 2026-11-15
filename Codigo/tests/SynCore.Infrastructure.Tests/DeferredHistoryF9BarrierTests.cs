using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DeferredHistoryF9BarrierTests
{
    [Fact] public async Task Deterministic_barrier_corrupts_target_during_audit_and_blocks_watermark()
    {
        var backend=FakeDeferredHistoryScenario.Create();var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var adapter=new DeferredHistoryDriveScenarioAdapter(backend,backend.Probe,backend.Game,backend.SaveSet,async(revision,ct)=>{if(revision.Id!="N-2")return;entered.TrySetResult();await release.Task.WaitAsync(ct);});var audit=adapter.RunDeferredHistoryAuditAsync();await entered.Task;backend.CorruptPackageSameSize();release.TrySetResult();Assert.Equal(DeferredAuditResult.CorruptPackage,await audit);var failed=await adapter.ReadStateAsync();Assert.Null(failed.HistoryAuditedThrough);Assert.True(failed.AuditPending);Assert.False(await adapter.CanRunGcAsync());Assert.Equal("N+1",failed.Current);Assert.Equal("N",failed.Previous);backend.Repair();Assert.Equal(DeferredAuditResult.Completed,await adapter.RunDeferredHistoryAuditAsync());Assert.Equal("N+1",(await adapter.ReadStateAsync()).HistoryAuditedThrough);Assert.True(await adapter.CanRunGcAsync());
    }
}
