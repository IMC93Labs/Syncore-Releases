using Microsoft.Win32;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SystemPowerLifecycleE2ATests
{
    [Fact] public void WindowsSourceSubscribesOnceMapsOnlyPowerAndUnsubscribes()
    {
        var windows=new FakeWindowsEvents();var source=new WindowsSystemPowerEventSource(windows);var received=new List<SystemPowerEvent>();source.PowerChanged+=(_,value)=>received.Add(value);source.Start();source.Start();Assert.Equal(1,windows.Adds);
        windows.Raise(PowerModes.StatusChange);windows.Raise(PowerModes.Suspend);windows.Raise(PowerModes.Resume);Assert.Equal([SystemPowerEvent.Suspend,SystemPowerEvent.Resume],received);
        source.Dispose();source.Dispose();Assert.Equal(1,windows.Removes);windows.Raise(PowerModes.Suspend);Assert.Equal(2,received.Count);
    }

    [Fact] public void WindowsCallbackContainsSubscriberFailures()
    {
        var windows=new FakeWindowsEvents();using var source=new WindowsSystemPowerEventSource(windows);source.PowerChanged+=(_,_)=>throw new InvalidOperationException("probe");source.Start();var error=Record.Exception(()=>windows.Raise(PowerModes.Suspend));Assert.Null(error);
    }

    [Fact] public async Task ProductiveBridgeSerializesDuplicatesAndRapidResume()
    {
        var participant=new Participant();var coordinator=new SystemPowerLifecycleCoordinator([participant]);using var source=new FakePowerSource();using var host=new SystemPowerLifecycleHost(source,coordinator);host.Start();host.Start();Assert.Equal(1,source.Starts);
        source.Emit(SystemPowerEvent.Suspend);source.Emit(SystemPowerEvent.Suspend);source.Emit(SystemPowerEvent.Resume);source.Emit(SystemPowerEvent.Resume);await host.WhenIdleAsync();
        Assert.Equal(SystemPowerLifecycleState.Running,coordinator.State);Assert.Equal(1,participant.SuspendCalls);Assert.Equal(1,participant.ResumeCalls);
    }

    [Fact] public async Task ExistingParticipantOrderAndFailureContractRemainIntactThroughBridge()
    {
        var calls=new List<string>();using var source=new FakePowerSource();var coordinator=new SystemPowerLifecycleCoordinator([new Participant(20,10,onSuspend:()=>calls.Add("s2"),onResume:()=>calls.Add("r1")),new Participant(10,20,onSuspend:()=>calls.Add("s1"),onResume:()=>calls.Add("r2"))]);using var host=new SystemPowerLifecycleHost(source,coordinator);host.Start();source.Emit(SystemPowerEvent.Suspend);source.Emit(SystemPowerEvent.Resume);await host.WhenIdleAsync();Assert.Equal(["s1","s2","r1","r2"],calls);
        using var failedSource=new FakePowerSource();var failedCoordinator=new SystemPowerLifecycleCoordinator([new Participant(onSuspend:()=>throw new InvalidOperationException("controlled"))]);using var failedHost=new SystemPowerLifecycleHost(failedSource,failedCoordinator);failedHost.Start();failedSource.Emit(SystemPowerEvent.Suspend);await failedHost.WhenIdleAsync();Assert.Equal(SystemPowerLifecycleState.Running,failedCoordinator.State);
    }

    [Fact] public async Task ShellVisibilityDoesNotOwnOrDuplicatePowerSubscription()
    {
        var shell=new ShellSessionStateCoordinator();var overlays=new ConsoleOverlayOwnershipCoordinator();using var source=new FakePowerSource();var coordinator=new SystemPowerLifecycleCoordinator([]);using var host=new SystemPowerLifecycleHost(source,coordinator);host.Start();Assert.Equal(ShellSessionState.ResidentHidden,shell.State);source.Emit(SystemPowerEvent.Suspend);await host.WhenIdleAsync();Assert.Equal(SystemPowerLifecycleState.Suspended,coordinator.State);overlays.EnterConsole();host.Start();Assert.Equal(1,source.Starts);source.Emit(SystemPowerEvent.Resume);await host.WhenIdleAsync();Assert.Equal(SystemPowerLifecycleState.Running,coordinator.State);
    }

    [Fact] public async Task DisposeCancelsPendingTransitionWithoutDeadlockOrLateEvents()
    {
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var participant=new Participant(suspendAsync:async ct=>{entered.SetResult();await Task.Delay(Timeout.Infinite,ct);});using var source=new FakePowerSource();var coordinator=new SystemPowerLifecycleCoordinator([participant]);var host=new SystemPowerLifecycleHost(source,coordinator);host.Start();source.Emit(SystemPowerEvent.Suspend);await entered.Task;host.Dispose();await host.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(2));source.Emit(SystemPowerEvent.Resume);Assert.Equal(SystemPowerLifecycleState.Running,coordinator.State);Assert.Equal(1,source.Disposals);
    }

    private sealed class FakeWindowsEvents:IWindowsPowerModeEvents
    {
        private PowerModeChangedEventHandler? changed;public int Adds,Removes;public event PowerModeChangedEventHandler PowerModeChanged{add{Adds++;changed+=value;}remove{Removes++;changed-=value;}}public void Raise(PowerModes mode)=>changed?.Invoke(this,new PowerModeChangedEventArgs(mode));
    }
    private sealed class FakePowerSource:ISystemPowerEventSource
    {
        public int Starts,Disposals;public event EventHandler<SystemPowerEvent>? PowerChanged;public void Start()=>Starts++;public void Emit(SystemPowerEvent value)=>PowerChanged?.Invoke(this,value);public void Dispose(){Disposals++;PowerChanged=null;}
    }
    private sealed class Participant(int suspendOrder=0,int resumeOrder=0,Action? onSuspend=null,Action? onResume=null,Func<CancellationToken,Task>? suspendAsync=null):ISystemPowerLifecycleParticipant
    {
        public Participant(Func<CancellationToken,Task> onSuspend):this(suspendAsync:onSuspend){}public int SuspendOrder=>suspendOrder;public int ResumeOrder=>resumeOrder;public int SuspendCalls,ResumeCalls;
        public Task PrepareForSuspendAsync(CancellationToken ct){SuspendCalls++;onSuspend?.Invoke();return suspendAsync?.Invoke(ct)??Task.CompletedTask;}public Task ResumeAsync(CancellationToken ct){ResumeCalls++;onResume?.Invoke();return Task.CompletedTask;}
    }
}
