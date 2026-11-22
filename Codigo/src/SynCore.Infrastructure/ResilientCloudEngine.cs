using SynCore.Core;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SynCore.Infrastructure;

public sealed record CloudOperationWatchdogTiming(TimeSpan RemoteStageTimeout)
{
    public static CloudOperationWatchdogTiming Default { get; }=new(TimeSpan.FromMinutes(5));
}

public sealed class ResilientCloudEngine(
    ICloudStateRepository repository,
    DurableCloudJournalStore journals,
    StableSnapshotService snapshots,
    SavePackageCodec packages,
    IImmutableCloudStore remote,
    AppPaths paths,
    IAuditTrailService audit,
    ICloudFaultInjector? faultInjector = null,
    IGameRepository? games = null,
    TransferCenterService? transfers = null,
    CloudOperationWatchdogTiming? watchdogTiming = null,
    ILogger<ResilientCloudEngine>? logger = null,
    TimeProvider? repairClock = null)
{
    private readonly ProtectedSaveHistoryStore protectedHistory=new(Path.Combine(paths.Root,"ProtectedSaveHistory"),packages);
    private readonly TimeSpan leaseDuration = TimeSpan.FromMinutes(3);
    private readonly ICloudFaultInjector faults = faultInjector ?? new NoCloudFaultInjector();
    private readonly CloudOperationWatchdogTiming watchdog=watchdogTiming??CloudOperationWatchdogTiming.Default;
    private readonly SemaphoreSlim reconciliationGate=new(1,1);
    private readonly ConcurrentDictionary<Guid,TaskCompletionSource<bool>> localCriticalPhases=[];
    private readonly ConcurrentDictionary<Guid,string> manualRecoveryBackfillAttempts=[];
    private readonly CloudRepairRetryJournal repairRetries=new(Path.Combine(paths.CloudJournalDirectory,"repair-retries"),repairClock);
    private readonly RecoverableCorruptionAutoRepairService? autoRepair=remote is ICloudPackageRepairStore repairStore?new RecoverableCorruptionAutoRepairService(Path.Combine(paths.CloudJournalDirectory,"auto-repair"),new CloudPackageAutoRepairBackend(repository,repairStore),repairClock):null;
    private readonly DeferredHistoryAuditService historyAudit=new(remote,repository,Path.Combine(paths.CloudJournalDirectory,"auto-repair")){RepairClock=repairClock};
    private readonly RetentionGcService retentionGc=new(remote,new DeferredHistoryAuditService(remote,repository,Path.Combine(paths.CloudJournalDirectory,"auto-repair")),Path.Combine(paths.CloudJournalDirectory,"retention-gc"));
    // All cloud work is cancellable when the application is explicitly exiting.  Local
    // snapshots and junction work are already durable before a cloud operation starts.
    private readonly CancellationTokenSource shutdown = new();
    private readonly object powerSync=new();
    private CancellationTokenSource powerCycle=new();
    private TaskCompletionSource<bool> powerResumed=CompletedSignal();
    private bool systemSuspended;
    public event Action<Guid,Guid>? LocalProtectionDurable;
    public event Action<IReadOnlyList<Guid>>? RecoveryStateChanged;

    public void RequestShutdown() => shutdown.Cancel();
    public bool IsSystemSuspended{get{lock(powerSync)return systemSuspended;}}

    public void PrepareForSystemSuspend()
    {
        lock(powerSync)
        {
            if(systemSuspended)return;
            systemSuspended=true;powerResumed=new(TaskCreationOptions.RunContinuationsAsynchronously);powerCycle.Cancel();
        }
        LogBestEffort(()=>logger?.LogInformation("Cloud prepare suspend: queue quiesced; in-flight recoverable work cancelled at its durable checkpoint."));
    }

    public void ResumeAfterSystemSuspend()
    {
        TaskCompletionSource<bool>? resumed=null;
        lock(powerSync)
        {
            if(!systemSuspended)return;
            powerCycle.Dispose();powerCycle=new();systemSuspended=false;resumed=powerResumed;
        }
        resumed.TrySetResult(true);LogBestEffort(()=>logger?.LogInformation("Cloud resume: workers rearmed; durable reconciliation requested."));
    }

    public Task WaitForSystemResumeAsync(CancellationToken ct=default)
    {
        lock(powerSync)return powerResumed.Task.WaitAsync(ct);
    }

    private CancellationTokenSource LinkPowerCycle(CancellationToken ct)
    {
        lock(powerSync)return CancellationTokenSource.CreateLinkedTokenSource(ct,shutdown.Token,powerCycle.Token);
    }

    private static TaskCompletionSource<bool> CompletedSignal(){var value=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);value.SetResult(true);return value;}

    public async Task<CloudEngineResult> ProtectInitialAsync(Guid gameId,CancellationToken ct=default)
    {
        using var power=LinkPowerCycle(ct);ct=power.Token;ct.ThrowIfCancellationRequested();
        var saveSet=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct);
        if(saveSet is null||saveSet.Sources.Count!=1||!saveSet.Sources[0].Verified||!Directory.Exists(saveSet.Sources[0].ActivePath))return Fail(CloudEngineState.NeedsAttention,"La protección inicial no tiene una única copia local verificable.");
        if(saveSet.ResilientActivationVerified&&!string.IsNullOrWhiteSpace(saveSet.CurrentCommitId)&&!string.IsNullOrWhiteSpace(saveSet.CurrentPackageId)){try{var verifiedAuxiliary=await EnsureManualRecoveryAsync(saveSet,ct);await RecordVerifiedManualRecoveryAsync(saveSet,verifiedAuxiliary,ct);}catch(Exception ex)when(ex is not OperationCanceledException){await repository.TryUpdateSaveSetAuxiliaryAsync(saveSet.GameId,saveSet.DeviceId,saveSet.Revision,new(ManualRecoveryPending:true,ManualRecoveryMessage:ex.Message),CancellationToken.None);await AuditAsync("ManualRecoveryBackfillFailed",saveSet,"BackfillManualRecovery","AuxiliaryFailed",ex.Message,CancellationToken.None);}return new(true,saveSet.State,"La partida inicial ya está protegida.",true,saveSet.CurrentCommitId,saveSet.CurrentPackageId);}
        var session=new CloudSessionJournal{GameId=gameId,SaveSetId=saveSet.Id,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.Playing,LaunchOrigin="InitialProtection"};
        saveSet.ActiveSessionId=session.SessionId;saveSet.State=CloudEngineState.Playing;saveSet.HasValidLocalCopy=true;saveSet.HasLocalChanges=true;
        await journals.WriteSessionAsync(session,ct);await repository.UpsertSessionAsync(session,ct);await repository.UpsertSaveSetAsync(saveSet,ct);
        return await CompleteSessionAsync(gameId,session.SessionId,ct);
    }

    public async Task<CloudEngineResult> PrepareForPlayAsync(Guid gameId, CancellationToken ct = default)
    {
        using var power=LinkPowerCycle(ct);ct=power.Token;ct.ThrowIfCancellationRequested();
        var saveSet = await repository.GetSaveSetAsync(gameId, paths.CurrentDeviceId, ct);
        if(saveSet?.State==CloudEngineState.Conflict)return Fail(CloudEngineState.Conflict,ConflictMessage(saveSet.BaseCommitId,saveSet.CurrentCommitId,null),false,saveSet.CurrentCommitId,saveSet.CurrentPackageId);
        if (saveSet is null) return Fail(CloudEngineState.NeedsAttention, "Este juego no tiene una carpeta de partidas configurada.");
        if(saveSet.State==CloudEngineState.RecoveryRequired)return Fail(saveSet.State,"La recuperación requiere revisar las variantes protegidas antes de iniciar el juego.");
        if (saveSet.LocalRoutePending) return Fail(CloudEngineState.NeedsAttention, "Las partidas importadas están protegidas, pero falta configurar la ruta local antes de jugar.");
        if (saveSet.PathMigrationOperationId.HasValue) return Fail(CloudEngineState.NeedsAttention, "La migración de la carpeta de partidas está pendiente.");
        if (saveSet.MigrationState == SaveSetMigrationState.NeedsAttention) return Fail(CloudEngineState.NeedsAttention, "El juego tiene varias fuentes antiguas. Deben revisarse sin mezclarlas.");
        if (saveSet.Sources.Count != 1 || !saveSet.Sources[0].Verified) return Fail(CloudEngineState.NeedsAttention, "La partida necesita una única fuente verificada para automatizarse.");
        if(saveSet.RemoteProtocolVersion==RemoteProtocolVersion.LegacyGenerationV1&&!saveSet.ResilientActivationVerified)return Fail(CloudEngineState.NeedsAttention,"Sistema anterior detectado. Revisa y confirma la migración antes de activar la nube automática.");

        await using var gate = await AcquireAsync(saveSet.Id, ct);
        if (gate is null) return Fail(CloudEngineState.NeedsAttention, "Ya hay otra operación de nube para este juego.");
        saveSet=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct)??saveSet;
        if(saveSet.PathMigrationOperationId.HasValue)return Fail(CloudEngineState.NeedsAttention,"La migración de la carpeta de partidas está pendiente.");

        RemoteCommit? detectedCurrent=null;
        try
        {
            if (saveSet.State == CloudEngineState.Playing) return Fail(CloudEngineState.Playing, "El juego ya está activo.");
            var interrupted = (await repository.GetInterruptedSessionsAsync(ct)).Where(value => value.SaveSetId == saveSet.Id).ToArray();
            if (interrupted.Length > 0)
            {
                saveSet.State = CloudEngineState.InterruptedSession;
                await repository.UpsertSaveSetAsync(saveSet, ct);
                return Fail(CloudEngineState.InterruptedSession, "Existe una sesión interrumpida; se protegerá antes de descargar.");
            }

            if((await repository.GetIncompleteOperationsAsync(ct)).Any(value=>value.SaveSetId==saveSet.Id&&value.LocalSealCompletedUtc.HasValue&&!string.IsNullOrWhiteSpace(value.PackageId)&&!IsTerminal(value.Stage)))
            {
                await gate.ReleaseAsync();
                return await PrepareForPlayLocalAsync(gameId,ct);
            }

            if(saveSet.State==CloudEngineState.NeedsAttention&&IsHistoryRecoveryPending(saveSet))
            {
                var prior=await repository.GetCommitAsync(saveSet.BaseCommitId??saveSet.CurrentCommitId??"",ct);
                await RepairProtectedHistoryAsync(saveSet,prior is null?[]:[prior],true,ct);
                CloudStateMachine.Transition(saveSet,CloudEngineState.LocalReady);
            }
            CloudStateMachine.Transition(saveSet, CloudEngineState.PreflightChecking);
            await repository.UpsertSaveSetAsync(saveSet, ct);
            var lease = await remote.ReadLeaseAsync(gameId, ct);
            if (lease is not null && lease.DeviceId != paths.CurrentDeviceId && lease.ExpiresUtc > DateTimeOffset.UtcNow && lease.State == "Playing")
            {
                saveSet.State = CloudEngineState.NeedsAttention;
                await repository.UpsertSaveSetAsync(saveSet, ct);
                return Fail(CloudEngineState.NeedsAttention, "Otro equipo sigue jugando. Espera a que termine o revisa el aviso.");
            }

            var commits = await remote.ListCommitsAsync(gameId, ct);
            var remoteState = await remote.ReadStateAsync(gameId, ct);
            var remoteCurrent = GetAuthoritativeCurrent(commits, remoteState);
            detectedCurrent=remoteCurrent;
            if (remoteState is null && RemoteGraphResult.Build(commits) is { HasConflict: true } graph)
            {
                await PreserveGraphConflictAsync(saveSet, graph, ct);
                return Fail(CloudEngineState.Conflict, "Hay dos avances diferentes. Se han conservado ambos.");
            }

            if (remoteCurrent is not null && remoteCurrent.CommitId != saveSet.BaseCommitId)
            {
                string? expectedLocalContentHash=null;
                if(!string.IsNullOrWhiteSpace(saveSet.CurrentCommitId))
                {
                    var baseline=commits.SingleOrDefault(value=>value.CommitId==saveSet.CurrentCommitId)
                        ??throw new InvalidDataException("No puede verificarse la versión local anterior; descarga detenida.");
                    var verifiedBase=await ProtectCommitAsync(saveSet,baseline,ct);
                    expectedLocalContentHash=await snapshots.CalculateContentHashAsync(saveSet.Sources[0].ActivePath,ct);
                    if(expectedLocalContentHash!=verifiedBase.ContentHash)
                    {
                        var verifiedRemote=await ProtectCommitAsync(saveSet,remoteCurrent,ct);
                        if(expectedLocalContentHash!=verifiedRemote.ContentHash)
                        {
                            // A stale clean flag cannot prove that an externally changed save
                            // still belongs to its published commit. Seal it through the same
                            // durable session/queue/CAS pipeline before considering any download.
                            await BeginSessionAsync(saveSet,false,ct,localOnly:true,baseManifestHash:verifiedBase.ContentHash);
                            await gate.ReleaseAsync();
                            var sealedLocal=await CompleteSessionAsync(gameId,saveSet.ActiveSessionId!.Value,ct);
                            return sealedLocal.Success?await PrepareForPlayAsync(gameId,ct):sealedLocal;
                        }
                    }
                }
                if (saveSet.HasLocalChanges)
                {
                    var localCurrent = saveSet.CurrentCommitId ?? saveSet.BaseCommitId;
                    if (string.IsNullOrWhiteSpace(localCurrent) || IsDescendantOrSame(remoteCurrent.CommitId, localCurrent, commits))
                    {
                        saveSet.HasLocalChanges = false;
                        await ApplyRemoteAsync(saveSet, remoteCurrent, ct,expectedLocalContentHash);
                    }
                    else
                    {
                        await PreserveConflictAsync(saveSet, saveSet.BaseCommitId ?? "initial", localCurrent, remoteCurrent.CommitId, ct);
                        return Fail(CloudEngineState.Conflict, "La copia local y la nube avanzaron por separado.");
                    }
                }
                else await ApplyRemoteAsync(saveSet, remoteCurrent, ct,expectedLocalContentHash);
            }

            CloudStateMachine.Transition(saveSet, CloudEngineState.ReadyToPlay);
            // A session with no in-game writes can still contain unregistered changes
            // made before launch. Compare it to the published base, not just to itself.
            string? sessionBaseHash=null;
            if(remoteCurrent is not null&&remoteCurrent.CommitId==saveSet.BaseCommitId&&!saveSet.HasLocalChanges)
                sessionBaseHash=(await ProtectCommitAsync(saveSet,remoteCurrent,ct)).ContentHash;
            return await BeginSessionAsync(saveSet, false, ct,baseManifestHash:sessionBaseHash);
        }
        catch(HistoryRecoveryBlockedException ex)
        {
            saveSet.State=CloudEngineState.NeedsAttention;await repository.UpsertSaveSetAsync(saveSet,ct);
            return Fail(saveSet.State,ex.Message);
        }
        catch (Exception ex) when (IsOffline(ex))
        {
            if (!saveSet.HasValidLocalCopy)
            {
                saveSet.State = CloudEngineState.OfflinePending;
                await repository.UpsertSaveSetAsync(saveSet, ct);
                return new(false, saveSet.State, "Sin conexión y sin una copia local verificada.", false);
            }
            try{return await BeginSessionAsync(saveSet,true,ct);}
            catch(HistoryRecoveryBlockedException recoveryError){saveSet.State=CloudEngineState.NeedsAttention;await repository.UpsertSaveSetAsync(saveSet,ct);return Fail(saveSet.State,recoveryError.Message);}
        }
        catch (FileNotFoundException ex) when (HasHealthyLocalProtection(saveSet))
        {
            // A missing managed Drive resource must not turn a verified local cache/junction into
            // an unsafe save. Leave the remote repair explicit and continue local-first.
            if(detectedCurrent is not null)await EnqueueCurrentPackageRepairAsync(saveSet,detectedCurrent,ex,CancellationToken.None,true);saveSet.RemoteRepairPending = true;
            saveSet.RemoteRepairMessage = ex.Message;
            await repository.UpsertSaveSetAsync(saveSet, ct);
            await AuditAsync("CloudReferenceRepairPending", saveSet, "Preflight", "LocalFirst", ex.Message, CancellationToken.None);
            return await BeginSessionAsync(saveSet, true, ct);
        }
        catch (GoogleDriveApiException ex) when (ex.StatusCode==System.Net.HttpStatusCode.NotFound&&HasHealthyLocalProtection(saveSet))
        {
            if(detectedCurrent is not null)await EnqueueCurrentPackageRepairAsync(saveSet,detectedCurrent,ex,CancellationToken.None,true);saveSet.RemoteRepairPending=true;saveSet.RemoteRepairMessage=ex.Message;
            await repository.UpsertSaveSetAsync(saveSet,ct);
            await AuditAsync("CloudReferenceRepairPending",saveSet,"Preflight","LocalFirst",ex.Message,CancellationToken.None);
            return await BeginSessionAsync(saveSet,true,ct);
        }
        catch(IOException ex) when(saveSet.State is CloudEngineState.DownloadPending or CloudEngineState.Downloading or CloudEngineState.ApplyingDownload or CloudEngineState.ReadyToPlay)
        {
            // A transport or filesystem interruption during a verified remote apply is retryable.
            // Keep A untouched (or the durable local-apply journal) instead of converting it into
            // a permanent attention flag that prevents startup recovery.
            saveSet.State=CloudEngineState.DownloadPending;await repository.UpsertSaveSetAsync(saveSet,CancellationToken.None);return Fail(saveSet.State,"La descarga quedó interrumpida y se reanudará de forma segura: "+ex.Message,saveSet.HasValidLocalCopy,saveSet.CurrentCommitId,saveSet.CurrentPackageId);
        }
        catch(Exception ex) when((ex is InvalidDataException or JsonException)&&detectedCurrent is not null&&HasHealthyLocalProtection(saveSet))
        {
            await EnqueueCurrentPackageRepairAsync(saveSet,detectedCurrent,ex,CancellationToken.None);saveSet.RemoteRepairPending=true;saveSet.RemoteRepairMessage=ex.Message;await repository.UpsertSaveSetAsync(saveSet,CancellationToken.None);return await BeginSessionAsync(saveSet,true,ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            saveSet.State = CloudEngineState.NeedsAttention;
            await repository.UpsertSaveSetAsync(saveSet, ct);
            return Fail(saveSet.State, ex.Message);
        }
    }

    public async Task<CloudEngineResult> PrepareForPlayLocalAsync(Guid gameId,CancellationToken ct=default)
    {
        var decision=await CanLaunchGameAsync(gameId,ct);if(decision.WaitForLocalCritical){await WaitForLocalCriticalAsync(gameId,ct);decision=await CanLaunchGameAsync(gameId,ct);}if(!decision.CanLaunch)return Fail(CloudEngineState.NeedsAttention,decision.Message);
        var saveSet=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct);
        if(saveSet is null)return Fail(CloudEngineState.NeedsAttention,"Este juego no tiene una carpeta de partidas configurada.");
        if(saveSet.LocalRoutePending)return Fail(CloudEngineState.NeedsAttention,"Configura la ruta local de las partidas importadas antes de jugar.");
        if(saveSet.PathMigrationOperationId.HasValue)return Fail(CloudEngineState.NeedsAttention,"La migración de la carpeta de partidas está pendiente.");
        if(saveSet.MigrationState==SaveSetMigrationState.NeedsAttention||saveSet.Sources.Count!=1||!saveSet.Sources[0].Verified)return Fail(CloudEngineState.NeedsAttention,"La partida necesita una única fuente local verificada.");
        await using var gate=await AcquireAsync(saveSet.Id,ct);saveSet=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct)??saveSet;
        decision=await CanLaunchGameAsync(gameId,ct);
        if(!decision.CanLaunch)return Fail(saveSet.State,decision.Message);
        if(saveSet.LocalRoutePending||saveSet.MigrationState==SaveSetMigrationState.NeedsAttention||saveSet.Sources.Count!=1||!saveSet.Sources[0].Verified)return Fail(CloudEngineState.NeedsAttention,"La protección local cambió mientras se esperaba; se conserva sin iniciar otra sesión.");
        if(saveSet.PathMigrationOperationId.HasValue)return Fail(CloudEngineState.NeedsAttention,"La migración de la carpeta de partidas está pendiente.");
        if(saveSet.State==CloudEngineState.Playing)return Fail(CloudEngineState.Playing,"El juego ya está activo.");
        if((await repository.GetInterruptedSessionsAsync(ct)).Any(value=>value.SaveSetId==saveSet.Id))return Fail(CloudEngineState.InterruptedSession,"Existe una sesión interrumpida que requiere atención antes de jugar.");
        return await BeginSessionAsync(saveSet,false,ct,true);
    }

    public Task<CloudEngineResult> CompleteSessionAsync(Guid gameId,Guid sessionId,CancellationToken ct=default)=>CompleteSessionCoreAsync(gameId,sessionId,true,ct);
    public Task<CloudEngineResult> SealSessionForBackgroundAsync(Guid gameId,Guid sessionId,CancellationToken ct=default)=>CompleteSessionCoreAsync(gameId,sessionId,false,ct);

    public async Task ClaimPathMigrationAsync(Guid gameId,Guid operationId,CancellationToken ct=default)
    {
        var set=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct)??throw new IOException("SaveSet ausente.");
        // Remote first: remote publication may briefly acquire the local lock while completing.
        await using var remoteGate=await AcquireRemoteAsync(set.Id,ct);
        await using var localGate=await AcquireAsync(set.Id,ct);
        set=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct)??throw new IOException("SaveSet ausente.");
        if(set.PathMigrationOperationId==operationId)return;
        if(set.PathMigrationOperationId.HasValue||set.State!=CloudEngineState.Synced||set.HasLocalChanges||set.ActiveSessionId.HasValue||set.LocalRoutePending
           ||(await repository.GetIncompleteOperationsAsync(ct)).Any(value=>value.SaveSetId==set.Id)
           ||(await repository.GetInterruptedSessionsAsync(ct)).Any(value=>value.SaveSetId==set.Id)
           ||(await repository.GetOpenConflictsAsync(gameId,ct)).Count>0)
            throw new IOException("Hay una sesión, sincronización, conflicto o migración incompatible en curso.");
        set.PathMigrationOperationId=operationId;
        await repository.UpsertSaveSetAsync(set,ct);
    }

    public async Task<CloudLaunchDecision> CanLaunchGameAsync(Guid gameId,CancellationToken ct=default)
    {
        if(localCriticalPhases.ContainsKey(gameId))return new(false,true,"Finalizando copia local…");
        var saveSet=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct);
        if(saveSet is null)return new(false,false,"Este juego no tiene una carpeta de partidas configurada.");
        if(saveSet.LocalRoutePending)return new(false,false,"Configura la ruta local de las partidas importadas antes de jugar.");
        if(saveSet.PathMigrationOperationId.HasValue)return new(false,false,"La migración de la carpeta de partidas está pendiente.");
        if(saveSet.State==CloudEngineState.Playing)return new(false,false,"El juego ya está activo.");
        if(saveSet.State is CloudEngineState.DownloadPending or CloudEngineState.Downloading or CloudEngineState.ApplyingDownload or CloudEngineState.RecoveryRequired)return new(false,false,"La copia local está siendo restaurada y todavía no es seguro iniciar el juego.");
        if(saveSet.State==CloudEngineState.Conflict||(await repository.GetOpenConflictsAsync(gameId,ct)).Count>0)return new(false,false,"Existe un conflicto de partidas que requiere una decisión.");
        if(saveSet.State==CloudEngineState.NeedsAttention&&!HasHealthyLocalProtection(saveSet))return new(false,false,"La protección local requiere atención antes de iniciar el juego.");
        return new(true,false,"La copia local está preparada.");
    }

    public async Task WaitForLocalCriticalAsync(Guid gameId,CancellationToken ct=default)
    {
        while(localCriticalPhases.TryGetValue(gameId,out var pending))await pending.Task.WaitAsync(ct);
    }

    private async Task<CloudEngineResult> CompleteSessionCoreAsync(Guid gameId, Guid sessionId,bool processRemote, CancellationToken ct)
    {
        using var power=LinkPowerCycle(ct);ct=power.Token;ct.ThrowIfCancellationRequested();
        var saveSet = await repository.GetSaveSetAsync(gameId, paths.CurrentDeviceId, ct) ?? throw new InvalidOperationException("SaveSet ausente.");
        if (saveSet.ActiveSessionId != sessionId || saveSet.State is not (CloudEngineState.Playing or CloudEngineState.InterruptedSession)) return Fail(CloudEngineState.NeedsAttention, "La sesión no coincide con el estado durable.");
        var localCritical=localCriticalPhases.GetOrAdd(gameId,_=>new(TaskCreationOptions.RunContinuationsAsynchronously));
        var localSealCompleted=false;CloudLock gate;
        try{gate=await AcquireAsync(saveSet.Id,ct)??throw new IOException("No se pudo adquirir el bloqueo local de partidas.");}
        catch{CompleteLocalCritical(gameId,localCritical,false);throw;}
        await using var localGate=gate;
        saveSet=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct)??throw new InvalidOperationException("SaveSet ausente después de adquirir el bloqueo local.");
        if(saveSet.ActiveSessionId!=sessionId||saveSet.State is not (CloudEngineState.Playing or CloudEngineState.InterruptedSession)){CompleteLocalCritical(gameId,localCritical,false);return Fail(CloudEngineState.NeedsAttention,"La sesión cambió antes de poder sellarse.");}
        if(saveSet.PathMigrationOperationId.HasValue&&(await repository.GetSessionAsync(sessionId,ct))?.LaunchOrigin!="SaveSetPathMigration")
        {CompleteLocalCritical(gameId,localCritical,false);return Fail(CloudEngineState.NeedsAttention,"La migración de la carpeta de partidas está pendiente.");}
        var source = saveSet.Sources.Single();
        var operation = new CloudSyncOperation { SaveSetId = saveSet.Id, GameId = gameId,SessionId=sessionId, Kind = CloudOperationKind.Snapshot, BaseCommitId = saveSet.LocalHeadCommitId??saveSet.BaseCommitId, Stage = CloudOperationStage.Started };
        var transferName=games is null?"Juego":(await games.GetAsync(gameId,ct))?.Name??"Juego";
        using(transfers?.EnterBackgroundWork())transfers?.StartOrUpdate(operation.OperationId,gameId,transferName,"Current / Previous",TransferStage.Preparing);

        try
        {
            CloudStateMachine.Transition(saveSet, CloudEngineState.WaitingForStability);
            await PersistAsync(saveSet, operation, ct);
            var snapshotPath = Path.Combine(paths.CloudGamesDirectory, gameId.ToString("N"), "Snapshots", "PostSession", operation.OperationId.ToString("N"));operation.SnapshotPath=snapshotPath;
            CloudStateMachine.Transition(saveSet, CloudEngineState.CreatingSnapshot);
            await repository.UpsertSaveSetAsync(saveSet, ct);
            await faults.HitAsync(CloudFaultPoint.BeforeSnapshot, operation.OperationId, ct);
            var snapshot = await snapshots.CreateAsync(source.ActivePath, snapshotPath, 3, TimeSpan.FromMilliseconds(150), ct,duringCopy:token=>faults.HitAsync(CloudFaultPoint.DuringSnapshot,operation.OperationId,token));
            await faults.HitAsync(CloudFaultPoint.AfterSnapshot, operation.OperationId, ct);
            var sessionJournal = await journals.ReadSessionAsync(sessionId, ct);
            if(sessionJournal is not null)
            {
                sessionJournal.EndedUtc=DateTimeOffset.UtcNow;sessionJournal.Duration=sessionJournal.EndedUtc.Value-sessionJournal.StartedUtc;sessionJournal.OperationId=operation.OperationId;
                sessionJournal.FilesChanged=sessionJournal.BaseManifestHash==snapshot.ContentHash?0:checked((int)Math.Min(snapshot.FileCount,int.MaxValue));sessionJournal.BytesChanged=sessionJournal.BaseManifestHash==snapshot.ContentHash?0:snapshot.TotalBytes;
                await journals.WriteSessionAsync(sessionJournal,ct);await repository.UpsertSessionAsync(sessionJournal,ct);
            }
            operation.BaseCommitId=sessionJournal?.BaseCommitId??saveSet.LocalHeadCommitId??saveSet.BaseCommitId;
            if (saveSet.BaseCommitId is not null && sessionJournal?.BaseManifestHash == snapshot.ContentHash)
            {
                CloudStateMachine.Transition(saveSet, CloudEngineState.Synced);
                saveSet.ActiveSessionId = null;
                saveSet.HasLocalChanges = false;
                operation.Stage = CloudOperationStage.Completed;
                await PersistAsync(saveSet, operation, ct);
                localSealCompleted=true;CompleteLocalCritical(gameId,localCritical,true);
                LocalProtectionDurable?.Invoke(gameId,sessionId);
                await FinishUnchangedJournalAsync(saveSet, sessionId, sessionJournal, ct);
                await AuditAsync("CloudSessionUnchanged", saveSet, "PostSession", "Completed", "La partida no cambió; no se creó ni subió otro paquete.", ct);
                transfers?.Complete(operation.OperationId);
                return new(true, CloudEngineState.Synced, "Partida sin cambios; no fue necesario subir nada.", true, saveSet.BaseCommitId, saveSet.CurrentPackageId);
            }
            transfers?.PromoteToForeground(operation.OperationId);
            CloudStateMachine.Transition(saveSet, CloudEngineState.ProtectedLocally);
            saveSet.HasValidLocalCopy = true;
            saveSet.HasLocalChanges = true;
            operation.Stage = CloudOperationStage.Verified;
            await PersistAsync(saveSet, operation, ct);

            CloudStateMachine.Transition(saveSet, CloudEngineState.PackagePending);
            operation.Kind = CloudOperationKind.Package;
            operation.Stage = CloudOperationStage.Started;
            await PersistAsync(saveSet, operation, ct);
            var priorOperations=await repository.GetOperationsForGameAsync(gameId,ct);var predecessor=priorOperations.Where(value=>value.OperationId!=operation.OperationId&&value.LocalSealCompletedUtc.HasValue&&!IsTerminal(value.Stage)).OrderBy(value=>value.GenerationSequence).ThenBy(value=>value.LocalSealCompletedUtc).LastOrDefault();operation.BaseCommitId=predecessor?.CommitId??operation.BaseCommitId;operation.PredecessorOperationId=predecessor?.OperationId;operation.GenerationSequence=Math.Max(saveSet.NextGenerationSequence,priorOperations.Select(value=>value.GenerationSequence).DefaultIfEmpty().Max()+1);
            var packagePath = Path.Combine(paths.CloudPackageDirectory, operation.OperationId.ToString("N") + ".gshpack");
            await faults.HitAsync(CloudFaultPoint.BeforePackage, operation.OperationId, ct);
            var package = await packages.CreateAsync(snapshot.Path, packagePath, gameId, saveSet.Id, paths.CurrentDeviceId, operation.BaseCommitId, operation.OperationId, ct: ct,duringWrite:token=>faults.HitAsync(CloudFaultPoint.DuringPackage,operation.OperationId,token));
            transfers?.Report(operation.OperationId,TransferStage.Preparing,new FileInfo(package.LocalPath).Length,new FileInfo(package.LocalPath).Length);
            operation.PackageId = package.PackageId;
            operation.CommitId = package.CommitId;
            operation.Stage = CloudOperationStage.Durable;
            await PersistAsync(saveSet, operation, ct);
            await faults.HitAsync(CloudFaultPoint.AfterPackage, operation.OperationId, ct);
            await repository.UpsertPackageAsync(package, ct);
            var validation = await packages.ValidateAsync(package.LocalPath, gameId, saveSet.Id, ct);
            operation.LocalSealCompletedUtc=DateTimeOffset.UtcNow;operation.BackgroundGeneration=!processRemote||sessionJournal?.LaunchOrigin=="InitialProtection";
            saveSet.NextGenerationSequence=operation.GenerationSequence+1;saveSet.LocalHeadCommitId=package.CommitId;saveSet.LocalHeadPackageId=package.PackageId;saveSet.ActiveSessionId=null;saveSet.State=CloudEngineState.PackagePending;saveSet.HasLocalChanges=true;
            if(sessionJournal is not null){sessionJournal.State=CloudEngineState.PackagePending;sessionJournal.WasInterrupted=false;await journals.WriteSessionAsync(sessionJournal,ct);await repository.UpsertSessionAsync(sessionJournal,ct);}
            await PersistAsync(saveSet,operation,ct);
            await localGate.ReleaseAsync();localSealCompleted=true;CompleteLocalCritical(gameId,localCritical,true);
            LocalProtectionDurable?.Invoke(gameId,sessionId);
            if(!processRemote){transfers?.Report(operation.OperationId,TransferStage.Queued);return new(true,CloudEngineState.PackagePending,"Partida protegida localmente; sincronización remota en cola.",true,package.CommitId,package.PackageId);}
            await using var remoteGate=await AcquireRemoteAsync(saveSet.Id,ct);
            var commit = new RemoteCommit
            {
                CommitId = validation.Manifest.CommitId,
                ParentCommitId = operation.BaseCommitId,
                PackageId = package.PackageId,
                PackageHash = package.PackageHash,
                ManifestHash = package.ManifestHash,
                GameId = gameId,
                SaveSetId = saveSet.Id,
                DeviceId = paths.CurrentDeviceId,
                OperationId = operation.OperationId,
                FileCount = validation.Manifest.FileCount,
                TotalBytes = validation.Manifest.TotalBytes,
                CreatedUtc = validation.Manifest.CreatedUtc
            };
            operation.PackageId = package.PackageId;
            operation.CommitId = commit.CommitId;

            // The durable intent is written before either remote branch starts.  The immutable
            // package and the auxiliary recovery tree can now prepare concurrently, but neither
            // becomes visible as Current until the common commit phase below.
            var baseState=await WatchRemoteAsync(operation.OperationId,"ReadRemoteBaseState",token=>remote.ReadStateAsync(gameId,token),ct);
            operation.TransactionSchemaVersion=1;
            operation.TransactionBaseCommitId=baseState?.CurrentCommitId;
            operation.TransactionPreviousPackageId=baseState?.CurrentPackageId;
            operation.TransactionPackageVerified=false;
            operation.TransactionManualRecoveryPrepared=false;
            operation.TransactionStatePublished=false;
            await PersistRemoteCheckpointAsync(operation,ct);

            operation.Kind = CloudOperationKind.Upload;
            await PersistRemoteCheckpointAsync(operation,ct);
            transfers?.Report(operation.OperationId,TransferStage.Uploading,0,new FileInfo(package.LocalPath).Length);
            await faults.HitAsync(CloudFaultPoint.DuringUpload, operation.OperationId, ct);
            await WatchRemoteAsync(operation.OperationId,"UploadPackage",token=>remote.PutPackageAsync(package,token),ct);
            await faults.HitAsync(CloudFaultPoint.AfterUpload, operation.OperationId, ct);
            transfers?.Report(operation.OperationId,TransferStage.Verifying,new FileInfo(package.LocalPath).Length,new FileInfo(package.LocalPath).Length);
            operation.Stage = CloudOperationStage.Verified;
            operation.TransactionPackageVerified=true;
            operation.TransactionManualRecoveryPrepared=false;
            operation.TransactionManualRecoveryStageId=null;
            operation.TransactionManualRecoveryFingerprint=null;
            await PersistRemoteCheckpointAsync(operation,ct);
            await WatchRemoteAsync(operation.OperationId,"UploadCommit",token=>remote.PutCommitAsync(commit,token),ct);
            await faults.HitAsync(CloudFaultPoint.AfterRemoteVerify, operation.OperationId, ct);
            await repository.UpsertCommitAsync(commit, ct);

            operation.Kind = CloudOperationKind.Publish;
            await PersistRemoteCheckpointAsync(operation,ct);
            var commits=await WatchRemoteAsync(operation.OperationId,"ListRemoteCommits",token=>remote.ListCommitsAsync(gameId,token),ct);var graph=RemoteGraphResult.Build(commits);var prior=await WatchRemoteAsync(operation.OperationId,"ReadRemoteStateBeforePublish",token=>remote.ReadStateAsync(gameId,token),ct);
            var remoteChangedDuringPreparation=!string.Equals(prior?.CurrentCommitId,baseState?.CurrentCommitId,StringComparison.Ordinal)&&!string.Equals(prior?.CurrentCommitId,commit.CommitId,StringComparison.Ordinal);
            if(remoteChangedDuringPreparation||!IsDescendantOrSame(commit.CommitId,prior?.CurrentCommitId,commits))
            {
                // The remote head vanished while uploading (state deleted or reset elsewhere): there is nothing to compare
                // against, so keep the sealed generation and retry instead of dereferencing a missing head.
                if(prior?.CurrentCommitId is null)throw new IOException("El estado remoto desapareció durante la subida; la generación local se conserva y se reintentará.");
                // The candidate package remains available for the normal conflict flow, but its
                // auxiliary manual-recovery staging must never be promoted after genealogy moved.
                // Best-effort cleanup is deliberately non-authoritative: a failed cleanup cannot
                // turn a safe conflict into a destructive failure.
                await PreserveSealedConflictAsync(saveSet,operation,sessionId,commit,prior!.CurrentCommitId!,ct);
                operation.Stage=CloudOperationStage.Blocked;operation.Error=ConflictMessage(commit.ParentCommitId,commit.CommitId,prior.CurrentCommitId);await PersistRemoteCheckpointAsync(operation,ct);transfers?.Fail(operation.OperationId,operation.Error);
                return Fail(CloudEngineState.Conflict,operation.Error,false,commit.CommitId,commit.PackageId);
            }
            await faults.HitAsync(CloudFaultPoint.BeforePublish, operation.OperationId, ct);
            await WatchRemoteAsync(operation.OperationId,"PublishRemoteState",token=>remote.WriteStateAsync(new RemoteCloudState
            {
                SchemaVersion = 2,
                Revision = prior?.Revision,
                GameId = gameId,
                SaveSetId = saveSet.Id,
                CurrentCommitId = commit.CommitId,
                CurrentPackageId = commit.PackageId,
                PreviousCommitId = prior?.CurrentCommitId,
                PreviousPackageId = prior?.CurrentPackageId,
                OperationId = operation.OperationId,
                Sequence = (prior?.Sequence ?? 0) + 1,
                HistoryAuditedThrough=prior?.HistoryAuditedThrough,
                HistoryAuditTarget=commit.CommitId,
                HistoryAuditState=HistoryAuditStage.Pending,
                UpdatedUtc = DateTimeOffset.UtcNow
            },token),ct);
            operation.TransactionStatePublished=true;
            await PersistRemoteCheckpointAsync(operation,ct);
            await faults.HitAsync(CloudFaultPoint.AfterPublish, operation.OperationId, ct);
            operation.Stage = CloudOperationStage.Published;
            await PersistRemoteCheckpointAsync(operation,ct);
            await faults.HitAsync(CloudFaultPoint.BeforeCleanup, operation.OperationId, ct);
            operation.Stage = CloudOperationStage.Completed;
            await PersistRemoteCheckpointAsync(operation,ct);
            saveSet=await MergePublishedGenerationAsync(saveSet.Id,operation,commit,prior?.CurrentPackageId,ct);
            await faults.HitAsync(CloudFaultPoint.AfterTerminalPersist,operation.OperationId,ct);
            await FinalizePublishedSessionAsync(saveSet,sessionId,commit,operation.OperationId);
            await AuditBestEffortAsync("CloudCommitPublished", saveSet, "Publish", "Completed", $"Commit verificado; files={snapshot.FileCount}; bytes={snapshot.TotalBytes}.");
            transfers?.Complete(operation.OperationId);
            return new(true, saveSet.State, saveSet.ManualRecoveryPending?"Partida protegida en la nube; copia auxiliar pendiente de verificación.":"Partida protegida y guardada en la nube.", true, commit.CommitId, commit.PackageId);
        }
        catch (Exception ex) when (!IsTerminal(operation.Stage)&&IsOffline(ex))
        {
            operation.Stage = CloudOperationStage.Interrupted;
            operation.Error = ex.Message;
            if(localSealCompleted&&!processRemote){await PersistRemoteCheckpointAsync(operation,CancellationToken.None);await FinishQueuedSessionAsync(sessionId,CloudEngineState.PackagePending,CancellationToken.None);await KeepQueuedSaveSetAsync(saveSet.Id,CancellationToken.None);}else if(localSealCompleted){saveSet=await RecordSealedRemoteFailureAsync(saveSet,operation,sessionId,CloudEngineState.InterruptedSession);}else{saveSet=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,CancellationToken.None)??saveSet;saveSet.State=CloudEngineState.InterruptedSession;saveSet.HasLocalChanges=true;await PersistAsync(saveSet,operation,CancellationToken.None);await MarkInterruptedAsync(saveSet,sessionId,CancellationToken.None);}
            transfers?.Fail(operation.OperationId,ex.Message,true);
            return new(true,CloudEngineState.OfflinePending,"Partida protegida en este PC; se sincronizará cuando vuelva Internet.",true,PackageId:operation.PackageId);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested&&!IsTerminal(operation.Stage))
        {
            // Closing for a safe application update must never turn an in-flight
            // cloud upload into a local save conflict. The immutable snapshot is
            // durable and will be resumed/reconciled on the next startup.
            operation.Stage = CloudOperationStage.Interrupted;
            operation.Error = "Sincronización aplazada al cerrar para actualizar.";
            if(localSealCompleted&&!processRemote){await PersistRemoteCheckpointAsync(operation,CancellationToken.None);await FinishQueuedSessionAsync(sessionId,CloudEngineState.PackagePending,CancellationToken.None);await KeepQueuedSaveSetAsync(saveSet.Id,CancellationToken.None);}else if(localSealCompleted){saveSet=await RecordSealedRemoteFailureAsync(saveSet,operation,sessionId,CloudEngineState.OfflinePending);}else{saveSet=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,CancellationToken.None)??saveSet;saveSet.State=CloudEngineState.OfflinePending;saveSet.HasLocalChanges=true;await PersistAsync(saveSet,operation,CancellationToken.None);await MarkInterruptedAsync(saveSet,sessionId,CancellationToken.None);}
            transfers?.Cancel(operation.OperationId);
            return new(true, CloudEngineState.OfflinePending, "La sincronización se reanudará al abrir SYNCORE.", true, PackageId: operation.PackageId);
        }
        catch (Exception ex)
        {
            if(!IsTerminal(operation.Stage)&&ex is GoogleDriveApiException{StatusCode:System.Net.HttpStatusCode.PreconditionFailed})
            {
                var conflict=await PreserveCasConflictAsync(saveSet,operation,sessionId);
                if(conflict is not null)return conflict;
            }
            if(IsTerminal(operation.Stage))
            {
                LogBestEffort(()=>logger?.LogWarning(ex,"Post-terminal work was interrupted; terminal state is retained. OperationId={OperationId}; Stage={Stage}",operation.OperationId,operation.Stage));
                transfers?.Complete(operation.OperationId);
                return new(true,saveSet.State,operation.Stage==CloudOperationStage.Superseded?"El paquete anterior quedó preservado y será sustituido de forma segura.":"La partida ya estaba publicada y verificada; queda pendiente únicamente mantenimiento auxiliar.",true,operation.CommitId,operation.PackageId);
            }
            operation.Stage = CloudOperationStage.Interrupted;
            operation.Error = ex.Message;
            if(localSealCompleted&&!processRemote)
            {
                await PersistRemoteCheckpointAsync(operation,CancellationToken.None);await FinishQueuedSessionAsync(sessionId,CloudEngineState.PackagePending,CancellationToken.None);await KeepQueuedSaveSetAsync(saveSet.Id,CancellationToken.None);transfers?.Fail(operation.OperationId,ex.Message,true);
                return new(true,CloudEngineState.PackagePending,"Partida protegida localmente; la sincronización remota se reintentará.",true,operation.CommitId,operation.PackageId);
            }
            if(localSealCompleted)saveSet=await RecordSealedRemoteFailureAsync(saveSet,operation,sessionId,CloudEngineState.NeedsAttention);
            else{saveSet=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,CancellationToken.None)??saveSet;saveSet.State=CloudEngineState.NeedsAttention;saveSet.HasLocalChanges=true;await PersistAsync(saveSet,operation,CancellationToken.None);await MarkInterruptedAsync(saveSet,sessionId,CancellationToken.None);}
            transfers?.Fail(operation.OperationId,ex.Message,saveSet.State is CloudEngineState.Playing or CloudEngineState.PackagePending);
            return saveSet.State is CloudEngineState.Playing or CloudEngineState.PackagePending?new(true,saveSet.State,"Partida protegida localmente; la sincronización remota se reintentará.",true,operation.CommitId,operation.PackageId):Fail(saveSet.State,"La partida local está protegida, pero la nube necesita revisión: "+ex.Message);
        }
        finally
        {
            if(!localSealCompleted)CompleteLocalCritical(gameId,localCritical,false);
        }
    }

    private void CompleteLocalCritical(Guid gameId,TaskCompletionSource<bool> completion,bool success)
    {
        localCriticalPhases.TryRemove(new KeyValuePair<Guid,TaskCompletionSource<bool>>(gameId,completion));
        completion.TrySetResult(success);
    }

    public async Task<IReadOnlyList<CloudEngineResult>> ProcessRemoteQueueAsync(CancellationToken ct=default)
    {
        using var power=LinkPowerCycle(ct);ct=power.Token;ct.ThrowIfCancellationRequested();
        var results=new List<CloudEngineResult>();if(!await IsRemoteAuthorizedAsync(ct))return results;
        await ReconcileCompletedSessionFinalizationsAsync(ct);
        var operations=(await repository.GetIncompleteOperationsAsync(ct)).Where(value=>value.PackageId is not null).GroupBy(value=>value.GameId);
        foreach(var game in operations)
        {
            var operation=game.OrderBy(value=>value.GenerationSequence==0?long.MaxValue:value.GenerationSequence).ThenBy(value=>value.LocalSealCompletedUtc??value.UpdatedUtc).First();
            try
            {
                if(games is not null&&(await games.GetAsync(operation.GameId,ct))?.RemoteContentDeletedUtc is not null)
                {
                    if(transfers?.Current.Operations.Any(value=>value.OperationId==operation.OperationId)==true)transfers.Clear(operation.OperationId);
                    continue;
                }
                if(localCriticalPhases.ContainsKey(operation.GameId))continue;
                if(operation.PredecessorOperationId is Guid predecessorId)
                {
                    var predecessor=await repository.GetOperationAsync(predecessorId,ct);if(predecessor is null||predecessor.Stage!=CloudOperationStage.Completed)continue;
                }
                var saveSet=await repository.GetSaveSetAsync(operation.GameId,paths.CurrentDeviceId,ct);
                if(saveSet is null||saveSet.PathMigrationOperationId.HasValue||journals.HasLocalApplyJournal(saveSet.Id))continue;
                if(saveSet.Id!=operation.SaveSetId)throw new InvalidDataException("La operación pendiente no pertenece a esta partida.");
                var session=operation.SessionId.HasValue?await repository.GetSessionAsync(operation.SessionId.Value,ct):await repository.GetSessionByOperationAsync(operation.OperationId,ct);
                if(session is null&&operation.SessionId is Guid sessionId)
                {
                    session=await journals.ReadSessionAsync(sessionId,ct);
                    if(session is not null)
                    {
                        ValidateQueueSession(session,saveSet,operation);
                        await repository.UpsertSessionAsync(session,ct);
                    }
                }
                if(session is null)throw new InvalidDataException("Faltan el registro y el diario verificable de la sesión; el paquete se conserva.");
                ValidateQueueSession(session,saveSet,operation);
                if(!operation.LocalSealCompletedUtc.HasValue)
                {
                    // A legacy operation is normalised only after the local writer releases
                    // its lock. A short wait prevents one large save blocking other games.
                    using var waiting=CancellationTokenSource.CreateLinkedTokenSource(ct);waiting.CancelAfter(TimeSpan.FromMilliseconds(50));
                    CloudLock? localGate;
                    try{localGate=await AcquireAsync(saveSet.Id,waiting.Token);}
                    catch(OperationCanceledException)when(!ct.IsCancellationRequested){continue;}
                    await using(localGate)
                    {
                        operation=await repository.GetOperationAsync(operation.OperationId,ct)??operation;
                        if(IsTerminal(operation.Stage))continue;
                        if(!operation.LocalSealCompletedUtc.HasValue)
                        {
                            operation.LocalSealCompletedUtc=operation.UpdatedUtc;operation.SessionId=session.SessionId;
                            operation.GenerationSequence=operation.GenerationSequence==0?1:operation.GenerationSequence;
                            operation.SnapshotPath??=Path.Combine(paths.CloudGamesDirectory,operation.GameId.ToString("N"),"Snapshots","PostSession",operation.OperationId.ToString("N"));
                            await PersistRemoteCheckpointAsync(operation,ct);
                        }
                    }
                }
                if(!operation.BackgroundGeneration&&saveSet.State==CloudEngineState.Playing)continue;
                var retryKey="queue:"+operation.OperationId;var retryRevision=await RepairRetryRevisionAsync(operation.PackageId!,ct);
                if(!await repairRetries.CanAttemptAsync(retryKey,retryRevision,ct)&&!await RevalidateLegacyQueueRetryAsync(saveSet,operation,retryKey,retryRevision,ct))continue;
                results.Add(await ResumeDurablePackageAsync(saveSet,session,operation,ct));
            }
            catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
            catch(Exception error)when(error is not OperationCanceledException)
            {
                transfers?.Fail(operation.OperationId,error.Message,true);
                results.Add(Fail(CloudEngineState.PackagePending,"La generación se conserva y se reintentará sin bloquear otros juegos: "+error.Message,false,operation.CommitId,operation.PackageId));
            }
        }
        return results;
    }

    private void ValidateQueueSession(CloudSessionJournal session,GameSaveSet set,CloudSyncOperation operation)
    {
        if(session.GameId!=set.GameId||session.SaveSetId!=set.Id||session.DeviceId!=paths.CurrentDeviceId||operation.SessionId.HasValue&&session.SessionId!=operation.SessionId)
            throw new InvalidDataException("La sesión pendiente pertenece a otra partida o dispositivo.");
    }

    private async Task<bool> RevalidateLegacyQueueRetryAsync(GameSaveSet saveSet,CloudSyncOperation operation,string key,string revision,CancellationToken ct)
    {
        if(!await repairRetries.CanRevalidateLegacyAsync(key,revision,ct))return false;
        try
        {
            // Legacy entries recorded only a message. Revalidate without changing Drive;
            // the normal durable/CAS path still handles publication or divergence.
            var local=Path.Combine(paths.CloudPackageDirectory,operation.OperationId.ToString("N")+".gshpack");
            var verified=await packages.ValidateAsync(local,saveSet.GameId,saveSet.Id,ct);
            if(verified.Manifest.OperationId!=operation.OperationId||verified.Manifest.PackageId!=operation.PackageId)throw new InvalidDataException("El paquete pendiente no coincide con su journal.");
            var state=await remote.ReadStateAsync(saveSet.GameId,ct);
            if(state is null){if(operation.BaseCommitId is not null||(await remote.ListCommitsAsync(saveSet.GameId,ct)).Count>0)throw new InvalidDataException("Falta el estado remoto de una partida existente; se conserva sin sustituirlo.");}
            else if(state.GameId!=saveSet.GameId||state.SaveSetId!=saveSet.Id)throw new InvalidDataException("El estado remoto no pertenece a esta partida.");
            await repairRetries.ResetAsync(key);await AuditBestEffortAsync("LegacyQueueRevalidated",saveSet,"Retry","Verified","Paquete durable y estado remoto comprobados antes de reanudar la cola anterior.");return true;
        }
        catch(Exception ex)when(ex is not OperationCanceledException)
        {
            await repairRetries.FailedAsync(key,revision,ex,ct);return false;
        }
    }

    internal async Task ReconcileRemoteDeletionsAsync(IRemoteLibraryService library,CancellationToken ct)
    {
        if(!await IsRemoteAuthorizedAsync(ct))return;
        var changed=await library.ApplyRemoteDeletionsAsync(ct);
        if(changed.Count>0)LogBestEffort(()=>RecoveryStateChanged?.Invoke(changed));
    }

    public async Task<IReadOnlyList<HistoryAuditRunResult>> ProcessDeferredHistoryAuditsAsync(CancellationToken ct=default)
    {
        using var background=transfers?.EnterBackgroundWork();
        using var power=LinkPowerCycle(ct);ct=power.Token;var results=new List<HistoryAuditRunResult>();if(!await IsRemoteAuthorizedAsync(ct))return results;
        async Task<bool> SkipDeletedHistoryAsync(Guid gameId,CancellationToken token)
        {
            if(games is null||(await games.GetAsync(gameId,token))?.RemoteContentDeletedUtc is null)return false;
            // A confirmed remote deletion retains local history, but no longer has
            // a remote HEAD to audit. Remove only this obsolete in-memory notice.
            var operation=TransferOperationId(gameId,"history-audit");
            if(transfers?.Current.Operations.Any(value=>value.OperationId==operation)==true)transfers.Clear(operation);
            return true;
        }
        if(autoRepair is not null)await autoRepair.ResumePendingAsync(ct);
        foreach(var candidate in (await repository.GetSaveSetsAsync(ct)).Where(value=>value.DeviceId==paths.CurrentDeviceId&&value.ResilientActivationVerified&&!string.IsNullOrWhiteSpace(value.CurrentCommitId)))
        {
            if(!await IsRemoteAuthorizedAsync(ct))break;
            await using var remoteGate=await AcquireRemoteAsync(candidate.Id,ct);
            if(remoteGate is null)continue;
            var set=await repository.GetSaveSetAsync(candidate.GameId,paths.CurrentDeviceId,ct);
            if(set is null||!set.ResilientActivationVerified||string.IsNullOrWhiteSpace(set.CurrentCommitId))continue;
            if(await SkipDeletedHistoryAsync(set.GameId,ct))continue;
            // Revalidate legacy terminal CAS failures once under the bounded recovery contract (v3: missing historical packages are rebuilt from the verified local copy).
            var gameId=set.GameId;var key="history:"+gameId;var baseRevision="history-cas-v3:"+await RepairRetryRevisionAsync(set.CurrentCommitId!,ct);
            var verifiedRepair=autoRepair?.VerifiedRepairRevision(gameId);var previousRetry=await repairRetries.ReadAsync(key,ct);
            var revision=verifiedRepair is null?baseRevision:baseRevision+"|verified-repair:"+verifiedRepair;
            if(verifiedRepair is null&&previousRetry?.Revision.StartsWith(baseRevision+"|verified-repair:",StringComparison.Ordinal)==true)revision=previousRetry.Revision;
            var verifiedProgress=verifiedRepair is not null&&previousRetry is not null&&previousRetry.Revision!=revision;
            async Task<string> FailureRevisionAsync()
            {
                var proof=autoRepair is null?null:await autoRepair.RefreshVerifiedRepairRevisionAsync(gameId,CancellationToken.None);
                return proof is null?revision:baseRevision+"|verified-repair:"+proof;
            }
            if(!await repairRetries.CanAttemptAsync(key,revision,ct)){if(!await SkipDeletedHistoryAsync(gameId,ct))await ReportRepairPendingAsync(set,"history-audit","Historial de partidas",(await repairRetries.ReadAsync(key,ct))!,ct);continue;}
            try
            {
                Exception? failure=null;
                var repairHead=set.RemoteRepairPending?await WatchRemoteAsync(TransferOperationId(gameId,"history-audit"),"ReadRemoteRepairHead",token=>remote.ReadStateAsync(gameId,token),ct):null;
                var result=await WatchRemoteAsync(TransferOperationId(gameId,"history-audit"),"HistoryAudit",token=>historyAudit.RunAsync(gameId,token,force:set.RemoteRepairPending||verifiedProgress,failureObserver:ex=>failure=ex),ct);
                if(await SkipDeletedHistoryAsync(gameId,ct))continue;
                if(result.State==HistoryAuditStage.Completed&&string.IsNullOrWhiteSpace(result.AuditedThrough))throw new InvalidDataException("No se puede confirmar el historial sin una revisión remota verificada; se conservan los originales.");
                results.Add(result);
                if(result.State==HistoryAuditStage.Completed)
                {
                    if(set.RemoteRepairPending)
                    {
                        var verified=await WatchRemoteAsync(TransferOperationId(gameId,"history-audit"),"ConfirmRemoteRepairHead",token=>remote.ReadStateAsync(gameId,token),ct);
                        if(repairHead is not null&&verified is not null&&verified.GameId==gameId&&verified.SaveSetId==set.Id&&verified.GameId==repairHead.GameId&&verified.SaveSetId==repairHead.SaveSetId&&verified.CurrentCommitId==repairHead.CurrentCommitId&&verified.CurrentPackageId==repairHead.CurrentPackageId&&verified.PreviousCommitId==repairHead.PreviousCommitId&&verified.PreviousPackageId==repairHead.PreviousPackageId&&verified.HistoryAuditState==HistoryAuditStage.Completed&&verified.HistoryAuditTarget==result.AuditedThrough&&verified.CurrentCommitId==result.AuditedThrough&&verified.HistoryAuditedThrough==result.AuditedThrough
                            &&await repository.TryUpdateSaveSetAuxiliaryAsync(gameId,set.DeviceId,set.Revision,new(RemoteRepairPending:false,RemoteRepairMessage:null,ManualRecoveryPending:set.LocalRoutePending?null:true,ManualRecoveryMessage:set.LocalRoutePending?null:"La copia auxiliar está pendiente de verificación."),ct))
                        {
                            manualRecoveryBackfillAttempts.TryRemove(gameId,out _);
                            LogBestEffort(()=>RecoveryStateChanged?.Invoke([gameId]));
                        }
                    }
                    await repairRetries.ResetAsync(key);transfers?.Complete(TransferOperationId(gameId,"history-audit"));
                }
                else if(result.Error is not null&&!await SkipDeletedHistoryAsync(gameId,ct))await ReportRepairPendingAsync(set,"history-audit","Historial de partidas",await repairRetries.FailedAsync(key,await FailureRevisionAsync(),failure??new IOException(result.Error),ct),ct);
            }
            catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
            catch(Exception ex){if(await SkipDeletedHistoryAsync(gameId,CancellationToken.None))continue;await ReportRepairPendingAsync(set,"history-audit","Historial de partidas",await repairRetries.FailedAsync(key,await FailureRevisionAsync(),ex,CancellationToken.None),CancellationToken.None);results.Add(new(gameId,HistoryAuditStage.Pending,null,false,ex.Message));}
        }
        return results;
    }

    public Task<bool> CanRunGcAsync(Guid gameId,CancellationToken ct=default)=>historyAudit.CanRunGcAsync(gameId,ct);

    public async Task<IReadOnlyList<RetentionGcResult>> ProcessRetentionGcAsync(CancellationToken ct=default)
    {
        using var power=LinkPowerCycle(ct);ct=power.Token;var results=new List<RetentionGcResult>();
        if(remote is not IRetentionGcStore||!await IsRemoteAuthorizedAsync(ct))return results;
        foreach(var gameId in (await repository.GetSaveSetsAsync(ct)).Where(value=>value.DeviceId==paths.CurrentDeviceId&&value.State!=CloudEngineState.Playing&&!value.HasLocalChanges&&!value.RemoteRepairPending&&!value.ManualRecoveryPending&&value.ResilientActivationVerified&&!string.IsNullOrWhiteSpace(value.CurrentCommitId)).Select(value=>value.GameId).Distinct())
        {
            var before=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct);
            if(before is null)continue;
            await using var remoteGate=await AcquireRemoteAsync(before.Id,ct);
            if(remoteGate is null)continue;
            var current=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct);
            if(current is null||current.State==CloudEngineState.Playing||current.HasLocalChanges||current.RemoteRepairPending||current.ManualRecoveryPending||!current.ResilientActivationVerified||string.IsNullOrWhiteSpace(current.CurrentCommitId))continue;
            try{if((await repository.GetOperationsForGameAsync(gameId,ct)).Any(value=>!IsTerminal(value.Stage)))continue;results.Add(await retentionGc.RunAsync(gameId,ct));}
            catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
            catch(Exception ex){results.Add(new(gameId,0,1,ex.Message));}
        }
        return results;
    }

    public async Task<IReadOnlyList<CloudEngineResult>> RecoverAsync(CancellationToken ct = default)
    {
        using var power=LinkPowerCycle(ct);ct=power.Token;ct.ThrowIfCancellationRequested();
        var results = new List<CloudEngineResult>();
        var changedGames=new HashSet<Guid>();
        if(autoRepair is not null)await autoRepair.ResumePendingAsync(ct);
        await ReconcileDurableStateAsync(null,ct);
        foreach(var item in await RecoverInterruptedDownloadsAsync(ct)){results.Add(item.Result);changedGames.Add(item.GameId);}
        foreach(var conflicted in (await repository.GetSaveSetsAsync(ct)).Where(value=>value.DeviceId==paths.CurrentDeviceId&&value.State==CloudEngineState.Conflict))
        {
            await using var gate=await AcquireAsync(conflicted.Id,ct);if(gate is null)continue;
            try
            {
                if(await TryReconcileCompletedPathMigrationAsync(conflicted,ct)){results.Add(new(true,CloudEngineState.Synced,"Migración de ruta anterior reconciliada sin alterar partidas.",true,conflicted.CurrentCommitId,conflicted.CurrentPackageId));changedGames.Add(conflicted.GameId);}
            }
            catch(Exception ex) when(IsOffline(ex)) { await AuditAsync("PathMigrationReconciliationDeferred",conflicted,"Recover","Deferred",ex.Message,CancellationToken.None); }
            catch(Exception ex){results.Add(Fail(CloudEngineState.NeedsAttention,"La recuperación de una migración quedó pendiente: "+ex.Message));await AuditAsync("PathMigrationReconciliationDeferred",conflicted,"Recover","Deferred",ex.Message,CancellationToken.None);}
        }
        foreach (var session in await repository.GetInterruptedSessionsAsync(ct))
        {
            try
            {
                if(session.DeviceId!=paths.CurrentDeviceId||SessionProcessMayStillBeRunning(session))continue;
                var saveSet = await repository.GetSaveSetAsync(session.GameId, session.DeviceId, ct);
                if (saveSet is null || saveSet.Sources.Count != 1)
                {
                    results.Add(Fail(CloudEngineState.NeedsAttention, "Sesión interrumpida sin fuente inequívoca."));
                    continue;
                }
                if(saveSet.ActiveSessionId.HasValue&&saveSet.ActiveSessionId!=session.SessionId)continue;
                if(journals.HasLocalApplyJournal(saveSet.Id))continue;
                var durableSession=await journals.ReadSessionAsync(session.SessionId,ct);
                if(durableSession is not null)
                {
                    if(durableSession.GameId!=session.GameId||durableSession.SaveSetId!=session.SaveSetId||durableSession.DeviceId!=session.DeviceId)throw new InvalidDataException("El journal de sesión no coincide con su partida y dispositivo.");
                    if(SessionProcessMayStillBeRunning(durableSession))continue;
                }
                saveSet.State = CloudEngineState.InterruptedSession;
                saveSet.ActiveSessionId = session.SessionId;
                await repository.UpsertSaveSetAsync(saveSet, ct);
                var operation=session.OperationId.HasValue?await ResolveDurableOperationAsync(session.OperationId.Value,ct):null;
                var abandoned=operation is not null?[operation]:(await repository.GetIncompleteOperationsAsync(ct)).Where(value=>value.SaveSetId==saveSet.Id&&value.PackageId is null).ToArray();
                foreach(var intent in abandoned.Where(value=>value.PackageId is null))
                {
                    intent.Stage=CloudOperationStage.Superseded;intent.Error="La intención interrumpida no alcanzó a crear un paquete inmutable y fue sustituida por una operación nueva.";await PersistAsync(saveSet,intent,ct);
                }
                var recovered=operation?.Stage==CloudOperationStage.Superseded
                    ?new CloudEngineResult(true,CloudEngineState.PackagePending,"La operación anterior ya fue sustituida; se preparará un paquete nuevo desde la copia local intacta.",true,saveSet.CurrentCommitId,operation.PackageId)
                    :operation?.PackageId is not null
                    ?await ResumeDurablePackageAsync(saveSet,session,operation,ct)
                    :await CompleteSessionAsync(session.GameId,session.SessionId,ct);
                if(recovered.Success&&recovered.State==CloudEngineState.PackagePending&&operation is not null&&(await repository.GetOperationAsync(operation.OperationId,ct))?.Stage==CloudOperationStage.Superseded)recovered=await CompleteSessionAsync(session.GameId,session.SessionId,ct);
                results.Add(recovered);
                changedGames.Add(session.GameId);
            }
            catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
            catch(Exception ex){results.Add(Fail(CloudEngineState.NeedsAttention,"La recuperación de una sesión quedó pendiente: "+ex.Message));}
        }
        foreach(var queued in await ProcessRemoteQueueAsync(ct)){results.Add(queued);}
        if(changedGames.Count>0)RecoveryStateChanged?.Invoke(changedGames.ToArray());
        return results;
    }

    private static bool SessionProcessMayStillBeRunning(CloudSessionJournal session)
    {
        if(session.MainProcessId is not >0)return false;
        System.Diagnostics.Process process;
        try{process=System.Diagnostics.Process.GetProcessById(session.MainProcessId.Value);}
        catch(ArgumentException){return false;}
        catch(Exception error)when(error is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException or System.Security.SecurityException){return true;}
        using(process)
        {
            try
            {
                if(process.HasExited)return false;
                if(session.ProcessStartUtc is {} started&&Math.Abs((new DateTimeOffset(process.StartTime)-started).TotalSeconds)>=2)return false;
                if(!string.IsNullOrWhiteSpace(session.MainProcessPath))
                {
                    var actual=process.MainModule?.FileName;
                    if(actual is not null&&!Path.GetFullPath(actual).Equals(Path.GetFullPath(session.MainProcessPath),StringComparison.OrdinalIgnoreCase))return false;
                }
                // A live PID with incomplete or inaccessible identity is not proof that
                // its game ended. Defer sealing rather than snapshot an active writer.
                return !process.HasExited;
            }
            catch(Exception error)when(error is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException){return true;}
        }
    }

    private async Task EnqueueCurrentPackageRepairAsync(GameSaveSet saveSet,RemoteCommit commit,Exception error,CancellationToken ct,bool missing=false)
    {
        if(autoRepair is null||remote is not ICloudPackageRepairStore repairStore)return;var observed=await repairStore.InspectPackageAsync(saveSet.GameId,commit.PackageId,ct);if(observed is null&&!missing)return;var local=await repository.GetPackageAsync(commit.PackageId,ct);var identity=new AutoRepairIdentity(saveSet.GameId,saveSet.Id,commit.CommitId,commit.ParentCommitId);var sources=local is {Verified:true}&&File.Exists(local.LocalPath)&&local.PackageHash==commit.PackageHash?[new AutoRepairSource(local.PackageId,identity,local.PackageHash,true,true,local.LocalPath)]:Array.Empty<AutoRepairSource>();var key=$"{saveSet.GameId:N}|{saveSet.Id:N}|{commit.CommitId}|{commit.PackageId}|Current";var repairId=new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0,16));CloudPackageRepairTarget? target=observed is null?null:new(saveSet.GameId,saveSet.Id,commit.PackageId,commit.CommitId,commit.ParentCommitId,commit.PackageHash,local?.Size??observed.Size,observed.FileId,observed.ETag,observed.Sha256);await autoRepair.EnqueueAsync(new(repairId,missing?AutoRepairTargetKind.Missing:AutoRepairTargetKind.Current,identity,sources,PackageTarget:target),ct);await AuditAsync("CurrentCorruptionAutoRepairQueued",saveSet,"Preflight","RetryPending",error.Message,ct);
    }

    public async Task<IReadOnlyList<CloudEngineResult>> RecoverPendingDownloadsAsync(CancellationToken ct=default)
    {
        using var power=LinkPowerCycle(ct);ct=power.Token;
        var recovered=await RecoverInterruptedDownloadsAsync(ct,true);
        if(recovered.Count>0)RecoveryStateChanged?.Invoke(recovered.Select(value=>value.GameId).Distinct().ToArray());
        return recovered.Select(value=>value.Result).ToArray();
    }

    private static bool IsPendingDownload(CloudEngineState state)=>state is CloudEngineState.PreflightChecking or CloudEngineState.DownloadPending or CloudEngineState.Downloading or CloudEngineState.ApplyingDownload or CloudEngineState.ReadyToPlay;

    private async Task<IReadOnlyList<(Guid GameId,CloudEngineResult Result)>> RecoverInterruptedDownloadsAsync(CancellationToken ct,bool pendingOnly=false)
    {
        var results=new List<(Guid,CloudEngineResult)>();var recovery=await journals.ReadLocalApplyRecoveryAsync(ct);var journalsBySet=recovery.Journals.ToDictionary(value=>value.SaveSetId);
        foreach(var error in recovery.Errors)
        {
            var saveSet=(await repository.GetSaveSetsAsync(ct)).FirstOrDefault(value=>value.Id==error.Key&&value.DeviceId==paths.CurrentDeviceId);if(saveSet is null)continue;
            await using var gate=await AcquireAsync(saveSet.Id,ct);if(gate is null)continue;
            saveSet=await repository.GetSaveSetAsync(saveSet.GameId,paths.CurrentDeviceId,ct)??saveSet;
            if(await HasLiveApplySessionAsync(saveSet,ct))continue;
            if(pendingOnly&&!IsPendingDownload(saveSet.State))continue;
            saveSet.State=CloudEngineState.RecoveryRequired;await repository.UpsertSaveSetAsync(saveSet,ct);results.Add((saveSet.GameId,Fail(saveSet.State,error.Value)));
        }
        foreach(var journal in journalsBySet.Values)
        {
            var saveSet=(await repository.GetSaveSetsAsync(ct)).FirstOrDefault(value=>value.Id==journal.SaveSetId&&value.DeviceId==paths.CurrentDeviceId);if(saveSet is null)continue;
            await using var gate=await AcquireAsync(saveSet.Id,ct);if(gate is null)continue;
            saveSet=await repository.GetSaveSetAsync(saveSet.GameId,paths.CurrentDeviceId,ct)??saveSet;
            try
            {
                var latest=(await journals.ReadLocalApplyRecoveryAsync(ct)).Journals.SingleOrDefault(value=>value.SaveSetId==saveSet.Id);
                if(latest is null)continue;
                if(await ClearCommittedApplyJournalAsync(saveSet,latest,ct))
                {
                    results.Add((saveSet.GameId,new(true,saveSet.State,"La promoción ya estaba confirmada; se retiró su diario sin alterar la partida actual.",true,saveSet.CurrentCommitId,saveSet.CurrentPackageId)));continue;
                }
                if(await HasLiveApplySessionAsync(saveSet,ct)||pendingOnly&&!IsPendingDownload(saveSet.State))continue;
                if(latest.GameId!=saveSet.GameId||latest.DeviceId!=paths.CurrentDeviceId)throw new InvalidDataException("El journal de promoción pertenece a otra partida o dispositivo.");results.Add((saveSet.GameId,await RecoverLocalApplyAsync(saveSet,latest,ct)));
            }
            catch(Exception ex)when(IsOffline(ex)||ex is IOException){saveSet.State=CloudEngineState.DownloadPending;await repository.UpsertSaveSetAsync(saveSet,CancellationToken.None);results.Add((saveSet.GameId,Fail(saveSet.State,"La promoción local se reintentará automáticamente: "+ex.Message,false,saveSet.CurrentCommitId,saveSet.CurrentPackageId)));}
            catch(Exception ex) when(ex is not OperationCanceledException){saveSet.State=CloudEngineState.RecoveryRequired;await repository.UpsertSaveSetAsync(saveSet,CancellationToken.None);results.Add((saveSet.GameId,Fail(saveSet.State,"La promoción local requiere revisión: "+ex.Message,false,saveSet.CurrentCommitId,saveSet.CurrentPackageId)));}
        }
        var pending=(await repository.GetSaveSetsAsync(ct)).Where(value=>value.DeviceId==paths.CurrentDeviceId&&!journalsBySet.ContainsKey(value.Id)&&!recovery.Errors.ContainsKey(value.Id)&&IsPendingDownload(value.State)).ToArray();
        foreach(var candidate in pending)
        {
            var saveSet=candidate;
            await using var gate=await AcquireAsync(saveSet.Id,ct);if(gate is null)continue;
            saveSet=await repository.GetSaveSetAsync(saveSet.GameId,paths.CurrentDeviceId,ct)??saveSet;
            if(!IsPendingDownload(saveSet.State)||journals.HasLocalApplyJournal(saveSet.Id))continue;
            if(saveSet.State==CloudEngineState.PreflightChecking&&(saveSet.ActiveSessionId.HasValue||(await repository.GetInterruptedSessionsAsync(ct)).Any(value=>value.SaveSetId==saveSet.Id)))continue;
            try
            {
                if(saveSet.State==CloudEngineState.ReadyToPlay){saveSet.State=CloudEngineState.Synced;await repository.UpsertSaveSetAsync(saveSet,ct);results.Add((saveSet.GameId,new(true,saveSet.State,"Promoción local ya verificada; estado normalizado.",true,saveSet.CurrentCommitId,saveSet.CurrentPackageId)));continue;}
                var commits=await remote.ListCommitsAsync(saveSet.GameId,ct);var remoteState=await remote.ReadStateAsync(saveSet.GameId,ct);var current=GetAuthoritativeCurrent(commits,remoteState);
                if(current is null&&(remoteState is not null||commits.Count>0))throw new InvalidDataException("El Current remoto no tiene una referencia íntegra; se conserva la copia local sin sustituirla.");
                if(current is null){saveSet.State=CloudEngineState.Synced;await repository.UpsertSaveSetAsync(saveSet,ct);results.Add((saveSet.GameId,new(true,saveSet.State,"Descarga interrumpida descartada; la copia local anterior sigue intacta.",true,saveSet.CurrentCommitId,saveSet.CurrentPackageId)));continue;}
                string? expectedLocalHash=null;
                if(!string.IsNullOrWhiteSpace(saveSet.CurrentCommitId))
                {
                    var baseline=commits.SingleOrDefault(value=>value.CommitId==saveSet.CurrentCommitId)??throw new InvalidDataException("No puede verificarse la base de la descarga interrumpida.");
                    var protectedBase=await ProtectCommitAsync(saveSet,baseline,ct);expectedLocalHash=await snapshots.CalculateContentHashAsync(saveSet.Sources.Single().ActivePath,ct);
                    if(expectedLocalHash!=protectedBase.ContentHash&&expectedLocalHash!=(await ProtectCommitAsync(saveSet,current,ct)).ContentHash)
                    {
                        await protectedHistory.PreserveCurrentAsync(saveSet,paths.CurrentDeviceId,saveSet.Sources.Single().ActivePath,snapshots,ct);
                        throw new InvalidDataException("La partida local cambió desde la descarga interrumpida; se conservan las variantes sin sustituirla.");
                    }
                }
                saveSet.State=CloudEngineState.Synced;await repository.UpsertSaveSetAsync(saveSet,ct);await ApplyRemoteAsync(saveSet,current,ct,expectedLocalHash);saveSet.State=CloudEngineState.Synced;await repository.UpsertSaveSetAsync(saveSet,ct);results.Add((saveSet.GameId,new(true,saveSet.State,"Descarga interrumpida reconstruida y verificada.",true,saveSet.CurrentCommitId,saveSet.CurrentPackageId)));
            }
            catch(Exception ex) when(IsOffline(ex)||ex is IOException){saveSet.State=CloudEngineState.DownloadPending;await repository.UpsertSaveSetAsync(saveSet,CancellationToken.None);results.Add((saveSet.GameId,Fail(saveSet.State,"La descarga se reintentará automáticamente al recuperar el acceso: "+ex.Message,false,saveSet.CurrentCommitId,saveSet.CurrentPackageId)));}
            catch(Exception ex) when(ex is not OperationCanceledException){saveSet.State=CloudEngineState.RecoveryRequired;await repository.UpsertSaveSetAsync(saveSet,CancellationToken.None);results.Add((saveSet.GameId,Fail(saveSet.State,"La descarga interrumpida requiere revisión: "+ex.Message,false,saveSet.CurrentCommitId,saveSet.CurrentPackageId)));}
        }
        return results;
    }

    private async Task<bool> HasLiveApplySessionAsync(GameSaveSet set,CancellationToken ct)
    {
        if(set.State!=CloudEngineState.Playing&&!set.ActiveSessionId.HasValue)return false;
        if(set.ActiveSessionId is not Guid id)return true;
        try
        {
            var session=await repository.GetSessionAsync(id,ct);
            var durable=await journals.ReadSessionAsync(id,ct);
            if(session is null&&durable is null)return true;
            return session is not null&&(session.MainProcessId is not >0||SessionProcessMayStillBeRunning(session))
                ||durable is not null&&(durable.MainProcessId is not >0||SessionProcessMayStillBeRunning(durable));
        }
        catch(Exception error)when(error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException){return true;}
    }

    private async Task<bool> HasActiveDecisionSessionAsync(GameSaveSet set,CancellationToken ct,bool allowInterruptedRecovery=false,bool allowTerminalWithoutEnd=false)
    {
        if(set.State==CloudEngineState.Playing)return true;
        if(set.ActiveSessionId is not Guid id)return false;
        try
        {
            var persisted=await repository.GetSessionAsync(id,ct);var durable=await journals.ReadSessionAsync(id,ct);
            if(persisted is null&&durable is null)return true;
            return new[]{persisted,durable}.Any(session=>session is not null
                &&(session.SessionId!=id||session.GameId!=set.GameId||session.SaveSetId!=set.Id||session.DeviceId!=paths.CurrentDeviceId
                   ||SessionProcessMayStillBeRunning(session)
                   ||(!IsTerminalSession(session.State)||!session.EndedUtc.HasValue&&!allowTerminalWithoutEnd)
                     &&!(allowInterruptedRecovery&&session.EndedUtc.HasValue&&(session.State is CloudEngineState.Playing or CloudEngineState.InterruptedSession))));
        }
        catch(Exception error)when(error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException){return true;}
    }

    private async Task<bool> ClearCommittedApplyJournalAsync(GameSaveSet set,LocalApplyJournal journal,CancellationToken ct)
    {
        if(journal.Stage!=LocalApplyStage.MetadataCommitted||set.State is CloudEngineState.RecoveryRequired or CloudEngineState.Conflict||journal.GameId!=set.GameId||journal.DeviceId!=paths.CurrentDeviceId||set.Sources.Count!=1
           ||set.CurrentCommitId!=journal.CommitId||set.BaseCommitId!=journal.CommitId||set.CurrentPackageId!=journal.PackageId||!set.HasValidLocalCopy
           ||!Directory.Exists(set.Sources[0].ActivePath)||!Path.GetFullPath(journal.ActivePath).Equals(Path.GetFullPath(set.Sources[0].ActivePath),StringComparison.OrdinalIgnoreCase))return false;
        var package=await repository.GetPackageAsync(journal.PackageId,ct);
        if(package is not{Verified:true}||package.GameId!=set.GameId||package.SaveSetId!=set.Id||!File.Exists(package.LocalPath))return false;
        var commit=await repository.GetCommitAsync(journal.CommitId,ct);
        try
        {
            var validation=await packages.ValidateAsync(package.LocalPath,set.GameId,set.Id,ct);
            if(validation.Manifest.PackageId!=journal.PackageId||validation.Manifest.CommitId!=(commit?.ContentCommitId??journal.CommitId)
                ||!validation.PackageHash.Equals(package.PackageHash,StringComparison.OrdinalIgnoreCase)||!validation.Manifest.ManifestHash.Equals(package.ManifestHash,StringComparison.OrdinalIgnoreCase))return false;
            if(!set.ActiveSessionId.HasValue&&!set.HasLocalChanges&&await snapshots.CalculateContentHashAsync(set.Sources[0].ActivePath,ct)!=ManifestContentHash(validation.Manifest))return false;
        }
        catch(Exception error)when(IsHistoryDamage(error)){return false;}
        // The database and independent package already prove the old promotion.
        // Remove only its journal: a newer session may now be changing active bytes.
        if(!set.ActiveSessionId.HasValue&&!set.HasLocalChanges&&IsPendingDownload(set.State)){set.State=CloudEngineState.Synced;await repository.UpsertSaveSetAsync(set,ct);}
        await journals.DeleteLocalApplyAsync(set.Id,ct);return true;
    }

    private async Task<CloudEngineResult> RecoverLocalApplyAsync(GameSaveSet saveSet,LocalApplyJournal journal,CancellationToken ct)
    {
        ValidateStorageIdentifier(journal.CommitId);ValidateStorageIdentifier(journal.PackageId);
        var source=saveSet.Sources.Single();var parent=Path.GetDirectoryName(source.ActivePath)??throw new InvalidDataException("Ruta activa sin padre.");
        if(!Path.GetFullPath(journal.ActivePath).Equals(Path.GetFullPath(source.ActivePath),StringComparison.OrdinalIgnoreCase)||!IsChildOf(parent,journal.StagingPath)||!IsChildOf(parent,journal.PreviousPath))throw new InvalidDataException("Journal de promoción local fuera de su ruta administrada.");
        var active=Path.TrimEndingDirectorySeparator(Path.GetFullPath(journal.ActivePath));var staging=Path.TrimEndingDirectorySeparator(Path.GetFullPath(journal.StagingPath));var previous=Path.TrimEndingDirectorySeparator(Path.GetFullPath(journal.PreviousPath));
        static bool Overlaps(string left,string right)=>left.Equals(right,StringComparison.OrdinalIgnoreCase)||IsChildOf(left,right)||IsChildOf(right,left);
        var previousName=Path.GetFileName(previous);var previousPrefix=".gsh-recovery-"+journal.OperationId.ToString("N")+"-";
        if(Overlaps(active,staging)||Overlaps(active,previous)||Overlaps(staging,previous)||!staging.Equals(Path.GetFullPath(Path.Combine(parent,".gsh-apply-"+journal.CommitId)),StringComparison.OrdinalIgnoreCase)||!Path.GetDirectoryName(previous)!.Equals(Path.GetFullPath(parent),StringComparison.OrdinalIgnoreCase)||!previousName.StartsWith(previousPrefix,StringComparison.Ordinal)||!Guid.TryParseExact(previousName[previousPrefix.Length..],"N",out _))throw new InvalidDataException("Las rutas del journal se solapan o no pertenecen a esta promoción; se conservan todas las copias.");
        var expectedDownload=Path.Combine(paths.CloudGamesDirectory,saveSet.GameId.ToString("N"),"Downloads",journal.PackageId+".gshpack");
        if(!Path.GetFullPath(journal.DownloadPath).Equals(Path.GetFullPath(expectedDownload),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("El temporal del journal está fuera de su ruta administrada.");
        var (download,validation)=await RecoverLocalApplyPackageAsync(saveSet,journal,ct);
        var expected=ManifestContentHash(validation.Manifest);var activeHash=await ExistingHashAsync(journal.ActivePath,ct);var stagingHash=await ExistingHashAsync(journal.StagingPath,ct);
        if(activeHash is not null&&activeHash!=expected&&activeHash!=journal.OriginalContentHash)
        {
            await protectedHistory.PreservePackageAsync(download,saveSet.GameId,saveSet.Id,validation.Manifest.DeviceId.ToString(),"Alternativa de restauración interrumpida",ct);
            await protectedHistory.PreserveCurrentAsync(saveSet,paths.CurrentDeviceId,journal.ActivePath,snapshots,ct);
            throw new InvalidDataException("La partida cambió tras la interrupción; ambas variantes están protegidas y requieren elección.");
        }
        if(activeHash is null&&Directory.Exists(journal.PreviousPath)&&journal.OriginalContentHash is not null&&await ExistingHashAsync(journal.PreviousPath,ct)!=journal.OriginalContentHash)
            throw new InvalidDataException("La copia previa cambió tras la interrupción; se conserva sin promoverla como una partida verificada.");
        if(activeHash!=expected&&stagingHash!=expected)
        {
            if(Directory.Exists(journal.StagingPath))Directory.Move(journal.StagingPath,journal.StagingPath+".interrupted-"+Guid.NewGuid().ToString("N"));
            await packages.ExtractVerifiedAsync(download,journal.StagingPath,saveSet.GameId,saveSet.Id,ct);
            stagingHash=await ExistingHashAsync(journal.StagingPath,ct);
            if(stagingHash!=expected)throw new InvalidDataException("La extracción reconstruida no coincide con el paquete verificado.");
        }
        if(!string.Equals(activeHash,expected,StringComparison.Ordinal)&&string.Equals(stagingHash,expected,StringComparison.Ordinal))
        {
            if(Directory.Exists(journal.ActivePath)){var preserved=Directory.Exists(journal.PreviousPath)?journal.PreviousPath+"-alternate-"+Guid.NewGuid().ToString("N"):journal.PreviousPath;Directory.Move(journal.ActivePath,preserved);}
            Directory.Move(journal.StagingPath,journal.ActivePath);activeHash=await ExistingHashAsync(journal.ActivePath,ct);
        }
        if(string.Equals(activeHash,expected,StringComparison.Ordinal))
        {
            await RegisterAppliedPackageAsync(saveSet,download,journal.CommitId,validation,ct);
            saveSet.BaseCommitId=saveSet.CurrentCommitId=journal.CommitId;saveSet.PreviousPackageId=journal.PreviousPackageId;saveSet.CurrentPackageId=journal.PackageId;saveSet.HasValidLocalCopy=true;saveSet.HasLocalChanges=false;saveSet.State=CloudEngineState.Synced;saveSet.RemoteProtocolVersion=RemoteProtocolVersion.ResilientPackageV2;saveSet.LegacyMigrationState=LegacyMigrationState.ResilientActive;saveSet.ResilientActivationVerified=true;await repository.UpsertSaveSetAsync(saveSet,ct);CleanupLocalApply(journal);await journals.DeleteLocalApplyAsync(saveSet.Id,ct);return new(true,saveSet.State,"Promoción local recuperada y verificada.",true,journal.CommitId,journal.PackageId);
        }
        if(!Directory.Exists(journal.ActivePath)&&Directory.Exists(journal.PreviousPath))Directory.Move(journal.PreviousPath,journal.ActivePath);
        if(!Directory.Exists(journal.ActivePath))throw new InvalidDataException("No existe una copia A ni B completa para restaurar automáticamente.");
        saveSet.State=CloudEngineState.Synced;saveSet.HasValidLocalCopy=true;await repository.UpsertSaveSetAsync(saveSet,ct);CleanupLocalApply(journal,false);await journals.DeleteLocalApplyAsync(saveSet.Id,ct);return new(true,saveSet.State,"La promoción incompleta se revirtió a la copia local anterior.",true,saveSet.CurrentCommitId,saveSet.CurrentPackageId);
    }

    private async Task<(string Path,SavePackageValidation Validation)> RecoverLocalApplyPackageAsync(GameSaveSet set,LocalApplyJournal journal,CancellationToken ct)
    {
        var commit=await repository.GetCommitAsync(journal.CommitId,ct);
        bool Matches(SavePackageValidation value)=>value.Manifest.PackageId==journal.PackageId&&value.Manifest.CommitId==(commit?.ContentCommitId??journal.CommitId)
            &&(commit is null||commit.GameId==set.GameId&&commit.SaveSetId==set.Id&&commit.PackageId==journal.PackageId&&value.PackageHash.Equals(commit.PackageHash,StringComparison.OrdinalIgnoreCase)&&value.Manifest.ManifestHash.Equals(commit.ManifestHash,StringComparison.OrdinalIgnoreCase));
        try
        {
            var existing=await packages.ValidateAsync(journal.DownloadPath,set.GameId,set.Id,ct);
            if(Matches(existing))return(journal.DownloadPath,existing);
        }
        catch(Exception ex)when(IsHistoryDamage(ex)||ex is DirectoryNotFoundException){}
        var sources=new List<SavePackageRecord>();var local=await repository.GetPackageAsync(journal.PackageId,ct);
        if(local is{Verified:true}&&local.GameId==set.GameId&&local.SaveSetId==set.Id)sources.Add(local);
        var expectedHash=commit?.PackageHash??local?.PackageHash;
        if(!string.IsNullOrWhiteSpace(expectedHash))
        {
            try{var history=await protectedHistory.FindVerifiedPackageAsync(set.GameId,set.Id,expectedHash,ct);if(history is not null)sources.Add(history);}
            catch(Exception ex)when(IsHistoryDamage(ex)){}
        }
        foreach(var source in sources.DistinctBy(value=>value.LocalPath,StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var verified=await packages.ValidateAsync(source.LocalPath,set.GameId,set.Id,ct);
                if(!Matches(verified)||!verified.PackageHash.Equals(source.PackageHash,StringComparison.OrdinalIgnoreCase)||!verified.Manifest.ManifestHash.Equals(source.ManifestHash,StringComparison.OrdinalIgnoreCase))continue;
                PreserveRejectedDownload();return(source.LocalPath,verified);
            }
            catch(Exception ex)when(IsHistoryDamage(ex)||ex is DirectoryNotFoundException){}
        }
        if(commit is null||commit.GameId!=set.GameId||commit.SaveSetId!=set.Id||commit.PackageId!=journal.PackageId)throw new InvalidDataException("No existe una identidad inequívoca para reconstruir el paquete de promoción.");
        var temporary=journal.DownloadPath+".recovery-"+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(temporary)!);
            await WatchRemoteAsync(journal.OperationId,"RecoverLocalApplyPackage",async token=>
            {
                await using var input=await remote.OpenPackageAsync(set.GameId,journal.PackageId,token);
                await using var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,FileOptions.Asynchronous|FileOptions.WriteThrough);
                await input.CopyToAsync(output,token);await output.FlushAsync(token);output.Flush(true);
            },ct);
            var verified=await packages.ValidateAsync(temporary,set.GameId,set.Id,ct);
            if(!Matches(verified))throw new InvalidDataException("La copia remota no coincide exactamente con la promoción interrumpida.");
            PreserveRejectedDownload();File.Move(temporary,journal.DownloadPath);return(journal.DownloadPath,verified);
        }
        finally{if(File.Exists(temporary))File.Delete(temporary);}
        void PreserveRejectedDownload(){if(File.Exists(journal.DownloadPath))File.Move(journal.DownloadPath,journal.DownloadPath+".rejected-"+Guid.NewGuid().ToString("N"));}
    }

    private async Task<string?> ExistingHashAsync(string path,CancellationToken ct)=>Directory.Exists(path)?await snapshots.CalculateContentHashAsync(path,ct):null;
    private static bool IsChildOf(string parent,string candidate){var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent))+Path.DirectorySeparatorChar;return Path.GetFullPath(candidate).StartsWith(root,StringComparison.OrdinalIgnoreCase);}
    private static void CleanupLocalApply(LocalApplyJournal journal,bool deleteDownload=true){try{if(Directory.Exists(journal.StagingPath))Directory.Delete(journal.StagingPath,true);}catch{}if(deleteDownload)try{if(File.Exists(journal.DownloadPath))File.Delete(journal.DownloadPath);}catch{}}

    public async Task BackfillManualRecoveryAsync(CancellationToken ct=default)
    {
        using var background=transfers?.EnterBackgroundWork();
        using var power=LinkPowerCycle(ct);ct=power.Token;ct.ThrowIfCancellationRequested();
        if(!await IsRemoteAuthorizedAsync(ct))return;
        var saveSets=(await repository.GetSaveSetsAsync(ct)).Where(value=>value.DeviceId==paths.CurrentDeviceId).ToArray();
        LogBestEffort(()=>logger?.LogInformation("T3DIAG backfill scan. LocalSaveSets={Count}; Device={Device}",saveSets.Length,paths.CurrentDeviceId));
        foreach(var candidate in saveSets)
        {
            if(!await IsRemoteAuthorizedAsync(ct))break;
            await using var remoteGate=await AcquireRemoteAsync(candidate.Id,ct);if(remoteGate is null)continue;
            var saveSet=await repository.GetSaveSetAsync(candidate.GameId,paths.CurrentDeviceId,ct);if(saveSet is null)continue;
            var ineligible=saveSet.State==CloudEngineState.Uninitialized&&saveSet.Sources.Count==0&&!saveSet.HasValidLocalCopy&&!saveSet.HasLocalChanges?"metadata-only":saveSet.LocalRoutePending?"local-route-pending":saveSet.State==CloudEngineState.Playing?"playing":saveSet.RemoteRepairPending?"remote-repair-pending":string.IsNullOrWhiteSpace(saveSet.CurrentPackageId)?"no-current-package":null;
            if(ineligible is not null){LogBestEffort(()=>logger?.LogInformation("T3DIAG backfill skip. Game={Game}; Reason={Reason}; State={State}; ManualPending={ManualPending}",saveSet.GameId,ineligible,saveSet.State,saveSet.ManualRecoveryPending));continue;}
            var revision=$"aux-route-v2|{saveSet.CurrentPackageId}|{saveSet.PreviousPackageId}|{string.Join(";",saveSet.Sources.Select(source=>source.OriginalPath))}";
            var pendingOperations=(await repository.GetOperationsForGameAsync(saveSet.GameId,ct)).Where(value=>!IsTerminal(value.Stage)&&(value.TransactionManualRecoveryPrepared||value.TransactionManualRecoveryStageId is not null)).ToArray();
            if(pendingOperations.Length>0){LogBestEffort(()=>logger?.LogInformation("T3DIAG backfill skip. Game={Game}; Reason=durable-operation; Operations={Operations}",saveSet.GameId,string.Join(",",pendingOperations.Select(value=>$"{value.OperationId:N}:{value.Stage}:{value.TransactionManualRecoveryStageId}"))));continue;}
            var localPackage=await repository.GetPackageAsync(saveSet.CurrentPackageId!,ct);
            var retryRevision=await RepairRetryRevisionAsync(revision+"|local:"+(localPackage is {Verified:true}&&File.Exists(localPackage.LocalPath)),ct);
            var retryKey="manual:"+saveSet.GameId;
            if(!await repairRetries.CanAttemptAsync(retryKey,retryRevision,ct)){await ReportRepairPendingAsync(saveSet,"manual-recovery","Recuperación manual",(await repairRetries.ReadAsync(retryKey,ct))!,ct);continue;}
            if(manualRecoveryBackfillAttempts.TryGetValue(saveSet.GameId,out var attempted))
            {
                if(attempted==revision&&!saveSet.ManualRecoveryPending||attempted==revision+"|running"||!manualRecoveryBackfillAttempts.TryUpdate(saveSet.GameId,revision+"|running",attempted)){LogBestEffort(()=>logger?.LogInformation("T3DIAG backfill skip. Game={Game}; Reason=already-attempted-or-running; ManualPending={ManualPending}",saveSet.GameId,saveSet.ManualRecoveryPending));continue;}
            }
            else if(!manualRecoveryBackfillAttempts.TryAdd(saveSet.GameId,revision+"|running")){LogBestEffort(()=>logger?.LogInformation("T3DIAG backfill skip. Game={Game}; Reason=concurrent-attempt",saveSet.GameId));continue;}
            var game=games is null?null:await games.GetAsync(saveSet.GameId,ct);if(games is not null&&(game is null||game.IsRemovedFromLibrary||game.RemoteDeletePending||game.RemoteContentDeletedUtc.HasValue)){LogBestEffort(()=>logger?.LogInformation("T3DIAG backfill skip. Game={Game}; Reason=removed-or-missing-library-game",saveSet.GameId));continue;}
            LogBestEffort(()=>logger?.LogInformation("T3DIAG backfill attempt. Game={Game}; SaveSet={SaveSet}; State={State}; ManualPending={ManualPending}; CurrentPackage={CurrentPackage}; PreviousPackage={PreviousPackage}; Source={Source}",saveSet.GameId,saveSet.Id,saveSet.State,saveSet.ManualRecoveryPending,saveSet.CurrentPackageId,saveSet.PreviousPackageId,saveSet.Sources.FirstOrDefault()?.OriginalPath));
            var operation=TransferOperationId(saveSet.GameId,"manual-recovery");var started=false;void Started(){if(started)return;started=true;if(transfers?.Current.Operations.Any(value=>value.OperationId==operation&&(value.IsError||value.IsOffline))==true)return;transfers?.StartOrUpdate(operation,saveSet.GameId,game?.Name??"Juego","Recuperación manual",TransferStage.Preparing);}
            try{var verifiedAuxiliary=await WatchRemoteAsync(operation,"BackfillManualRecovery",token=>EnsureManualRecoveryAsync(saveSet,token,Started),ct);if(!await RecordVerifiedManualRecoveryAsync(saveSet,verifiedAuxiliary,ct)){manualRecoveryBackfillAttempts.TryRemove(saveSet.GameId,out _);continue;}manualRecoveryBackfillAttempts[saveSet.GameId]=revision;await repairRetries.ResetAsync(retryKey);transfers?.Complete(operation);LogBestEffort(()=>logger?.LogInformation("Manual recovery backfill completed. GameId={GameId}; ReadRevision={Revision}",saveSet.GameId,saveSet.Revision));}
            catch(OperationCanceledException){manualRecoveryBackfillAttempts.TryRemove(saveSet.GameId,out _);if(started&&transfers?.Current.Operations.Any(value=>value.OperationId==operation&&(value.IsError||value.IsOffline))!=true)transfers?.Cancel(operation);throw;}
            catch(Exception ex)
            {
                manualRecoveryBackfillAttempts.TryRemove(saveSet.GameId,out _);
                var retry=await repairRetries.FailedAsync(retryKey,retryRevision,ex,CancellationToken.None);
                // This is an auxiliary copy, never a reason to loop indefinitely or block a healthy local save.
                LogBestEffort(()=>logger?.LogWarning(ex,"Manual recovery backfill remains pending. GameId={GameId}; Stage=Backfill",saveSet.GameId));
                var message=retry.RequiresAttention?ex.Message+" Se conserva la copia; requiere revisión o autorización antes de reintentar.":ex.Message;
                var recorded=await repository.TryUpdateSaveSetAuxiliaryAsync(saveSet.GameId,saveSet.DeviceId,saveSet.Revision,new(ManualRecoveryPending:true,ManualRecoveryMessage:message),CancellationToken.None);
                // Keep the auxiliary failure visible across retries instead of announcing a successful transfer.
                if(recorded){Started();transfers?.Fail(operation,message,!retry.RequiresAttention);await AuditAsync("ManualRecoveryBackfillRepairPending",saveSet,"BackfillManualRecovery","RepairPending",ex.Message,CancellationToken.None);}
                else {if(started)transfers?.Cancel(operation);LogBestEffort(()=>logger?.LogInformation("Backfill result discarded because a newer save state is already durable. GameId={GameId}; ReadRevision={Revision}",saveSet.GameId,saveSet.Revision));}
            }
        }
    }

    public async Task<CloudEngineResult> RepairSynchronizationAsync(Guid gameId,CancellationToken ct=default)
    {
        using var power=LinkPowerCycle(ct);ct=power.Token;ct.ThrowIfCancellationRequested();
        await repairRetries.ResetAsync("manual:"+gameId);
        manualRecoveryBackfillAttempts.TryRemove(gameId,out _);
        await ReconcileDurableStateAsync(gameId,ct);
        var saveSet=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct);
        if(saveSet is null)return Fail(CloudEngineState.NeedsAttention,"Este juego no tiene protección de partidas configurada.");
        if(saveSet.PathMigrationOperationId.HasValue)return Fail(CloudEngineState.NeedsAttention,"La migración de la carpeta de partidas está pendiente.");
        if(await HasActiveDecisionSessionAsync(saveSet,ct,allowInterruptedRecovery:true))return Fail(saveSet.State,"No se repara la sincronización mientras exista una sesión activa o sin cierre verificable.");
        var interrupted=(await repository.GetInterruptedSessionsAsync(ct)).FirstOrDefault(value=>value.GameId==gameId&&value.DeviceId==paths.CurrentDeviceId);
        if(interrupted?.OperationId is Guid interruptedOperationId)
        {
            var durable=await ResolveDurableOperationAsync(interruptedOperationId,ct);
            if(durable is not null&&(durable.Stage is CloudOperationStage.Completed or CloudOperationStage.Superseded))
            {
                saveSet.State=CloudEngineState.InterruptedSession;saveSet.ActiveSessionId=interrupted.SessionId;await repository.UpsertSaveSetAsync(saveSet,ct);
                var recovered=durable.Stage==CloudOperationStage.Completed&&durable.PackageId is not null
                    ?await ResumeDurablePackageAsync(saveSet,interrupted,durable,ct)
                    :new CloudEngineResult(true,CloudEngineState.PackagePending,"La operación obsoleta queda fuera de cola; se reconstruirá desde la copia local intacta.",true,saveSet.CurrentCommitId,durable.PackageId);
                if(recovered.Success&&recovered.State==CloudEngineState.PackagePending)recovered=await CompleteSessionAsync(gameId,interrupted.SessionId,ct);
                if(recovered.Success&&recovered.State==CloudEngineState.Synced)return recovered with{Message="Sincronización reconstruida desde los journals durables sin modificar la partida local."};
                saveSet=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct)??saveSet;
            }
        }
        await using var gate=await AcquireForRepairAsync(saveSet.Id,ct);
        if(gate is null)return Fail(CloudEngineState.NeedsAttention,"La operación anterior no terminó a tiempo. La reparación sigue disponible para reintentar sin perder ninguna rama.");
        saveSet=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct)??saveSet;
        if(await HasActiveDecisionSessionAsync(saveSet,ct,allowInterruptedRecovery:saveSet.State==CloudEngineState.Conflict))return Fail(saveSet.State,"La partida cambió durante la reparación; se conserva la sesión activa.");
        if(saveSet.PathMigrationOperationId.HasValue)return Fail(CloudEngineState.NeedsAttention,"La migración de la carpeta de partidas está pendiente.");
        try
        {
            if(saveSet.State==CloudEngineState.Conflict)
            {
                if(!await TryReconcileCompletedPathMigrationAsync(saveSet,ct))return Fail(CloudEngineState.Conflict,"Existe un conflicto real entre ramas; no se elegirá una automáticamente.");
                saveSet=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct)??saveSet;
            }
            await remote.RepairReferencesAsync(gameId,ct);
            var state=await remote.ReadStateAsync(gameId,ct);
            if(state is null||state.GameId!=gameId||state.SaveSetId!=saveSet.Id)
                return Fail(CloudEngineState.NeedsAttention,"La estructura remota no contiene un estado compatible; no se sobrescribirá automáticamente.");
            if(saveSet.HasLocalChanges&&(!string.Equals(saveSet.CurrentCommitId,state.CurrentCommitId,StringComparison.Ordinal)||!string.Equals(saveSet.CurrentPackageId,state.CurrentPackageId,StringComparison.Ordinal)))
                return Fail(CloudEngineState.NeedsAttention,"La copia local tiene cambios pendientes y la referencia remota es distinta; no se elegirá una automáticamente.");
            foreach(var packageId in new[]{state.CurrentPackageId,state.PreviousPackageId}.Where(value=>!string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.Ordinal))
            {
                try
                {
                    await using var existing=await remote.OpenPackageAsync(gameId,packageId!,ct);
                }
                catch(FileNotFoundException)
                {
                    var package=await repository.GetPackageAsync(packageId!,ct);
                    if(package is null||!package.Verified||package.GameId!=gameId||package.SaveSetId!=saveSet.Id||!File.Exists(package.LocalPath))
                        return Fail(CloudEngineState.NeedsAttention,"Falta un paquete remoto y no existe una copia local verificada para reconstruirlo.");
                    await remote.PutPackageAsync(package,ct);
                }
            }
            saveSet.BaseCommitId=state.CurrentCommitId;
            saveSet.CurrentCommitId=state.CurrentCommitId;
            saveSet.CurrentPackageId=state.CurrentPackageId;
            saveSet.PreviousPackageId=state.PreviousPackageId;
            try
            {
                await EnsureManualRecoveryAsync(saveSet,ct);
                saveSet.ManualRecoveryPending=false;saveSet.ManualRecoveryMessage=null;
            }
            catch(Exception ex) when(ex is not OperationCanceledException)
            {
                // The remote state and immutable packages are already verified above. Keep a failed
                // convenience copy visible only to an explicit repair, never as an endless sync loop.
                saveSet.ManualRecoveryPending=true;saveSet.ManualRecoveryMessage=ex.Message;
                await AuditAsync("ManualRecoveryRepairDeferred",saveSet,"RepairSynchronization","Deferred",ex.Message,CancellationToken.None);
            }
            saveSet.RemoteRepairPending=false;saveSet.RemoteRepairMessage=null;
            if(saveSet.State!=CloudEngineState.OfflinePending)saveSet.State=CloudEngineState.Synced;
            await repository.UpsertSaveSetAsync(saveSet,ct);
            if(!saveSet.ManualRecoveryPending)transfers?.Complete(TransferOperationId(saveSet.GameId,"manual-recovery"));
            await AuditAsync("CloudReferencesRepaired",saveSet,"RepairSynchronization","Completed","Referencias remotas canónicas reconstruidas sin modificar la partida local.",ct);
            return new(true,saveSet.State,"Sincronización reparada y referencias remotas actualizadas.",true,saveSet.CurrentCommitId,saveSet.CurrentPackageId);
        }
        catch(Exception ex) when(ex is not OperationCanceledException)
        {
            var recorded=await repository.TryUpdateSaveSetAuxiliaryAsync(saveSet.GameId,saveSet.DeviceId,saveSet.Revision,new(RemoteRepairPending:true,RemoteRepairMessage:ex.Message),CancellationToken.None);var latest=await repository.GetSaveSetAsync(saveSet.GameId,saveSet.DeviceId,CancellationToken.None)??saveSet;
            if(recorded)await AuditAsync("CloudReferencesRepairFailed",latest,"RepairSynchronization","Failed",ex.Message,CancellationToken.None);else LogBestEffort(()=>logger?.LogInformation("Remote repair failure discarded because a newer save state is already durable. GameId={GameId}; ReadRevision={Revision}",saveSet.GameId,saveSet.Revision));
            return new(false,latest.State,"No se pudo reparar la sincronización: "+ex.Message,HasHealthyLocalProtection(latest),latest.CurrentCommitId,latest.CurrentPackageId);
        }
    }

    private async Task<CloudEngineResult> ResumeDurablePackageAsync(GameSaveSet saveSet, CloudSessionJournal session, CloudSyncOperation operation, CancellationToken ct)
    {
        await using var gate = await AcquireRemoteAsync(saveSet.Id, ct);
        if (gate is null) return Fail(CloudEngineState.NeedsAttention, "Ya hay otra operación para este juego.");
        saveSet=await repository.GetSaveSetAsync(saveSet.GameId,paths.CurrentDeviceId,ct)??saveSet;
        if(saveSet.PathMigrationOperationId.HasValue&&session.LaunchOrigin!="SaveSetPathMigration")return Fail(CloudEngineState.NeedsAttention,"La migración de la carpeta de partidas está pendiente.");
        operation=await repository.GetOperationAsync(operation.OperationId,ct)??operation;if(operation.Stage is CloudOperationStage.Completed or CloudOperationStage.Superseded)return new(true,saveSet.State,"La generación ya estaba resuelta.",true,operation.CommitId,operation.PackageId);
        var retryKey="queue:"+operation.OperationId;var retryRevision=await RepairRetryRevisionAsync(operation.PackageId??"",ct);
        if(!await repairRetries.CanAttemptAsync(retryKey,retryRevision,ct))
        {
            await FinishQueuedSessionAsync(session.SessionId,CloudEngineState.PackagePending,ct);await KeepQueuedSaveSetAsync(saveSet.Id,ct);
            return new(true,CloudEngineState.PackagePending,"La generación sigue protegida; se reintentará cuando termine la espera durable.",true,operation.CommitId,operation.PackageId);
        }
        var transferName=games is null?"Juego":(await games.GetAsync(saveSet.GameId,ct))?.Name??"Juego";
        transfers?.StartOrUpdate(operation.OperationId,saveSet.GameId,transferName,"Current / Previous",TransferStage.Retrying,currentItem:operation.PackageId is null?null:operation.PackageId+".gshpack");
        var packagePath = Path.Combine(paths.CloudPackageDirectory, operation.OperationId.ToString("N") + ".gshpack");
        try
        {
            var validation=await RecoverDurablePackageBytesAsync(saveSet,operation,packagePath,ct);
            if (validation is null)
            {
                operation.Stage=CloudOperationStage.Blocked;operation.Error="Falta el paquete durable de la sesión interrumpida; no se creará una copia nueva automáticamente.";await PersistRemoteCheckpointAsync(operation,ct);await MarkLocalGenerationInvalidAsync(saveSet.Id,ct);transfers?.Fail(operation.OperationId,operation.Error);return Fail(CloudEngineState.NeedsAttention,operation.Error);
            }
            // The verified immutable bytes are authoritative, including when the database
            // package record was missing or interrupted before its registration.
            var package = new SavePackageRecord
            {
                PackageId = validation.Manifest.PackageId, SaveSetId = saveSet.Id, GameId = saveSet.GameId, DeviceId = validation.Manifest.DeviceId,
                OperationId = operation.OperationId, CommitId = validation.Manifest.CommitId, LocalPath = packagePath, PackageHash = validation.PackageHash,
                ManifestHash = validation.Manifest.ManifestHash, Size = new FileInfo(packagePath).Length, Verified = true, CreatedUtc = validation.Manifest.CreatedUtc
            };
            await repository.UpsertPackageAsync(package, ct);
            var commit = new RemoteCommit { CommitId = validation.Manifest.CommitId, ParentCommitId = validation.Manifest.ParentCommitId, PackageId = package.PackageId, PackageHash = package.PackageHash, ManifestHash = package.ManifestHash, GameId = saveSet.GameId, SaveSetId = saveSet.Id, DeviceId = paths.CurrentDeviceId, OperationId = operation.OperationId, FileCount = validation.Manifest.FileCount, TotalBytes = validation.Manifest.TotalBytes, CreatedUtc = validation.Manifest.CreatedUtc };
            var retirement=await WatchRemoteAsync(operation.OperationId,"RecoveryCheckRetirement",token=>remote.ReadStateAsync(saveSet.GameId,token),ct);
            if(retirement?.GcRetiredPackageIds.Contains(package.PackageId,StringComparer.Ordinal)==true)
            {
                operation.Stage=CloudOperationStage.Blocked;operation.Error="La nube retiró la identidad de esta generación antigua; sus bytes locales se conservan para una recuperación revisada.";
                await PersistRemoteCheckpointAsync(operation,ct);transfers?.Fail(operation.OperationId,operation.Error);
                return Fail(CloudEngineState.NeedsAttention,operation.Error,false,commit.CommitId,package.PackageId);
            }

            // A crash after the logical state write is not ambiguous: the immutable package is
            // already authoritative.  Complete only its revision-bound manual tree; never probe
            // a save that may have advanced after that durable commit.
            if(operation.TransactionStatePublished&&operation.TransactionManualRecoveryPrepared)
            {
                var published=await WatchRemoteAsync(operation.OperationId,"RecoveryReadPublishedState",token=>remote.ReadStateAsync(saveSet.GameId,token),ct);
                if(published?.CurrentCommitId==commit.CommitId&&published.CurrentPackageId==commit.PackageId)
                {
                    var verifiedAuxiliary=await WatchRemoteAsync(operation.OperationId,"RecoveryEnsureManualRecovery",token=>EnsureManualRecoveryAsync(saveSet,token),ct);
                    operation.Stage=CloudOperationStage.Completed;operation.Error=null;await PersistRemoteCheckpointAsync(operation,ct);saveSet=await MergePublishedGenerationAsync(saveSet.Id,operation,commit,published.PreviousPackageId,ct);await faults.HitAsync(CloudFaultPoint.AfterTerminalPersist,operation.OperationId,ct);await FinalizePublishedSessionAsync(saveSet,session.SessionId,commit,operation.OperationId);await RecordVerifiedManualRecoveryAsync(saveSet,verifiedAuxiliary,ct);
                    await AuditBestEffortAsync("CloudOperationResumed",saveSet,"Recovery","Completed","Se completó la promoción durable pendiente sin recrear el paquete.");
                    transfers?.Complete(operation.OperationId);
                    return new(true,saveSet.State,"Partida recuperada con la promoción durable original.",true,commit.CommitId,commit.PackageId);
                }
            }

            // Operations created before durable background generations existed retain the RC43
            // recovery rule: if the unsealed live tree advanced, preserve the old package and
            // create a new one. Background generations are already immutable and never inspect
            // mutable live-save bytes here.
            if(!operation.BackgroundGeneration)
            {
                var probePath=Path.Combine(paths.CloudGamesDirectory,saveSet.GameId.ToString("N"),"Snapshots","RecoveryProbe",operation.OperationId.ToString("N"));
                try
                {
                    var probe=await snapshots.CreateAsync(saveSet.Sources.Single().ActivePath,probePath,3,TimeSpan.FromMilliseconds(150),ct);
                    if(!string.Equals(probe.ContentHash,ManifestContentHash(validation.Manifest),StringComparison.Ordinal))
                    {
                        var knownBase=operation.TransactionBaseCommitId??operation.BaseCommitId??commit.ParentCommitId??session.BaseCommitId??saveSet.BaseCommitId;var currentRemote=await WatchRemoteAsync(operation.OperationId,"RecoveryRecheckRemoteBeforeSupersede",token=>remote.ReadStateAsync(saveSet.GameId,token),ct);var remoteAdvanced=!string.Equals(currentRemote?.CurrentCommitId,knownBase,StringComparison.Ordinal);
                        operation.Stage=CloudOperationStage.Superseded;operation.Error="La partida local cambió tras la interrupción; el paquete anterior se conserva como recuperación y ha sido sustituido por una operación nueva.";saveSet=await repository.GetSaveSetAsync(saveSet.GameId,paths.CurrentDeviceId,ct)??saveSet;saveSet.State=CloudEngineState.InterruptedSession;saveSet.ActiveSessionId=session.SessionId;saveSet.HasLocalChanges=true;session.State=CloudEngineState.InterruptedSession;session.WasInterrupted=true;session.OperationId=null;await PersistAsync(saveSet,operation,ct);await journals.WriteSessionAsync(session,ct);await repository.UpsertSessionAsync(session,ct);transfers?.Complete(operation.OperationId);await AuditBestEffortAsync("CloudOperationSuperseded",saveSet,"Recovery","Superseded",$"Paquete {package.PackageId} preservado; remoteAdvanced={remoteAdvanced}; knownBase={knownBase??"<null>"}; remoteCurrent={currentRemote?.CurrentCommitId??"<null>"}.");return new(true,CloudEngineState.PackagePending,remoteAdvanced?"La nube avanzó en otro equipo; se creará una rama local nueva y se activará la resolución segura sin sobrescribirla.":"La partida local avanzó; se creará y subirá automáticamente un paquete nuevo.",true,saveSet.CurrentCommitId,package.PackageId);
                    }
                }
                finally{if(Directory.Exists(probePath))Directory.Delete(probePath,true);}
            }

            operation.Kind = CloudOperationKind.Upload; operation.CommitId = commit.CommitId; operation.Stage = CloudOperationStage.Started;
            await PersistRemoteCheckpointAsync(operation,ct);
            transfers?.Report(operation.OperationId,TransferStage.Uploading,0,package.Size);
            await WatchRemoteAsync(operation.OperationId,"RecoveryUploadPackage",token=>remote.PutPackageAsync(package,token),ct);
            transfers?.Report(operation.OperationId,TransferStage.Verifying,package.Size,package.Size);
            await WatchRemoteAsync(operation.OperationId,"RecoveryUploadCommit",token=>remote.PutCommitAsync(commit,token),ct);
            await repository.UpsertCommitAsync(commit, ct);
            var commits=await WatchRemoteAsync(operation.OperationId,"RecoveryListRemoteCommits",token=>remote.ListCommitsAsync(saveSet.GameId,token),ct);var prior=await WatchRemoteAsync(operation.OperationId,"RecoveryReadRemoteState",token=>remote.ReadStateAsync(saveSet.GameId,token),ct);
            if(prior is not null&&prior.CurrentCommitId!=commit.CommitId&&prior.GameId==saveSet.GameId&&prior.SaveSetId==saveSet.Id&&GetAuthoritativeCurrent(commits,prior) is not null&&commits.All(value=>value.GameId==saveSet.GameId&&value.SaveSetId==saveSet.Id)&&IsDescendantOrSame(prior.CurrentCommitId!,commit.CommitId,commits))
            {
                // A lost response or shutdown may leave this operation pending after another
                // PC has consumed it. Its descendant must never be replaced by this ancestor.
                operation.Stage=CloudOperationStage.Completed;operation.Error=null;await PersistRemoteCheckpointAsync(operation,ct);
                var previous=commits.SingleOrDefault(value=>value.CommitId==commit.ParentCommitId)?.PackageId;
                saveSet=await MergePublishedGenerationAsync(saveSet.Id,operation,commit,previous,ct);await FinalizePublishedSessionAsync(saveSet,session.SessionId,commit,operation.OperationId);
                transfers?.Complete(operation.OperationId);await AuditBestEffortAsync("CloudOperationAlreadyIntegrated",saveSet,"Recovery","Completed","La generación pendiente ya forma parte del linaje remoto; se conserva el Current más reciente del otro equipo.");
                return new(true,saveSet.State,"La generación ya estaba integrada en una versión posterior del otro equipo.",true,commit.CommitId,commit.PackageId);
            }
            if(!IsDescendantOrSame(commit.CommitId,prior?.CurrentCommitId,commits)){await PreserveQueuedConflictAsync(saveSet.Id,commit.ParentCommitId??"initial",commit.CommitId,prior!.CurrentCommitId!,commit.PackageId,ct);operation.Stage=CloudOperationStage.Blocked;operation.Error=ConflictMessage(commit.ParentCommitId,commit.CommitId,prior.CurrentCommitId);await PersistRemoteCheckpointAsync(operation,ct);await FinishQueuedSessionAsync(session.SessionId,CloudEngineState.Conflict,ct);transfers?.Fail(operation.OperationId,operation.Error);return Fail(CloudEngineState.Conflict,operation.Error,false,commit.CommitId,commit.PackageId);}
            if (prior?.CurrentCommitId != commit.CommitId || prior.CurrentPackageId != commit.PackageId)
                await WatchRemoteAsync(operation.OperationId,"RecoveryPublishRemoteState",token=>remote.WriteStateAsync(new RemoteCloudState { Revision=prior?.Revision, SchemaVersion = 2, GameId = saveSet.GameId, SaveSetId = saveSet.Id, CurrentCommitId = commit.CommitId, CurrentPackageId = commit.PackageId, PreviousCommitId = prior?.CurrentCommitId, PreviousPackageId = prior?.CurrentPackageId, OperationId = operation.OperationId, Sequence = (prior?.Sequence ?? 0) + 1, HistoryAuditedThrough=prior?.HistoryAuditedThrough,HistoryAuditTarget=commit.CommitId,HistoryAuditState=HistoryAuditStage.Pending,UpdatedUtc = DateTimeOffset.UtcNow },token),ct);
            operation.Stage = CloudOperationStage.Completed; operation.Error = null;
            await PersistRemoteCheckpointAsync(operation,ct);saveSet=await MergePublishedGenerationAsync(saveSet.Id,operation,commit,prior?.CurrentPackageId,ct);await faults.HitAsync(CloudFaultPoint.AfterTerminalPersist,operation.OperationId,ct);await FinalizePublishedSessionAsync(saveSet,session.SessionId,commit,operation.OperationId);
            try{var verifiedAuxiliary=await WatchRemoteAsync(operation.OperationId,"RecoveryEnsureManualRecovery",token=>EnsureManualRecoveryAsync(saveSet,token),ct);await RecordVerifiedManualRecoveryAsync(saveSet,verifiedAuxiliary,ct);}catch(Exception ex)when(ex is not OperationCanceledException){await repository.TryUpdateSaveSetAuxiliaryAsync(saveSet.GameId,saveSet.DeviceId,saveSet.Revision,new(ManualRecoveryPending:true,ManualRecoveryMessage:ex.Message),CancellationToken.None);await AuditAsync("ManualRecoveryAuxiliaryFailed",saveSet,"ResumeManualRecovery","AuxiliaryFailed",ex.Message,CancellationToken.None);}
            await AuditBestEffortAsync("CloudOperationResumed", saveSet, "Recovery", "Completed", "Se reanudó el paquete inmutable original sin crear una copia duplicada.");
            transfers?.Complete(operation.OperationId);
            return new(true, saveSet.State, "Partida recuperada con el paquete original.", true, commit.CommitId, commit.PackageId);
        }
        catch (Exception ex)
        {
            if(!IsTerminal(operation.Stage)&&ex is GoogleDriveApiException{StatusCode:System.Net.HttpStatusCode.PreconditionFailed})
            {
                var conflict=await PreserveCasConflictAsync(saveSet,operation,session.SessionId);
                if(conflict is not null)return conflict;
            }
            if(IsTerminal(operation.Stage))
            {
                LogBestEffort(()=>logger?.LogWarning(ex,"Recovery post-terminal work was interrupted; terminal state is retained. OperationId={OperationId}; Stage={Stage}",operation.OperationId,operation.Stage));
                transfers?.Complete(operation.OperationId);
                return new(true,operation.Stage==CloudOperationStage.Superseded?CloudEngineState.PackagePending:saveSet.State,"La recuperación conservará el estado terminal ya confirmado.",true,operation.CommitId,operation.PackageId);
            }
            operation.Stage=CloudOperationStage.Interrupted;operation.Error=ex.Message;await PersistRemoteCheckpointAsync(operation,CancellationToken.None);
            var requiresAttention=false;
            if(ex is not OperationCanceledException)requiresAttention=(await repairRetries.FailedAsync("queue:"+operation.OperationId,await RepairRetryRevisionAsync(operation.PackageId??"",CancellationToken.None),ex,CancellationToken.None)).RequiresAttention;
            await FinishQueuedSessionAsync(session.SessionId,CloudEngineState.PackagePending,CancellationToken.None);await KeepQueuedSaveSetAsync(saveSet.Id,CancellationToken.None);transfers?.Fail(operation.OperationId,ex.Message,!requiresAttention);
            return new(true,CloudEngineState.PackagePending,"La generación local sigue protegida y permanece en la cola remota.",true,operation.CommitId,operation.PackageId);
        }
    }

    private async Task<SavePackageValidation?> RecoverDurablePackageBytesAsync(GameSaveSet set,CloudSyncOperation operation,string destination,CancellationToken ct)
    {
        bool Matches(SavePackageValidation value)=>value.Manifest.OperationId==operation.OperationId&&value.Manifest.PackageId==operation.PackageId&&value.Manifest.DeviceId==paths.CurrentDeviceId&&(operation.CommitId is null||value.Manifest.CommitId==operation.CommitId);
        async Task<SavePackageValidation?> Validate(string path,string? expectedHash=null,string? expectedManifest=null)
        {
            try
            {
                var value=await packages.ValidateAsync(path,set.GameId,set.Id,ct);
                return Matches(value)&&(expectedHash is null||value.PackageHash.Equals(expectedHash,StringComparison.OrdinalIgnoreCase))&&(expectedManifest is null||value.Manifest.ManifestHash.Equals(expectedManifest,StringComparison.OrdinalIgnoreCase))?value:null;
            }
            catch(Exception error)when(IsHistoryDamage(error)||error is DirectoryNotFoundException or ArgumentException or NotSupportedException){return null;}
        }
        var original=await Validate(destination);if(original is not null)return original;
        var record=await repository.GetPackageAsync(operation.PackageId!,ct);
        var known=operation.CommitId is null?null:await repository.GetCommitAsync(operation.CommitId,ct);
        bool IsKnown(RemoteCommit value)=>value.GameId==set.GameId&&value.SaveSetId==set.Id&&value.CommitId==operation.CommitId&&value.PackageId==operation.PackageId&&value.OperationId==operation.OperationId&&value.ContentCommitId is null&&IsSha256(value.PackageHash)&&IsSha256(value.ManifestHash);
        if(known is not null&&!IsKnown(known))known=null;
        var recordMatches=record is not null&&record.GameId==set.GameId&&record.SaveSetId==set.Id&&record.PackageId==operation.PackageId&&record.OperationId==operation.OperationId&&(operation.CommitId is null||record.CommitId==operation.CommitId)&&IsSha256(record.PackageHash)&&IsSha256(record.ManifestHash);
        string? hash=known?.PackageHash??(recordMatches?record!.PackageHash:null);string? manifestHash=known?.ManifestHash??(recordMatches?record!.ManifestHash:null);string? source=null;
        if(hash is not null)
        {
            if(recordMatches&&!string.IsNullOrWhiteSpace(record!.LocalPath)&&!record.LocalPath.Equals(destination,StringComparison.OrdinalIgnoreCase)&&await Validate(record.LocalPath,hash,manifestHash) is not null)source=record.LocalPath;
            if(source is null)
            {
                try{var retained=await protectedHistory.FindVerifiedPackageAsync(set.GameId,set.Id,hash,ct);if(retained is not null&&await Validate(retained.LocalPath,hash,manifestHash) is not null)source=retained.LocalPath;}
                catch(Exception error)when(IsHistoryDamage(error)){}
            }
        }
        var temporary=destination+".recover-"+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            if(source is null)
            {
                var commits=await WatchRemoteAsync(operation.OperationId,"RecoverMissingPackageCommit",token=>remote.ListCommitsAsync(set.GameId,token),ct);
                var remoteCommit=commits.SingleOrDefault(value=>value.CommitId==operation.CommitId);
                if(remoteCommit is not null)
                {
                    if(!IsKnown(remoteCommit))throw new InvalidDataException("El commit remoto no corresponde al paquete durable pendiente.");
                    hash=remoteCommit.PackageHash;manifestHash=remoteCommit.ManifestHash;
                }
                if(hash is null)return null;
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                try
                {
                    await WatchRemoteAsync(operation.OperationId,"RecoverMissingPackageBytes",async token=>
                    {
                        await using var input=await remote.OpenPackageAsync(set.GameId,operation.PackageId!,token);
                        await using var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,FileOptions.Asynchronous|FileOptions.WriteThrough);
                        await input.CopyToAsync(output,token);await output.FlushAsync(token);output.Flush(true);
                    },ct);
                }
                catch(FileNotFoundException){return null;}
                catch(GoogleDriveApiException error)when(error.StatusCode==System.Net.HttpStatusCode.NotFound){return null;}
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                await using var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read,131072,FileOptions.Asynchronous|FileOptions.SequentialScan);
                await using var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,FileOptions.Asynchronous|FileOptions.WriteThrough);
                await input.CopyToAsync(output,ct);await output.FlushAsync(ct);output.Flush(true);
            }
            var recovered=await Validate(temporary,hash,manifestHash)??throw new InvalidDataException("Ninguna copia coincide exactamente con el paquete durable pendiente.");
            if(File.Exists(destination))File.Replace(temporary,destination,destination+".rejected-"+Guid.NewGuid().ToString("N"),true);else File.Move(temporary,destination);
            return recovered;
        }
        finally{if(File.Exists(temporary))File.Delete(temporary);}
        static bool IsSha256(string? value)=>value is{Length:64}&&value.All(Uri.IsHexDigit);
    }

    private static string ManifestContentHash(SavePackageManifest manifest)=>StableSnapshotService.CalculateManifestContentHash(manifest);

    private async Task<CloudEngineResult?> PreserveCasConflictAsync(GameSaveSet saveSet,CloudSyncOperation operation,Guid sessionId)
    {
        RemoteCloudState? current;
        try{current=await remote.ReadStateAsync(saveSet.GameId,CancellationToken.None);}catch{return null;}
        if(string.IsNullOrWhiteSpace(current?.CurrentCommitId)||string.IsNullOrWhiteSpace(operation.CommitId)||current.CurrentCommitId==operation.CommitId)return null;
        try
        {
            var commits=await remote.ListCommitsAsync(saveSet.GameId,CancellationToken.None);
            var own=commits.SingleOrDefault(value=>value.CommitId==operation.CommitId);
            if(current.GameId==saveSet.GameId&&current.SaveSetId==saveSet.Id&&own is not null&&own.GameId==saveSet.GameId&&own.SaveSetId==saveSet.Id&&own.PackageId==operation.PackageId&&own.OperationId==operation.OperationId&&GetAuthoritativeCurrent(commits,current) is not null&&IsDescendantOrSame(current.CurrentCommitId,operation.CommitId,commits))
            {
                operation.Stage=CloudOperationStage.Interrupted;operation.Error=null;await PersistRemoteCheckpointAsync(operation,CancellationToken.None);
                await repairRetries.ResetAsync("queue:"+operation.OperationId);await FinishQueuedSessionAsync(sessionId,CloudEngineState.PackagePending,CancellationToken.None);await KeepQueuedSaveSetAsync(saveSet.Id,CancellationToken.None);
                return new(true,CloudEngineState.PackagePending,"La publicación ya está integrada en otro equipo; se reconciliará sin sustituir su versión más reciente.",true,operation.CommitId,operation.PackageId);
            }
        }
        catch(Exception error)when(error is not OperationCanceledException){return null;}
        await PreserveQueuedConflictAsync(saveSet.Id,operation.BaseCommitId??"initial",operation.CommitId,current.CurrentCommitId,operation.PackageId,CancellationToken.None);
        operation.Stage=CloudOperationStage.Blocked;operation.Error=ConflictMessage(operation.BaseCommitId,operation.CommitId,current.CurrentCommitId);
        await PersistRemoteCheckpointAsync(operation,CancellationToken.None);await FinishQueuedSessionAsync(sessionId,CloudEngineState.Conflict,CancellationToken.None);transfers?.Fail(operation.OperationId,operation.Error);
        return Fail(CloudEngineState.Conflict,operation.Error,true,operation.CommitId,operation.PackageId);
    }

    public async Task<CloudEngineResult> RegisterDirectLaunchAsync(Guid gameId,string? processPath=null,int? processId=null,DateTimeOffset? processStartUtc=null,CancellationToken ct = default)
    {
        var saveSet = await repository.GetSaveSetAsync(gameId, paths.CurrentDeviceId, ct);
        if (saveSet is null || saveSet.Sources.Count != 1 || !saveSet.HasValidLocalCopy) return Fail(CloudEngineState.NeedsAttention, "La apertura directa se detectó, pero no existe una copia local verificada.");
        await using var gate = await AcquireAsync(saveSet.Id, ct);
        if (gate is null) return Fail(CloudEngineState.NeedsAttention, "Ya hay otra operación para este juego.");
        saveSet=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct)??saveSet;
        if(saveSet.PathMigrationOperationId.HasValue)return Fail(CloudEngineState.NeedsAttention,"La migración de la carpeta de partidas está pendiente.");
        if (saveSet.State == CloudEngineState.Playing && saveSet.ActiveSessionId.HasValue)
        {
            var existing=await journals.ReadSessionAsync(saveSet.ActiveSessionId.Value,ct);
            if(processId is >0&&existing is not null&&!SessionProcessMayStillBeRunning(existing))await UpdateSessionProcessAsync(gameId,saveSet.ActiveSessionId.Value,"DirectExe",processPath,processId,processStartUtc,ct);
            return new(true, CloudEngineState.Playing, "La sesión directa ya estaba registrada.", true, saveSet.BaseCommitId);
        }
        var journal = new CloudSessionJournal { GameId = gameId, SaveSetId = saveSet.Id, DeviceId = paths.CurrentDeviceId, BaseCommitId = saveSet.BaseCommitId, State = CloudEngineState.Playing,LaunchOrigin="DirectExe",MainProcessPath=processPath,MainProcessId=processId,ProcessStartUtc=processStartUtc };
        var preSession=Path.Combine(paths.CloudGamesDirectory,gameId.ToString("N"),"Snapshots","PreSession",journal.SessionId.ToString("N"));
        try{journal.BaseManifestHash=(await snapshots.CreateAsync(saveSet.Sources[0].ActivePath,preSession,2,TimeSpan.FromMilliseconds(25),ct)).ContentHash;}catch(Exception ex)when(ex is IOException or TimeoutException or UnauthorizedAccessException or InvalidDataException){journal.WasInterrupted=true;}
        await journals.WriteSessionAsync(journal, ct);
        await repository.UpsertSessionAsync(journal, ct);
        saveSet.ActiveSessionId = journal.SessionId;
        saveSet.State = CloudEngineState.Playing;
        saveSet.HasLocalChanges = true;
        await repository.UpsertSaveSetAsync(saveSet, ct);
        try { await remote.WriteLeaseAsync(new SessionLease { SessionId = journal.SessionId, GameId = gameId, SaveSetId = saveSet.Id, DeviceId = paths.CurrentDeviceId, BaseCommitId = saveSet.BaseCommitId, StartedUtc = journal.StartedUtc, ExpiresUtc = DateTimeOffset.UtcNow + leaseDuration }, ct); }
        catch (Exception ex) when (IsOffline(ex)) { }
        await AuditAsync("DirectGameLaunchDetected", saveSet, "DirectLaunch", "ProtectedBestEffort", "El juego ya estaba activo: no se descargó, sustituyó ni escaneó ActiveSave.", ct);
        return new(true, CloudEngineState.Playing, "Apertura directa protegida en modo best-effort.", true, saveSet.BaseCommitId);
    }

    // Keeps this device's remote "Playing" lease alive while the game process runs. It never creates a lease
    // (offline/local-only sessions have none) and never touches another device's or another session's lease.
    public async Task<bool> RenewSessionLeaseAsync(Guid gameId,Guid sessionId,CancellationToken ct=default)
    {
        try
        {
            var saveSet=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct);
            if(saveSet is null||saveSet.ActiveSessionId!=sessionId||saveSet.State!=CloudEngineState.Playing)return false;
            var lease=await remote.ReadLeaseAsync(gameId,ct);
            if(lease is null||lease.GameId!=gameId||lease.SaveSetId!=saveSet.Id||lease.DeviceId!=paths.CurrentDeviceId||lease.SessionId!=sessionId||lease.State!="Playing")return false;
            lease.ExpiresUtc=DateTimeOffset.UtcNow+leaseDuration;
            await remote.WriteLeaseAsync(lease,ct);return true;
        }
        catch(Exception ex)when(ex is not OperationCanceledException){return false;}
    }

    public async Task UpdateSessionProcessAsync(Guid gameId,Guid sessionId,string launchOrigin,string? processPath,int? processId,DateTimeOffset? processStartUtc,CancellationToken ct=default)
    {
        var saveSet=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct);if(saveSet?.ActiveSessionId!=sessionId)return;var journal=await journals.ReadSessionAsync(sessionId,ct);if(journal is null)return;journal.LaunchOrigin=launchOrigin;journal.MainProcessPath=processPath;journal.MainProcessId=processId;journal.ProcessStartUtc=processStartUtc;await journals.WriteSessionAsync(journal,ct);await repository.UpsertSessionAsync(journal,ct);
    }

    public async Task<CloudEngineResult> ResolveConflictAsync(Guid conflictId, string chosenCommitId, CancellationToken ct = default)
    {
        using var power=LinkPowerCycle(ct);ct=power.Token;ct.ThrowIfCancellationRequested();
        var conflict = await repository.GetConflictAsync(conflictId, ct);
        if (conflict is null || conflict.ResolvedUtc.HasValue) return Fail(CloudEngineState.NeedsAttention, "El conflicto no existe o ya fue resuelto.");
        var saveSet = await repository.GetSaveSetAsync(conflict.GameId, paths.CurrentDeviceId, ct);
        if (saveSet is null || await HasActiveDecisionSessionAsync(saveSet,ct)) return Fail(CloudEngineState.NeedsAttention, "No se puede resolver mientras el juego está activo.");
        if(saveSet.PathMigrationOperationId.HasValue)return Fail(CloudEngineState.NeedsAttention,"La migración de la carpeta de partidas está pendiente.");
        await using var gate = await AcquireForRepairAsync(saveSet.Id, ct);
        if (gate is null) return Fail(CloudEngineState.NeedsAttention, "La reparación se canceló antes de alcanzar un punto seguro.");
        saveSet=await repository.GetSaveSetAsync(conflict.GameId,paths.CurrentDeviceId,ct)??saveSet;
        if(await HasActiveDecisionSessionAsync(saveSet,ct))return Fail(CloudEngineState.NeedsAttention,"La partida cambió durante la selección; se conserva la sesión activa.");
        saveSet.ActiveSessionId=null;
        conflict=await repository.GetConflictAsync(conflictId,ct);
        if(conflict is null||conflict.ResolvedUtc.HasValue)return Fail(CloudEngineState.NeedsAttention,"El conflicto ya no está pendiente.");
        if(saveSet.PathMigrationOperationId.HasValue)return Fail(CloudEngineState.NeedsAttention,"La migración de la carpeta de partidas está pendiente.");
        var commits = await remote.ListCommitsAsync(conflict.GameId, ct);
        var publicationBase=await remote.ReadStateAsync(saveSet.GameId,ct);
        var chosen = commits.SingleOrDefault(value => value.CommitId == chosenCommitId);
        if (chosen is null || chosenCommitId != conflict.LocalCommitId && chosenCommitId != conflict.RemoteCommitId) return Fail(CloudEngineState.NeedsAttention, "La rama elegida no pertenece al conflicto.");
        IReadOnlyList<string> observedHeads=string.IsNullOrWhiteSpace(publicationBase?.CurrentCommitId)
            ?RemoteGraphResult.Build(commits).Tips.Select(value=>value.CommitId).ToArray():[publicationBase.CurrentCommitId!];
        if(observedHeads.Any(head=>!IsDescendantOrSame(conflict.LocalCommitId,head,commits)&&!IsDescendantOrSame(conflict.RemoteCommitId,head,commits)))
            return Fail(CloudEngineState.Conflict,"La nube avanzó desde la revisión del conflicto; se conservan las partidas y debe revisarse el avance nuevo antes de elegir.",false,conflict.LocalCommitId,saveSet.CurrentPackageId,conflictId);
        foreach(var branch in commits.Where(v=>v.CommitId==conflict.LocalCommitId||v.CommitId==conflict.RemoteCommitId))await ProtectCommitAsync(saveSet,branch,ct);
        if(Directory.Exists(saveSet.Sources.Single().ActivePath))await protectedHistory.PreserveCurrentAsync(saveSet,paths.CurrentDeviceId,saveSet.Sources.Single().ActivePath,snapshots,ct);
        if (saveSet.CurrentCommitId != chosen.CommitId)
        {
            saveSet.HasLocalChanges = false;
            // Applying the user's chosen remote branch is an explicit safe transition from
            // Conflict through Synced to DownloadPending; LocalReady cannot download.
            saveSet.State = CloudEngineState.Synced;
            await ApplyRemoteAsync(saveSet, chosen, ct);
        }
        saveSet.ManualRecoveryPending=true;saveSet.ManualRecoveryMessage="La copia auxiliar debe verificarse para la versión elegida.";
        await repository.UpsertSaveSetAsync(saveSet,ct);
        var operation = Guid.NewGuid();
        var transferName=games is null?"Juego":(await games.GetAsync(saveSet.GameId,ct))?.Name??"Juego";
        transfers?.StartOrUpdate(operation,saveSet.GameId,transferName,"Resolución de conflicto",TransferStage.Preparing);
        var resolution = new RemoteCommit
        {
            CommitId = Guid.NewGuid().ToString("N"),
            ParentCommitId = chosen.CommitId,
            ContentCommitId = chosen.ContentCommitId ?? chosen.CommitId,
            SupersedesCommitIds = commits.Where(value => value.CommitId != chosen.CommitId && (value.CommitId == conflict.LocalCommitId || value.CommitId == conflict.RemoteCommitId)).Select(value => value.CommitId).ToList(),
            PackageId = chosen.PackageId,
            PackageHash = chosen.PackageHash,
            ManifestHash = chosen.ManifestHash,
            GameId = chosen.GameId,
            SaveSetId = chosen.SaveSetId,
            DeviceId = paths.CurrentDeviceId,
            OperationId = operation,
            FileCount = chosen.FileCount,
            TotalBytes = chosen.TotalBytes,
            CreatedUtc = DateTimeOffset.UtcNow
        };
        try
        {
            transfers?.Report(operation,TransferStage.Uploading);
            await remote.PutCommitAsync(resolution, ct);
            await repository.UpsertCommitAsync(resolution, ct);
            transfers?.Report(operation,TransferStage.Verifying);
            await remote.WriteStateAsync(new RemoteCloudState { Revision=publicationBase?.Revision,SchemaVersion=2,GameId = saveSet.GameId, SaveSetId = saveSet.Id, CurrentCommitId = resolution.CommitId, CurrentPackageId = resolution.PackageId, PreviousCommitId = chosen.CommitId, PreviousPackageId = chosen.PackageId, OperationId = operation, Sequence = (publicationBase?.Sequence??0)+1,HistoryAuditedThrough=publicationBase?.HistoryAuditedThrough,HistoryAuditTarget=resolution.CommitId,HistoryAuditState=HistoryAuditStage.Pending,UpdatedUtc = DateTimeOffset.UtcNow }, ct);
        }
        catch (OperationCanceledException)
        {
            transfers?.Cancel(operation);
            throw;
        }
        catch (Exception ex)
        {
            transfers?.Fail(operation,ex.Message,IsOffline(ex));
            return Fail(CloudEngineState.Conflict,"No se pudo terminar la resolución: "+ex.Message,false,conflict.LocalCommitId,chosen.PackageId,conflictId);
        }
        saveSet.BaseCommitId = saveSet.CurrentCommitId = resolution.CommitId;
        saveSet.PreviousPackageId = saveSet.CurrentPackageId;
        saveSet.CurrentPackageId = resolution.PackageId;
        saveSet.HasLocalChanges = false;
        saveSet.State = CloudEngineState.Synced;
        saveSet.RemoteProtocolVersion=RemoteProtocolVersion.ResilientPackageV2;saveSet.LegacyMigrationState=LegacyMigrationState.ResilientActive;saveSet.ResilientActivationVerified=true;
        conflict.DiscardedCommitId=chosenCommitId==conflict.LocalCommitId?conflict.RemoteCommitId:conflict.LocalCommitId;conflict.RecoveryRetainedUtc=DateTimeOffset.UtcNow;conflict.ResolvedUtc = DateTimeOffset.UtcNow;
        await repository.UpsertConflictAsync(conflict, ct);
        await repository.UpsertSaveSetAsync(saveSet, ct);
        // Old blocked attempts are historical evidence, not a live transfer after a
        // successful explicit decision.  Remove them from the in-memory center now.
        foreach(var old in commits.Where(value=>value.CommitId==conflict.LocalCommitId||value.CommitId==conflict.RemoteCommitId))transfers?.Clear(old.OperationId);
        transfers?.Complete(operation);
        await AuditAsync("CloudConflictResolved", saveSet, "ResolveConflict", "Completed", "Se eligió una rama explícitamente; la otra permanece como commit inmutable.", ct);
        return new(true, CloudEngineState.Synced, "Avance elegido y partida protegida; la otra rama se conserva.", true, resolution.CommitId, resolution.PackageId, conflictId);
    }

    public async Task<CloudConflictReview?> ReviewConflictAsync(Guid conflictId,CancellationToken ct=default)
    {
        var conflict=await repository.GetConflictAsync(conflictId,ct);if(conflict is null||conflict.ResolvedUtc.HasValue)return null;
        var saveSet=await repository.GetSaveSetAsync(conflict.GameId,paths.CurrentDeviceId,ct);if(saveSet is null||saveSet.Sources.Count!=1)return null;
        var commits=await remote.ListCommitsAsync(conflict.GameId,ct);var local=commits.SingleOrDefault(value=>value.CommitId==conflict.LocalCommitId);var remoteCommit=commits.SingleOrDefault(value=>value.CommitId==conflict.RemoteCommitId);
        if(local is null||remoteCommit is null)return null;
        var left=await ReadCanonicalPayloadAsync(saveSet,local.PackageId,ct);var right=await ReadCanonicalPayloadAsync(saveSet,remoteCommit.PackageId,ct);
        var differences=PayloadDifferences(left.Entries,right.Entries);
        return new(conflict.ConflictId,conflict.GameId,conflict.BaseCommitId,ToReview(local,left),ToReview(remoteCommit,right),differences);
    }

    public async Task<CloudEngineResult> AutoResolveSyntheticConflictAsync(Guid conflictId,CancellationToken ct=default)
    {
        using var power=LinkPowerCycle(ct);ct=power.Token;ct.ThrowIfCancellationRequested();
        var conflict=await repository.GetConflictAsync(conflictId,ct);var saveSet=conflict is null?null:await repository.GetSaveSetAsync(conflict.GameId,paths.CurrentDeviceId,ct);
        if(conflict is null||saveSet is null||await HasActiveDecisionSessionAsync(saveSet,ct))return Fail(CloudEngineState.NeedsAttention,"No se puede corregir mientras el juego está activo.",conflictId:conflictId);
        if(saveSet.PathMigrationOperationId.HasValue)return Fail(CloudEngineState.NeedsAttention,"La migración de la carpeta de partidas está pendiente.");
        await using var gate=await AcquireForRepairAsync(saveSet.Id,ct);if(gate is null)return Fail(CloudEngineState.NeedsAttention,"La operación anterior no terminó a tiempo. La reparación sigue disponible para reintentar sin perder ninguna rama.",conflictId:conflictId);
        saveSet=await repository.GetSaveSetAsync(conflict.GameId,paths.CurrentDeviceId,ct)??saveSet;
        if(await HasActiveDecisionSessionAsync(saveSet,ct))return Fail(CloudEngineState.NeedsAttention,"La partida cambió durante la selección; se conserva la sesión activa.",conflictId:conflictId);
        saveSet.ActiveSessionId=null;
        if(saveSet.PathMigrationOperationId.HasValue)return Fail(CloudEngineState.NeedsAttention,"La migración de la carpeta de partidas está pendiente.");
        return await AutoResolveSyntheticConflictLockedAsync(conflict,saveSet,ct);
    }

    private async Task<CloudEngineResult> AutoResolveSyntheticConflictLockedAsync(CloudConflict conflict,GameSaveSet saveSet,CancellationToken ct)
    {
        var review=await ReviewConflictAsync(conflict.ConflictId,ct);if(review is null)return Fail(CloudEngineState.NeedsAttention,"No se pudo leer el conflicto de partidas.",conflictId:conflict.ConflictId);
        if(!review.PayloadsEqual)return Fail(CloudEngineState.Conflict,"Las partidas contienen archivos distintos y requieren elegir una rama.",conflictId:conflict.ConflictId);
        var commits=await remote.ListCommitsAsync(conflict.GameId,ct);var local=commits.SingleOrDefault(value=>value.CommitId==conflict.LocalCommitId);var remoteCommit=commits.SingleOrDefault(value=>value.CommitId==conflict.RemoteCommitId);
        if(local is null||remoteCommit is null)return Fail(CloudEngineState.NeedsAttention,"Una rama del conflicto ya no está disponible.",conflictId:conflict.ConflictId);
        var state=await remote.ReadStateAsync(conflict.GameId,ct);if(state is null)return Fail(CloudEngineState.NeedsAttention,"No existe un estado remoto válido para reconciliar el conflicto.",conflictId:conflict.ConflictId);
        if(state.GameId!=saveSet.GameId||state.SaveSetId!=saveSet.Id||GetAuthoritativeCurrent(commits,state) is null||!IsDescendantOrSame(local.CommitId,state.CurrentCommitId,commits)&&!IsDescendantOrSame(remoteCommit.CommitId,state.CurrentCommitId,commits))
            return Fail(CloudEngineState.Conflict,"La nube avanzó después de revisar las ramas; se conserva la nueva versión antes de reconciliar el conflicto.",conflictId:conflict.ConflictId);
        var operation=Guid.NewGuid();var resolution=new RemoteCommit{CommitId=Guid.NewGuid().ToString("N"),ParentCommitId=remoteCommit.CommitId,ContentCommitId=remoteCommit.ContentCommitId??remoteCommit.CommitId,SupersedesCommitIds=[local.CommitId],PackageId=remoteCommit.PackageId,PackageHash=remoteCommit.PackageHash,ManifestHash=remoteCommit.ManifestHash,GameId=remoteCommit.GameId,SaveSetId=remoteCommit.SaveSetId,DeviceId=paths.CurrentDeviceId,OperationId=operation,FileCount=remoteCommit.FileCount,TotalBytes=remoteCommit.TotalBytes,CreatedUtc=DateTimeOffset.UtcNow};
        var transferName=games is null?"Juego":(await games.GetAsync(saveSet.GameId,ct))?.Name??"Juego";transfers?.StartOrUpdate(operation,saveSet.GameId,transferName,"Current / Previous",TransferStage.Preparing);
        try
        {
            transfers?.Report(operation,TransferStage.Uploading);await remote.PutCommitAsync(resolution,ct);await repository.UpsertCommitAsync(resolution,ct);transfers?.Report(operation,TransferStage.Verifying);await remote.WriteStateAsync(new RemoteCloudState{Revision=state.Revision,SchemaVersion=2,GameId=saveSet.GameId,SaveSetId=saveSet.Id,CurrentCommitId=resolution.CommitId,CurrentPackageId=resolution.PackageId,PreviousCommitId=remoteCommit.CommitId,PreviousPackageId=remoteCommit.PackageId,OperationId=operation,Sequence=state.Sequence+1,HistoryAuditedThrough=state.HistoryAuditedThrough,HistoryAuditTarget=resolution.CommitId,HistoryAuditState=HistoryAuditStage.Pending,UpdatedUtc=DateTimeOffset.UtcNow},ct);
        }
        catch(Exception ex) when(ex is not OperationCanceledException)
        {
            transfers?.Fail(operation,ex.Message);throw;
        }
        saveSet.BaseCommitId=saveSet.CurrentCommitId=resolution.CommitId;saveSet.PreviousPackageId=remoteCommit.PackageId;saveSet.CurrentPackageId=remoteCommit.PackageId;saveSet.HasLocalChanges=false;saveSet.HasValidLocalCopy=true;saveSet.ActiveSessionId=null;saveSet.RemoteRepairPending=false;saveSet.RemoteRepairMessage=null;saveSet.State=CloudEngineState.Synced;saveSet.ResilientActivationVerified=true;
        conflict.DiscardedCommitId=local.CommitId;conflict.RecoveryRetainedUtc=DateTimeOffset.UtcNow;conflict.RecoveryReason="Ramas con payload canónico idéntico reconciliadas sin sustituir archivos de partida.";conflict.ResolvedUtc=DateTimeOffset.UtcNow;
        await repository.UpsertConflictAsync(conflict,ct);await repository.UpsertSaveSetAsync(saveSet,ct);transfers?.Clear(local.OperationId);transfers?.Clear(remoteCommit.OperationId);transfers?.Complete(operation);
        await AuditAsync("SyntheticCloudConflictResolved",saveSet,"ResolveConflict","Completed","Las ramas tenían el mismo árbol y hashes de partidas; se conservan como historia inmutable.",ct);
        return new(true,CloudEngineState.Synced,"Conflicto sintético corregido: ambas ramas contenían la misma partida.",true,resolution.CommitId,resolution.PackageId,conflict.ConflictId);
    }

    public async Task<CloudEngineResult> RestoreConflictRecoveryAsync(Guid conflictId,CancellationToken ct=default)
    {
        using var power=LinkPowerCycle(ct);ct=power.Token;ct.ThrowIfCancellationRequested();
        var conflict=await repository.GetConflictAsync(conflictId,ct);if(conflict?.ResolvedUtc is null||string.IsNullOrWhiteSpace(conflict.DiscardedCommitId))return Fail(CloudEngineState.NeedsAttention,"No existe una copia de recuperación restaurable.");
        var saveSet=await repository.GetSaveSetAsync(conflict.GameId,paths.CurrentDeviceId,ct);if(saveSet is null||await HasActiveDecisionSessionAsync(saveSet,ct))return Fail(CloudEngineState.NeedsAttention,"Cierra el juego antes de restaurar esta partida.");
        if(saveSet.PathMigrationOperationId.HasValue)return Fail(CloudEngineState.NeedsAttention,"La migración de la carpeta de partidas está pendiente.");
        await using var gate=await AcquireAsync(saveSet.Id,ct);if(gate is null)return Fail(CloudEngineState.NeedsAttention,"Ya hay otra operación para este juego.");
        saveSet=await repository.GetSaveSetAsync(conflict.GameId,paths.CurrentDeviceId,ct)??saveSet;
        if(await HasActiveDecisionSessionAsync(saveSet,ct))return Fail(CloudEngineState.NeedsAttention,"La partida cambió durante la selección; se conserva la sesión activa.");
        saveSet.ActiveSessionId=null;
        var latestConflict=await repository.GetConflictAsync(conflictId,ct);
        if(latestConflict?.ResolvedUtc is null||latestConflict.DiscardedCommitId!=conflict.DiscardedCommitId)return Fail(CloudEngineState.NeedsAttention,"La copia de recuperación cambió durante la selección.");
        if(saveSet.PathMigrationOperationId.HasValue)return Fail(CloudEngineState.NeedsAttention,"La migración de la carpeta de partidas está pendiente.");
        var commits=await remote.ListCommitsAsync(conflict.GameId,ct);var restored=commits.SingleOrDefault(value=>value.CommitId==conflict.DiscardedCommitId);if(restored is null)return Fail(CloudEngineState.NeedsAttention,"La copia de recuperación ya no está disponible.");
        await ProtectCommitAsync(saveSet,restored,ct);
        return await RestoreVersionLockedAsync(saveSet,restored,conflictId,ct);
    }

    public async Task<IReadOnlyList<ProtectedSaveVersion>> ListProtectedVersionsAsync(Guid gameId,CancellationToken ct=default)
    {
        try{return await protectedHistory.ListAsync(gameId,ct);}
        catch(Exception ex)when(IsHistoryDamage(ex))
        {
            var set=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct);if(set is null)throw;
            await using var gate=await AcquireAsync(set.Id,ct);
            set=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct)??set;
            await RepairProtectedHistoryAsync(set,null,true,ct);return await protectedHistory.ListAsync(gameId,ct);
        }
    }
    public async Task<CloudEngineResult> RestoreProtectedVersionAsync(Guid gameId,string versionId,CancellationToken ct=default)
    {
        using var power=LinkPowerCycle(ct);ct=power.Token;
        var saveSet=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct);
        if(saveSet is null||saveSet.ActiveSessionId.HasValue||saveSet.State==CloudEngineState.Playing||saveSet.PathMigrationOperationId.HasValue)return Fail(CloudEngineState.NeedsAttention,"Cierra el juego y termina cualquier migración antes de restaurar.");
        await using var gate=await AcquireForRepairAsync(saveSet.Id,ct);if(gate is null)return Fail(CloudEngineState.NeedsAttention,"Hay una operación pendiente.");
        saveSet=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct)??saveSet;
        if(saveSet.ActiveSessionId.HasValue||saveSet.State==CloudEngineState.Playing||saveSet.PathMigrationOperationId.HasValue)return Fail(CloudEngineState.NeedsAttention,"La partida cambió durante la selección.");
        if((await repository.GetOpenConflictsAsync(gameId,ct)).Count>0)return Fail(CloudEngineState.Conflict,"Hay un conflicto pendiente: conserva ambas ramas y resuelve primero esa decisión.");
        IReadOnlyList<ProtectedSaveVersion> versions;
        try{versions=await protectedHistory.ListAsync(gameId,ct);}
        catch(Exception ex)when(IsHistoryDamage(ex)){await RepairProtectedHistoryAsync(saveSet,null,true,ct);versions=await protectedHistory.ListAsync(gameId,ct);}
        var version=versions.SingleOrDefault(v=>v.Id==versionId&&v.SaveSetId==saveSet.Id)??throw new InvalidDataException("Versión protegida inexistente.");
        var validation=await packages.ValidateAsync(version.BlobPath,gameId,saveSet.Id,ct);var m=validation.Manifest;
        var record=new SavePackageRecord{PackageId=m.PackageId,GameId=gameId,SaveSetId=saveSet.Id,DeviceId=m.DeviceId,OperationId=m.OperationId,CommitId=m.CommitId,LocalPath=version.BlobPath,PackageHash=validation.PackageHash,ManifestHash=m.ManifestHash,Size=validation.PackageSize,Verified=true,CreatedUtc=m.CreatedUtc};
        // The original immutable package remains independently recoverable locally.
        await remote.PutPackageAsync(record,ct);
        var restored=new RemoteCommit{CommitId=m.CommitId,PackageId=m.PackageId,GameId=gameId,SaveSetId=saveSet.Id,DeviceId=m.DeviceId,OperationId=m.OperationId,PackageHash=validation.PackageHash,ManifestHash=m.ManifestHash,FileCount=m.FileCount,TotalBytes=m.TotalBytes,CreatedUtc=m.CreatedUtc};
        return await RestoreVersionLockedAsync(saveSet,restored,null,ct);
    }

    private async Task<CloudEngineResult> RestoreVersionLockedAsync(GameSaveSet saveSet,RemoteCommit restored,Guid? conflictId,CancellationToken ct)
    {
        var prior=await remote.ReadStateAsync(saveSet.GameId,ct);
        if(prior is null||prior.GameId!=saveSet.GameId||prior.SaveSetId!=saveSet.Id||prior.CurrentCommitId!=saveSet.CurrentCommitId)
            return Fail(CloudEngineState.Conflict,"La nube cambió en otro equipo; revisa la versión actual antes de restaurar una anterior.",conflictId:conflictId);
        var previousCommit=saveSet.CurrentCommitId;var previousPackage=saveSet.CurrentPackageId;saveSet.HasLocalChanges=false;saveSet.State=CloudEngineState.Synced;
        saveSet.ManualRecoveryPending=true;saveSet.ManualRecoveryMessage="La copia auxiliar debe verificarse para la versión restaurada.";
        await ApplyRemoteAsync(saveSet,restored,ct);
        var operation=Guid.NewGuid();var commit=new RemoteCommit{CommitId=Guid.NewGuid().ToString("N"),ParentCommitId=previousCommit,ContentCommitId=restored.ContentCommitId??restored.CommitId,SupersedesCommitIds=string.IsNullOrWhiteSpace(previousCommit)?[]:[previousCommit],PackageId=restored.PackageId,PackageHash=restored.PackageHash,ManifestHash=restored.ManifestHash,GameId=restored.GameId,SaveSetId=restored.SaveSetId,DeviceId=paths.CurrentDeviceId,OperationId=operation,FileCount=restored.FileCount,TotalBytes=restored.TotalBytes,CreatedUtc=DateTimeOffset.UtcNow};
        await remote.PutCommitAsync(commit,ct);await repository.UpsertCommitAsync(commit,ct);await remote.WriteStateAsync(new RemoteCloudState{Revision=prior?.Revision,SchemaVersion=2,GameId=saveSet.GameId,SaveSetId=saveSet.Id,CurrentCommitId=commit.CommitId,CurrentPackageId=commit.PackageId,PreviousCommitId=previousCommit,PreviousPackageId=previousPackage,OperationId=operation,Sequence=(prior?.Sequence??0)+1,HistoryAuditedThrough=prior?.HistoryAuditedThrough,HistoryAuditTarget=commit.CommitId,HistoryAuditState=HistoryAuditStage.Pending,UpdatedUtc=DateTimeOffset.UtcNow},ct);
        saveSet.BaseCommitId=saveSet.CurrentCommitId=commit.CommitId;saveSet.PreviousPackageId=previousPackage;saveSet.CurrentPackageId=commit.PackageId;saveSet.State=CloudEngineState.Synced;await repository.UpsertSaveSetAsync(saveSet,ct);await AuditAsync("ConflictRecoveryRestored",saveSet,"RestoreConflictRecovery","Completed","La variante descartada se restauró como una versión nueva; la partida sustituida permanece inmutable.",ct);return new(true,CloudEngineState.Synced,"Copia de recuperación restaurada como una nueva versión.",true,commit.CommitId,commit.PackageId,conflictId);
    }

    private async Task<CloudEngineResult> BeginSessionAsync(GameSaveSet saveSet, bool offline, CancellationToken ct,bool localOnly=false,string? baseManifestHash=null)
    {
        if(saveSet.PathMigrationOperationId.HasValue)return Fail(CloudEngineState.NeedsAttention,"La migración de la carpeta de partidas está pendiente.");
        var journal = new CloudSessionJournal { GameId = saveSet.GameId, SaveSetId = saveSet.Id, DeviceId = paths.CurrentDeviceId, BaseCommitId = (saveSet.HasLocalChanges?saveSet.LocalHeadCommitId:null)??saveSet.BaseCommitId, State = CloudEngineState.Playing,LaunchOrigin="GameSyncHub",WasOffline=offline };
        var preSession = Path.Combine(paths.CloudGamesDirectory, saveSet.GameId.ToString("N"), "Snapshots", "PreSession", journal.SessionId.ToString("N"));
        var snapshot = await snapshots.CreateAsync(saveSet.Sources[0].ActivePath, preSession, 2, TimeSpan.FromMilliseconds(25), ct);
        if(baseManifestHash is null&&!string.IsNullOrWhiteSpace(journal.BaseCommitId))
        {
            var baseCommit=await repository.GetCommitAsync(journal.BaseCommitId,ct);
            var localBase=await repository.GetPackageAsync(baseCommit?.PackageId??(saveSet.HasLocalChanges?saveSet.LocalHeadPackageId:null)??saveSet.CurrentPackageId??"",ct);
            try
            {
                if((localBase is not{Verified:true}||!File.Exists(localBase.LocalPath))&&baseCommit is not null)
                    localBase=await protectedHistory.FindVerifiedPackageAsync(saveSet.GameId,saveSet.Id,baseCommit.PackageHash,ct);
                if(localBase is{Verified:true}&&File.Exists(localBase.LocalPath))
                {
                    var verified=await packages.ValidateAsync(localBase.LocalPath,saveSet.GameId,saveSet.Id,ct);
                    if(verified.PackageHash!=localBase.PackageHash||verified.Manifest.CommitId!=(baseCommit?.ContentCommitId??journal.BaseCommitId))throw new InvalidDataException("La base local no coincide con su versión publicada.");
                    baseManifestHash=ManifestContentHash(verified.Manifest);
                }
            }
            catch(Exception ex)when(IsHistoryDamage(ex)&&baseCommit is not null)
            {
                await RepairProtectedHistoryAsync(saveSet,[baseCommit],!offline,ct);
                localBase=await protectedHistory.FindVerifiedPackageAsync(saveSet.GameId,saveSet.Id,baseCommit.PackageHash,ct)??throw new InvalidDataException("No existe una copia exacta de la base local.");
                var verified=await packages.ValidateAsync(localBase.LocalPath,saveSet.GameId,saveSet.Id,ct);
                if(verified.PackageHash!=baseCommit.PackageHash||verified.Manifest.CommitId!=(baseCommit.ContentCommitId??baseCommit.CommitId))throw new InvalidDataException("La base recuperada no coincide con su versión publicada.");
                baseManifestHash=ManifestContentHash(verified.Manifest);
            }
        }
        journal.BaseManifestHash = baseManifestHash??snapshot.ContentHash;
        await journals.WriteSessionAsync(journal, ct);
        await repository.UpsertSessionAsync(journal, ct);
        saveSet.ActiveSessionId = journal.SessionId;
        saveSet.State = CloudEngineState.Playing;
        await repository.UpsertSaveSetAsync(saveSet, ct);
        if (!offline&&!localOnly)
        {
            await remote.WriteLeaseAsync(new SessionLease { SessionId = journal.SessionId, GameId = saveSet.GameId, SaveSetId = saveSet.Id, DeviceId = paths.CurrentDeviceId, BaseCommitId = journal.BaseCommitId, StartedUtc = journal.StartedUtc, ExpiresUtc = DateTimeOffset.UtcNow + leaseDuration }, ct);
        }
        await AuditAsync(offline ? "CloudSessionPreparedOffline" : "CloudSessionPrepared", saveSet, "Preflight", offline ? "Offline" : "Completed", "Partida local preparada sin sobrescrituras.", ct);
        return new(true, offline ? CloudEngineState.OfflinePending : saveSet.State, offline ? "Sin conexión; la copia local está protegida." : "Partida preparada.", true, saveSet.BaseCommitId);
    }

    private sealed class HistoryRecoveryBlockedException(string message,Exception inner):IOException(message,inner);
    private static bool IsHistoryDamage(Exception error)=>error is InvalidDataException or JsonException or FileNotFoundException;
    private static bool IsHistoryRecoveryPending(GameSaveSet set)=>set.ProtectedHistoryRecoveryPending;
    private async Task ClearRecoveredHistoryPendingAsync(GameSaveSet set,CancellationToken ct)
    {
        if(!IsHistoryRecoveryPending(set))return;
        set.ProtectedHistoryRecoveryPending=false;set.ProtectedHistoryRecoveryMessage=null;
        await repository.UpsertSaveSetAsync(set,ct);
    }
    private async Task<bool> RepairProtectedHistoryAsync(GameSaveSet set,IReadOnlyList<RemoteCommit>? known,bool allowRemote,CancellationToken ct)
    {
        var problems=await protectedHistory.InspectCorruptionAsync(set.GameId,set.Id,ct);
        if(problems.Count==0){await ClearRecoveredHistoryPendingAsync(set,ct);return false;}
        try
        {
            var commits=known??[];
            if(allowRemote)
            {
                try{commits=commits.Concat(await remote.ListCommitsAsync(set.GameId,ct)).DistinctBy(c=>c.CommitId).ToArray();}
                catch(Exception ex)when(IsOffline(ex)){allowRemote=false;}
            }
            var plan=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach(var problem in problems)
            {
                var matches=commits.Where(c=>c.GameId==set.GameId&&c.SaveSetId==set.Id&&(c.PackageId==problem.PackageId||c.PackageHash==problem.PackageHash)).DistinctBy(c=>c.PackageHash).ToArray();
                if(matches.Length!=1)throw new InvalidDataException("El historial no tiene una fuente de identidad inequívoca; se conservan todas las versiones.");
                var commit=matches[0];var source=await protectedHistory.VerifiedRecoverySourceAsync(set.GameId,set.Id,commit.PackageHash,ct);
                if(source is null)
                {
                    var local=await repository.GetPackageAsync(commit.PackageId,ct);
                    if(local is{Verified:true}&&File.Exists(local.LocalPath))
                    {
                        try{if((await packages.ValidateAsync(local.LocalPath,set.GameId,set.Id,ct)).PackageHash==commit.PackageHash)source=local.LocalPath;}
                        catch(Exception ex)when(IsHistoryDamage(ex)){}
                    }
                }
                if(source is null)
                {
                    if(!allowRemote)throw new IOException("El historial requiere una copia exacta que no está disponible sin conexión.");
                    source=Path.Combine(paths.CloudGamesDirectory,set.GameId.ToString("N"),"HistoryStaging",commit.PackageHash+".gshpack");Directory.CreateDirectory(Path.GetDirectoryName(source)!);
                    if(File.Exists(source)&&Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(source,ct)))!=commit.PackageHash)
                    {
                        var rejected=Path.Combine(Path.GetDirectoryName(source)!,"rejected-"+Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(source,ct)))+".gshpack");
                        if(!File.Exists(rejected))File.Move(source,rejected);else File.Delete(source);
                    }
                    if(!File.Exists(source))
                    {
                        await using var input=await remote.OpenPackageAsync(set.GameId,commit.PackageId,ct);
                        await using var output=new FileStream(source,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,FileOptions.WriteThrough);await input.CopyToAsync(output,ct);output.Flush(true);
                    }
                }
                var checkedPackage=await packages.ValidateAsync(source,set.GameId,set.Id,ct);
                if(checkedPackage.PackageHash!=commit.PackageHash||checkedPackage.Manifest.PackageId!=commit.PackageId||checkedPackage.Manifest.ManifestHash!=commit.ManifestHash||checkedPackage.Manifest.CommitId!=(commit.ContentCommitId??commit.CommitId))throw new InvalidDataException("La copia ofrecida no corresponde exactamente al historial; recuperación detenida.");
                plan[commit.PackageHash]=source;
            }
            // Keep a verified, independently recoverable package of the active bytes before
            // changing any historical storage. Content identity prevents duplicate backups.
            if(Directory.Exists(set.Sources.Single().ActivePath))
            {
                var hash=await snapshots.CalculateContentHashAsync(set.Sources[0].ActivePath,ct);
                var safety=Path.Combine(paths.CloudGamesDirectory,set.GameId.ToString("N"),"HistoryStaging","current-before-repair-"+hash);Directory.CreateDirectory(safety);
                var package=Path.Combine(safety,"current.gshpack");
                if(!File.Exists(package))
                {
                    var snapshot=Path.Combine(safety,"snapshot");
                    if(Directory.Exists(snapshot)&&await snapshots.CalculateContentHashAsync(snapshot,ct)!=hash)
                    {
                        var incompleteHash=await snapshots.CalculateContentHashAsync(snapshot,ct);var preserved=snapshot+".interrupted-"+incompleteHash;
                        if(!Directory.Exists(preserved))Directory.Move(snapshot,preserved);
                        else if(await snapshots.CalculateContentHashAsync(preserved,ct)==incompleteHash)Directory.Delete(snapshot,true);
                        else throw new IOException("El respaldo interrumpido ha cambiado; se conserva sin reemplazarlo.");
                    }
                    if(!Directory.Exists(snapshot))await snapshots.CreateAsync(set.Sources[0].ActivePath,snapshot,ct:ct);
                    if(await snapshots.CalculateContentHashAsync(snapshot,ct)!=hash)throw new IOException("La copia de protección interrumpida no coincide con la partida activa.");
                    await packages.CreateAsync(snapshot,package,set.GameId,set.Id,paths.CurrentDeviceId,set.CurrentCommitId,Guid.NewGuid(),ct:ct);
                }
                var verified=await packages.ValidateAsync(package,set.GameId,set.Id,ct);
                if(verified.Manifest.DeviceId!=paths.CurrentDeviceId||StableSnapshotService.CalculateManifestContentHash(verified.Manifest)!=hash)throw new IOException("La partida cambió durante su protección; reparación aplazada.");
            }
            foreach(var (hash,source) in plan)await protectedHistory.RepairPackageAsync(source,set.GameId,set.Id,hash,ct);
            if((await protectedHistory.InspectCorruptionAsync(set.GameId,set.Id,ct)).Count!=0)throw new InvalidDataException("Persisten referencias ambiguas en el historial; se conservan y requieren revisión.");
            await ClearRecoveredHistoryPendingAsync(set,ct);
            await AuditAsync("ProtectedHistoryRecovered",set,"HistoryRecovery","Verified","Historial reconstruido desde paquetes exactos; copias dañadas y partida activa conservadas.",ct);
            return true;
        }
        catch(Exception ex)when(ex is IOException or InvalidDataException or JsonException)
        {
            set.ProtectedHistoryRecoveryPending=true;set.ProtectedHistoryRecoveryMessage="Historial protegido pendiente de recuperación: "+ex.Message;
            await repository.UpsertSaveSetAsync(set,CancellationToken.None);
            throw new HistoryRecoveryBlockedException(set.ProtectedHistoryRecoveryMessage,ex);
        }
    }
    private async Task<ProtectedSaveVersion> ProtectCommitAsync(GameSaveSet saveSet,RemoteCommit commit,CancellationToken ct)
    {
        try{return await ProtectCommitCoreAsync(saveSet,commit,ct);}
        catch(Exception ex)when(IsHistoryDamage(ex))
        {
            if(!await RepairProtectedHistoryAsync(saveSet,[commit],true,ct))throw;
            return await ProtectCommitCoreAsync(saveSet,commit,ct);
        }
    }
    private async Task<ProtectedSaveVersion> ProtectCommitCoreAsync(GameSaveSet saveSet,RemoteCommit commit,CancellationToken ct)
    {
        var local=await repository.GetPackageAsync(commit.PackageId,ct);
        if(local is not{Verified:true}||!File.Exists(local.LocalPath))local=await protectedHistory.FindVerifiedPackageAsync(saveSet.GameId,saveSet.Id,commit.PackageHash,ct);
        if(local is not null)
        {
            var verified=await packages.ValidateAsync(local.LocalPath,saveSet.GameId,saveSet.Id,ct);
            if(verified.PackageHash!=commit.PackageHash||verified.Manifest.PackageId!=commit.PackageId||verified.Manifest.ManifestHash!=commit.ManifestHash||verified.Manifest.CommitId!=(commit.ContentCommitId??commit.CommitId))throw new InvalidDataException("La copia local no coincide con el commit solicitado.");
            return await protectedHistory.PreservePackageAsync(local.LocalPath,saveSet.GameId,saveSet.Id,commit.DeviceId.ToString(),"Alternativa de conflicto protegida",ct);
        }
        var work=Path.Combine(paths.CloudGamesDirectory,saveSet.GameId.ToString("N"),"HistoryStaging",Guid.NewGuid().ToString("N")+".gshpack");Directory.CreateDirectory(Path.GetDirectoryName(work)!);
        try
        {
            await using(var input=await remote.OpenPackageAsync(saveSet.GameId,commit.PackageId,ct))await using(var output=new FileStream(work,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,FileOptions.Asynchronous|FileOptions.WriteThrough)){await input.CopyToAsync(output,ct);await output.FlushAsync(ct);output.Flush(true);}
            var v=await packages.ValidateAsync(work,saveSet.GameId,saveSet.Id,ct);
            if(v.PackageHash!=commit.PackageHash||v.Manifest.ManifestHash!=commit.ManifestHash||v.Manifest.CommitId!=(commit.ContentCommitId??commit.CommitId))throw new InvalidDataException("La alternativa no coincide con su commit; elección detenida.");
            return await protectedHistory.PreservePackageAsync(work,saveSet.GameId,saveSet.Id,commit.DeviceId.ToString(),"Alternativa de conflicto protegida",ct);
        }
        finally {if(File.Exists(work))File.Delete(work);}
    }

    private async Task ApplyRemoteAsync(GameSaveSet saveSet, RemoteCommit commit, CancellationToken ct,string? expectedLocalContentHash=null)
    {
        ValidateStorageIdentifier(commit.CommitId);ValidateStorageIdentifier(commit.PackageId);
        if (saveSet.State == CloudEngineState.Playing || saveSet.HasLocalChanges) throw new InvalidOperationException("No se puede aplicar una descarga sobre una partida activa o pendiente.");
        CloudStateMachine.Transition(saveSet, CloudEngineState.DownloadPending);
        await repository.UpsertSaveSetAsync(saveSet, ct);
        var source = saveSet.Sources.Single();
        ProtectedSaveVersion? beforeVersion=null;
        if(Directory.Exists(source.ActivePath))
        {
            try{beforeVersion=await protectedHistory.PreserveCurrentAsync(saveSet,paths.CurrentDeviceId,source.ActivePath,snapshots,ct);}
            catch(Exception ex)when(IsHistoryDamage(ex))
            {
                await RepairProtectedHistoryAsync(saveSet,null,true,ct);
                beforeVersion=await protectedHistory.PreserveCurrentAsync(saveSet,paths.CurrentDeviceId,source.ActivePath,snapshots,ct);
            }
        }
        if(expectedLocalContentHash is not null&&beforeVersion?.ContentHash!=expectedLocalContentHash)
            throw new IOException("La partida cambió durante el preflight; descarga detenida antes de sustituirla.");
        var baseDir = Path.GetDirectoryName(source.ActivePath) ?? throw new InvalidDataException("Ruta activa sin directorio padre.");
        var download = Path.Combine(paths.CloudGamesDirectory, saveSet.GameId.ToString("N"), "Downloads", commit.PackageId + ".gshpack");
        Directory.CreateDirectory(Path.GetDirectoryName(download)!);
        await faults.HitAsync(CloudFaultPoint.DuringDownload, commit.OperationId, ct);
        await using (var input = await remote.OpenPackageAsync(saveSet.GameId, commit.PackageId, ct))
        await using (var output = new FileStream(download, FileMode.Create, FileAccess.Write, FileShare.None, 131072, FileOptions.Asynchronous | FileOptions.WriteThrough))
        {
            var buffer=new byte[131072];var checkpointed=false;int read;while((read=await input.ReadAsync(buffer,ct))>0){await output.WriteAsync(buffer.AsMemory(0,read),ct);if(!checkpointed){checkpointed=true;await faults.HitAsync(CloudFaultPoint.DuringDownloadBytes,commit.OperationId,ct);}}
            await output.FlushAsync(ct);
            output.Flush(true);
        }
        await faults.HitAsync(CloudFaultPoint.AfterDownload, commit.OperationId, ct);
        var validation = await packages.ValidateAsync(download, saveSet.GameId, saveSet.Id, ct);
        if (!validation.PackageHash.Equals(commit.PackageHash, StringComparison.OrdinalIgnoreCase) || !validation.Manifest.ManifestHash.Equals(commit.ManifestHash, StringComparison.OrdinalIgnoreCase) || validation.Manifest.CommitId != (commit.ContentCommitId ?? commit.CommitId) || validation.Manifest.PackageId != commit.PackageId) throw new InvalidDataException("El paquete remoto no coincide con el commit.");
        await repository.UpsertCommitAsync(commit,ct);
        await protectedHistory.PreservePackageAsync(download,saveSet.GameId,saveSet.Id,validation.Manifest.DeviceId.ToString(),"Versión seleccionada para restauración",ct);
        CloudStateMachine.Transition(saveSet, CloudEngineState.Downloading);
        await repository.UpsertSaveSetAsync(saveSet, ct);
        var staging = Path.Combine(baseDir, ".gsh-apply-" + commit.CommitId);
        await faults.HitAsync(CloudFaultPoint.DuringExtraction, commit.OperationId, ct);
        await packages.ExtractVerifiedAsync(download, staging, saveSet.GameId, saveSet.Id, ct);
        CloudStateMachine.Transition(saveSet, CloudEngineState.ApplyingDownload);
        await repository.UpsertSaveSetAsync(saveSet, ct);
        var previous = Path.Combine(baseDir, ".gsh-recovery-" + commit.OperationId.ToString("N")+"-"+Guid.NewGuid().ToString("N"));
        var applyJournal=new LocalApplyJournal(saveSet.Id,saveSet.GameId,paths.CurrentDeviceId,commit.OperationId,commit.CommitId,commit.PackageId,saveSet.CurrentPackageId,source.ActivePath,staging,previous,download,LocalApplyStage.Prepared,beforeVersion?.ContentHash);
        await journals.WriteLocalApplyAsync(applyJournal,ct);
        await faults.HitAsync(CloudFaultPoint.BeforeLocalSwap, commit.OperationId, ct);
        if(Directory.Exists(source.ActivePath)!=(beforeVersion is not null)||beforeVersion is not null&&await snapshots.CalculateContentHashAsync(source.ActivePath,ct)!=beforeVersion.ContentHash)throw new IOException("La partida cambió tras su protección; restauración detenida.");
        if (Directory.Exists(source.ActivePath)) Directory.Move(source.ActivePath, previous);
        applyJournal=applyJournal with{Stage=LocalApplyStage.PreviousPreserved};await journals.WriteLocalApplyAsync(applyJournal,ct);
        if(beforeVersion is not null&&await snapshots.CalculateContentHashAsync(previous,ct)!=beforeVersion.ContentHash)
        {
            Directory.Move(previous,source.ActivePath);throw new IOException("La partida cambió durante el intercambio; se conserva la original y se detiene la restauración.");
        }
        await faults.HitAsync(CloudFaultPoint.DuringLocalSwap,commit.OperationId,ct);
        try { Directory.Move(staging, source.ActivePath); }
        catch
        {
            if (!Directory.Exists(source.ActivePath) && Directory.Exists(previous)) Directory.Move(previous, source.ActivePath);
            throw;
        }
        applyJournal=applyJournal with{Stage=LocalApplyStage.ActivePromoted};await journals.WriteLocalApplyAsync(applyJournal,ct);
        await faults.HitAsync(CloudFaultPoint.AfterLocalSwap, commit.OperationId, ct);
        if(!string.Equals(await snapshots.CalculateContentHashAsync(source.ActivePath,ct),ManifestContentHash(validation.Manifest),StringComparison.Ordinal))throw new InvalidDataException("La partida promovida no coincide con el paquete verificado.");
        await RegisterAppliedPackageAsync(saveSet,download,commit.CommitId,validation,ct);
        saveSet.BaseCommitId = saveSet.CurrentCommitId = commit.CommitId;
        saveSet.PreviousPackageId=applyJournal.PreviousPackageId;
        saveSet.CurrentPackageId = commit.PackageId;
        saveSet.HasValidLocalCopy = true;
        saveSet.HasLocalChanges = false;
        saveSet.RemoteProtocolVersion=RemoteProtocolVersion.ResilientPackageV2;
        saveSet.LegacyMigrationState=LegacyMigrationState.ResilientActive;
        saveSet.ResilientActivationVerified=true;
        CloudStateMachine.Transition(saveSet,CloudEngineState.ReadyToPlay);await repository.UpsertSaveSetAsync(saveSet,ct);applyJournal=applyJournal with{Stage=LocalApplyStage.MetadataCommitted};await journals.WriteLocalApplyAsync(applyJournal,ct);
        await faults.HitAsync(CloudFaultPoint.AfterLocalCommit,commit.OperationId,ct);
        await faults.HitAsync(CloudFaultPoint.DuringLocalCleanup,commit.OperationId,ct);
        CleanupLocalApply(applyJournal);await journals.DeleteLocalApplyAsync(saveSet.Id,ct);
    }

    private async Task RegisterAppliedPackageAsync(GameSaveSet saveSet,string download,string commitId,SavePackageValidation validation,CancellationToken ct)
    {
        // The download is removed by local-apply cleanup. Register a durable, verified
        // copy before committing the restored head, including interrupted promotions.
        var retained=await protectedHistory.FindVerifiedPackageAsync(saveSet.GameId,saveSet.Id,validation.PackageHash,ct);
        var localPath=retained?.LocalPath;
        if(localPath is null)
        {
            Directory.CreateDirectory(paths.CloudPackageDirectory);
            localPath=Path.Combine(paths.CloudPackageDirectory,validation.PackageHash+".gshpack");
            if(!File.Exists(localPath))
            {
                var temporary=localPath+"."+Guid.NewGuid().ToString("N")+".tmp";
                try
                {
                    await using(var input=File.OpenRead(download))
                    await using(var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,FileOptions.Asynchronous|FileOptions.WriteThrough))
                    {await input.CopyToAsync(output,ct);await output.FlushAsync(ct);output.Flush(true);}
                    try{File.Move(temporary,localPath);}catch(IOException)when(File.Exists(localPath)){}
                }
                finally{if(File.Exists(temporary))File.Delete(temporary);}
            }
            if((await packages.ValidateAsync(localPath,saveSet.GameId,saveSet.Id,ct)).PackageHash!=validation.PackageHash)throw new InvalidDataException("La copia persistente del paquete restaurado no coincide.");
        }
        var m=validation.Manifest;
        await repository.UpsertPackageAsync(new SavePackageRecord{PackageId=m.PackageId,SaveSetId=saveSet.Id,GameId=saveSet.GameId,DeviceId=m.DeviceId,OperationId=m.OperationId,CommitId=commitId,LocalPath=localPath,PackageHash=validation.PackageHash,ManifestHash=m.ManifestHash,Size=validation.PackageSize,Verified=true,CreatedUtc=m.CreatedUtc},ct);
    }

    private async Task FinishJournalAsync(GameSaveSet saveSet, Guid sessionId, RemoteCommit commit, CancellationToken ct)
    {
        var journal = await journals.ReadSessionAsync(sessionId,ct)??new CloudSessionJournal { SessionId = sessionId, GameId = saveSet.GameId, SaveSetId = saveSet.Id, DeviceId = paths.CurrentDeviceId, BaseCommitId = commit.ParentCommitId };
        journal.State=CloudEngineState.Synced;journal.EndedUtc??=DateTimeOffset.UtcNow;journal.Duration=journal.EndedUtc.Value-journal.StartedUtc;journal.OperationId=commit.OperationId;
        await journals.WriteSessionAsync(journal, ct);
        await repository.UpsertSessionAsync(journal, ct);
    }

    private async Task FinalizePublishedSessionAsync(GameSaveSet saveSet,Guid sessionId,RemoteCommit commit,Guid operationId)
    {
        try{await FinishJournalAsync(saveSet,sessionId,commit,CancellationToken.None);}
        catch(Exception ex){LogBestEffort(()=>logger?.LogWarning(ex,"Terminal cloud state retained after local session-journal finalization failed. OperationId={OperationId}",operationId));return;}
        if(shutdown.IsCancellationRequested)return;
        try{await WatchRemoteAsync(operationId,"FinishSessionLease",async token=>{await CompleteOwnedLeaseAsync(saveSet,sessionId,commit,token);},CancellationToken.None);}
        catch(Exception ex){LogBestEffort(()=>logger?.LogWarning(ex,"Terminal cloud state retained after remote lease finalization failed. OperationId={OperationId}",operationId));}
    }

    private async Task CompleteOwnedLeaseAsync(GameSaveSet set,Guid sessionId,RemoteCommit commit,CancellationToken ct)
    {
        if(remote is not IConditionalSessionLeaseStore conditional)return;
        var lease=await remote.ReadLeaseAsync(set.GameId,ct);
        if(lease is null||lease.GameId!=set.GameId||lease.SaveSetId!=set.Id||lease.DeviceId!=paths.CurrentDeviceId||lease.SessionId!=sessionId||lease.State!="Playing"||lease.BaseCommitId!=commit.ParentCommitId&&lease.BaseCommitId!=commit.CommitId)return;
        var head=await remote.ReadStateAsync(set.GameId,ct);
        if(head is null||head.GameId!=set.GameId||head.SaveSetId!=set.Id||head.CurrentCommitId!=commit.CommitId||head.CurrentPackageId!=commit.PackageId||head.OperationId!=commit.OperationId)return;
        try{await conditional.TryCompleteLeaseAsync(lease,commit.CommitId,ct);}
        catch(Exception error)when(error is IOException or HttpRequestException)
        {
            // A lost acknowledgement must not cause a second unconditional write.
            var observed=await remote.ReadLeaseAsync(set.GameId,ct);
            if(observed is null||observed.GameId!=set.GameId||observed.SaveSetId!=set.Id||observed.DeviceId!=paths.CurrentDeviceId||observed.SessionId!=sessionId||observed.State!="Completed"||observed.BaseCommitId!=commit.CommitId)throw;
        }
    }

    private async Task ReconcileCompletedSessionFinalizationsAsync(CancellationToken ct)
    {
        foreach(var candidate in (await repository.GetSaveSetsAsync(ct)).Where(value=>value.DeviceId==paths.CurrentDeviceId&&!string.IsNullOrWhiteSpace(value.CurrentCommitId)))
        {
            try
            {
                var commit=await repository.GetCommitAsync(candidate.CurrentCommitId!,ct);
                if(commit is null||commit.GameId!=candidate.GameId||commit.SaveSetId!=candidate.Id||commit.DeviceId!=paths.CurrentDeviceId||commit.PackageId!=candidate.CurrentPackageId)continue;
                var operation=await repository.GetOperationAsync(commit.OperationId,ct);
                if(operation is null||operation.Stage!=CloudOperationStage.Completed||operation.GameId!=candidate.GameId||operation.SaveSetId!=candidate.Id||operation.CommitId!=commit.CommitId||operation.PackageId!=commit.PackageId||operation.SessionId is not Guid sessionId)continue;
                var session=await repository.GetSessionAsync(sessionId,ct);
                if(session is null||session.State!=CloudEngineState.PackagePending||session.GameId!=candidate.GameId||session.SaveSetId!=candidate.Id||session.DeviceId!=paths.CurrentDeviceId||session.OperationId!=operation.OperationId||!session.EndedUtc.HasValue||SessionProcessMayStillBeRunning(session))continue;
                if(localCriticalPhases.ContainsKey(candidate.GameId))continue;
                await using var remoteGate=await AcquireRemoteAsync(candidate.Id,ct);if(remoteGate is null)continue;
                await using var localGate=await AcquireAsync(candidate.Id,ct);if(localGate is null)continue;
                var current=await repository.GetSaveSetAsync(candidate.GameId,paths.CurrentDeviceId,ct);
                if(current is null||current.Id!=candidate.Id||current.ActiveSessionId.HasValue||current.State==CloudEngineState.Playing||current.CurrentCommitId!=commit.CommitId||current.CurrentPackageId!=commit.PackageId||current.PathMigrationOperationId.HasValue||journals.HasLocalApplyJournal(current.Id))continue;
                var durableOperation=await journals.ReadOperationAsync(operation.OperationId,ct);
                var durableSession=await journals.ReadSessionAsync(sessionId,ct);
                if(durableOperation is null||durableOperation.Stage!=CloudOperationStage.Completed||durableOperation.OperationId!=operation.OperationId||durableOperation.GameId!=current.GameId||durableOperation.SaveSetId!=current.Id||durableOperation.CommitId!=commit.CommitId||durableOperation.PackageId!=commit.PackageId||durableOperation.SessionId!=sessionId)continue;
                if(durableSession is null||durableSession.GameId!=current.GameId||durableSession.SaveSetId!=current.Id||durableSession.DeviceId!=paths.CurrentDeviceId||durableSession.SessionId!=sessionId||durableSession.OperationId!=operation.OperationId||durableSession.State is not (CloudEngineState.PackagePending or CloudEngineState.Synced)||SessionProcessMayStillBeRunning(durableSession))continue;
                var package=await repository.GetPackageAsync(commit.PackageId,ct);
                if(package is not {Verified:true}||package.GameId!=current.GameId||package.SaveSetId!=current.Id||package.DeviceId!=paths.CurrentDeviceId||package.OperationId!=operation.OperationId||!File.Exists(package.LocalPath))continue;
                var validation=await packages.ValidateAsync(package.LocalPath,current.GameId,current.Id,ct);
                if(validation.PackageHash!=commit.PackageHash||validation.Manifest.ManifestHash!=commit.ManifestHash||validation.Manifest.CommitId!=(commit.ContentCommitId??commit.CommitId)||validation.Manifest.PackageId!=commit.PackageId||validation.Manifest.OperationId!=operation.OperationId||validation.Manifest.DeviceId!=paths.CurrentDeviceId)continue;
                var head=await remote.ReadStateAsync(current.GameId,ct);
                if(head is null||head.GameId!=current.GameId||head.SaveSetId!=current.Id||head.CurrentCommitId!=commit.CommitId||head.CurrentPackageId!=commit.PackageId||head.OperationId!=operation.OperationId)continue;
                var published=(await remote.ListCommitsAsync(current.GameId,ct)).SingleOrDefault(value=>value.CommitId==commit.CommitId);
                if(published is null||published.GameId!=commit.GameId||published.SaveSetId!=commit.SaveSetId||published.DeviceId!=commit.DeviceId||published.OperationId!=commit.OperationId||published.PackageId!=commit.PackageId||published.PackageHash!=commit.PackageHash||published.ManifestHash!=commit.ManifestHash||published.ParentCommitId!=commit.ParentCommitId)continue;
                await CompleteOwnedLeaseAsync(current,sessionId,commit,ct);
                await FinishJournalAsync(current,sessionId,commit,ct);
                LogBestEffort(()=>RecoveryStateChanged?.Invoke([current.GameId]));
            }
            catch(Exception error)when(error is not OperationCanceledException){LogBestEffort(()=>logger?.LogWarning(error,"Completed session finalization deferred; immutable generation remains published. GameId={GameId}",candidate.GameId));}
        }
    }

    private async Task<CloudSyncOperation?> ResolveDurableOperationAsync(Guid operationId,CancellationToken ct)
    {
        var persisted=await repository.GetOperationAsync(operationId,ct);var durable=await journals.ReadOperationAsync(operationId,ct);
        if(durable is not null&&IsTerminal(durable.Stage)&&(persisted is null||!IsTerminal(persisted.Stage)))
        {
            await repository.UpsertOperationAsync(durable,CancellationToken.None);
            LogBestEffort(()=>logger?.LogWarning("Recovered monotonic terminal operation from durable journal. OperationId={OperationId}; Stage={Stage}; Sequence={Sequence}",operationId,durable.Stage,durable.Sequence));
            return durable;
        }
        return persisted??durable;
    }

    public async Task<IReadOnlyList<Guid>> ReconcileDurableStateAsync(Guid? gameId=null,CancellationToken ct=default)
    {
        using var power=LinkPowerCycle(ct);ct=power.Token;ct.ThrowIfCancellationRequested();
        await reconciliationGate.WaitAsync(ct);try
        {
            var saveSets=(await repository.GetSaveSetsAsync(ct)).Where(value=>value.DeviceId==paths.CurrentDeviceId&&(!gameId.HasValue||value.GameId==gameId.Value)).ToDictionary(value=>value.Id);var normalizedOperations=new List<CloudSyncOperation>();var normalizedSessions=new List<CloudSessionJournal>();var changedGames=new HashSet<Guid>();
            foreach(var persisted in (await repository.GetIncompleteOperationsAsync(ct)).Where(value=>saveSets.ContainsKey(value.SaveSetId)))
            {
                try
                {
                    var durable=await journals.ReadOperationAsync(persisted.OperationId,ct);if(durable is null||durable.GameId!=persisted.GameId||durable.SaveSetId!=persisted.SaveSetId||!IsTerminal(durable.Stage))continue;
                    durable.Sequence=Math.Max(durable.Sequence,persisted.Sequence);await journals.WriteOperationAsync(durable,ct);normalizedOperations.Add(durable);changedGames.Add(durable.GameId);transfers?.Clear(durable.OperationId);LogBestEffort(()=>logger?.LogWarning("Reconciled stale SQLite operation from verified terminal journal. OperationId={OperationId}; SqliteStage={SqliteStage}; TerminalStage={TerminalStage}; Sequence={Sequence}",durable.OperationId,persisted.Stage,durable.Stage,durable.Sequence));
                }
                catch(Exception ex)when(ex is not OperationCanceledException){LogBestEffort(()=>logger?.LogWarning(ex,"Operation reconciliation deferred; other games remain recoverable. OperationId={OperationId}",persisted.OperationId));}
            }
            foreach(var persisted in (await repository.GetInterruptedSessionsAsync(ct)).Where(value=>saveSets.ContainsKey(value.SaveSetId)))
            {
                try
                {
                    var durable=await journals.ReadSessionAsync(persisted.SessionId,ct);
                    if(durable is null||durable.GameId!=persisted.GameId||durable.SaveSetId!=persisted.SaveSetId||durable.DeviceId!=persisted.DeviceId||!IsTerminalSession(durable.State))continue;durable.Sequence=Math.Max(durable.Sequence,persisted.Sequence);await journals.WriteSessionAsync(durable,ct);normalizedSessions.Add(durable);changedGames.Add(durable.GameId);
                }
                catch(Exception ex)when(ex is not OperationCanceledException){LogBestEffort(()=>logger?.LogWarning(ex,"Session reconciliation deferred; damaged evidence preserved. SessionId={SessionId}",persisted.SessionId));}
            }
            var normalizedSets=new List<GameSaveSet>();foreach(var set in saveSets.Values.Where(value=>changedGames.Contains(value.GameId)))
            {
                var remaining=(await repository.GetIncompleteOperationsAsync(ct)).Where(value=>value.SaveSetId==set.Id&&!normalizedOperations.Any(item=>item.OperationId==value.OperationId)).ToArray();var conflicts=await repository.GetOpenConflictsAsync(set.GameId,ct);if(remaining.Length==0&&conflicts.Count==0&&(set.State is CloudEngineState.NeedsAttention or CloudEngineState.InterruptedSession or CloudEngineState.RecoveryRequired)&&!await HasActiveDecisionSessionAsync(set,ct,allowTerminalWithoutEnd:true)&&await HasHealthyCurrentEvidenceAsync(set,ct)){set.State=CloudEngineState.Synced;set.ActiveSessionId=null;set.RemoteRepairPending=false;set.RemoteRepairMessage=null;normalizedSets.Add(set);}
            }
            foreach(var set in saveSets.Values.Where(value=>value.State!=CloudEngineState.Playing&&value.ActiveSessionId.HasValue&&!normalizedSets.Contains(value)))
            {
                if(!await HasActiveDecisionSessionAsync(set,ct,allowTerminalWithoutEnd:true)){set.ActiveSessionId=null;normalizedSets.Add(set);changedGames.Add(set.GameId);}
            }
            await repository.ApplyReconciliationAsync(normalizedOperations,normalizedSessions,normalizedSets,ct);if(changedGames.Count>0)RecoveryStateChanged?.Invoke(changedGames.ToArray());return changedGames.ToArray();
        }
        finally{reconciliationGate.Release();}
    }

    private async Task<bool> HasHealthyCurrentEvidenceAsync(GameSaveSet saveSet,CancellationToken ct)
    {
        if(!saveSet.HasValidLocalCopy||saveSet.HasLocalChanges||string.IsNullOrWhiteSpace(saveSet.CurrentCommitId)||string.IsNullOrWhiteSpace(saveSet.CurrentPackageId)||journals.HasLocalApplyJournal(saveSet.Id))return false;
        var package=await repository.GetPackageAsync(saveSet.CurrentPackageId,ct);
        if(package is null||!package.Verified||package.GameId!=saveSet.GameId||package.SaveSetId!=saveSet.Id||!File.Exists(package.LocalPath))return false;
        try
        {
            var commit=await repository.GetCommitAsync(saveSet.CurrentCommitId,ct);
            var validation=await packages.ValidateAsync(package.LocalPath,saveSet.GameId,saveSet.Id,ct);
            if(validation.Manifest.CommitId!=(commit?.ContentCommitId??saveSet.CurrentCommitId)||validation.Manifest.PackageId!=saveSet.CurrentPackageId||!validation.PackageHash.Equals(package.PackageHash,StringComparison.OrdinalIgnoreCase))return false;
            if(commit is not null&&(commit.GameId!=saveSet.GameId||commit.SaveSetId!=saveSet.Id||commit.PackageId!=package.PackageId||!validation.PackageHash.Equals(commit.PackageHash,StringComparison.OrdinalIgnoreCase)||!validation.Manifest.ManifestHash.Equals(commit.ManifestHash,StringComparison.OrdinalIgnoreCase)))return false;
            var state=await remote.ReadStateAsync(saveSet.GameId,ct);
            return state is not null&&state.GameId==saveSet.GameId&&state.SaveSetId==saveSet.Id&&state.CurrentCommitId==saveSet.CurrentCommitId&&state.CurrentPackageId==saveSet.CurrentPackageId;
        }
        catch(Exception ex)when(ex is not OperationCanceledException){LogBestEffort(()=>logger?.LogWarning(ex,"Healthy current evidence could not be verified. GameId={GameId}",saveSet.GameId));return false;}
    }
    private static bool IsTerminalSession(CloudEngineState state)=>state is CloudEngineState.Synced or CloudEngineState.Conflict or CloudEngineState.ReadyToPlay;

    private async Task AuditBestEffortAsync(string type,GameSaveSet set,string operation,string result,string message)
    {
        try{await AuditAsync(type,set,operation,result,message,CancellationToken.None);}catch(Exception ex){LogBestEffort(()=>logger?.LogWarning(ex,"Audit write deferred after terminal cloud state. Type={Type}; GameId={GameId}",type,set.GameId));}
    }
    private static bool IsTerminal(CloudOperationStage stage)=>stage is CloudOperationStage.Completed or CloudOperationStage.Superseded or CloudOperationStage.Blocked;

    private async Task FinishUnchangedJournalAsync(GameSaveSet saveSet, Guid sessionId, CloudSessionJournal prior, CancellationToken ct)
    {
        prior.SessionId = sessionId;
        prior.State = CloudEngineState.Synced;
        await journals.WriteSessionAsync(prior, ct);
        await repository.UpsertSessionAsync(prior, ct);
        try { var commit=await repository.GetCommitAsync(saveSet.BaseCommitId??saveSet.CurrentCommitId??"",ct);if(commit is not null&&commit.GameId==saveSet.GameId&&commit.SaveSetId==saveSet.Id)await CompleteOwnedLeaseAsync(saveSet,sessionId,commit,ct); }
        catch (Exception ex) when (IsOffline(ex)) { }
    }

    private async Task FinishConflictJournalAsync(GameSaveSet saveSet,Guid sessionId,Guid operationId,CancellationToken ct)
    {
        var journal=await journals.ReadSessionAsync(sessionId,ct);if(journal is not null){journal.State=CloudEngineState.Conflict;journal.WasInterrupted=false;journal.EndedUtc??=DateTimeOffset.UtcNow;journal.Duration=journal.EndedUtc.Value-journal.StartedUtc;journal.OperationId=operationId;await journals.WriteSessionAsync(journal,ct);await repository.UpsertSessionAsync(journal,ct);}saveSet.ActiveSessionId=null;await repository.UpsertSaveSetAsync(saveSet,ct);
    }

    private async Task MarkInterruptedAsync(GameSaveSet saveSet, Guid sessionId, CancellationToken ct)
    {
        var journal = await journals.ReadSessionAsync(sessionId,ct)??new CloudSessionJournal { SessionId = sessionId, GameId = saveSet.GameId, SaveSetId = saveSet.Id, DeviceId = paths.CurrentDeviceId, BaseCommitId = saveSet.BaseCommitId };
        journal.State=CloudEngineState.InterruptedSession;journal.WasInterrupted=true;
        await journals.WriteSessionAsync(journal, ct);
        await repository.UpsertSessionAsync(journal, ct);
    }

    private async Task PersistAsync(GameSaveSet saveSet, CloudSyncOperation operation, CancellationToken ct)
    {
        operation.UpdatedUtc = DateTimeOffset.UtcNow;
        await journals.WriteOperationAsync(operation, ct);
        await repository.UpsertOperationAsync(operation, ct);
        await repository.UpsertSaveSetAsync(saveSet, ct);
        LogBestEffort(()=>logger?.LogInformation("Cloud operation checkpoint. OperationId={OperationId}; GameId={GameId}; Kind={Kind}; Stage={Stage}; SaveSetState={SaveSetState}; PackageId={PackageId}; Sequence={Sequence}",operation.OperationId,operation.GameId,operation.Kind,operation.Stage,saveSet.State,operation.PackageId,operation.Sequence));
    }

    private async Task PersistRemoteCheckpointAsync(CloudSyncOperation operation,CancellationToken ct)
    {
        operation.UpdatedUtc=DateTimeOffset.UtcNow;await journals.WriteOperationAsync(operation,ct);await repository.UpsertOperationAsync(operation,ct);
        LogBestEffort(()=>logger?.LogInformation("Remote generation checkpoint. OperationId={OperationId}; GameId={GameId}; Generation={Generation}; Kind={Kind}; Stage={Stage}; PackageId={PackageId}; Sequence={Sequence}",operation.OperationId,operation.GameId,operation.GenerationSequence,operation.Kind,operation.Stage,operation.PackageId,operation.Sequence));
    }

    private async Task FinishQueuedSessionAsync(Guid sessionId,CloudEngineState state,CancellationToken ct)
    {
        var session=await journals.ReadSessionAsync(sessionId,ct)??await repository.GetSessionAsync(sessionId,ct);if(session is null)return;session.State=state;session.WasInterrupted=false;session.EndedUtc??=DateTimeOffset.UtcNow;session.Duration=session.EndedUtc.Value-session.StartedUtc;await journals.WriteSessionAsync(session,ct);await repository.UpsertSessionAsync(session,ct);
    }

    private async Task PreserveSealedConflictAsync(GameSaveSet saveSet,CloudSyncOperation operation,Guid sessionId,RemoteCommit commit,string remoteCommitId,CancellationToken ct)
    {
        await using var gate=await AcquireAsync(saveSet.Id,ct);
        var current=await repository.GetSaveSetAsync(saveSet.GameId,paths.CurrentDeviceId,ct)??saveSet;
        if(current.State==CloudEngineState.Playing&&current.ActiveSessionId.HasValue&&current.ActiveSessionId!=sessionId)
        {
            await repository.UpsertConflictAsync(new(){GameId=current.GameId,SaveSetId=current.Id,BaseCommitId=commit.ParentCommitId??"initial",LocalCommitId=commit.CommitId,RemoteCommitId=remoteCommitId,RecoveryReason=ConflictMessage(commit.ParentCommitId,commit.CommitId,remoteCommitId)},ct);
            current.HasLocalChanges=true;await repository.UpsertSaveSetAsync(current,ct);
            await FinishQueuedSessionAsync(sessionId,CloudEngineState.Conflict,ct);
        }
        else
        {
            await PreserveConflictAsync(current,commit.ParentCommitId??"initial",commit.CommitId,remoteCommitId,ct,commit.PackageId);
            await FinishConflictJournalAsync(current,sessionId,operation.OperationId,ct);
        }
    }

    private async Task<GameSaveSet> RecordSealedRemoteFailureAsync(GameSaveSet saveSet,CloudSyncOperation operation,Guid sessionId,CloudEngineState failureState)
    {
        await using var gate=await AcquireAsync(saveSet.Id,CancellationToken.None);
        var current=await repository.GetSaveSetAsync(saveSet.GameId,paths.CurrentDeviceId,CancellationToken.None)??saveSet;
        current.HasLocalChanges=true;
        if(current.State==CloudEngineState.Playing&&current.ActiveSessionId.HasValue&&current.ActiveSessionId!=sessionId||current.NextGenerationSequence>operation.GenerationSequence+1&&!string.IsNullOrWhiteSpace(current.LocalHeadCommitId)&&current.LocalHeadCommitId!=operation.CommitId)
        {
            await PersistAsync(current,operation,CancellationToken.None);
            await FinishQueuedSessionAsync(sessionId,CloudEngineState.PackagePending,CancellationToken.None);
        }
        else
        {
            current.State=failureState;
            await PersistAsync(current,operation,CancellationToken.None);
            await MarkInterruptedAsync(current,sessionId,CancellationToken.None);
        }
        return current;
    }

    private async Task KeepQueuedSaveSetAsync(Guid saveSetId,CancellationToken ct)
    {
        await using var gate=await AcquireAsync(saveSetId,ct);var current=(await repository.GetSaveSetsAsync(ct)).Single(value=>value.Id==saveSetId);current.HasLocalChanges=true;if(current.State!=CloudEngineState.Playing&&current.State is not (CloudEngineState.Conflict or CloudEngineState.RecoveryRequired))current.State=CloudEngineState.PackagePending;await repository.UpsertSaveSetAsync(current,ct);
    }

    private async Task<GameSaveSet> MergePublishedGenerationAsync(Guid saveSetId,CloudSyncOperation operation,RemoteCommit commit,string? previousPackageId,CancellationToken ct)
    {
        await using var gate=await AcquireAsync(saveSetId,ct);var current=(await repository.GetSaveSetsAsync(ct)).Single(value=>value.Id==saveSetId);var pending=(await repository.GetOperationsForGameAsync(current.GameId,ct)).Where(value=>value.OperationId!=operation.OperationId&&!IsTerminal(value.Stage)&&value.PackageId is not null).ToArray();
        current.BaseCommitId=current.CurrentCommitId=commit.CommitId;current.PreviousPackageId=previousPackageId;current.CurrentPackageId=commit.PackageId;current.LocalHeadCommitId??=commit.CommitId;current.LocalHeadPackageId??=commit.PackageId;current.HasValidLocalCopy=true;current.RemoteProtocolVersion=RemoteProtocolVersion.ResilientPackageV2;current.LegacyMigrationState=LegacyMigrationState.ResilientActive;current.ResilientActivationVerified=true;current.RemoteRepairPending=false;current.RemoteRepairMessage=null;
        if(!current.LocalRoutePending){current.ManualRecoveryPending=true;current.ManualRecoveryMessage="La copia auxiliar está pendiente de verificación.";}
        current.HasLocalChanges=current.State==CloudEngineState.Playing||pending.Length>0||!string.Equals(current.LocalHeadCommitId,commit.CommitId,StringComparison.Ordinal);if(current.State!=CloudEngineState.Playing){current.ActiveSessionId=null;current.State=pending.Length>0?CloudEngineState.PackagePending:CloudEngineState.Synced;}await repository.UpsertSaveSetAsync(current,ct);
        if(current.ManualRecoveryPending&&transfers is not null){var auxiliary=TransferOperationId(current.GameId,"manual-recovery");if(!transfers.Current.Operations.Any(value=>value.OperationId==auxiliary))using(transfers.EnterBackgroundWork())transfers.StartOrUpdate(auxiliary,current.GameId,games is null?"Juego":(await games.GetAsync(current.GameId,ct))?.Name??"Juego","Recuperación manual",TransferStage.Queued);}
        return current;
    }

    private async Task<bool> RecordVerifiedManualRecoveryAsync(GameSaveSet saveSet,RemoteCloudState? verified,CancellationToken ct)
    {
        if(saveSet.LocalRoutePending||verified is null)return false;
        var state=await WatchRemoteAsync(TransferOperationId(saveSet.GameId,"manual-recovery"),"ConfirmManualRecoveryHead",token=>remote.ReadStateAsync(saveSet.GameId,token),ct);
        if(state is null||state.GameId!=saveSet.GameId||state.SaveSetId!=saveSet.Id||state.CurrentPackageId!=verified.CurrentPackageId||state.PreviousPackageId!=verified.PreviousPackageId)return false;
        var cleared=await repository.TryUpdateSaveSetAuxiliaryAsync(saveSet.GameId,saveSet.DeviceId,saveSet.Revision,new(ManualRecoveryPending:false,ManualRecoveryMessage:null),ct);
        if(cleared)
        {
            transfers?.Complete(TransferOperationId(saveSet.GameId,"manual-recovery"));
            // A silent readback may have no transfer row to complete. Still invalidate stale UI errors.
            if(saveSet.ManualRecoveryPending)LogBestEffort(()=>RecoveryStateChanged?.Invoke([saveSet.GameId]));
        }
        return cleared;
    }

    private async Task PreserveQueuedConflictAsync(Guid saveSetId,string baseCommit,string local,string remoteCommit,string? localPackageId,CancellationToken ct)
    {
        await using var gate=await AcquireAsync(saveSetId,ct);var current=(await repository.GetSaveSetsAsync(ct)).Single(value=>value.Id==saveSetId);await repository.UpsertConflictAsync(new CloudConflict{GameId=current.GameId,SaveSetId=current.Id,BaseCommitId=baseCommit,LocalCommitId=local,RemoteCommitId=remoteCommit,RecoveryReason=ConflictMessage(baseCommit,local,remoteCommit)},ct);current.HasLocalChanges=true;current.LocalHeadCommitId??=local;current.LocalHeadPackageId??=localPackageId;if(current.State!=CloudEngineState.Playing)current.State=CloudEngineState.Conflict;await repository.UpsertSaveSetAsync(current,ct);
    }

    private async Task MarkLocalGenerationInvalidAsync(Guid saveSetId,CancellationToken ct)
    {
        await using var gate=await AcquireAsync(saveSetId,ct);var current=(await repository.GetSaveSetsAsync(ct)).Single(value=>value.Id==saveSetId);current.State=CloudEngineState.NeedsAttention;current.HasLocalChanges=true;await repository.UpsertSaveSetAsync(current,ct);
    }

    private async Task WatchRemoteAsync(Guid operationId,string stage,Func<CancellationToken,Task> action,CancellationToken ct)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(ct,shutdown.Token);LogBestEffort(()=>logger?.LogInformation("Cloud operation remote stage started. OperationId={OperationId}; Stage={Stage}; InactivityTimeoutMs={TimeoutMs}",operationId,stage,watchdog.RemoteStageTimeout.TotalMilliseconds));
        using var progress=transfers?.ObserveRemoteProgress();var task=action(linked.Token);await WaitForRemoteProgressAsync(task,operationId,stage,linked,ct,progress);LogBestEffort(()=>logger?.LogInformation("Cloud operation remote stage completed. OperationId={OperationId}; Stage={Stage}",operationId,stage));
    }

    private async Task<T> WatchRemoteAsync<T>(Guid operationId,string stage,Func<CancellationToken,Task<T>> action,CancellationToken ct)
    {
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(ct,shutdown.Token);LogBestEffort(()=>logger?.LogInformation("Cloud operation remote stage started. OperationId={OperationId}; Stage={Stage}; InactivityTimeoutMs={TimeoutMs}",operationId,stage,watchdog.RemoteStageTimeout.TotalMilliseconds));
        using var progress=transfers?.ObserveRemoteProgress();var task=action(linked.Token);await WaitForRemoteProgressAsync(task,operationId,stage,linked,ct,progress);var result=await task;LogBestEffort(()=>logger?.LogInformation("Cloud operation remote stage completed. OperationId={OperationId}; Stage={Stage}",operationId,stage));return result;
    }

    private async Task WaitForRemoteProgressAsync(Task task,Guid operationId,string stage,CancellationTokenSource linked,CancellationToken ct,TransferCenterService.RemoteProgressScope? progress=null)
    {
        // A backoff can outlive the watchdog window; old transfer activity is not this attempt's start.
        var lastProgress=DateTimeOffset.UtcNow;
        while(!task.IsCompleted)
        {
            var remaining=watchdog.RemoteStageTimeout-(DateTimeOffset.UtcNow-lastProgress);
            if(remaining<=TimeSpan.Zero)
            {
                var observed=transfers?.GetLastProgressUtc(operationId);var scoped=progress?.Read();if(scoped.HasValue&&(!observed.HasValue||scoped.Value>observed.Value))observed=scoped;
                if(observed.HasValue&&observed.Value>lastProgress){lastProgress=observed.Value;LogBestEffort(()=>logger?.LogInformation("Cloud operation watchdog observed progress. OperationId={OperationId}; Stage={Stage}; ProgressUtc={ProgressUtc}",operationId,stage,lastProgress));continue;}
                linked.Cancel();var ex=new TimeoutException($"La operación de nube {operationId:D} no registró progreso real en la etapa {stage} durante {watchdog.RemoteStageTimeout.TotalSeconds:0} s.");LogBestEffort(()=>logger?.LogError(ex,"Cloud operation inactivity watchdog expired. OperationId={OperationId}; Stage={Stage}; InactivityTimeoutMs={TimeoutMs}",operationId,stage,watchdog.RemoteStageTimeout.TotalMilliseconds));throw ex;
            }
            var delay=Task.Delay(remaining,ct);var completed=await Task.WhenAny(task,delay);if(ReferenceEquals(completed,task)){await task;return;}ct.ThrowIfCancellationRequested();
        }
        await task;
    }

    private async Task<RemoteCloudState?> EnsureManualRecoveryAsync(GameSaveSet saveSet,CancellationToken ct,Action? transferStarting=null)
    {
        if(saveSet.LocalRoutePending){LogBestEffort(()=>logger?.LogInformation("T3DIAG ensure skip. Game={Game}; Reason=local-route-pending",saveSet.GameId));return null;} // There is no safe local game path to describe until phase 2.
        var state=await remote.ReadStateAsync(saveSet.GameId,ct);if(state?.CurrentPackageId is not string currentPackageId||string.IsNullOrWhiteSpace(currentPackageId))throw new InvalidDataException("No se puede confirmar la copia auxiliar sin un estado remoto válido; se conservan los originales.");
        if(state.GameId!=saveSet.GameId||state.SaveSetId!=saveSet.Id)throw new InvalidDataException("El estado remoto no pertenece a esta partida; se conserva.");
        if(saveSet.Sources.Count==0)
        {
            // Another PC may have imported the immutable remote generation without a local route.
            // Verify that remote auxiliary in place; never fabricate a local target or materialize saves.
            var remotePath=await remote.ReadManualRecoveryPortablePathAsync(saveSet.GameId,saveSet.Id,currentPackageId,ct);
            if(!string.IsNullOrWhiteSpace(remotePath)&&await remote.IsManualRecoveryCurrentAsync(saveSet.GameId,currentPackageId,state.PreviousPackageId,remotePath,ct))return state;
            throw new InvalidDataException("La copia auxiliar remota no se ha podido verificar y este equipo no tiene una ruta de partidas vinculada. Los paquetes se conservan; no se restaurará ni sobrescribirá ningún archivo.");
        }
        if(saveSet.Sources.Count!=1)throw new InvalidDataException("La copia auxiliar requiere una ruta inequívoca; se conservan todas las fuentes y paquetes.");
        var portablePath=GetPortableRecoveryPath(saveSet);
        LogBestEffort(()=>logger?.LogInformation("T3DIAG ensure probe. Game={Game}; CurrentPackage={CurrentPackage}; PreviousPackage={PreviousPackage}; PortablePath={PortablePath}",saveSet.GameId,currentPackageId,state.PreviousPackageId,portablePath));
        if(await remote.IsManualRecoveryCurrentAsync(saveSet.GameId,currentPackageId,state.PreviousPackageId,portablePath,ct)){LogBestEffort(()=>logger?.LogInformation("T3DIAG ensure result. Game={Game}; Result=current",saveSet.GameId));return state;}
        if((await repository.GetOperationsForGameAsync(saveSet.GameId,ct)).Any(value=>!IsTerminal(value.Stage)&&(value.TransactionManualRecoveryPrepared||value.TransactionManualRecoveryStageId is not null)))
            throw new InvalidDataException("La operación durable de recuperación manual sigue pendiente; se reanudará antes de limpiar su preparación.");
        if(await remote.TryRepathManualRecoveryAsync(await CreateManualRecoveryRouteAsync(saveSet,currentPackageId,state.PreviousPackageId,ct),ct)){await VerifyManualRecoveryAsync(saveSet,currentPackageId,state.PreviousPackageId,portablePath,ct);return state;}
        LogBestEffort(()=>logger?.LogInformation("T3DIAG ensure fallback. Game={Game}; Reason=route-reuse-unavailable; Package={Package}",saveSet.GameId,currentPackageId));
        transferStarting?.Invoke();var root=Path.Combine(paths.TempDirectory,"manual-current-"+Guid.NewGuid().ToString("N"));try{var local=await repository.GetPackageAsync(currentPackageId,ct);var current=local is {Verified:true}&&File.Exists(local.LocalPath)?await ExtractLocalPackageAsync(saveSet,local,root,ct):await ExtractRemotePackageAsync(saveSet,currentPackageId,root,ct);await PublishManualRecoveryAsync(saveSet,current,currentPackageId,state.PreviousPackageId,ct);return state;}finally{try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}
    }

    private async Task VerifyManualRecoveryAsync(GameSaveSet saveSet,string current,string? previous,string path,CancellationToken ct)
    {
        if(!await remote.IsManualRecoveryCurrentAsync(saveSet.GameId,current,previous,path,ct))throw new IOException("La copia auxiliar sigue incompleta tras publicarla; pendiente de verificación.");
        var state=await remote.ReadStateAsync(saveSet.GameId,ct);
        if(state?.CurrentPackageId!=current||state.PreviousPackageId!=previous)throw new IOException("El estado remoto cambió durante la verificación auxiliar; se volverá a comprobar.");
    }

    private async Task<bool> IsRemoteAuthorizedAsync(CancellationToken ct)
        =>remote is not ICloudRepairAuthorizationEpoch epoch||await epoch.GetRepairAuthorizationEpochAsync(ct)!="disconnected";

    private async Task<string> RepairRetryRevisionAsync(string revision,CancellationToken ct)
        =>remote is ICloudRepairAuthorizationEpoch epoch?revision+"|auth:"+await epoch.GetRepairAuthorizationEpochAsync(ct):revision;

    private async Task ReportRepairPendingAsync(GameSaveSet set,string kind,string label,CloudRepairRetryJournal.Entry? entry,CancellationToken ct)
    {
        if(transfers is null||entry is null)return;
        var operation=TransferOperationId(set.GameId,kind);
        if(transfers.Current.Operations.Any(value=>value.OperationId==operation))return;
        var name=games is null?"Juego":(await games.GetAsync(set.GameId,ct))?.Name??"Juego";
        transfers.StartOrUpdate(operation,set.GameId,name,label,TransferStage.Queued);
        transfers.Fail(operation,entry.Error,!entry.RequiresAttention);
    }

    private async Task<ManualRecoveryRoute> CreateManualRecoveryRouteAsync(GameSaveSet saveSet,string currentPackageId,string? previousPackageId,CancellationToken ct)
    {
        var expanded=ManualRecoveryDestination.Resolve(saveSet.Sources.Single().OriginalPath);var folder=Path.GetFileName(expanded);var parent=Path.GetDirectoryName(expanded)??throw new InvalidDataException("La carpeta de partidas no tiene un destino padre.");
        var portableFull=ManualRecoveryDestination.Normalize(expanded);var portableParent=portableFull[..^(folder.Length+1)];
        var gameName=games is null?saveSet.GameId.ToString("D"):(await games.GetAsync(saveSet.GameId,ct))?.Name??saveSet.GameId.ToString("D");
        var readme=$"RECUPERACIÓN MANUAL DE PARTIDAS\r\n\r\nJuego: {gameName}\r\nCarpeta: {folder}\r\nDestino de restauración: {portableFull}\r\n\r\nRecuperación:\r\n1. Cierra el juego y SYNCORE.\r\n2. Abre 'Abrir ubicación de restauración.lnk' en este equipo.\r\n3. Copia la carpeta '{folder}' dentro de '{portableParent}'.\r\n4. Conserva una copia de cualquier carpeta existente antes de reemplazarla.\r\n";
        return new(saveSet.GameId,saveSet.Id,gameName,folder,portableParent,parent,readme,currentPackageId,previousPackageId,portableFull);
    }

    private async Task<string> ExtractRemotePackageAsync(GameSaveSet saveSet,string packageId,string root,CancellationToken ct)
    {
        ValidateStorageIdentifier(packageId);
        Directory.CreateDirectory(root);await using var stream=await remote.OpenPackageAsync(saveSet.GameId,packageId,ct);var package=Path.Combine(root,packageId+".gshpack");await using(var output=new FileStream(package,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true))await stream.CopyToAsync(output,ct);var content=Path.Combine(root,"content");await packages.ExtractVerifiedAsync(package,content,saveSet.GameId,saveSet.Id,ct);return content;
    }

    private async Task<string> ExtractLocalPackageAsync(GameSaveSet saveSet,SavePackageRecord package,string root,CancellationToken ct)
    {
        Directory.CreateDirectory(root);var content=Path.Combine(root,"content");await packages.ExtractVerifiedAsync(package.LocalPath,content,saveSet.GameId,saveSet.Id,ct);return content;
    }

    private async Task PublishManualRecoveryAsync(GameSaveSet saveSet,string currentSource,string currentPackageId,string? previousPackageId,CancellationToken ct)
    {
        var original=saveSet.Sources.Single().OriginalPath;var expanded=ManualRecoveryDestination.Resolve(original);var folder=Path.GetFileName(expanded);var parent=Path.GetDirectoryName(expanded)??throw new InvalidDataException("La carpeta de partidas no tiene un destino padre.");var portableFull=ManualRecoveryDestination.Normalize(expanded);var portableParent=portableFull[..^(folder.Length+1)];string? previous=null;var previousRoot=Path.Combine(paths.TempDirectory,"manual-previous-"+Guid.NewGuid().ToString("N"));var transferOperation=TransferOperationId(saveSet.GameId,"manual-recovery");var ownsTransfer=transfers is not null&&!transfers.Current.Operations.Any(value=>value.OperationId==transferOperation);var gameName=games is null?saveSet.GameId.ToString("D"):(await games.GetAsync(saveSet.GameId,ct))?.Name??saveSet.GameId.ToString("D");
        var published=false;
        try
        {
            if(ownsTransfer)transfers!.StartOrUpdate(transferOperation,saveSet.GameId,gameName,"Recuperación manual",TransferStage.Preparing);
            if(!string.IsNullOrWhiteSpace(previousPackageId))
            {
                // The previous immutable package is normally already validated and retained by
                // this device. Reuse it for the manual "Anterior" tree instead of downloading
                // the same unchanged package again; the remote path remains the safe fallback.
                var localPrevious=await repository.GetPackageAsync(previousPackageId,ct);
                previous=localPrevious is { Verified:true }&&File.Exists(localPrevious.LocalPath)
                    ?await ExtractLocalPackageAsync(saveSet,localPrevious,previousRoot,ct)
                    :await ExtractRemotePackageAsync(saveSet,previousPackageId,previousRoot,ct);
            }
            var readme=$"RECUPERACIÓN MANUAL DE PARTIDAS\r\n\r\nJuego: {gameName}\r\nCarpeta: {folder}\r\nDestino de restauración: {portableFull}\r\n\r\nRecuperación:\r\n1. Cierra el juego y SYNCORE.\r\n2. Abre 'Abrir ubicación de restauración.lnk' en este equipo.\r\n3. Copia la carpeta '{folder}' dentro de '{portableParent}'.\r\n4. Conserva una copia de cualquier carpeta existente antes de reemplazarla.\r\n";await remote.PublishManualRecoveryAsync(new(saveSet.GameId,saveSet.Id,gameName,currentSource,previous,folder,portableParent,parent,readme,currentPackageId,previousPackageId,transferOperation,portableFull,saveSet.Sources.Single().ActivePath),ct);
            await VerifyManualRecoveryAsync(saveSet,currentPackageId,previousPackageId,portableFull,ct);published=true;
        }
        catch(Exception ex){if(ownsTransfer)transfers?.Fail(transferOperation,ex.Message);throw;}
        finally{if(ownsTransfer&&published)transfers?.Complete(transferOperation);try{if(Directory.Exists(previousRoot))Directory.Delete(previousRoot,true);}catch{}}
    }

    private sealed class ManualRecoveryContext : IAsyncDisposable
    {
        private readonly string previousRoot;private readonly bool ownsTransfer;private readonly TransferCenterService? transfers;private readonly Guid transferOperation;
        public ManualRecoverySnapshot Snapshot { get; }
        public ManualRecoveryContext(ManualRecoverySnapshot snapshot,string previousRoot,bool ownsTransfer,TransferCenterService? transfers,Guid transferOperation){Snapshot=snapshot;this.previousRoot=previousRoot;this.ownsTransfer=ownsTransfer;this.transfers=transfers;this.transferOperation=transferOperation;}
        public ValueTask DisposeAsync(){if(ownsTransfer)transfers?.Complete(transferOperation);try{if(Directory.Exists(previousRoot))Directory.Delete(previousRoot,true);}catch{}return ValueTask.CompletedTask;}
    }

    private async Task<ManualRecoveryContext> CreateManualRecoveryContextAsync(GameSaveSet saveSet,string currentSource,string currentPackageId,string? previousPackageId,string? baseCommitId,string packageHash,CancellationToken ct)
    {
        var original=saveSet.Sources.Single().OriginalPath;var expanded=ManualRecoveryDestination.Resolve(original);var folder=Path.GetFileName(expanded);var parent=Path.GetDirectoryName(expanded)??throw new InvalidDataException("La carpeta de partidas no tiene un destino padre.");var portableFull=ManualRecoveryDestination.Normalize(expanded);var portableParent=portableFull[..^(folder.Length+1)];string? previous=null;var previousRoot=Path.Combine(paths.TempDirectory,"manual-two-phase-previous-"+Guid.NewGuid().ToString("N"));var transferOperation=TransferOperationId(saveSet.GameId,"manual-recovery");var ownsTransfer=transfers is not null&&!transfers.Current.Operations.Any(value=>value.OperationId==transferOperation);var gameName=games is null?saveSet.GameId.ToString("D"):(await games.GetAsync(saveSet.GameId,ct))?.Name??saveSet.GameId.ToString("D");
        try
        {
            if(ownsTransfer)transfers!.StartOrUpdate(transferOperation,saveSet.GameId,gameName,"Recuperación manual",TransferStage.Preparing);
            if(!string.IsNullOrWhiteSpace(previousPackageId))
            {
                var localPrevious=await repository.GetPackageAsync(previousPackageId,ct);
                previous=localPrevious is { Verified:true }&&File.Exists(localPrevious.LocalPath)
                    ?await ExtractLocalPackageAsync(saveSet,localPrevious,previousRoot,ct)
                    :await ExtractRemotePackageAsync(saveSet,previousPackageId,previousRoot,ct);
            }
            var readme=$"RECUPERACIÓN MANUAL DE PARTIDAS\r\n\r\nJuego: {gameName}\r\nCarpeta: {folder}\r\nDestino de restauración: {portableFull}\r\n\r\nRecuperación:\r\n1. Cierra el juego y SYNCORE.\r\n2. Abre 'Abrir ubicación de restauración.lnk' en este equipo.\r\n3. Copia la carpeta '{folder}' dentro de '{portableParent}'.\r\n4. Conserva una copia de cualquier carpeta existente antes de reemplazarla.\r\n";
            return new(new(saveSet.GameId,saveSet.Id,gameName,currentSource,previous,folder,portableParent,parent,readme,currentPackageId,previousPackageId,transferOperation,portableFull,saveSet.Sources.Single().ActivePath,baseCommitId,packageHash),previousRoot,ownsTransfer,transfers,transferOperation);
        }
        catch{if(ownsTransfer)transfers?.Complete(transferOperation);try{if(Directory.Exists(previousRoot))Directory.Delete(previousRoot,true);}catch{}throw;}
    }

    public async Task RefreshManualRecoveryAsync(Guid gameId,CancellationToken ct=default)
    {
        using var power=LinkPowerCycle(ct);ct=power.Token;ct.ThrowIfCancellationRequested();
        await repairRetries.ResetAsync("manual:"+gameId);manualRecoveryBackfillAttempts.TryRemove(gameId,out _);
        var saveSet=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct);if(saveSet is null||string.IsNullOrWhiteSpace(saveSet.CurrentPackageId))return;
        try{var verifiedAuxiliary=await EnsureManualRecoveryAsync(saveSet,ct);await RecordVerifiedManualRecoveryAsync(saveSet,verifiedAuxiliary,ct);}
        catch(Exception ex)when(ex is not OperationCanceledException){LogBestEffort(()=>logger?.LogWarning(ex,"Manual recovery refresh remains pending. GameId={GameId}; Stage=Refresh",saveSet.GameId));var recorded=await repository.TryUpdateSaveSetAuxiliaryAsync(saveSet.GameId,saveSet.DeviceId,saveSet.Revision,new(ManualRecoveryPending:true,ManualRecoveryMessage:ex.Message),CancellationToken.None);if(recorded)await AuditAsync("ManualRecoveryPathRefreshFailed",saveSet,"ManualRecovery","AuxiliaryFailed",ex.Message,CancellationToken.None);else LogBestEffort(()=>logger?.LogInformation("Manual recovery refresh result discarded because a newer save state is already durable. GameId={GameId}; ReadRevision={Revision}",saveSet.GameId,saveSet.Revision));}
    }

    private static string GetPortableRecoveryPath(GameSaveSet saveSet)
    {
        var original=saveSet.Sources.Single().OriginalPath;return ManualRecoveryDestination.Normalize(original);
    }

    // An older path-migration build could publish one or more identical root commits after
    // resetting the local base. The immutable package metadata legitimately differs; only the
    // canonical save payload may prove that these are synthetic migration branches.
    private async Task<bool> TryReconcileCompletedPathMigrationAsync(GameSaveSet saveSet,CancellationToken ct)
    {
        var conflicts=(await repository.GetOpenConflictsAsync(saveSet.GameId,ct)).Where(value=>value.SaveSetId==saveSet.Id).ToArray();
        if(conflicts.Length==0||saveSet.Sources.Count!=1||!saveSet.Sources[0].Verified)return false;
        if(saveSet.ActiveSessionId.HasValue)
        {
            var interrupted=await repository.GetInterruptedSessionsAsync(ct);
            if(interrupted.Any(value=>value.SessionId==saveSet.ActiveSessionId.Value))return false;
            saveSet.ActiveSessionId=null;
        }
        var reviews=new List<CloudConflictReview>();
        foreach(var conflict in conflicts){var review=await ReviewConflictAsync(conflict.ConflictId,ct);if(review is null||!review.PayloadsEqual)return false;reviews.Add(review);}
        var state=await remote.ReadStateAsync(saveSet.GameId,ct);if(state?.CurrentCommitId is not string currentCommitId||state.CurrentPackageId is not string currentPackageId)return false;
        var commits=await remote.ListCommitsAsync(saveSet.GameId,ct);var current=commits.SingleOrDefault(value=>value.CommitId==currentCommitId);if(current is null||!string.Equals(current.PackageId,currentPackageId,StringComparison.Ordinal))return false;
        foreach(var review in reviews)if(!await PackageContentsEqualAsync(saveSet,current.PackageId,review.Remote.PackageId,ct))return false;
        foreach(var conflict in conflicts){conflict.DiscardedCommitId=conflict.LocalCommitId;conflict.RecoveryRetainedUtc=DateTimeOffset.UtcNow;conflict.RecoveryReason="Ramas legacy con payload canónico idéntico reconciliadas sin sustituir archivos de partida.";conflict.ResolvedUtc=DateTimeOffset.UtcNow;await repository.UpsertConflictAsync(conflict,ct);}
        saveSet.BaseCommitId=saveSet.CurrentCommitId=current.CommitId;saveSet.CurrentPackageId=current.PackageId;saveSet.PreviousPackageId=state.PreviousPackageId;saveSet.HasLocalChanges=false;saveSet.HasValidLocalCopy=true;saveSet.RemoteRepairPending=false;saveSet.RemoteRepairMessage=null;saveSet.State=CloudEngineState.Synced;saveSet.ResilientActivationVerified=true;
        await repository.UpsertSaveSetAsync(saveSet,ct);await RefreshManualRecoveryAsync(saveSet.GameId,ct);
        return true;
    }

    private async Task<bool> PackageContentsEqualAsync(GameSaveSet saveSet,string leftPackageId,string rightPackageId,CancellationToken ct)
    {
        if(string.Equals(leftPackageId,rightPackageId,StringComparison.Ordinal))return true;
        var left=await ReadCanonicalPayloadAsync(saveSet,leftPackageId,ct);var right=await ReadCanonicalPayloadAsync(saveSet,rightPackageId,ct);return left.Entries.SequenceEqual(right.Entries);
    }

    private async Task<CanonicalPayload> ReadCanonicalPayloadAsync(GameSaveSet saveSet,string packageId,CancellationToken ct)
    {
        ValidateStorageIdentifier(packageId);
        var root=Path.Combine(paths.TempDirectory,"migration-compare-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try
        {
            var destination=Path.Combine(root,packageId+".gshpack");await using(var input=await remote.OpenPackageAsync(saveSet.GameId,packageId,ct))await using(var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,true))await input.CopyToAsync(output,ct);
            var manifest=(await packages.ValidateAsync(destination,saveSet.GameId,saveSet.Id,ct)).Manifest;var source=Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.ExpandEnvironmentVariables(saveSet.Sources.Single().OriginalPath)));var entries=CanonicalPayloadEntries(manifest,source);var fingerprint=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",entries.Select(value=>$"{value.RelativePath}|{value.Size}|{value.Sha256}|{value.IsDirectory}")))));return new(entries,fingerprint,manifest.DeviceId,manifest.CreatedUtc);
        }
        finally{try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}
    }

    private static CloudConflictBranchReview ToReview(RemoteCommit commit,CanonicalPayload payload)=>new(commit.CommitId,commit.ParentCommitId,commit.PackageId,payload.Hash,payload.Entries.Count(value=>!value.IsDirectory),payload.Entries.Where(value=>!value.IsDirectory).Sum(value=>value.Size),payload.CreatedUtc,payload.Entries.Where(value=>!value.IsDirectory).Select(value=>value.RelativePath).ToArray(),payload.DeviceId,true);
    private static IReadOnlyList<string> PayloadDifferences(IReadOnlyList<SavePackageEntry> left,IReadOnlyList<SavePackageEntry> right)
    {
        var local=left.ToDictionary(value=>$"{value.IsDirectory}|{value.RelativePath}",StringComparer.OrdinalIgnoreCase);var remote=right.ToDictionary(value=>$"{value.IsDirectory}|{value.RelativePath}",StringComparer.OrdinalIgnoreCase);return local.Keys.Union(remote.Keys,StringComparer.OrdinalIgnoreCase).Where(key=>!local.TryGetValue(key,out var a)||!remote.TryGetValue(key,out var b)||a.Size!=b.Size||!string.Equals(a.Sha256,b.Sha256,StringComparison.OrdinalIgnoreCase)).Select(key=>key[(key.IndexOf('|')+1)..]).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private sealed record CanonicalPayload(IReadOnlyList<SavePackageEntry> Entries,string Hash,Guid DeviceId,DateTimeOffset CreatedUtc);

    private static IReadOnlyList<SavePackageEntry> CanonicalPayloadEntries(SavePackageManifest manifest,string sourcePath)
    {
        var entries=manifest.Entries;
        foreach(var prefix in LegacyPayloadPrefixes(sourcePath))
        {
            var boundary=prefix+"/";
            if(entries.Count==0||!entries.All(value=>value.RelativePath.StartsWith(boundary,StringComparison.OrdinalIgnoreCase)||value.IsDirectory&&string.Equals(value.RelativePath,prefix,StringComparison.OrdinalIgnoreCase)))continue;
            entries=entries.Where(value=>!(value.IsDirectory&&string.Equals(value.RelativePath,prefix,StringComparison.OrdinalIgnoreCase))).Select(value=>value with{RelativePath=value.RelativePath[boundary.Length..]}).ToList();
            break;
        }
        return entries.OrderBy(value=>value.RelativePath,StringComparer.OrdinalIgnoreCase).ThenBy(value=>value.IsDirectory).ToArray();
    }

    private static IReadOnlyList<string> LegacyPayloadPrefixes(string sourcePath)
    {
        var values=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static void AddSuffixes(ISet<string> destination,IEnumerable<string> parts)
        {
            var segments=parts.Where(value=>!string.IsNullOrWhiteSpace(value)).ToArray();
            for(var index=0;index<segments.Length;index++)destination.Add(string.Join('/',segments[index..]));
        }
        AddSuffixes(values,sourcePath.Replace('\\','/').Split('/',StringSplitOptions.RemoveEmptyEntries));
        var portable=PortableSavePath.TryNormalize(sourcePath);
        if(!string.IsNullOrWhiteSpace(portable))
        {
            var segments=portable.Replace('\\','/').Split('/',StringSplitOptions.RemoveEmptyEntries);
            AddSuffixes(values,segments.Skip(1));
            var root=segments.FirstOrDefault() switch{"%APPDATA%"=>"Roaming","%LOCALAPPDATA%"=>"LocalAppData","%LOCALLOW%"=>"LocalLow","%DOCUMENTS%"=>"Documents",_=>null};
            if(root is not null)AddSuffixes(values,new[]{root}.Concat(segments.Skip(1)));
        }
        return values.Where(value=>value.Length>0).OrderByDescending(value=>value.Count(character=>character=='/')).ThenByDescending(value=>value.Length).ToArray();
    }

    private async Task PreserveGraphConflictAsync(GameSaveSet saveSet, RemoteGraphResult graph, CancellationToken ct)
    {
        await PreserveConflictAsync(saveSet, graph.Tips.Select(value => value.ParentCommitId).Distinct().SingleOrDefault() ?? "initial", graph.Tips[0].CommitId, graph.Tips[1].CommitId, ct);
    }

    private async Task PreserveConflictAsync(GameSaveSet saveSet, string baseCommit, string local, string remoteCommit, CancellationToken ct,string? localPackageId=null)
    {
        saveSet.State = CloudEngineState.Conflict;saveSet.HasLocalChanges=true;
        if(localPackageId is not null){saveSet.CurrentCommitId=local;saveSet.CurrentPackageId=localPackageId;}
        await repository.UpsertConflictAsync(new CloudConflict { GameId = saveSet.GameId, SaveSetId = saveSet.Id, BaseCommitId = baseCommit, LocalCommitId = local, RemoteCommitId = remoteCommit,RecoveryReason=ConflictMessage(baseCommit,local,remoteCommit) }, ct);
        await repository.UpsertSaveSetAsync(saveSet, ct);
    }

    public static bool IsDescendantOrSame(string descendant,string? ancestor,IReadOnlyList<RemoteCommit> commits)
    {
        if(string.IsNullOrWhiteSpace(ancestor))return true;
        var byId=commits.ToDictionary(value=>value.CommitId,StringComparer.Ordinal);var pending=new Stack<string>();var visited=new HashSet<string>(StringComparer.Ordinal);pending.Push(descendant);
        while(pending.Count>0){var current=pending.Pop();if(!visited.Add(current))continue;if(current==ancestor)return true;if(!byId.TryGetValue(current,out var commit))continue;if(!string.IsNullOrWhiteSpace(commit.ParentCommitId))pending.Push(commit.ParentCommitId);foreach(var superseded in commit.SupersedesCommitIds)pending.Push(superseded);}
        return false;
    }
    private static string ConflictMessage(string? baseCommit,string? localCommit,string? remoteCommit)=>$"Conflicto de partidas: base {Short(baseCommit)} · rama local {Short(localCommit)} · rama remota {Short(remoteCommit)}. Ambas ramas se conservaron; ninguna será promovida automáticamente.";
    private static string Short(string? value)=>string.IsNullOrWhiteSpace(value)?"inicial":value.Length<=12?value:value[..12];
    private static Guid TransferOperationId(Guid gameId,string role)=>new(SHA256.HashData(Encoding.UTF8.GetBytes($"{gameId:N}:{role}")).AsSpan(0,16));

    private static HashSet<string> RetainedPackages(IReadOnlyList<RemoteCommit> commits, string current, int depth)
    {
        var byId = commits.ToDictionary(value => value.CommitId, StringComparer.Ordinal);
        var retained = new HashSet<string>(StringComparer.Ordinal);
        var id = current;
        for (var index = 0; index < depth && byId.TryGetValue(id, out var commit); index++)
        {
            retained.Add(commit.PackageId);
            id = commit.ParentCommitId ?? "";
        }
        return retained;
    }

    private Task<CloudLock?> AcquireAsync(Guid saveSetId,CancellationToken ct)=>AcquireLockAsync(saveSetId,".lock",ct);
    private Task<CloudLock?> AcquireRemoteAsync(Guid saveSetId,CancellationToken ct)=>AcquireLockAsync(saveSetId,".remote.lock",ct);
    internal Func<FileStream,CancellationToken,Task>? LockInitializationCheckpoint{get;set;}

    private async Task<CloudLock?> AcquireLockAsync(Guid saveSetId,string suffix,CancellationToken ct)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, shutdown.Token);
        linked.Token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(paths.CloudLockDirectory);
        var file = Path.Combine(paths.CloudLockDirectory, saveSetId.ToString("N") + suffix);
        while (true)
        {
            linked.Token.ThrowIfCancellationRequested();
            FileStream stream;
            try
            {
                // Delete the owned file with its handle, never by path after releasing it.
                stream = new FileStream(file, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,4096,FileOptions.DeleteOnClose);
            }
            catch (IOException error)
            {
                if(!File.Exists(file))
                {
                    // The owner can release between CreateNew and this check.
                    if((error.HResult&0xffff) is 80 or 183 or 32 or 33)continue;
                    throw;
                }
                // A live operation for this GameId owns the state machine.  Join its
                // queue instead of reporting a false "already running" failure.
                try
                {
                    await using var probe = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.Asynchronous|FileOptions.DeleteOnClose);
                    await probe.FlushAsync(linked.Token);
                }
                catch (IOException)
                {
                    await Task.Delay(125, linked.Token);
                    continue;
                }

                continue;
            }
            try
            {
                if(LockInitializationCheckpoint is not null)await LockInitializationCheckpoint(stream,linked.Token);
                await stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes($"{Environment.ProcessId}|{DateTimeOffset.UtcNow:O}|{saveSetId:N}"), linked.Token);
                await stream.FlushAsync(linked.Token);
                stream.Flush(true);
                linked.Token.ThrowIfCancellationRequested();
                return new(stream);
            }
            catch
            {
                await stream.DisposeAsync();
                throw;
            }
        }
    }

    // A user-requested repair is allowed to wait briefly for a non-critical cloud
    // operation already owned by this process.  Returning "already running" here
    // made the UI look like a failed repair and required a second click.
    private async Task<CloudLock?> AcquireForRepairAsync(Guid saveSetId,CancellationToken ct)
    {
        return await AcquireAsync(saveSetId,ct);
    }

    private static RemoteCommit? GetAuthoritativeCurrent(IReadOnlyList<RemoteCommit> commits, RemoteCloudState? state)
    {
        if (state?.CurrentCommitId is not { Length: > 0 } currentId) return null;
        var current = commits.SingleOrDefault(value => value.CommitId == currentId);
        return current is not null && string.Equals(current.PackageId, state.CurrentPackageId, StringComparison.Ordinal)
            ? current
            : null;
    }

    private Task AuditAsync(string type, GameSaveSet set, string operation, string result, string message, CancellationToken ct) =>
        audit.AppendAsync(new AuditEntry { EventType = type, GameId = set.GameId, DeviceId = set.DeviceId, Operation = operation, Result = result, Message = message, CorrelationId = Guid.NewGuid() }, ct);

    private static void LogBestEffort(Action write){try{write();}catch{}}

    private static CloudEngineResult Fail(CloudEngineState state,string message,bool canPlay=false,string? commitId=null,string? packageId=null,Guid? conflictId=null)=>new(false,state,message,canPlay,commitId,packageId,conflictId);

    private static bool HasHealthyLocalProtection(GameSaveSet saveSet)=>saveSet.HasValidLocalCopy&&saveSet.Sources.Count==1&&saveSet.Sources[0].Verified&&Directory.Exists(saveSet.Sources[0].ActivePath);

    private static void ValidateStorageIdentifier(string value)
    {
        SavePackageCodec.ValidateRelativePath(value);
        if(value.Contains('/'))throw new InvalidDataException("La identidad remota no es un nombre de archivo seguro.");
    }

    private static bool IsOffline(Exception ex) => ex is HttpRequestException || ex is GoogleDriveApiException
    {
        StatusCode: not System.Net.HttpStatusCode.NotFound,
        ErrorCode: SaveSyncErrorCode.ProviderUnavailable or SaveSyncErrorCode.RateLimited or SaveSyncErrorCode.AuthenticationRequired or SaveSyncErrorCode.AccessRevoked or SaveSyncErrorCode.QuotaExceeded or SaveSyncErrorCode.AccessDenied
    };

    private sealed class CloudLock(FileStream stream) : IAsyncDisposable
    {
        private int released;
        public async ValueTask ReleaseAsync()
        {
            if(Interlocked.Exchange(ref released,1)!=0)return;
            await stream.DisposeAsync();
        }
        public async ValueTask DisposeAsync()
        {
            await ReleaseAsync();
        }
    }
}
