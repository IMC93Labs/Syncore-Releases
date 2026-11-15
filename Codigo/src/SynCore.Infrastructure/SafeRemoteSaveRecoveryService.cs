using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed class SafeRemoteSaveRecoveryService(IImmutableCloudStore remote,ICloudStateRepository cloudState,StableSnapshotService snapshots,AppPaths paths):ISafeRemoteSaveRecoveryService
{
    public async Task<RemoteSaveRecoveryInfo> ProbeAsync(Guid gameId,CancellationToken ct=default)
    {
        try
        {
            var state=await remote.ReadStateAsync(gameId,ct);
            var valid=state?.GameId==gameId&&state.SaveSetId==CloudIdentity.SaveSetId(gameId)&&!string.IsNullOrWhiteSpace(state.CurrentCommitId)&&!string.IsNullOrWhiteSpace(state.CurrentPackageId);
            return new(valid,state?.CurrentCommitId,state?.CurrentPackageId,state?.PreviousPackageId);
        }
        catch(OperationCanceledException){throw;}
        catch(Exception){return new(false,QueryFailed:true);}
    }

    public async Task<SafeSaveRepairResult> PreserveUnknownLocalAsync(SaveHealthResult health,CancellationToken ct=default)
    {
        if(health.RepairKind!=SaveHealthRepairKind.UnknownLocalConflict||string.IsNullOrWhiteSpace(health.SavePath)||!Directory.Exists(health.SavePath))return new(false,"No existe una partida local desconocida que conservar.");
        var gameRoot=Path.Combine(paths.RecoveryDirectory,health.GameId.ToString("N"),"unknown-local");Directory.CreateDirectory(gameRoot);
        var contentHash=await snapshots.CalculateContentHashAsync(health.SavePath,ct);string? snapshot=null;
        foreach(var candidate in Directory.EnumerateDirectories(gameRoot).OrderByDescending(value=>value,StringComparer.OrdinalIgnoreCase))
        {
            try{if(await snapshots.CalculateContentHashAsync(candidate,ct)==contentHash){snapshot=candidate;break;}}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}
        }
        if(snapshot is null)
        {
            snapshot=Path.Combine(gameRoot,Guid.NewGuid().ToString("N"));
            var protectedCopy=await snapshots.CreateAsync(health.SavePath,snapshot,2,TimeSpan.FromMilliseconds(10),ct);
            if(protectedCopy.ContentHash!=contentHash)throw new IOException("La partida cambió durante su conservación; se reintentará sin sustituir ninguna copia.");
        }
        if(await snapshots.CalculateContentHashAsync(snapshot,ct)!=contentHash||await snapshots.CalculateContentHashAsync(health.SavePath,ct)!=contentHash)throw new IOException("La copia de recuperación no coincide con la partida local actual; se conserva sin declarar la protección completa.");
        var state=await cloudState.GetSaveSetAsync(health.GameId,paths.CurrentDeviceId,ct)??new GameSaveSet{Id=CloudIdentity.SaveSetId(health.GameId),GameId=health.GameId,DeviceId=paths.CurrentDeviceId};
        state.State=CloudEngineState.NeedsAttention;state.CurrentCommitId=health.RemoteCurrentCommitId??state.CurrentCommitId;state.BaseCommitId=null;state.CurrentPackageId=health.RemoteCurrentPackageId??state.CurrentPackageId;state.PreviousPackageId=health.RemotePreviousPackageId??state.PreviousPackageId;state.HasLocalChanges=false;state.HasValidLocalCopy=false;state.UpdatedUtc=DateTimeOffset.UtcNow;await cloudState.UpsertSaveSetAsync(state,ct);
        var localCommitId="local-preserved-"+Path.GetFileName(snapshot);var remoteCommitId=state.CurrentCommitId??"current-remoto";
        if(!(await cloudState.GetOpenConflictsAsync(health.GameId,ct)).Any(value=>value.SaveSetId==CloudIdentity.SaveSetId(health.GameId)&&value.BaseCommitId=="sin-base-local"&&value.LocalCommitId==localCommitId&&value.RemoteCommitId==remoteCommitId))
            await cloudState.UpsertConflictAsync(new CloudConflict{GameId=health.GameId,SaveSetId=CloudIdentity.SaveSetId(health.GameId),BaseCommitId="sin-base-local",LocalCommitId=localCommitId,RemoteCommitId=remoteCommitId,RecoveryReason="Partida local sin base reconocida conservada antes de recuperación remota"},ct);
        return new(true,"La partida local desconocida se ha conservado. Requiere atención antes de elegir entre la copia protegida y la local.");
    }
}
