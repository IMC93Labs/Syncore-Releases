using System.Text.Json;
using System.Diagnostics;
using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed record SaveSetPathMigrationResult(bool Completed,string Message,string? RecoveryPath=null);

// The remote Current is committed before either local junction is retired.  The journal is
// deliberately separate from CloudSyncOperation: publication still runs through that engine.
public sealed class SaveSetPathMigrationService(
    ICloudStateRepository repository,IImmutableCloudStore remote,ResilientCloudEngine engine,
    DurableCloudJournalStore cloudJournals,StableSnapshotService snapshots,SavePackageCodec codec,
    IJunctionService junctions,IJunctionOperationRepository junctionOperations,
    ISaveProfileRepository profiles,ILibraryService library,ISaveSyncService saveSync,IGameRepository games,AppPaths paths,IRemoteLibraryService? remoteLibrary=null)
{
    private sealed class Intent
    {
        public Guid GameId{get;set;} public Guid SaveSetId{get;set;} public Guid OperationId{get;set;}=Guid.NewGuid();
        public Guid SessionId{get;set;}=Guid.NewGuid(); public Guid OldProfileId{get;set;} public Guid? NewProfileId{get;set;}
        public Guid? OldJunctionOperationId{get;set;} public Guid? NewJunctionOperationId{get;set;}
        public string OldPath{get;set;}="";public string OldCache{get;set;}="";public string NewPath{get;set;}="";
        public string BaseCommit{get;set;}="";public string BasePackage{get;set;}="";
        public string? PublishedCommit{get;set;} public string? PublishedPackage{get;set;}
        public string? OldHash{get;set;} public string? NewHash{get;set;} public bool PreserveRecovery{get;set;}
        public string? RecoveryPath{get;set;} public string Stage{get;set;}="Planned";public string? Error{get;set;}
        public bool ConfirmedPathPublished{get;set;}
    }

    private string Root(Guid game)=>Path.Combine(paths.CloudGamesDirectory,game.ToString("N"),"PathMigration");
    private string Journal(Guid game)=>Path.Combine(Root(game),"migration.json");
    private string Snapshot(Guid game,string name)=>Path.Combine(Root(game),name);
    private FileStream Lock(Guid game)
    {
        Directory.CreateDirectory(Root(game));
        return new FileStream(Path.Combine(Root(game),"migration.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }
    private async Task<Intent?> ReadAsync(Guid game,CancellationToken ct)
    {
        var file=Journal(game);if(!File.Exists(file))return null;
        var intent=JsonSerializer.Deserialize<Intent>(await File.ReadAllTextAsync(file,ct))??throw new InvalidDataException("Journal de migración ilegible.");
        if(intent.GameId!=game||intent.SaveSetId!=CloudIdentity.SaveSetId(game))throw new InvalidDataException("Identidad de migración inconsistente.");
        return intent;
    }
    private async Task SaveAsync(Intent intent,CancellationToken ct)
    {
        var file=Journal(intent.GameId);var temp=file+".tmp";
        await using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough))
        {await JsonSerializer.SerializeAsync(stream,intent,cancellationToken:ct);await stream.FlushAsync(ct);stream.Flush(true);}
        File.Move(temp,file,true);
    }

    public async Task<SaveSetPathMigrationResult> StartAsync(Guid gameId,Guid oldProfileId,string newPath,bool useNewFiles,bool preserveRecovery,CancellationToken ct=default)
    {
        if(!useNewFiles)return new(false,"Confirma «Utilizar las partidas de la nueva ubicación».");
        using var gate=Lock(gameId);
        var existing=await ReadAsync(gameId,ct);
        if(existing is {Stage:not "Completed"})return await ContinueAsync(existing,ct);
        if(existing is {Stage:"Completed"}){await ReleaseCompletedMarkerAsync(existing,ct);await CompleteAuxiliaryAsync(existing,ct);}
        var profile=(await profiles.GetByGameAsync(gameId,ct)).SingleOrDefault(value=>value.Id==oldProfileId&&value.DeviceId==paths.CurrentDeviceId)
            ??throw new IOException("La protección anterior ya no coincide con la ficha.");
        if(string.IsNullOrWhiteSpace(profile.NormalizedPath)||string.IsNullOrWhiteSpace(profile.JunctionTarget)||!Directory.Exists(newPath))throw new IOException("Falta una de las carpetas necesarias.");
        var target=Path.TrimEndingDirectorySeparator(Path.GetFullPath(newPath));var old=Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile.NormalizedPath));
        if(Overlaps(target,old)||Overlaps(target,profile.JunctionTarget)||Overlaps(target,paths.Root))throw new IOException("Selecciona la carpeta exclusiva del juego fuera de la protección y de SYNCORE.");
        if((await profiles.GetAllAsync(ct)).Any(value=>value.Id!=oldProfileId&&value.DeviceId==paths.CurrentDeviceId&&!string.IsNullOrWhiteSpace(value.NormalizedPath)&&Overlaps(target,value.NormalizedPath)))
            throw new IOException("La carpeta nueva se solapa con otra protección; selecciona una carpeta exclusiva del juego.");
        if(!Directory.EnumerateFileSystemEntries(target).Any())throw new IOException("La nueva carpeta no contiene partidas distintas.");
        if((File.GetAttributes(target)&FileAttributes.ReparsePoint)!=0)throw new IOException("La nueva carpeta es un enlace; se requiere una carpeta física.");
        var set=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct)??throw new IOException("SaveSet ausente.");
        if(set.Id!=CloudIdentity.SaveSetId(gameId)||set.Sources.Count!=1||!Same(set.Sources[0].ActivePath,profile.JunctionTarget)
           ||string.IsNullOrWhiteSpace(set.CurrentCommitId)||string.IsNullOrWhiteSpace(set.CurrentPackageId))throw new IOException("La protección actual no tiene una identidad y fuente únicas verificadas.");
        var intent=new Intent{GameId=gameId,SaveSetId=set.Id,OldProfileId=oldProfileId,OldJunctionOperationId=profile.ActiveJunctionOperationId,
            OldPath=old,OldCache=profile.JunctionTarget,NewPath=target,BaseCommit=set.CurrentCommitId,BasePackage=set.CurrentPackageId,PreserveRecovery=preserveRecovery};
        await SaveAsync(intent,ct);
        return await ContinueAsync(intent,ct);
    }

    public async Task<IReadOnlyList<SaveSetPathMigrationResult>> RecoverIncompleteAsync(CancellationToken ct=default)
    {
        var results=new List<SaveSetPathMigrationResult>();if(!Directory.Exists(paths.CloudGamesDirectory))return results;
        foreach(var folder in Directory.EnumerateDirectories(paths.CloudGamesDirectory))
        {
            ct.ThrowIfCancellationRequested();if(!Guid.TryParseExact(Path.GetFileName(folder),"N",out var game)||!File.Exists(Journal(game)))continue;
            try{using var gate=Lock(game);var intent=await ReadAsync(game,ct);if(intent is {Stage:not "Completed"})results.Add(await ContinueAsync(intent,ct));else if(intent is not null){await ReleaseCompletedMarkerAsync(intent,ct);await CompleteAuxiliaryAsync(intent,ct);}}
            catch(Exception ex)when(ex is not OperationCanceledException){results.Add(new(false,$"Migración pendiente de revisión para {game}: {ex.Message}"));}
        }
        return results;
    }

    public async Task<bool> IsPendingAsync(Guid gameId,CancellationToken ct=default)=>(await ReadAsync(gameId,ct)) is {Stage:not "Completed"};

    private async Task<SaveSetPathMigrationResult> ContinueAsync(Intent intent,CancellationToken ct)
    {
        try
        {
            if(!Path.IsPathFullyQualified(intent.OldPath)||!Path.IsPathFullyQualified(intent.OldCache)||!Path.IsPathFullyQualified(intent.NewPath)
               ||Overlaps(intent.OldPath,intent.NewPath)||Overlaps(intent.NewPath,intent.OldCache)||Overlaps(intent.NewPath,paths.Root))
                throw new IOException("El journal contiene rutas inválidas o solapadas.");
            var old=(await profiles.GetByGameAsync(intent.GameId,ct)).FirstOrDefault(value=>value.Id==intent.OldProfileId);
            if(old is not null&&(!Same(old.NormalizedPath!,intent.OldPath)||!Same(old.JunctionTarget!,intent.OldCache)))
                throw new IOException("El perfil anterior cambió de ruta desde el inicio de la migración.");
            if(intent.Stage=="Planned")await PrepareAsync(intent,ct);
            if(intent.Stage is "Prepared" or "Publishing")await PublishAsync(intent,ct);
            if(intent.Stage=="Published")await LinkNewAsync(intent,ct);
            if(intent.Stage=="NewLinked")await UnlinkOldAsync(intent,ct);
            if(intent.Stage=="OldUnlinked")await FinishAsync(intent,ct);
            return new(intent.Stage=="Completed",intent.Stage=="Completed"?"Migración completada y verificada en este PC y en Drive.":$"Migración pendiente: {intent.Stage}.",intent.RecoveryPath);
        }
        catch(Exception ex)when(ex is not OperationCanceledException)
        {
            intent.Error=ex.Message;await SaveAsync(intent,CancellationToken.None);
            return new(false,$"Migración pendiente en {intent.Stage}: {ex.Message} Ambas partidas se conservaron.",intent.RecoveryPath);
        }
    }

    private async Task PrepareAsync(Intent intent,CancellationToken ct)
    {
        var old=await RequireOldAsync(intent,ct);
        await EnsureGameStoppedAsync(intent.GameId,ct);
        if(saveSync is LocalFirstSaveSyncService legacySync)
            await legacySync.ClaimPathMigrationAsync(intent.GameId,()=>engine.ClaimPathMigrationAsync(intent.GameId,intent.OperationId,ct),ct);
        else await engine.ClaimPathMigrationAsync(intent.GameId,intent.OperationId,ct);
        var state=await remote.ReadStateAsync(intent.GameId,ct);
        if(state?.CurrentCommitId!=intent.BaseCommit||state.CurrentPackageId!=intent.BasePackage||state.SaveSetId!=intent.SaveSetId)throw new IOException("Current cambió antes de preparar la migración.");
        if(!(await junctions.InspectAsync(intent.OldPath,intent.OldCache,ct)).Success)throw new IOException("El junction anterior ya no coincide con la caché registrada.");
        if(old.ActiveJunctionOperationId is Guid operation&&!(await junctions.VerifyAsync(operation,ct)).Success)throw new IOException("El journal del junction anterior no supera la verificación.");
        intent.OldHash=await EnsureSnapshotAsync(intent.OldCache,Snapshot(intent.GameId,"old-"+intent.OperationId.ToString("N")),ct);
        intent.NewHash=await EnsureSnapshotAsync(intent.NewPath,Snapshot(intent.GameId,"new-"+intent.OperationId.ToString("N")),ct);
        if(intent.PreserveRecovery)
        {
            var recovery=Path.Combine(paths.RecoveryDirectory,"ProtectedPathCopies",intent.GameId.ToString("N"),intent.OperationId.ToString("N"));
            intent.RecoveryPath=recovery;
            if(!Directory.Exists(recovery))await snapshots.CreateAsync(Snapshot(intent.GameId,"old-"+intent.OperationId.ToString("N")),recovery,ct:ct);
            if(await HashSafeAsync(recovery,ct)!=intent.OldHash)throw new IOException("La copia de recuperación anterior no supera la verificación.");
        }
        if(intent.OldHash==intent.NewHash)throw new IOException("Ambas carpetas son idénticas; usa la migración normal de ruta.");
        intent.Stage="Prepared";intent.Error=null;await SaveAsync(intent,ct);
    }

    private async Task PublishAsync(Intent intent,CancellationToken ct)
    {
        if(await HashSafeAsync(Snapshot(intent.GameId,"new-"+intent.OperationId.ToString("N")),ct)!=intent.NewHash)throw new IOException("La copia nueva verificada cambió.");
        if(intent.Stage=="Prepared"&&await HashSafeAsync(intent.NewPath,ct)!=intent.NewHash)throw new IOException("La carpeta nueva cambió antes de publicar Current.");
        if(intent.Stage=="Prepared"&&await HashSafeAsync(intent.OldCache,ct)!=intent.OldHash)throw new IOException("La partida anterior cambió antes de publicar Current.");
        var state=await remote.ReadStateAsync(intent.GameId,ct);
        var operation=(await repository.GetOperationsForGameAsync(intent.GameId,ct)).FirstOrDefault(value=>value.SessionId==intent.SessionId);
        if(state?.CurrentCommitId!=intent.BaseCommit&&operation?.CommitId!=state?.CurrentCommitId)throw new IOException("Current cambió por otra operación; no se sobrescribirá.");
        if(state?.CurrentCommitId==operation?.CommitId&&(await repository.GetSaveSetAsync(intent.GameId,paths.CurrentDeviceId,ct))?.CurrentCommitId!=state?.CurrentCommitId)
            await engine.RecoverAsync(ct);
        if(intent.Stage=="Prepared"){intent.Stage="Publishing";await SaveAsync(intent,ct);}
        var session=await repository.GetSessionAsync(intent.SessionId,ct);
        if(session is null&&state?.CurrentCommitId==intent.BaseCommit)
        {
            var set=await repository.GetSaveSetAsync(intent.GameId,paths.CurrentDeviceId,ct)??throw new IOException("SaveSet ausente.");
            if(set.PathMigrationOperationId!=intent.OperationId||set.Id!=intent.SaveSetId)throw new IOException("La migración perdió su bloqueo durable.");
            set.Sources=[new SaveSource{SaveSetId=set.Id,LegacySaveProfileId=intent.OldProfileId,OriginalPath=intent.NewPath,ActivePath=Snapshot(intent.GameId,"new-"+intent.OperationId.ToString("N")),Verified=true,JunctionRequired=false}];
            set.BaseCommitId=set.LocalHeadCommitId=intent.BaseCommit;set.HasLocalChanges=true;set.State=CloudEngineState.Playing;set.ActiveSessionId=intent.SessionId;
            await repository.UpsertSaveSetAsync(set,ct);
            session=new CloudSessionJournal{SessionId=intent.SessionId,GameId=intent.GameId,SaveSetId=intent.SaveSetId,DeviceId=paths.CurrentDeviceId,BaseCommitId=intent.BaseCommit,State=CloudEngineState.Playing,LaunchOrigin="SaveSetPathMigration"};
            await cloudJournals.WriteSessionAsync(session,ct);await repository.UpsertSessionAsync(session,ct);
            await engine.CompleteSessionAsync(intent.GameId,intent.SessionId,ct);
        }
        else if(state?.CurrentCommitId==intent.BaseCommit)await engine.RecoverAsync(ct);
        state=await remote.ReadStateAsync(intent.GameId,ct);
        operation=(await repository.GetOperationsForGameAsync(intent.GameId,ct)).FirstOrDefault(value=>value.SessionId==intent.SessionId&&value.CommitId==state?.CurrentCommitId);
        if(operation is null||state?.CurrentCommitId is null||state.CurrentPackageId!=operation.PackageId||state.PreviousCommitId!=intent.BaseCommit||state.PreviousPackageId!=intent.BasePackage||state.SaveSetId!=intent.SaveSetId)
            throw new IOException("La publicación nueva todavía no está verificada; reintenta al volver la conexión.");
        if((await repository.GetSaveSetAsync(intent.GameId,paths.CurrentDeviceId,ct))?.CurrentCommitId!=state.CurrentCommitId)
        {
            await engine.RecoverAsync(ct);
            if((await repository.GetSaveSetAsync(intent.GameId,paths.CurrentDeviceId,ct))?.CurrentCommitId!=state.CurrentCommitId)
                throw new IOException("Current remoto está publicado, pero la promoción local sigue pendiente.");
        }
        var package=await repository.GetPackageAsync(state.CurrentPackageId!,ct)??throw new IOException("Falta el paquete inmutable local.");
        var validation=await codec.ValidateAsync(package.LocalPath,intent.GameId,intent.SaveSetId,ct);
        if(validation.Manifest.CommitId!=state.CurrentCommitId||StableSnapshotService.CalculateManifestContentHash(validation.Manifest)!=intent.NewHash)
            throw new IOException("El paquete publicado no coincide con la nueva carpeta.");
        intent.PublishedCommit=state.CurrentCommitId;intent.PublishedPackage=state.CurrentPackageId;intent.Stage="Published";intent.Error=null;await SaveAsync(intent,ct);
    }

    private async Task LinkNewAsync(Intent intent,CancellationToken ct)
    {
        await RequirePublishedAsync(intent,ct);
        await EnsureGameStoppedAsync(intent.GameId,ct);
        if(await HashSafeAsync(intent.NewPath,ct)!=intent.NewHash)throw new IOException("La carpeta nueva cambió desde el snapshot; no se sustituirá.");
        var profile=intent.NewProfileId is Guid id?(await profiles.GetByGameAsync(intent.GameId,ct)).FirstOrDefault(value=>value.Id==id):null;
        if(profile is null)
        {
            profile=await profiles.FindEquivalentAsync(intent.GameId,paths.CurrentDeviceId,intent.NewPath,ct);
            if(profile is null)
            {
                var association=await library.AssociateSavePathAsync(intent.GameId,intent.NewPath,true,ct);
                if(association.Status!=SaveProfileAssociationStatus.Associated||association.Profile is null)throw new IOException(association.Message);
                profile=association.Profile;
            }
            intent.NewProfileId=profile.Id;await SaveAsync(intent,ct);
        }
        var cache=saveSync.GetControlledCachePath(intent.GameId,profile.Id);
        await junctions.RecoverIncompleteAsync(ct);
        var inspected=await junctions.InspectAsync(intent.NewPath,cache,ct);
        if(!inspected.Success)
        {
            if((File.GetAttributes(intent.NewPath)&FileAttributes.ReparsePoint)!=0)throw new IOException("La nueva ruta contiene un enlace inesperado.");
            var game=await games.GetAsync(intent.GameId,ct);
            var result=await junctions.PrepareAsync(new(intent.GameId,profile.Id,paths.CurrentDeviceId,intent.NewPath,cache,true,game?.MainProcessName),ct);
            if(!result.Success)throw new IOException(result.Message);
            intent.NewJunctionOperationId=result.OperationId;await SaveAsync(intent,ct);
        }
        else if(intent.NewJunctionOperationId is null)
        {
            var active=(await junctionOperations.GetAllAsync(ct)).SingleOrDefault(value=>value.GameId==intent.GameId&&value.SaveProfileId==profile.Id&&value.State==JunctionOperationState.Active&&Same(value.SourcePath,intent.NewPath)&&Same(value.TargetPath,cache));
            if(active is null)throw new IOException("El nuevo junction no tiene un journal administrado.");
            intent.NewJunctionOperationId=active.OperationId;await SaveAsync(intent,ct);
        }
        if(!(await junctions.VerifyAsync(intent.NewJunctionOperationId!.Value,ct)).Success||await HashSafeAsync(cache,ct)!=intent.NewHash)
            throw new IOException("El nuevo junction o su caché no coinciden con la partida publicada.");
        profile.JunctionStatus="Active";profile.JunctionTarget=cache;profile.LocalCachePath=cache;profile.ActiveJunctionOperationId=intent.NewJunctionOperationId;
        profile.JunctionBackupPath=$"{intent.NewPath}.gsh-backup-{intent.NewJunctionOperationId:N}";profile.JunctionLastVerifiedUtc=DateTimeOffset.UtcNow;profile.SnapshotStatus="Verified";
        await profiles.UpsertAsync(profile,ct);intent.Stage="NewLinked";intent.Error=null;await SaveAsync(intent,ct);
    }

    private async Task UnlinkOldAsync(Intent intent,CancellationToken ct)
    {
        await RequirePublishedAsync(intent,ct);
        await EnsureGameStoppedAsync(intent.GameId,ct);
        var newProfile=(await profiles.GetByGameAsync(intent.GameId,ct)).Single(value=>value.Id==intent.NewProfileId);
        if(!(await junctions.InspectAsync(intent.NewPath,newProfile.JunctionTarget,ct)).Success)throw new IOException("El junction nuevo ya no está verificado.");
        var old=await RequireOldAsync(intent,ct);
        var inspected=await junctions.InspectAsync(intent.OldPath,intent.OldCache,ct);
        if(inspected.Success)
        {
            if(await HashSafeAsync(intent.OldCache,ct)!=intent.OldHash)
                throw new IOException("La partida anterior cambió durante la migración; el junction original seguirá activo.");
            var result=intent.OldJunctionOperationId is Guid operation?await junctions.UnlinkKeepingProgressAsync(operation,ct)
                :await junctions.UnlinkLegacyManagedAsync(intent.GameId,old.Id,intent.OldPath,intent.OldCache,ct);
            if(!result.Success)throw new IOException(result.Message);
            if(intent.OldJunctionOperationId is null){intent.OldJunctionOperationId=result.OperationId;await SaveAsync(intent,ct);}
        }
        else if(!Directory.Exists(intent.OldPath)||(File.GetAttributes(intent.OldPath)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("El antiguo junction cambió de forma inesperada.");
        if(await HashSafeAsync(intent.OldCache,ct)!=intent.OldHash||await HashSafeAsync(intent.OldPath,ct)!=intent.OldHash)
            throw new IOException("La partida antigua no coincide con la copia verificada.");
        old.JunctionStatus="Inactive";old.ActiveJunctionOperationId=null;await profiles.UpsertAsync(old,ct);
        intent.Stage="OldUnlinked";intent.Error=null;await SaveAsync(intent,ct);
    }

    private async Task FinishAsync(Intent intent,CancellationToken ct)
    {
        await RequirePublishedAsync(intent,ct);
        await EnsureGameStoppedAsync(intent.GameId,ct);
        var currentProfiles=await profiles.GetByGameAsync(intent.GameId,ct);
        var next=currentProfiles.Single(value=>value.Id==intent.NewProfileId);
        if(!(await junctions.VerifyAsync(intent.NewJunctionOperationId!.Value,ct)).Success||await HashSafeAsync(next.JunctionTarget!,ct)!=intent.NewHash)
            throw new IOException("La nueva protección local no supera la verificación final.");
        var set=await repository.GetSaveSetAsync(intent.GameId,paths.CurrentDeviceId,ct)??throw new IOException("SaveSet ausente.");
        if(set.PathMigrationOperationId!=intent.OperationId||set.Id!=intent.SaveSetId||set.CurrentCommitId!=intent.PublishedCommit||set.CurrentPackageId!=intent.PublishedPackage)
            throw new IOException("Identidad o estado de publicación local incoherente.");
        set.Sources=[new SaveSource{SaveSetId=set.Id,LegacySaveProfileId=next.Id,OriginalPath=intent.NewPath,ActivePath=next.JunctionTarget!,JunctionRequired=true,Verified=true}];
        set.HasValidLocalCopy=true;set.HasLocalChanges=false;set.State=CloudEngineState.Synced;set.ManualRecoveryPending=true;
        await repository.UpsertSaveSetAsync(set,ct);
        await saveSync.DisconnectAsync(intent.OldProfileId,true,ct);
        await profiles.DeleteAsync(intent.OldProfileId,ct);
        intent.Stage="Completed";intent.Error=null;await SaveAsync(intent,ct);
        await ReleaseCompletedMarkerAsync(intent,ct);
        await CompleteAuxiliaryAsync(intent,ct);
    }

    private async Task CompleteAuxiliaryAsync(Intent intent,CancellationToken ct)
    {
        // Completed journals from older builds are revisited at startup. The immutable
        // Current is never published again by this auxiliary reconciliation.
        try
        {
            var state=await remote.ReadStateAsync(intent.GameId,ct);
            var set=await repository.GetSaveSetAsync(intent.GameId,paths.CurrentDeviceId,ct);
            var operation=(await repository.GetOperationsForGameAsync(intent.GameId,ct)).FirstOrDefault(value=>value.SessionId==intent.SessionId);
            var profile=(await profiles.GetByGameAsync(intent.GameId,ct)).SingleOrDefault(value=>value.Id==intent.NewProfileId);
            if(intent.Stage!="Completed"||state?.SaveSetId!=intent.SaveSetId||state.CurrentCommitId!=intent.PublishedCommit
               ||state.CurrentPackageId!=intent.PublishedPackage||state.PreviousCommitId!=intent.BaseCommit||state.PreviousPackageId!=intent.BasePackage
               ||set?.Id!=intent.SaveSetId||set.CurrentCommitId!=state.CurrentCommitId||set.CurrentPackageId!=state.CurrentPackageId
               ||set.PathMigrationOperationId is not null||set.Sources.Count!=1||!Same(set.Sources[0].OriginalPath,intent.NewPath))
                return;
            if(profile is not null&&!profile.LastPathConfirmedUtc.HasValue)
            {
                profile.LastPathConfirmedUtc=DateTimeOffset.UtcNow;
                await profiles.UpsertAsync(profile,ct);
            }
            if(!intent.ConfirmedPathPublished&&remoteLibrary is not null)
            {
                await remoteLibrary.SynchronizeAsync(ct);
                intent.ConfirmedPathPublished=true;
                await SaveAsync(intent,ct);
            }
            await engine.RefreshManualRecoveryAsync(intent.GameId,ct);
            var portablePath=ManualRecoveryDestination.Normalize(intent.NewPath);
            if(!(await remote.IsManualRecoveryCurrentAsync(intent.GameId,state.CurrentPackageId!,state.PreviousPackageId,portablePath,ct)))return;
            if(profile is null||profile.ActiveJunctionOperationId!=intent.NewJunctionOperationId||!Same(profile.NormalizedPath!,intent.NewPath)
               ||!Same(profile.JunctionTarget!,set.Sources[0].ActivePath)||operation?.Stage!=CloudOperationStage.Completed
               ||intent.NewJunctionOperationId is not Guid junctionId||!(await junctions.VerifyAsync(junctionId,ct)).Success)return;
            var junction=await junctionOperations.GetAsync(junctionId,ct);
            if(junction is null||junction.State!=JunctionOperationState.Active||junction.GameId!=intent.GameId
               ||junction.SaveProfileId!=profile.Id||junction.DeviceId!=paths.CurrentDeviceId
               ||!Same(junction.SourcePath,intent.NewPath)||!Same(junction.TargetPath,profile.JunctionTarget!))return;
            await junctions.CleanupRedundantBackupAsync(junctionId,ct);
        }
        catch(Exception ex)when(ex is not OperationCanceledException)
        {
            intent.Error="Conciliación auxiliar pendiente: "+ex.Message;
            await SaveAsync(intent,CancellationToken.None);
        }
    }

    private async Task<SaveProfile> RequireOldAsync(Intent intent,CancellationToken ct)=>(await profiles.GetByGameAsync(intent.GameId,ct)).SingleOrDefault(value=>value.Id==intent.OldProfileId)
        ??throw new IOException("El perfil antiguo desapareció durante la migración.");
    private async Task RequirePublishedAsync(Intent intent,CancellationToken ct)
    {
        var state=await remote.ReadStateAsync(intent.GameId,ct);
        if(state is null||state.CurrentCommitId!=intent.PublishedCommit||state.CurrentPackageId!=intent.PublishedPackage||state.SaveSetId!=intent.SaveSetId)
            throw new IOException("Current cambió después de publicar; la migración local queda pendiente de revisión.");
    }
    private async Task ReleaseCompletedMarkerAsync(Intent intent,CancellationToken ct)
    {
        var set=await repository.GetSaveSetAsync(intent.GameId,paths.CurrentDeviceId,ct)??throw new IOException("SaveSet ausente.");
        if(set.PathMigrationOperationId!=intent.OperationId)return;
        if(set.Sources.Count!=1||set.Sources[0].LegacySaveProfileId!=intent.NewProfileId||set.CurrentCommitId!=intent.PublishedCommit)
            throw new IOException("La ruta nueva no quedó persistida; se mantiene bloqueado el lanzamiento.");
        set.PathMigrationOperationId=null;await repository.UpsertSaveSetAsync(set,ct);
    }
    private async Task EnsureGameStoppedAsync(Guid gameId,CancellationToken ct)
    {
        var name=(await games.GetAsync(gameId,ct))?.MainProcessName;
        if(string.IsNullOrWhiteSpace(name))return;
        var running=Process.GetProcessesByName(Path.GetFileNameWithoutExtension(name));
        try{if(running.Length>0)throw new IOException("El juego está abierto; cierra el proceso antes de continuar la migración.");}
        finally{foreach(var process in running)process.Dispose();}
    }
    private async Task<string> EnsureSnapshotAsync(string source,string destination,CancellationToken ct)
    {
        if(Directory.Exists(destination))
        {
            var current=await HashSafeAsync(source,ct);var stored=await HashSafeAsync(destination,ct);
            if(current!=stored)throw new IOException("Una carpeta cambió desde el snapshot interrumpido.");return stored;
        }
        return (await snapshots.CreateAsync(source,destination,ct:ct)).ContentHash;
    }
    private Task<string> HashSafeAsync(string root,CancellationToken ct)
    {
        var pending=new Stack<string>();pending.Push(root);
        while(pending.Count>0)
        {
            var current=pending.Pop();var attributes=File.GetAttributes(current);
            if(attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException("Se detectó un enlace dentro de las partidas; la migración queda pendiente.");
            if(!attributes.HasFlag(FileAttributes.Directory))continue;
            foreach(var entry in Directory.EnumerateFileSystemEntries(current))pending.Push(entry);
        }
        return snapshots.CalculateContentHashAsync(root,ct);
    }
    private static bool Same(string a,string b)=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)),StringComparison.OrdinalIgnoreCase);
    private static bool Overlaps(string a,string b)=>Same(a,b)||Path.GetFullPath(a).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(b))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||Path.GetFullPath(b).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
}
