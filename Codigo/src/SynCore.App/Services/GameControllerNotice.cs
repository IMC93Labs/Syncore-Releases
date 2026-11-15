namespace SynCore.App.Services;

// Dispatcher-owned presentation state; never controls a game or its session.
internal sealed class GameControllerNotice(bool connected,Func<bool> gameActive,Action<string?> present,Func<long> now)
{
    private bool previous=connected;
    private long? expires;
    private readonly Dictionary<string,int> batteryWarnings=new(StringComparer.Ordinal);
    private readonly Dictionary<string,long> healthySince=new(StringComparer.Ordinal);
    internal void BatteryInventoryChanged(IReadOnlyList<ControllerBatteryState> states)
    {
        var connected=states.Select(state=>state.ControllerIdentity).ToHashSet(StringComparer.Ordinal);
        foreach(var identity in healthySince.Keys.Where(identity=>!connected.Contains(identity)).ToArray())healthySince.Remove(identity);
        for(var index=0;index<states.Count;index++)
        {
            var state=states[index];var item=ControllerControlCenterPresenter.ToItem(state,index);
            int? level=state.Level switch{ControllerBatteryLevel.High=>100,ControllerBatteryLevel.Medium=>67,ControllerBatteryLevel.Low=>33,ControllerBatteryLevel.Critical=>0,_=>null};
            BatteryChanged(state.ControllerIdentity,item.Name,level,state.IsCharging!=true);
        }
    }
    internal void BatteryChanged(string? identity,string name,int? level,bool isConnected)
    {
        if(identity is null||!isConnected||!level.HasValue){if(identity is not null)healthySince.Remove(identity);return;}
        // A sustained full reading rearms warnings after replacing/recharging batteries.
        // Brief voltage recovery and reconnects must not repeatedly announce the same low battery.
        if(level.Value>=100)
        {
            if(!healthySince.TryGetValue(identity,out var since))healthySince[identity]=now();
            else if(now()-since>=60000)batteryWarnings.Remove(identity);
            return;
        }
        healthySince.Remove(identity);
        var severity=level.Value<=0?2:level.Value<=33?1:0;
        if(severity==0||!gameActive()||batteryWarnings.GetValueOrDefault(identity)>=severity)return;
        batteryWarnings[identity]=severity;expires=now()+3000;
        present($"Batería {(severity==2?"crítica":"baja")} · {name}");
    }
    internal void ConnectionChanged(bool value)
    {
        if(previous==value)return;
        previous=value;
        if(!gameActive())return;
        expires=now()+3000;
        present(value?"Mando conectado":"Mando desconectado");
    }
    internal void Tick(){if(expires.HasValue&&(!gameActive()||now()>=expires.Value))Clear();}
    internal void Clear(){expires=null;present(null);}
}
