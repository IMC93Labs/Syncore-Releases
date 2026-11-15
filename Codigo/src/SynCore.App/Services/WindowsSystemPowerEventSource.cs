using Microsoft.Win32;

namespace SynCore.App.Services;

public enum SystemPowerEvent { Suspend,Resume }

public interface ISystemPowerEventSource:IDisposable
{
    event EventHandler<SystemPowerEvent>? PowerChanged;
    void Start();
}

internal interface IWindowsPowerModeEvents
{
    event PowerModeChangedEventHandler PowerModeChanged;
}

internal sealed class WindowsPowerModeEvents:IWindowsPowerModeEvents
{
    public event PowerModeChangedEventHandler PowerModeChanged{add=>SystemEvents.PowerModeChanged+=value;remove=>SystemEvents.PowerModeChanged-=value;}
}

public sealed class WindowsSystemPowerEventSource:ISystemPowerEventSource
{
    private readonly object sync=new();private readonly IWindowsPowerModeEvents windows;private bool started,disposed;
    public WindowsSystemPowerEventSource():this(new WindowsPowerModeEvents()){}
    internal WindowsSystemPowerEventSource(IWindowsPowerModeEvents windows)=>this.windows=windows;
    public event EventHandler<SystemPowerEvent>? PowerChanged;

    public void Start()
    {
        lock(sync){if(disposed)throw new ObjectDisposedException(nameof(WindowsSystemPowerEventSource));if(started)return;windows.PowerModeChanged+=OnPowerModeChanged;started=true;}
    }

    public void Dispose()
    {
        lock(sync){if(disposed)return;disposed=true;if(started){windows.PowerModeChanged-=OnPowerModeChanged;started=false;}PowerChanged=null;}
    }

    private void OnPowerModeChanged(object sender,PowerModeChangedEventArgs e)
    {
        SystemPowerEvent? mapped=e.Mode switch{PowerModes.Suspend=>SystemPowerEvent.Suspend,PowerModes.Resume=>SystemPowerEvent.Resume,_=>null};if(mapped is null)return;
        try{PowerChanged?.Invoke(this,mapped.Value);}catch(Exception ex){RuntimeLifecycleDiagnostics.Write("PowerLifecycle",$"event callback failed: {ex.GetType().Name}: {ex.Message}");}
    }
}
