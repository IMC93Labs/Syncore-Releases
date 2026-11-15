using System.Text.Json;
using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed class LegacyCloudMigrationService(
    StableSnapshotService snapshots,SavePackageCodec codec,IImmutableCloudStore remote,AppPaths paths,
    ICloudStateRepository cloud,ISaveSyncRepository legacySync,ICloudFaultInjector faults)
{
    private static readonly JsonSerializerOptions JsonOptions=new(){WriteIndented=true};
    private readonly SemaphoreSlim activationGate=new(1,1);

    public async Task<LegacyMigrationPreview> PreviewAsync(GameSaveSet saveSet,SaveProfile profile,string? verifiedLegacyLocalPath=null,CancellationToken ct=default)
    {
        if(IsAlreadyActive(saveSet))throw new InvalidOperationException("La nube segura ya está activa.");
        if(profile.GameId!=saveSet.GameId||saveSet.Sources.Count!=1)throw new InvalidOperationException("La migración requiere un único SaveSet inequívoco.");
        var local=saveSet.Sources[0].ActivePath;if(!Directory.Exists(local))throw new DirectoryNotFoundException("La copia local verificada no existe.");
        var localManifest=await SyncFileTools.BuildManifestAsync(local,saveSet.GameId,profile.Id,saveSet.DeviceId,1,null,null,"migration-preview",ct);
        var configuration=await legacySync.GetConfigurationAsync(profile.Id,ct);var knownLegacy=configuration?.BaseContentHash;string legacyDisplay=verifiedLegacyLocalPath??profile.RepositoryPath??"Partida principal/Generaciones";
        if(!string.IsNullOrWhiteSpace(verifiedLegacyLocalPath)&&Directory.Exists(verifiedLegacyLocalPath))knownLegacy=(await SyncFileTools.BuildManifestAsync(verifiedLegacyLocalPath,saveSet.GameId,profile.Id,saveSet.DeviceId,1,null,null,"migration-preview",ct)).ContentHash;
        var hashesMatch=!string.IsNullOrWhiteSpace(knownLegacy)&&knownLegacy.Equals(localManifest.ContentHash,StringComparison.OrdinalIgnoreCase);var localChanged=!string.IsNullOrWhiteSpace(configuration?.BaseContentHash)&&!configuration.BaseContentHash.Equals(localManifest.ContentHash,StringComparison.OrdinalIgnoreCase);var legacyChanged=false;var conflict=localChanged&&legacyChanged;
        var operation=saveSet.MigrationOperationId??Guid.NewGuid();var root=MigrationRoot(saveSet.GameId,operation);var message=conflict?"Local y legacy cambiaron: se conservarán ambas ramas y no se migrará silenciosamente.":hashesMatch?"Local y sistema anterior coinciden; la migración puede prepararse sin borrar la copia heredada.":localChanged?"Existe progreso local pendiente. Se protegerá como fuente de migración tras confirmación.":"No se puede demostrar todavía que local y legacy coincidan; necesita revisión.";
        return new(operation,saveSet.GameId,saveSet.Id,local,legacyDisplay,configuration?.RemoteGenerationId,localManifest.FileCount,localManifest.TotalBytes,localManifest.ContentHash,knownLegacy,hashesMatch,localChanged,legacyChanged,conflict,Path.Combine(root,operation.ToString("N")+".gshpack"),message);
    }

    public async Task<LegacyMigrationExecutionResult> PrepareAsync(LegacyMigrationPreview preview,CancellationToken ct=default)
    {
        var saveSet=await cloud.GetSaveSetAsync(preview.GameId,paths.CurrentDeviceId,ct);if(saveSet is null||saveSet.Id!=preview.SaveSetId)return new(false,"El SaveSet cambió; revisa de nuevo la migración.",preview.OperationId,CanResume:false);
        if(IsAlreadyActive(saveSet))return new(true,"La nube segura ya está activa.",preview.OperationId,saveSet.CurrentCommitId,saveSet.CurrentPackageId,true);
        if(preview.HasConflict||(!preview.HashesMatch&&!preview.HasLocalChanges))return new(false,"La fuente autoritativa no está demostrada; no se preparó ningún paquete.",preview.OperationId,CanResume:false);
        var root=MigrationRoot(preview.GameId,preview.OperationId);var journalPath=Path.Combine(root,"migration-journal.json");
        if(File.Exists(journalPath)){var prior=await ReadJournalAsync(journalPath,ct);if(prior is not null&&prior.Stage is "Prepared" or "Completed"){saveSet.MigrationOperationId=prior.OperationId;saveSet.LegacyMigrationState=prior.Stage=="Completed"?LegacyMigrationState.ResilientActive:LegacyMigrationState.MigrationPrepared;await cloud.UpsertSaveSetAsync(saveSet,ct);return new(true,"La misma migración ya estaba preparada; se reutiliza de forma idempotente.",prior.OperationId,prior.Commit.CommitId,prior.Package.PackageId,true,true);}}
        else if(Directory.Exists(root))Directory.Delete(root,true);
        Directory.CreateDirectory(root);saveSet.MigrationOperationId=preview.OperationId;saveSet.LegacyMigrationState=LegacyMigrationState.MigrationInProgress;saveSet.ResilientActivationVerified=false;await cloud.UpsertSaveSetAsync(saveSet,ct);
        try
        {
            await faults.HitAsync(CloudFaultPoint.BeforeSnapshot,preview.OperationId,ct);await faults.HitAsync(CloudFaultPoint.DuringSnapshot,preview.OperationId,ct);var snapshot=await snapshots.CreateAsync(preview.LocalPath,Path.Combine(root,"snapshot"),2,TimeSpan.FromMilliseconds(25),ct);await faults.HitAsync(CloudFaultPoint.AfterSnapshot,preview.OperationId,ct);
            await faults.HitAsync(CloudFaultPoint.BeforePackage,preview.OperationId,ct);await faults.HitAsync(CloudFaultPoint.DuringPackage,preview.OperationId,ct);var package=await codec.CreateAsync(snapshot.Path,preview.PackagePath,preview.GameId,preview.SaveSetId,saveSet.DeviceId,null,preview.OperationId,ct:ct);await faults.HitAsync(CloudFaultPoint.AfterPackage,preview.OperationId,ct);var validation=await codec.ValidateAsync(package.LocalPath,preview.GameId,preview.SaveSetId,ct);
            var commit=new RemoteCommit{CommitId=validation.Manifest.CommitId,PackageId=package.PackageId,PackageHash=package.PackageHash,ManifestHash=package.ManifestHash,GameId=preview.GameId,SaveSetId=preview.SaveSetId,DeviceId=saveSet.DeviceId,OperationId=preview.OperationId,FileCount=validation.Manifest.FileCount,TotalBytes=validation.Manifest.TotalBytes,CreatedUtc=validation.Manifest.CreatedUtc};
            var journal=new MigrationJournal(1,preview.OperationId,preview.GameId,preview.SaveSetId,"Prepared",preview,package,commit,true,DateTimeOffset.UtcNow,null);await WriteJournalAsync(journalPath,journal,ct);await faults.HitAsync(CloudFaultPoint.AfterJournal,preview.OperationId,ct);
            saveSet.LegacyMigrationState=LegacyMigrationState.MigrationPrepared;await cloud.UpsertSaveSetAsync(saveSet,ct);return new(true,"Migración preparada localmente. Aún no se ha escrito en la nube y legacy permanece intacto.",preview.OperationId,commit.CommitId,package.PackageId,true,true);
        }
        catch(Exception ex)when(ex is IOException or InvalidDataException or UnauthorizedAccessException or TimeoutException or OperationCanceledException)
        {
            saveSet.LegacyMigrationState=LegacyMigrationState.MigrationFailedRecoverable;saveSet.ResilientActivationVerified=false;await cloud.UpsertSaveSetAsync(saveSet,CancellationToken.None);return new(false,"Preparación interrumpida de forma recuperable: "+ex.Message,preview.OperationId,CanResume:true);
        }
    }

    public async Task<LegacyMigrationExecutionResult> ExecuteAsync(Guid gameId,Guid operationId,bool userConfirmed,CancellationToken ct=default)
    {
        await activationGate.WaitAsync(ct);try{return await ExecuteCoreAsync(gameId,operationId,userConfirmed,ct);}finally{activationGate.Release();}
    }

    private async Task<LegacyMigrationExecutionResult> ExecuteCoreAsync(Guid gameId,Guid operationId,bool userConfirmed,CancellationToken ct)
    {
        if(!userConfirmed)return new(false,"Migración cancelada sin cambios remotos.",operationId,CanResume:true);var root=MigrationRoot(gameId,operationId);var journalPath=Path.Combine(root,"migration-journal.json");var journal=await ReadJournalAsync(journalPath,ct);if(journal is null)return new(false,"No existe una preparación verificable para esta operación.",operationId);
        var saveSet=await cloud.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct);if(saveSet is null||saveSet.Id!=journal.SaveSetId)return new(false,"El SaveSet cambió; la nube no se modificó.",operationId);
        if(IsAlreadyActive(saveSet))return new(true,"La nube segura ya está activa.",operationId,saveSet.CurrentCommitId,saveSet.CurrentPackageId,true);
        if(journal.Stage=="Completed"&&saveSet.ResilientActivationVerified)return new(true,"La migración ya estaba completada y verificada.",operationId,journal.Commit.CommitId,journal.Package.PackageId,true);
        saveSet.LegacyMigrationState=LegacyMigrationState.MigrationInProgress;saveSet.ResilientActivationVerified=false;await cloud.UpsertSaveSetAsync(saveSet,ct);
        try
        {
            var current=await remote.ReadStateAsync(gameId,ct);if(current is not null&&(current.CurrentCommitId!=journal.Commit.CommitId||current.CurrentPackageId!=journal.Package.PackageId))throw new InvalidOperationException("Ya existe otro protocolo resiliente; se conserva y se requiere revisión.");
            await faults.HitAsync(CloudFaultPoint.BeforeUpload,operationId,ct);await faults.HitAsync(CloudFaultPoint.DuringUpload,operationId,ct);await remote.PutPackageAsync(journal.Package,ct);await faults.HitAsync(CloudFaultPoint.AfterUpload,operationId,ct);await faults.HitAsync(CloudFaultPoint.BeforeRemoteVerify,operationId,ct);
            var verifyPath=Path.Combine(root,"remote-verify.gshpack");if(File.Exists(verifyPath))File.Delete(verifyPath);await using(var input=await remote.OpenPackageAsync(gameId,journal.Package.PackageId,ct))await using(var output=new FileStream(verifyPath,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,FileOptions.Asynchronous|FileOptions.WriteThrough)){await input.CopyToAsync(output,ct);await output.FlushAsync(ct);output.Flush(true);}var verified=await codec.ValidateAsync(verifyPath,gameId,journal.SaveSetId,ct);if(!verified.PackageHash.Equals(journal.Package.PackageHash,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("El paquete remoto no coincide con el paquete preparado.");await faults.HitAsync(CloudFaultPoint.AfterRemoteVerify,operationId,ct);
            await faults.HitAsync(CloudFaultPoint.BeforeCommit,operationId,ct);await remote.PutCommitAsync(journal.Commit,ct);await faults.HitAsync(CloudFaultPoint.AfterCommit,operationId,ct);await faults.HitAsync(CloudFaultPoint.BeforeActivation,operationId,ct);await faults.HitAsync(CloudFaultPoint.BeforePublish,operationId,ct);var state=new RemoteCloudState{SchemaVersion=2,GameId=gameId,SaveSetId=journal.SaveSetId,CurrentCommitId=journal.Commit.CommitId,CurrentPackageId=journal.Package.PackageId,OperationId=operationId,Sequence=1,UpdatedUtc=DateTimeOffset.UtcNow};await remote.WriteStateAsync(state,ct);await faults.HitAsync(CloudFaultPoint.AfterPublish,operationId,ct);await faults.HitAsync(CloudFaultPoint.AfterActivationBeforeSqlite,operationId,ct);
            var readBack=await remote.ReadStateAsync(gameId,ct);if(readBack?.CurrentCommitId!=journal.Commit.CommitId||readBack.CurrentPackageId!=journal.Package.PackageId)throw new InvalidDataException("CurrentPackage no superó la verificación posterior a publicación.");
            journal.Package.Verified=true;await cloud.UpsertPackageAsync(journal.Package,ct);await cloud.UpsertCommitAsync(journal.Commit,ct);saveSet.CurrentCommitId=saveSet.BaseCommitId=journal.Commit.CommitId;saveSet.CurrentPackageId=journal.Package.PackageId;saveSet.State=CloudEngineState.Synced;saveSet.RemoteProtocolVersion=RemoteProtocolVersion.ResilientPackageV2;saveSet.LegacyMigrationState=LegacyMigrationState.ResilientActive;saveSet.ResilientActivationVerified=true;await cloud.UpsertSaveSetAsync(saveSet,ct);
            await faults.HitAsync(CloudFaultPoint.MigrationCleanup,operationId,ct);journal=journal with{Stage="Completed",UpdatedUtc=DateTimeOffset.UtcNow,Error=null};await WriteJournalAsync(journalPath,journal,ct);return new(true,"Nube resiliente activada y verificada. Partida principal permanece intacta como copia heredada recuperable.",operationId,journal.Commit.CommitId,journal.Package.PackageId,true);
        }
        catch(Exception ex)when(ex is IOException or InvalidDataException or UnauthorizedAccessException or TimeoutException or OperationCanceledException or InvalidOperationException)
        {
            saveSet.LegacyMigrationState=LegacyMigrationState.MigrationFailedRecoverable;saveSet.ResilientActivationVerified=false;if(saveSet.RemoteProtocolVersion!=RemoteProtocolVersion.ResilientPackageV2)saveSet.State=CloudEngineState.LocalReady;await cloud.UpsertSaveSetAsync(saveSet,CancellationToken.None);journal=journal with{Stage="FailedRecoverable",UpdatedUtc=DateTimeOffset.UtcNow,Error=ex.Message};await WriteJournalAsync(journalPath,journal,CancellationToken.None);return new(false,"Migración interrumpida de forma recuperable; legacy y local permanecen intactos. "+ex.Message,operationId,journal.Commit.CommitId,journal.Package.PackageId,true,true);
        }
    }

    private string MigrationRoot(Guid gameId,Guid operation)=>Path.Combine(paths.CloudGamesDirectory,gameId.ToString("N"),"LegacyMigration",operation.ToString("N"));
    private static bool IsAlreadyActive(GameSaveSet value)=>value.RemoteProtocolVersion==RemoteProtocolVersion.ResilientPackageV2&&value.LegacyMigrationState==LegacyMigrationState.ResilientActive&&value.ResilientActivationVerified&&!string.IsNullOrWhiteSpace(value.CurrentPackageId)&&!string.IsNullOrWhiteSpace(value.CurrentCommitId);
    private static async Task<MigrationJournal?> ReadJournalAsync(string path,CancellationToken ct){if(!File.Exists(path))return null;await using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);return await JsonSerializer.DeserializeAsync<MigrationJournal>(stream,JsonOptions,ct);}
    private static async Task WriteJournalAsync(string path,MigrationJournal value,CancellationToken ct){Directory.CreateDirectory(Path.GetDirectoryName(path)!);var temp=path+".tmp";await using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous|FileOptions.WriteThrough)){await JsonSerializer.SerializeAsync(stream,value,JsonOptions,ct);await stream.FlushAsync(ct);stream.Flush(true);}File.Move(temp,path,true);}
    private sealed record MigrationJournal(int SchemaVersion,Guid OperationId,Guid GameId,Guid SaveSetId,string Stage,LegacyMigrationPreview Preview,SavePackageRecord Package,RemoteCommit Commit,bool LegacyPreserved,DateTimeOffset UpdatedUtc,string? Error);
}
