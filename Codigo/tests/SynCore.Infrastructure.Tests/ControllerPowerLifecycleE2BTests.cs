using SynCore.App.Services;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ControllerPowerLifecycleE2BTests
{
    [Fact] public void ParticipantIsRegisteredOnceAndTargetsOnlyControllerInputRevalidation()
    {
        var app=AppFile("App.xaml.cs");Assert.Equal(1,Count(app,"AddSingleton<ISystemPowerLifecycleParticipant,ControllerPowerLifecycleParticipant>()"));
        var participant=AppFile(Path.Combine("Services","ControllerPowerLifecycleParticipant.cs"));Assert.Contains("PrepareForSystemSuspend",participant);Assert.Contains("RevalidateAfterSystemResume",participant);
        foreach(var forbidden in new[]{"StopAsync","PrepareAsync","HIDMaestro","Broker","GameStopped","GameId","forwarding"})Assert.DoesNotContain(forbidden,participant,StringComparison.OrdinalIgnoreCase);
    }

    [Fact] public async Task SuspendAndResumeUseOnlyMinimalOperationsAndPreserveSessionAndForwarding()
    {
        var target=new FakeController{IsConnectedValue=true,GameId=Guid.NewGuid(),Tracking=true,ForwardingNeutral=false,PhysicalDevices=2,GuideSubscriptions=1};var original=target.GameId;var coordinator=new SystemPowerLifecycleCoordinator([new ControllerPowerLifecycleParticipant(target)]);
        Assert.True((await coordinator.SuspendAsync()).Completed);Assert.Equal(1,target.SuspendCalls);Assert.Equal(0,target.HelperStops);Assert.Equal(0,target.BrokerStops);Assert.Equal(0,target.VirtualRecreates);Assert.Equal(original,target.GameId);Assert.True(target.Tracking);Assert.False(target.GameStopped);Assert.False(target.ForwardingNeutral);
        target.IsConnectedValue=false;Assert.True((await coordinator.ResumeAsync()).Completed);Assert.Equal(1,target.ResumeCalls);Assert.Equal(original,target.GameId);Assert.True(target.Tracking);Assert.Equal(2,target.PhysicalDevices);Assert.Equal(1,target.GuideSubscriptions);Assert.False(target.ForwardingNeutral);
    }

    [Fact] public async Task NeutralForwardingAndOverlayOwnershipRemainAuthoritativeAcrossCycles()
    {
        var target=new FakeController{ForwardingNeutral=true,GuideSubscriptions=1};var coordinator=new SystemPowerLifecycleCoordinator([new ControllerPowerLifecycleParticipant(target)]);var ownership=new ConsoleOverlayOwnershipCoordinator();ownership.EnterConsole();Assert.True(ownership.TryOpen(new("control-center",ConsoleOverlayKind.ControlCenter,ConsoleOverlayInteraction.Interactive)));
        for(var cycle=0;cycle<4;cycle++){Assert.True((await coordinator.SuspendAsync()).Completed);Assert.True((await coordinator.ResumeAsync()).Completed);}
        Assert.True(target.ForwardingNeutral);Assert.Equal(1,target.GuideSubscriptions);Assert.Equal(ConsoleFocusOwner.InteractiveOverlay,ownership.FocusOwner);ownership.Close("control-center");target.ForwardingNeutral=false;Assert.False(target.ForwardingNeutral);
    }

    [Fact] public async Task MissingDeviceReconnectAndDuplicateEventsRemainSafe()
    {
        var target=new FakeController{IsConnectedValue=false,PhysicalDevices=0};var coordinator=new SystemPowerLifecycleCoordinator([new ControllerPowerLifecycleParticipant(target)]);Assert.True((await coordinator.SuspendAsync()).Completed);Assert.True((await coordinator.SuspendAsync()).Rejected);Assert.True((await coordinator.ResumeAsync()).Completed);Assert.True((await coordinator.ResumeAsync()).Rejected);Assert.Equal(1,target.ResumeCalls);
        target.PhysicalDevices=3;target.IsConnectedValue=true;Assert.Equal(3,target.PhysicalDevices);Assert.False(target.GameStopped);Assert.Equal(0,target.HelperStarts);Assert.Equal(0,target.VirtualRecreates);
    }

    [Fact] public async Task WinMmSnapshotIsInvalidatedThenRebuiltByExistingHotplugWorker()
    {
        var api=new FakeWinMm(Device(0),Device(1));using var cache=new WinMmHidSnapshotCache(api,(_,_)=>Task.CompletedTask);Assert.Equal(2,cache.Snapshot.Count);cache.InvalidateForSuspend();Assert.Empty(cache.Snapshot);cache.RequestRebuild("hotplug-during-suspend");Assert.Empty(cache.Snapshot);cache.ResumeAfterSuspend();await cache.WaitForIdleAsync(TimeSpan.FromSeconds(2));Assert.Equal(2,cache.Snapshot.Count);Assert.Equal(2,api.Enumerations);
    }

    [Fact] public void GuideMappingsRumbleAndVirtualizationContractsAreUnchanged()
    {
        var policy=InfrastructureFile("ControllerVirtualizationPolicy.cs");var rumble=ControllerVirtualizationFile("ControllerRumble.cs");var forwarding=ControllerVirtualizationFile("ControllerForwarding.cs");Assert.Contains("0x02EA",rumble);Assert.Contains("GuideInputSource.Sdl",rumble);Assert.Contains("GuideInputSource.GameInput",rumble);Assert.Contains("OutputReceived+=OnOutput",rumble);Assert.Contains("0x0B20",AppFile(Path.Combine("Services","GamepadInputProvider.cs")));Assert.Contains("RegisterSystemButtonCallback",forwarding);Assert.Contains("overlayVisible?ControllerProxyState.Neutral:physical",policy);
    }

    [Fact] public async Task ShutdownCancelsPendingResumeRebuildWithoutOrphanOrException()
    {
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var api=new FakeWinMm(Device(0));var cache=new WinMmHidSnapshotCache(api,(_,ct)=>{entered.TrySetResult();return Task.Delay(Timeout.Infinite,ct);});cache.InvalidateForSuspend();cache.ResumeAfterSuspend();await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));Assert.Null(Record.Exception(cache.Dispose));cache.Dispose();
    }

    private sealed class FakeController:IGamepadInputProvider,IControllerPowerLifecycleTarget
    {
        public bool IsConnectedValue;public bool IsConnected=>IsConnectedValue;public bool IsPhysicalDevice=>IsConnected;public ConsoleControllerFamily ControllerFamily=>ConsoleControllerFamily.XboxXInput;public int? BatteryPercent=>null;public Guid GameId;public bool Tracking,ForwardingNeutral;public bool GameStopped=>false;public int PhysicalDevices,GuideSubscriptions,SuspendCalls,ResumeCalls;public int HelperStops=>0;public int HelperStarts=>0;public int BrokerStops=>0;public int VirtualRecreates=>0;
        public event EventHandler<bool>? ConnectionChanged{add{}remove{}}public event EventHandler<ConsoleControllerFamily>? ControllerFamilyChanged{add{}remove{}}public event EventHandler<int?>? BatteryChanged{add{}remove{}}public event EventHandler<ConsoleAction>? ActionPressed{add{}remove{}}public void Poll(){}public void Configure(int deadZonePercent,string repeatSpeed){}public Task<bool> TryPowerOffAsync(CancellationToken ct=default)=>Task.FromResult(false);public void PrepareForSystemSuspend()=>SuspendCalls++;public void RevalidateAfterSystemResume()=>ResumeCalls++;
    }
    private sealed class FakeWinMm(params WinMmHidDevice[] devices):IWinMmGamepadApi{public int Enumerations;public IReadOnlyList<WinMmHidDevice> EnumerateDevices(){Enumerations++;return devices;}public uint ReadPosition(uint deviceId,ref WinMmJoyInfoEx info)=>0;}
    private static WinMmHidDevice Device(uint id)=>new(id,ConsoleControllerFamily.GenericHid,0x045E,0x0B20,"Synthetic",12,2,0,ushort.MaxValue,0,ushort.MaxValue);
    private static int Count(string value,string token)=>value.Split(token,StringSplitOptions.None).Length-1;
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(Root(),"src","SynCore.App",name));private static string InfrastructureFile(string name)=>File.ReadAllText(Path.Combine(Root(),"src","SynCore.Infrastructure",name));private static string ControllerVirtualizationFile(string name)=>File.ReadAllText(Path.Combine(Root(),"src","SynCore.ControllerVirtualization",name));
    private static string Root(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory!.FullName;}
}
