using SynCore.Core;
using SynCore.Infrastructure;

namespace SynCore.App.Services;

internal enum DriveCompositionKind { Production,FakeIsolated }

internal static class AppCompositionPolicy
{
    internal static IAntiUacTaskPlatform AntiUacPlatform(AppPaths paths)=>paths.IsIsolatedTestMode?new FakeAntiUacTaskPlatform():new WindowsAntiUacTaskPlatform(paths);
    internal static IAutoStartManager AutoStartManager(AppPaths paths)=>paths.IsIsolatedTestMode?new FakeAutoStartManager(paths):new WindowsUserAutoStartManager(paths);
    internal static DriveCompositionKind Drive(bool demo,bool repairSimulation)=>demo||repairSimulation?DriveCompositionKind.FakeIsolated:DriveCompositionKind.Production;
}
