namespace SynCore.App.Services;

public enum SystemPowerLifecycleState { Running,Suspending,Suspended,Resuming }
public sealed record SystemPowerTransitionResult(bool Completed,bool Rejected,Exception? Error=null);

public interface ISystemPowerLifecycleParticipant
{
    int SuspendOrder{get;}
    int ResumeOrder{get;}
    Task PrepareForSuspendAsync(CancellationToken ct);
    Task ResumeAsync(CancellationToken ct);
}

public sealed class SystemPowerLifecycleCoordinator(IEnumerable<ISystemPowerLifecycleParticipant> participants)
{
    private readonly object sync=new();private readonly ISystemPowerLifecycleParticipant[] registered=participants.ToArray();private SystemPowerLifecycleState state=SystemPowerLifecycleState.Running;
    public SystemPowerLifecycleState State{get{lock(sync)return state;}}

    public async Task<SystemPowerTransitionResult> SuspendAsync(CancellationToken ct=default)
    {
        if(!TryBegin(SystemPowerLifecycleState.Running,SystemPowerLifecycleState.Suspending))return new(false,true);
        try{foreach(var participant in registered.OrderBy(value=>value.SuspendOrder))await participant.PrepareForSuspendAsync(ct);Set(SystemPowerLifecycleState.Suspended);return new(true,false);}
        catch(OperationCanceledException){Set(SystemPowerLifecycleState.Running);throw;}
        catch(Exception ex){Set(SystemPowerLifecycleState.Running);return new(false,false,ex);}
    }

    public async Task<SystemPowerTransitionResult> ResumeAsync(CancellationToken ct=default)
    {
        if(!TryBegin(SystemPowerLifecycleState.Suspended,SystemPowerLifecycleState.Resuming))return new(false,true);
        try{foreach(var participant in registered.OrderBy(value=>value.ResumeOrder))await participant.ResumeAsync(ct);Set(SystemPowerLifecycleState.Running);return new(true,false);}
        catch(OperationCanceledException){Set(SystemPowerLifecycleState.Suspended);throw;}
        catch(Exception ex){Set(SystemPowerLifecycleState.Suspended);return new(false,false,ex);}
    }

    private bool TryBegin(SystemPowerLifecycleState expected,SystemPowerLifecycleState transition){lock(sync){if(state!=expected)return false;state=transition;return true;}}
    private void Set(SystemPowerLifecycleState value){lock(sync)state=value;}
}
