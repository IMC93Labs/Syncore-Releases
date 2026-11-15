using System.IO.Compression;
using System.Text.Json;
using SharpCompress.Archives.Rar;
using SharpCompress.Readers;
using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed record OldSaveCandidate(string Name,string SourcePath,string? ZipPrefix,IReadOnlyList<Game> Matches);
public sealed record OldSaveImportResult(Guid GameId,Guid SaveSetId,string Status,string Message,string? Name=null);
public enum OldSaveFolderMode { Auto,SingleGame,GameRoot }
public enum OldSaveImportStage { Pending,Preparing,Uploading,Verifying,Protected,Error }
public sealed record OldSaveImportProgress(OldSaveImportStage Stage,string Message);
public sealed record OldSaveImportChoice(OldSaveCandidate Candidate,string ConfirmedName,Guid? GameId,bool Include=true);
internal sealed record ArchiveImportEntry(string Key,bool IsDirectory,bool IsEncrypted,long Size,bool IsLink=false);

public static class OldSaveImportBatchValidation
{
    public static IReadOnlyList<OldSaveImportChoice> Confirm(IReadOnlyList<OldSaveImportChoice> choices,IReadOnlyList<Game> existing)
    {
        var selected=choices.Where(x=>x.Include).ToArray();
        if(selected.Length==0)throw new InvalidOperationException("Selecciona al menos un juego.");
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ids=new HashSet<Guid>();
        foreach(var choice in selected)
        {
            var name=choice.ConfirmedName.Trim();
            if(string.IsNullOrWhiteSpace(name))throw new InvalidOperationException("Todos los juegos seleccionados necesitan un nombre.");
            if(choice.GameId is Guid id)
            {
                if(!existing.Any(x=>x.Id==id&&!x.IsRemovedFromLibrary))throw new InvalidOperationException("La asociación seleccionada ya no existe.");
                if(!ids.Add(id))throw new InvalidOperationException("Dos carpetas no pueden asociarse a la misma ficha en una importación.");
            }
            else
            {
                if(existing.Any(x=>!x.IsRemovedFromLibrary&&x.Name.Equals(name,StringComparison.OrdinalIgnoreCase))||!names.Add(name))
                    throw new InvalidOperationException($"'{name}' ya existe. Asócialo a su ficha o cambia el nombre para evitar duplicados.");
            }
        }
        return selected;
    }
}

/// <summary>Imports into an isolated managed copy. It never binds or writes a game's live save path.</summary>
public sealed class OldSaveImportService(IGameRepository games,ICloudStateRepository repository,
    IImmutableCloudStore remote,ResilientCloudEngine engine,AppPaths paths)
{
    public const string ProtectedRoutePending="Partidas protegidas · Ruta local pendiente";
    public const string LocalPending="Copia local segura · Subida pendiente";
    public const string RemoteConflict="Conflicto remoto · Se necesita una decisión";
    public const string PreparingCopy="Preparando copia local · Reintento disponible";

    public async Task<IReadOnlyList<OldSaveCandidate>> PreviewAsync(string source,CancellationToken ct=default,OldSaveFolderMode folderMode=OldSaveFolderMode.Auto)
    {
        var full=Path.GetFullPath(source);
        var known=await games.GetAllAsync(ct);
        var candidates=new List<(string Name,string? Prefix)>();
        if(File.Exists(full)&&Path.GetExtension(full).Equals(".zip",StringComparison.OrdinalIgnoreCase))
        {
            RejectReparse(full);
            using var zip=ZipFile.OpenRead(full);
            var entries=ValidateZip(zip);
            var roots=entries.Select(e=>e.FullName.TrimEnd('/').Split('/')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var hasRootFiles=entries.Any(e=>!e.FullName.TrimEnd('/').Contains('/'));
            if(roots.Length>0&&!hasRootFiles)candidates.AddRange(roots.Select(root=>(root,(string?)(root+"/"))));
            else candidates.Add((Path.GetFileNameWithoutExtension(full),null));
        }
        else if(File.Exists(full)&&Path.GetExtension(full).Equals(".rar",StringComparison.OrdinalIgnoreCase))
        {
            RejectReparse(full);using var rar=RarArchive.OpenArchive(full,new ReaderOptions());var entries=ValidateRar(rar);
            var roots=entries.Select(x=>NormalizeArchiveKey(x.Key!).TrimEnd('/').Split('/')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();var rootFiles=entries.Any(x=>!NormalizeArchiveKey(x.Key!).TrimEnd('/').Contains('/'));
            if(roots.Length>0&&!rootFiles)candidates.AddRange(roots.Select(x=>(x,(string?)(x+"/"))));else candidates.Add((Path.GetFileNameWithoutExtension(full),null));
        }
        else if(Directory.Exists(full))
        {
            RejectReparse(full);
            var children=Directory.GetDirectories(full).OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray();
            var hasRootFiles=Directory.EnumerateFiles(full).Any();
            if(folderMode==OldSaveFolderMode.GameRoot&&hasRootFiles)
                throw new InvalidDataException("La carpeta raíz contiene archivos sueltos; selecciona una carpeta individual o separa las subcarpetas de juegos.");
            if((folderMode==OldSaveFolderMode.GameRoot&&children.Length>0)
                ||(folderMode==OldSaveFolderMode.Auto&&children.Length>1&&!hasRootFiles))
                candidates.AddRange(children.Select(child=>(Path.GetFileName(child),(string?)null)));
            else candidates.Add((Path.GetFileName(Path.TrimEndingDirectorySeparator(full)),null));
        }
        else throw new FileNotFoundException("Selecciona un ZIP, RAR o una carpeta existente.",full);
        if(candidates.Count==0)throw new InvalidDataException("No hay partidas que importar.");
        return candidates.Select(c=>new OldSaveCandidate(c.Name,c.Prefix is null&&Directory.Exists(full)
                    &&(folderMode==OldSaveFolderMode.GameRoot||(folderMode==OldSaveFolderMode.Auto&&candidates.Count>1))
                    ?Path.Combine(full,c.Name):full,c.Prefix,
                known.Where(g=>!g.IsRemovedFromLibrary&&g.Name.Equals(c.Name,StringComparison.OrdinalIgnoreCase)).ToArray())).ToArray();
    }

    public async Task<OldSaveImportResult> ImportAsync(OldSaveCandidate candidate,Guid? selectedGameId=null,
        bool createSeparateGame=false,CancellationToken ct=default,IProgress<OldSaveImportProgress>? progress=null)
    {
        progress?.Report(new(OldSaveImportStage.Preparing,"Preparando copia local"));
        if(candidate.Matches.Count>1&&!selectedGameId.HasValue&&!createSeparateGame)
            throw new InvalidOperationException("Asociación ambigua: elige manualmente el juego.");
        var game=selectedGameId.HasValue
            ?await games.GetAsync(selectedGameId.Value,ct)??throw new KeyNotFoundException("Juego no encontrado.")
            :!createSeparateGame&&candidate.Matches.Count==1?candidate.Matches[0]
            :new Game{Name=candidate.Name,SortName=candidate.Name,IsStorageOnly=true};
        var saveSetId=CloudIdentity.SaveSetId(game.Id);
        var existing=await repository.GetSaveSetAsync(game.Id,paths.CurrentDeviceId,ct);
        if(existing is not null)
        {
            if(!existing.LocalRoutePending)throw new InvalidOperationException("El juego ya tiene partidas configuradas; no se alterarán.");
            var intent=await ReadIntentAsync(game.Id,ct);
            if(intent is not null&&!SameSource(candidate,intent))
                throw new InvalidOperationException("Esta ficha ya tiene otra importación. No se sustituirá ni mezclará su copia protegida.");
            return await RetryAsync(game.Id,ct);
        }
        var vault=Path.Combine(paths.CloudGamesDirectory,game.Id.ToString("N"),"LegacyImport");
        var input=Path.GetFullPath(candidate.SourcePath);
        if(!input.Equals(vault,StringComparison.OrdinalIgnoreCase)
            &&input.StartsWith(paths.Root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("No se puede importar una carpeta interna de SYNCORE.");
        if(Directory.Exists(input)&&vault.StartsWith(Path.TrimEndingDirectorySeparator(input)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("El destino gestionado está dentro de la carpeta de origen.");
        var priorIntent=await ReadIntentAsync(game.Id,ct);
        if(priorIntent is not null&&!SameSource(candidate,priorIntent))
            throw new InvalidOperationException("Ya existe una copia importada para esta ficha; no se sustituirá.");
        if(priorIntent is null&&Directory.Exists(vault))
            throw new InvalidOperationException("Existe una copia gestionada sin intención durable; requiere revisión antes de importarla.");
        var intentRecord=priorIntent is null
            ?new ImportIntent(game.Id,saveSetId,game.Name,vault,PreparingCopy,Path.GetFullPath(candidate.SourcePath),candidate.ZipPrefix)
            :priorIntent with{Status=PreparingCopy};
        if(selectedGameId is null&&(!candidate.Matches.Any()||createSeparateGame))await games.UpsertAsync(game,ct);
        await WriteIntentAsync(intentRecord,ct);
        await StageAsync(candidate,vault,ct);
        intentRecord=intentRecord with{Status=LocalPending};
        await WriteIntentAsync(intentRecord,ct);
        // A pre-existing Current is never replaced by an imported, unrelated generation.
        try
        {
            if((await remote.ReadStateAsync(game.Id,ct))?.CurrentCommitId is not null)
            {
                await WriteIntentAsync(intentRecord with{Status=RemoteConflict},ct);
                return new(game.Id,saveSetId,RemoteConflict,"Drive ya contiene partidas para este juego. La copia importada se conserva localmente; crea una ficha separada o resuelve el conflicto manualmente.");
            }
        }
        catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException or IOException or GoogleDriveApiException)
        {
            // The pipeline will publish only after its own CAS/ancestry checks on reconnect.
        }
        var set=new GameSaveSet{Id=saveSetId,GameId=game.Id,DeviceId=paths.CurrentDeviceId,
            State=CloudEngineState.LocalReady,HasValidLocalCopy=true,HasLocalChanges=true,LocalRoutePending=true,
            Sources=[new SaveSource{SaveSetId=saveSetId,OriginalPath="",ActivePath=vault,JunctionRequired=false,Verified=true,LogicalName="Partidas importadas"}]};
        await repository.UpsertSaveSetAsync(set,ct);
        progress?.Report(new(OldSaveImportStage.Uploading,"Subiendo con el pipeline seguro"));
        var result=await engine.ProtectInitialAsync(game.Id,ct);
        progress?.Report(new(OldSaveImportStage.Verifying,"Verificando Current remoto"));
        var inspected=await InspectAsync(game.Id,result,ct);
        await WriteIntentAsync(intentRecord with{Status=inspected.Status},ct);
        progress?.Report(new(inspected.Status==ProtectedRoutePending?OldSaveImportStage.Protected:inspected.Status==LocalPending?OldSaveImportStage.Pending:OldSaveImportStage.Error,inspected.Message));
        return inspected;
    }

    public async Task<OldSaveImportResult> RetryAsync(Guid gameId,CancellationToken ct=default)
    {
        var set=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct)
            ;
        if(set is null)
        {
            var intent=await ReadIntentAsync(gameId,ct)??throw new KeyNotFoundException("Importación no encontrada.");
            try
            {
                if((await remote.ReadStateAsync(gameId,ct))?.CurrentCommitId is not null)
                    return new(gameId,intent.SaveSetId,RemoteConflict,"La copia local permanece intacta; Current remoto no se sobrescribirá.",intent.Name);
            }
            catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException or IOException or GoogleDriveApiException)
            {
                return new(gameId,intent.SaveSetId,Directory.Exists(intent.Vault)?LocalPending:PreparingCopy,
                    Directory.Exists(intent.Vault)?"Sin conexión; la copia importada permanece intacta.":"La copia todavía no se completó; reintenta desde el origen.",intent.Name);
            }
            var source=Directory.Exists(intent.Vault)?intent.Vault:intent.SourcePath;
            return await ImportAsync(new(intent.Name,source,source==intent.Vault?null:intent.ZipPrefix,[]),gameId,ct:ct);
        }
        if(!set.LocalRoutePending)throw new InvalidOperationException("No es una importación pendiente.");
        CloudEngineResult? last=null;
        foreach(var result in await engine.RecoverAsync(ct))last=result;
        set=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct)??set;
        if(set.CurrentCommitId is null&&set.ActiveSessionId is null
            &&!(await repository.GetOperationsForGameAsync(gameId,ct)).Any())
            last=await engine.ProtectInitialAsync(gameId,ct);
        var inspected=await InspectAsync(gameId,last,ct);
        var existingIntent=await ReadIntentAsync(gameId,ct);
        if(existingIntent is not null)await WriteIntentAsync(existingIntent with{Status=inspected.Status},ct);
        return inspected;
    }

    public async Task<IReadOnlyList<OldSaveImportResult>> ListLocalAsync(CancellationToken ct=default)
    {
        var result=new List<OldSaveImportResult>();var deleted=(await games.GetAllAsync(ct)).Where(value=>value.RemoteContentDeletedUtc is not null).Select(value=>value.Id).ToHashSet();
        if(!Directory.Exists(paths.CloudGamesDirectory))return result;
        foreach(var directory in Directory.EnumerateDirectories(paths.CloudGamesDirectory))
        {
            ct.ThrowIfCancellationRequested();
            if(!Guid.TryParseExact(Path.GetFileName(directory),"N",out var gameId))continue;
            if(deleted.Contains(gameId))continue;
            var intent=await ReadIntentAsync(gameId,ct);
            if(intent is not null)result.Add(new(gameId,intent.SaveSetId,intent.Status,
                "Importación local registrada; puedes reintentar desde Biblioteca.",intent.Name));
        }
        return result;
    }

    public async Task<IReadOnlyList<OldSaveImportResult>> ListAsync(CancellationToken ct=default)
    {
        var result=new List<OldSaveImportResult>();var deleted=(await games.GetAllAsync(ct)).Where(value=>value.RemoteContentDeletedUtc is not null).Select(value=>value.Id).ToHashSet();
        foreach(var set in (await repository.GetSaveSetsAsync(ct)).Where(x=>x.DeviceId==paths.CurrentDeviceId&&x.LocalRoutePending))
            if(!deleted.Contains(set.GameId))result.Add(await InspectAsync(set.GameId,null,ct));
        foreach(var directory in Directory.Exists(paths.CloudGamesDirectory)
            ?Directory.EnumerateDirectories(paths.CloudGamesDirectory):[])
        {
            if(!Guid.TryParseExact(Path.GetFileName(directory),"N",out var gameId)
                ||deleted.Contains(gameId)
                ||result.Any(x=>x.GameId==gameId)
                ||await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct) is not null)continue;
            var intent=await ReadIntentAsync(gameId,ct);
            if(intent is not null)result.Add(new(gameId,intent.SaveSetId,intent.Status,
                Directory.Exists(intent.Vault)?"Copia importada conservada localmente. No se ha sobrescrito Current.":"La copia no se completó; puede reintentarse desde el origen.",intent.Name));
        }
        return result;
    }

    private sealed record ImportIntent(Guid GameId,Guid SaveSetId,string Name,string Vault,string Status,string SourcePath,string? ZipPrefix);
    private static bool SameSource(OldSaveCandidate candidate,ImportIntent intent)
        =>Path.GetFullPath(candidate.SourcePath).Equals(intent.Vault,StringComparison.OrdinalIgnoreCase)
          ||(Path.GetFullPath(candidate.SourcePath).Equals(intent.SourcePath,StringComparison.OrdinalIgnoreCase)
            &&candidate.ZipPrefix==intent.ZipPrefix);
    private string IntentPath(Guid gameId)=>Path.Combine(paths.CloudGamesDirectory,gameId.ToString("N"),"LegacyImport.intent.json");
    private async Task WriteIntentAsync(ImportIntent intent,CancellationToken ct)
    {
        var path=IntentPath(intent.GameId);Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{await File.WriteAllTextAsync(temporary,JsonSerializer.Serialize(intent),ct);File.Move(temporary,path,true);}
        finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
    private async Task<ImportIntent?> ReadIntentAsync(Guid gameId,CancellationToken ct)
    {
        var path=IntentPath(gameId);
        return File.Exists(path)?JsonSerializer.Deserialize<ImportIntent>(await File.ReadAllTextAsync(path,ct)):null;
    }

    private async Task<OldSaveImportResult> InspectAsync(Guid gameId,CloudEngineResult? last,CancellationToken ct)
    {
        var set=await repository.GetSaveSetAsync(gameId,paths.CurrentDeviceId,ct)
            ??throw new KeyNotFoundException("SaveSet importado ausente.");
        var name=(await games.GetAsync(gameId,ct))?.Name??(await ReadIntentAsync(gameId,ct))?.Name;
        if(set.State==CloudEngineState.Conflict)
            return new(gameId,set.Id,RemoteConflict,last?.Message??"Se conservaron ambas ramas sin sobrescribir Current.",name);
        if(!string.IsNullOrWhiteSpace(set.CurrentCommitId)&&!string.IsNullOrWhiteSpace(set.CurrentPackageId))
        {
            try
            {
                var state=await remote.ReadStateAsync(gameId,ct);
                if(state?.CurrentCommitId==set.CurrentCommitId&&state.CurrentPackageId==set.CurrentPackageId)
                    return new(gameId,set.Id,ProtectedRoutePending,"Copia remota verificada. Falta configurar la ruta local del juego.",name);
            }
            catch(Exception ex) when(ex is HttpRequestException or TaskCanceledException or IOException or GoogleDriveApiException){}
        }
        return new(gameId,set.Id,LocalPending,last?.Message??"La copia local está intacta; la subida se reintentará.",name);
    }

    private static async Task StageAsync(OldSaveCandidate candidate,string vault,CancellationToken ct)
    {
        if(Directory.Exists(vault))return; // Durable copy from an interrupted attempt.
        var parent=Path.GetDirectoryName(vault)!;Directory.CreateDirectory(parent);
        var temporary=Path.Combine(parent,"LegacyImport-"+Guid.NewGuid().ToString("N")+".partial");
        Directory.CreateDirectory(temporary);
        try
        {
            if(Path.GetExtension(candidate.SourcePath).Equals(".rar",StringComparison.OrdinalIgnoreCase))
            {
                using var rar=RarArchive.OpenArchive(candidate.SourcePath,new ReaderOptions());foreach(var entry in ValidateRar(rar))
                {
                    ct.ThrowIfCancellationRequested();var key=NormalizeArchiveKey(entry.Key!);if(candidate.ZipPrefix is not null&&!key.StartsWith(candidate.ZipPrefix,StringComparison.OrdinalIgnoreCase))continue;var relative=candidate.ZipPrefix is null?key:key[candidate.ZipPrefix.Length..];if(relative.Length==0)continue;
                    var target=SafeTarget(temporary,relative);if(entry.IsDirectory){Directory.CreateDirectory(target);continue;}Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await using var input=entry.OpenEntryStream();await using var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None);await input.CopyToAsync(output,ct);await output.FlushAsync(ct);if(output.Length!=entry.Size)throw new InvalidDataException("RAR incompleto.");
                }
            }
            else if(candidate.ZipPrefix is not null||Path.GetExtension(candidate.SourcePath).Equals(".zip",StringComparison.OrdinalIgnoreCase))
            {
                using var zip=ZipFile.OpenRead(candidate.SourcePath);
                foreach(var entry in ValidateZip(zip))
                {
                    ct.ThrowIfCancellationRequested();
                    if(candidate.ZipPrefix is not null&&!entry.FullName.StartsWith(candidate.ZipPrefix,StringComparison.OrdinalIgnoreCase))continue;
                    var relative=candidate.ZipPrefix is null?entry.FullName:entry.FullName[candidate.ZipPrefix.Length..];
                    if(relative.Length==0)continue;
                    var target=SafeTarget(temporary,relative);
                    if(entry.FullName.EndsWith('/')){Directory.CreateDirectory(target);continue;}
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await using var input=entry.Open();await using var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None);
                    await input.CopyToAsync(output,ct);
                    if(output.Length!=entry.Length)throw new InvalidDataException("ZIP incompleto.");
                }
            }
            else await CopyFolderAsync(candidate.SourcePath,temporary,ct);
            if(!Directory.EnumerateFiles(temporary,"*",SearchOption.AllDirectories).Any())
                throw new InvalidDataException("La importación no contiene archivos.");
            Directory.Move(temporary,vault);
        }
        finally{if(Directory.Exists(temporary))Directory.Delete(temporary,true);}
    }

    private static async Task CopyFolderAsync(string source,string destination,CancellationToken ct)
    {
        RejectReparse(source);
        foreach(var directory in Directory.EnumerateDirectories(source))
        {var target=Path.Combine(destination,Path.GetFileName(directory));Directory.CreateDirectory(target);await CopyFolderAsync(directory,target,ct);}
        foreach(var file in Directory.EnumerateFiles(source))
        {
            ct.ThrowIfCancellationRequested();RejectReparse(file);
            var target=Path.Combine(destination,Path.GetFileName(file));
            await using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
            await using var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None);
            await input.CopyToAsync(output,ct);
            if(output.Length!=input.Length)throw new IOException("La copia importada no coincide con el original.");
        }
    }
    private static void RejectReparse(string path)
    {
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new InvalidDataException("No se importan junctions ni enlaces simbólicos.");
    }
    private static string SafeTarget(string root,string relative)
    {
        var full=Path.GetFullPath(Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar)));
        if(!full.StartsWith(Path.GetFullPath(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("El ZIP intenta escribir fuera del destino.");
        return full;
    }
    private static IReadOnlyList<ZipArchiveEntry> ValidateZip(ZipArchive zip)
    {
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);long total=0;
        if(zip.Entries.Count>100000)throw new InvalidDataException("ZIP demasiado grande.");
        foreach(var entry in zip.Entries)
        {
            var name=entry.FullName.Replace('\\','/');
            if(name.Length==0||name.StartsWith('/')||name.Contains(':')||name.Split('/').Any(p=>p is "." or "..")
                ||name!=entry.FullName||!seen.Add(name.TrimEnd('/')))
                throw new InvalidDataException("Ruta insegura o duplicada en ZIP.");
            if(((entry.ExternalAttributes>>16)&0xF000)==0xA000)throw new InvalidDataException("ZIP con enlace simbólico.");
            total=checked(total+entry.Length);
            if(total>4L*1024*1024*1024)throw new InvalidDataException("ZIP excede el límite seguro.");
        }
        return zip.Entries;
    }
    private static IReadOnlyList<SharpCompress.Archives.IArchiveEntry> ValidateRar(IRarArchive rar)
    {
        var entries=rar.Entries.ToArray();ValidateArchiveEntries(entries.Select(entry=>new ArchiveImportEntry(entry.Key??"",entry.IsDirectory,entry.IsEncrypted,entry.Size,IsArchiveLink(entry))),"RAR");
        return entries;
    }
    internal static void ValidateArchiveEntries(IEnumerable<ArchiveImportEntry> source,string format)
    {
        var entries=source.ToArray();if(entries.Length>100000)throw new InvalidDataException($"{format} demasiado grande.");var files=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var directories=new HashSet<string>(StringComparer.OrdinalIgnoreCase);long total=0;
        for(var index=0;index<entries.Length;index++)
        {
            var entry=entries[index];try
            {
                var key=NormalizeArchiveKey(entry.Key);var directory=entry.IsDirectory||entry.Key.EndsWith('/')||entry.Key.EndsWith('\\');
                if(entry.IsEncrypted)throw new InvalidDataException("archivo protegido con contraseña.");
                if(entry.IsLink)throw new InvalidDataException("enlace no permitido.");
                if(directory){if(files.Contains(key))throw new InvalidDataException("archivo y carpeta comparten la misma ruta.");directories.Add(key);continue;}
                if(directories.Contains(key)||!files.Add(key))throw new InvalidDataException("archivo duplicado o conflicto archivo/carpeta.");
                total=checked(total+entry.Size);if(total>4L*1024*1024*1024)throw new InvalidDataException($"{format} excede el límite seguro.");
            }
            catch(InvalidDataException ex) when(!ex.Message.StartsWith(format+" excede",StringComparison.Ordinal))
            {throw new InvalidDataException($"Entrada {format} #{index+1} rechazada: {ex.Message}",ex);}
        }
    }
    internal static string NormalizeArchiveKey(string key)
    {
        var name=key.Replace('\\','/');if(name.Length==0||name.StartsWith('/')||name.Contains(':'))throw new InvalidDataException("Entrada de archivo rechazada: ruta absoluta o vacía.");
        var segments=name.Split('/');var last=segments.Length-1;if(segments.Where((_,index)=>index!=last).Any(string.IsNullOrEmpty)||segments.Any(value=>value is "." or ".."))throw new InvalidDataException("Entrada de archivo rechazada: ruta relativa insegura.");
        var normalized=string.Join('/',segments.Where(value=>value.Length>0));if(normalized.Length==0)throw new InvalidDataException("Entrada de archivo rechazada: ruta vacía.");return normalized;
    }
    private static bool IsArchiveLink(SharpCompress.Archives.IArchiveEntry entry)
        =>entry.GetType().GetProperty("LinkTarget")?.GetValue(entry) is string target&&!string.IsNullOrWhiteSpace(target);
}
