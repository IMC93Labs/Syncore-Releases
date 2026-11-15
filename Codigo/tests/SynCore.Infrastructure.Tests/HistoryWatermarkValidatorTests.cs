using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class HistoryWatermarkValidatorTests
{
 private static async Task<(FakeDeferredHistoryScenario r,DeferredHistoryDriveScenarioAdapter a)> New(string? watermark){var r=FakeDeferredHistoryScenario.Create();await r.WriteStateAsync((await r.StateAsync())with{HistoryAuditedThrough=watermark,AuditPending=watermark is null});return(r,new(r,r.Probe,r.Game,r.SaveSet));}
 [Theory][InlineData("N+1",HistoryWatermarkValidation.Valid)][InlineData("N",HistoryWatermarkValidation.Valid)][InlineData("N+2",HistoryWatermarkValidation.AheadOfCurrent)][InlineData("X",HistoryWatermarkValidation.RevisionNotFound)]public async Task T1_T5(string value,HistoryWatermarkValidation expected){var x=await New(value);Assert.Equal(expected,await x.a.ValidateHistoryWatermarkAsync());}
 [Fact]public async Task T2_missing(){var x=await New(null);Assert.Equal(HistoryWatermarkValidation.Missing,await x.a.ValidateHistoryWatermarkAsync());Assert.False(await x.a.CanRunGcAsync());}
 [Fact]public async Task T3_unreadable(){var x=await New("N");Assert.Equal(HistoryWatermarkValidation.Unreadable,await x.a.ValidateHistoryWatermarkAsync("{"));}
 [Fact]public async Task T6_chain_mismatch(){var x=await New("N-2");x.r.BreakChain();Assert.Equal(HistoryWatermarkValidation.ChainMismatch,await x.a.ValidateHistoryWatermarkAsync());}
 [Fact]public async Task T7_T12(){var x=await New("N+2");var before=await x.a.ReadStateAsync();Assert.NotEqual(HistoryWatermarkValidation.Valid,await x.a.ValidateHistoryWatermarkAsync());var invalid=await x.a.ReadStateAsync();Assert.True(invalid.AuditPending);Assert.False(await x.a.CanRunGcAsync());Assert.Equal(before.Current,invalid.Current);Assert.Equal(before.Previous,invalid.Previous);await x.r.WriteStateAsync(before with{HistoryAuditedThrough="N+1",AuditPending=false,LastAudit=DeferredAuditResult.Completed});Assert.Equal(HistoryWatermarkValidation.Valid,await x.a.ValidateHistoryWatermarkAsync());Assert.True(await x.a.CanRunGcAsync());}
}
