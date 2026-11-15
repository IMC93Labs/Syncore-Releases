using SynCore.App.Services;
using SynCore.ControllerVirtualization.Shared;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class RuntimeBinaryIdentityM2ATests
{
    private static string Root=>Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../.."));
    private static string Read(params string[] parts)=>File.ReadAllText(Path.Combine([Root,.. parts]));

    [Fact] public void CurrentRuntimeNamesAreSynCore()
    {
        Assert.Equal("SynCore.exe",ProductIdentity.ExecutableFileName);
        Assert.Equal("SynCore.ControllerVirtualization.exe",ControllerVirtualizationPrivilegePolicy.HelperExecutable);
        Assert.Equal("SynCore.ControllerBroker.dll",ControllerVirtualizationPrivilegePolicy.BrokerAssembly);
    }

    [Fact] public void ExecutableProjectsEmitSynCoreNames()
    {
        Assert.Contains("<AssemblyName>SynCore</AssemblyName>",Read("Codigo","src","SynCore.App","SynCore.App.csproj"));
        Assert.Contains("<AssemblyName>SynCore.ControllerVirtualization</AssemblyName>",Read("Codigo","src","SynCore.ControllerVirtualization","SynCore.ControllerVirtualization.csproj"));
        Assert.Contains("<AssemblyName>SynCore.ControllerBroker</AssemblyName>",Read("Codigo","src","SynCore.ControllerBroker","SynCore.ControllerBroker.csproj"));
    }

    [Fact] public void InstallerTargetsSynCoreAndPreservesUpgradeIdentity()
    {
        var installer=Read("Codigo","installer","SynCore.iss");
        Assert.Contains("Filename: \"{app}\\SynCore.exe\"",installer);
        Assert.Contains("UninstallDisplayIcon={app}\\SynCore.exe",installer);
        Assert.Contains(LegacyGameSyncHubCompatibility.InnoAppId.Trim('{','}'),installer);
        Assert.Contains("LegacyUpdaterInvocation",installer);
    }

    [Fact] public void LegacyRelayIsStrictlySameDirectoryAndOneTime()
    {
        var root=Path.Combine(Path.GetTempPath(),"SynCore-M2A");
        Assert.True(LegacyRuntimeBinaryMigration.IsLegacyRelay(Path.Combine(root,LegacyGameSyncHubCompatibility.LegacyExecutableFileName),Path.Combine(root,ProductIdentity.ExecutableFileName)));
        Assert.False(LegacyRuntimeBinaryMigration.IsLegacyRelay(Path.Combine(root,"other.exe"),Path.Combine(root,ProductIdentity.ExecutableFileName)));
        Assert.False(LegacyRuntimeBinaryMigration.IsLegacyRelay(Path.Combine(root,LegacyGameSyncHubCompatibility.LegacyExecutableFileName),Path.Combine(root,"other",ProductIdentity.ExecutableFileName)));
    }

    [Fact] public void UpgradeDeletesOnlyKnownRuntimeFilesAndLeavesPersistentDataUntouched()
    {
        var installer=Read("Codigo","installer","SynCore.iss");
        Assert.Contains("ProvisionInstalledComponents;",installer);
        Assert.True(installer.IndexOf("ProvisionInstalledComponents;",StringComparison.Ordinal)<installer.IndexOf("FinalizeRuntimeBinaryMigration;",StringComparison.Ordinal));
        Assert.DoesNotContain("gamesynchub.db",installer,StringComparison.OrdinalIgnoreCase);
        Assert.Contains("RemoveLocalData := MsgBox",installer);
        Assert.DoesNotContain("[UninstallDelete]",installer);
        Assert.DoesNotContain("{commonappdata}",installer,StringComparison.OrdinalIgnoreCase);
    }

    [Fact] public void CurrentLaunchAndProvisioningConsumersUseSynCoreNames()
    {
        Assert.Contains("ProductIdentity.ExecutableFileName",Read("Codigo","src","SynCore.App","Services","SetupUpdateTransaction.cs"));
        Assert.Contains("SynCore.ControllerBroker.dll",Read("Codigo","scripts","install-controller-device-broker.ps1"));
        Assert.Contains("SynCore.exe",Read("Codigo","scripts","provision-syncore-hidhide.ps1"));
    }

    [Fact] public void PersistentControllerContractsRemainFrozen()
    {
        Assert.Equal("GameSyncHub.ControllerDeviceBroker",ControllerVirtualizationPrivilegePolicy.BrokerService);
        Assert.Equal("GameSyncHub.ControllerDeviceBroker.v1",ControllerVirtualizationPrivilegePolicy.BrokerPipe);
        Assert.Equal(0x47534839,ControllerVirtualizationPrivilegePolicy.ProtocolMagic);
    }
}
