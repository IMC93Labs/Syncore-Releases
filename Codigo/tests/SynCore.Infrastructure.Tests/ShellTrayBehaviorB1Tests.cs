using SynCore.App;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ShellTrayBehaviorB1Tests
{
    [Fact] public void HiddenTrayClickTargetsDesktopAndVisibleTrayClickTargetsResident()
    {
        var state=new ShellSessionStateCoordinator();
        Assert.Equal(ShellSessionState.DesktopVisible,Toggle(state));
        Assert.Equal(ShellSessionState.ResidentHidden,Toggle(state));
    }

    [Fact] public void PhysicalDoubleClickAndRapidRepeatsProduceOneToggle()
    {
        Assert.True(TrayClickBehavior.ShouldProcess(10_000,0,500));
        Assert.False(TrayClickBehavior.ShouldProcess(10_200,10_000,500));
        Assert.False(TrayClickBehavior.ShouldProcess(10_500,10_000,500));
        Assert.True(TrayClickBehavior.ShouldProcess(10_501,10_000,500));
    }

    [Fact] public void TransitioningAndConsoleRejectTrayTransitions()
    {
        var state=new ShellSessionStateCoordinator();Assert.True(state.TryBegin(ShellSessionState.DesktopVisible));Assert.False(state.TryBegin(ShellSessionState.ResidentHidden));state.Complete(ShellSessionState.DesktopVisible);Assert.True(state.TryBegin(ShellSessionState.ConsoleVisible));state.Complete(ShellSessionState.ConsoleVisible);Assert.Equal(ShellSessionState.ConsoleVisible,state.State);
    }

    [Fact] public void TrayWiringKeepsQuitSeparateAndUsesShellAuthority()
    {
        var appRoot=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","SynCore.App"));var tray=File.ReadAllText(Path.Combine(appRoot,"AgentUiHost.cs"));var coordinator=File.ReadAllText(Path.Combine(appRoot,"MainWindowCoordinator.cs"));Assert.Contains("RunOnceAsync(windows.HandleTrayLeftClickAsync)",tray);Assert.Contains("RunOnceAsync(exitCompletely)",tray);Assert.Contains("ContextMenuStrip=menu",tray);Assert.Contains("current==ShellSessionState.DesktopVisible?ShellSessionState.ResidentHidden:ShellSessionState.DesktopVisible",coordinator);Assert.Contains("ShellSessionState.ConsoleVisible or ShellSessionState.Transitioning",coordinator);Assert.Equal(1,coordinator.Split("GetRequiredService<MainWindow>").Length-1);
    }

    private static ShellSessionState Toggle(ShellSessionStateCoordinator state){var target=state.State==ShellSessionState.DesktopVisible?ShellSessionState.ResidentHidden:ShellSessionState.DesktopVisible;Assert.True(state.TryBegin(target));state.Complete(target);return state.State;}
}
