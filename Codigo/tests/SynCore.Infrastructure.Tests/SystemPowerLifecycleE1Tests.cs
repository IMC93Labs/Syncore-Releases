using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SystemPowerLifecycleE1Tests
{
    [Fact] public async Task SuspendAndResumeFollowStableStates(){var lifecycle=new SystemPowerLifecycleCoordinator([]);Assert.Equal(SystemPowerLifecycleState.Running,lifecycle.State);Assert.True((await lifecycle.SuspendAsync()).Completed);Assert.Equal(SystemPowerLifecycleState.Suspended,lifecycle.State);Assert.True((await lifecycle.ResumeAsync()).Completed);Assert.Equal(SystemPowerLifecycleState.Running,lifecycle.State);}

    [Fact] public async Task DuplicateAndContradictoryTransitionsAreRejectedDeterministically()
    {
        var hold=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var lifecycle=new SystemPowerLifecycleCoordinator([new Participant(onSuspend:async ct=>{entered.SetResult();await hold.Task.WaitAsync(ct);})]);var first=lifecycle.SuspendAsync();await entered.Task;Assert.Equal(SystemPowerLifecycleState.Suspending,lifecycle.State);Assert.True((await lifecycle.SuspendAsync()).Rejected);Assert.True((await lifecycle.ResumeAsync()).Rejected);hold.SetResult();Assert.True((await first).Completed);Assert.True((await lifecycle.SuspendAsync()).Rejected);Assert.True((await lifecycle.ResumeAsync()).Completed);Assert.True((await lifecycle.ResumeAsync()).Rejected);
    }

    [Fact] public async Task ParticipantsUseExplicitDeterministicOrder()
    {
        var calls=new List<string>();var lifecycle=new SystemPowerLifecycleCoordinator([new Participant(20,10,_=>Record("s2"),_=>Record("r1")),new Participant(10,20,_=>Record("s1"),_=>Record("r2"))]);await lifecycle.SuspendAsync();await lifecycle.ResumeAsync();Assert.Equal(["s1","s2","r1","r2"],calls);Task Record(string value){calls.Add(value);return Task.CompletedTask;}
    }

    [Fact] public async Task ParticipantFailureRestoresLastStableState()
    {
        var suspend=new SystemPowerLifecycleCoordinator([new Participant(onSuspend:_=>throw new InvalidOperationException("suspend"))]);var failedSuspend=await suspend.SuspendAsync();Assert.False(failedSuspend.Completed);Assert.IsType<InvalidOperationException>(failedSuspend.Error);Assert.Equal(SystemPowerLifecycleState.Running,suspend.State);
        var resume=new SystemPowerLifecycleCoordinator([new Participant(onResume:_=>throw new InvalidOperationException("resume"))]);Assert.True((await resume.SuspendAsync()).Completed);var failedResume=await resume.ResumeAsync();Assert.False(failedResume.Completed);Assert.IsType<InvalidOperationException>(failedResume.Error);Assert.Equal(SystemPowerLifecycleState.Suspended,resume.State);
    }

    [Fact] public async Task CancellationNeverLeavesATransitionState()
    {
        using var cancellation=new CancellationTokenSource();var lifecycle=new SystemPowerLifecycleCoordinator([new Participant(onSuspend:ct=>Task.Delay(Timeout.Infinite,ct))]);var pending=lifecycle.SuspendAsync(cancellation.Token);cancellation.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>pending);Assert.Equal(SystemPowerLifecycleState.Running,lifecycle.State);
    }

    [Fact] public async Task PowerLifecycleDoesNotMutateShellOrOverlayContracts()
    {
        var shell=new ShellSessionStateCoordinator();Assert.True(shell.TryBegin(ShellSessionState.DesktopVisible));shell.Complete(ShellSessionState.DesktopVisible);var overlays=new ConsoleOverlayOwnershipCoordinator();overlays.EnterConsole();overlays.TryOpen(new("notification",ConsoleOverlayKind.Notification,ConsoleOverlayInteraction.Passive));var lifecycle=new SystemPowerLifecycleCoordinator([]);await lifecycle.SuspendAsync();await lifecycle.ResumeAsync();Assert.Equal(ShellSessionState.DesktopVisible,shell.State);Assert.True(overlays.IsConsoleActive);Assert.Single(overlays.Active);Assert.Equal(ConsoleFocusOwner.Console,overlays.FocusOwner);
    }

    [Fact] public void AppRegistersTheCoordinatorAndSingleWindowsPowerSource()
    {
        var appRoot=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","SynCore.App"));var app=File.ReadAllText(Path.Combine(appRoot,"App.xaml.cs"));Assert.Contains("AddSingleton<SystemPowerLifecycleCoordinator>()",app);Assert.Contains("AddSingleton<ISystemPowerEventSource,WindowsSystemPowerEventSource>()",app);Assert.Contains("powerLifecycleHost.Start()",app);Assert.Contains("powerLifecycleHost?.Dispose()",app);
    }

    private sealed class Participant(int suspendOrder=0,int resumeOrder=0,Func<CancellationToken,Task>? onSuspend=null,Func<CancellationToken,Task>? onResume=null):ISystemPowerLifecycleParticipant
    {
        public int SuspendOrder=>suspendOrder;public int ResumeOrder=>resumeOrder;public Task PrepareForSuspendAsync(CancellationToken ct)=>(onSuspend??(_=>Task.CompletedTask))(ct);public Task ResumeAsync(CancellationToken ct)=>(onResume??(_=>Task.CompletedTask))(ct);
    }
}
