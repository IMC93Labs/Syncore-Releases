using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed class GameCloudStatusService(
    IGameRepository games,IGameInstallationRepository installations,ISaveProfileRepository profiles,
    ICloudStateRepository cloud,AppPaths paths)
{
    public async Task<IReadOnlyList<GameCloudStatus>> GetAllAsync(CancellationToken ct=default)
    {
        var gameValues=(await games.GetAllAsync(ct)).Where(value=>!value.IsRemovedFromLibrary).ToArray();var installationValues=(await installations.GetAllAsync(ct)).Where(value=>value.DeviceId==paths.CurrentDeviceId).ToDictionary(value=>value.GameId);var profileValues=await profiles.GetAllAsync(ct);var saveSets=await cloud.GetSaveSetsAsync(ct);var incomplete=await cloud.GetIncompleteOperationsAsync(ct);var result=new List<GameCloudStatus>();
        foreach(var saveSet in saveSets.Where(value=>value.DeviceId==paths.CurrentDeviceId))
        {
            var game=gameValues.FirstOrDefault(value=>value.Id==saveSet.GameId);if(game is null)continue;installationValues.TryGetValue(game.Id,out var installation);var gameProfiles=profileValues.Where(value=>value.GameId==game.Id).ToArray();
            var installationValid=installation is{IsInstalled:true}&&((!string.IsNullOrWhiteSpace(installation.ExecutablePath)&&File.Exists(installation.ExecutablePath))||(!string.IsNullOrWhiteSpace(installation.ShortcutPath)&&File.Exists(installation.ShortcutPath)));
            var executableValid=game.IsStorageOnly||installationValid;
            var protectedLocal=saveSet.Sources.Count==1&&saveSet.Sources[0].Verified&&Directory.Exists(saveSet.Sources[0].ActivePath)||gameProfiles.Any(value=>value.JunctionStatus.Equals("Active",StringComparison.OrdinalIgnoreCase)&&!string.IsNullOrWhiteSpace(value.LocalCachePath)&&Directory.Exists(value.LocalCachePath));
            var remoteMetadataOnly=!installationValid&&saveSet.Sources.Count==0&&saveSet.RemoteProtocolVersion==RemoteProtocolVersion.ResilientPackageV2&&!string.IsNullOrWhiteSpace(saveSet.CurrentPackageId)&&!string.IsNullOrWhiteSpace(saveSet.CurrentCommitId);
            var legacyPending=saveSet.RemoteProtocolVersion==RemoteProtocolVersion.LegacyGenerationV1&&saveSet.LegacyMigrationState!=LegacyMigrationState.ResilientActive;
            var hasConflict=saveSet.State==CloudEngineState.Conflict||(await cloud.GetOpenConflictsAsync(game.Id,ct)).Any(value=>value.SaveSetId==saveSet.Id);
            var pendingOperations=incomplete.Where(value=>value.SaveSetId==saveSet.Id).ToArray();
            var unpublishedLocalHead=!string.IsNullOrWhiteSpace(saveSet.LocalHeadPackageId)?saveSet.LocalHeadPackageId!=saveSet.CurrentPackageId:!string.IsNullOrWhiteSpace(saveSet.LocalHeadCommitId)&&saveSet.LocalHeadCommitId!=saveSet.CurrentCommitId;
            if(saveSet.HasLocalChanges&&unpublishedLocalHead)
                pendingOperations=pendingOperations.Concat((await cloud.GetOperationsForGameAsync(game.Id,ct)).Where(value=>value.SaveSetId==saveSet.Id&&value.Stage==CloudOperationStage.Blocked
                    &&(!string.IsNullOrWhiteSpace(saveSet.LocalHeadPackageId)&&value.PackageId==saveSet.LocalHeadPackageId||!string.IsNullOrWhiteSpace(saveSet.LocalHeadCommitId)&&value.CommitId==saveSet.LocalHeadCommitId))).DistinctBy(value=>value.OperationId).ToArray();
            var noPending=!hasConflict&&!saveSet.RemoteRepairPending&&!saveSet.ProtectedHistoryRecoveryPending&&!saveSet.HasLocalChanges&&saveSet.ActiveSessionId is null&&pendingOperations.Length==0;
            var package=string.IsNullOrWhiteSpace(saveSet.CurrentPackageId)?null:await cloud.GetPackageAsync(saveSet.CurrentPackageId,ct);
            var packageVerified=package is{Verified:true}&&package.PackageId==saveSet.CurrentPackageId&&package.GameId==saveSet.GameId&&package.SaveSetId==saveSet.Id;
            var allSynced=protectedLocal&&saveSet.Sources.Count==1&&noPending&&!string.IsNullOrWhiteSpace(saveSet.CurrentCommitId)&&packageVerified&&saveSet.RemoteProtocolVersion==RemoteProtocolVersion.ResilientPackageV2&&(saveSet.LegacyMigrationState is LegacyMigrationState.ResilientActive or LegacyMigrationState.LegacyUnknown)&&saveSet.ResilientActivationVerified&&saveSet.State==CloudEngineState.Synced;
            var overall=hasConflict?"Conflicto de partidas":saveSet.ProtectedHistoryRecoveryPending?"Recuperación de historial pendiente":saveSet.RemoteRepairPending?"Reparación de nube pendiente":saveSet.State is CloudEngineState.NeedsAttention or CloudEngineState.RecoveryRequired||pendingOperations.Any(value=>value.Stage==CloudOperationStage.Blocked)?"Revisión de partidas pendiente":saveSet.State==CloudEngineState.OfflinePending?"Sin conexión · Sincronización pendiente":saveSet.State==CloudEngineState.Playing?"Juego en ejecución":saveSet.ActiveSessionId is not null||pendingOperations.Length>0||saveSet.HasLocalChanges||IsPendingState(saveSet.State)?"Sincronización pendiente":saveSet.ManualRecoveryPending?"Partidas protegidas · Recuperación manual pendiente":allSynced?"Todo sincronizado":remoteMetadataOnly?"Pendiente de vincular":saveSet.ResilientActivationVerified&&!packageVerified?"Paquete pendiente de verificación":saveSet.ResilientActivationVerified&&!protectedLocal&&!saveSet.LocalRoutePending?"Protección local necesita revisión":!executableValid?"Falta localizar el juego":legacyPending?saveSet.LegacyMigrationState switch{LegacyMigrationState.LegacyVerified=>"Preparado para migrar",LegacyMigrationState.MigrationPrepared=>"Preparado para migrar",LegacyMigrationState.MigrationInProgress=>"Migrando",LegacyMigrationState.MigrationFailedRecoverable=>"Necesita revisión",_=>"Migración de nube pendiente"}:saveSet.ResilientActivationVerified?"Nube resiliente activa":"Pendiente de activación";
            result.Add(new(game.Id,game.Name,installationValid?"Instalación vinculada":"No instalado en este equipo",protectedLocal?"Partida local protegida":remoteMetadataOnly?"Sin partida local en este equipo":"Partida local necesita revisión",legacyPending?"Sistema anterior detectado":saveSet.ResilientActivationVerified?"Nube resiliente activa":remoteMetadataOnly?"Paquete remoto pendiente de verificar":"Sin protocolo remoto verificado",saveSet.ResilientActivationVerified?"Motor resiliente activo":remoteMetadataOnly?"Se comprobará al vincular la instalación":"Pendiente de activación",overall,executableValid&&protectedLocal&&!legacyPending,!executableValid,legacyPending,saveSet.LegacyMigrationState==LegacyMigrationState.MigrationPrepared,(saveSet.Sources.Count==1?saveSet.Sources[0].ActivePath:null)??gameProfiles.FirstOrDefault()?.LocalCachePath,legacyPending?gameProfiles.FirstOrDefault()?.RepositoryPath:null,saveSet.RemoteProtocolVersion,saveSet.LegacyMigrationState){StatusDetails=string.Join("\n",new[]{
                saveSet.ProtectedHistoryRecoveryPending?saveSet.ProtectedHistoryRecoveryMessage:null,
                saveSet.RemoteRepairPending?saveSet.RemoteRepairMessage:null,
                saveSet.ManualRecoveryPending?saveSet.ManualRecoveryMessage:null,
                string.Join("\n",pendingOperations.Select(value=>value.Error).Where(value=>!string.IsNullOrWhiteSpace(value)).Distinct()),
                !installationValid?"Juego no instalado en este equipo. Usa Configurar en este equipo cuando lo instales; sus partidas se conservan independientemente de la instalación.":null,
                overall switch{
                    "Paquete pendiente de verificación"=>"El paquete actual todavía no consta verificado en este equipo. Se comprobará durante la sincronización; no se confirma que esté sincronizado ni se presupone corrupción.",
                    "Pendiente de vincular"=>"Catálogo remoto importado; este equipo todavía no tiene una copia local vinculada ni verificada. Configura la instalación cuando quieras utilizarla. No es un fallo de transferencia.",
                    "Falta localizar el juego"=>"Juego no vinculado en este equipo; no es un error de transferencia. Usa Configurar en este equipo cuando lo instales.",
                    "Conflicto de partidas"=>"Las alternativas se conservan. Abre Partidas y nube del juego para revisar y elegir una versión.",
                    "Sin conexión · Sincronización pendiente"=>"Se conserva el trabajo pendiente. SYNCORE reintentará automáticamente cuando haya conexión y venza la espera de reintento.",
                    "Sincronización pendiente"=>"Hay cambios u operaciones pendientes; consulta Transferencias. No se confirma la sincronización hasta verificarlas.",
                    "Juego en ejecución"=>"La comprobación final se realizará al cerrar el juego.",
                    "Todo sincronizado"=>"Paquete y recuperación auxiliar verificados.",
                    _=>"Consulta Partidas y nube del juego para revisar la protección y las decisiones pendientes. No borres ni restaures archivos manualmente."
                }}.Where(value=>!string.IsNullOrWhiteSpace(value)))});
        }
        return result;
    }
    private static bool IsPendingState(CloudEngineState state)=>state is CloudEngineState.PreflightChecking or CloudEngineState.DownloadPending or CloudEngineState.Downloading or CloudEngineState.ApplyingDownload or CloudEngineState.ReadyToPlay
        or CloudEngineState.WaitingForStability or CloudEngineState.CreatingSnapshot or CloudEngineState.ProtectedLocally or CloudEngineState.PackagePending or CloudEngineState.Uploading or CloudEngineState.VerifyingRemote or CloudEngineState.Publishing or CloudEngineState.CleanupPending or CloudEngineState.InterruptedSession;
}
