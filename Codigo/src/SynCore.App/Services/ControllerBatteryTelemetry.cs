using System.Runtime.InteropServices;

namespace SynCore.App.Services;

internal enum ControllerBatteryLevel { Unknown,High,Medium,Low,Critical }

internal sealed record ControllerBatteryState(
    string ControllerIdentity,
    ControllerBatteryLevel Level,
    bool? IsCharging,
    DateTimeOffset UpdatedAt,
    string Name="",
    string Connection="");

internal interface IControllerConnectionMetadata
{
    (string Name,string Connection) Describe(string identity);
}

internal readonly record struct XInputBatteryProbe(bool ControllerAvailable,bool BatteryAvailable,byte BatteryType,byte BatteryLevel);

internal interface IXInputControllerBatteryApi
{
    XInputBatteryProbe Read(uint userIndex);
}

internal interface IControllerBatterySource
{
    IReadOnlyList<(string Identity,ControllerBatteryLevel Level,bool? IsCharging)> Read();
}

internal sealed class WindowsXInputControllerBatteryApi : IXInputControllerBatteryApi
{
    public XInputBatteryProbe Read(uint userIndex)
    {
        try
        {
            if(XInputGetState(userIndex,out _)!=0)return default;
            var result=XInputGetBatteryInformation(userIndex,0,out var battery);
            return new(true,result==0,battery.Type,battery.Level);
        }
        catch(DllNotFoundException){return default;}
        catch(EntryPointNotFoundException){return default;}
    }

    [StructLayout(LayoutKind.Sequential)]private struct XInputState{public uint PacketNumber;public XInputGamepad Gamepad;}
    [StructLayout(LayoutKind.Sequential)]private struct XInputGamepad{public ushort Buttons;public byte LeftTrigger,RightTrigger;public short ThumbLX,ThumbLY,ThumbRX,ThumbRY;}
    [StructLayout(LayoutKind.Sequential)]private struct XInputBattery{public byte Type,Level;}
    [DllImport("xinput1_4.dll",EntryPoint="XInputGetState")]private static extern uint XInputGetState(uint userIndex,out XInputState state);
    [DllImport("xinput1_4.dll",EntryPoint="XInputGetBatteryInformation")]private static extern uint XInputGetBatteryInformation(uint userIndex,byte deviceType,out XInputBattery battery);
}

internal sealed class XInputControllerBatterySource(IXInputControllerBatteryApi api) : IControllerBatterySource
{
    internal const byte BatteryTypeAlkaline=2,BatteryTypeNimh=3;
    public IReadOnlyList<(string Identity,ControllerBatteryLevel Level,bool? IsCharging)> Read()
    {
        var states=new List<(string,ControllerBatteryLevel,bool?)>(4);
        for(uint slot=0;slot<4;slot++)
        {
            var value=api.Read(slot);if(!value.ControllerAvailable)continue;
            states.Add(($"xinput:{slot}",Map(value),null));
        }
        return states;
    }

    internal static ControllerBatteryLevel Map(XInputBatteryProbe value)
    {
        if(!value.BatteryAvailable||value.BatteryType is not (BatteryTypeAlkaline or BatteryTypeNimh))return ControllerBatteryLevel.Unknown;
        return value.BatteryLevel switch{0=>ControllerBatteryLevel.Critical,1=>ControllerBatteryLevel.Low,2=>ControllerBatteryLevel.Medium,3=>ControllerBatteryLevel.High,_=>ControllerBatteryLevel.Unknown};
    }
}

internal sealed class ControllerBatteryTelemetry(IControllerBatterySource source,Func<DateTimeOffset>? now=null):IDisposable
{
    private readonly object readGate=new();
    private readonly object gate=new();
    private readonly Func<DateTimeOffset> clock=now??(()=>DateTimeOffset.UtcNow);
    private ControllerBatteryState[] current=[];
    internal event EventHandler? Changed;
    internal IReadOnlyList<ControllerBatteryState> Current{get{lock(gate)return current.ToArray();}}
    public void Dispose(){lock(readGate){if(source is IDisposable disposable)disposable.Dispose();}}

    internal bool Refresh()
    {
        lock(readGate)return RefreshCore();
    }

    private bool RefreshCore()
    {
        IReadOnlyList<(string Identity,ControllerBatteryLevel Level,bool? IsCharging)> readings;
        try{readings=source.Read();}catch{return false;}
        EventHandler? changed=null;
        lock(gate)
        {
            var updated=clock();
            var next=readings.OrderBy(value=>value.Identity,StringComparer.Ordinal).Select(value=>
            {
                var prior=current.FirstOrDefault(item=>item.ControllerIdentity==value.Identity);
                var metadata=source is IControllerConnectionMetadata details?details.Describe(value.Identity):("","");
                return prior is not null&&prior.Level==value.Level&&prior.IsCharging==value.IsCharging&&prior.Name==metadata.Item1&&prior.Connection==metadata.Item2
                    ?prior:new ControllerBatteryState(value.Identity,value.Level,value.IsCharging,updated,metadata.Item1,metadata.Item2);
            }).ToArray();
            if(current.SequenceEqual(next))return true;
            current=next;changed=Changed;
        }
        changed?.Invoke(this,EventArgs.Empty);return true;
    }
}
