using System.Text.Json;
using Microsoft.Extensions.Logging;
using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed record OldSaveActivationPreview(Guid GameId,Guid OperationId,string OriginalRoot,
    IReadOnlyList<string> Folders,string? SelectedFolder,string? Executable,string? SavePath,bool Started);
public sealed record OldSaveActivationRequest(Guid GameId,Guid OperationId,string Folder,string Executable,
    string SavePath,bool Confirmed,bool PreserveExisting,bool DedicatedGameFolder);
public sealed record OldSaveActivationJunctionPath(string SourceRelativePath,string DestinationRelativePath);

// Coordinates the existing snapshot, publication and ConfigureThisDevice services. No remote format of its own.
public sealed class OldSaveActivationService(IGameRepository games,ICloudStateRepository repository,
    IImmutableCloudStore remote,ResilientCloudEngine engine,DurableCloudJournalStore journals,
    SavePackageCodec codec,StableSnapshotService snapshots,IConfigureThisDeviceService configure,
    IJunctionService junctions,AppPaths paths,IJunctionOperationRepository? junctionOperations=null,ILogger<OldSaveActivationService>? logger=null)
{
    private sealed class Intent
    {
        public Guid GameId{get;set;} public Guid OperationId{get;set;}=Guid.NewGuid();
        public Guid SessionId{get;set;}=Guid.NewGuid(); public Guid SaveSetId{get;set;}
        public string Stage{get;set;}="Preview"; public string BaseCommit{get;set;}="";
        public string OriginalRoot{get;set;}=""; public string? Folder{get;set;}
        public string? Executable{get;set;} public string? SavePath{get;set;}
        public string? NormalizedRoot{get;set;} public string? ContentHash{get;set;}
        public string? LocalHash{get;set;} public bool HadLocal{get;set;}
        public string? PublishedCommit{get;set;} public string? JunctionRelativePath{get;set;} public string? JunctionDestinationRelativePath{get;set;} public Guid ConfigureOperationId{get;set;} public string? ManagedSavePath{get;set;} public Guid? LegacyJunctionOperationId{get;set;} public bool LegacyJunctionMaterialized{get;set;} public string? Error{get;set;} public string? ErrorDetail{get;set;} public string? Phase{get;set;}
    }
    private string Root(Guid game)=>Path.Combine(paths.CloudGamesDirectory,game.ToString("N"),"ImportActivation");
    private FileStream Lock(Guid game)
    {
        Directory.CreateDirectory(Root(game));
        return new FileStream(Path.Combine(Root(game),"activation.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }
    private async Task<Intent?> ReadAsync(Guid game,CancellationToken ct)
    {
        var file=Path.Combine(Root(game),"activation.json");
        var value=File.Exists(file)?JsonSerializer.Deserialize<Intent>(await File.ReadAllTextAsync(file,ct)):null;
        if(value is not null&&(value.GameId!=game||value.SaveSetId!=CloudIdentity.SaveSetId(game)))throw new InvalidDataException("Identidad de conversión inconsistente.");
        return value;
    }
    private async Task SaveAsync(Intent intent,CancellationToken ct)
    {
        var file=Path.Combine(Root(intent.GameId),"activation.json");var temp=file+".tmp";
        await using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough))
        {await JsonSerializer.SerializeAsync(stream,intent,cancellationToken:ct);await stream.FlushAsync(ct);stream.Flush(true);}
        File.Move(temp,file,true);
    }
    public bool RequiresRootCorrection(Guid gameId)
    {
        try
        {
            var file=Path.Combine(Root(gameId),"activation.json");if(!File.Exists(file))return false;
            var intent=JsonSerializer.Deserialize<Intent>(File.ReadAllText(file));if(intent is not{Stage:"Completed"}||intent.GameId!=gameId||string.IsNullOrWhiteSpace(intent.OriginalRoot)||string.IsNullOrWhiteSpace(intent.SavePath))return false;
            var selected=SelectFolder(intent.OriginalRoot,intent.Folder??".");var plan=ResolveJunctionPath(selected,intent.SavePath);
            return !string.Equals(intent.JunctionRelativePath??".",plan.SourceRelativePath,StringComparison.OrdinalIgnoreCase)
                ||!string.Equals(intent.JunctionDestinationRelativePath??".",plan.DestinationRelativePath,StringComparison.OrdinalIgnoreCase);
        }
        catch{return false;}
    }
    public async Task<OldSaveActivationPreview> PreviewAsync(Guid gameId,CancellationToken ct=default)
    {
        using var gate=Lock(gameId);
        var game=await games.GetAsync(gameId,ct)??throw new InvalidOperationException("Juego no encontrado.");
        var intent=await ReadAsync(gameId,ct);
        if(intent is null)
        {
            var set=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct);
            if(!game.IsStorageOnly&&set?.LocalRoutePending!=true)throw new InvalidOperationException("Este juego no tiene una importación pendiente.");
            var state=await remote.ReadStateAsync(gameId,ct)??throw new IOException("No hay Current remoto verificable.");
            var downloaded=await DownloadAsync(gameId,state,"original",ct);
            intent=new(){GameId=gameId,SaveSetId=state.SaveSetId,BaseCommit=state.CurrentCommitId!,OriginalRoot=downloaded.Root};
            await SaveAsync(intent,ct);
        }
        EnsureTree(intent.OriginalRoot);
        var folders=new[]{"."}.Concat(Directory.EnumerateDirectories(intent.OriginalRoot,"*",SearchOption.AllDirectories)
            .Select(x=>Path.GetRelativePath(intent.OriginalRoot,x).Replace('\\','/')).Order(StringComparer.OrdinalIgnoreCase)).ToArray();
        return new(gameId,intent.OperationId,intent.OriginalRoot,folders,intent.Folder,intent.Executable,intent.SavePath,intent.Stage!="Preview");
    }
    public async Task<string> DescribeAsync(OldSaveActivationPreview preview,string folder,string destination,CancellationToken ct=default)
    {
        var selected=SelectFolder(preview.OriginalRoot,folder);EnsureTree(selected);
        var files=Directory.GetFiles(selected,"*",SearchOption.AllDirectories);
        var folders=Directory.EnumerateDirectories(selected,"*",SearchOption.TopDirectoryOnly).Select(Path.GetFileName).Where(x=>!string.IsNullOrWhiteSpace(x)).Select(x=>x+Path.DirectorySeparatorChar).Take(3).ToArray();
        var rootFiles=Directory.EnumerateFiles(selected,"*",SearchOption.TopDirectoryOnly).Count();
        await snapshots.CalculateContentHashAsync(selected,ct);
        var summary=folders.Length==0?"Archivos de la carpeta seleccionada":string.Join(Environment.NewLine,folders);
        if(rootFiles>0)summary+=$"{Environment.NewLine}{rootFiles} archivo(s) en la raíz";
        return $"{summary}{Environment.NewLine}{files.Length} archivos verificados";
    }
    public static string? ProposeFolder(OldSaveActivationPreview preview,string destination)
    {
        if(!Directory.Exists(destination))return preview.SelectedFolder??".";
        var destinationNames=Signature(destination);if(destinationNames.Count==0)return preview.SelectedFolder??".";
        var ranked=preview.Folders.Select(folder=>(Folder:folder,Score:Similarity(destinationNames,Signature(SelectFolder(preview.OriginalRoot,folder))))).OrderByDescending(x=>x.Score).ToArray();
        return ranked.Length>0&&ranked[0].Score>=0.55&&(ranked.Length==1||ranked[0].Score-ranked[1].Score>=0.15)?ranked[0].Folder:preview.SelectedFolder??".";
    }
    public static string DisplayFolder(string? folder)=>string.IsNullOrWhiteSpace(folder)||folder=="."?"Raíz de la copia importada":Path.GetFileName(folder.Replace('/',Path.DirectorySeparatorChar));
    // The link belongs to the highest exclusive game folder.  A wrapper in an imported archive
    // (e.g. MGSDelta/Saved) is selected as a whole; a common child such as Saved is never used
    // merely because it happens to exist at the destination.
    public static OldSaveActivationJunctionPath ResolveJunctionPath(string selectedRoot,string destinationRoot)
    {
        selectedRoot=Path.TrimEndingDirectorySeparator(Path.GetFullPath(selectedRoot));destinationRoot=Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationRoot));
        if(!Directory.Exists(selectedRoot))return new(".",".");
        var destinationName=Path.GetFileName(destinationRoot);
        var selectedName=Path.GetFileName(selectedRoot);
        var rootFiles=Directory.EnumerateFiles(selectedRoot,"*",SearchOption.TopDirectoryOnly).Any();
        var children=Directory.EnumerateDirectories(selectedRoot,"*",SearchOption.TopDirectoryOnly).ToArray();
        var matching=children.Where(path=>string.Equals(Path.GetFileName(path),destinationName,StringComparison.OrdinalIgnoreCase)).ToArray();
        var wrapper=string.Equals(selectedName,destinationName,StringComparison.OrdinalIgnoreCase)?null:matching.Length==1?matching[0]:!rootFiles&&children.Length==1&&IsArchiveEnvelope(children[0])?children[0]:null;
        return wrapper is not null?new(Path.GetRelativePath(selectedRoot,wrapper).Replace('\\','/'),"."):new(".",".");
    }
    private static bool IsArchiveEnvelope(string folder)
    {
        // Saved/SaveGames and similar names are valid game roots.  Strip only a neutral outer
        // container whose content exposes the actual game tree; the archive name is not trusted.
        var leaf=Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));
        if(new[]{"saved","save","saves","savegames","config","profiles","userdata"}.Contains(leaf,StringComparer.OrdinalIgnoreCase))return false;
        var entries=Directory.EnumerateFileSystemEntries(folder,"*",SearchOption.TopDirectoryOnly).Select(Path.GetFileName).Where(value=>!string.IsNullOrWhiteSpace(value)).ToArray();
        return entries.Length>1||entries.Any(value=>new[]{"saved","save","saves","savegames","config","profiles","userdata"}.Contains(value!,StringComparer.OrdinalIgnoreCase));
    }
    public static string ResolveJunctionRelativePath(string selectedRoot,string destinationRoot)=>ResolveJunctionPath(selectedRoot,destinationRoot).SourceRelativePath;
    private static HashSet<string> Signature(string root)
    {
        if(!Directory.Exists(root))return [];
        var options=new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint,ReturnSpecialDirectories=false};
        return Directory.EnumerateFileSystemEntries(root,"*",options).Select(Path.GetFileName).Where(x=>!string.IsNullOrWhiteSpace(x)).Select(x=>x!.ToLowerInvariant()).ToHashSet();
    }
    private static double Similarity(HashSet<string> left,HashSet<string> right)=>left.Count==0||right.Count==0?0:left.Intersect(right).Count()/(double)left.Union(right).Count();
    public async Task ConfigureAsync(OldSaveActivationRequest request,CancellationToken ct=default)
    {
        if(!request.Confirmed||!request.DedicatedGameFolder)throw new InvalidOperationException("Confirma la vista previa y que la carpeta pertenece exclusivamente a este juego.");
        using var gate=Lock(request.GameId);
        var intent=await ReadAsync(request.GameId,ct)??throw new InvalidOperationException("Abre primero la vista previa.");
        if(intent.OperationId!=request.OperationId)throw new InvalidOperationException("La vista previa ya no corresponde a esta operación.");
        try
        {
            intent.Phase="ValidatingPaths";await SaveAsync(intent,ct);
            var destination=Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.SavePath));
            if(IsWithin(paths.Root,destination)||IsWithin(destination,paths.Root))throw new InvalidDataException("No se puede usar una carpeta interna o contenedora de SYNCORE.");
            var selected=SelectFolder(intent.OriginalRoot,request.Folder);
            var plan=ResolveJunctionPath(selected,destination);var relative=plan.SourceRelativePath;
            var routeChanged=!string.Equals(intent.JunctionRelativePath??".",relative,StringComparison.OrdinalIgnoreCase)
                ||!string.Equals(intent.JunctionDestinationRelativePath??".",plan.DestinationRelativePath,StringComparison.OrdinalIgnoreCase);
            if(intent.Stage is "Published" or "Completed" && routeChanged)
            {
                var current=await remote.ReadStateAsync(request.GameId,ct);
                if(current?.CurrentCommitId is not string currentCommit||currentCommit!=intent.PublishedCommit)throw new IOException("Current cambió durante la reanudación; no se modificará la partida local.");
                intent.BaseCommit=currentCommit;intent.SessionId=Guid.NewGuid();intent.ConfigureOperationId=Guid.NewGuid();intent.JunctionRelativePath=relative;intent.JunctionDestinationRelativePath=plan.DestinationRelativePath;
                intent.NormalizedRoot=null;intent.ContentHash=null;intent.LocalHash=null;intent.HadLocal=false;intent.PublishedCommit=null;intent.ManagedSavePath=null;intent.LegacyJunctionOperationId=null;intent.LegacyJunctionMaterialized=false;intent.Stage="Preview";await SaveAsync(intent,ct);
            }
            if(intent.Stage=="Preview"){intent.JunctionRelativePath=relative;intent.JunctionDestinationRelativePath=plan.DestinationRelativePath;}
            var source=SelectFolder(selected,intent.JunctionRelativePath??".");var junctionDestination=SelectFolder(destination,intent.JunctionDestinationRelativePath??".");
            if(intent.Stage!="Preview"&&(intent.Folder!=request.Folder||!string.Equals(intent.SavePath,destination,StringComparison.OrdinalIgnoreCase)
                ||!string.Equals(intent.Executable,request.Executable,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("Reanuda con las rutas confirmadas. No se cambiará una conversión iniciada.");
            if(intent.Stage=="Completed")return;
            var inspection=await configure.InspectAsync(request.GameId,request.Executable,junctionDestination,ct);
            if(inspection.InstallationCandidates.Count!=1)throw new InvalidDataException("Selecciona y verifica el ejecutable del juego.");
            if(inspection.Save.State is not (LocalSaveInspectionState.RealSave or LocalSaveInspectionState.InitialConfigurationOnly or LocalSaveInspectionState.Empty or LocalSaveInspectionState.Missing or LocalSaveInspectionState.ManagedJunction))
                throw new InvalidDataException(inspection.Save.Message);
            if(intent.Stage=="Preview")
            {
                intent.Phase="PreparingLocalSnapshot";await SaveAsync(intent,ct);
                var current=await remote.ReadStateAsync(request.GameId,ct);
                if(current?.CurrentCommitId!=intent.BaseCommit)throw new IOException("Drive cambió desde la vista previa. No se modificó ninguna partida.");
                intent.Folder=request.Folder;intent.Executable=request.Executable;intent.SavePath=destination;intent.ConfigureOperationId=intent.ConfigureOperationId==Guid.Empty?intent.OperationId:intent.ConfigureOperationId;
                // An empty placeholder (such as MGSDelta\Saved created by the game) has no
                // progress to preserve and must not be treated as a competing local copy.
                var legacy=await FindManagedJunctionAsync(request.GameId,junctionDestination,ct);
                if(inspection.Save.State==LocalSaveInspectionState.ManagedJunction&&legacy is null)throw new InvalidDataException("La ruta ya está gestionada por otra operación; no se sustituirá.");
                if(legacy is not null){intent.LegacyJunctionOperationId=legacy.OperationId;intent.HadLocal=false;intent.LocalHash=null;}
                var localExists=Directory.Exists(junctionDestination);if(legacy is null)intent.HadLocal=localExists&&Directory.EnumerateFileSystemEntries(junctionDestination).Any();
                intent.LocalHash=localExists?await snapshots.CalculateContentHashAsync(junctionDestination,ct):null;
                if(intent.HadLocal)
                {
                    EnsureTree(junctionDestination);
                    if(!request.PreserveExisting)throw new InvalidOperationException("Confirma conservar las partidas locales antes de usar la copia importada.");
                    var preserved=Path.Combine(Root(request.GameId),"LocalBefore-"+Guid.NewGuid().ToString("N"));
                    var saved=await snapshots.CreateAsync(junctionDestination,preserved,ct:ct);
                    if(saved.ContentHash!=intent.LocalHash)throw new IOException("La partida local cambió; vuelve a comprobarla.");
                }
                EnsureTree(source);
                if(!Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories).Any())throw new InvalidDataException("La carpeta elegida no contiene archivos de partida.");
                var normalized=await snapshots.CreateAsync(source,Path.Combine(Root(request.GameId),"Normalized-"+Guid.NewGuid().ToString("N")),ct:ct);
                intent.NormalizedRoot=normalized.Path;intent.ContentHash=normalized.ContentHash;intent.Stage="Prepared";
                await SaveAsync(intent,ct);
            }
            if(intent.Stage=="Prepared")
            {
                intent.Phase="ValidatingRemoteCurrent";await SaveAsync(intent,ct);
                var state=await remote.ReadStateAsync(request.GameId,ct);
                if(state?.CurrentCommitId!=intent.BaseCommit)throw new IOException("Current cambió; ambas partidas se conservarán sin sobrescribir.");
                var set=await repository.GetSaveSetAsync(request.GameId,paths.CurrentDeviceId,ct)
                    ??new GameSaveSet{Id=intent.SaveSetId,GameId=request.GameId,DeviceId=paths.CurrentDeviceId};
                if(set.ActiveSessionId is not null||set.State==CloudEngineState.Conflict||(await repository.GetOpenConflictsAsync(request.GameId,ct)).Count>0)
                    throw new IOException("Hay una sesión o conflicto pendiente; no se puede convertir todavía.");
                intent.Stage="Publishing";await SaveAsync(intent,ct);
            }
            if(intent.Stage=="Publishing")
            {
                intent.Phase="PublishingNormalizedCurrent";await SaveAsync(intent,ct);
                if(await snapshots.CalculateContentHashAsync(intent.NormalizedRoot!,ct)!=intent.ContentHash)throw new InvalidDataException("El staging cambió; se conservó la copia original.");
                var session=await repository.GetSessionAsync(intent.SessionId,ct);
                if(session is null)
                {
                    var state=await remote.ReadStateAsync(request.GameId,ct);
                    if(state?.CurrentCommitId!=intent.BaseCommit)throw new IOException("Current cambió antes de publicar.");
                    var set=await repository.GetSaveSetAsync(request.GameId,paths.CurrentDeviceId,ct)
                        ??new GameSaveSet{Id=intent.SaveSetId,GameId=request.GameId,DeviceId=paths.CurrentDeviceId};
                    set.LocalRoutePending=true;set.ResilientActivationVerified=false;set.HasValidLocalCopy=true;set.HasLocalChanges=true;
                    set.BaseCommitId=set.LocalHeadCommitId=intent.BaseCommit;set.State=CloudEngineState.Playing;set.ActiveSessionId=intent.SessionId;
                    set.Sources=[new SaveSource{SaveSetId=set.Id,ActivePath=intent.NormalizedRoot!,OriginalPath="",Verified=true,JunctionRequired=false}];
                    // Source is durable before a recoverable session can be observed.
                    await repository.UpsertSaveSetAsync(set,ct);
                    session=new(){SessionId=intent.SessionId,GameId=request.GameId,SaveSetId=set.Id,DeviceId=paths.CurrentDeviceId,BaseCommitId=intent.BaseCommit,State=CloudEngineState.Playing,LaunchOrigin="ImportedSaveActivation"};
                    await journals.WriteSessionAsync(session,ct);await repository.UpsertSessionAsync(session,ct);
                    await engine.CompleteSessionAsync(request.GameId,intent.SessionId,ct);
                }
                else await engine.RecoverAsync(ct);
                var published=await remote.ReadStateAsync(request.GameId,ct)??throw new IOException("Publicación pendiente de conexión.");
                var operations=await repository.GetOperationsForGameAsync(request.GameId,ct);
                if(!operations.Any(x=>x.SessionId==intent.SessionId&&x.CommitId==published.CurrentCommitId))throw new IOException("La normalización sigue pendiente o Current cambió. Reintenta sin cambiar las rutas.");
                var readback=await DownloadAsync(request.GameId,published,"normalized-readback",ct);
                if(StableSnapshotService.CalculateManifestContentHash(readback.Validation.Manifest)!=intent.ContentHash||readback.Validation.Manifest.ParentCommitId!=intent.BaseCommit)
                    throw new InvalidDataException("La estructura normalizada no coincide con el staging.");
                intent.PublishedCommit=published.CurrentCommitId;intent.Stage="Published";await SaveAsync(intent,ct);
            }
            if(intent.Stage=="Published")
            {
                intent.Phase="ReconstructingLocalAndJunction";await SaveAsync(intent,ct);
                var current=await remote.ReadStateAsync(request.GameId,ct);
                if(current?.CurrentCommitId!=intent.PublishedCommit)throw new IOException("Current cambió durante la configuración; no se activará una copia antigua.");
                if(intent.LegacyJunctionOperationId is Guid legacyOperation&&!intent.LegacyJunctionMaterialized)
                {
                    if(junctionOperations is null)throw new IOException("No se puede migrar el enlace anterior sin su journal verificado.");
                    var legacy=await junctionOperations.GetAsync(legacyOperation,ct);
                    if(legacy is null||legacy.GameId!=request.GameId||legacy.State!=JunctionOperationState.Active)throw new IOException("El enlace anterior no tiene un estado activo verificable.");
                    var materialized=await junctions.UnlinkKeepingProgressAsync(legacyOperation,ct);
                    if(!materialized.Success||!Directory.Exists(junctionDestination)||(File.GetAttributes(junctionDestination)&FileAttributes.ReparsePoint)!=0)
                        throw new IOException("No se pudo materializar de forma segura el enlace anterior.");
                    var retired=await junctionOperations.GetAsync(legacyOperation,ct);
                    if(retired?.State!=JunctionOperationState.Completed)throw new IOException("El journal del enlace anterior no confirmó la migración.");
                    await PreserveLegacyBackupOutsideGameRootAsync(retired,junctionDestination,ct);
                    intent.LegacyJunctionMaterialized=true;
                    intent.ManagedSavePath=MigrationManagedPath(request.GameId,intent.OperationId);
                    await SaveAsync(intent,ct);
                }
                var managedPath=intent.ManagedSavePath??ManagedPath(request.GameId);
                var linked=await junctions.InspectAsync(junctionDestination,managedPath,ct);
                if(!linked.Success)
                {
                    // After ConfigureThisDevice has started, its own recovery journal owns displaced paths.
                    var recovery=new RemoteRecoveryJournal(paths);
                    if(await recovery.GetAsync(intent.OperationId,ct) is null)
                    {
                        var currentLocalHash=Directory.Exists(junctionDestination)?await snapshots.CalculateContentHashAsync(junctionDestination,ct):null;
                        var unexpectedLocal= intent.LocalHash is null ? Directory.Exists(junctionDestination)&&Directory.EnumerateFileSystemEntries(junctionDestination).Any() : currentLocalHash!=intent.LocalHash;
                        if(unexpectedLocal)
                            throw new IOException("La partida local cambió tras confirmarla; se ha preservado sin sustituirla.");
                    }
                }
                await junctions.RecoverIncompleteAsync(ct);
                var result=await configure.ConfigureAsync(new(intent.ConfigureOperationId,request.GameId,intent.Executable!,junctionDestination,RemoteSaveChoice.Cloud,true,intent.PublishedCommit,intent.ManagedSavePath),ct);
                if(!result.Success)throw new IOException(result.Message);
                var verified=await junctions.InspectAsync(junctionDestination,managedPath,ct);
                var set=await repository.GetSaveSetAsync(request.GameId,paths.CurrentDeviceId,ct)??throw new IOException("Configuración local ausente.");
                if(!verified.Success||!verified.JunctionVerified||await snapshots.CalculateContentHashAsync(managedPath,ct)!=intent.ContentHash)
                    throw new IOException("La copia local o el junction no superaron la verificación.");
                var final=await remote.ReadStateAsync(request.GameId,ct);
                if(final?.CurrentCommitId!=intent.PublishedCommit||set.CurrentCommitId!=intent.PublishedCommit)throw new IOException("Current cambió; la configuración sigue pendiente.");
                var game=await games.GetAsync(request.GameId,ct)??throw new IOException("Ficha ausente.");
                game.IsStorageOnly=false;await games.UpsertAsync(game,ct);
                set.LocalRoutePending=false;set.ManualRecoveryPending=true;set.ManualRecoveryMessage="Recuperación manual pendiente de completar en segundo plano.";await repository.UpsertSaveSetAsync(set,ct);
                intent.Stage="Completed";intent.Phase="Completed";intent.Error=null;intent.ErrorDetail=null;await SaveAsync(intent,ct);
                _=Task.Run(()=>engine.RefreshManualRecoveryAsync(request.GameId));
                // The original folder is no longer needed once the activation and its journal
                // are complete. The junction service removes it only after a fresh hash check;
                // a distinct backup remains available for recovery.
                try{if(junctionOperations is not null)
                {
                    var active=(await junctionOperations.GetAllAsync(ct)).SingleOrDefault(value=>value.GameId==request.GameId&&value.DeviceId==paths.CurrentDeviceId&&value.State==JunctionOperationState.Active
                        &&string.Equals(Path.TrimEndingDirectorySeparator(value.SourcePath),Path.TrimEndingDirectorySeparator(junctionDestination),StringComparison.OrdinalIgnoreCase)
                        &&string.Equals(Path.TrimEndingDirectorySeparator(value.TargetPath),Path.TrimEndingDirectorySeparator(managedPath),StringComparison.OrdinalIgnoreCase));
                    if(active is not null)
                    {
                        var cleanup=await junctions.CleanupRedundantBackupAsync(active.OperationId,ct);
                        if(!cleanup.Success)logger?.LogWarning("La limpieza del backup técnico queda pendiente. GameId={GameId}; Reason={Reason}",request.GameId,cleanup.Message);
                    }
                }}catch(Exception ex)when(!ct.IsCancellationRequested){logger?.LogWarning(ex,"La limpieza del backup técnico queda pendiente para la recuperación de inicio. GameId={GameId}",request.GameId);}
            }
        }
        catch(Exception ex){intent.Error=ex.Message;intent.ErrorDetail=ex.ToString();await SaveAsync(intent,CancellationToken.None);throw;}
    }
    private string ManagedPath(Guid game)=>Path.Combine(paths.CloudGamesDirectory,game.ToString("N"),"Devices",paths.CurrentDeviceId.ToString("N"),"ActiveSave");
    private string MigrationManagedPath(Guid game,Guid operation)=>Path.Combine(paths.CloudGamesDirectory,game.ToString("N"),"Devices",paths.CurrentDeviceId.ToString("N"),"ActiveSave-root-"+operation.ToString("N"));
    private async Task<JunctionOperation?> FindManagedJunctionAsync(Guid game,string root,CancellationToken ct)
    {
        if(junctionOperations is null||!Directory.Exists(root))return null;
        var expected=ManagedPath(game);var operations=await junctionOperations.GetAllAsync(ct);
        var exact=await junctions.InspectAsync(root,expected,ct);
        if(exact.Success)
        {
            var operation=operations.SingleOrDefault(value=>value.GameId==game&&value.State==JunctionOperationState.Active
                &&string.Equals(Path.TrimEndingDirectorySeparator(value.SourcePath),Path.TrimEndingDirectorySeparator(root),StringComparison.OrdinalIgnoreCase)
                &&string.Equals(Path.TrimEndingDirectorySeparator(value.TargetPath),Path.TrimEndingDirectorySeparator(expected),StringComparison.OrdinalIgnoreCase));
            if(operation is null)throw new IOException("El enlace raíz no tiene un journal activo verificable.");
            return operation;
        }
        if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)return null;
        foreach(var child in Directory.EnumerateDirectories(root,"*",SearchOption.TopDirectoryOnly))
        {
            var inspected=await junctions.InspectAsync(child,expected,ct);
            if(!inspected.Success)continue;
            var operation=operations.SingleOrDefault(value=>value.GameId==game&&value.State==JunctionOperationState.Active
                &&string.Equals(Path.TrimEndingDirectorySeparator(value.SourcePath),Path.TrimEndingDirectorySeparator(child),StringComparison.OrdinalIgnoreCase)
                &&string.Equals(Path.TrimEndingDirectorySeparator(value.TargetPath),Path.TrimEndingDirectorySeparator(expected),StringComparison.OrdinalIgnoreCase));
            if(operation is null)throw new IOException("El enlace hijo no tiene un journal activo verificable.");
            return operation;
        }
        return null;
    }
    private async Task PreserveLegacyBackupOutsideGameRootAsync(JunctionOperation operation,string gameRoot,CancellationToken ct)
    {
        if(junctionOperations is null||string.IsNullOrWhiteSpace(operation.BackupPath)||!Directory.Exists(operation.BackupPath)||!IsWithin(gameRoot,operation.BackupPath))return;
        var preserved=Path.Combine(Root(operation.GameId),"LegacyJunctionBackups",operation.OperationId.ToString("N"));
        if(Directory.Exists(preserved))
        {
            var existing=await snapshots.CalculateContentHashAsync(preserved,ct);var backup=await snapshots.CalculateContentHashAsync(operation.BackupPath,ct);
            if(!string.Equals(existing,backup,StringComparison.OrdinalIgnoreCase))throw new IOException("Existe un backup técnico de migración distinto; se conservaron ambas copias.");
            Directory.Delete(operation.BackupPath,true);
        }
        else Directory.Move(operation.BackupPath,preserved);
        operation.BackupPath=preserved;await junctionOperations.UpsertAsync(operation,ct);
    }
    private async Task<(string Root,SavePackageValidation Validation)> DownloadAsync(Guid game,RemoteCloudState state,string label,CancellationToken ct)
    {
        if(state.GameId!=game||state.SaveSetId!=CloudIdentity.SaveSetId(game)||state.CurrentPackageId is null||state.CurrentCommitId is null)throw new InvalidDataException("Current no tiene identidad válida.");
        var folder=Path.Combine(Root(game),label+"-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
        var file=Path.Combine(folder,"package.gshpack");
        await using(var input=await remote.OpenPackageAsync(game,state.CurrentPackageId,ct))
        await using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,FileOptions.WriteThrough))
        {await input.CopyToAsync(output,ct);await output.FlushAsync(ct);output.Flush(true);}
        var validation=await codec.ValidateAsync(file,game,state.SaveSetId,ct);
        var commit=(await remote.ListCommitsAsync(game,ct)).SingleOrDefault(x=>x.CommitId==state.CurrentCommitId);
        if(commit is null||commit.GameId!=game||commit.SaveSetId!=state.SaveSetId||commit.PackageHash!=validation.PackageHash||commit.ManifestHash!=validation.Manifest.ManifestHash
            ||validation.Manifest.CommitId!=state.CurrentCommitId||validation.Manifest.PackageId!=state.CurrentPackageId||commit.PackageId!=state.CurrentPackageId)
            throw new InvalidDataException("Current, commit y paquete no coinciden.");
        var extracted=Path.Combine(folder,"files");await codec.ExtractVerifiedAsync(file,extracted,game,state.SaveSetId,ct);
        return(extracted,validation);
    }
    public static string SelectFolder(string root,string relative)
    {
        if(relative==".")return root;
        SavePackageCodec.ValidateRelativePath(relative);
        var selected=Path.GetFullPath(Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar)));
        if(!IsWithin(root,selected)||!Directory.Exists(selected))throw new InvalidDataException("Selecciona una carpeta dentro de la copia verificada.");
        return selected;
    }
    private static bool IsWithin(string root,string path)=>Path.GetFullPath(path).Equals(Path.GetFullPath(root),StringComparison.OrdinalIgnoreCase)
        ||Path.GetFullPath(path).StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root))+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    private static void EnsureTree(string root)
    {
        if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("No se aceptan enlaces en la copia importada.");
        foreach(var entry in Directory.EnumerateFileSystemEntries(root))
        {if((File.GetAttributes(entry)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("No se aceptan enlaces en la copia importada.");if(Directory.Exists(entry))EnsureTree(entry);}
    }
}
