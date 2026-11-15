namespace SynCore.App.Services;

internal enum ShellSessionState { DesktopVisible,ConsoleVisible,ResidentHidden,Transitioning }

public sealed class ShellSessionStateCoordinator
{
    private readonly object sync=new();private ShellSessionState state=ShellSessionState.ResidentHidden,previous=ShellSessionState.ResidentHidden,target=ShellSessionState.ResidentHidden;
    internal ShellSessionState State{get{lock(sync)return state;}}
    internal event EventHandler? Changed;
    internal bool TryBegin(ShellSessionState requested)
    {
        lock(sync){if(state==ShellSessionState.Transitioning||state==requested)return false;previous=state;target=requested;state=ShellSessionState.Transitioning;}
        Changed?.Invoke(this,EventArgs.Empty);return true;
    }
    internal void Complete(ShellSessionState requested)
    {
        lock(sync){if(state!=ShellSessionState.Transitioning||target!=requested)return;state=requested;}
        Changed?.Invoke(this,EventArgs.Empty);
    }
    internal void Cancel(ShellSessionState requested)
    {
        lock(sync){if(state!=ShellSessionState.Transitioning||target!=requested)return;state=previous;}
        Changed?.Invoke(this,EventArgs.Empty);
    }
    internal void SetStable(ShellSessionState value)
    {
        lock(sync){state=value;target=value;previous=value;}
        Changed?.Invoke(this,EventArgs.Empty);
    }
}
