namespace SynCore.App.Services;

// Owned by App, not by a lazily created MainWindow. All coordination runs on its dispatcher.
internal sealed class ResidentControllerAutoEntry : IDisposable
{
    private readonly IGamepadInputProvider provider;
    private readonly Action<Action> dispatch;
    private readonly Action disconnected;
    private readonly ControllerAutoModeCoordinator coordinator;
    private bool started,disposed;

    internal ResidentControllerAutoEntry(IGamepadInputProvider provider,Action<Action> dispatch,
        Func<bool> enabled,Func<bool> consoleOpen,Action enter,Action exit,Action disconnected,Func<bool>? gameActive=null)
    {
        this.provider=provider;this.dispatch=dispatch;this.disconnected=disconnected;
        coordinator=new(()=>provider.IsPhysicalDevice&&enabled(),consoleOpen,enter,exit,gameActive:gameActive);
    }

    internal void Start()
    {
        if(started||disposed)return;
        started=true;provider.ConnectionChanged+=ConnectionChanged;
        ConnectionChanged(provider,provider.IsConnected);
    }

    private void ConnectionChanged(object? sender,bool connected)=>dispatch(()=>
    {
        if(disposed)return;
        if(!connected)disconnected();
        coordinator.HandleConnectionChanged(connected);
    });

    internal void CompleteExit()=>coordinator.CompleteExit(provider.IsConnected);
    internal void SetPairingActive(bool active)=>coordinator.SetPairingActive(active);

    public void Dispose()
    {
        if(disposed)return;disposed=true;
        if(started)provider.ConnectionChanged-=ConnectionChanged;
        coordinator.Dispose();
    }
}
