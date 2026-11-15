using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DeferredHistoryF8MetadataTests
{
 [Fact] public async Task F8_inconsistent_metadata_local()
 {
  var remote=FakeDeferredHistoryScenario.Create();var adapter=new DeferredHistoryDriveScenarioAdapter(remote,remote.Probe,remote.Game,remote.SaveSet);
  var cases=new (Action Mutate,DeferredAuditResult Expected,string Marker)[]{(remote.MutateHistoricalHash,DeferredAuditResult.CorruptPackage,"F8_HASH_METADATA_REJECTED"),(remote.MutateHistoricalSize,DeferredAuditResult.CorruptPackage,"F8_SIZE_METADATA_REJECTED"),(remote.MutateHistoricalParent,DeferredAuditResult.CorruptCommit,"F8_PARENT_METADATA_REJECTED"),(remote.MutateHistoricalGame,DeferredAuditResult.InvalidMetadata,"F8_GAMEID_REJECTED"),(remote.MutateHistoricalSaveSet,DeferredAuditResult.InvalidMetadata,"F8_SAVESETID_REJECTED"),(remote.MutateHistoricalRevision,DeferredAuditResult.CorruptCommit,"F8_REVISION_REJECTED")};
  foreach(var item in cases)
  {
   remote.Repair();Assert.Equal(DeferredAuditResult.Completed,await adapter.RunDeferredHistoryAuditAsync());var healthy=await adapter.ReadStateAsync();Assert.Equal("N+1",healthy.HistoryAuditedThrough);Assert.True(await adapter.CanRunGcAsync());await remote.WriteStateAsync(healthy with{HistoryAuditedThrough="N",AuditPending=true,LastAudit=DeferredAuditResult.Pending});var before=await adapter.ReadStateAsync();item.Mutate();Assert.Equal(item.Expected,await adapter.RunDeferredHistoryAuditAsync());var rejected=await adapter.ReadStateAsync();Assert.Equal("N",rejected.HistoryAuditedThrough);Assert.True(rejected.AuditPending);Assert.False(await adapter.CanRunGcAsync());Assert.Equal(before.Current,rejected.Current);Assert.Equal(before.Previous,rejected.Previous);Console.WriteLine(item.Marker+"=PASS");remote.Repair();Assert.Equal(DeferredAuditResult.Completed,await adapter.RunDeferredHistoryAuditAsync());Assert.Equal("N+1",(await adapter.ReadStateAsync()).HistoryAuditedThrough);Assert.True(await adapter.CanRunGcAsync());
  }
  Console.WriteLine("F8_WATERMARK_BLOCKED=PASS");Console.WriteLine("F8_GC_BLOCKED=PASS");Console.WriteLine("F8_CURRENT_PREVIOUS=PASS");Console.WriteLine("F8_REPAIR_REAUDIT=PASS");
 }
}
