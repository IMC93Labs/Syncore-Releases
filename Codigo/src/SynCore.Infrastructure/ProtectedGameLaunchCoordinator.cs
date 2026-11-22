using System.Collections.Concurrent;
using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed record ProtectedLaunchResult(bool Success, string Message, CloudEngineResult Cloud, GameLaunchResult? Launch = null);
public sealed record CloudProgress(Guid GameId,string Message,bool IsBusy,bool IsError=false,double? Percentage=null,string? Detail=null,bool IsLocallyDurable=false);

public sealed class ProtectedGameLaunchCoordinator
{
    private readonly IGameRepository games;
    private readonly IGameInstallationRepository installations;
    private readonly IGameLauncherService launcher;
    private readonly ICloudStateRepository repository;
    private readonly ResilientCloudEngine cloud;
    private readonly IFastPreLaunchSaveGuard preLaunchGuard;
    private readonly AppPaths paths;
    private readonly ConcurrentDictionary<Guid, Guid> cloudSessions = [];
    private readonly ConcurrentDictionary<Guid,TaskCompletionSource<bool>> localSaveWaiters=[];
    private readonly ConcurrentDictionary<Guid,SemaphoreSlim> processRegistrationGates=[];
    private readonly ConcurrentDictionary<Guid,CancellationTokenSource> leaseRenewals=[];
    internal TimeSpan LeaseRenewalInterval{get;init;}=TimeSpan.FromSeconds(60);

    public ProtectedGameLaunchCoordinator(IGameRepository games, IGameInstallationRepository installations, IGameLauncherService launcher, ICloudStateRepository repository, ResilientCloudEngine cloud, IFastPreLaunchSaveGuard preLaunchGuard, AppPaths paths)
    {
        this.games = games;
        this.installations = installations;
        this.launcher = launcher;
        this.repository = repository;
        this.cloud = cloud;
        this.preLaunchGuard = preLaunchGuard;
        this.paths = paths;
        launcher.SessionChanged += LauncherSessionChanged;
        cloud.LocalProtectionDurable+=LocalProtectionDurable;
    }

    public event EventHandler<CloudProgress>? ProgressChanged;

    // A running game must keep its remote lease alive; otherwise the lease expires after a few minutes and a second PC
    // could start the same game while this one is still playing.
    private void StartLeaseRenewal(Guid gameId,Guid sessionId)
    {
        var source=new CancellationTokenSource();
        if(leaseRenewals.TryRemove(gameId,out var previous)){try{previous.Cancel();previous.Dispose();}catch{}}
        leaseRenewals[gameId]=source;var interval=LeaseRenewalInterval;
        _=Task.Run(async()=>
        {
            try{while(!source.IsCancellationRequested){await Task.Delay(interval,source.Token);await cloud.RenewSessionLeaseAsync(gameId,sessionId,source.Token);}}
            catch(OperationCanceledException){}
            catch{/* Renewal is best-effort: an expired lease only means another PC may start; conflicts stay protected. */}
        });
    }
    private void StopLeaseRenewal(Guid gameId)
    {
        if(leaseRenewals.TryRemove(gameId,out var source)){try{source.Cancel();source.Dispose();}catch{}}
    }

    public Task<FastPreLaunchSaveGuardResult> CheckLocalProtectionAsync(Guid gameId,CancellationToken ct=default)=>preLaunchGuard.CheckAndRepairAsync(gameId,ct);

    public async Task<CloudEngineResult> InitializeProtectionAsync(SaveProfile profile,CancellationToken ct=default)
    {
        if(profile.GameId is not Guid gameId||profile.DeviceId!=paths.CurrentDeviceId||string.IsNullOrWhiteSpace(profile.NormalizedPath)||string.IsNullOrWhiteSpace(profile.LocalCachePath))
            return new(false,CloudEngineState.NeedsAttention,"El perfil local no conserva una identidad y rutas coherentes.",false);
        var saveSetId=CloudIdentity.SaveSetId(gameId);
        var current=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct);
        var saveSet=current??new GameSaveSet{Id=saveSetId,GameId=gameId,DeviceId=paths.CurrentDeviceId};
        saveSet.Id=saveSetId;saveSet.GameId=gameId;saveSet.DeviceId=paths.CurrentDeviceId;saveSet.State=CloudEngineState.LocalReady;saveSet.HasValidLocalCopy=true;saveSet.HasLocalChanges=true;saveSet.BaseCommitId=null;saveSet.CurrentCommitId=null;saveSet.CurrentPackageId=null;saveSet.ResilientActivationVerified=false;
        saveSet.Sources=[new SaveSource{SaveSetId=saveSetId,LegacySaveProfileId=profile.Id,OriginalPath=profile.NormalizedPath,ActivePath=profile.LocalCachePath,JunctionRequired=true,Verified=true}];
        await repository.UpsertSaveSetAsync(saveSet,ct);
        return await cloud.ProtectInitialAsync(gameId,ct);
    }

    public async Task<CloudEngineResult> ConfigureProtectionPathAsync(SaveProfile profile,CancellationToken ct=default)
    {
        if(profile.GameId is not Guid gameId||profile.DeviceId!=paths.CurrentDeviceId||string.IsNullOrWhiteSpace(profile.NormalizedPath)||string.IsNullOrWhiteSpace(profile.LocalCachePath))
            return new(false,CloudEngineState.NeedsAttention,"El perfil local no conserva una identidad y rutas coherentes.",false);
        var saveSet=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct);
        if(saveSet is null||string.IsNullOrWhiteSpace(saveSet.CurrentCommitId)||string.IsNullOrWhiteSpace(saveSet.CurrentPackageId))return await InitializeProtectionAsync(profile,ct);
        saveSet.Sources=[new SaveSource{SaveSetId=saveSet.Id,LegacySaveProfileId=profile.Id,OriginalPath=profile.NormalizedPath,ActivePath=profile.LocalCachePath,JunctionRequired=true,Verified=true}];saveSet.HasValidLocalCopy=true;
        await repository.UpsertSaveSetAsync(saveSet,ct);await cloud.RefreshManualRecoveryAsync(gameId,ct);
        var refreshed=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct)??saveSet;
        return new(true,refreshed.State,"Ruta de partidas actualizada; se conserva el historial protegido existente.",true,refreshed.CurrentCommitId,refreshed.CurrentPackageId);
    }

    public async Task<ProtectedLaunchResult> LaunchAsync(Guid gameId, CancellationToken ct = default)
    {
        var game = await games.GetAsync(gameId, ct);
        var installation = await installations.GetAsync(gameId, paths.CurrentDeviceId, ct);
        if (game is null || installation is null) return new(false, "El juego no está instalado en este equipo.", new(false, CloudEngineState.NeedsAttention, "Instalación ausente.", false));
        var guard=await preLaunchGuard.CheckAndRepairAsync(gameId,ct);
        if(!guard.Success)return new(false,guard.Message,new(false,CloudEngineState.NeedsAttention,guard.Message,false));
        var decision=await cloud.CanLaunchGameAsync(gameId,ct);if(decision.WaitForLocalCritical){ProgressChanged?.Invoke(this,new(gameId,"Finalizando copia local…",true));await cloud.WaitForLocalCriticalAsync(gameId,ct);decision=await cloud.CanLaunchGameAsync(gameId,ct);}if(!decision.CanLaunch)return new(false,decision.Message,new(false,CloudEngineState.NeedsAttention,decision.Message,false));
        ProgressChanged?.Invoke(this, new(gameId, "Comprobando protección local…", true));
        var prepared = await cloud.PrepareForPlayAsync(gameId, ct);
        if (!prepared.Success || !prepared.CanPlay)
        {
            ProgressChanged?.Invoke(this, new(gameId, prepared.Message, false, true));
            return new(false, prepared.Message, prepared);
        }
        var saveSet = await repository.GetSaveSetAsync(gameId, paths.CurrentDeviceId, CancellationToken.None) ?? throw new InvalidOperationException("SaveSet ausente después del preflight.");
        cloudSessions[gameId] = saveSet.ActiveSessionId!.Value;
        GameLaunchResult launched;
        try{launched=await launcher.LaunchAsync(game,installation,ct);}
        catch(OperationCanceledException)when(ct.IsCancellationRequested)
        {
            StopLeaseRenewal(gameId);await cloud.CompleteSessionAsync(gameId,saveSet.ActiveSessionId.Value,CancellationToken.None);cloudSessions.TryRemove(gameId,out _);throw;
        }
        if (!launched.Success)
        {
            await cloud.CompleteSessionAsync(gameId, saveSet.ActiveSessionId.Value, CancellationToken.None);
            cloudSessions.TryRemove(gameId, out _);
            ProgressChanged?.Invoke(this, new(gameId, launched.Message, false, launched.ErrorCode!=GameLaunchErrorCode.Cancelled));
            return new(false, launched.Message, prepared, launched);
        }
        await RegisterSessionProcessAsync(gameId,saveSet.ActiveSessionId.Value,string.IsNullOrWhiteSpace(installation.ShortcutPath)?"GameSyncHub":"ProtectedShortcut",launcher.ActiveSession,launched);
        StartLeaseRenewal(gameId,saveSet.ActiveSessionId.Value);
        ProgressChanged?.Invoke(this, new(gameId, "Partida protegida. Puedes jugar.", false));
        return new(true, launched.Message, prepared, launched);
    }

    public async Task<CloudEngineResult> RegisterDirectAsync(Guid gameId,string? processPath=null,int? processId=null,DateTimeOffset? processStartUtc=null,CancellationToken ct = default)
    {
        var result = await cloud.RegisterDirectLaunchAsync(gameId,processPath,processId,processStartUtc,ct);
        if (result.Success)
        {
            var set = await repository.GetSaveSetAsync(gameId, paths.CurrentDeviceId, ct);
            if (set?.ActiveSessionId is Guid session) {cloudSessions[gameId] = session;StartLeaseRenewal(gameId,session);}
        }
        else
        {
            var set=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct);
            if(set is{State:CloudEngineState.Playing,ActiveSessionId:not null})throw new IOException("El proceso sigue activo y su registro queda pendiente; se conserva la sesión antes de recuperar.");
        }
        ProgressChanged?.Invoke(this, new(gameId, result.Message, false, !result.Success));
        return result;
    }

    public async Task<CloudEngineResult?> CompleteDirectAsync(Guid gameId, CancellationToken ct = default)
    {
        StopLeaseRenewal(gameId);
        if (!cloudSessions.TryRemove(gameId, out var session)) return null;
        var waiter=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);localSaveWaiters[gameId]=waiter;
        ProgressChanged?.Invoke(this, new(gameId, "Protegiendo la partida en este equipo", true,false,null,"Creando snapshot local verificado"));
        try
        {
            var result=await Task.Run(()=>cloud.SealSessionForBackgroundAsync(gameId,session,ct),ct);waiter.TrySetResult(result.Success);ProgressChanged?.Invoke(this,new(gameId,result.Message,false,!result.Success));return result;
        }
        catch{waiter.TrySetResult(false);throw;}
        finally{localSaveWaiters.TryRemove(new KeyValuePair<Guid,TaskCompletionSource<bool>>(gameId,waiter));}
    }

    public Task<bool> WaitForLocalProtectionAsync(Guid gameId)=>localSaveWaiters.TryGetValue(gameId,out var waiter)?waiter.Task:Task.FromResult(true);
    private void LocalProtectionDurable(Guid gameId,Guid sessionId){if(localSaveWaiters.TryGetValue(gameId,out var waiter))waiter.TrySetResult(true);ProgressChanged?.Invoke(this,new(gameId,"Partida protegida localmente; sincronización remota en segundo plano",true,false,null,"Ya puedes volver al Modo consola",true));}

    private async void LauncherSessionChanged(object? sender, GameSession session)
    {
        if(session.EndUtc is null&&session.Status is GameSessionStatus.Starting or GameSessionStatus.Running or GameSessionStatus.Recovered&&session.TrackedProcessId.HasValue&&cloudSessions.TryGetValue(session.GameId,out var prepared))
        {
            try{await RegisterSessionProcessAsync(session.GameId,prepared,session.LaunchType=="LNK"?"ProtectedShortcut":"GameSyncHub",session,null);}
            catch(Exception ex){ProgressChanged?.Invoke(this,new(session.GameId,"El registro del proceso queda pendiente; se conserva la sesión: "+ex.Message,false,true));}
            return;
        }
        if (session.EndUtc is null || session.Status is GameSessionStatus.Running or GameSessionStatus.Starting or GameSessionStatus.Recovered) return;
        try { await CompleteDirectAsync(session.GameId); }
        catch (Exception ex) { ProgressChanged?.Invoke(this, new(session.GameId, "Partida protegida localmente; la nube necesita reintento: " + ex.Message, false, true)); }
    }
    private async Task RegisterSessionProcessAsync(Guid gameId,Guid sessionId,string origin,GameSession? tracked,GameLaunchResult? launched)
    {
        var gate=processRegistrationGates.GetOrAdd(gameId,_=>new(1,1));await gate.WaitAsync();
        try{await cloud.UpdateSessionProcessAsync(gameId,sessionId,origin,tracked?.ExecutablePath??launched?.ResolvedExecutable,tracked?.TrackedProcessId??launched?.LaunchedProcessId,tracked?.TrackedProcessStartUtc??launched?.StartedUtc,CancellationToken.None);}
        finally{gate.Release();}
    }
}
