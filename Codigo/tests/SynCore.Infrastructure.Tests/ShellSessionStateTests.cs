using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ShellSessionStateTests
{
    [Fact] public void DesktopConsoleDesktopAndHiddenTransitionsHaveOneAuthority(){var state=new ShellSessionStateCoordinator();Move(state,ShellSessionState.DesktopVisible);Move(state,ShellSessionState.ConsoleVisible);Move(state,ShellSessionState.DesktopVisible);Move(state,ShellSessionState.ResidentHidden);Assert.Equal(ShellSessionState.ResidentHidden,state.State);}
    [Fact] public void DoubleConsoleEntryAndExitAreIdempotent(){var state=new ShellSessionStateCoordinator();Move(state,ShellSessionState.DesktopVisible);Assert.True(state.TryBegin(ShellSessionState.ConsoleVisible));Assert.False(state.TryBegin(ShellSessionState.ConsoleVisible));state.Complete(ShellSessionState.ConsoleVisible);Assert.False(state.TryBegin(ShellSessionState.ConsoleVisible));Assert.True(state.TryBegin(ShellSessionState.DesktopVisible));Assert.False(state.TryBegin(ShellSessionState.DesktopVisible));state.Complete(ShellSessionState.DesktopVisible);Assert.False(state.TryBegin(ShellSessionState.DesktopVisible));}
    [Fact] public void ConcurrentRequestsAdmitOnlyOneShellTransition(){var state=new ShellSessionStateCoordinator();Move(state,ShellSessionState.DesktopVisible);var admitted=0;Parallel.For(0,32,_=>{if(state.TryBegin(ShellSessionState.ConsoleVisible))Interlocked.Increment(ref admitted);});Assert.Equal(1,admitted);Assert.Equal(ShellSessionState.Transitioning,state.State);state.Complete(ShellSessionState.ConsoleVisible);Assert.Equal(ShellSessionState.ConsoleVisible,state.State);}
    [Fact] public void FailedTransitionRestoresPriorShell(){var state=new ShellSessionStateCoordinator();Move(state,ShellSessionState.DesktopVisible);Assert.True(state.TryBegin(ShellSessionState.ConsoleVisible));state.Cancel(ShellSessionState.ConsoleVisible);Assert.Equal(ShellSessionState.DesktopVisible,state.State);}
    [Fact] public void ConsoleExitTargetsDesktopOrResidentNotApplicationShutdown(){var state=new ShellSessionStateCoordinator();Move(state,ShellSessionState.DesktopVisible);Move(state,ShellSessionState.ConsoleVisible);Move(state,ShellSessionState.DesktopVisible);Assert.Equal(ShellSessionState.DesktopVisible,state.State);Move(state,ShellSessionState.ConsoleVisible);Move(state,ShellSessionState.ResidentHidden);Assert.Equal(ShellSessionState.ResidentHidden,state.State);}
    private static void Move(ShellSessionStateCoordinator state,ShellSessionState target){Assert.True(state.TryBegin(target));Assert.Equal(ShellSessionState.Transitioning,state.State);state.Complete(target);Assert.Equal(target,state.State);}
}
