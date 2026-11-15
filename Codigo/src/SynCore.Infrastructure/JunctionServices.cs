using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SynCore.Core;
using Microsoft.Win32.SafeHandles;

namespace SynCore.Infrastructure;

public sealed class WindowsJunctionService(AppPaths paths,IJunctionOperationRepository operations,IAuditTrailService audit):IJunctionService
{
    public const uint MountPointReparseTag=0xA0000003;
    private static readonly ConcurrentDictionary<string,SemaphoreSlim> Gates=new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<Guid,byte> TransientVerificationInjected=[];
    private static readonly JsonSerializerOptions JsonOptions=new(){WriteIndented=true};
    private static readonly int[] VerificationRetryDelaysMs=[250,500,1000,2000,4000];

    public async Task<JunctionResult> PrepareAsync(JunctionPreparationRequest request,CancellationToken ct=default)
    {
        var source=Normalize(request.SourcePath);var target=Normalize(request.TargetPath);var operation=new JunctionOperation{GameId=request.GameId,SaveProfileId=request.SaveProfileId,DeviceId=request.DeviceId,SourcePath=source,TargetPath=target};operation.BackupPath=$"{source}.gsh-backup-{operation.OperationId:N}";operation.SnapshotPath=GetSnapshotRoot(operation,"initial");
        var gate=Gates.GetOrAdd(source,_=>new(1,1));if(!await gate.WaitAsync(0,ct))return Fail(operation,JunctionErrorCode.Busy,"Ya hay una operación en curso para esta ruta.");
        await using var pathLock=await TryAcquireLockAsync(source,operation.OperationId,ct);if(pathLock is null){gate.Release();return Fail(operation,JunctionErrorCode.Busy,"Otra instancia está operando sobre esta ruta.");}
        try
        {
            var preexisting=await operations.GetActiveByProfileAsync(request.SaveProfileId,ct);await PersistAsync(operation,ct);await AuditAsync("JunctionPreparationRequested",operation,"Requested","Se solicitó preparar una carpeta local para sincronización.",ct);
            if(preexisting is not null){operation.State=JunctionOperationState.FailedBlocked;operation.FailureReason="El perfil ya tiene una operación activa.";await PersistAsync(operation,ct);return Fail(operation,JunctionErrorCode.AlreadyActive,$"El perfil ya tiene una operación {preexisting.OperationId}.");}
            var validation=ValidatePreparation(request,source,target);if(validation is not null){operation.State=JunctionOperationState.FailedBlocked;operation.FailureReason=validation.Message;await PersistAsync(operation,ct);await AuditAsync("JunctionValidationFailed",operation,"Blocked",validation.Message,ct);return validation with{OperationId=operation.OperationId};}
            operation.State=JunctionOperationState.Validated;await PersistAsync(operation,ct);MaybeInject("Validated");MaybeInject("AccessDenied");await AuditAsync("JunctionValidationPassed",operation,"Completed","Rutas, volumen, procesos y reparse points validados.",ct);

            if(request.VerifiedExistingTargetHash is not null)EnsurePlainTree(source);
            var initial=await InventoryAsync(source,ct);
            FolderInventory expected=initial;
            if(request.VerifiedExistingTargetHash is not null)
            {
                EnsurePlainTree(target);
                expected=await InventoryAsync(target,ct);
                var contentHash=await new StableSnapshotService().CalculateContentHashAsync(target,ct);
                var previous=(await operations.GetAllAsync(ct)).Any(value=>value.GameId==request.GameId&&value.SaveProfileId==request.SaveProfileId
                    &&value.DeviceId==request.DeviceId&&Same(value.SourcePath,source)&&Same(value.TargetPath,target)
                    &&value.State==JunctionOperationState.FailedRecoverable&&value.ManifestHash==expected.ManifestHash);
                if(!previous||!contentHash.Equals(request.VerifiedExistingTargetHash,StringComparison.OrdinalIgnoreCase))
                    throw new JunctionFailureException(JunctionErrorCode.RecoveryBlocked,"La caché existente no coincide con el journal fallido y Current verificado; se conserva sin modificar.");
            }
            await CreateSnapshotAsync(source,operation.SnapshotPath,operation,initial,ct);operation.ManifestHash=expected.ManifestHash;operation.State=JunctionOperationState.SnapshotCreated;await PersistAsync(operation,ct);MaybeInject("SnapshotCreated");await AuditAsync("PreJunctionSnapshotCreated",operation,"Completed",$"Snapshot verificado: {initial.Files.Count} archivos.",ct);

            if(request.VerifiedExistingTargetHash is null)
            {
                var staging=$"{target}.gsh-staging-{operation.OperationId:N}";operation.State=JunctionOperationState.CopyStarted;await PersistAsync(operation,ct);MaybeInject("CopyStarted");await AuditAsync("SaveFolderCopyStarted",operation,"Started","Copia a staging iniciada.",ct);CopyTree(source,staging,ct);InjectCopyFault(staging);var copied=await InventoryAsync(staging,ct);MaybeInject("BeforeCopyVerification");EnsureEquivalent(initial,copied,"La copia de staging no coincide con el origen.");operation.State=JunctionOperationState.CopyVerified;await PersistAsync(operation,ct);MaybeInject("CopyVerified");await AuditAsync("SaveFolderCopyVerified",operation,"Completed",$"Copia verificada con SHA-256: {copied.Files.Count} archivos.",ct);
                if(Directory.Exists(target))Directory.Delete(target,false);Directory.Move(staging,target);MaybeInject("TargetPromoted");
            }
            else{operation.State=JunctionOperationState.CopyVerified;await PersistAsync(operation,ct);await AuditAsync("VerifiedRetryCacheReused",operation,"Completed","Caché de la operación fallida verificada y reutilizada sin sustituirla.",ct);}
            Directory.Move(source,operation.BackupPath);operation.State=JunctionOperationState.SourceRenamed;await PersistAsync(operation,ct);MaybeInject("SourceRenamed");await AuditAsync("OriginalFolderBackedUp",operation,"Completed","La carpeta original se conservó como backup recuperable.",ct);
            WindowsJunctionApi.Create(source,target);operation.State=JunctionOperationState.JunctionCreated;await PersistAsync(operation,ct);MaybeInject("JunctionCreated");await AuditAsync("JunctionCreated",operation,"Completed","Junction NTFS creado mediante API de reparse points.",ct);
            MaybeInject("BeforeJunctionVerification");InjectFinalContentFault(target);var verified=await VerifyPhysicalWithTransientRetryAsync(operation,ct);
            if(!verified.Success)throw new JunctionFailureException(verified.ErrorCode,verified.Message+(verified.Warnings.Count>0?" "+string.Join("; ",verified.Warnings):""));
            var finalDifference=DescribeDifference(expected,await InventoryWithTransientRetryAsync(target,ct));
            if(finalDifference is not null)throw new JunctionFailureException(JunctionErrorCode.HashMismatch,"Fase FinalCacheVerification: "+finalDifference);
            verified=await VerifyPhysicalWithTransientRetryAsync(operation,ct);
            if(!verified.Success)throw new JunctionFailureException(verified.ErrorCode,verified.Message+(verified.Warnings.Count>0?" "+string.Join("; ",verified.Warnings):""));
            operation.State=JunctionOperationState.Active;operation.JunctionTarget=target;operation.ReparseTag=verified.ReparseTag;operation.LastVerificationUtc=DateTimeOffset.UtcNow;await PersistAsync(operation,ct);await AuditAsync("JunctionVerified",operation,"Completed","Junction y contenido verificados.",ct);return verified with{OperationId=operation.OperationId,Message="Junction activo y verificado; el backup original se conserva."};
        }
        catch(Exception ex)
        {
            var code=ex is JunctionFailureException failure?failure.Code:ex is UnauthorizedAccessException?JunctionErrorCode.AccessDenied:ex is IOException io&&IsTransientFileAccess(io)?JunctionErrorCode.Busy:JunctionErrorCode.Unexpected;var recovered=await TryRollbackPreparationAsync(operation,ct);operation.State=recovered?JunctionOperationState.FailedRecoverable:JunctionOperationState.FailedBlocked;operation.FailureReason=ex.Message;await PersistAsync(operation,ct);await AuditAsync("JunctionCreationFailed",operation,recovered?"Recoverable":"Blocked",ex.Message,ct);return Fail(operation,code,$"La preparación falló de forma controlada. {(recovered?"La ruta original quedó restaurada.":"Se conservaron las copias para revisión.")}",ex.Message);
        }
        finally{gate.Release();}
    }

    public async Task<JunctionResult> VerifyAsync(Guid operationId,CancellationToken ct=default)
    {
        var operation=await operations.GetAsync(operationId,ct);if(operation is null)return EmptyFail(operationId,JunctionErrorCode.InvalidPath,"Operación no encontrada.");var result=await VerifyPhysicalWithTransientRetryAsync(operation,ct);if(result.Success){operation.LastVerificationUtc=DateTimeOffset.UtcNow;operation.ReparseTag=result.ReparseTag;operation.JunctionTarget=result.TargetPath;await PersistAsync(operation,ct);}else if(result.ErrorCode==JunctionErrorCode.Tampered){operation.State=JunctionOperationState.FailedBlocked;operation.FailureReason=result.Message;await PersistAsync(operation,ct);await AuditAsync("JunctionTamperingDetected",operation,"Blocked",result.Message,ct);}return result;
    }

    public async Task<JunctionResult> CleanupRedundantBackupAsync(Guid operationId,CancellationToken ct=default)
    {
        var operation=await operations.GetAsync(operationId,ct);if(operation is null)return EmptyFail(operationId,JunctionErrorCode.InvalidPath,"Operación no encontrada.");
        return await WithOperationLockAsync(operation,async()=>
        {
            if(operation.State!=JunctionOperationState.Active||string.IsNullOrWhiteSpace(operation.BackupPath))return Success(operation,"No hay backup técnico pendiente de limpieza.",false);
            var verified=await VerifyPhysicalAsync(operation,ct);if(!verified.Success)return verified;
            if(!Same(operation.BackupPath,$"{operation.SourcePath}.gsh-backup-{operation.OperationId:N}"))
                return Fail(operation,JunctionErrorCode.RecoveryBlocked,"El backup técnico no coincide con la identidad y ruta de la operación.");
            // A crash between Delete and Persist leaves only the old path in the journal.
            // Reconcile it after proving the active junction and managed cache are still sound.
            if(!Directory.Exists(operation.BackupPath)){operation.BackupPath="";operation.FailureReason=null;await PersistAsync(operation,ct);return Success(operation,"Limpieza técnica interrumpida reconciliada.",false,verified.ReparseTag);}
            var pending=new Stack<string>();pending.Push(operation.BackupPath);
            while(pending.Count>0)
            {
                var entry=pending.Pop();var attributes=File.GetAttributes(entry);
                if(attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    const string reason="El backup técnico contiene un enlace; se conserva para revisión.";
                    if(operation.FailureReason!=reason){operation.FailureReason=reason;await PersistAsync(operation,ct);await AuditAsync("JunctionBackupRetained",operation,"Blocked",reason,ct);}
                    return Fail(operation,JunctionErrorCode.RecoveryBlocked,reason);
                }
                if(attributes.HasFlag(FileAttributes.Directory))foreach(var child in Directory.EnumerateFileSystemEntries(entry))pending.Push(child);
            }
            var backup=await InventoryAsync(operation.BackupPath,ct);var current=await InventoryAsync(operation.TargetPath,ct);
            if(!backup.ManifestHash.Equals(current.ManifestHash,StringComparison.OrdinalIgnoreCase))
            {
                const string reason="El backup técnico contiene archivos o hashes distintos de la partida protegida; se conserva.";
                if(operation.FailureReason!=reason){operation.FailureReason=reason;await PersistAsync(operation,ct);await AuditAsync("JunctionBackupRetained",operation,"Completed",reason,ct);}
                return Success(operation,reason,true,verified.ReparseTag);
            }
            Directory.Delete(operation.BackupPath,true);operation.BackupPath="";operation.FailureReason=null;await PersistAsync(operation,ct);await AuditAsync("RedundantJunctionBackupDeleted",operation,"Completed","Backup técnico idéntico a la caché protegida eliminado tras verificación SHA-256.",ct);
            return Success(operation,"Backup técnico redundante eliminado tras verificar hashes.",true,verified.ReparseTag);
        },ct);
    }

    public async Task<JunctionResult> UnlinkKeepingProgressAsync(Guid operationId,CancellationToken ct=default)
    {
        var operation=await operations.GetAsync(operationId,ct);if(operation is null)return EmptyFail(operationId,JunctionErrorCode.InvalidPath,"Operación no encontrada.");return await WithOperationLockAsync(operation,async()=>
        {
            var current=await VerifyPhysicalAsync(operation,ct);if(!current.Success)return current;operation.State=JunctionOperationState.RollbackStarted;await PersistAsync(operation,ct);await AuditAsync("JunctionRemovalRequested",operation,"Started","Desvinculación conservando el progreso actual.",ct);
            var latestSnapshot=GetSnapshotRoot(operation,"latest");var latest=await InventoryAsync(operation.TargetPath,ct);await CreateSnapshotAsync(operation.TargetPath,latestSnapshot,operation,latest,ct);MaybeInject("UnlinkBeforeRemoval");
            var restore=$"{operation.SourcePath}.gsh-restore-{operation.OperationId:N}";CopyTree(operation.TargetPath,restore,ct);EnsureEquivalent(latest,await InventoryAsync(restore,ct),"La copia de retorno no coincide con el destino.");
            WindowsJunctionApi.DeleteExpected(operation.SourcePath,operation.TargetPath);operation.State=JunctionOperationState.JunctionRemoved;await PersistAsync(operation,ct);MaybeInject("UnlinkAfterRemoval");await AuditAsync("JunctionRemoved",operation,"Completed","Se eliminó únicamente el reparse point; el destino permanece.",ct);if(!Directory.Exists(operation.TargetPath))throw new JunctionFailureException(JunctionErrorCode.TargetMissing,"El destino desapareció inesperadamente.");
            Directory.Move(restore,operation.SourcePath);EnsureEquivalent(latest,await InventoryAsync(operation.SourcePath,ct),"La carpeta restaurada no conserva el progreso actual.");operation.State=JunctionOperationState.Completed;operation.CompletedUtc=DateTimeOffset.UtcNow;await PersistAsync(operation,ct);await AuditAsync("SaveProgressCopiedBack",operation,"Completed","La ruta original vuelve a ser una carpeta normal con el progreso actual.",ct);return Success(operation,"Desvinculado conservando progreso; destino y backup inicial intactos.",false);
        },ct);
    }

    public async Task<JunctionResult> ReprotectAfterUnlinkAsync(Guid operationId,CancellationToken ct=default)
    {
        var operation=await operations.GetAsync(operationId,ct);if(operation is null)return EmptyFail(operationId,JunctionErrorCode.InvalidPath,"Operación no encontrada.");return await WithOperationLockAsync(operation,async()=>
        {
            if(operation.State!=JunctionOperationState.Completed||EntryExists(operation.SourcePath)&&IsReparse(operation.SourcePath))return Fail(operation,JunctionErrorCode.RecoveryBlocked,"La operación no está en un estado recuperable para restaurar el junction.");
            if(!Directory.Exists(operation.SourcePath)||!Directory.Exists(operation.TargetPath))return Fail(operation,JunctionErrorCode.TargetMissing,"Falta la copia local necesaria para restaurar el junction.");
            var source=await InventoryAsync(operation.SourcePath,ct);var target=await InventoryAsync(operation.TargetPath,ct);EnsureEquivalent(target,source,"La copia restaurada no coincide con la caché protegida; no se restauró el junction.");
            Directory.Delete(operation.SourcePath,true);WindowsJunctionApi.Create(operation.SourcePath,operation.TargetPath);var verified=await VerifyPhysicalAsync(operation,ct);if(!verified.Success)throw new JunctionFailureException(verified.ErrorCode,verified.Message);
            operation.State=JunctionOperationState.Active;operation.CompletedUtc=null;operation.JunctionTarget=operation.TargetPath;operation.ReparseTag=verified.ReparseTag;operation.LastVerificationUtc=DateTimeOffset.UtcNow;await PersistAsync(operation,ct);await AuditAsync("JunctionMigrationRolledBack",operation,"Completed","La migración de ruta se revirtió y el junction anterior quedó restaurado.",ct);return verified with{OperationId=operation.OperationId,Message="La migración no se completó; el junction anterior fue restaurado y verificado."};
        },ct);
    }

    public async Task<JunctionResult> UnlinkLegacyManagedAsync(Guid gameId,Guid saveProfileId,string sourcePath,string targetPath,CancellationToken ct=default)
    {
        var source=Normalize(sourcePath);var target=Normalize(targetPath);var operation=new JunctionOperation{GameId=gameId,SaveProfileId=saveProfileId,DeviceId=paths.CurrentDeviceId,SourcePath=source,TargetPath=target,SnapshotPath=GetLegacySnapshotRoot(gameId)};
        return await WithOperationLockAsync(operation,async()=>
        {
            var inspected=await InspectAsync(source,target,ct);if(!inspected.Success)return Fail(operation,JunctionErrorCode.NotExpectedJunction,"El junction heredado no coincide con su caché registrada.");if(!Directory.Exists(target))return Fail(operation,JunctionErrorCode.TargetMissing,"La caché del junction heredado no está disponible.");
            var current=await InventoryAsync(target,ct);await CreateSnapshotAsync(target,operation.SnapshotPath,operation,current,ct);operation.ManifestHash=current.ManifestHash;await PersistAsync(operation,ct);
            var restore=$"{source}.gsh-restore-{operation.OperationId:N}";CopyTree(target,restore,ct);EnsureEquivalent(current,await InventoryAsync(restore,ct),"La copia de retorno del junction heredado no coincide con la caché.");WindowsJunctionApi.DeleteExpected(source,target);Directory.Move(restore,source);EnsureEquivalent(current,await InventoryAsync(source,ct),"La ruta heredada no conserva el contenido protegido actual.");operation.State=JunctionOperationState.Completed;operation.CompletedUtc=DateTimeOffset.UtcNow;operation.JunctionTarget=target;operation.LastVerificationUtc=DateTimeOffset.UtcNow;await PersistAsync(operation,ct);await AuditAsync("LegacyJunctionUnlinked",operation,"Completed","Junction heredado convertido en carpeta física sin descartar datos previos desconocidos.",ct);return Success(operation,"Junction heredado desvinculado de forma segura; se conservaron los datos existentes porque no había estado previo verificable.",false);
        },ct);
    }

    public async Task<JunctionResult> RestorePreviousStateAsync(Guid operationId,CancellationToken ct=default)
    {
        var operation=await operations.GetAsync(operationId,ct);if(operation is null)return EmptyFail(operationId,JunctionErrorCode.InvalidPath,"Operación no encontrada.");return await WithOperationLockAsync(operation,async()=>
        {
            var current=await VerifyPhysicalAsync(operation,ct);if(!current.Success)return current;if(!Directory.Exists(operation.BackupPath))return Fail(operation,JunctionErrorCode.RecoveryBlocked,"No existe el backup original verificable.");operation.State=JunctionOperationState.RollbackStarted;await PersistAsync(operation,ct);await AuditAsync("JunctionRollbackStarted",operation,"Started","Restauración avanzada del estado previo.",ct);
            var latestSnapshot=GetSnapshotRoot(operation,"before-previous-state");await CreateSnapshotAsync(operation.TargetPath,latestSnapshot,operation,await InventoryAsync(operation.TargetPath,ct),ct);
            WindowsJunctionApi.DeleteExpected(operation.SourcePath,operation.TargetPath);operation.State=JunctionOperationState.JunctionRemoved;await PersistAsync(operation,ct);Directory.Move(operation.BackupPath,operation.SourcePath);operation.State=JunctionOperationState.SourceRestored;await PersistAsync(operation,ct);
            var initial=await ReadSnapshotInventoryAsync(operation.SnapshotPath,ct);EnsureEquivalent(initial,await InventoryAsync(operation.SourcePath,ct),"El backup original no coincide con el snapshot inicial.");operation.State=JunctionOperationState.Completed;operation.CompletedUtc=DateTimeOffset.UtcNow;await PersistAsync(operation,ct);await AuditAsync("PreviousStateRestored",operation,"Completed","Estado anterior restaurado; el progreso nuevo sigue en destino y snapshot posterior.",ct);await AuditAsync("JunctionRollbackCompleted",operation,"Completed","Rollback avanzado verificado.",ct);return Success(operation,"Estado anterior restaurado; el progreso posterior permanece en el destino y snapshot.",false);
        },ct);
    }

    public async Task<IReadOnlyList<JunctionResult>> RecoverIncompleteAsync(CancellationToken ct=default)
    {
        var results=new List<JunctionResult>();foreach(var operation in await operations.GetIncompleteAsync(ct))
        {
            JunctionResult result;var inspected=await InspectAsync(operation.SourcePath,operation.TargetPath,ct);
            var restore=$"{operation.SourcePath}.gsh-restore-{operation.OperationId:N}";if(!EntryExists(operation.SourcePath)&&Directory.Exists(restore)){Directory.Move(restore,operation.SourcePath);EnsureEquivalent(await InventoryAsync(operation.TargetPath,ct),await InventoryAsync(operation.SourcePath,ct),"La recuperación del progreso actual no coincide.");operation.State=JunctionOperationState.Completed;operation.CompletedUtc=DateTimeOffset.UtcNow;await PersistAsync(operation,ct);result=Success(operation,"Desvinculación interrumpida recuperada con el progreso actual.",false);}
            else if(inspected.Success){operation.State=JunctionOperationState.Active;operation.JunctionTarget=operation.TargetPath;operation.ReparseTag=MountPointReparseTag;operation.LastVerificationUtc=DateTimeOffset.UtcNow;await PersistAsync(operation,ct);result=Success(operation,"Operación interrumpida reconocida como junction activo verificado.",true);}
            else if(!EntryExists(operation.SourcePath)&&Directory.Exists(operation.BackupPath))
            {Directory.Move(operation.BackupPath,operation.SourcePath);operation.State=JunctionOperationState.FailedRecoverable;operation.FailureReason="Origen restaurado tras interrupción.";await PersistAsync(operation,ct);result=Fail(operation,JunctionErrorCode.None,"Recuperación idempotente completada: origen restaurado.");}
            else if(Directory.Exists(operation.SourcePath)&&!IsReparse(operation.SourcePath)){operation.State=JunctionOperationState.FailedRecoverable;operation.FailureReason="La carpeta original está presente; no se requirió acción destructiva.";await PersistAsync(operation,ct);result=Fail(operation,JunctionErrorCode.None,"Estado seguro conservado; operación marcada recuperable.");}
            else{operation.State=JunctionOperationState.FailedBlocked;operation.FailureReason="Estado real ambiguo; recuperación bloqueada.";await PersistAsync(operation,ct);result=Fail(operation,JunctionErrorCode.RecoveryBlocked,"Estado ambiguo: se conservaron todas las copias.");}
            await AuditAsync("InterruptedJunctionOperationRecovered",operation,result.Success?"Completed":"Blocked",result.Message,ct);results.Add(result);
        }
        // Completed migrations from older builds may have left the technical source backup even
        // though the active junction and cache are already verified. Remove it only after the
        // same exact inventory comparison used by the explicit migration flow.
        var allOperations=await operations.GetAllAsync(ct);
        foreach(var operation in allOperations.Where(value=>value.State==JunctionOperationState.Active&&!string.IsNullOrWhiteSpace(value.BackupPath)))
        {
            if(HasConfigureRecoveryJournal(operation))continue;
            // Path migrations defer this deletion until their remote Current/Previous and
            // manual recovery have been reconciled by the migration coordinator.
            var migration=Path.Combine(paths.CloudGamesDirectory,operation.GameId.ToString("N"),"PathMigration","migration.json");
            if(File.Exists(migration))
            {
                try{using var document=JsonDocument.Parse(await File.ReadAllTextAsync(migration,ct));
                    if(document.RootElement.TryGetProperty("NewPath",out var path)&&path.ValueKind==JsonValueKind.String&&Same(path.GetString()!,operation.SourcePath))continue;}
                catch(Exception ex)when(ex is not OperationCanceledException){continue;}
            }
            var cleanup=await CleanupRedundantBackupAsync(operation.OperationId,ct);if(cleanup.Success&&cleanup.Message.StartsWith("Backup técnico redundante eliminado",StringComparison.Ordinal))results.Add(cleanup);
        }
        // A completed parent-to-child migration may retain the old parent's backup. It is safe to
        // remove only when it contains exactly the child now protected by the active junction and
        // both inventories are byte-for-byte identical. Any extra entry stays untouched.
        foreach(var previous in allOperations.Where(value=>(value.State==JunctionOperationState.Completed||value.State==JunctionOperationState.Active||value.State==JunctionOperationState.FailedRecoverable)&&!string.IsNullOrWhiteSpace(value.BackupPath)&&Directory.Exists(value.BackupPath)))
        {
            var active=allOperations.Where(value=>value.State==JunctionOperationState.Active&&value.OperationId!=previous.OperationId&&value.DeviceId==previous.DeviceId&&string.Equals(Path.GetDirectoryName(Normalize(value.SourcePath)),Normalize(previous.SourcePath),StringComparison.OrdinalIgnoreCase)).ToArray();
            if(active.Length!=1)continue;var child=active[0];var backupChild=Path.Combine(previous.BackupPath,Path.GetFileName(Normalize(child.SourcePath)));var entries=Directory.EnumerateFileSystemEntries(previous.BackupPath).ToArray();
            if(entries.Length!=1||!Directory.Exists(backupChild)||!Same(entries[0],backupChild))continue;
            var verified=await VerifyPhysicalAsync(child,ct);if(!verified.Success)continue;
            try
            {
                EnsureEquivalent(await InventoryAsync(backupChild,ct),await InventoryAsync(child.TargetPath,ct),"El backup padre no coincide con el SaveCache activo.");
                Directory.Delete(previous.BackupPath,true);previous.BackupPath="";if(previous.State!=JunctionOperationState.Completed){previous.State=JunctionOperationState.Completed;previous.CompletedUtc=DateTimeOffset.UtcNow;previous.FailureReason="Operación histórica sustituida por una protección hija verificada.";}await PersistAsync(previous,ct);await AuditAsync("RedundantParentMigrationBackupDeleted",previous,"Completed","Backup técnico padre idéntico al contenido protegido hijo eliminado tras verificación SHA-256.",ct);results.Add(Success(previous,"Backup técnico padre redundante eliminado tras verificar hashes.",true,verified.ReparseTag));
            }
            catch{}
        }
        return results;
    }

    public async Task<JunctionResult> CheckLaunchSafetyAsync(Guid gameId,CancellationToken ct=default)
    {
        var all=(await operations.GetAllAsync(ct)).Where(value=>value.GameId==gameId).ToArray();var pending=all.FirstOrDefault(value=>value.State is not(JunctionOperationState.Active or JunctionOperationState.Completed or JunctionOperationState.FailedRecoverable or JunctionOperationState.FailedBlocked));if(pending is not null)return Fail(pending,JunctionErrorCode.RecoveryBlocked,"Existe una operación de junction pendiente; lanzamiento bloqueado.");var active=all.Where(value=>value.State==JunctionOperationState.Active).ToArray();foreach(var operation in active){if(!Directory.Exists(operation.SnapshotPath))return Fail(operation,JunctionErrorCode.SnapshotFailed,"Falta el snapshot inicial; lanzamiento bloqueado.");if(!Directory.Exists(operation.TargetPath))return Fail(operation,JunctionErrorCode.TargetMissing,"El destino no está disponible; lanzamiento bloqueado.");var result=await InspectAsync(operation.SourcePath,operation.TargetPath,ct);if(!result.Success)return result with{OperationId=operation.OperationId};}return new(true,JunctionErrorCode.None,active.Length==0?"Sin junction activo.":"Junction activo disponible y no manipulado.",null,null,null,active.Length>0,active.FirstOrDefault()?.OperationId??Guid.Empty,[]);
    }

    public async Task<IReadOnlyList<JunctionResult>> CreatePostSessionSnapshotsAsync(Guid gameId,CancellationToken ct=default)
    {
        var results=new List<JunctionResult>();foreach(var operation in (await operations.GetAllAsync(ct)).Where(value=>value.GameId==gameId&&value.State==JunctionOperationState.Active)){var verified=await InspectAsync(operation.SourcePath,operation.TargetPath,ct);if(!verified.Success){results.Add(verified with{OperationId=operation.OperationId});continue;}var path=GetSnapshotRoot(operation,"post-session-"+DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss"));try{var inventory=await InventoryAsync(operation.TargetPath,ct);await CreateSnapshotAsync(operation.TargetPath,path,operation,inventory,ct);await AuditAsync("PostGameSnapshotCreated",operation,"Completed",$"Snapshot posterior verificado: {inventory.Files.Count} archivos.",ct);results.Add(Success(operation,"Snapshot local posterior verificado.",true));}catch(Exception ex){results.Add(Fail(operation,JunctionErrorCode.SnapshotFailed,"No se pudo crear el snapshot posterior.",ex.Message));}}return results;
    }

    public Task<JunctionResult> InspectAsync(string path,string? expectedTarget=null,CancellationToken ct=default)
    {
        try{var source=Normalize(path);if(!EntryExists(source)||!IsReparse(source))return Task.FromResult(new JunctionResult(false,JunctionErrorCode.NotExpectedJunction,"La ruta no es un junction.",source,expectedTarget,null,false,Guid.Empty,[]));var info=WindowsJunctionApi.Read(source);if(info.Tag!=MountPointReparseTag)return Task.FromResult(new JunctionResult(false,JunctionErrorCode.Tampered,"El reparse tag no es IO_REPARSE_TAG_MOUNT_POINT.",source,info.Target,info.Tag,false,Guid.Empty,[]));if(expectedTarget is not null&&!Same(info.Target,expectedTarget))return Task.FromResult(new JunctionResult(false,JunctionErrorCode.Tampered,"El junction apunta a un destino distinto del registrado.",source,info.Target,info.Tag,false,Guid.Empty,[]));return Task.FromResult(new JunctionResult(true,JunctionErrorCode.None,"Junction verificado.",source,info.Target,info.Tag,true,Guid.Empty,[]));}catch(Exception ex){return Task.FromResult(new JunctionResult(false,JunctionErrorCode.Unexpected,ex.Message,path,expectedTarget,null,false,Guid.Empty,[]));}
    }

    public async Task<OperationResult> AnalyzeAsync(string path,CancellationToken ct=default){var result=await InspectAsync(path,null,ct);return new(result.Success,FeatureState.Real,result.Message);}
    public Task<OperationResult> CreateAsync(string source,string target,CancellationToken ct=default)=>Task.FromResult(new OperationResult(false,FeatureState.Real,"Use PrepareAsync: la creación aislada sin snapshot, journal y perfil está bloqueada."));
    public async Task<OperationResult> ValidateAsync(string path,CancellationToken ct=default){var result=await InspectAsync(path,null,ct);return new(result.Success,FeatureState.Real,result.Message);}
    public Task<OperationResult> RepairAsync(string path,CancellationToken ct=default)=>Task.FromResult(new OperationResult(false,FeatureState.Real,"La reparación automática destructiva está bloqueada."));
    public Task<OperationResult> RemoveAsync(string path,CancellationToken ct=default)=>Task.FromResult(new OperationResult(false,FeatureState.Real,"Se requiere OperationId y destino registrado para retirar un junction."));
    public Task<OperationResult> RollbackAsync(string path,CancellationToken ct=default)=>Task.FromResult(new OperationResult(false,FeatureState.Real,"Se requiere OperationId y modo de rollback explícito."));

    private JunctionResult? ValidatePreparation(JunctionPreparationRequest request,string source,string target)
    {
        if(paths.IsDemo)return Fail(new(){OperationId=Guid.Empty,SourcePath=source,TargetPath=target},JunctionErrorCode.UnsafePath,"Demo no crea junctions reales.");if(!OperatingSystem.IsWindows())return Fail(new(){SourcePath=source,TargetPath=target},JunctionErrorCode.UnsupportedVolume,"Los junctions requieren Windows.");if(!request.UserConfirmedRealOperation&&!paths.IsIsolatedTestMode)return Fail(new(){SourcePath=source,TargetPath=target},JunctionErrorCode.UnsafePath,"La operación real requiere confirmación explícita.");
        if(!Path.IsPathFullyQualified(source)||!Path.IsPathFullyQualified(target)||IsUnc(source)||IsUnc(target))return Fail(new(){SourcePath=source,TargetPath=target},JunctionErrorCode.InvalidPath,"Origen y destino deben ser rutas locales absolutas, no UNC.");if(Same(source,target)||Contains(source,target)||Contains(target,source))return Fail(new(){SourcePath=source,TargetPath=target},JunctionErrorCode.UnsafePath,"Origen y destino deben ser árboles independientes.");if(!Directory.Exists(source)||IsDriveRoot(source)||IsDriveRoot(target)||IsCritical(source)||IsCritical(target))return Fail(new(){SourcePath=source,TargetPath=target},JunctionErrorCode.UnsafePath,"Ruta inexistente, raíz o ubicación crítica bloqueada.");
        if(IsReparseInChain(source)||IsReparseInChain(target))return Fail(new(){SourcePath=source,TargetPath=target},JunctionErrorCode.UnsafePath,"Se detectó un reparse point no autorizado en la ruta.");if(request.VerifiedExistingTargetHash is null&&Directory.Exists(target)&&Directory.EnumerateFileSystemEntries(target).Any())return Fail(new(){SourcePath=source,TargetPath=target},JunctionErrorCode.UnsafePath,"El destino debe estar ausente o vacío para evitar sobrescrituras.");
        try{foreach(var path in new[]{source,target}){var root=Path.GetPathRoot(path)!;var drive=new DriveInfo(root);if(drive.DriveType!=DriveType.Fixed||!drive.DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))return Fail(new(){SourcePath=source,TargetPath=target},JunctionErrorCode.UnsupportedVolume,"Solo se admiten unidades locales fijas NTFS.");}}catch(Exception ex){return Fail(new(){SourcePath=source,TargetPath=target},JunctionErrorCode.UnsupportedVolume,"No se pudo validar el volumen.",ex.Message);}
        if(paths.IsIsolatedTestMode){var allowed=Normalize(@"C:\GameSyncHub_Test\Junctions");var syncDevices=Normalize(@"C:\GameSyncHub_Test\Sync");var cache=Normalize(@"C:\GameSyncHub_Test\Sync\LocalCache");var validSource=Contains(allowed,source)||Contains(Path.Combine(syncDevices,"DeviceA"),source)||Contains(Path.Combine(syncDevices,"DeviceB"),source);if(!validSource||(!Contains(allowed,target)&&!Contains(cache,target)))return Fail(new(){SourcePath=source,TargetPath=target},JunctionErrorCode.UnsafePath,"En test el origen debe permanecer en Junctions/DeviceA/DeviceB y el destino en Junctions o Sync\\LocalCache.");}
        if(!string.IsNullOrWhiteSpace(request.GameProcessName)){var running=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(request.GameProcessName));try{if(running.Length>0)return Fail(new(){SourcePath=source,TargetPath=target},JunctionErrorCode.GameRunning,"El proceso del juego está abierto.");}finally{foreach(var process in running)process.Dispose();}}return null;
    }

    private async Task<JunctionResult> VerifyPhysicalAsync(JunctionOperation operation,CancellationToken ct)
    {
        if(paths.IsIsolatedTestMode)
        {
            var injected=Environment.GetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT");
            if(string.Equals(injected,"PersistentHashMismatch",StringComparison.OrdinalIgnoreCase)||string.Equals(injected,"TransientHashMismatch",StringComparison.OrdinalIgnoreCase)&&TransientVerificationInjected.TryAdd(operation.OperationId,0))
                return Fail(operation,JunctionErrorCode.HashMismatch,"Fase JunctionVerification: discrepancia sintética de hash.");
            if(string.Equals(injected,"PersistentBusy",StringComparison.OrdinalIgnoreCase)
                ||string.Equals(injected,"TransientBusy",StringComparison.OrdinalIgnoreCase)&&TransientVerificationInjected.TryAdd(operation.OperationId,0)
                ||string.Equals(injected,"TransientBusyThree",StringComparison.OrdinalIgnoreCase)&&TransientVerificationInjected.AddOrUpdate(operation.OperationId,1,(_,value)=>(byte)(value+1))<=3)
                return Fail(operation,JunctionErrorCode.Busy,"Fase JunctionVerification: archivo temporalmente inaccesible al inventariar la partida.");
        }
        var inspect=await InspectAsync(operation.SourcePath,operation.TargetPath,ct);if(!inspect.Success)return inspect with{OperationId=operation.OperationId};if(!Directory.Exists(operation.TargetPath))return Fail(operation,JunctionErrorCode.TargetMissing,"El destino registrado no está disponible.");
        var inventorySide="ruta enlazada del juego";
        try
        {
            var source=await InventoryAsync(operation.SourcePath,ct);inventorySide="caché protegida";var target=await InventoryAsync(operation.TargetPath,ct);
            var difference=DescribeDifference(source,target);
            if(difference is not null)return Fail(operation,JunctionErrorCode.HashMismatch,"Fase JunctionVerification: "+difference);
            return Success(operation,"Junction, destino y contenido verificados.",true,inspect.ReparseTag);
        }
        catch(UnauthorizedAccessException){return Fail(operation,JunctionErrorCode.AccessDenied,"Fase JunctionVerification: acceso denegado al inventariar "+inventorySide+".");}
        catch(IOException ex) when(IsTransientFileAccess(ex)){return Fail(operation,JunctionErrorCode.Busy,"Fase JunctionVerification: acceso temporalmente imposible al inventariar "+inventorySide+" ("+(ex is InventoryReadException read?read.Step:"lectura")+"). Código Windows="+(ex.HResult&0xffff));}
        catch(IOException ex) when((ex.HResult&0xffff)==448){return Fail(operation,JunctionErrorCode.Unexpected,"Fase JunctionVerification: Windows rechazó atravesar un punto de montaje no confiable al inventariar "+inventorySide+" ("+(ex is InventoryReadException read?read.Step:"lectura")+"). Código Windows=448; no se consideró un bloqueo temporal.");}
        catch(IOException ex){return Fail(operation,JunctionErrorCode.Unexpected,"Fase JunctionVerification: error no transitorio al inventariar "+inventorySide+" ("+(ex is InventoryReadException read?read.Step:"lectura")+"). Código Windows="+(ex.HResult&0xffff));}
    }

    private async Task<JunctionResult> VerifyPhysicalWithTransientRetryAsync(JunctionOperation operation,CancellationToken ct)
    {
        var result=await VerifyPhysicalAsync(operation,ct);
        foreach(var delay in VerificationRetryDelaysMs)
        {
            if(result.Success||result.ErrorCode!=JunctionErrorCode.Busy)break;
            await Task.Delay(delay,ct);
            result=await VerifyPhysicalAsync(operation,ct);
        }
        return result;
    }

    private static async Task<FolderInventory> InventoryWithTransientRetryAsync(string path,CancellationToken ct)
    {
        for(var attempt=0;;attempt++)
        {
            try { return await InventoryAsync(path,ct); }
            catch(IOException ex) when(IsTransientFileAccess(ex)&&attempt<VerificationRetryDelaysMs.Length)
            { await Task.Delay(VerificationRetryDelaysMs[attempt],ct); }
        }
    }

    private static bool IsTransientFileAccess(IOException ex)
    {
        var code=ex.HResult&0xffff;
        return code is 2 or 3 or 32 or 33;
    }

    private static void EnsurePlainTree(string root)
    {
        var pending=new Stack<string>();pending.Push(root);
        while(pending.Count>0)
        {
            var entry=pending.Pop();var attributes=File.GetAttributes(entry);
            if((attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("La caché contiene un enlace; se conserva sin modificar.");
            if((attributes&FileAttributes.Directory)!=0)
                foreach(var child in Directory.EnumerateFileSystemEntries(entry))pending.Push(child);
        }
    }

    private static string? DescribeDifference(FolderInventory expected,FolderInventory actual)
    {
        foreach(var pair in expected.Files.Zip(actual.Files))
        {
            var left=pair.First;var right=pair.Second;
            if(!left.RelativePath.Equals(right.RelativePath,StringComparison.OrdinalIgnoreCase)||left.Size!=right.Size||!left.Sha256.Equals(right.Sha256,StringComparison.OrdinalIgnoreCase))
            {
                var id=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(left.RelativePath)))[..12];
                var reason=!left.RelativePath.Equals(right.RelativePath,StringComparison.OrdinalIgnoreCase)?"ruta distinta":left.Size!=right.Size?"tamaño distinto":"SHA-256 distinto";
                return $"archivo id={id}, {reason}; rutas privadas omitidas.";
            }
        }
        if(expected.Files.Count!=actual.Files.Count)return $"número de archivos distinto ({expected.Files.Count}/{actual.Files.Count}); rutas privadas omitidas.";
        if(!expected.EmptyDirectories.SequenceEqual(actual.EmptyDirectories,StringComparer.OrdinalIgnoreCase))return "estructura de carpetas vacías distinta; rutas privadas omitidas.";
        return null;
    }

    private async Task<bool> TryRollbackPreparationAsync(JunctionOperation operation,CancellationToken ct)
    {
        await Task.CompletedTask;
        try{if(Directory.Exists(operation.SourcePath)&&IsReparse(operation.SourcePath)){var info=WindowsJunctionApi.Read(operation.SourcePath);if(info.Tag!=MountPointReparseTag||!Same(info.Target,operation.TargetPath))return false;WindowsJunctionApi.DeleteExpected(operation.SourcePath,operation.TargetPath);}if(!Directory.Exists(operation.SourcePath)&&Directory.Exists(operation.BackupPath))Directory.Move(operation.BackupPath,operation.SourcePath);return Directory.Exists(operation.SourcePath)&&!IsReparse(operation.SourcePath);}catch{return false;}
    }

    private async Task<JunctionResult> WithOperationLockAsync(JunctionOperation operation,Func<Task<JunctionResult>> action,CancellationToken ct)
    {var gate=Gates.GetOrAdd(operation.SourcePath,_=>new(1,1));if(!await gate.WaitAsync(0,ct))return Fail(operation,JunctionErrorCode.Busy,"Operación concurrente bloqueada.");await using var pathLock=await TryAcquireLockAsync(operation.SourcePath,operation.OperationId,ct);try{return pathLock is null?Fail(operation,JunctionErrorCode.Busy,"Otra instancia mantiene el lock."):await action();}catch(Exception ex){var inspect=await InspectAsync(operation.SourcePath,operation.TargetPath,ct);var restore=$"{operation.SourcePath}.gsh-restore-{operation.OperationId:N}";operation.State=inspect.Success?JunctionOperationState.Active:!EntryExists(operation.SourcePath)&&Directory.Exists(restore)?JunctionOperationState.JunctionRemoved:JunctionOperationState.FailedBlocked;operation.FailureReason=ex.Message;await PersistAsync(operation,ct);await AuditAsync("JunctionRollbackFailed",operation,operation.State==JunctionOperationState.FailedBlocked?"Blocked":"Recoverable",ex.Message,ct);return Fail(operation,ex is JunctionFailureException failure?failure.Code:ex is UnauthorizedAccessException?JunctionErrorCode.AccessDenied:JunctionErrorCode.Unexpected,"Rollback detenido; se conservaron todas las copias.",ex.Message);}finally{gate.Release();}}

    private async Task PersistAsync(JunctionOperation operation,CancellationToken ct){await operations.UpsertAsync(operation,ct);Directory.CreateDirectory(paths.JunctionJournalDirectory);var journal=Path.Combine(paths.JunctionJournalDirectory,$"{operation.OperationId:N}.json");var temp=journal+".tmp";await File.WriteAllTextAsync(temp,JsonSerializer.Serialize(operation,JsonOptions),new UTF8Encoding(false),ct);File.Move(temp,journal,true);}
    private async Task AuditAsync(string eventType,JunctionOperation operation,string result,string message,CancellationToken ct)=>await audit.AppendAsync(new AuditEntry{EventType=eventType,GameId=operation.GameId,DeviceId=operation.DeviceId,Operation="Junction",PortablePath=Path.GetFileName(operation.SourcePath),PreviousState=null,ResultingState=operation.State.ToString(),Result=result,Message=message,CorrelationId=operation.OperationId},ct);
    private bool HasConfigureRecoveryJournal(JunctionOperation operation)
    {
        var root=Path.Combine(paths.RecoveryDirectory,"Journals");
        if(!Directory.Exists(root))return false;
        try
        {
            foreach(var file in Directory.EnumerateFiles(root,"*.json",SearchOption.TopDirectoryOnly))
            {
                var recovery=JsonSerializer.Deserialize<RecoveryOperation>(File.ReadAllText(file));
                if(recovery?.GameId==operation.GameId&&recovery.DeviceId==operation.DeviceId
                    &&Same(recovery.OriginalSavePath,operation.SourcePath)
                    &&Same(recovery.ManagedSavePath,operation.TargetPath))return true;
            }
            return false;
        }
        catch{return true;}
    }

    private string GetSnapshotRoot(JunctionOperation operation,string kind)=>paths.IsIsolatedTestMode?Path.Combine(@"C:\GameSyncHub_Test\Junctions\Snapshots",operation.OperationId.ToString("N"),kind):Path.Combine(paths.SnapshotDirectory,operation.GameId.ToString("N"),operation.OperationId.ToString("N"),kind);
    private string GetLegacySnapshotRoot(Guid gameId)=>paths.IsIsolatedTestMode?Path.Combine(@"C:\GameSyncHub_Test\Junctions\Snapshots",Guid.NewGuid().ToString("N"),"legacy-current"):Path.Combine(paths.SnapshotDirectory,gameId.ToString("N"),Guid.NewGuid().ToString("N"),"legacy-current");
    private async Task CreateSnapshotAsync(string source,string snapshotRoot,JunctionOperation operation,FolderInventory inventory,CancellationToken ct){var data=Path.Combine(snapshotRoot,"data");var manifestPath=Path.Combine(snapshotRoot,"manifest.json");if(Directory.Exists(data)&&File.Exists(manifestPath)){EnsureEquivalent(inventory,await ReadSnapshotInventoryAsync(snapshotRoot,ct),"El snapshot existente no coincide; reintento bloqueado.");return;}if(Directory.Exists(snapshotRoot))throw new IOException("Existe un snapshot parcial ambiguo; no se sobrescribió.");CopyTree(source,data,ct);EnsureEquivalent(inventory,await InventoryAsync(data,ct),"Snapshot no verificable.");var manifest=new SnapshotManifest(1,DateTimeOffset.UtcNow,operation.GameId,operation.DeviceId,Path.GetFileName(source),operation.State.ToString(),inventory);await File.WriteAllTextAsync(manifestPath,JsonSerializer.Serialize(manifest,JsonOptions),new UTF8Encoding(false),ct);}
    private static async Task<FolderInventory> ReadSnapshotInventoryAsync(string snapshotRoot,CancellationToken ct){var json=await File.ReadAllTextAsync(Path.Combine(snapshotRoot,"manifest.json"),ct);return (JsonSerializer.Deserialize<SnapshotManifest>(json)??throw new InvalidDataException("Manifest de snapshot inválido.")).Inventory;}
    private static void CopyTree(string source,string destination,CancellationToken ct){if(Directory.Exists(destination)||File.Exists(destination))throw new IOException($"La ruta temporal ya existe: {destination}");Directory.CreateDirectory(destination);foreach(var directory in Directory.EnumerateDirectories(source,"*",SearchOption.AllDirectories)){ct.ThrowIfCancellationRequested();var relative=Path.GetRelativePath(source,directory);Directory.CreateDirectory(Path.Combine(destination,relative));}foreach(var file in Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories)){ct.ThrowIfCancellationRequested();var relative=Path.GetRelativePath(source,file);var output=Path.Combine(destination,relative);Directory.CreateDirectory(Path.GetDirectoryName(output)!);File.Copy(file,output,false);File.SetLastWriteTimeUtc(output,File.GetLastWriteTimeUtc(file));}}
    private static async Task<FolderInventory> InventoryAsync(string root,CancellationToken ct)
    {
        string[] paths;
        try{paths=Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase).ToArray();}
        catch(IOException ex){throw new InventoryReadException("enumerar archivos",ex);}
        var files=new List<FileManifest>();
        foreach(var file in paths)
        {
            ct.ThrowIfCancellationRequested();
            var relative=Path.GetRelativePath(root,file).Replace('\\','/');
            try
            {
                await using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,81920,FileOptions.Asynchronous|FileOptions.SequentialScan);
                var hash=Convert.ToHexString(await SHA256.HashDataAsync(stream,ct));var info=new FileInfo(file);
                files.Add(new(relative,info.Length,info.LastWriteTimeUtc,hash));
            }
            catch(IOException ex){throw new InventoryReadException("leer archivo id="+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(relative)))[..12],ex);}
        }
        string[] empty;
        try{empty=Directory.EnumerateDirectories(root,"*",SearchOption.AllDirectories).Where(path=>!Directory.EnumerateFileSystemEntries(path).Any()).Select(path=>Path.GetRelativePath(root,path).Replace('\\','/')).Order(StringComparer.OrdinalIgnoreCase).ToArray();}
        catch(IOException ex){throw new InventoryReadException("enumerar carpetas",ex);}
        var canonical=JsonSerializer.Serialize(new{Files=files.Select(value=>new{value.RelativePath,value.Size,value.Sha256}),EmptyDirectories=empty});
        return new(files,empty,Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))));
    }
    private static void EnsureEquivalent(FolderInventory expected,FolderInventory actual,string message){if(expected.Files.Count!=actual.Files.Count||!expected.EmptyDirectories.SequenceEqual(actual.EmptyDirectories,StringComparer.OrdinalIgnoreCase)||expected.Files.Zip(actual.Files).Any(pair=>!pair.First.RelativePath.Equals(pair.Second.RelativePath,StringComparison.OrdinalIgnoreCase)||pair.First.Size!=pair.Second.Size||!pair.First.Sha256.Equals(pair.Second.Sha256,StringComparison.OrdinalIgnoreCase)))throw new JunctionFailureException(JunctionErrorCode.HashMismatch,message);}
    private async Task<LockLease?> TryAcquireLockAsync(string source,Guid operationId,CancellationToken ct)
    {
        Directory.CreateDirectory(paths.JunctionLockDirectory);var name=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source)));var path=Path.Combine(paths.JunctionLockDirectory,name+".lock");
        async Task<LockLease> CreateAsync(){var stream=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);var payload=Encoding.UTF8.GetBytes($"{Environment.ProcessId}|{DateTimeOffset.UtcNow:O}|{operationId}");await stream.WriteAsync(payload,ct);await stream.FlushAsync(ct);return new LockLease(stream,path);}
        try{return await CreateAsync();}catch(IOException)
        {
            try{string text;await using(var stale=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){using var reader=new StreamReader(stale,Encoding.UTF8,true,1024,true);text=await reader.ReadToEndAsync(ct);}var parts=text.Split('|');if(parts.Length<2||!int.TryParse(parts[0],out var pid)||!DateTimeOffset.TryParse(parts[1],out var created)||created>DateTimeOffset.UtcNow-TimeSpan.FromMinutes(10)||IsProcessAlive(pid))return null;var preserved=path+".stale-"+DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff");File.Move(path,preserved,false);return await CreateAsync();}catch(IOException){return null;}
        }
    }
    private static string Normalize(string path)=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));private static bool Same(string left,string right)=>Normalize(left).Equals(Normalize(right),StringComparison.OrdinalIgnoreCase);private static bool Contains(string parent,string child)=>Normalize(child).StartsWith(Normalize(parent)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);private static bool IsUnc(string path)=>path.StartsWith("\\\\",StringComparison.Ordinal);private static bool IsDriveRoot(string path)=>Same(path,Path.GetPathRoot(path)!);private static bool IsReparse(string path)=>(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0;private static bool EntryExists(string path){try{_=File.GetAttributes(path);return true;}catch{return false;}}
    private void MaybeInject(string point){if(!paths.IsIsolatedTestMode||!string.Equals(Environment.GetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT"),point,StringComparison.OrdinalIgnoreCase))return;if(point.Equals("AccessDenied",StringComparison.OrdinalIgnoreCase))throw new UnauthorizedAccessException("Acceso denegado inyectado para pruebas.");throw new IOException($"Fallo de prueba inyectado en {point}.");}
    private void InjectFinalContentFault(string target){if(paths.IsIsolatedTestMode&&string.Equals(Environment.GetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT"),"FinalContentMismatch",StringComparison.OrdinalIgnoreCase))File.AppendAllText(Directory.EnumerateFiles(target,"*",SearchOption.AllDirectories).First(),"synthetic mismatch");}
    private void InjectCopyFault(string staging){if(!paths.IsIsolatedTestMode)return;var point=Environment.GetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT");if(point?.Equals("HashMismatch",StringComparison.OrdinalIgnoreCase)==true){var file=Directory.EnumerateFiles(staging,"*",SearchOption.AllDirectories).First();File.AppendAllText(file,"CORRUPTED");}else if(point?.Equals("IncompleteCopy",StringComparison.OrdinalIgnoreCase)==true){var file=Directory.EnumerateFiles(staging,"*",SearchOption.AllDirectories).First();File.Delete(file);}}
    private static bool IsReparseInChain(string path){var full=Normalize(path);var root=Path.GetPathRoot(full)!;var current=root;foreach(var part in full[root.Length..].Split(Path.DirectorySeparatorChar,StringSplitOptions.RemoveEmptyEntries)){current=Path.Combine(current,part);if((Directory.Exists(current)||File.Exists(current))&&IsReparse(current))return true;}return false;}
    private static bool IsCritical(string path){var values=new[]{Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),Environment.GetFolderPath(Environment.SpecialFolder.Desktop),Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),Environment.GetFolderPath(Environment.SpecialFolder.Windows),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),Path.GetTempPath()}.Where(value=>!string.IsNullOrWhiteSpace(value));return values.Any(value=>Same(path,value)||Contains(path,value));}
    private static bool IsProcessAlive(int pid){try{using var process=Process.GetProcessById(pid);return !process.HasExited;}catch(ArgumentException){return false;}}
    private static JunctionResult Success(JunctionOperation operation,string message,bool verified,uint? tag=MountPointReparseTag)=>new(true,JunctionErrorCode.None,message,operation.SourcePath,operation.TargetPath,tag,verified,operation.OperationId,[]);
    private static JunctionResult Fail(JunctionOperation operation,JunctionErrorCode code,string message,params string[] warnings)=>new(false,code,message,operation.SourcePath,operation.TargetPath,operation.ReparseTag,false,operation.OperationId,warnings);
    private static JunctionResult EmptyFail(Guid id,JunctionErrorCode code,string message)=>new(false,code,message,null,null,null,false,id,[]);
    private sealed record FileManifest(string RelativePath,long Size,DateTime LastWriteUtc,string Sha256);private sealed record FolderInventory(IReadOnlyList<FileManifest> Files,IReadOnlyList<string> EmptyDirectories,string ManifestHash);private sealed record SnapshotManifest(int SchemaVersion,DateTimeOffset CreatedUtc,Guid GameId,Guid DeviceId,string PortableSource,string State,FolderInventory Inventory);
    private sealed class InventoryReadException : IOException
    {
        public InventoryReadException(string step,IOException inner):base(step,inner){Step=step;HResult=inner.HResult;}
        public string Step{get;}
    }
    private sealed class JunctionFailureException(JunctionErrorCode code,string message):Exception(message){public JunctionErrorCode Code{get;}=code;}
    private sealed class LockLease(FileStream stream,string path):IAsyncDisposable{public async ValueTask DisposeAsync(){await stream.DisposeAsync();try{File.Delete(path);}catch{}}}
}

public static class WindowsJunctionApi
{
    private const uint GenericWrite=0x40000000,GenericRead=0x80000000,OpenExisting=3,OpenReparsePoint=0x00200000,BackupSemantics=0x02000000,FsctlSet=0x000900A4,FsctlGet=0x000900A8,FsctlDelete=0x000900AC;
    public static void Create(string linkPath,string targetPath){if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException();Directory.CreateDirectory(linkPath);var target=Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetPath));var substitute=@"\??\"+target;var substituteBytes=Encoding.Unicode.GetBytes(substitute);var printBytes=Encoding.Unicode.GetBytes(target);var pathBytes=new byte[substituteBytes.Length+2+printBytes.Length+2];Buffer.BlockCopy(substituteBytes,0,pathBytes,0,substituteBytes.Length);Buffer.BlockCopy(printBytes,0,pathBytes,substituteBytes.Length+2,printBytes.Length);var dataLength=8+pathBytes.Length;var buffer=new byte[8+dataLength];WriteUInt32(buffer,0,WindowsJunctionService.MountPointReparseTag);WriteUInt16(buffer,4,(ushort)dataLength);WriteUInt16(buffer,8,0);WriteUInt16(buffer,10,(ushort)substituteBytes.Length);WriteUInt16(buffer,12,(ushort)(substituteBytes.Length+2));WriteUInt16(buffer,14,(ushort)printBytes.Length);Buffer.BlockCopy(pathBytes,0,buffer,16,pathBytes.Length);using var handle=Open(linkPath,GenericWrite);if(!DeviceIoControl(handle,FsctlSet,buffer,buffer.Length,null,0,out _,IntPtr.Zero))throw new Win32Exception(Marshal.GetLastWin32Error(),"No se pudo crear el junction.");}
    public static (uint Tag,string Target) Read(string linkPath){var output=new byte[16*1024];using var handle=Open(linkPath,GenericRead);if(!DeviceIoControl(handle,FsctlGet,null,0,output,output.Length,out var returned,IntPtr.Zero))throw new Win32Exception(Marshal.GetLastWin32Error(),"No se pudo leer el reparse point.");if(returned<16)throw new InvalidDataException("Reparse point truncado.");var tag=BitConverter.ToUInt32(output,0);if(tag!=WindowsJunctionService.MountPointReparseTag)return(tag,"");var printOffset=BitConverter.ToUInt16(output,12);var printLength=BitConverter.ToUInt16(output,14);var target=Encoding.Unicode.GetString(output,16+printOffset,printLength);if(string.IsNullOrWhiteSpace(target)){var substituteOffset=BitConverter.ToUInt16(output,8);var substituteLength=BitConverter.ToUInt16(output,10);target=Encoding.Unicode.GetString(output,16+substituteOffset,substituteLength);if(target.StartsWith(@"\??\",StringComparison.Ordinal))target=target[4..];}return(tag,Path.TrimEndingDirectorySeparator(Path.GetFullPath(target)));}
    public static void DeleteExpected(string linkPath,string expectedTarget){var info=Read(linkPath);if(info.Tag!=WindowsJunctionService.MountPointReparseTag||!Path.TrimEndingDirectorySeparator(Path.GetFullPath(info.Target)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(expectedTarget)),StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("El junction fue manipulado; no se eliminó nada.");var buffer=new byte[8];WriteUInt32(buffer,0,info.Tag);using var handle=Open(linkPath,GenericWrite);if(!DeviceIoControl(handle,FsctlDelete,buffer,buffer.Length,null,0,out _,IntPtr.Zero))throw new Win32Exception(Marshal.GetLastWin32Error(),"No se pudo retirar el reparse point.");handle.Dispose();Directory.Delete(linkPath,false);if(!Directory.Exists(expectedTarget))throw new IOException("El destino no existe después de retirar el junction.");}
    private static SafeFileHandle Open(string path,uint access){var handle=CreateFile(path,access,FileShare.Read|FileShare.Write|FileShare.Delete,IntPtr.Zero,OpenExisting,OpenReparsePoint|BackupSemantics,IntPtr.Zero);if(handle.IsInvalid)throw new Win32Exception(Marshal.GetLastWin32Error(),$"No se pudo abrir el reparse point: {path}");return handle;}
    private static void WriteUInt16(byte[] buffer,int offset,ushort value)=>Buffer.BlockCopy(BitConverter.GetBytes(value),0,buffer,offset,2);private static void WriteUInt32(byte[] buffer,int offset,uint value)=>Buffer.BlockCopy(BitConverter.GetBytes(value),0,buffer,offset,4);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern SafeFileHandle CreateFile(string name,uint access,FileShare share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool DeviceIoControl(SafeFileHandle device,uint control,byte[]? input,int inputSize,byte[]? output,int outputSize,out int returned,IntPtr overlapped);
}
