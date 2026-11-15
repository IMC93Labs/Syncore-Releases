using SynCore.ControllerVirtualization.Shared;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ProductCompatibilityIdentityTests
{
    [Fact] public void VisibleIdentityIsSynCore(){Assert.Equal("SYNCORE",ProductIdentity.DisplayName);Assert.Equal("ALL YOUR GAMES / SYNC",ProductIdentity.Claim);Assert.Equal("IMC93Labs",ProductIdentity.Publisher);Assert.StartsWith(ProductIdentity.DisplayName,AppVersionInfo.AboutTitle);}
    [Fact] public void InstallerUpgradeIdentityIsFrozen(){var installer=File.ReadAllText(Path.Combine(RepositoryRoot(),"Codigo","installer","SynCore.iss"));Assert.Equal("{8B37C3E4-0A92-4D3A-AE8D-8DA8DC0BB127}",LegacyGameSyncHubCompatibility.InnoAppId);Assert.Contains("#define GshAppId \"{{8B37C3E4-0A92-4D3A-AE8D-8DA8DC0BB127}\"",installer);}
    [Fact] public void LocalDataAndDatabaseIdentityAreFrozen(){var local=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));var paths=new AppPaths(false,local,environmentReader:_=>null,deviceIdOverride:Guid.Empty);Assert.Equal(Path.Combine(local,"SynCore"),paths.Root);Assert.Equal(LegacyGameSyncHubCompatibility.DatabaseFileName,Path.GetFileName(paths.DatabasePath));Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"GameSyncHub.ControllerDeviceBroker"),Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),ControllerVirtualizationPrivilegePolicy.BrokerService));}
    [Fact] public void DpapiDriveAndControllerIdentitiesAreFrozen(){var infrastructure=Path.Combine(RepositoryRoot(),"Codigo","src","SynCore.Infrastructure");var oauth=File.ReadAllText(Path.Combine(infrastructure,"GoogleOAuthServices.cs"));var drive=File.ReadAllText(Path.Combine(infrastructure,"GoogleDriveServices.cs"));Assert.Contains("LegacyGameSyncHubCompatibility.DpapiEntropyPrefix",oauth);Assert.Contains("LegacyGameSyncHubCompatibility.DriveAppMarker",drive);Assert.Contains("LegacyGameSyncHubCompatibility.DriveCurrentRootName",drive);Assert.Equal("GameSyncHub",LegacyGameSyncHubCompatibility.DpapiEntropyPrefix);Assert.Equal("Game Sync Hub Server",LegacyGameSyncHubCompatibility.DriveManagedRootName);Assert.Equal("game-sync-hub",LegacyGameSyncHubCompatibility.DriveAppMarker);Assert.Equal("GameSyncHub.ControllerDeviceBroker",ControllerVirtualizationPrivilegePolicy.BrokerService);Assert.Equal("GameSyncHub.ControllerDeviceBroker.v1",ControllerVirtualizationPrivilegePolicy.BrokerPipe);Assert.Equal(0x47534839,ControllerVirtualizationPrivilegePolicy.ProtocolMagic);}
    [Fact] public void SaveSetIdentityRemainsDeterministic(){var game=Guid.Parse("11111111-2222-4333-8444-555555555555");Assert.Equal(CloudIdentity.SaveSetId(game),CloudIdentity.SaveSetId(game));Assert.NotEqual(Guid.Empty,CloudIdentity.SaveSetId(game));}
    private static string RepositoryRoot()=>Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../.."));
}
