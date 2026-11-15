namespace SynCore.Core;

public enum SaveHealthState { ProtectionCorrect, Repairable, RequiresAttention, Unprotected }
public enum SavePathEntryKind { Missing, Directory, ReparsePoint, Other, Inaccessible }
public enum SaveHealthRepairKind { None, MissingJunction, BrokenJunction, RemoteCurrentRecovery, UnknownLocalConflict }

public sealed record RemoteSaveRecoveryInfo(bool HasValidCurrent,string? CurrentCommitId=null,string? CurrentPackageId=null,string? PreviousPackageId=null,bool QueryFailed=false);
public sealed record SaveHealthCheckRequest(Guid GameId, Guid DeviceId, SaveProfile? Profile, GameSaveSet? SaveSet, bool IsDriveAvailable,RemoteSaveRecoveryInfo? RemoteRecovery=null);
public sealed record SaveHealthResult(Guid GameId, SaveHealthState State, string Message, string? SavePath, string? SaveCachePath, string? JunctionTarget, bool HasPendingSynchronization, string RemoteState,SaveHealthRepairKind RepairKind=SaveHealthRepairKind.None,string? RemoteCurrentCommitId=null,string? RemoteCurrentPackageId=null,string? RemotePreviousPackageId=null)
{
    public bool CanRepairSafely=>State==SaveHealthState.Repairable&&RepairKind!=SaveHealthRepairKind.None;
    public string DisplayText=>State switch
    {
        SaveHealthState.ProtectionCorrect=>"\U0001F7E2 Protección correcta",
        SaveHealthState.Repairable=>RepairKind==SaveHealthRepairKind.RemoteCurrentRecovery?"\U0001F7E1 Se puede recuperar":"\U0001F7E1 Se puede reparar",
        SaveHealthState.RequiresAttention=>"\U0001F534 Requiere atención",
        _=>"⚪ Partidas sin proteger"
    };
}

public interface ISaveHealthFileSystem
{
    bool DirectoryExists(string path);
    SavePathEntryKind GetEntryKind(string path);
    string? GetReparseTarget(string path);
}

public sealed record SafeSaveRepairResult(bool Success,string Message);
public interface ISafeJunctionRepairPlatform { Task<SafeSaveRepairResult> RecreateAsync(string savePath,string saveCachePath,SaveHealthRepairKind kind,CancellationToken ct=default); }
public interface ISafeSaveRepairService { Task<SafeSaveRepairResult> RepairAsync(SaveHealthResult health,CancellationToken ct=default);Task<IReadOnlyDictionary<Guid,SafeSaveRepairResult>> RepairAllAsync(IEnumerable<SaveHealthResult> health,CancellationToken ct=default); }
public interface ISafeRemoteSaveRecoveryService
{
    Task<RemoteSaveRecoveryInfo> ProbeAsync(Guid gameId,CancellationToken ct=default);
    Task<SafeSaveRepairResult> PreserveUnknownLocalAsync(SaveHealthResult health,CancellationToken ct=default);
}

public sealed class SafeSaveRepairService(ISafeJunctionRepairPlatform platform):ISafeSaveRepairService
{
    public Task<SafeSaveRepairResult> RepairAsync(SaveHealthResult health,CancellationToken ct=default)
    {
        if(!health.CanRepairSafely||string.IsNullOrWhiteSpace(health.SavePath)||string.IsNullOrWhiteSpace(health.SaveCachePath))return Task.FromResult(new SafeSaveRepairResult(false,"Este estado no admite reparación automática segura."));
        return platform.RecreateAsync(health.SavePath,health.SaveCachePath,health.RepairKind,ct);
    }
    public async Task<IReadOnlyDictionary<Guid,SafeSaveRepairResult>> RepairAllAsync(IEnumerable<SaveHealthResult> health,CancellationToken ct=default)
    {
        var results=new Dictionary<Guid,SafeSaveRepairResult>();foreach(var item in health.Where(value=>value.CanRepairSafely)){ct.ThrowIfCancellationRequested();results[item.GameId]=await RepairAsync(item,ct);}return results;
    }
}

public interface ISaveHealthCheckService
{
    Task<SaveHealthResult> CheckAsync(SaveHealthCheckRequest request,CancellationToken ct=default);
}

public sealed record FastPreLaunchSaveGuardResult(bool Success,string Message,bool Repaired=false,SaveHealthResult? Health=null);
public interface IFastPreLaunchSaveGuard
{
    Task<FastPreLaunchSaveGuardResult> CheckAndRepairAsync(Guid gameId,CancellationToken ct=default);
}

public sealed class SaveHealthCheckService(IJunctionService junctions,ISaveHealthFileSystem fileSystem):ISaveHealthCheckService
{
    public async Task<SaveHealthResult> CheckAsync(SaveHealthCheckRequest request,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        var profile=request.Profile;var savePath=profile?.NormalizedPath?.Trim();var cache=profile?.LocalCachePath?.Trim();
        if(profile is null||string.IsNullOrWhiteSpace(savePath))return new(request.GameId,SaveHealthState.Unprotected,"No hay una ruta de partidas configurada.",null,cache,profile?.JunctionTarget,false,request.IsDriveAvailable?(request.SaveSet?.State.ToString()??"Desconocido"):"No disponible");
        if(profile.GameId!=request.GameId||profile.DeviceId!=request.DeviceId||string.IsNullOrWhiteSpace(cache)||!Same(profile.JunctionTarget,cache))return Result(SaveHealthState.RequiresAttention,"La configuración local de protección no es coherente.");
        if(!fileSystem.DirectoryExists(cache))
        {
            var entryWithoutCache=fileSystem.GetEntryKind(savePath);
            if(request.RemoteRecovery?.HasValidCurrent==true)
            {
                if(entryWithoutCache==SavePathEntryKind.Missing)return Result(SaveHealthState.Repairable,"El SaveCache se ha perdido, pero hay una copia Current verificable que se puede recuperar.",repairKind:SaveHealthRepairKind.RemoteCurrentRecovery);
                if(entryWithoutCache==SavePathEntryKind.Directory)return Result(SaveHealthState.RequiresAttention,"Existe una partida local sin base reconocida y también una copia Current remota. Se conservarán ambas sin elegir por fecha.",repairKind:SaveHealthRepairKind.UnknownLocalConflict);
            }
            return Result(SaveHealthState.RequiresAttention,request.RemoteRecovery?.QueryFailed==true?"No se pudo confirmar el estado remoto; no se modificará ni publicará la partida local.":"No se encuentra el SaveCache local.");
        }
        var entry=fileSystem.GetEntryKind(savePath);
        if(entry==SavePathEntryKind.Missing)return Result(SaveHealthState.Repairable,"El SaveCache está disponible, pero falta el junction de la partida.",repairKind:SaveHealthRepairKind.MissingJunction);
        if(entry==SavePathEntryKind.Directory)return Result(SaveHealthState.RequiresAttention,"Hay una carpeta real inesperada donde debería existir el junction.");
        if(entry!=SavePathEntryKind.ReparsePoint)return Result(SaveHealthState.RequiresAttention,"No se pudo confirmar de forma segura el tipo de la ruta de partidas.");
        var inspected=await junctions.InspectAsync(savePath,cache,ct);
        if(!inspected.Success||!inspected.JunctionVerified)
        {
            var actualTarget=fileSystem.GetReparseTarget(savePath);
            if(Same(actualTarget,cache))return Result(SaveHealthState.Repairable,"El junction está roto, pero su destino coincide inequívocamente con el SaveCache.",actualTarget,repairKind:SaveHealthRepairKind.BrokenJunction);
            return Result(SaveHealthState.RequiresAttention,"El junction no apunta al SaveCache correcto.",actualTarget??inspected.TargetPath);
        }
        var state=ClassifySync(request.SaveSet,out var pending,out var syncMessage);
        if(state!=SaveHealthState.ProtectionCorrect)return Result(state,syncMessage,inspected.TargetPath,pending);
        if(request.IsDriveAvailable&&request.SaveSet is null)return Result(SaveHealthState.RequiresAttention,"Google Drive está disponible, pero el estado remoto de este juego es desconocido.",inspected.TargetPath);
        return Result(SaveHealthState.ProtectionCorrect,"SaveCache y junction verificados; la configuración local es coherente.",inspected.TargetPath,false);

        SaveHealthResult Result(SaveHealthState health,string message,string? target=null,bool pending=false,SaveHealthRepairKind repairKind=SaveHealthRepairKind.None)=>new(request.GameId,health,message,savePath,cache,target??profile.JunctionTarget,pending,request.IsDriveAvailable?(request.SaveSet?.State.ToString()??"Desconocido"):"No disponible",repairKind,request.RemoteRecovery?.CurrentCommitId,request.RemoteRecovery?.CurrentPackageId,request.RemoteRecovery?.PreviousPackageId);
    }

    private static SaveHealthState ClassifySync(GameSaveSet? saveSet,out bool pending,out string message)
    {
        pending=false;message="";
        if(saveSet is null)return SaveHealthState.ProtectionCorrect;
        if(saveSet.State is CloudEngineState.Conflict or CloudEngineState.NeedsAttention or CloudEngineState.RecoveryRequired){message="La sincronización requiere revisión antes de considerarse segura.";return SaveHealthState.RequiresAttention;}
        if(saveSet.State is CloudEngineState.PackagePending or CloudEngineState.Uploading or CloudEngineState.VerifyingRemote or CloudEngineState.Publishing or CloudEngineState.CleanupPending or CloudEngineState.OfflinePending or CloudEngineState.DownloadPending or CloudEngineState.Downloading or CloudEngineState.ApplyingDownload or CloudEngineState.InterruptedSession){pending=true;message="La protección local es válida y hay sincronización pendiente.";return SaveHealthState.Repairable;}
        return SaveHealthState.ProtectionCorrect;
    }

    private static bool Same(string? left,string? right)
    {
        if(string.IsNullOrWhiteSpace(left)||string.IsNullOrWhiteSpace(right))return false;
        try{return Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),StringComparison.OrdinalIgnoreCase);}catch{return false;}
    }
}
