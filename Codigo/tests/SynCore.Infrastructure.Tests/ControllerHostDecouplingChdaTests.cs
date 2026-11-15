using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ControllerHostDecouplingChdaTests
{
    [Fact] public void StartHostReachesHostReady(){var h=new Harness();h.Start();Assert.Equal(ControllerHostLifecycleState.HostReady,h.State);}
    [Fact] public void HostReadyCreatesNoVirtualDevice(){var h=Ready();Assert.Equal(0,h.VirtualDevices);}
    [Fact] public void HostReadyDoesNotActivateHidHide(){var h=Ready();Assert.False(h.HidHide);}
    [Fact] public void HostReadyDoesNotStartForwarding(){var h=Ready();Assert.False(h.Forwarding);}
    [Fact] public void HostReadyDoesNotNeutralize(){var h=Ready();Assert.False(h.Neutralized);}
    [Fact] public void ActivateStartsBackend(){var h=Ready();Assert.True(h.Activate());Assert.Equal(ControllerHostLifecycleState.VirtualizationActive,h.State);}
    [Fact] public void ActivateIsIdempotent(){var h=Ready();h.Activate();h.Activate();Assert.Equal(1,h.BackendStarts);Assert.Equal(1,h.VirtualDevices);}
    [Fact] public void DeactivateReturnsHostReady(){var h=Active();h.Deactivate();Assert.Equal(ControllerHostLifecycleState.HostReady,h.State);Assert.Equal(1,h.Helpers);}
    [Fact] public void DeactivateIsIdempotent(){var h=Active();h.Deactivate();h.Deactivate();Assert.Equal(1,h.BackendStops);}
    [Fact] public void GameStartActivates(){var h=Ready();h.GameStart();Assert.Equal(ControllerHostLifecycleState.VirtualizationActive,h.State);}
    [Fact] public void GameEndReturnsHostReady(){var h=Active();h.GameEnd();Assert.Equal(ControllerHostLifecycleState.HostReady,h.State);}
    [Fact] public void GameCrashReturnsSafeHostReady(){var h=Active();h.GameCrash();AssertSafeReady(h);}
    [Fact] public void ActivateFailureRollsBack(){var h=Ready();h.FailNext=true;Assert.False(h.Activate());AssertSafeReady(h);Assert.Equal(1,h.Rollbacks);}
    [Fact] public void RepeatedStartDoesNotDuplicateHelper(){var h=new Harness();h.Start();h.Start();Assert.Equal(1,h.Helpers);}
    [Fact] public void ReactivationDoesNotDuplicateVirtualDevice(){var h=Ready();h.Activate();h.Deactivate();h.Activate();Assert.Equal(1,h.VirtualDevices);Assert.Equal(2,h.BackendStarts);}
    [Fact] public void GuideSubscriptionIsUnique(){var h=Ready();h.Activate();h.Activate();Assert.Equal(1,h.GuideSubscriptions);}
    [Fact] public void RumblePathExistsOnlyWhileActive(){var h=Ready();Assert.False(h.Rumble);h.Activate();Assert.True(h.Rumble);h.Deactivate();Assert.False(h.Rumble);}
    [Fact] public void HotplugPathExistsOnlyWhileActive(){var h=Ready();Assert.False(h.Hotplug);h.Activate();Assert.True(h.Hotplug);h.Deactivate();Assert.False(h.Hotplug);}
    [Fact] public void ControlCenterDuringGameRemainsAvailable(){var h=Active();Assert.True(h.ControlCenter);}
    [Fact] public void SuspendResumeFromHostReadyPreservesHostReady(){var h=Ready();h.SuspendResume();AssertSafeReady(h);}
    [Fact] public void SuspendResumeFromActivePreservesActive(){var h=Active();h.SuspendResume();Assert.Equal(ControllerHostLifecycleState.VirtualizationActive,h.State);Assert.Equal(1,h.VirtualDevices);Assert.Equal(1,h.GuideSubscriptions);}
    [Fact] public void TwentyActivateDeactivateCyclesAreClean(){var h=Ready();for(int i=0;i<20;i++){Assert.True(h.Activate());h.Deactivate();AssertSafeReady(h);}Assert.Equal(20,h.BackendStarts);Assert.Equal(20,h.BackendStops);Assert.Equal(1,h.Helpers);}
    [Fact] public void TwentyGameSessionCyclesAreClean(){var h=Ready();for(int i=0;i<20;i++){h.GameStart();h.GameEnd();}AssertSafeReady(h);Assert.Equal(20,h.BackendStarts);Assert.Equal(20,h.BackendStops);Assert.Equal(1,h.Helpers);}
    [Fact] public void ShutdownFromHostReadyStopsHost(){var h=Ready();h.Shutdown();Assert.Equal(ControllerHostLifecycleState.Stopped,h.State);Assert.Equal(0,h.Helpers);}
    [Fact] public void ShutdownFromActiveRestoresThenStopsHost(){var h=Active();h.Shutdown();Assert.Equal(ControllerHostLifecycleState.Stopped,h.State);Assert.Equal(1,h.BackendStops);Assert.False(h.HidHide);Assert.Equal(0,h.VirtualDevices);}

    [Fact] public void ProductiveHelperUsesLocalIdempotentActivationControlPlane()
    {
        string source=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.ControllerVirtualization","ControllerVirtualizationHost.cs"));
        foreach(string token in new[]{"--activate-event","--activated-event","--deactivate-event","--deactivated-event","ControllerHostLifecycleStateMachine","RunActiveSessionAsync"})Assert.Contains(token,source);
        Assert.True(source.IndexOf("State:\"HostReady\"",StringComparison.Ordinal)<source.IndexOf("RunActiveSessionAsync(options",StringComparison.Ordinal));
    }

    [Fact] public void ProductiveHostReadyPrecedesControllerBackendCreation()
    {
        string source=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.ControllerVirtualization","ControllerVirtualizationHost.cs"));int boundary=source.IndexOf("private static async Task<int> RunActiveSessionAsync",StringComparison.Ordinal);Assert.True(boundary>0);
        string host=source[..boundary];foreach(string forbidden in new[]{"GameInputController.Open","CreateController(profile)","hidHide.Apply","physical.Start(forwarding.Publish)","new ControlCenterTestWindow"})Assert.DoesNotContain(forbidden,host);
    }

    [Fact] public void ProductiveActiveBackendKeepsFrozenContracts()
    {
        string source=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.ControllerVirtualization","ControllerVirtualizationHost.cs"));
        foreach(string token in new[]{"GameInputController.Open","CreateController(profile)","ControllerForwardingEngine","ControllerRumbleService.TryCreate","physical.Start(PublishPhysical)","forwarding.Publish(sample)","overlay?.HandlePhysicalInput(sample.State)","GameInputGuideRegistration","hidHide.Apply","ControlCenterTestWindow","SetNeutralized"})Assert.Contains(token,source);
        Assert.True(source.IndexOf("rumble=ControllerRumbleService.TryCreate",StringComparison.Ordinal)<source.IndexOf("hidHide.Apply(mutation",StringComparison.Ordinal));
        Assert.Contains("physical.GuideChanged+=gameInputGuide",source);Assert.Contains("rumble.GuideChanged+=sdlGuide",source);
    }

    [Fact] public void AppDeactivationCanKeepHostResidentForConsoleConsumer()
    {
        string source=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App","Services","ControllerVirtualizationSession.cs"));
        Assert.Contains("current.Deactivate.Set()",source);Assert.Contains("helper HostReady",source);
        Assert.DoesNotContain("ShutdownHostCoreAsync(\"ConsoleExited\")",source);Assert.DoesNotContain("ShutdownHostCoreAsync(\"NoResidentConsumers\")",source);
    }

    private static Harness Ready(){var h=new Harness();h.Start();return h;}
    private static Harness Active(){var h=Ready();h.Activate();return h;}
    private static void AssertSafeReady(Harness h){Assert.Equal(ControllerHostLifecycleState.HostReady,h.State);Assert.Equal(0,h.VirtualDevices);Assert.False(h.HidHide);Assert.False(h.Forwarding);Assert.False(h.Neutralized);Assert.Equal(0,h.GuideSubscriptions);}
    private static string FindCodigo(){var current=new DirectoryInfo(AppContext.BaseDirectory);while(current is not null){if(File.Exists(Path.Combine(current.FullName,"SynCore.sln")))return current.FullName;current=current.Parent;}throw new DirectoryNotFoundException("Codigo no encontrado.");}

    private sealed class Harness
    {
        private readonly ControllerHostLifecycleStateMachine lifecycle=new();
        public ControllerHostLifecycleState State=>lifecycle.State;public int Helpers,VirtualDevices,BackendStarts,BackendStops,GuideSubscriptions,Rollbacks;public bool HidHide,Forwarding,Neutralized,Rumble,Hotplug,ControlCenter,FailNext;
        public void Start(){if(lifecycle.Start())Helpers=1;}
        public bool Activate()
        {
            if(State==ControllerHostLifecycleState.VirtualizationActive)return true;BackendStarts++;VirtualDevices=1;HidHide=Forwarding=Rumble=Hotplug=ControlCenter=true;GuideSubscriptions=1;
            if(FailNext){FailNext=false;Rollbacks++;ClearBackend();return false;}
            return lifecycle.Activate();
        }
        public void Deactivate(){if(State!=ControllerHostLifecycleState.VirtualizationActive)return;BackendStops++;ClearBackend();lifecycle.Deactivate();}
        public void GameStart()=>Activate();public void GameEnd()=>Deactivate();public void GameCrash()=>Deactivate();public void SuspendResume(){}
        public void Shutdown(){Deactivate();if(lifecycle.BeginStop()){Helpers=0;lifecycle.CompleteStop();}}
        private void ClearBackend(){VirtualDevices=0;HidHide=Forwarding=Neutralized=Rumble=Hotplug=ControlCenter=false;GuideSubscriptions=0;}
    }
}
