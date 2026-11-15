namespace SynCore.ControllerVirtualization;

// Recovery uses the existing host loop and an exact GameInput device identity.
internal sealed class ControllerInputRecovery(Func<bool> connected,Action disconnected,Func<bool> reconnect,Func<TimeSpan> now)
{
    internal static readonly TimeSpan RetryInterval=TimeSpan.FromSeconds(1);
    private bool lost;
    private TimeSpan nextAttempt;
    internal static bool MatchesIdentity(ReadOnlySpan<byte> identity,string? expectedIdentity)=>expectedIdentity is null||string.Equals(Convert.ToHexString(identity),expectedIdentity,StringComparison.Ordinal);
    internal void Poll()
    {
        if(connected()&&!lost)return;
        if(!lost){lost=true;disconnected();}
        var time=now();if(time<nextAttempt)return;
        nextAttempt=time+RetryInterval;
        if(reconnect())lost=false;
    }
}

internal enum GuideInputSource { GameInput,Sdl }

// Lock each connection to the first real producer. Never merge two release streams.
internal sealed class GuideInputRouting(Func<bool> sdlAvailable,Action<bool,ulong> deliver,Action cancel,Action<string>? log=null)
{
    private readonly object gate=new();private GuideInputSource? selected;private bool down;
    internal GuideInputSource? Selected {get{lock(gate)return selected;}}
    internal void Observe(GuideInputSource source,bool value,ulong timestamp)
    {
        lock(gate)
        {
            if(selected==GuideInputSource.Sdl&&!sdlAvailable()){if(down)cancel();down=false;selected=null;log?.Invoke("GUIDE SDL lost; retain physical GameInput subscription");}
            if(source==GuideInputSource.Sdl&&!sdlAvailable())return;
            if(selected is null){if(!value)return;selected=source;log?.Invoke($"GUIDE producer confirmed Source={source}");}
            if(selected!=source||down==value)return;
            down=value;deliver(value,timestamp);
        }
    }
    internal void Reset(){lock(gate){if(down)cancel();down=false;selected=null;}}
}
