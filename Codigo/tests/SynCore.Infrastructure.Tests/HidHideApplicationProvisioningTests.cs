using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class HidHideApplicationProvisioningTests
{
    private static readonly string A=Path.GetFullPath(@"C:\GSH\A");
    private static readonly string B=Path.GetFullPath(@"D:\GSH\B");

    [Fact]public void RegistersExactSynCorePath(){var plan=HidHideApplicationProvisioning.Plan(A,null,[]);Assert.Equal(Path.Combine(A,"SynCore.exe"),plan.CurrentExecutable);Assert.Single(plan.Add);}
    [Fact]public void DoesNotAcceptArbitraryManagedExecutable()=>Assert.Throws<InvalidOperationException>(()=>HidHideApplicationProvisioning.Plan(A,@"C:\Tools\other.exe",[@"C:\Tools\other.exe"]));
    [Fact]public void RepeatedProvisioningIsIdempotent(){var exe=Path.Combine(A,"SynCore.exe");var plan=HidHideApplicationProvisioning.Plan(A,exe,[exe]);Assert.Empty(plan.Add);Assert.Empty(plan.Remove);}
    [Fact]public void ChangedPathOnlyReplacesPreviousManagedEntry(){var old=Path.Combine(A,"GameSyncHub.exe");var unrelated=@"C:\Tools\ControllerRc9Harness.exe";var plan=HidHideApplicationProvisioning.Plan(B,old,[old,unrelated]);Assert.Equal([old],plan.Remove);Assert.DoesNotContain(unrelated,plan.Remove);Assert.Single(plan.Add);}
    [Fact]public void CleanupRemovesOnlyManagedSynCoreEntry(){var exe=Path.Combine(A,"SynCore.exe");Assert.Equal([exe],HidHideApplicationProvisioning.Cleanup(exe,[exe,@"C:\Tools\other.exe"]));}
    [Fact]public void PlanContainsNoGlobalCloakingMutation(){var plan=HidHideApplicationProvisioning.Plan(A,null,[]);Assert.All(plan.Add.Concat(plan.Remove),value=>Assert.EndsWith("SynCore.exe",value,StringComparison.OrdinalIgnoreCase));}
    [Theory][InlineData(@"C:\GSH\A")][InlineData(@"D:\GSH\B")]
    public void ControllerTransportDoesNotAffectProvisionedApplication(string root){var plan=HidHideApplicationProvisioning.Plan(root,null,[]);Assert.Equal("SynCore.exe",Path.GetFileName(plan.CurrentExecutable));}
}
