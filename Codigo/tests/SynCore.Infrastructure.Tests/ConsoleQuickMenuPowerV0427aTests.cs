using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleQuickMenuPowerV0427aTests
{
    [Fact] public void HoldingButtonsDoesNotCreateRepeatedOrHiddenExitActions()
    {
        var processor=new GamepadStateProcessor(new FixedClock());
        Assert.Equal(ConsoleAction.Back,Assert.Single(processor.Process(new GamepadReading(0x2000,0,0))));
        Assert.Empty(processor.Process(new GamepadReading(0x2000,0,0)));
        Assert.Equal(ConsoleAction.Accept,Assert.Single(processor.Process(new GamepadReading(0x2000|0x1000,0,0))));
        Assert.Empty(processor.Process(new GamepadReading(0x2000|0x1000,0,0)));
        Assert.Equal(ConsoleBackTarget.None,ConsoleBackPolicy.Resolve(ConsoleView.Library,false));
        Assert.Equal(ConsoleBackTarget.PreviousView,ConsoleBackPolicy.Resolve(ConsoleView.QuickMenu,false));
    }

    [Fact] public void EscapeRequestsConfirmedExitOnlyAtConsoleRoot()
    {
        Assert.True(ConsoleEscapePolicy.RequestsExit(ConsoleView.Library,false));
        Assert.False(ConsoleEscapePolicy.RequestsExit(ConsoleView.Library,true));
        Assert.False(ConsoleEscapePolicy.RequestsExit(ConsoleView.QuickMenu,false));
        Assert.False(ConsoleEscapePolicy.RequestsExit(ConsoleView.Settings,false));
    }

    [Fact] public async Task ExitIsSingleBestEffortAndCancellationReturnsToIdle()
    {
        var powerRequests=0;var shutdown=new FakeShutdownService();
        var coordinator=new ConsolePowerCoordinator(()=>false,_=>{powerRequests++;return Task.FromResult(false);},shutdown);
        Assert.True(coordinator.TryBeginExitConfirmation());coordinator.CancelConfirmation();Assert.Equal(ConsolePowerState.Idle,coordinator.State);
        Assert.True(coordinator.TryBeginExitConfirmation());
        Assert.Equal(ConsolePowerResult.Completed,await coordinator.ConfirmExitAsync());
        Assert.Equal(ConsolePowerResult.Busy,await coordinator.ConfirmExitAsync());
        Assert.Equal(1,powerRequests);Assert.Equal(0,shutdown.Requests);Assert.Equal(ConsolePowerState.ExitingToTray,coordinator.State);
    }

    [Fact] public async Task ShutdownIsSingleAndCriticalWorkBlocksIt()
    {
        var unsafeOperation=true;var powerRequests=0;var shutdown=new FakeShutdownService();
        var coordinator=new ConsolePowerCoordinator(()=>unsafeOperation,_=>{powerRequests++;return Task.FromResult(true);},shutdown);
        Assert.True(coordinator.TryBeginShutdownConfirmation());
        Assert.Equal(ConsolePowerResult.Unsafe,await coordinator.ConfirmShutdownAsync());
        Assert.Equal(0,powerRequests);Assert.Equal(0,shutdown.Requests);Assert.Equal(ConsolePowerState.Idle,coordinator.State);
        unsafeOperation=false;Assert.True(coordinator.TryBeginShutdownConfirmation());
        Assert.Equal(ConsolePowerResult.Completed,await coordinator.ConfirmShutdownAsync());
        Assert.Equal(ConsolePowerResult.Busy,await coordinator.ConfirmShutdownAsync());
        Assert.Equal(1,powerRequests);Assert.Equal(1,shutdown.Requests);Assert.Equal(ConsolePowerState.ShuttingDown,coordinator.State);
    }

        private sealed class FixedClock : IMonotonicGamepadClock { public TimeSpan Now=>TimeSpan.Zero; }
    private sealed class FakeShutdownService : ISystemShutdownService
    {
        public int Requests { get; private set; }
        public Task<bool> RequestShutdownAsync(CancellationToken ct=default){Requests++;return Task.FromResult(true);}
    }
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
