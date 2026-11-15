using System.Collections.Concurrent;
using SynCore.Core;
using Microsoft.Extensions.Logging;

namespace SynCore.Infrastructure;

public enum ControllerVirtualizationState
{
    Idle,
    Preparing,
    Forwarding,
    Neutralized,
    Restoring,
    Failed
}

public sealed record ControllerVirtualizationPreparation(bool Active,string Message,string? PhysicalControllerId=null,string? VirtualControllerId=null);
public sealed record ControllerHostReadiness(bool Available,string Message);

public interface IControllerHostResidency
{
    ControllerHostLifecycleState HostState { get; }
    Task<ControllerHostReadiness> EnsureHostReadyAsync(CancellationToken ct=default);
    Task ReleaseHostReadyAsync(CancellationToken ct=default);
    Task WaitForBackendRestoredAsync()=>Task.CompletedTask;
}

public interface IControllerVirtualizationSession
{
    ControllerVirtualizationState State { get; }
    Task<ControllerVirtualizationPreparation> PrepareAsync(Guid gameId,CancellationToken ct=default);
    Task StopAsync(string reason,CancellationToken ct=default);
}

public sealed class DisabledControllerVirtualizationSession:IControllerVirtualizationSession,IControllerHostResidency
{
    public ControllerVirtualizationState State=>ControllerVirtualizationState.Idle;
    public ControllerHostLifecycleState HostState=>ControllerHostLifecycleState.Stopped;
    public Task<ControllerVirtualizationPreparation> PrepareAsync(Guid gameId,CancellationToken ct=default)=>Task.FromResult(new ControllerVirtualizationPreparation(false,"Feature flag de virtualización desactivado."));
    public Task StopAsync(string reason,CancellationToken ct=default)=>Task.CompletedTask;
    public Task<ControllerHostReadiness> EnsureHostReadyAsync(CancellationToken ct=default)=>Task.FromResult(new ControllerHostReadiness(false,"El host de mando está desactivado."));
    public Task ReleaseHostReadyAsync(CancellationToken ct=default)=>Task.CompletedTask;
}

public sealed class ControllerVirtualizationStateMachine
{
    private int state=(int)ControllerVirtualizationState.Idle;
    public ControllerVirtualizationState State=>(ControllerVirtualizationState)Volatile.Read(ref state);

    public bool TryTransition(ControllerVirtualizationState expected,ControllerVirtualizationState next)
    {
        if(!IsAllowed(expected,next))return false;
        return Interlocked.CompareExchange(ref state,(int)next,(int)expected)==(int)expected;
    }

    public void Reset()=>Volatile.Write(ref state,(int)ControllerVirtualizationState.Idle);

    private static bool IsAllowed(ControllerVirtualizationState from,ControllerVirtualizationState to)=>from switch
    {
        ControllerVirtualizationState.Idle=>to is ControllerVirtualizationState.Preparing,
        ControllerVirtualizationState.Preparing=>to is ControllerVirtualizationState.Forwarding or ControllerVirtualizationState.Restoring or ControllerVirtualizationState.Failed,
        ControllerVirtualizationState.Forwarding=>to is ControllerVirtualizationState.Neutralized or ControllerVirtualizationState.Restoring or ControllerVirtualizationState.Failed,
        ControllerVirtualizationState.Neutralized=>to is ControllerVirtualizationState.Forwarding or ControllerVirtualizationState.Restoring or ControllerVirtualizationState.Failed,
        ControllerVirtualizationState.Restoring=>to is ControllerVirtualizationState.Idle or ControllerVirtualizationState.Failed,
        ControllerVirtualizationState.Failed=>to is ControllerVirtualizationState.Restoring or ControllerVirtualizationState.Idle,
        _=>false
    };
}

public sealed class ControllerVirtualizingGameLauncherService:IGameLauncherService
{
    private readonly IGameLauncherService inner;
    private readonly ControllerVirtualizationLeases leases;
    private readonly AsyncLocal<LaunchConsumer?> launching=new();
    private readonly ConcurrentDictionary<Guid,LaunchConsumer> sessionConsumers=new();
    private readonly IProcessRuntime? processRuntime;
    private readonly ILogger<ControllerVirtualizingGameLauncherService>? logger;
    private readonly ControllerVirtualizationExitTiming exitTiming;
    private readonly ConcurrentDictionary<Guid,ProcessDetectionQuery> processQueries=new();
    private readonly ConcurrentDictionary<Guid,byte> exitConfirmations=new();
    private readonly CancellationTokenSource shutdown=new();

    public ControllerVirtualizingGameLauncherService(IGameLauncherService inner,IControllerVirtualizationSession virtualization,ILogger<ControllerVirtualizingGameLauncherService>? logger=null,IProcessRuntime? processRuntime=null,ControllerVirtualizationExitTiming? exitTiming=null)
    {
        this.inner=inner;
        leases=new(virtualization);
        this.logger=logger;
        this.processRuntime=processRuntime;
        this.exitTiming=exitTiming??ControllerVirtualizationExitTiming.Default;
        inner.SessionChanged+=InnerSessionChanged;
    }

    public event EventHandler<GameSession>? SessionChanged;
    public GameSession? ActiveSession=>inner.ActiveSession;
    public async Task<GameLaunchPreparation> PrepareAsync(Game game,GameInstallation installation,CancellationToken ct=default)
    {
        var preparation=await inner.PrepareAsync(game,installation,ct);if(preparation.Success)processQueries[game.Id]=CreateQuery(game,installation,preparation,DateTimeOffset.UtcNow);return preparation;
    }
    public Task ConfirmAsync(GameInstallation installation,GameLaunchPreparation preparation,CancellationToken ct=default)=>inner.ConfirmAsync(installation,preparation,ct);
    public Task CancelAsync(Game game,CancellationToken ct=default)=>inner.CancelAsync(game,ct);
    public async Task<IReadOnlyList<GameSession>> RecoverAsync(CancellationToken ct=default)
    {
        var recovered=await inner.RecoverAsync(ct);
        foreach(var session in recovered)
        {
            if(session.EndUtc is not null||sessionConsumers.ContainsKey(session.Id))continue;
            var lease=await leases.AcquireAsync(session.GameId,ct);if(lease is null)continue;
            var consumer=new LaunchConsumer(session.GameId,lease);
            if(!sessionConsumers.TryAdd(session.Id,consumer)){await leases.ReleaseAsync(lease,"DuplicateRecovery");continue;}
            consumer.SessionId=session.Id;
            if(session.EndUtc is not null)_=StopAfterConfirmedSessionEndAsync(session,consumer);
        }
        return recovered;
    }

    public async Task<GameLaunchResult> LaunchAsync(Game game,GameInstallation installation,CancellationToken ct=default)
    {
        processQueries.TryAdd(game.Id,CreateQuery(game,installation,null,DateTimeOffset.UtcNow));
        ControllerVirtualizationLease? lease=null;
        try{lease=await leases.AcquireAsync(game.Id,ct);}
        catch(Exception ex)when(ex is not OperationCanceledException)
        {
            logger?.LogWarning(ex,"La virtualización del mando no superó el preflight para {GameId}; el juego seguirá con entrada normal.",game.Id);
        }
        var consumer=new LaunchConsumer(game.Id,lease){Query=processQueries.GetValueOrDefault(game.Id)};var previous=launching.Value;launching.Value=consumer;
        try
        {
            shutdown.Token.ThrowIfCancellationRequested();
            var result=await inner.LaunchAsync(game,installation,ct);
            if(!result.Success){await ReleaseAsync(consumer,"LaunchFailed");}
            else
            {
                if(consumer.SessionId is null&&result.SessionId is{} sessionId){consumer.SessionId=sessionId;sessionConsumers.TryAdd(sessionId,consumer);}
                if(consumer.SessionId is null)await ReleaseAsync(consumer,"LaunchUntracked");
                if(consumer.Query is{} query){consumer.Query=query with{NotBeforeUtc=result.StartedUtc??query.NotBeforeUtc};processQueries[game.Id]=consumer.Query;}
            }
            return result;
        }
        catch{await ReleaseAsync(consumer,"LaunchException");throw;}
        finally{launching.Value=previous;}
    }

    public async Task PrepareForShutdownAsync(CancellationToken ct=default)
    {
        shutdown.Cancel();try{await inner.PrepareForShutdownAsync(ct);}
        finally{await leases.CloseAsync();sessionConsumers.Clear();}
    }

    private void InnerSessionChanged(object? sender,GameSession session)
    {
        // The execution context binds early callbacks (before LaunchAsync returns) to this attempt.
        if(!sessionConsumers.TryGetValue(session.Id,out var consumer)&&launching.Value is{} pending&&pending.GameId==session.GameId&&(pending.SessionId is null||pending.SessionId==session.Id))
        {
            consumer=pending;consumer.SessionId=session.Id;sessionConsumers.TryAdd(session.Id,consumer);
        }
        SessionChanged?.Invoke(this,session);
        if(consumer is not null&&session.EndUtc is not null&&session.Status is not (GameSessionStatus.Running or GameSessionStatus.Starting or GameSessionStatus.Recovered))
            _=StopAfterConfirmedSessionEndAsync(session,consumer);
    }

    private async Task ReleaseAsync(LaunchConsumer consumer,string reason)
    {
        await leases.ReleaseAsync(consumer.Lease,reason);
        if(consumer.SessionId is{} sessionId)sessionConsumers.TryRemove(sessionId,out _);
    }

    private async Task StopAfterConfirmedSessionEndAsync(GameSession session,LaunchConsumer consumer)
    {
        if(!exitConfirmations.TryAdd(session.Id,0))return;
        try
        {
            if(processRuntime is not null&&consumer.Query is{} query)
            {
                logger?.LogWarning("La sesión {GameId} terminó como {Status}; se confirma el proceso real antes de liberar su virtualización.",session.GameId,session.Status);
                if(!await ConfirmProcessExitAsync(query,shutdown.Token))return;
            }
            await ReleaseAsync(consumer,"GameEndedConfirmed:"+session.Status);
        }
        catch(OperationCanceledException)when(shutdown.IsCancellationRequested){}
        catch(Exception ex){logger?.LogWarning(ex,"El rollback de virtualización necesitó recuperación externa para {GameId}.",session.GameId);}
        finally{exitConfirmations.TryRemove(session.Id,out _);}
    }

    private sealed class LaunchConsumer(Guid gameId,ControllerVirtualizationLease? lease)
    {
        public Guid GameId{get;}=gameId;public ControllerVirtualizationLease? Lease{get;}=lease;public Guid? SessionId{get;set;}public ProcessDetectionQuery? Query{get;set;}
    }

    private async Task<bool> ConfirmProcessExitAsync(ProcessDetectionQuery query,CancellationToken ct)
    {
        DateTimeOffset discoveryDeadline=DateTimeOffset.UtcNow+exitTiming.DiscoveryGrace;DateTimeOffset? absentSince=null;bool processWasFound=false;
        while(true)
        {
            ct.ThrowIfCancellationRequested();bool found=processRuntime!.FindCandidates(query).Count>0;
            if(found){if(!processWasFound)logger?.LogInformation("Proceso real del juego aún activo; se mantiene helper, virtual y forwarding.");processWasFound=true;absentSince=null;}
            else if(!processWasFound&&DateTimeOffset.UtcNow<discoveryDeadline){}
            else{absentSince??=DateTimeOffset.UtcNow;if(DateTimeOffset.UtcNow-absentSince>=exitTiming.AbsenceConfirmation)return true;}
            await Task.Delay(exitTiming.PollInterval,ct);
        }
    }

    private static ProcessDetectionQuery CreateQuery(Game game,GameInstallation installation,GameLaunchPreparation? preparation,DateTimeOffset started)
    {
        string? executable=preparation?.ResolvedExecutable??installation.ResolvedExecutablePath??installation.ExecutablePath??game.ExecutablePath;string? working=preparation?.WorkingDirectory??installation.WorkingDirectory??game.WorkingDirectory??Path.GetDirectoryName(executable);string? expected=preparation?.ExpectedProcess??installation.MainProcessName??game.MainProcessName??Path.GetFileNameWithoutExtension(executable);var known=installation.KnownExecutables.Concat(game.KnownExecutables).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();return new(started,expected,known,executable,working);
    }
}

public sealed record ControllerVirtualizationExitTiming(TimeSpan DiscoveryGrace,TimeSpan AbsenceConfirmation,TimeSpan PollInterval)
{
    public static ControllerVirtualizationExitTiming Default{get;}=new(TimeSpan.FromSeconds(15),TimeSpan.FromSeconds(2),TimeSpan.FromMilliseconds(500));
}
