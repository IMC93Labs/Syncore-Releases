namespace SynCore.App.Services;

internal interface IDlss5GameAdapter:IDlss5Backend { Dlss5AdapterKind Kind{get;} }
internal sealed class FeederAdapter(Dlss5PreparationManager preparations,Dlss5Recipe recipe,IDlss5SessionInspector inspector):IDlss5GameAdapter
{
    public Dlss5AdapterKind Kind=>Dlss5AdapterKind.Feeder;
    private Dlss5RuntimeMonitor? monitor;private Dlss5Session? bound;
    public Task<Dlss5Route?> AnalyzeAsync(Dlss5Session session,Dlss5Gpu gpu,CancellationToken ct)
    {
        var state=preparations.Read(session.Executable);
        if(state is null||state.RecipeId!=recipe.Id||!preparations.Reusable(session.Executable,gpu,recipe)||!inspector.Running(session))return Task.FromResult<Dlss5Route?>(null);
        bound=session;monitor=new(session,gpu,recipe,state.Game.Api,inspector);
        // NR-VERDICT v3 reports its interval heartbeat every 30 seconds; do not restamp old evidence.
        return Task.FromResult<Dlss5Route?>(new(Dlss5RouteKind.Adapted,recipe.RuntimeHash,recipe.MinimumDriver,true){EvidenceMaxAge=TimeSpan.FromSeconds(35)});
    }
    public Task PrepareAsync(Dlss5Session session,Dlss5Route route,CancellationToken ct)
    {
        // DLLs/hooks are already installed before launch. Never inject Vulkan infrastructure late.
        ct.ThrowIfCancellationRequested();if(bound!=session||preparations.Read(session.Executable) is null)throw new InvalidOperationException("Preparación previa ausente");return Task.CompletedTask;
    }
    public async Task SetEnabledAsync(Dlss5Session session,bool enabled,CancellationToken ct)
    {
        if(bound!=session||monitor is null||!inspector.Running(session))throw new InvalidOperationException("Sesión distinta");
        // Observe a real initial OFF when the user requests OFF twice, without manufacturing an acknowledgement.
        if(!enabled&&monitor.Read() is {ConfirmedOff:true})return;
        monitor.Command(enabled);preparations.WriteMode(session.Executable,enabled);
        var deadline=DateTimeOffset.UtcNow.AddSeconds(45);
        while(DateTimeOffset.UtcNow<deadline)
        {
            ct.ThrowIfCancellationRequested();if(!inspector.Running(session))throw new InvalidOperationException("El juego se ha cerrado");
            var proof=monitor.Read();if(enabled?proof is {Enabled:true}:proof is {ConfirmedOff:true})return;
            if(monitor.Status==Dlss5RuntimeStatus.Failed)throw new InvalidOperationException("El backend no confirmó procesamiento");
            await Task.Delay(500,ct).ConfigureAwait(false);
        }
        throw new TimeoutException("No se confirmó el cambio de NR");
    }
    public Task<Dlss5Evidence?> ReadEvidenceAsync(Dlss5Session session,CancellationToken ct)
    {ct.ThrowIfCancellationRequested();return Task.FromResult(bound==session?monitor?.Read():null);}
    public Task RestoreAsync(Dlss5Session session,CancellationToken ct)
    {
        preparations.MarkRestore(session.Executable);
        if(inspector.Running(session)){preparations.WriteMode(session.Executable,false);return Task.CompletedTask;}
        preparations.Restore(session.Executable);return Task.CompletedTask;
    }
    public Task EndSessionAsync(Dlss5Session session,CancellationToken ct)
    {
        if(preparations.Read(session.Executable)?.RestorePending==true)return RestoreAsync(session,ct);
        preparations.WriteMode(session.Executable,false);return Task.CompletedTask;
    }
}
