using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed class FastPreLaunchSaveGuard(ISaveProfileRepository profiles,ICloudStateRepository cloudState,ISaveHealthCheckService health,ISafeSaveRepairService repair,AppPaths paths):IFastPreLaunchSaveGuard
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid,SemaphoreSlim> Gates=[];
    public async Task<FastPreLaunchSaveGuardResult> CheckAndRepairAsync(Guid gameId,CancellationToken ct=default)
    {
        var gate=Gates.GetOrAdd(gameId,_=>new SemaphoreSlim(1,1));await gate.WaitAsync(ct);
        try{return await CheckCoreAsync(gameId,ct);}
        finally{gate.Release();}
    }
    private async Task<FastPreLaunchSaveGuardResult> CheckCoreAsync(Guid gameId,CancellationToken ct)
    {
        var saveSet=await cloudState.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct);
        if(saveSet?.State is CloudEngineState.Conflict or CloudEngineState.NeedsAttention or CloudEngineState.RecoveryRequired)
            return new(false,saveSet.State==CloudEngineState.Conflict?"Existe un conflicto de partidas pendiente. Las ramas están conservadas y el juego no se iniciará hasta resolverlo.":"La protección de partidas requiere atención antes de iniciar el juego.");
        var profile=(await profiles.GetByGameAsync(gameId,ct)).Where(value=>value.DeviceId==paths.CurrentDeviceId).OrderByDescending(value=>value.ModifiedUtc).FirstOrDefault();
        if(profile is null)return new(false,"No existe una configuración local de partidas para este equipo.");
        var result=await health.CheckAsync(new(gameId,paths.CurrentDeviceId,profile,saveSet,false),ct);
        if(result.State==SaveHealthState.ProtectionCorrect||result.State==SaveHealthState.Repairable&&result.RepairKind==SaveHealthRepairKind.None)return new(true,"Protección local verificada.",false,result);
        if(result.State!=SaveHealthState.Repairable||result.RepairKind is not (SaveHealthRepairKind.MissingJunction or SaveHealthRepairKind.BrokenJunction))return new(false,result.Message,false,result);
        var repaired=await repair.RepairAsync(result,ct);if(!repaired.Success)return new(false,repaired.Message,false,result);
        var verified=await health.CheckAsync(new(gameId,paths.CurrentDeviceId,profile,saveSet,false),ct);
        var safe=verified.State==SaveHealthState.ProtectionCorrect||verified.State==SaveHealthState.Repairable&&verified.RepairKind==SaveHealthRepairKind.None;
        return safe
            ?new(true,"Junction reparado automáticamente; la protección local vuelve a ser correcta.",true,verified)
            :new(false,"El junction se recreó, pero la protección no pudo verificarse. "+verified.Message,true,verified);
    }
}
