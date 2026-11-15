namespace SynCore.Infrastructure;

public sealed record ControllerVirtualizationLease(Guid Id,ControllerVirtualizationPreparation Preparation);

// A lease belongs to one launch attempt/session, never to the global helper itself.
public sealed class ControllerVirtualizationLeases(IControllerVirtualizationSession session)
{
    private readonly SemaphoreSlim gate=new(1,1);
    private readonly HashSet<Guid> consumers=[];
    private ControllerVirtualizationPreparation? prepared;
    private bool closed;

    public async Task<ControllerVirtualizationLease?> AcquireAsync(Guid gameId,CancellationToken ct=default)
    {
        await gate.WaitAsync(ct);
        try
        {
            if(closed)return null;
            if(prepared is null||session.State==ControllerVirtualizationState.Failed)
            {
                if(prepared is not null){await session.StopAsync("HelperExited",CancellationToken.None);prepared=null;}
                try{var result=await session.PrepareAsync(gameId,ct);if(!result.Active)return null;prepared=result;}
                catch{await session.StopAsync("PreflightException",CancellationToken.None);throw;}
            }
            var lease=new ControllerVirtualizationLease(Guid.NewGuid(),prepared);consumers.Add(lease.Id);return lease;
        }
        finally{gate.Release();}
    }

    public async Task ReleaseAsync(ControllerVirtualizationLease? lease,string reason)
    {
        if(lease is null)return;
        await gate.WaitAsync();
        try
        {
            if(!consumers.Remove(lease.Id)||consumers.Count!=0)return;
            prepared=null;await session.StopAsync(reason,CancellationToken.None);
        }
        finally{gate.Release();}
    }

    public async Task CloseAsync()
    {
        await gate.WaitAsync();
        try{if(closed)return;closed=true;consumers.Clear();prepared=null;await session.StopAsync("GshShutdown",CancellationToken.None);}
        finally{gate.Release();}
    }
}
