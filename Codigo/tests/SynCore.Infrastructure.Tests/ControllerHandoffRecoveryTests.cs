using SynCore.App.Services;
using SynCore.ControllerVirtualization;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ControllerHandoffRecoveryTests
{
    [Fact]public void SessionEndWithoutRealProcessExitDoesNotBypassHandoffProtection()
    {
        using var process=System.Diagnostics.Process.GetCurrentProcess();var session=new SynCore.Core.GameSession{EndUtc=DateTimeOffset.UtcNow,TrackedProcessId=process.Id,TrackedProcessStartUtc=process.StartTime.ToUniversalTime()};Assert.False(ControllerAutoModeCoordinator.HasConfirmedGameExit(session));session.TrackedProcessId=int.MaxValue;Assert.True(ControllerAutoModeCoordinator.HasConfirmedGameExit(session));session.TrackedProcessStartUtc=null;Assert.False(ControllerAutoModeCoordinator.HasConfirmedGameExit(session));
    }
    [Theory][InlineData(ControllerVirtualizationState.Forwarding)][InlineData(ControllerVirtualizationState.Neutralized)][InlineData(ControllerVirtualizationState.Restoring)]
    public void ConfirmedGameReturnDoesNotWaitForBackendCleanupToExit(ControllerVirtualizationState state)
    {
        int exits=0;using var auto=new ControllerAutoModeCoordinator(()=>true,()=>true,()=>{},()=>exits++,(_,_)=>Task.CompletedTask,()=>ControllerAutoModeCoordinator.IsGameOrHandoffActive(null,state,true));auto.HandleConnectionChanged(false);Assert.Equal(1,exits);
        Assert.True(ControllerAutoModeCoordinator.IsGameOrHandoffActive(new(){Status=SynCore.Core.GameSessionStatus.Running},state,true));
    }
    [Theory]
    [InlineData(ControllerVirtualizationState.Preparing)]
    [InlineData(ControllerVirtualizationState.Forwarding)]
    [InlineData(ControllerVirtualizationState.Neutralized)]
    [InlineData(ControllerVirtualizationState.Restoring)]
    public void CloakDisconnectBeforeSessionPublicationDoesNotExitConsole(ControllerVirtualizationState state)
    {
        int exits=0,entries=0,delays=0;
        using var auto=new ControllerAutoModeCoordinator(()=>true,()=>true,()=>entries++,()=>exits++,(_,_)=>{delays++;return Task.CompletedTask;},
            ()=>ControllerAutoModeCoordinator.IsGameOrHandoffActive(null,state));
        auto.HandleConnectionChanged(true);auto.HandleConnectionChanged(false);auto.HandleConnectionChanged(true);
        Assert.Equal(0,exits);Assert.Equal(0,entries);Assert.Equal(0,delays);
    }

    [Theory]
    [InlineData(ControllerVirtualizationState.Idle)]
    [InlineData(ControllerVirtualizationState.Failed)]
    public void GenuineIdleDisconnectRetainsNormalExit(ControllerVirtualizationState state)
    {
        int exits=0;
        using var auto=new ControllerAutoModeCoordinator(()=>true,()=>true,()=>{},()=>exits++,(_,_)=>Task.CompletedTask,
            ()=>ControllerAutoModeCoordinator.IsGameOrHandoffActive(null,state));
        auto.HandleConnectionChanged(false);Assert.Equal(1,exits);
    }

    [Fact]
    public void RecoveryNeutralizesAndCancelsHeldGuideWithoutSyntheticRelease()
    {
        bool connected=true,canRecover=false;int neutral=0,attempts=0,cancelled=0;TimeSpan time=TimeSpan.Zero;
        var events=new List<bool>();var guide=new GuideInputRouting(()=>true,(down,_)=>events.Add(down),()=>cancelled++);
        var recovery=new ControllerInputRecovery(()=>connected,()=>{neutral++;guide.Reset();},()=>{attempts++;if(!canRecover)return false;connected=true;return true;},()=>time);
        guide.Observe(GuideInputSource.Sdl,true,1);connected=false;recovery.Poll();
        for(int i=0;i<9;i++){time+=TimeSpan.FromMilliseconds(100);recovery.Poll();}
        Assert.Equal(1,neutral);Assert.Equal(1,cancelled);Assert.Equal(1,attempts);Assert.Equal(new[]{true},events);
        time+=TimeSpan.FromMilliseconds(100);canRecover=true;recovery.Poll();recovery.Poll();Assert.Equal(2,attempts);
        guide.Observe(GuideInputSource.GameInput,false,2);Assert.Equal(new[]{true},events);
        guide.Observe(GuideInputSource.GameInput,true,3);guide.Observe(GuideInputSource.GameInput,false,4);Assert.Equal(new[]{true,true,false},events);
        connected=false;time+=TimeSpan.FromSeconds(1);recovery.Poll();Assert.Equal(2,neutral);Assert.Equal(3,attempts);
    }

    [Fact]
    public void ReconnectedOldHandleStillRequiresNewReadingAndGuideRegistrations()
    {
        bool connected=false;int attempts=0;TimeSpan time=TimeSpan.Zero;
        var recovery=new ControllerInputRecovery(()=>connected,()=>{},()=>++attempts>1,()=>time);
        recovery.Poll();connected=true;time=TimeSpan.FromSeconds(1);recovery.Poll();recovery.Poll();Assert.Equal(2,attempts);
    }

    [Fact]
    public void RebindRejectsDifferentPhysicalControllerAndVirtualDevice()
    {
        byte[] physical=Enumerable.Repeat((byte)1,32).ToArray(),other=Enumerable.Repeat((byte)2,32).ToArray(),virtualDevice=new byte[32];
        string expected=Convert.ToHexString(physical);
        Assert.True(ControllerInputRecovery.MatchesIdentity(physical,expected));
        Assert.False(ControllerInputRecovery.MatchesIdentity(other,expected));Assert.False(ControllerInputRecovery.MatchesIdentity(virtualDevice,expected));
    }
}
