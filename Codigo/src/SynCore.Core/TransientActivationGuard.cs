namespace SynCore.Core;

public sealed class TransientActivationGuard(Func<long>? clock=null)
{
    private readonly Func<long> now=clock??(()=>Environment.TickCount64);
    private long blockedUntil;
    public bool IsBlocked=>now()<Interlocked.Read(ref blockedUntil);
    public void Arm(TimeSpan duration)=>Interlocked.Exchange(ref blockedUntil,now()+Math.Max(0,(long)duration.TotalMilliseconds));
    public bool CanActivate(bool resourceAvailable)=>resourceAvailable&&!IsBlocked;
}
