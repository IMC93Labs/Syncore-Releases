namespace SynCore.App.Services;

public sealed record ControllerControlCenterItem(
    string Name,
    string Identity,
    string Connection,
    string Battery,
    string BatteryGlyph)
{
    public bool IsGuideOpener {get;init;}
    public bool IsBatteryCritical=>BatteryGlyph=="▱▱▱▱";
    public IReadOnlyList<bool> BatterySegments=>BatteryGlyph.Select(value=>value=='▰').ToArray();
    public string ConnectionIcon=>Connection switch
    {
        "Bluetooth"=>"M10,1 L17,7 4,17 M10,1 L10,23 17,17 4,7",
        "USB"=>"M12,22 L12,2 M8,6 L12,2 16,6 M12,16 L5,11 5,7 M12,12 L19,8 19,4 M3,7 L7,7 M17,2 L21,2 21,5 17,5 Z",
        "Xbox Wireless"=>"M10,8 L14,8 14,22 10,22 Z M7,4 Q2,8 7,12 M17,4 Q22,8 17,12 M4,1 Q-3,8 4,15 M20,1 Q27,8 20,15",
        _=>""
    };
}

internal sealed class ControllerControlCenterPresenter : IDisposable
{
    private static readonly TimeSpan RefreshInterval=TimeSpan.FromSeconds(1);
    private readonly System.Windows.Threading.DispatcherTimer refreshTimer=new(System.Windows.Threading.DispatcherPriority.Normal){Interval=RefreshInterval};
    private readonly ControllerBatteryTelemetry telemetry;
    private readonly Func<DateTimeOffset> clock;
    private readonly ConsoleOverlayOwnershipCoordinator? ownership;
    private ControllerControlCenterItem[] items=[];
    private DateTimeOffset nextRefresh;
    private bool isOpen,disposed;
    private readonly bool ownsTelemetry;

    internal ControllerControlCenterPresenter(ControllerBatteryTelemetry telemetry,Func<DateTimeOffset>? now=null,ConsoleOverlayOwnershipCoordinator? ownership=null,bool ownsTelemetry=true)
    {
        this.telemetry=telemetry;clock=now??(()=>DateTimeOffset.UtcNow);this.ownership=ownership;this.ownsTelemetry=ownsTelemetry;telemetry.Changed+=TelemetryChanged;
        refreshTimer.Tick+=RefreshTimer_Tick;
    }

    internal event EventHandler? Changed;
    internal IReadOnlyList<ControllerControlCenterItem> Items=>items;
    internal async Task PreloadAsync()
    {
        // Windows can publish the battery report after the presence callback.
        for(var attempt=0;attempt<8&&!disposed;attempt++)
        {
            await Task.Run(()=>{if(!disposed)telemetry.Refresh();});
            if(disposed)return;Synchronize();
            if(attempt<7)await Task.Delay(250);
        }
    }

    internal void Open()
    {
        if(disposed||ownership is not null&&!ownership.TryOpen(new("control-center",ConsoleOverlayKind.ControlCenter,ConsoleOverlayInteraction.Interactive)))return;isOpen=true;Refresh();refreshTimer.Start();
    }

    internal void Close(){isOpen=false;refreshTimer.Stop();ownership?.Close("control-center");}
    private void RefreshTimer_Tick(object? sender,EventArgs e){if(isOpen)Refresh();}
    internal void NotifyControllerStateChanged(){if(isOpen)Refresh();}
    internal void RefreshInventory()=>Refresh();
    internal void Tick(){if(isOpen&&clock()>=nextRefresh)Refresh();}

    internal static string BatteryText(ControllerBatteryLevel level)=>level switch
    {
        ControllerBatteryLevel.High=>"Alta",
        ControllerBatteryLevel.Medium=>"Media",
        ControllerBatteryLevel.Low=>"Baja",
        ControllerBatteryLevel.Critical=>"Crítica",
        _=>"No disponible"
    };

    private void Refresh()
    {
        nextRefresh=clock()+RefreshInterval;telemetry.Refresh();Synchronize();
    }

    private void TelemetryChanged(object? sender,EventArgs e)
    {
        if(disposed)return;
        if(!refreshTimer.Dispatcher.CheckAccess()){refreshTimer.Dispatcher.BeginInvoke(()=>{if(!disposed)Synchronize();});return;}
        Synchronize();
    }
    private void Synchronize()
    {
        var next=telemetry.Current.Select((state,index)=>ToItem(state,index)).ToArray();
        if(items.SequenceEqual(next))return;items=next;Changed?.Invoke(this,EventArgs.Empty);
    }

    internal static ControllerControlCenterItem ToItem(ControllerBatteryState state,int index)
    {
        var slot=int.TryParse(state.ControllerIdentity.AsSpan(state.ControllerIdentity.LastIndexOf(':')+1),out var value)?value+1:0;
        var family=state.Name.Contains("Sony",StringComparison.OrdinalIgnoreCase)||state.Name.Contains("Dual",StringComparison.OrdinalIgnoreCase)?"Sony":state.Name.Contains("Xbox",StringComparison.OrdinalIgnoreCase)||slot>0?"Xbox":state.Name.Contains("Nintendo",StringComparison.OrdinalIgnoreCase)?"Nintendo":"Pad";
        var name=$"{family} {index+1}";
        var glyph=state.Level switch{ControllerBatteryLevel.High=>"▰▰▰▰",ControllerBatteryLevel.Medium=>"▰▰▰▱",ControllerBatteryLevel.Low=>"▰▰▱▱",ControllerBatteryLevel.Critical=>"▱▱▱▱",_=>""};
        return new(name,state.ControllerIdentity,state.Connection,state.Level!=ControllerBatteryLevel.Unknown&&state.IsCharging==true?"Cargando":BatteryText(state.Level),glyph);
    }

    public void Dispose()
    {
        if(disposed)return;disposed=true;Close();refreshTimer.Tick-=RefreshTimer_Tick;telemetry.Changed-=TelemetryChanged;if(ownsTelemetry)telemetry.Dispose();
    }
}
