using System.Security.Cryptography;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed class ConfigureThisDeviceService(
    IRemoteLibraryService library,
    IGameRepository games,
    IGameInstallationRepository installations,
    ISaveProfileRepository profiles,
    ICloudStateRepository cloudState,
    IImmutableCloudStore remote,
    IExecutableInspectionService executables,
    IPathSafetyService pathSafety,
    IJunctionService junctions,
    StableSnapshotService snapshots,
    SavePackageCodec packages,
    IRemoteRecoveryJournal journal,
    AppPaths paths,
    IJunctionOperationRepository? junctionOperations=null) : IConfigureThisDeviceService
{
    private static readonly HashSet<string> InitialOnlyExtensions = new(StringComparer.OrdinalIgnoreCase) { ".ini", ".cfg", ".log" };
    private static readonly ConcurrentDictionary<string,FileStream> AdoptionLocks=new(StringComparer.OrdinalIgnoreCase);

    public async Task<IReadOnlyList<Guid>> ReconcileCompletedRecoveriesAsync(CancellationToken ct=default)
    {
        var operations=await journal.ListAsync(ct);
        var changed=new HashSet<Guid>();
        foreach(var completed in operations.Where(value=>value.Stage==RecoveryOperationStage.Completed
            &&value.Choice==RemoteSaveChoice.Cloud&&value.DeviceId==paths.CurrentDeviceId
            &&!string.IsNullOrWhiteSpace(value.PreviousJunctionTarget)))
        {
            var set=await cloudState.GetSaveSetAsync(completed.GameId,paths.CurrentDeviceId,ct);
            if(set is null||set.State!=CloudEngineState.Synced||!set.HasValidLocalCopy
                ||set.CurrentCommitId!=completed.RemoteCommitId||set.CurrentPackageId!=completed.RemotePackageId
                ||!set.Sources.Any(value=>SameRecordedPath(value.OriginalPath,completed.OriginalSavePath)
                    &&SameRecordedPath(value.ActivePath,completed.ManagedSavePath)&&value.Verified))continue;
            var installation=await installations.GetAsync(completed.GameId,paths.CurrentDeviceId,ct);
            if(installation is not{IsInstalled:true}||!SameRecordedPath(installation.ExecutablePath,completed.ExecutablePath)
                ||!File.Exists(completed.ExecutablePath))continue;
            var profile=(await profiles.GetByGameAsync(completed.GameId,ct)).SingleOrDefault(value=>value.DeviceId==paths.CurrentDeviceId
                &&SameRecordedPath(value.NormalizedPath,completed.OriginalSavePath)
                &&SameRecordedPath(value.JunctionTarget,completed.ManagedSavePath)&&value.ActiveJunctionOperationId.HasValue);
            if(profile is null||!(await junctions.VerifyAsync(profile.ActiveJunctionOperationId!.Value,ct)).Success)continue;
            foreach(var conflict in (await cloudState.GetOpenConflictsAsync(completed.GameId,ct)).Where(value=>value.SaveSetId==set.Id
                &&value.RemoteCommitId==completed.RemoteCommitId&&value.LocalCommitId.StartsWith("local-",StringComparison.Ordinal)))
            {
                if(!Guid.TryParseExact(conflict.LocalCommitId[6..],"N",out var earlierId))continue;
                var earlier=operations.SingleOrDefault(value=>value.OperationId==earlierId&&value.GameId==completed.GameId
                    &&value.DeviceId==completed.DeviceId&&(value.Stage is RecoveryOperationStage.Completed or RecoveryOperationStage.ReviewRequired)
                    &&value.Choice==RemoteSaveChoice.KeepBoth);
                if(earlier?.RecoveryCopyPath is not string copy||!IsWithin(paths.RecoveryDirectory,copy)
                    ||!Directory.Exists(copy)||!Directory.EnumerateFiles(copy,"*",SearchOption.AllDirectories).Any())continue;
                if((File.GetAttributes(copy)&FileAttributes.ReparsePoint)!=0
                    ||Directory.EnumerateFileSystemEntries(copy,"*",SearchOption.AllDirectories)
                        .Any(value=>(File.GetAttributes(value)&FileAttributes.ReparsePoint)!=0))continue;
                await snapshots.CalculateContentHashAsync(copy,ct);
                conflict.RecoveryRetainedUtc=DateTimeOffset.UtcNow;
                conflict.RecoveryReason="La partida local anterior permanece en "+copy+"; la copia de Drive elegida posteriormente está activa.";
                conflict.ResolvedUtc=DateTimeOffset.UtcNow;
                await cloudState.UpsertConflictAsync(conflict,ct);
                changed.Add(completed.GameId);
            }
        }
        await CleanupCompletedRecoveryBackupsAsync(operations,ct);
        return changed.ToArray();
    }

    private async Task CleanupCompletedRecoveryBackupsAsync(IReadOnlyList<RecoveryOperation> recoveries,CancellationToken ct)
    {
        if(junctionOperations is null)return;
        var incompleteCloud=await cloudState.GetIncompleteOperationsAsync(ct);
        var incompleteJunctions=await junctionOperations.GetIncompleteAsync(ct);
        foreach(var completed in recoveries.Where(value=>value.Stage==RecoveryOperationStage.Completed&&value.DeviceId==paths.CurrentDeviceId))
        {
            var profile=(await profiles.GetByGameAsync(completed.GameId,ct)).SingleOrDefault(value=>value.DeviceId==completed.DeviceId
                &&SameRecordedPath(value.NormalizedPath,completed.OriginalSavePath)
                &&SameRecordedPath(value.JunctionTarget,completed.ManagedSavePath)&&value.ActiveJunctionOperationId.HasValue);
            if(profile is null)continue;
            var junction=await junctionOperations.GetAsync(profile.ActiveJunctionOperationId!.Value,ct);
            if(junction is null||junction.State!=JunctionOperationState.Active||string.IsNullOrWhiteSpace(junction.BackupPath)
                ||junction.GameId!=completed.GameId||junction.DeviceId!=completed.DeviceId||junction.SaveProfileId!=profile.Id
                ||!SameRecordedPath(junction.SourcePath,completed.OriginalSavePath)
                ||!SameRecordedPath(junction.TargetPath,completed.ManagedSavePath))continue;
            if(recoveries.Any(value=>value.OperationId!=completed.OperationId&&value.GameId==completed.GameId
                &&value.DeviceId==completed.DeviceId&&value.Stage!=RecoveryOperationStage.Completed
                &&SameRecordedPath(value.OriginalSavePath,completed.OriginalSavePath)))continue;
            if(incompleteJunctions.Any(value=>value.OperationId!=junction.OperationId
                &&(SameRecordedPath(value.SourcePath,junction.SourcePath)||SameRecordedPath(value.BackupPath,junction.BackupPath))))continue;
            var set=await cloudState.GetSaveSetAsync(completed.GameId,completed.DeviceId,ct);
            if(set is null||set.State!=CloudEngineState.Synced||!set.HasValidLocalCopy
                ||set.PathMigrationOperationId.HasValue||set.MigrationOperationId.HasValue
                ||incompleteCloud.Any(value=>value.SaveSetId==set.Id)
                ||!set.Sources.Any(value=>value.LegacySaveProfileId==profile.Id&&value.Verified
                    &&SameRecordedPath(value.OriginalPath,junction.SourcePath)&&SameRecordedPath(value.ActivePath,junction.TargetPath)))continue;
            if(completed.RemoteCommitId is not null&&(set.CurrentCommitId!=completed.RemoteCommitId||set.CurrentPackageId!=completed.RemotePackageId))continue;
            if(completed.PreviousJunctionTarget is not null)
            {
                if(completed.RecoveryCopyPath is null||!IsWithin(paths.RecoveryDirectory,completed.RecoveryCopyPath))continue;
                var preserved=await junctions.InspectAsync(completed.RecoveryCopyPath,completed.PreviousJunctionTarget,ct);
                if(!preserved.Success||preserved.ReparseTag!=WindowsJunctionService.MountPointReparseTag)continue;
            }
            if(!(await junctions.VerifyAsync(junction.OperationId,ct)).Success)continue;
            await junctions.CleanupRedundantBackupAsync(junction.OperationId,ct);
        }
    }

    public async Task<string?> GetConfirmedManualRecoveryPathAsync(Guid gameId,CancellationToken ct=default)
    {
        var state=await remote.ReadStateAsync(gameId,ct);
        if(state?.SaveSetId==Guid.Empty||string.IsNullOrWhiteSpace(state?.CurrentPackageId))return null;
        var catalog=await library.GetRemoteGameAsync(gameId,ct);
        if(catalog is null||!catalog.SaveSets.Any(value=>value.SaveSetId==state.SaveSetId))return null;
        var portable=await remote.ReadManualRecoveryPortablePathAsync(gameId,state.SaveSetId,state.CurrentPackageId,ct);
        return PortableSavePath.IsSafe(portable)?portable:null;
    }

    public async Task<ConfigureThisDeviceInspection> InspectAsync(Guid gameId, string? executablePath = null, string? savePath = null, CancellationToken ct = default)
    {
        var remoteGame = await library.GetRemoteGameAsync(gameId, ct) ?? throw new InvalidOperationException("El juego no está vinculado al catálogo remoto.");
        var candidates = new List<InstallationCandidate>();
        foreach (var candidate in (string.IsNullOrWhiteSpace(executablePath)?new[] { remoteGame.LastKnownExecutablePathHint }:new[] { executablePath }).Where(value => !string.IsNullOrWhiteSpace(value)))
        {
            try
            {
                var inspected = await executables.InspectAsync(candidate!, null, ct);
                if (!inspected.Success || inspected.IsBlocked || inspected.IsSuspicious) continue;
                var recoveredHint=string.Equals(candidate,remoteGame.LastKnownExecutablePathHint,StringComparison.OrdinalIgnoreCase);
                var info = new FileInfo(inspected.Path);candidates.Add(new(inspected.Path, inspected.WorkingDirectory ?? Path.GetDirectoryName(inspected.Path)!, recoveredHint ? "Última instalación conocida verificada" : "Selección manual verificada", info.Length, info.LastWriteTimeUtc));
            }
            catch(OperationCanceledException){throw;}
            catch(UnauthorizedAccessException){}
            catch(IOException){}
        }
        var requestedSave = savePath ?? remoteGame.LastKnownSavePathHint ?? remoteGame.SaveSets.Select(value => value.LastKnownSavePathHint).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "";
        var save = await InspectSaveAsync(gameId, requestedSave, ct);
        var remoteState=await remote.ReadStateAsync(gameId,ct);
        if(save.State==LocalSaveInspectionState.RecoverableBrokenJunction)
        {
            try{await VerifyCurrentPackageAsync(gameId,remoteState,ct);}
            catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {save=save with{State=LocalSaveInspectionState.BrokenJunction,Message="La propiedad del enlace coincide, pero Current de Drive no superó la verificación: "+ex.Message};}
        }
        var localState=await cloudState.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct);var canRelink=candidates.Count==1&&save.State==LocalSaveInspectionState.ManagedJunction;var canAdopt=candidates.Count==1&&(save.State==LocalSaveInspectionState.PreviousProfileJunction||save.State==LocalSaveInspectionState.ForeignJunction&&remoteState is null&&Directory.Exists(save.ManagedTarget));var conflict=save.State is LocalSaveInspectionState.RealSave or LocalSaveInspectionState.InitialConfigurationOnly;
        var recommendation=Recommendation(save,remoteState is not null,localState?.State);var explanation=save.State==LocalSaveInspectionState.ForeignJunction&&canAdopt?"Se copiará y verificará el contenido en SaveCache. El destino anterior se conservará intacto.":SaveDecisionExplanation(recommendation);
        if(save.State==LocalSaveInspectionState.RecoverableBrokenJunction)
            explanation="La ruta confirmada y el identificador del enlace coinciden con este juego. Current de Drive está verificado. Tras confirmar, se conservará el enlace anterior y se reconstruirá la protección local.";
        var remoteCurrentReady=remoteState?.SaveSetId!=Guid.Empty&&!string.IsNullOrWhiteSpace(remoteState?.CurrentCommitId)&&!string.IsNullOrWhiteSpace(remoteState.CurrentPackageId);
        return new(gameId,candidates,save,candidates.FirstOrDefault()?.ExecutablePath,requestedSave,canRelink,canAdopt,conflict,canRelink?"Localizar instalación":canAdopt?"Usar esta partida y protegerla":conflict?"Continuar":"Configurar de forma segura",explanation,recommendation,remoteCurrentReady?remoteState!.CurrentCommitId:null);
    }

    public async Task<ConfigureThisDeviceResult> ConfigureAsync(ConfigureThisDeviceRequest request, CancellationToken ct = default)
    {
        if (!request.Confirmed || request.Choice == RemoteSaveChoice.Cancel) return new(false, LocalGameConfigurationState.FoundPendingConfiguration, "Configuración cancelada; no se modificó ninguna partida.", request.OperationId);
        var prior = await journal.GetAsync(request.OperationId, ct) ?? await FindPendingBrokenJunctionAsync(request.GameId,request.SavePath,ct);
        if(prior is not null&&(prior.GameId!=request.GameId||prior.DeviceId!=paths.CurrentDeviceId
            ||prior.Choice!=request.Choice||!SameRecordedPath(prior.OriginalSavePath,request.SavePath)
            ||!SameRecordedPath(prior.ExecutablePath,request.ExecutablePath)))
            throw new InvalidDataException("La operación pendiente no corresponde a este juego, equipo, ejecutable y carpeta confirmados.");
        var resuming=prior?.Stage==RecoveryOperationStage.Recoverable;
        if (prior?.Stage == RecoveryOperationStage.Completed)
        {
            var completedProfile=(await profiles.GetByGameAsync(prior.GameId,ct)).SingleOrDefault(value=>value.DeviceId==paths.CurrentDeviceId
                &&SameRecordedPath(value.NormalizedPath,prior.OriginalSavePath));
            var completedCache=completedProfile?.LocalCachePath;
            if(string.IsNullOrWhiteSpace(completedCache)||!Directory.Exists(completedCache)
                ||(File.GetAttributes(completedCache)&FileAttributes.ReparsePoint)!=0
                ||!(await junctions.InspectAsync(prior.OriginalSavePath,completedCache,ct)).Success)
                return new(false,LocalGameConfigurationState.LocalConfigurationIncomplete,"La operación anterior figura como completada, pero su caché o enlace ya no están disponibles. Vuelve a comprobar la ubicación para restaurar Current sin perder datos locales.",request.OperationId,prior.RecoveryCopyPath);
            await snapshots.CalculateContentHashAsync(completedCache,ct);
            await MarkPathConfirmedBestEffortAsync(prior);
            return new(true, LocalGameConfigurationState.InstalledAndConfigured, "Este equipo ya estaba configurado por esta operación.", request.OperationId, prior.RecoveryCopyPath);
        }
        var operation = prior ?? new RecoveryOperation { OperationId = request.OperationId, GameId = request.GameId, DeviceId = paths.CurrentDeviceId, Choice = request.Choice, ExecutablePath = Path.GetFullPath(request.ExecutablePath), OriginalSavePath = Path.GetFullPath(request.SavePath) };
        var managedPath=ResolveManagedPath(request.GameId,request.ManagedSavePathOverride);
        if(prior?.Stage==RecoveryOperationStage.Recoverable && request.ManagedSavePathOverride is null
            && !string.IsNullOrWhiteSpace(prior.ManagedSavePath)
            && Path.GetFileName(prior.ManagedSavePath).StartsWith("ActiveSave-",StringComparison.OrdinalIgnoreCase))
            managedPath=ResolveManagedPath(request.GameId,prior.ManagedSavePath);
        if(!string.IsNullOrWhiteSpace(operation.ManagedSavePath)&&!string.Equals(operation.ManagedSavePath,managedPath,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("La operación pendiente pertenece a otra caché administrada.");
        operation.ManagedSavePath = managedPath;
        await journal.SaveAsync(operation, ct);
        LocalSaveInspection? inspectedSave=null;
        var reusedVerifiedTarget=false;
        try
        {
            var game = await games.GetAsync(request.GameId) ?? throw new InvalidOperationException("El juego remoto ya no existe en la biblioteca local.");
            _ = await library.GetRemoteGameAsync(request.GameId, ct) ?? throw new InvalidOperationException("No hay datos remotos para este juego.");
            var verifiedRemoteState=await remote.ReadStateAsync(request.GameId,ct);var localCloudState=await cloudState.GetSaveSetAsync(request.GameId,paths.CurrentDeviceId,ct);var localSyncPending=localCloudState?.State is CloudEngineState.PackagePending or CloudEngineState.OfflinePending or CloudEngineState.ProtectedLocally;
            if(request.Choice==RemoteSaveChoice.KeepBoth&&(verifiedRemoteState?.CurrentCommitId is null||verifiedRemoteState.CurrentPackageId is null))
                throw new InvalidDataException("No hay un Current verificable en Drive; no se puede activar Drive conservando la partida local.");
            if((request.RequireUnchangedRemoteState||request.ExpectedRemoteCommitId is not null)&&verifiedRemoteState?.CurrentCommitId!=request.ExpectedRemoteCommitId)
                throw new IOException("Current cambió desde la confirmación; no se modificará la partida local.");
            if(verifiedRemoteState?.CurrentPackageId is not null)
            {
                var remoteAlternative=await VerifyCurrentPackageAsync(request.GameId,verifiedRemoteState,ct);
                var verifiedAlternative=await packages.ValidateAsync(remoteAlternative,request.GameId,verifiedRemoteState.SaveSetId,ct);
                await new ProtectedSaveHistoryStore(Path.Combine(paths.Root,"ProtectedSaveHistory"),packages).PreservePackageAsync(remoteAlternative,request.GameId,verifiedRemoteState.SaveSetId,verifiedAlternative.Manifest.DeviceId.ToString(),"Alternativa de Drive conservada antes de elegir",ct);
            }
            var executable = await executables.InspectAsync(operation.ExecutablePath, request.GameId, ct);
            if (!executable.Success || executable.IsBlocked || executable.IsSuspicious) throw new InvalidDataException("El ejecutable seleccionado no superó la comprobación de seguridad.");
            var saveInspection = await InspectSaveAsync(request.GameId, operation.OriginalSavePath, ct, operation.ManagedSavePath);inspectedSave=saveInspection;
            if (saveInspection.State is LocalSaveInspectionState.Blocked or LocalSaveInspectionState.TooGeneral or LocalSaveInspectionState.Locked or LocalSaveInspectionState.BrokenJunction or LocalSaveInspectionState.PreviousProfileActive) throw new InvalidDataException(saveInspection.Message);
            if(request.Choice==RemoteSaveChoice.KeepBoth&&saveInspection.State is not (LocalSaveInspectionState.RealSave or LocalSaveInspectionState.InitialConfigurationOnly))
                throw new InvalidDataException("No hay una partida local legible que se pueda conservar junto al Current de Drive.");
            if(saveInspection.State==LocalSaveInspectionState.RecoverableBrokenJunction&&request.Choice!=RemoteSaveChoice.Cloud)
                throw new InvalidDataException("El enlace antiguo solo puede recuperarse desde un Current verificado de Drive.");

            if(saveInspection.State==LocalSaveInspectionState.ForeignJunction)
            {
                if(verifiedRemoteState is not null)throw new InvalidDataException("Existe una copia Current remota y no se puede demostrar compatibilidad con el junction anterior; se ha conservado todo.");
                if(request.Choice!=RemoteSaveChoice.Local||string.IsNullOrWhiteSpace(saveInspection.ManagedTarget)||!Directory.Exists(saveInspection.ManagedTarget))throw new InvalidDataException("El destino del junction anterior no es inequívoco o no está disponible.");
                await ForeignJunctionMigration.MigrateAsync(operation.OriginalSavePath,saveInspection.ManagedTarget,operation.ManagedSavePath,snapshots,ct);
                await RegisterAsync(game,executable,operation,operation.ManagedSavePath,null,ct);operation.Stage=RecoveryOperationStage.Completed;await journal.SaveAsync(operation,ct);await MarkPathConfirmedBestEffortAsync(operation);
                return new(true,LocalGameConfigurationState.InstalledAndConfigured,"Junction anterior migrado y verificado. Su destino original se ha conservado como copia independiente.",request.OperationId,saveInspection.ManagedTarget);
            }

            if (saveInspection.State is LocalSaveInspectionState.ManagedJunction or LocalSaveInspectionState.PreviousProfileJunction)
            {
                if(!Directory.Exists(saveInspection.ManagedTarget!)||(File.GetAttributes(saveInspection.ManagedTarget!)&FileAttributes.ReparsePoint)!=0)
                    throw new IOException("El destino del enlace anterior no contiene una caché local utilizable; vuelve a comprobar la ubicación para restaurar Current.");
                await snapshots.CalculateContentHashAsync(saveInspection.ManagedTarget!,ct);
                if(saveInspection.State==LocalSaveInspectionState.PreviousProfileJunction&&!TryAcquireAdoptionLock(saveInspection.ManagedTarget!))throw new IOException("La configuración anterior está activa o mantiene un bloqueo vigente. Cierra la otra instancia antes de vincular esta partida.");
                if(saveInspection.State==LocalSaveInspectionState.PreviousProfileJunction)await RestoreUsageFromPreviousProfileAsync(game,saveInspection.ManagedTarget!,ct);
                await RegisterAsync(game, executable, operation, saveInspection.ManagedTarget!, null, ct);
                await VerifyAdoptionAsync(operation,executable.Path,saveInspection.ManagedTarget!,ct);operation.Stage = RecoveryOperationStage.Completed;
                await journal.SaveAsync(operation, ct);
                if((await journal.GetAsync(operation.OperationId,ct))?.Stage!=RecoveryOperationStage.Completed)throw new IOException("No se pudo verificar la configuración final de la partida.");
                await MarkPathConfirmedBestEffortAsync(operation);
                return new(true, LocalGameConfigurationState.InstalledAndConfigured,FinalConfigurationMessage(verifiedRemoteState is not null,localSyncPending), request.OperationId);
            }

            var state = verifiedRemoteState;
            if(saveInspection.State==LocalSaveInspectionState.RecoverableBrokenJunction)
            {
                if(operation.PreviousJunctionTarget is not null&&!SameRecordedPath(operation.PreviousJunctionTarget,saveInspection.ManagedTarget))throw new InvalidDataException("El destino del enlace anterior cambió desde la operación registrada.");
                operation.PreviousJunctionTarget=saveInspection.ManagedTarget;
                operation.RecoveryCopyPath=Path.Combine(paths.RecoveryDirectory,operation.GameId.ToString("N"),operation.OperationId.ToString("N"),"source-before-cloud");
                await journal.SaveAsync(operation,ct);
            }
            if (saveInspection.State is LocalSaveInspectionState.RealSave or LocalSaveInspectionState.InitialConfigurationOnly or LocalSaveInspectionState.Empty)
            {
                operation.RecoveryCopyPath ??= Path.Combine(paths.RecoveryDirectory, request.GameId.ToString("N"), request.OperationId.ToString("N"), "local-original");
                if (!Directory.Exists(operation.RecoveryCopyPath))
                    await snapshots.CreateAsync(operation.OriginalSavePath, operation.RecoveryCopyPath, 2, TimeSpan.FromMilliseconds(10), ct);
                var historySet=new GameSaveSet { GameId=request.GameId,Id=verifiedRemoteState?.SaveSetId??CloudIdentity.SaveSetId(request.GameId) };
                await new ProtectedSaveHistoryStore(Path.Combine(paths.Root,"ProtectedSaveHistory"),packages).PreserveCurrentAsync(historySet,paths.CurrentDeviceId,operation.RecoveryCopyPath,snapshots,ct);
                operation.Stage = RecoveryOperationStage.LocalPreserved;
                await journal.SaveAsync(operation, ct);
                if(request.Choice==RemoteSaveChoice.KeepBoth&&await snapshots.CalculateContentHashAsync(operation.RecoveryCopyPath,ct)!=await snapshots.CalculateContentHashAsync(operation.OriginalSavePath,ct))
                    throw new IOException("La copia recuperable de la partida local no coincide con el origen.");
            }

            string? preparedContentHash=null;
            if (request.Choice is RemoteSaveChoice.Cloud or RemoteSaveChoice.KeepBoth || saveInspection.State is LocalSaveInspectionState.Missing or LocalSaveInspectionState.Empty or LocalSaveInspectionState.RecoverableBrokenJunction)
            {
                if (state?.CurrentPackageId is null || state.CurrentCommitId is null) throw new InvalidDataException("Google Drive no contiene una copia Current verificable.");
                operation.RemoteCommitId = state.CurrentCommitId;
                operation.RemotePackageId = state.CurrentPackageId;
                reusedVerifiedTarget=await RestoreRemoteIntoSourceAsync(operation, state, resuming, ct);
                preparedContentHash=await snapshots.CalculateContentHashAsync(reusedVerifiedTarget?operation.ManagedSavePath:operation.OriginalSavePath,ct);
            }
            else if (request.Choice == RemoteSaveChoice.Local)
            {
                if (!Directory.Exists(operation.OriginalSavePath)) throw new DirectoryNotFoundException("La partida local ya no está disponible.");
            }

            var profileId = DeterministicGuid("profile", request.GameId, paths.CurrentDeviceId);
            Directory.CreateDirectory(Path.GetDirectoryName(operation.ManagedSavePath)!);
            if (!reusedVerifiedTarget&&Directory.Exists(operation.ManagedSavePath) && Directory.EnumerateFileSystemEntries(operation.ManagedSavePath).Any()) throw new IOException("La carpeta administrada ya contiene otra copia; se requiere revisión.");
            var junction = await junctions.PrepareAsync(new(request.GameId, profileId, paths.CurrentDeviceId, operation.OriginalSavePath, operation.ManagedSavePath, true, executable.MainProcessName,reusedVerifiedTarget?preparedContentHash:null), ct);
            if (!junction.Success || !junction.JunctionVerified) throw new IOException(junction.Message);
            operation.Stage = RecoveryOperationStage.JunctionVerified;
            await journal.SaveAsync(operation, ct);
            if(!Directory.Exists(operation.ManagedSavePath)||(File.GetAttributes(operation.ManagedSavePath)&FileAttributes.ReparsePoint)!=0
                ||!(await junctions.VerifyAsync(junction.OperationId,ct)).Success)
                throw new IOException("La nueva caché o el junction no superaron la verificación final.");
            if(preparedContentHash is not null&&preparedContentHash!=await snapshots.CalculateContentHashAsync(operation.ManagedSavePath,ct))
                throw new IOException("La nueva caché no conserva íntegramente los archivos restaurados desde Current.");
            await RegisterAsync(game, executable, operation, operation.ManagedSavePath, junction, ct);
            operation.Stage = RecoveryOperationStage.Registered;
            await journal.SaveAsync(operation, ct);

            if (request.Choice == RemoteSaveChoice.Local)
            {
                await PublishLocalAsync(operation, state, ct);
                await RegisterAsync(game, executable, operation, operation.ManagedSavePath, junction, ct);
                operation.Stage = RecoveryOperationStage.Published;
                await journal.SaveAsync(operation, ct);
            }

            if(saveInspection.State==LocalSaveInspectionState.RecoverableBrokenJunction)
            {
                var preserved=await junctions.InspectAsync(operation.RecoveryCopyPath!,saveInspection.ManagedTarget,ct);
                if(!preserved.Success||preserved.ReparseTag!=WindowsJunctionService.MountPointReparseTag)
                    throw new IOException("El enlace anterior no quedó conservado con su identidad original.");
            }

            operation.Stage = RecoveryOperationStage.Completed;
            await journal.SaveAsync(operation, ct);
            await MarkPathConfirmedBestEffortAsync(operation);
            return new(true, LocalGameConfigurationState.InstalledAndConfigured,request.Choice==RemoteSaveChoice.KeepBoth?$"La partida verificada de Drive está activa. La partida local anterior se conserva recuperable en {operation.RecoveryCopyPath}.":saveInspection.State==LocalSaveInspectionState.RecoverableBrokenJunction?$"Current verificado de Drive está activo. El enlace antiguo se conserva en {operation.RecoveryCopyPath}.":FinalConfigurationMessage(true,false), operation.OperationId, operation.RecoveryCopyPath);
        }
        catch (OperationCanceledException)
        {
            operation.Stage = RecoveryOperationStage.Recoverable; operation.Error = "Operación cancelada.";
            await journal.SaveAsync(operation, CancellationToken.None);
            throw;
        }
        catch (Exception ex)
        {
            operation.Stage = RecoveryOperationStage.Recoverable; operation.Error = ex.Message;
            await journal.SaveAsync(operation, CancellationToken.None);
            if(!reusedVerifiedTarget||!EntryExistsWithoutFollowing(operation.OriginalSavePath))await RestoreOriginalIfNeededAsync(operation);
            return new(false, LocalGameConfigurationState.LocalConfigurationIncomplete,inspectedSave?.State==LocalSaveInspectionState.RecoverableBrokenJunction?"La restauración no se completó. El enlace anterior se conserva para revisión; la copia Current de Drive no cambió: "+ex.Message:"La configuración falló de forma segura. La partida previa sigue recuperable: " + ex.Message, request.OperationId, operation.RecoveryCopyPath);
        }
    }

    private async Task<LocalSaveInspection> InspectSaveAsync(Guid gameId, string path, CancellationToken ct,string? managedPathOverride=null)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return new(LocalSaveInspectionState.Blocked, path, "Selecciona una ruta de partida concreta y absoluta.");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var managed = managedPathOverride??ManagedPath(gameId);
        var pending=await FindPendingBrokenJunctionAsync(gameId,full,ct);
        if(pending is not null&&pending.RecoveryCopyPath is not null
           &&SameRecordedPath(pending.RecoveryCopyPath,Path.Combine(paths.RecoveryDirectory,gameId.ToString("N"),pending.OperationId.ToString("N"),"source-before-cloud"))
           &&Directory.Exists(pending.RecoveryCopyPath)&&!Directory.Exists(pending.PreviousJunctionTarget))
        {
            var current=Directory.Exists(full)?await junctions.InspectAsync(full,managed,ct):null;
            if(current?.Success!=true)
            {
                var preserved=await junctions.InspectAsync(pending.RecoveryCopyPath,pending.PreviousJunctionTarget,ct);
                if(preserved.Success&&preserved.ReparseTag==WindowsJunctionService.MountPointReparseTag
                   &&(await EvaluateBrokenJunctionOwnershipAsync(gameId,full,pending.PreviousJunctionTarget!,ct)).Proven)
                    return new(LocalSaveInspectionState.RecoverableBrokenJunction,full,"Se encontró una restauración interrumpida. El enlace antiguo sigue preservado; se verificará Current y se reanudará la misma operación tras confirmación.",ManagedTarget:pending.PreviousJunctionTarget);
            }
        }
        if (EntryExistsWithoutFollowing(full))
        {
            var junction = await junctions.InspectAsync(full, managed, ct);
            if (junction.Success&&Directory.Exists(managed)) return new(LocalSaveInspectionState.ManagedJunction, full, "La instalación anterior sigue enlazada y verificable.", ManagedTarget: managed);
            var anyJunction = junction.Success?junction:await junctions.InspectAsync(full, null, ct);
            if (anyJunction.Success)
            {
                var target=anyJunction.TargetPath;
                if(anyJunction.ReparseTag==WindowsJunctionService.MountPointReparseTag&&!string.IsNullOrWhiteSpace(target)&&!Directory.Exists(target))
                {
                    var otherLocal=FindLocalCopyOutsideBrokenLink(full,managed);
                    if(otherLocal is not null)return new(LocalSaveInspectionState.BrokenJunction,full,$"El enlace anterior está roto y hay contenido local fuera de él en {otherLocal}. Se conserva intacto; selecciona esa copia para compararla con Drive o recupérala manualmente antes de reconstruir la protección.",ManagedTarget:target);
                    var ownership=await EvaluateBrokenJunctionOwnershipAsync(gameId,full,target,ct);
                    if(ownership.Proven)return new(LocalSaveInspectionState.RecoverableBrokenJunction,full,"El destino del enlace coincide con este juego y SaveSet. No hay partida accesible en él; se puede reparar desde Current verificado de Drive tras confirmación.",ManagedTarget:target);
                    return new(LocalSaveInspectionState.BrokenJunction,full,$"El enlace apunta a una carpeta que ya no existe: {target}. {ownership.Reason} Se conserva intacto; utiliza Recuperación manual de Drive si no puedes acreditar esta ruta.",ManagedTarget:target);
                }
                if(!PreviousProtectionBelongsToGame(gameId,target))return new(LocalSaveInspectionState.ForeignJunction,full,"El enlace pertenece a otro juego o su propiedad no puede demostrarse.",ManagedTarget:target);
                if(IsWithin(paths.Root,target!))return new(LocalSaveInspectionState.ManagedJunction,full,"Protección anterior encontrada. Tu partida ya está enlazada correctamente y puede volver a asociarse sin mover archivos.",ManagedTarget:target);
                if(PreviousProfileHasActiveLock(target!))return new(LocalSaveInspectionState.PreviousProfileActive,full,"Se ha encontrado una protección anterior de este juego en otro perfil, pero ese perfil está activo o bloqueado.",ManagedTarget:target);
                return new(LocalSaveInspectionState.PreviousProfileJunction,full,"Se ha encontrado una protección anterior de este juego en otro perfil de SYNCORE. Puede adoptarse explícitamente sin mover archivos.",ManagedTarget:target);
            }
            if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) return new(LocalSaveInspectionState.BrokenJunction, full, "El enlace de la partida está roto o no es reconocible.");
        }
        var safety = pathSafety.Evaluate(full);
        if (safety.Level == PathSafetyLevel.Blocked) return new(LocalSaveInspectionState.Blocked, full, string.Join(" ", safety.Reasons));
        if (safety.Level == PathSafetyLevel.Suspicious) return new(LocalSaveInspectionState.TooGeneral, full, string.Join(" ", safety.Reasons));
        if (!Directory.Exists(full)) return new(LocalSaveInspectionState.Missing, full, "No existe una partida local.");
        try
        {
            var entries = Directory.EnumerateFileSystemEntries(full, "*", SearchOption.AllDirectories).ToArray();
            if (entries.Length == 0) return new(LocalSaveInspectionState.Empty, full, "La carpeta existe y está realmente vacía.");
            var files = entries.Where(File.Exists).Select(value => new FileInfo(value)).ToArray();
            var bytes = files.Sum(value => value.Length);
            var initialOnly = files.Length > 0 && files.All(value => InitialOnlyExtensions.Contains(value.Extension));
            return new(initialOnly ? LocalSaveInspectionState.InitialConfigurationOnly : LocalSaveInspectionState.RealSave, full, initialOnly ? "La carpeta contiene solamente configuración inicial; se conservará antes de decidir." : "Hemos encontrado una partida en este equipo.", files.Length, bytes);
        }
        catch (UnauthorizedAccessException) { return new(LocalSaveInspectionState.Locked, full, "La carpeta no puede inspeccionarse con seguridad."); }
        catch (IOException) { return new(LocalSaveInspectionState.Locked, full, "La carpeta está bloqueada o no está disponible."); }
    }

    private async Task<bool> RestoreRemoteIntoSourceAsync(RecoveryOperation operation, RemoteCloudState state, bool resume, CancellationToken ct)
    {
        var work = Path.Combine(paths.RecoveryDirectory, operation.GameId.ToString("N"), operation.OperationId.ToString("N"));
        Directory.CreateDirectory(work);
        var packagePath = Path.Combine(work, state.CurrentPackageId + ".gshpack");
        if (!File.Exists(packagePath))
        {
            var verified=await VerifyCurrentPackageAsync(operation.GameId,state,ct);
            File.Copy(verified,packagePath);
        }
        var validation = await packages.ValidateAsync(packagePath, operation.GameId, null, ct);
        if (validation.Manifest.CommitId != state.CurrentCommitId || validation.Manifest.PackageId != state.CurrentPackageId || validation.Manifest.SaveSetId!=state.SaveSetId) throw new InvalidDataException("Current no coincide con la identidad y el paquete descargado.");
        await new ProtectedSaveHistoryStore(Path.Combine(paths.Root,"ProtectedSaveHistory"),packages).PreservePackageAsync(packagePath,operation.GameId,validation.Manifest.SaveSetId,validation.Manifest.DeviceId.ToString(),"Versión de Drive elegida para este equipo",ct);
        if(Directory.Exists(operation.ManagedSavePath)
            &&(File.GetAttributes(operation.ManagedSavePath)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("La caché registrada es un enlace; se conserva sin modificar para revisión.");
        var verifiedRetryCache=false;
        if(Directory.Exists(operation.ManagedSavePath)&&Directory.EnumerateFileSystemEntries(operation.ManagedSavePath).Any())
        {
            if(!resume)throw new IOException("La caché registrada está ocupada; se conserva sin modificar para revisión.");
            await VerifyRetryCacheOwnershipAsync(operation,ct);
            string actual;
            try
            {
                actual=await snapshots.CalculateContentHashAsync(operation.ManagedSavePath,ct);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
            { throw new IOException("No se pudo verificar íntegramente la caché del reintento; se conserva sin modificar para revisión.",ex); }
            if(actual!=StableSnapshotService.CalculateManifestContentHash(validation.Manifest))
                throw new IOException("La caché del reintento contiene archivos distintos de Current; se conserva sin modificar para revisión.");
            verifiedRetryCache=true;
            if(EntryExistsWithoutFollowing(operation.OriginalSavePath)
                &&(File.GetAttributes(operation.OriginalSavePath)&FileAttributes.ReparsePoint)==0)
            {
                EnsurePlainRecoveryTree(operation.OriginalSavePath);
                var priorSource=Path.Combine(work,"source-before-cloud");
                if(EntryExistsWithoutFollowing(priorSource))
                {
                    if((File.GetAttributes(priorSource)&FileAttributes.ReparsePoint)!=0)
                    {
                        var oldLink=operation.PreviousJunctionTarget is null?null:await junctions.InspectAsync(priorSource,operation.PreviousJunctionTarget,ct);
                        if(oldLink is not{Success:true,ReparseTag:WindowsJunctionService.MountPointReparseTag})
                            throw new InvalidDataException("La copia previa contiene un enlace sin identidad demostrada; se conserva para revisión.");
                    }
                    else{EnsurePlainRecoveryTree(priorSource);await snapshots.CalculateContentHashAsync(priorSource,ct);}
                }
                if(operation.RecoveryCopyPath is not null&&EntryExistsWithoutFollowing(operation.RecoveryCopyPath)
                    &&!SameRecordedPath(operation.RecoveryCopyPath,priorSource))
                {
                    if((File.GetAttributes(operation.RecoveryCopyPath)&FileAttributes.ReparsePoint)!=0)
                    {
                        var oldLink=operation.PreviousJunctionTarget is null?null:await junctions.InspectAsync(operation.RecoveryCopyPath,operation.PreviousJunctionTarget,ct);
                        if(oldLink is not{Success:true,ReparseTag:WindowsJunctionService.MountPointReparseTag})
                            throw new InvalidDataException("La recuperación anterior contiene un enlace sin identidad demostrada; se conserva para revisión.");
                    }
                    else{EnsurePlainRecoveryTree(operation.RecoveryCopyPath);await snapshots.CalculateContentHashAsync(operation.RecoveryCopyPath,ct);}
                }
                await snapshots.CalculateContentHashAsync(operation.OriginalSavePath,ct);
                // The failed junction journal proves ownership of the verified target. The
                // coordinator will retain this ordinary source as its own backup.
                operation.Stage=RecoveryOperationStage.RemoteVerified;
                await journal.SaveAsync(operation,ct);
                return true;
            }
        }
        var extracted = verifiedRetryCache?operation.ManagedSavePath:Path.Combine(work, "remote-extracted");
        if(!verifiedRetryCache)
        {
            if(Directory.Exists(extracted))extracted=Path.Combine(work,"remote-extracted-"+Guid.NewGuid().ToString("N"));
            await packages.ExtractVerifiedAsync(packagePath, extracted, operation.GameId, validation.Manifest.SaveSetId, ct);
        }
        operation.Stage = RecoveryOperationStage.RemoteVerified;
        await journal.SaveAsync(operation, ct);
        var displaced = Path.Combine(work, "source-before-cloud");
        if(Directory.Exists(displaced)&&Directory.Exists(operation.OriginalSavePath))
        {
            if(await snapshots.CalculateContentHashAsync(extracted,ct)!=await snapshots.CalculateContentHashAsync(operation.OriginalSavePath,ct))
                throw new IOException("La restauración interrumpida contiene archivos distintos del Current verificado.");
        }
        else
        {
            EnsurePlainRecoveryParent(operation.OriginalSavePath);
            if (EntryExistsWithoutFollowing(operation.OriginalSavePath) && !EntryExistsWithoutFollowing(displaced)) Directory.Move(operation.OriginalSavePath, displaced);
            Directory.Move(extracted, operation.OriginalSavePath);
        }
        operation.Stage = RecoveryOperationStage.SourcePrepared;
        await journal.SaveAsync(operation, ct);
        return false;
    }

    private static void EnsurePlainRecoveryParent(string destination)
    {
        var ancestors=new Stack<DirectoryInfo>();
        for(var current=Directory.GetParent(Path.GetFullPath(destination));current is not null;current=current.Parent)ancestors.Push(current);
        while(ancestors.Count>0)
        {
            var parent=ancestors.Pop();FileAttributes attributes;
            try{attributes=File.GetAttributes(parent.FullName);}
            catch(Exception ex)when(ex is FileNotFoundException or DirectoryNotFoundException)
            {
                Directory.CreateDirectory(parent.FullName);attributes=File.GetAttributes(parent.FullName);
            }
            if((attributes&FileAttributes.ReparsePoint)!=0||(attributes&FileAttributes.Directory)==0)
                throw new InvalidDataException("Una carpeta padre de la restauración es un enlace o un archivo; se conserva sin modificar para revisión.");
        }
    }

    private static void EnsurePlainRecoveryTree(string root)
    {
        var pending=new Stack<string>();pending.Push(root);
        while(pending.Count>0)
        {
            var entry=pending.Pop();var attributes=File.GetAttributes(entry);
            if((attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Una copia local contiene un enlace; se conserva sin modificar para revisión.");
            if((attributes&FileAttributes.Directory)!=0)
                foreach(var child in Directory.EnumerateFileSystemEntries(entry))pending.Push(child);
        }
    }

    private async Task VerifyRetryCacheOwnershipAsync(RecoveryOperation operation,CancellationToken ct)
    {
        if(junctionOperations is null)throw new IOException("No existe un registro de propiedad de la caché pendiente; se conserva para revisión.");
        var records=(await junctionOperations.GetAllAsync(ct)).Where(value=>SameRecordedPath(value.TargetPath,operation.ManagedSavePath)).ToArray();
        var profileId=DeterministicGuid("profile",operation.GameId,paths.CurrentDeviceId);
        if(records.Length==0||records.Any(value=>value.GameId!=operation.GameId||value.DeviceId!=paths.CurrentDeviceId
            ||value.SaveProfileId!=profileId||!SameRecordedPath(value.SourcePath,operation.OriginalSavePath)
            ||value.State!=JunctionOperationState.FailedRecoverable))
            throw new IOException("El journal no acredita que la caché ocupada pertenezca a esta restauración fallida; se conserva para revisión.");
    }

    private async Task<string> VerifyCurrentPackageAsync(Guid gameId,RemoteCloudState? state,CancellationToken ct)
    {
        if(state?.SaveSetId==Guid.Empty||string.IsNullOrWhiteSpace(state?.CurrentCommitId)||string.IsNullOrWhiteSpace(state.CurrentPackageId))
            throw new InvalidDataException("No existe un Current identificado para este SaveSet.");
        var directory=Path.Combine(paths.RecoveryDirectory,gameId.ToString("N"),"verified-current");
        Directory.CreateDirectory(directory);
        var name=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(state.CurrentPackageId)))+".gshpack";
        var packagePath=Path.Combine(directory,name);
        if(!File.Exists(packagePath))
        {
            var pending=packagePath+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                await using var input=await remote.OpenPackageAsync(gameId,state.CurrentPackageId,ct);
                await using(var output=new FileStream(pending,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,FileOptions.Asynchronous|FileOptions.WriteThrough))
                {await input.CopyToAsync(output,ct);await output.FlushAsync(ct);output.Flush(true);}
                try{File.Move(pending,packagePath);}catch(IOException) when(File.Exists(packagePath)){}
            }
            finally{if(File.Exists(pending))File.Delete(pending);}
        }
        var validated=await packages.ValidateAsync(packagePath,gameId,state.SaveSetId,ct);
        if(validated.Manifest.CommitId!=state.CurrentCommitId||validated.Manifest.PackageId!=state.CurrentPackageId)
            throw new InvalidDataException("El paquete no coincide con Current.");
        var commits=await remote.ListCommitsAsync(gameId,ct);
        var commit=commits.SingleOrDefault(value=>value.CommitId==state.CurrentCommitId);
        if(commit is null||commit.GameId!=gameId||commit.SaveSetId!=state.SaveSetId||commit.PackageId!=state.CurrentPackageId
           ||!validated.PackageHash.Equals(commit.PackageHash,StringComparison.OrdinalIgnoreCase)
           ||!validated.Manifest.ManifestHash.Equals(commit.ManifestHash,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("La copia Current no coincide con el commit remoto verificado.");
        return packagePath;
    }

    private async Task PublishLocalAsync(RecoveryOperation operation, RemoteCloudState? baseState, CancellationToken ct)
    {
        var snapshot = Path.Combine(paths.RecoveryDirectory, operation.GameId.ToString("N"), operation.OperationId.ToString("N"), "local-publish");
        if (!Directory.Exists(snapshot)) await snapshots.CreateAsync(operation.ManagedSavePath, snapshot, 2, TimeSpan.FromMilliseconds(10), ct);
        var saveSetId = await ResolveSaveSetIdAsync(operation.GameId,baseState,ct);
        var packagePath = Path.Combine(paths.CloudPackageDirectory, operation.OperationId.ToString("N") + ".gshpack");
        var package = await packages.CreateAsync(snapshot, packagePath, operation.GameId, saveSetId, paths.CurrentDeviceId, baseState?.CurrentCommitId, operation.OperationId, ct: ct);
        await remote.PutPackageAsync(package, ct);
        var unchanged = await remote.ReadStateAsync(operation.GameId, ct);
        if ((unchanged?.CurrentCommitId ?? "") != (baseState?.CurrentCommitId ?? "")) throw new IOException("Drive cambió durante la recuperación; se conservaron ambas ramas.");
        var commit = new RemoteCommit { CommitId = package.CommitId, ParentCommitId = baseState?.CurrentCommitId, PackageId = package.PackageId, PackageHash = package.PackageHash, ManifestHash = package.ManifestHash, GameId = operation.GameId, SaveSetId = saveSetId, DeviceId = paths.CurrentDeviceId, OperationId = operation.OperationId, FileCount = (await packages.ValidateAsync(package.LocalPath, operation.GameId, saveSetId, ct)).Manifest.FileCount, TotalBytes = new FileInfo(package.LocalPath).Length, CreatedUtc = package.CreatedUtc };
        await remote.PutCommitAsync(commit, ct);
        await remote.WriteStateAsync(new RemoteCloudState { GameId = operation.GameId, SaveSetId = saveSetId, CurrentCommitId = commit.CommitId, CurrentPackageId = commit.PackageId, PreviousCommitId = baseState?.CurrentCommitId, PreviousPackageId = baseState?.CurrentPackageId, OperationId = operation.OperationId, Sequence = (baseState?.Sequence ?? 0) + 1, HistoryAuditedThrough=baseState?.HistoryAuditedThrough,HistoryAuditTarget=commit.CommitId,HistoryAuditState=HistoryAuditStage.Pending,UpdatedUtc = DateTimeOffset.UtcNow }, ct);
        var verified = await remote.ReadStateAsync(operation.GameId, ct);
        if (verified?.CurrentCommitId != commit.CommitId || verified.CurrentPackageId != commit.PackageId) throw new IOException("Drive no confirmó la nueva partida como Current.");
    }

    private async Task RegisterAsync(Game game, ExecutableInspectionResult executable, RecoveryOperation operation, string managedPath, JunctionResult? junction, CancellationToken ct)
    {
        await installations.UpsertAsync(new GameInstallation { GameId = game.Id, DeviceId = paths.CurrentDeviceId, IsInstalled = true, LaunchPath = executable.Path, ResolvedExecutablePath = executable.Path, ExecutablePath = executable.Path, WorkingDirectory = executable.WorkingDirectory, Arguments = game.Arguments, MainProcessName = Path.GetFileNameWithoutExtension(executable.Path), KnownExecutables = game.KnownExecutables, ForceAntiUac = game.AntiUacRequired == true, ExecutableExists = true, LastVerifiedUtc = DateTimeOffset.UtcNow, DetectedSource = "RemoteLibraryRecovery" }, ct);
        var profileId=DeterministicGuid("profile",game.Id,paths.CurrentDeviceId);
        var priorProfile=(await profiles.GetByGameAsync(game.Id,ct)).FirstOrDefault(value=>value.Id==profileId);
        var profile = new SaveProfile { Id = profileId, GameId = game.Id, DeviceId = paths.CurrentDeviceId, Name = "Partida principal", OriginalPathTemplate = pathSafety.ToPortableTemplate(operation.OriginalSavePath), ExpandedOriginalPath=operation.OriginalSavePath,NormalizedPath = operation.OriginalSavePath, LocalCachePath = managedPath, JunctionStatus = "Active", ActiveJunctionOperationId = junction?.OperationId, JunctionTarget = managedPath, JunctionLastVerifiedUtc = DateTimeOffset.UtcNow, LastPathConfirmedUtc=SameRecordedPath(priorProfile?.NormalizedPath,operation.OriginalSavePath)?priorProfile?.LastPathConfirmedUtc:null, SnapshotStatus = "Verified", SyncStatus = nameof(SaveSyncState.Synced), DetectionSource = "RemoteLibraryRecovery", UserConfirmed = true, SafetyLevel = PathSafetyLevel.Allowed, SafetyReason = "Ruta verificada durante la recuperación." };
        await profiles.UpsertAsync(profile, ct);
        var state = await remote.ReadStateAsync(game.Id, ct);
        var saveSet=await cloudState.GetSaveSetAsync(game.Id,paths.CurrentDeviceId,ct)??new GameSaveSet { Id=await ResolveSaveSetIdAsync(game.Id,state,ct),GameId=game.Id,DeviceId=paths.CurrentDeviceId };
        if(state is not null)
        {
            var verifiedPath=await VerifyCurrentPackageAsync(game.Id,state,ct);
            var validation=await packages.ValidateAsync(verifiedPath,game.Id,state.SaveSetId,ct);
            var unchanged=await remote.ReadStateAsync(game.Id,ct);
            if(unchanged?.SaveSetId!=state.SaveSetId||unchanged.CurrentCommitId!=state.CurrentCommitId||unchanged.CurrentPackageId!=state.CurrentPackageId)
                throw new IOException("Current cambió durante la configuración; se conservará la partida local para reintentar.");
            await cloudState.UpsertPackageAsync(new SavePackageRecord { PackageId=validation.Manifest.PackageId,SaveSetId=state.SaveSetId,GameId=game.Id,DeviceId=validation.Manifest.DeviceId,OperationId=validation.Manifest.OperationId,CommitId=validation.Manifest.CommitId,LocalPath=verifiedPath,PackageHash=validation.PackageHash,ManifestHash=validation.Manifest.ManifestHash,Size=validation.PackageSize,Verified=true,CreatedUtc=validation.Manifest.CreatedUtc },ct);
        }
        saveSet.State=CloudEngineState.Synced;saveSet.RemoteProtocolVersion=RemoteProtocolVersion.ResilientPackageV2;saveSet.LegacyMigrationState=state is null?saveSet.LegacyMigrationState:LegacyMigrationState.ResilientActive;saveSet.ResilientActivationVerified=state is not null;saveSet.CurrentCommitId=state?.CurrentCommitId;saveSet.BaseCommitId=state?.CurrentCommitId;saveSet.CurrentPackageId=state?.CurrentPackageId;saveSet.PreviousPackageId=state?.PreviousPackageId;saveSet.HasValidLocalCopy=true;saveSet.Sources=[new SaveSource { SaveSetId=saveSet.Id,LegacySaveProfileId=profile.Id,OriginalPath=operation.OriginalSavePath,ActivePath=managedPath,JunctionRequired=true,Verified=true }];
        await cloudState.UpsertSaveSetAsync(saveSet,ct);
    }

    private async Task MarkPathConfirmedBestEffortAsync(RecoveryOperation operation)
    {
        try
        {
            var profile=(await profiles.GetByGameAsync(operation.GameId,CancellationToken.None)).FirstOrDefault(value=>value.DeviceId==paths.CurrentDeviceId&&SameRecordedPath(value.NormalizedPath,operation.OriginalSavePath)&&value.JunctionStatus.Equals("Active",StringComparison.OrdinalIgnoreCase));
            if(profile is null||profile.LastPathConfirmedUtc.HasValue)return;
            profile.LastPathConfirmedUtc=DateTimeOffset.UtcNow;await profiles.UpsertAsync(profile,CancellationToken.None);
        }
        catch(Exception){}
    }

    private async Task<Guid> ResolveSaveSetIdAsync(Guid gameId,RemoteCloudState? state,CancellationToken ct)
    {
        if(state is {SaveSetId:var stateId}&&stateId!=Guid.Empty)return stateId;
        var catalog=await library.GetRemoteGameAsync(gameId,ct);
        var catalogId=catalog?.SaveSets.FirstOrDefault()?.SaveSetId??Guid.Empty;
        return catalogId!=Guid.Empty?catalogId:CloudIdentity.SaveSetId(gameId);
    }

    private async Task VerifyAdoptionAsync(RecoveryOperation operation,string executable,string managedPath,CancellationToken ct)
    {
        if(!Directory.Exists(managedPath)||(File.GetAttributes(managedPath)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("La caché local de la partida no está disponible tras configurar el enlace.");
        await snapshots.CalculateContentHashAsync(managedPath,ct);
        var installation=await installations.GetAsync(operation.GameId,paths.CurrentDeviceId,ct);if(installation is not{IsInstalled:true}||string.IsNullOrWhiteSpace(installation.ExecutablePath)||!string.Equals(Path.GetFullPath(installation.ExecutablePath),Path.GetFullPath(executable),StringComparison.OrdinalIgnoreCase))throw new IOException("La instalación no quedó asociada a este equipo.");
        var profile=(await profiles.GetByGameAsync(operation.GameId,ct)).SingleOrDefault(value=>value.DeviceId==paths.CurrentDeviceId&&string.Equals(value.JunctionTarget,managedPath,StringComparison.OrdinalIgnoreCase));if(profile is null)throw new IOException("La protección local no quedó registrada.");
        var junction=await junctions.InspectAsync(operation.OriginalSavePath,managedPath,ct);if(!junction.Success)throw new IOException("El junction existente no superó la verificación final.");
        var saveSet=await cloudState.GetSaveSetAsync(operation.GameId,paths.CurrentDeviceId,ct);if(saveSet is null||!saveSet.HasValidLocalCopy||!saveSet.Sources.Any(value=>string.Equals(value.ActivePath,managedPath,StringComparison.OrdinalIgnoreCase)))throw new IOException("La partida local activa no quedó identificada correctamente.");
    }

    private async Task RestoreOriginalIfNeededAsync(RecoveryOperation operation)
    {
        try
        {
            var displaced = Path.Combine(paths.RecoveryDirectory, operation.GameId.ToString("N"), operation.OperationId.ToString("N"), "source-before-cloud");
            if (!Directory.Exists(displaced)) return;
            if (EntryExistsWithoutFollowing(operation.OriginalSavePath))
            {
                EnsurePlainRecoveryTree(operation.OriginalSavePath);
                var failedBase = Path.Combine(Path.GetDirectoryName(displaced)!, "failed-restored-source");
                var failed=failedBase;var suffix=0;
                while(EntryExistsWithoutFollowing(failed))failed=failedBase+"-"+(++suffix).ToString("D3");
                Directory.Move(operation.OriginalSavePath, failed);
            }
            Directory.Move(displaced, operation.OriginalSavePath);
        }
        catch(Exception ex)
        {
            operation.Error=(operation.Error??"La recuperación se interrumpió.")+" Reversión local pendiente: "+ex.GetType().Name+" (Windows="+(ex.HResult&0xffff)+").";
            await journal.SaveAsync(operation,CancellationToken.None);
        }
    }

    private string ManagedPath(Guid gameId) => Path.Combine(paths.CloudGamesDirectory, gameId.ToString("N"), "Devices", paths.CurrentDeviceId.ToString("N"), "ActiveSave");
    private string ResolveManagedPath(Guid gameId,string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return ManagedPath(gameId);
        var root=Path.Combine(paths.CloudGamesDirectory,gameId.ToString("N"),"Devices",paths.CurrentDeviceId.ToString("N"));
        var full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        if(!IsWithin(root,full)||!Path.GetFileName(full).StartsWith("ActiveSave-",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("La caché administrada alternativa no pertenece a esta partida.");
        return full;
    }
    private static bool PreviousProtectionBelongsToGame(Guid gameId,string? target)
    {
        if(string.IsNullOrWhiteSpace(target)||!Directory.Exists(target))return false;var full=Path.GetFullPath(target);var parts=full.Split([Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar],StringSplitOptions.RemoveEmptyEntries);var game=gameId.ToString("N");var managedRoot=Array.FindIndex(parts,value=>value.Equals("SaveCache",StringComparison.OrdinalIgnoreCase)||value.Equals("CloudGames",StringComparison.OrdinalIgnoreCase));
        if(managedRoot<0||managedRoot+1>=parts.Length||!parts[managedRoot+1].Equals(game,StringComparison.OrdinalIgnoreCase)||!parts.Take(managedRoot).Any(value=>value.Equals("GameSyncHub",StringComparison.OrdinalIgnoreCase)||value.Equals("SynCore",StringComparison.OrdinalIgnoreCase)))return false;
        try{return Directory.EnumerateFiles(full,"*",SearchOption.AllDirectories).Any(file=>!Path.GetRelativePath(full,file).Split([Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar],StringSplitOptions.RemoveEmptyEntries)[0].Equals("Logs",StringComparison.OrdinalIgnoreCase));}catch{return false;}
    }
    private async Task<bool> RecordedBrokenJunctionBelongsToGameAsync(Guid gameId,string source,string target,CancellationToken ct)
    {
        if(junctionOperations is null||pathSafety.Evaluate(source).Level!=PathSafetyLevel.Allowed)return false;
        var records=(await junctionOperations.GetAllAsync(ct)).Where(value=>value.GameId==gameId&&value.State==JunctionOperationState.Active
            &&value.ReparseTag==WindowsJunctionService.MountPointReparseTag&&value.LastVerificationUtc.HasValue
            &&SameRecordedPath(value.SourcePath,source)&&SameRecordedPath(value.TargetPath,target)).ToArray();
        if(records.Length!=1)return false;
        var record=records[0];
        return (await profiles.GetByGameAsync(gameId,ct)).Any(profile=>profile.Id==record.SaveProfileId&&profile.GameId==gameId
            &&profile.DeviceId==record.DeviceId&&profile.DeviceId!=paths.CurrentDeviceId&&profile.UserConfirmed&&profile.SafetyLevel==PathSafetyLevel.Allowed
            &&profile.JunctionStatus.Equals("Active",StringComparison.OrdinalIgnoreCase)&&profile.SnapshotStatus.Equals("Verified",StringComparison.OrdinalIgnoreCase)
            &&profile.ActiveJunctionOperationId==record.OperationId&&SameRecordedPath(profile.NormalizedPath,source)
            &&SameRecordedPath(profile.JunctionTarget,target));
    }
    private async Task<(bool Proven,string Reason)> EvaluateBrokenJunctionOwnershipAsync(Guid gameId,string source,string target,CancellationToken ct)
    {
        if(!SafeRecoverySource(source))return(false,"La ruta seleccionada no supera las comprobaciones de seguridad.");
        if(!SameRecordedPath(target,ManagedPath(gameId))&&!ManagedCacheIdentityMatches(gameId,target,source))return(false,"El destino del enlace no coincide con una caché identificable de este juego y esta carpeta.");
        var state=await remote.ReadStateAsync(gameId,ct);
        var catalog=await library.GetRemoteGameAsync(gameId,ct);
        if(state is null||state.GameId!=gameId||state.SaveSetId==Guid.Empty||string.IsNullOrWhiteSpace(state.CurrentCommitId)
            ||string.IsNullOrWhiteSpace(state.CurrentPackageId)||catalog?.GameId!=gameId
            ||catalog.SaveSets.Count(value=>value.SaveSetId==state.SaveSetId)!=1)
            return(false,"No coinciden la identidad del juego, su SaveSet y Current en Drive.");
        return(true,"");
    }
    private static bool ManagedCacheIdentityMatches(Guid gameId,string target,string source)
    {
        if(!Path.IsPathFullyQualified(target)||target.StartsWith("\\\\",StringComparison.Ordinal))return false;
        var parts=Path.GetFullPath(target).Split([Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar],StringSplitOptions.RemoveEmptyEntries);
        if(parts.Length<9||!parts[1].Equals("Users",StringComparison.OrdinalIgnoreCase)
           ||!parts[3].Equals("AppData",StringComparison.OrdinalIgnoreCase)||!parts[4].Equals("Local",StringComparison.OrdinalIgnoreCase)
           ||!parts[5].Equals("GameSyncHub",StringComparison.OrdinalIgnoreCase)&&!parts[5].Equals("SynCore",StringComparison.OrdinalIgnoreCase)
           ||!parts[7].Equals(gameId.ToString("N"),StringComparison.OrdinalIgnoreCase))return false;
        if(parts[6].Equals("SaveCache",StringComparison.OrdinalIgnoreCase))return Guid.TryParseExact(parts[8],"N",out _)
            &&(parts.Length==9||parts.Length==10&&parts[9].Equals(Path.GetFileName(source),StringComparison.OrdinalIgnoreCase));
        return parts[6].Equals("CloudGames",StringComparison.OrdinalIgnoreCase)&&parts.Length==11
            &&parts[8].Equals("Devices",StringComparison.OrdinalIgnoreCase)&&Guid.TryParseExact(parts[9],"N",out _)
            &&parts[10].Equals("ActiveSave",StringComparison.OrdinalIgnoreCase);
    }
    private bool SafeRecoverySource(string source)
    {
        return pathSafety.EvaluateRecoveryJunctionSource(source).Level==PathSafetyLevel.Allowed;
    }
    private static string? FindLocalCopyOutsideBrokenLink(string source,string managed)
    {
        if(Directory.Exists(managed)&&((File.GetAttributes(managed)&FileAttributes.ReparsePoint)!=0||Directory.EnumerateFileSystemEntries(managed).Any()))return managed;
        var parent=Path.GetDirectoryName(source);
        if(parent is null||!Directory.Exists(parent))return null;
        var prefix=Path.GetFileName(source)+".gsh-backup-";
        foreach(var candidate in Directory.EnumerateDirectories(parent,prefix+"*",SearchOption.TopDirectoryOnly))
            if(Path.GetFileName(candidate).StartsWith(prefix,StringComparison.OrdinalIgnoreCase)
               &&((File.GetAttributes(candidate)&FileAttributes.ReparsePoint)!=0||Directory.EnumerateFileSystemEntries(candidate).Any()))return candidate;
        return null;
    }
    private async Task<RecoveryOperation?> FindPendingBrokenJunctionAsync(Guid gameId,string source,CancellationToken ct)
    {
        var matches=(await journal.ListAsync(ct)).Where(value=>value.GameId==gameId&&value.DeviceId==paths.CurrentDeviceId
            &&value.Choice==RemoteSaveChoice.Cloud&&value.Stage!=RecoveryOperationStage.Completed
            &&!string.IsNullOrWhiteSpace(value.PreviousJunctionTarget)&&SameRecordedPath(value.OriginalSavePath,source)).ToArray();
        return matches.Length==1?matches[0]:null;
    }
    private static bool SameRecordedPath(string? left,string? right)
    {
        if(string.IsNullOrWhiteSpace(left)||string.IsNullOrWhiteSpace(right))return false;
        try{return Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),StringComparison.OrdinalIgnoreCase);}catch{return false;}
    }
    private static bool EntryExistsWithoutFollowing(string path)
    {
        try{return (File.GetAttributes(path)&FileAttributes.Directory)!=0;}
        catch(FileNotFoundException){return false;}
        catch(DirectoryNotFoundException){return false;}
    }
    private static bool IsWithin(string parent,string child)=>Path.GetFullPath(child).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    private static string? PreviousProfileRoot(string target){var full=Path.GetFullPath(target);foreach(var name in new[]{"SynCore","GameSyncHub"}){var token=Path.DirectorySeparatorChar+name+Path.DirectorySeparatorChar;var index=full.LastIndexOf(token,StringComparison.OrdinalIgnoreCase);if(index>=0)return full[..(index+token.Length-1)];}return null;}
    private static bool PreviousProfileHasActiveLock(string target)
    {
        var owner=PreviousProfileRoot(target);if(owner is null)return true;foreach(var directory in new[]{Path.Combine(owner,"Operations","Locks"),Path.Combine(owner,"Locks")}.Where(Directory.Exists))foreach(var file in Directory.EnumerateFiles(directory,"*.lock",SearchOption.AllDirectories)){try{using var probe=new FileStream(file,FileMode.Open,FileAccess.ReadWrite,FileShare.None);}catch(IOException){return true;}catch(UnauthorizedAccessException){return true;}}return false;
    }
    private static bool TryAcquireAdoptionLock(string target)
    {
        var normalized=Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));if(AdoptionLocks.ContainsKey(normalized))return true;var owner=PreviousProfileRoot(normalized);if(owner is null)return false;try{var directory=Path.Combine(owner,"Operations","Locks","Adoptions");Directory.CreateDirectory(directory);var name=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(normalized)))+".lock";var stream=new FileStream(Path.Combine(directory,name),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);if(AdoptionLocks.TryAdd(normalized,stream))return true;stream.Dispose();return AdoptionLocks.ContainsKey(normalized);}catch{return false;}
    }
    private static ConfigureRecommendationKind Recommendation(LocalSaveInspection save,bool hasRemote,CloudEngineState? localState)
    {
        if(hasRemote&&(localState is CloudEngineState.PackagePending or CloudEngineState.OfflinePending or CloudEngineState.ProtectedLocally))return ConfigureRecommendationKind.LocalChangesPending;
        if(hasRemote&&(save.State is LocalSaveInspectionState.ManagedJunction or LocalSaveInspectionState.PreviousProfileJunction))return ConfigureRecommendationKind.LocalProtectionWithRemoteCopy;
        if(hasRemote&&(save.State is LocalSaveInspectionState.Missing or LocalSaveInspectionState.Empty))return ConfigureRecommendationKind.RemoteContinuation;
        if(hasRemote&&(save.State is LocalSaveInspectionState.RealSave or LocalSaveInspectionState.InitialConfigurationOnly))return ConfigureRecommendationKind.Divergence;
        return hasRemote?ConfigureRecommendationKind.NeedsAttention:ConfigureRecommendationKind.LocalOnly;
    }
    private static string SaveDecisionExplanation(ConfigureRecommendationKind recommendation)=>recommendation switch
    {
        ConfigureRecommendationKind.LocalProtectionWithRemoteCopy=>"Se seguirá usando la partida que ya existe en este PC. Esta partida seguirá siendo la activa. Al continuar, quedará vinculada a SYNCORE y se protegerá y sincronizará con Google Drive mediante el flujo normal. Ya existe una copia remota verificada. No moveremos, borraremos ni sustituiremos ningún archivo.",
        ConfigureRecommendationKind.LocalChangesPending=>"Se seguirá usando la partida de este PC. Existe una copia remota verificada, pero todavía no contiene los cambios locales pendientes. La partida seguirá activa y esos cambios se sincronizarán mediante el flujo normal; esta comprobación no realizará una subida nueva ni sustituirá archivos.",
        ConfigureRecommendationKind.RemoteContinuation=>"Hay una copia verificada disponible en Google Drive. No se sustituirá automáticamente ninguna partida de este PC: se utilizará el flujo seguro de recuperación ya previsto.",
        ConfigureRecommendationKind.Divergence=>"No se ha podido confirmar que la partida de este PC y la copia de Google Drive sean la misma. No se elegirá ni sustituirá ninguna automáticamente: revisa las diferencias o conserva ambas.",
        ConfigureRecommendationKind.LocalOnly=>"Se seguirá usando la partida de este PC y no se modificará ningún archivo. Todavía no existe una copia remota verificada; se creará durante la próxima sincronización segura después de configurar la protección.",
        _=>"No se cambiará ningún archivo hasta que exista una acción segura y explícita."
    };
    private static string FinalConfigurationMessage(bool remoteVerified,bool localSyncPending)
    {
        const string configured="Juego configurado correctamente.\nLa partida de este PC sigue siendo la activa y ya está vinculada a Google Drive. SYNCORE la protegerá y sincronizará automáticamente.";
        if(!remoteVerified)return configured+"\nLa copia de Google Drive se creará durante la próxima sincronización segura.";
        return localSyncPending?configured+"\nLa copia de Google Drive está disponible. Los cambios pendientes se incorporarán durante la próxima sincronización segura.":configured+"\nLa copia de Google Drive está disponible.";
    }
    private async Task RestoreUsageFromPreviousProfileAsync(Game game,string target,CancellationToken ct)
    {
        var owner=PreviousProfileRoot(target);if(owner is null)return;var database=new[]{Path.Combine(owner,"Data","gamesynchub.db"),Path.Combine(owner,"Database","gamesynchub.db"),Path.Combine(owner,"gamesynchub.db")}.FirstOrDefault(File.Exists);if(database is null)return;
        try
        {
            var builder=new SqliteConnectionStringBuilder{DataSource=database,Mode=SqliteOpenMode.ReadOnly};await using var connection=new SqliteConnection(builder.ConnectionString);await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="SELECT Json FROM Games WHERE Id=$id";command.Parameters.AddWithValue("$id",game.Id.ToString());var json=await command.ExecuteScalarAsync(ct) as string;if(string.IsNullOrWhiteSpace(json))return;var previous=JsonSerializer.Deserialize<Game>(json);if(previous is null)return;
            var currentTotal=game.TrackedPlayTime+game.ImportedPlayTime;var previousTotal=previous.TrackedPlayTime+previous.ImportedPlayTime;if(previousTotal>currentTotal)game.ImportedPlayTime+=previousTotal-currentTotal;game.TotalSessionCount=Math.Max(game.TotalSessionCount,previous.TotalSessionCount);if(previous.LastPlayedUtc.HasValue&&(!game.LastPlayedUtc.HasValue||previous.LastPlayedUtc>game.LastPlayedUtc))game.LastPlayedUtc=previous.LastPlayedUtc;await games.UpsertAsync(game,ct);
        }
        catch(SqliteException){ }
    }
    private static Guid DeterministicGuid(string purpose, Guid game, Guid device) => new(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{purpose}:{game:N}:{device:N}")).AsSpan(0, 16));
}
