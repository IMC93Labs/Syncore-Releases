using SynCore.App.Services;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class IsolatedCompositionTests
{
    [Fact] public void ExplicitDataRootOnlySubstitutesOperatingSystemSideEffectBoundaries(){var paths=new AppPaths(false,explicitDataRoot:Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")),explicitRootProbe:_=>{});Assert.IsType<FakeAntiUacTaskPlatform>(AppCompositionPolicy.AntiUacPlatform(paths));Assert.IsType<FakeAutoStartManager>(AppCompositionPolicy.AutoStartManager(paths));Assert.Equal(DriveCompositionKind.Production,AppCompositionPolicy.Drive(false,false));}
    [Fact] public void ProductionUsesWindowsBoundaries(){var paths=new AppPaths(false,environmentReader:_=>null);Assert.IsType<WindowsAntiUacTaskPlatform>(AppCompositionPolicy.AntiUacPlatform(paths));Assert.IsType<WindowsUserAutoStartManager>(AppCompositionPolicy.AutoStartManager(paths));}
    [Fact] public void FakeDriveIsExplicitlyLimitedToDemoAndRepairSimulation(){Assert.Equal(DriveCompositionKind.FakeIsolated,AppCompositionPolicy.Drive(true,false));Assert.Equal(DriveCompositionKind.FakeIsolated,AppCompositionPolicy.Drive(false,true));Assert.Equal(DriveCompositionKind.Production,AppCompositionPolicy.Drive(false,false));}
}
