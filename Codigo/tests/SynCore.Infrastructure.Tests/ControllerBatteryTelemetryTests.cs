using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ControllerBatteryTelemetryTests
{
    [Fact]
    public void AvailableBatteryMapsEveryNativeDiscreteLevelWithoutPercentages()
    {
        var api=new FakeApi();
        api.Values[0]=Battery(3);api.Values[1]=Battery(2);api.Values[2]=Battery(1);api.Values[3]=Battery(0);
        var states=new XInputControllerBatterySource(api).Read();
        Assert.Equal(new[]{ControllerBatteryLevel.High,ControllerBatteryLevel.Medium,ControllerBatteryLevel.Low,ControllerBatteryLevel.Critical},states.Select(value=>value.Level));
        Assert.All(states,value=>Assert.Null(value.IsCharging));
    }

    [Fact]
    public void UnavailableOrUnreliableBatteryIsUnknown()
    {
        var api=new FakeApi();api.Values[0]=new(true,false,0,3);api.Values[1]=new(true,true,1,3);api.Values[2]=new(true,true,255,3);
        var states=new XInputControllerBatterySource(api).Read();
        Assert.Equal(3,states.Count);Assert.All(states,value=>Assert.Equal(ControllerBatteryLevel.Unknown,value.Level));
    }

    [Fact]
    public void BatteryChangeUpdatesTelemetry()
    {
        var api=new FakeApi();api.Values[0]=Battery(3);var time=DateTimeOffset.UnixEpoch;var telemetry=new ControllerBatteryTelemetry(new XInputControllerBatterySource(api),()=>time);var changes=0;telemetry.Changed+=(_,_)=>changes++;
        Assert.True(telemetry.Refresh());var first=Assert.Single(telemetry.Current);Assert.Equal(ControllerBatteryLevel.High,first.Level);
        time=time.AddMinutes(1);api.Values[0]=Battery(1);Assert.True(telemetry.Refresh());var second=Assert.Single(telemetry.Current);
        Assert.Equal(ControllerBatteryLevel.Low,second.Level);Assert.Equal(time,second.UpdatedAt);Assert.Equal(2,changes);
    }

    [Fact]
    public void MultipleControllersKeepIndependentStates()
    {
        var api=new FakeApi();api.Values[0]=Battery(3);api.Values[2]=Battery(1);var time=DateTimeOffset.UnixEpoch;var telemetry=new ControllerBatteryTelemetry(new XInputControllerBatterySource(api),()=>time);
        telemetry.Refresh();var first=telemetry.Current.ToDictionary(value=>value.ControllerIdentity);time=time.AddMinutes(1);api.Values[2]=Battery(2);telemetry.Refresh();var second=telemetry.Current.ToDictionary(value=>value.ControllerIdentity);
        Assert.Equal(ControllerBatteryLevel.High,second["xinput:0"].Level);Assert.Equal(first["xinput:0"].UpdatedAt,second["xinput:0"].UpdatedAt);
        Assert.Equal(ControllerBatteryLevel.Medium,second["xinput:2"].Level);Assert.Equal(time,second["xinput:2"].UpdatedAt);
    }

    [Fact]
    public void BatteryNeverChangesPresenceOrAutoEntry()
    {
        var api=new FakeApi();api.Values[0]=Battery(3);var telemetry=new ControllerBatteryTelemetry(new XInputControllerBatterySource(api));var entries=0;var exits=0;var connected=true;
        using var auto=new ControllerAutoModeCoordinator(()=>connected,()=>false,()=>entries++,()=>exits++);
        auto.HandleConnectionChanged(true);Assert.Equal(1,entries);
        foreach(var level in new byte[]{0,1,2,3}){api.Values[0]=Battery(level);Assert.True(telemetry.Refresh());}
        Assert.True(connected);Assert.Equal(1,entries);Assert.Equal(0,exits);
    }

    [Fact]
    public void FailedBatteryReadDoesNotAffectInputOrLifecycle()
    {
        var telemetry=new ControllerBatteryTelemetry(new ThrowingSource());var entries=0;
        using var auto=new ControllerAutoModeCoordinator(()=>true,()=>false,()=>entries++,()=>{});
        Assert.False(telemetry.Refresh());auto.HandleConnectionChanged(true);
        var input=new GamepadStateProcessor(new Clock()).Process(new GamepadReading(0x1000,0,0));
        Assert.Equal(1,entries);Assert.Contains(ConsoleAction.Accept,input);Assert.Empty(telemetry.Current);
    }

    private static XInputBatteryProbe Battery(byte level)=>new(true,true,XInputControllerBatterySource.BatteryTypeAlkaline,level);
    private sealed class FakeApi:IXInputControllerBatteryApi
    {
        internal readonly Dictionary<uint,XInputBatteryProbe> Values=[];
        public XInputBatteryProbe Read(uint userIndex)=>Values.GetValueOrDefault(userIndex);
    }
    private sealed class ThrowingSource:IControllerBatterySource
    {public IReadOnlyList<(string Identity,ControllerBatteryLevel Level,bool? IsCharging)> Read()=>throw new InvalidOperationException("fake battery failure");}
    private sealed class Clock:IMonotonicGamepadClock{public TimeSpan Now=>TimeSpan.Zero;}
}
