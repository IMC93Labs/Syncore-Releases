namespace SynCore.Infrastructure;

public enum ControllerHostLifecycleState
{
    Stopped,
    HostReady,
    VirtualizationActive,
    Stopping
}

public sealed class ControllerHostLifecycleStateMachine
{
    private int state=(int)ControllerHostLifecycleState.Stopped;
    public ControllerHostLifecycleState State=>(ControllerHostLifecycleState)Volatile.Read(ref state);

    public bool Start()=>Change(ControllerHostLifecycleState.Stopped,ControllerHostLifecycleState.HostReady);
    public bool Activate()
    {
        while(true){var current=State;if(current==ControllerHostLifecycleState.VirtualizationActive)return true;if(current!=ControllerHostLifecycleState.HostReady)return false;if(Change(current,ControllerHostLifecycleState.VirtualizationActive))return true;}
    }
    public bool Deactivate()
    {
        while(true){var current=State;if(current==ControllerHostLifecycleState.HostReady)return true;if(current!=ControllerHostLifecycleState.VirtualizationActive)return false;if(Change(current,ControllerHostLifecycleState.HostReady))return true;}
    }
    public bool BeginStop()
    {
        while(true)
        {
            var current=State;
            if(current is ControllerHostLifecycleState.Stopped or ControllerHostLifecycleState.Stopping)return false;
            if(Change(current,ControllerHostLifecycleState.Stopping))return true;
        }
    }
    public bool CompleteStop()=>Change(ControllerHostLifecycleState.Stopping,ControllerHostLifecycleState.Stopped);

    private bool Change(ControllerHostLifecycleState expected,ControllerHostLifecycleState next)=>Interlocked.CompareExchange(ref state,(int)next,(int)expected)==(int)expected;
}
