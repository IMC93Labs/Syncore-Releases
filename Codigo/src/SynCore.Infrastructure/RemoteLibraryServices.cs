using System.Security.Cryptography;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed class FileRemoteLibraryCatalogStore(string root) : IRemoteLibraryCatalogStore, IRemoteGameProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private string CatalogPath => Path.Combine(Path.GetFullPath(root), "Library", "catalog-v1.json");

    public async Task<RemoteLibraryCatalog?> ReadAsync(CancellationToken ct = default)
    {
        if (!File.Exists(CatalogPath)) return null;
        await using var stream = new FileStream(CatalogPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous);
        return Normalize(await JsonSerializer.DeserializeAsync<RemoteLibraryCatalog>(stream, JsonOptions, ct));
    }

    public async Task PublishAsync(RemoteLibraryCatalog catalog, CancellationToken ct = default)
    {
        catalog = Normalize(catalog) ?? throw new InvalidDataException("Catálogo remoto vacío.");
        Directory.CreateDirectory(Path.GetDirectoryName(CatalogPath)!);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(catalog, JsonOptions);
        if (File.Exists(CatalogPath) && (await File.ReadAllBytesAsync(CatalogPath, ct)).AsSpan().SequenceEqual(bytes)) return;
        var temp = CatalogPath + "." + catalog.OperationId.ToString("N") + ".tmp";
        await File.WriteAllBytesAsync(temp, bytes, ct);
        File.Move(temp, CatalogPath, true);
        var reread = await ReadAsync(ct) ?? throw new IOException("El catálogo publicado no pudo releerse.");
        if (CatalogHash(reread) != CatalogHash(catalog)) throw new InvalidDataException("El catálogo publicado no supera la verificación.");
    }

    public Task<RemoteLibraryDiscovery> DiscoverAsync(CancellationToken ct = default)
        => RemoteLibraryDiscoveryBuilder.FromFilesAsync(Path.GetFullPath(root), ct);

    public async Task<RemoteGameProfile?> ReadProfileAsync(Guid gameId,string localDestination,CancellationToken ct=default)
    {
        var source=Path.Combine(Path.GetFullPath(root),"Library","GameProfiles",gameId.ToString("N"));
        var metadata=Path.Combine(source,"metadata.json");if(!File.Exists(metadata))return null;
        var profile=JsonSerializer.Deserialize<RemoteGameProfile>(await File.ReadAllBytesAsync(metadata,ct),JsonOptions);
        RemoteGameProfileFiles.Validate(profile,gameId);Directory.CreateDirectory(localDestination);
        foreach(var image in RemoteGameProfileFiles.Images(profile!)){var from=Path.Combine(source,image.FileName);if(!File.Exists(from)||await RemoteGameProfileFiles.HashAsync(from,ct)!=image.Sha256)throw new InvalidDataException("Una imagen de la ficha remota no supera la verificación.");var target=Path.Combine(localDestination,image.FileName);if(!File.Exists(target)||await RemoteGameProfileFiles.HashAsync(target,ct)!=image.Sha256)await RemoteGameProfileFiles.CopyVerifiedAsync(from,target,image.Sha256,ct);}
        var localMetadata=Path.Combine(localDestination,"metadata.json");if(!Path.GetFullPath(metadata).Equals(Path.GetFullPath(localMetadata),StringComparison.OrdinalIgnoreCase))File.Copy(metadata,localMetadata,true);
        return profile;
    }

    public async Task PublishProfileAsync(RemoteGameProfile profile,string localSource,CancellationToken ct=default)
    {
        RemoteGameProfileFiles.Validate(profile,profile.GameId);var target=Path.Combine(Path.GetFullPath(root),"Library","GameProfiles",profile.GameId.ToString("N"));Directory.CreateDirectory(target);
        foreach(var image in RemoteGameProfileFiles.Images(profile)){var source=Path.Combine(localSource,image.FileName);if(!File.Exists(source)||await RemoteGameProfileFiles.HashAsync(source,ct)!=image.Sha256)throw new InvalidDataException("Una imagen local de la ficha no supera la verificación.");var destination=Path.Combine(target,image.FileName);if(!File.Exists(destination)||await RemoteGameProfileFiles.HashAsync(destination,ct)!=image.Sha256)await RemoteGameProfileFiles.CopyVerifiedAsync(source,destination,image.Sha256,ct);}
        var bytes=JsonSerializer.SerializeToUtf8Bytes(profile,JsonOptions);var temp=Path.Combine(target,"metadata.json.tmp");await File.WriteAllBytesAsync(temp,bytes,ct);File.Move(temp,Path.Combine(target,"metadata.json"),true);
    }

    internal static RemoteLibraryCatalog? Normalize(RemoteLibraryCatalog? value)
    {
        if (value is null) return null;
        if (value.SchemaVersion is < 0 or > 4) throw new InvalidDataException("Versión de catálogo remoto no compatible.");
        value.SchemaVersion = 4;
        if (value.CatalogId == Guid.Empty) value.CatalogId = Guid.NewGuid();
        value.Games ??= [];
        if(value.DeletedGames is {Count:>0})
        {
            if(value.DeletedGames.Any(entry=>entry.Key==Guid.Empty||entry.Value==default))throw new InvalidDataException("Marca de borrado sin identidad o fecha.");
            value.Games.RemoveAll(game=>value.DeletedGames.ContainsKey(game.GameId));
        }
        else value.DeletedGames=null;
        foreach (var game in value.Games)
        {
            if (game.GameId == Guid.Empty || string.IsNullOrWhiteSpace(game.Name)) throw new InvalidDataException("Juego remoto sin identidad.");
            game.KnownExecutables ??= [];
            game.Categories ??= [];
            game.Genres ??= [];
            game.SaveSets ??= [];
            game.PlaySessions ??= [];
            game.KnownSavePaths ??= [];
            game.KnownSavePaths=PortableSavePath.Deduplicate(game.KnownSavePaths);
            game.PlaySessions=game.PlaySessions.Where(value=>value.SessionId!=Guid.Empty&&value.DurationTicks>0).GroupBy(value=>value.SessionId).Select(group=>group.OrderByDescending(value=>value.DurationTicks).First()).OrderBy(value=>value.EndUtc).ToList();
            foreach (var set in game.SaveSets)
            {
                if (set.SaveSetId == Guid.Empty) set.SaveSetId = CloudIdentity.SaveSetId(game.GameId);
                set.RelativePathPatterns ??= [];
            }
        }
        value.Games = value.Games.GroupBy(game => game.GameId).Select(group =>{var selected=group.OrderByDescending(game=>game.LibraryStateUpdatedUtc??DateTimeOffset.MinValue).ThenByDescending(game=>game.IsRemovedFromLibrary).ThenByDescending(game => game.SaveSets.Count).First();selected.KnownSavePaths=PortableSavePath.Deduplicate(group.SelectMany(game=>game.KnownSavePaths));return selected;}).OrderBy(game => game.Name, StringComparer.OrdinalIgnoreCase).ToList();
        return value;
    }

    internal static string CatalogHash(RemoteLibraryCatalog catalog)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(catalog, JsonOptions);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }
    internal static string ContentHash(RemoteLibraryCatalog catalog)
    {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(new{catalog.SchemaVersion,catalog.Games,catalog.DeletedGames},JsonOptions);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    internal static void PreserveDeletions(RemoteLibraryCatalog target,RemoteLibraryCatalog? source)
    {
        if(source?.DeletedGames is not {Count:>0} deletions)return;
        target.DeletedGames??=new();
        foreach(var (id,deletedUtc) in deletions)
            if(target.DeletedGames.GetValueOrDefault(id)<deletedUtc)target.DeletedGames[id]=deletedUtc;
        Normalize(target);
    }
}

internal static class RemoteGameProfileFiles
{
    public static IEnumerable<RemoteGameProfileImage> Images(RemoteGameProfile profile)=>new[]{profile.Icon,profile.Cover,profile.Background}.OfType<RemoteGameProfileImage>();
    public static void Validate(RemoteGameProfile? profile,Guid gameId)
    {
        if(profile is null||profile.SchemaVersion!=1||profile.GameId==Guid.Empty||profile.GameId!=gameId||string.IsNullOrWhiteSpace(profile.Name))throw new InvalidDataException("Ficha remota de juego inválida.");
        foreach(var image in Images(profile))if(string.IsNullOrWhiteSpace(image.FileName)||Path.GetFileName(image.FileName)!=image.FileName||image.Sha256.Length!=64)throw new InvalidDataException("Referencia de imagen remota inválida.");
    }
    public static async Task<string> HashAsync(string path,CancellationToken ct){await using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,81920,FileOptions.Asynchronous|FileOptions.SequentialScan);return Convert.ToHexString(await SHA256.HashDataAsync(stream,ct));}
    public static async Task CopyVerifiedAsync(string source,string target,string expectedHash,CancellationToken ct)
    {
        var temp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            await using(var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,81920,FileOptions.Asynchronous))
            await using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,FileOptions.Asynchronous))
                await input.CopyToAsync(output,ct);
            if(await HashAsync(temp,ct)!=expectedHash)throw new InvalidDataException("La imagen preparada no supera la verificación.");
            File.Move(temp,target,true);
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
    public static async Task WriteVerifiedAsync(string target,byte[] bytes,string expectedHash,CancellationToken ct)
    {
        if(Convert.ToHexString(SHA256.HashData(bytes))!=expectedHash)throw new InvalidDataException("La imagen descargada no supera la verificación.");
        var temp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{await File.WriteAllBytesAsync(temp,bytes,ct);File.Move(temp,target,true);}
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
}

public sealed class GoogleDriveRemoteLibraryCatalogStore(
    IGoogleDriveApi api,
    IGoogleCredentialStore credentials,
    AppPaths paths) : IRemoteLibraryCatalogStore, IRemoteGameProfileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private static readonly IReadOnlyDictionary<string, string> Identity = new Dictionary<string, string>
    {
        ["gshType"] = "library-catalog",
        ["gshCatalog"] = "canonical"
    };
    private string CatalogCachePath=>Path.Combine(paths.RemoteLibraryDirectory,"catalog-cache.json");
    private string CatalogStatePath=>Path.Combine(paths.RemoteLibraryDirectory,"catalog-remote-state.json");
    private static readonly ConcurrentDictionary<Guid,SemaphoreSlim> ProfilePublishLocks=[];

    public async Task<RemoteLibraryCatalog?> ReadAsync(CancellationToken ct = default)
    {
        var root = await RootAsync(ct);var globals=await GoogleDriveUnifiedLayout.GetGlobalsAsync(api,root,true,ct);await MigrateRootAsync(root,globals.System.Id,ct);
        var items = await api.ListAsync(globals.System.Id, Identity, ct);
        if (items.Count > 1) throw new InvalidDataException("Hay varios catálogos canónicos; no se eligió uno silenciosamente.");
        if (items.Count == 0) return null;
        var item=items[0];var cached=await ReadUnchangedCatalogAsync(item,ct);if(cached is not null)return cached;
        var catalog=FileRemoteLibraryCatalogStore.Normalize(JsonSerializer.Deserialize<RemoteLibraryCatalog>(await api.DownloadAsync(item.Id, ct), JsonOptions));
        if(catalog is not null)await SaveCatalogStateAsync(item,catalog,ct);return catalog;
    }

    public async Task PublishAsync(RemoteLibraryCatalog catalog, CancellationToken ct = default)
    {
        catalog = FileRemoteLibraryCatalogStore.Normalize(catalog) ?? throw new InvalidDataException("Catálogo remoto vacío.");
        var root = await RootAsync(ct);var globals=await GoogleDriveUnifiedLayout.GetGlobalsAsync(api,root,true,ct);await MigrateRootAsync(root,globals.System.Id,ct);var system=globals.System.Id;
        var existing = await api.ListAsync(system, Identity, ct);
        if (existing.Count > 1) throw new InvalidDataException("Hay varios catálogos canónicos; publicación bloqueada.");
        var cas=api as IGoogleDriveCasApi;
        string? etag=null;
        if(existing.Count==1)
        {
            etag=cas is null?existing[0].ETag:await cas.ReadETagAsync(existing[0].Id,ct);
            if(cas is not null&&(string.IsNullOrWhiteSpace(etag)||etag.StartsWith("W/",StringComparison.Ordinal)))throw new InvalidDataException("El catálogo no tiene una revisión CAS fuerte.");
            var current=JsonSerializer.Deserialize<RemoteLibraryCatalog>(await api.DownloadAsync(existing[0].Id,ct),JsonOptions);
            FileRemoteLibraryCatalogStore.PreserveDeletions(catalog,current);
            if(current is not null&&FileRemoteLibraryCatalogStore.ContentHash(current)==FileRemoteLibraryCatalogStore.ContentHash(catalog))return;
        }
        var bytes = JsonSerializer.SerializeToUtf8Bytes(catalog, JsonOptions);
        var properties = new Dictionary<string, string>(Identity)
        {
            ["gshSchema"] = "3",
            ["gshOperation"] = catalog.OperationId.ToString("N"),
            ["gshSha256"] = Convert.ToHexString(SHA256.HashData(bytes))
        };
        GoogleDriveItem item;
        if (existing.Count == 1)
        {
            if(cas is not null)
            {
                await cas.WriteConditionalAsync(existing[0].Id,bytes,properties,etag!,ct);
                item=await api.GetAsync(existing[0].Id,ct)??throw new IOException("El catálogo actualizado ya no está en Drive.");
            }
            else
            {
                item=await api.UpdateContentAsync(existing[0].Id,bytes,"application/json",etag,ct);
                item=await api.UpdateMetadataAsync(item.Id,properties,ct);
            }
        }
        else
        {
            Directory.CreateDirectory(paths.RemoteLibraryDirectory);
            var temp = Path.Combine(paths.RemoteLibraryDirectory, $"catalog-{catalog.OperationId:N}.json");
            await File.WriteAllBytesAsync(temp, bytes, ct);
            try { item = await api.UploadAsync(new(catalog.OperationId, system, "library-catalog.json", temp, "application/json", properties), ct); }
            finally { try { File.Delete(temp); } catch { } }
        }
        var verified = FileRemoteLibraryCatalogStore.Normalize(JsonSerializer.Deserialize<RemoteLibraryCatalog>(await api.DownloadAsync(item.Id, ct), JsonOptions));
        if (verified is null || FileRemoteLibraryCatalogStore.CatalogHash(verified) != FileRemoteLibraryCatalogStore.CatalogHash(catalog)) throw new InvalidDataException("Drive no devolvió el catálogo verificado.");
        await SaveCatalogStateAsync(item,verified,ct);
    }

    public async Task<RemoteLibraryDiscovery> DiscoverAsync(CancellationToken ct = default)
    {
        var root=await RootAsync(ct);var globals=await GoogleDriveUnifiedLayout.GetGlobalsAsync(api,root,false,ct);
        var games=new[]{globals.Games};
        if(games.Length==0)return RemoteLibraryDiscoveryBuilder.Empty();
        if(games.Length>1)throw new InvalidDataException("Hay varias carpetas Juegos; el descubrimiento no elegirá una silenciosamente.");
        return await RemoteLibraryDiscoveryBuilder.FromDriveAsync(api,games[0].Id,ct);
    }

    public async Task<RemoteGameProfile?> ReadProfileAsync(Guid gameId,string localDestination,CancellationToken ct=default)
    {
        var root=await RootAsync(ct);var globals=await GoogleDriveUnifiedLayout.GetGlobalsAsync(api,root,false,ct);var folder=await GoogleDriveUnifiedLayout.GetGameAsync(api,globals.Games.Id,gameId,null,false,ct);if(folder is null)return null;
        var metadata=await SingleAsync(folder.Information.Id,new Dictionary<string,string>{{"gshType","game-profile-metadata"},{"gshGameId",gameId.ToString("N")}},ct);if(metadata is null)return null;
        Directory.CreateDirectory(localDestination);var localMetadata=Path.Combine(localDestination,"metadata.json");var remoteHash=metadata.AppProperties.GetValueOrDefault("gshSha256");byte[] metadataBytes;
        if(remoteHash?.Length==64&&File.Exists(localMetadata)&&await RemoteGameProfileFiles.HashAsync(localMetadata,ct)==remoteHash)metadataBytes=await File.ReadAllBytesAsync(localMetadata,ct);else{metadataBytes=await api.DownloadAsync(metadata.Id,ct);if(remoteHash?.Length==64&&Convert.ToHexString(SHA256.HashData(metadataBytes))!=remoteHash)throw new InvalidDataException("La ficha remota no supera la verificación.");await File.WriteAllBytesAsync(localMetadata,metadataBytes,ct);}
        var profile=JsonSerializer.Deserialize<RemoteGameProfile>(metadataBytes,JsonOptions);RemoteGameProfileFiles.Validate(profile,gameId);
        foreach(var image in RemoteGameProfileFiles.Images(profile!)){var item=await SingleAsync(folder.Multimedia.Id,new Dictionary<string,string>{{"gshType","game-profile-image"},{"gshGameId",gameId.ToString("N")},{"gshSha256",image.Sha256}},ct)??throw new InvalidDataException("Falta una imagen definitiva de la ficha remota.");var target=Path.Combine(localDestination,image.FileName);if(File.Exists(target)&&await RemoteGameProfileFiles.HashAsync(target,ct)==image.Sha256)continue;var bytes=await api.DownloadAsync(item.Id,ct);await RemoteGameProfileFiles.WriteVerifiedAsync(target,bytes,image.Sha256,ct);}
        return profile;
    }

    public async Task PublishProfileAsync(RemoteGameProfile profile,string localSource,CancellationToken ct=default)
    {
        var gate=ProfilePublishLocks.GetOrAdd(profile.GameId,_=>new SemaphoreSlim(1,1));
        await gate.WaitAsync(ct);
        try
        {
        RemoteGameProfileFiles.Validate(profile,profile.GameId);var root=await RootAsync(ct);var globals=await GoogleDriveUnifiedLayout.GetGlobalsAsync(api,root,true,ct);var folder=(await GoogleDriveUnifiedLayout.GetGameAsync(api,globals.Games.Id,profile.GameId,profile.Name,true,ct))!;var operation=Guid.NewGuid();
        foreach(var pair in new[]{(Image:profile.Icon,Role:"icon"),(Image:profile.Cover,Role:"cover"),(Image:profile.Background,Role:"background")}.Where(value=>value.Image is not null))await UpsertProfileImageInPlaceAsync(folder.Multimedia.Id,profile.GameId,pair.Role,pair.Image!,localSource,operation,ct);
        var retained=RemoteGameProfileFiles.Images(profile).Select(value=>value.Sha256).ToHashSet(StringComparer.OrdinalIgnoreCase);foreach(var obsolete in (await api.ListAsync(folder.Multimedia.Id,new Dictionary<string,string>{{"gshType","game-profile-image"},{"gshGameId",profile.GameId.ToString("N")}},ct)).Where(value=>!retained.Contains(value.AppProperties.GetValueOrDefault("gshSha256")??"")))await api.DeleteAsync(obsolete.Id,ct);
        var bytes=JsonSerializer.SerializeToUtf8Bytes(profile,JsonOptions);var metadataProps=new Dictionary<string,string>{{"gshType","game-profile-metadata"},{"gshGameId",profile.GameId.ToString("N")},{"gshSchema","1"},{"gshSha256",Convert.ToHexString(SHA256.HashData(bytes))}};var metadata=await SingleAsync(folder.Information.Id,new Dictionary<string,string>{{"gshType","game-profile-metadata"},{"gshGameId",profile.GameId.ToString("N")}},ct);
        if(metadata is not null){if(metadata.AppProperties.GetValueOrDefault("gshSha256")!=metadataProps["gshSha256"]){var updated=await api.UpdateContentAsync(metadata.Id,bytes,"application/json",metadata.ETag,ct);await api.UpdateMetadataAsync(updated.Id,metadataProps,ct);}}else{Directory.CreateDirectory(paths.RemoteLibraryDirectory);var temp=Path.Combine(paths.RemoteLibraryDirectory,$"profile-{profile.GameId:N}-{operation:N}.json");try{await File.WriteAllBytesAsync(temp,bytes,ct);await api.UploadAsync(new(operation,folder.Information.Id,"metadata.json",temp,"application/json",metadataProps),ct);}finally{try{File.Delete(temp);}catch{}}}
        }
        finally { gate.Release(); }
    }

    private async Task UpsertProfileImageInPlaceAsync(string multimediaId,Guid gameId,string role,RemoteGameProfileImage image,string localSource,Guid operation,CancellationToken ct)
    {
        var source=Path.Combine(localSource,image.FileName);if(!File.Exists(source)||await RemoteGameProfileFiles.HashAsync(source,ct)!=image.Sha256)throw new InvalidDataException("Una imagen local de la ficha no supera la verificación.");
        var properties=new Dictionary<string,string>{{"gshType","game-profile-image"},{"gshGameId",gameId.ToString("N")},{"gshRole",role},{"gshSha256",image.Sha256}};
        var media=await api.ListAsync(multimediaId,new Dictionary<string,string>{{"gshType","game-profile-image"},{"gshGameId",gameId.ToString("N")}},ct);
        var matches=media.Where(item=>item.AppProperties.GetValueOrDefault("gshRole")==role||item.Name.StartsWith(role+".",StringComparison.OrdinalIgnoreCase)).OrderBy(item=>item.Id,StringComparer.Ordinal).ToArray();
        if(matches.Length>1&&matches.Select(item=>item.AppProperties.GetValueOrDefault("gshSha256")).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=1)throw new InvalidDataException("Hay varias versiones de una imagen gestionada con contenido diferente; requiere revisión.");
        var existing=matches.FirstOrDefault();
        foreach(var duplicate in matches.Skip(1))await api.DeleteAsync(duplicate.Id,ct);
        if(existing is null){await api.UploadAsync(new(operation,multimediaId,image.FileName,source,"application/octet-stream",properties),ct);return;}
        var updated=existing;
        if(!string.Equals(existing.AppProperties.GetValueOrDefault("gshSha256"),image.Sha256,StringComparison.OrdinalIgnoreCase))updated=await api.UpdateContentAsync(existing.Id,await File.ReadAllBytesAsync(source,ct),"application/octet-stream",existing.ETag,ct);
        if(updated.Name!=image.FileName||!SameProperties(updated.AppProperties,properties))await api.MoveAsync(updated.Id,multimediaId,image.FileName,properties,ct);
    }

    private static bool SameProperties(IReadOnlyDictionary<string,string> left,IReadOnlyDictionary<string,string> right)
        =>left.Count==right.Count&&left.All(pair=>right.TryGetValue(pair.Key,out var value)&&value==pair.Value);

    private async Task<RemoteLibraryCatalog?> ReadUnchangedCatalogAsync(GoogleDriveItem item,CancellationToken ct)
    {
        if(!File.Exists(CatalogCachePath)||!File.Exists(CatalogStatePath))return null;try{var state=JsonSerializer.Deserialize<RemoteCatalogCacheState>(await File.ReadAllBytesAsync(CatalogStatePath,ct),JsonOptions);var sameIdentity=state is not null&&state.FileId==item.Id;var sameRevision=item.Version.HasValue&&state?.Version==item.Version||!string.IsNullOrWhiteSpace(item.ETag)&&state?.ETag==item.ETag;if(!sameIdentity||!sameRevision)return null;var cached=FileRemoteLibraryCatalogStore.Normalize(JsonSerializer.Deserialize<RemoteLibraryCatalog>(await File.ReadAllBytesAsync(CatalogCachePath,ct),JsonOptions));return cached is not null&&FileRemoteLibraryCatalogStore.CatalogHash(cached)==state!.CatalogHash?cached:null;}catch(Exception ex)when(ex is IOException or JsonException or InvalidDataException){return null;}
    }
    private async Task SaveCatalogStateAsync(GoogleDriveItem item,RemoteLibraryCatalog catalog,CancellationToken ct)
    {
        Directory.CreateDirectory(paths.RemoteLibraryDirectory);var catalogTemp=CatalogCachePath+".store.tmp";await File.WriteAllBytesAsync(catalogTemp,JsonSerializer.SerializeToUtf8Bytes(catalog,JsonOptions),ct);File.Move(catalogTemp,CatalogCachePath,true);var state=new RemoteCatalogCacheState(item.Id,item.Version,item.ETag,FileRemoteLibraryCatalogStore.CatalogHash(catalog));var stateTemp=CatalogStatePath+".tmp";await File.WriteAllBytesAsync(stateTemp,JsonSerializer.SerializeToUtf8Bytes(state,JsonOptions),ct);File.Move(stateTemp,CatalogStatePath,true);
    }
    private sealed record RemoteCatalogCacheState(string FileId,long? Version,string? ETag,string CatalogHash);

    private async Task MigrateRootAsync(string root,string system,CancellationToken ct)
    {
        var catalog=await SingleAsync(root,Identity,ct);if(catalog is not null)await api.MoveAsync(catalog.Id,system,"library-catalog.json",catalog.AppProperties,ct);
        var legacy=await SingleAsync(root,new Dictionary<string,string>{{"gshType","game-profiles"}},ct);if(legacy is null)return;if((await api.ListAsync(legacy.Id,new Dictionary<string,string>(),ct)).Count!=0)throw new InvalidDataException("Fichas de juegos contiene datos legacy; la migración se bloqueó para no perderlos.");await api.DeleteAsync(legacy.Id,ct);
    }
    private async Task<GoogleDriveItem?> SingleAsync(string parent,IReadOnlyDictionary<string,string> props,CancellationToken ct){var items=await api.ListAsync(parent,props,ct);if(items.Count>1)throw new InvalidDataException("Hay recursos duplicados en una ficha remota.");return items.SingleOrDefault();}

    private async Task<string> RootAsync(CancellationToken ct)
    {
        var credential = await credentials.LoadCredentialAsync(ct) ?? throw new InvalidOperationException("Conecta primero Google Drive.");
        if (string.IsNullOrWhiteSpace(credential.RootFolderId)) throw new InvalidOperationException("La raíz canónica de Google Drive no está verificada.");
        var root = await api.GetAsync(credential.RootFolderId, ct);
        if (root is not { Trashed: false, MimeType: "application/vnd.google-apps.folder" }) throw new InvalidDataException("La raíz remota guardada ya no es válida.");
        return root.Id;
    }
}

internal static class RemoteLibraryDiscoveryBuilder
{
    private const string FolderMime="application/vnd.google-apps.folder";
    private static readonly JsonSerializerOptions JsonOptions=new(){PropertyNameCaseInsensitive=true};

    public static RemoteLibraryDiscovery Empty()=>Finish([],[]);

    public static async Task<RemoteLibraryDiscovery> FromFilesAsync(string root,CancellationToken ct)
    {
        var games=Directory.Exists(Path.Combine(root,"Juegos"))?Path.Combine(root,"Juegos"):root;
        if(!Directory.Exists(games))return Empty();
        var entries=new List<RemoteGameCatalogEntry>();var review=new List<RemoteDataReviewItem>();
        foreach(var folder in Directory.EnumerateDirectories(games).OrderBy(value=>value,StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();var name=Path.GetFileName(folder);
            var statePath=Path.Combine(folder,"Estado","Estado de la partida.json");
            var data=Path.Combine(folder,"Datos");var commits=Path.Combine(folder,"Estado","Commits");
            var probe=Directory.EnumerateFiles(folder,"*",SearchOption.TopDirectoryOnly).Any(path=>Path.GetFileName(path).Contains("probe",StringComparison.OrdinalIgnoreCase)||Path.GetFileName(path).Contains("sonda",StringComparison.OrdinalIgnoreCase));
            if(probe){review.Add(new(folder,name,RemoteDataClassification.ConfirmedProbe,"Marcador explícito de sonda."));continue;}
            var recognizable=File.Exists(statePath)||Directory.Exists(data)||Directory.Exists(commits);
            if(!File.Exists(statePath)){review.Add(new(folder,name,recognizable?RemoteDataClassification.Incomplete:RemoteDataClassification.Unknown,recognizable?"Falta Estado de la partida.json.":"Carpeta no reconocida."));continue;}
            try
            {
                var state=JsonSerializer.Deserialize<RemoteCloudState>(await File.ReadAllBytesAsync(statePath,ct),JsonOptions);
                var currentCommit=state is null?null:Path.Combine(commits,(state.CurrentCommitId??"")+".json");
                var currentPackage=state is null?null:FindPackage(data,state.CurrentPackageId);
                RemoteCommit? commit=null;if(currentCommit is not null&&File.Exists(currentCommit))commit=JsonSerializer.Deserialize<RemoteCommit>(await File.ReadAllBytesAsync(currentCommit,ct),JsonOptions);
                if(!Valid(state,commit,currentPackage is not null&&new FileInfo(currentPackage).Length>0)){review.Add(new(folder,name,RemoteDataClassification.Incomplete,"El estado, el commit actual o el paquete actual no son coherentes."));continue;}
                var previousAvailable=FindPackage(data,state!.PreviousPackageId) is not null;
                var history=string.IsNullOrWhiteSpace(state.PreviousPackageId)||previousAvailable?RemoteHistoryStatus.Complete:RemoteHistoryStatus.PreviousPackageMissing;
                var session=await FileSessionAsync(Path.Combine(folder,"Estado","Sesión activa.json"),state,ct);
                if(IsLegacySyntheticSignature(name,state.GameId,Directory.Exists(Path.Combine(folder,"Partida principal"))))
                {review.Add(new(folder,name,RemoteDataClassification.ConfirmedProbe,"Firma de sonda histórica: identidad automática del motor sin perfil confirmado.",state.GameId,state.SaveSetId,history,session));continue;}
                entries.Add(Entry(name,folder,state,history,session));
                review.Add(new(folder,name,RemoteDataClassification.ValidGame,history==RemoteHistoryStatus.Complete?"Juego recuperable.":"Juego recuperable; parte del historial anterior no está disponible.",state.GameId,state.SaveSetId,history,session));
            }
            catch(Exception ex)when(ex is JsonException or IOException or UnauthorizedAccessException)
            {review.Add(new(folder,name,RemoteDataClassification.Incomplete,"Los metadatos remotos no se pueden validar."));}
        }
        return Finish(entries,review);
    }

    public static async Task<RemoteLibraryDiscovery> FromDriveAsync(IGoogleDriveApi api,string gamesId,CancellationToken ct)
    {
        var entries=new List<RemoteGameCatalogEntry>();var review=new List<RemoteDataReviewItem>();
        var folders=(await api.ListAsync(gamesId,new Dictionary<string,string>(),ct)).Where(value=>value.MimeType==FolderMime).OrderBy(value=>value.Name,StringComparer.OrdinalIgnoreCase);
        foreach(var folder in folders)
        {
            var children=await api.ListAsync(folder.Id,new Dictionary<string,string>(),ct);
            var probe=folder.AppProperties.ContainsKey("gshTest")||folder.AppProperties.ContainsKey("gshProbe")||children.Any(value=>value.AppProperties.GetValueOrDefault("gshType") is "probe" or "real-drive-probe"||value.Name.Contains("probe",StringComparison.OrdinalIgnoreCase)||value.Name.Contains("sonda",StringComparison.OrdinalIgnoreCase));
            if(probe){review.Add(new(folder.Id,folder.Name,RemoteDataClassification.ConfirmedProbe,"Marcador explícito de sonda."));continue;}
            RemoteGameProfile? profile;try{profile=await ReadDriveProfileAsync(api,folder,children,ct);}catch(Exception ex)when(ex is JsonException or InvalidDataException or GoogleDriveApiException){review.Add(new(folder.Id,folder.Name,RemoteDataClassification.Incomplete,"La ficha remota no se puede validar."));continue;}
            var savesFolder=children.FirstOrDefault(value=>value.MimeType==FolderMime&&(value.Name.Equals("Partidas",StringComparison.OrdinalIgnoreCase)||value.AppProperties.GetValueOrDefault("gshType")=="game-saves"));var saveChildren=savesFolder is null?children:await api.ListAsync(savesFolder.Id,new Dictionary<string,string>(),ct);
            var stateFolder=saveChildren.FirstOrDefault(value=>value.MimeType==FolderMime&&(value.Name.Equals("Estado",StringComparison.OrdinalIgnoreCase)||value.AppProperties.GetValueOrDefault("gshType")=="state"));
            var dataFolder=saveChildren.FirstOrDefault(value=>value.MimeType==FolderMime&&(value.Name.Equals("Datos",StringComparison.OrdinalIgnoreCase)||value.AppProperties.GetValueOrDefault("gshType")=="data"));
            if(stateFolder is null||dataFolder is null)
            {
                if(profile is not null){entries.Add(ProfileEntry(profile,folder.Id));review.Add(new(folder.Id,profile.Name,RemoteDataClassification.ValidGame,"Ficha recuperable; este juego no tiene partidas remotas protegidas.",profile.GameId));}
                else review.Add(new(folder.Id,folder.Name,stateFolder is not null||dataFolder is not null?RemoteDataClassification.Incomplete:RemoteDataClassification.Unknown,stateFolder is not null||dataFolder is not null?"Estructura de juego incompleta.":"Carpeta no reconocida."));
                continue;
            }
            try
            {
                var states=await api.ListAsync(stateFolder.Id,new Dictionary<string,string>(),ct);
                var stateFile=states.FirstOrDefault(value=>value.Name.Equals("Estado de la partida.json",StringComparison.OrdinalIgnoreCase)||value.AppProperties.GetValueOrDefault("gshType")=="cloud-state");
                var commitsFolder=states.FirstOrDefault(value=>value.MimeType==FolderMime&&(value.Name.Equals("Commits",StringComparison.OrdinalIgnoreCase)||value.AppProperties.GetValueOrDefault("gshType")=="commits"));
                if(stateFile is null||commitsFolder is null){if(profile is not null){entries.Add(ProfileEntry(profile,folder.Id));review.Add(new(folder.Id,profile.Name,RemoteDataClassification.ValidGame,"Ficha recuperable; el estado remoto de partidas requiere revisión.",profile.GameId));}else review.Add(new(folder.Id,folder.Name,RemoteDataClassification.Incomplete,"Falta el estado o la carpeta de commits."));continue;}
                var state=JsonSerializer.Deserialize<RemoteCloudState>(await api.DownloadAsync(stateFile.Id,ct),JsonOptions);
                var commits=await api.ListAsync(commitsFolder.Id,new Dictionary<string,string>(),ct);
                var packages=await api.ListAsync(dataFolder.Id,new Dictionary<string,string>(),ct);
                var currentCommit=state is null?null:commits.FirstOrDefault(value=>IdMatches(value,state.CurrentCommitId,"gshCommit",".json"));
                var currentPackage=state is null?null:packages.FirstOrDefault(value=>IdMatches(value,state.CurrentPackageId,"gshPackage",".gshpack"));
                RemoteCommit? commit=currentCommit is null?null:JsonSerializer.Deserialize<RemoteCommit>(await api.DownloadAsync(currentCommit.Id,ct),JsonOptions);
                var packageCoherent=currentPackage is {Size:>0}&&(string.IsNullOrWhiteSpace(currentPackage.AppProperties.GetValueOrDefault("gshSha256"))||string.IsNullOrWhiteSpace(commit?.PackageHash)||currentPackage.AppProperties.GetValueOrDefault("gshSha256")==commit.PackageHash);
                if(!Valid(state,commit,packageCoherent)){if(profile is not null){entries.Add(ProfileEntry(profile,folder.Id));review.Add(new(folder.Id,profile.Name,RemoteDataClassification.ValidGame,"Ficha recuperable; la partida remota requiere revisión.",profile.GameId));}else review.Add(new(folder.Id,folder.Name,RemoteDataClassification.Incomplete,"El estado, el commit actual o el paquete actual no son coherentes."));continue;}
                var previousAvailable=packages.Any(value=>IdMatches(value,state!.PreviousPackageId,"gshPackage",".gshpack"));
                var history=string.IsNullOrWhiteSpace(state!.PreviousPackageId)||previousAvailable?RemoteHistoryStatus.Complete:RemoteHistoryStatus.PreviousPackageMissing;
                var leaseFile=states.FirstOrDefault(value=>value.Name.Equals("Sesión activa.json",StringComparison.OrdinalIgnoreCase)||value.AppProperties.GetValueOrDefault("gshType")=="session-lease");
                var session=leaseFile is null?RemoteSessionStatus.None:Session(JsonSerializer.Deserialize<SessionLease>(await api.DownloadAsync(leaseFile.Id,ct),JsonOptions));
                var confirmedProfile=saveChildren.Any(value=>value.MimeType==FolderMime&&(value.Name.Equals("Partida principal",StringComparison.OrdinalIgnoreCase)||value.AppProperties.GetValueOrDefault("gshType")=="profile"));
                if(IsLegacySyntheticSignature(folder.Name,state.GameId,confirmedProfile)&&folder.AppProperties.GetValueOrDefault("gshUserConfirmed")!="true")
                {review.Add(new(folder.Id,folder.Name,RemoteDataClassification.ConfirmedProbe,"Firma de sonda histórica: carpeta automática game-v12 sin perfil ni confirmación de usuario.",state.GameId,state.SaveSetId,history,session));continue;}
                var entry=Entry(profile?.Name??folder.Name,folder.Id,state,history,session);if(profile is not null)ApplyProfile(entry,profile);entries.Add(entry);
                review.Add(new(folder.Id,profile?.Name??folder.Name,RemoteDataClassification.ValidGame,history==RemoteHistoryStatus.Complete?"Juego recuperable.":"Juego recuperable; parte del historial anterior no está disponible.",state.GameId,state.SaveSetId,history,session));
            }
            catch(Exception ex)when(ex is JsonException or IOException or GoogleDriveApiException)
            {review.Add(new(folder.Id,folder.Name,RemoteDataClassification.Incomplete,"Los metadatos remotos no se pueden validar."));}
        }
        return Finish(entries,review);
    }

    private static bool Valid(RemoteCloudState? state,RemoteCommit? commit,bool package)
        =>state is {SchemaVersion:>=1 and <=2,GameId:var game,SaveSetId:var set}&&game!=Guid.Empty&&set!=Guid.Empty&&!string.IsNullOrWhiteSpace(state.CurrentCommitId)&&!string.IsNullOrWhiteSpace(state.CurrentPackageId)&&package&&commit is not null&&commit.CommitId==state.CurrentCommitId&&commit.PackageId==state.CurrentPackageId&&commit.GameId==game&&commit.SaveSetId==set;
    private static bool IdMatches(GoogleDriveItem item,string? id,string property,string extension)=>!string.IsNullOrWhiteSpace(id)&&(item.AppProperties.GetValueOrDefault(property)==id||item.Name.Equals(id+extension,StringComparison.OrdinalIgnoreCase));
    private static bool IsLegacySyntheticSignature(string name,Guid gameId,bool confirmedProfile)=>!confirmedProfile&&name.Equals("Juego "+gameId.ToString("N")[..8],StringComparison.OrdinalIgnoreCase);
    private static async Task<RemoteGameProfile?> ReadDriveProfileAsync(IGoogleDriveApi api,GoogleDriveItem folder,IReadOnlyList<GoogleDriveItem> children,CancellationToken ct)
    {
        if(!Guid.TryParse(folder.AppProperties.GetValueOrDefault("gshGame"),out var gameId))return null;
        var information=children.FirstOrDefault(value=>value.MimeType==FolderMime&&(value.Name.Equals("Información",StringComparison.OrdinalIgnoreCase)||value.AppProperties.GetValueOrDefault("gshType")=="game-information"));if(information is null)return null;
        var metadata=(await api.ListAsync(information.Id,new Dictionary<string,string>(),ct)).SingleOrDefault(value=>value.Name.Equals("metadata.json",StringComparison.OrdinalIgnoreCase)||value.AppProperties.GetValueOrDefault("gshType")=="game-profile-metadata");if(metadata is null)return null;
        var profile=JsonSerializer.Deserialize<RemoteGameProfile>(await api.DownloadAsync(metadata.Id,ct),JsonOptions);RemoteGameProfileFiles.Validate(profile,gameId);return profile;
    }
    private static RemoteGameCatalogEntry ProfileEntry(RemoteGameProfile profile,string folder){var entry=new RemoteGameCatalogEntry{GameId=profile.GameId,Name=profile.Name,RemoteFolderId=folder};ApplyProfile(entry,profile);return entry;}
    private static void ApplyProfile(RemoteGameCatalogEntry entry,RemoteGameProfile profile){entry.MinimumReaderVersion="0.5.11";entry.Name=profile.Name;entry.SortName=profile.SortName;entry.ShortDescription=profile.ShortDescription;entry.Description=profile.Description;entry.Developer=profile.Developer;entry.Publisher=profile.Publisher;entry.ReleaseDate=profile.ReleaseDate;entry.Genres=[..profile.Genres];}
    private static string? FindPackage(string folder,string? id)=>string.IsNullOrWhiteSpace(id)||!Directory.Exists(folder)?null:Directory.EnumerateFiles(folder).FirstOrDefault(value=>Path.GetFileName(value).Equals(id+".gshpack",StringComparison.OrdinalIgnoreCase));
    private static async Task<RemoteSessionStatus> FileSessionAsync(string path,RemoteCloudState state,CancellationToken ct)
    {if(!File.Exists(path))return RemoteSessionStatus.None;try{return Session(JsonSerializer.Deserialize<SessionLease>(await File.ReadAllBytesAsync(path,ct),JsonOptions));}catch(JsonException){return RemoteSessionStatus.Interrupted;}}
    private static RemoteSessionStatus Session(SessionLease? lease)
    {if(lease is null)return RemoteSessionStatus.Interrupted;if(lease.ExpiresUtc<=DateTimeOffset.UtcNow||lease.StartedUtc<DateTimeOffset.UtcNow.AddDays(-1))return RemoteSessionStatus.Stale;return RemoteSessionStatus.ForeignDevice;}
    private static RemoteGameCatalogEntry Entry(string name,string folder,RemoteCloudState state,RemoteHistoryStatus history,RemoteSessionStatus session)=>new()
    {
        GameId=state.GameId,Name=name,RemoteFolderId=folder,SaveSets=[new(){SaveSetId=state.SaveSetId,CurrentCommitId=state.CurrentCommitId,CurrentPackageId=state.CurrentPackageId,PreviousCommitId=state.PreviousCommitId,PreviousPackageId=state.PreviousPackageId,CurrentAvailable=true,PreviousAvailable=history==RemoteHistoryStatus.Complete,HistoryStatus=history,SessionStatus=session,RemoteState="Available"}]
    };
    private static RemoteLibraryDiscovery Finish(List<RemoteGameCatalogEntry> games,List<RemoteDataReviewItem> review)
    {
        games=games.GroupBy(value=>value.GameId).Select(value=>value.OrderBy(item=>item.RemoteFolderId,StringComparer.Ordinal).First()).OrderBy(value=>value.GameId).ToList();
        var fingerprint=string.Join("|",games.SelectMany(game=>game.SaveSets.Select(set=>$"{game.GameId:N}:{set.SaveSetId:N}:{set.CurrentCommitId}:{set.CurrentPackageId}")));
        var operation=StableGuid("operation|"+fingerprint);var catalogId=StableGuid("catalog|"+fingerprint);
        var catalog=new RemoteLibraryCatalog{SchemaVersion=2,CatalogId=catalogId,OperationId=operation,Revision=games.Count,UpdatedUtc=DateTimeOffset.UnixEpoch,Games=games};
        return new(catalog,review,operation);
    }
    private static Guid StableGuid(string text){var bytes=SHA256.HashData(Encoding.UTF8.GetBytes(text));return new Guid(bytes.AsSpan(0,16));}
}

public sealed class RemoteRecoveryJournal(AppPaths paths) : IRemoteRecoveryJournal
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly ConcurrentDictionary<string,SemaphoreSlim> Gates=new(StringComparer.OrdinalIgnoreCase);
    private const string JournalFormat="SynCore.RemoteRecoveryJournal/1";
    public event Action<RecoveryOperation>? Changed;
    private string PathFor(Guid operationId) => Path.Combine(paths.RecoveryDirectory, "Journals", operationId.ToString("N") + ".json");

    public async Task<RecoveryOperation?> GetAsync(Guid operationId, CancellationToken ct = default)
    {
        var path=PathFor(operationId);var gate=Gates.GetOrAdd(path,_=>new(1,1));await gate.WaitAsync(ct);
        try{return await ReadConfirmedAsync(path,operationId,ct);}
        finally{gate.Release();}
    }

    public async Task<IReadOnlyList<RecoveryOperation>> ListAsync(CancellationToken ct=default)
    {
        var directory=Path.Combine(paths.RecoveryDirectory,"Journals");
        if(!Directory.Exists(directory))return [];
        var result=new List<RecoveryOperation>();
        var files=Directory.EnumerateFiles(directory,"*.json",SearchOption.TopDirectoryOnly)
            .Concat(Directory.EnumerateFiles(directory,"*.json.previous",SearchOption.TopDirectoryOnly).Select(value=>value[..^9]))
            .Concat(Directory.EnumerateFiles(directory,"*.json*.corrupt-*",SearchOption.TopDirectoryOnly).Select(value=>{var name=Path.GetFileName(value);return Path.Combine(directory,name[..(name.IndexOf(".json",StringComparison.OrdinalIgnoreCase)+5)]);}))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach(var file in files)
        {
            ct.ThrowIfCancellationRequested();
            if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file),"N",out var id))continue;
            var item=await GetAsync(id,ct);
            if(item is not null&&item.OperationId==id)result.Add(item);
        }
        return result;
    }

    public async Task SaveAsync(RecoveryOperation operation, CancellationToken ct = default)
    {
        Validate(operation,operation.OperationId);
        var path=PathFor(operation.OperationId);var gate=Gates.GetOrAdd(path,_=>new(1,1));await gate.WaitAsync(ct);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await using var processLock=await AcquireWriteLockAsync(path,ct);
            var existing=await ReadConfirmedAsync(path,operation.OperationId,ct);
            if(existing is not null&&!SameIdentity(existing,operation))throw new InvalidDataException("El journal de recuperación cambió de identidad o ruta; se conserva sin sobrescribir.");
            operation.UpdatedUtc=DateTimeOffset.UtcNow;
            var document=JsonNode.Parse(JsonSerializer.SerializeToUtf8Bytes(operation,JsonOptions))!.AsObject();document["JournalFormat"]=JournalFormat;
            document["DurableChecksum"]=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(document,JsonOptions)));var bytes=JsonSerializer.SerializeToUtf8Bytes(document,JsonOptions);
            var temp=path+".tmp";await WriteDurableAsync(temp,bytes,ct);
            var previous=path+".previous";
            var primaryCheckpoint=await ReadCandidateAsync(path,operation.OperationId,ct);var backupCheckpoint=await ReadCandidateAsync(previous,operation.OperationId,ct);
            foreach(var candidate in new[]{(Path:path,Valid:primaryCheckpoint.Value is not null&&(primaryCheckpoint.Versioned||!backupCheckpoint.Versioned)),(Path:previous,Valid:backupCheckpoint.Value is not null)})
                if(Exists(candidate.Path)&&!candidate.Valid)
                    File.Move(candidate.Path,candidate.Path+".corrupt-"+Guid.NewGuid().ToString("N"));
            if(Exists(path))File.Replace(temp,path,previous,true);
            else
            {
                // The first intent has two complete, flushed copies before Save returns.
                // A crash between them still leaves an identifiable committed checkpoint.
                if(!Exists(previous)){await WriteDurableAsync(previous+".tmp",bytes,ct);File.Move(previous+".tmp",previous);}
                File.Move(temp,path);
            }
        }
        finally{gate.Release();}
        try{Changed?.Invoke(operation);}catch{ /* Progress presentation cannot invalidate a durable journal write. */ }
    }

    private static async Task<RecoveryOperation?> ReadConfirmedAsync(string path,Guid id,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();var current=await ReadCandidateAsync(path,id,ct);var previous=await ReadCandidateAsync(path+".previous",id,ct);
        // A versioned backup proves that an unversioned primary is a downgrade, not
        // a legacy checkpoint. Missing/renamed markers cannot bypass its checksum.
        if(!current.Versioned&&previous.Versioned)current=(null,false);
        if(current.Value is not null&&previous.Value is not null&&!SameIdentity(current.Value,previous.Value))throw new InvalidDataException("Los checkpoints de recuperación tienen identidades distintas; no se elegirá uno silenciosamente.");
        if(current.Value is not null)return current.Value;if(previous.Value is not null)return previous.Value;
        var directory=Path.GetDirectoryName(path)!;
        if(Exists(path)||Exists(path+".previous")||Directory.Exists(directory)&&Directory.EnumerateFiles(directory,Path.GetFileName(path)+"*.corrupt-*").Any())
            throw new InvalidDataException("Journal de recuperación ilegible o de identidad inválida, sin checkpoint verificable. Se conservan los archivos y se bloquea la operación.");
        return null;
    }
    private static async Task<(RecoveryOperation? Value,bool Versioned)> ReadCandidateAsync(string path,Guid id,CancellationToken ct)
    {
        var versioned=false;
        try
        {
            if(!Exists(path))return(null,false);
            if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Journal de recuperación enlazado.");
            var document=JsonNode.Parse(await File.ReadAllBytesAsync(path,ct)) as JsonObject??throw new InvalidDataException("Journal de recuperación vacío.");
            versioned=document.ContainsKey("JournalFormat")||document.ContainsKey("DurableChecksum");
            if(versioned)
            {
                if(document["JournalFormat"]?.GetValue<string>()!=JournalFormat||!document.TryGetPropertyValue("DurableChecksum",out var checksum))throw new InvalidDataException("Formato del journal de recuperación inválido.");
                var expected=checksum?.GetValue<string>();document.Remove("DurableChecksum");
                if(expected is null||expected!=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(document,JsonOptions))))throw new InvalidDataException("Checksum de recuperación inválido.");
            }
            var operation=document.Deserialize<RecoveryOperation>(JsonOptions)??throw new InvalidDataException("Journal de recuperación vacío.");
            Validate(operation,id);return(operation,versioned);
        }
        catch(Exception ex)when(ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException or InvalidOperationException or FormatException){return(null,versioned);}
    }
    private static void Validate(RecoveryOperation operation,Guid id)
    {
        if(id==Guid.Empty||operation.OperationId!=id||operation.GameId==Guid.Empty||operation.DeviceId==Guid.Empty||!Enum.IsDefined(operation.Stage)||!Enum.IsDefined(operation.Choice))
            throw new InvalidDataException("Identidad o estado del journal de recuperación inválidos.");
    }
    private static bool SameIdentity(RecoveryOperation left,RecoveryOperation right)=>left.GameId==right.GameId&&left.DeviceId==right.DeviceId&&left.Choice==right.Choice
        &&(string.IsNullOrWhiteSpace(left.OriginalSavePath)||string.IsNullOrWhiteSpace(right.OriginalSavePath)||Path.TrimEndingDirectorySeparator(Path.GetFullPath(left.OriginalSavePath)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(right.OriginalSavePath)),StringComparison.OrdinalIgnoreCase));
    private static bool Exists(string path)
    {
        try{File.GetAttributes(path);return true;}
        catch(Exception ex)when(ex is FileNotFoundException or DirectoryNotFoundException){return false;}
    }
    private static async Task WriteDurableAsync(string path,byte[] bytes,CancellationToken ct)
    {
        await using var stream=new FileStream(path,FileMode.Create,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous|FileOptions.WriteThrough);
        await stream.WriteAsync(bytes,ct);await stream.FlushAsync(ct);stream.Flush(true);
    }
    private static async Task<FileStream> AcquireWriteLockAsync(string path,CancellationToken ct)
    {
        while(true)
        {
            ct.ThrowIfCancellationRequested();
            try{return new FileStream(path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
            catch(IOException ex)when((ex.HResult&0xffff) is 32 or 33){await Task.Delay(25,ct);}
        }
    }
}

public sealed class RemoteLibraryService(
    IRemoteLibraryCatalogStore store,
    IGameRepository games,
    IGameInstallationRepository installations,
    ICloudStateRepository cloud,
    AppPaths paths,
    IAuditTrailService? audit=null,
    RemoteLifecycleCoordinator? lifecycle=null,
    IGameSessionRepository? sessions=null,
    ISaveProfileRepository? profiles=null,
    ScraperCredentialSyncService? scraperCredentials=null) : IRemoteLibraryService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private string CachePath => Path.Combine(paths.RemoteLibraryDirectory, "catalog-cache.json");
    private string PendingKnownSavePathsPath => Path.Combine(paths.RemoteLibraryDirectory,"known-save-paths-pending.json");
    private string ProfilesPath => Path.Combine(paths.RemoteLibraryDirectory,"GameProfiles");
    private readonly RemoteLifecycleCoordinator lifecycle=lifecycle??RemoteLifecycleCoordinator.Shared;
    private readonly SemaphoreSlim knownSavePathsLocalGate=new(1,1);
    private readonly object knownSavePathsWorkerGate=new();
    private Task? knownSavePathsWorker;

    private sealed class PendingKnownSavePathsState
    {
        public List<PendingKnownSavePathsUpdate> Updates{get;set;}=[];
    }

    private sealed class PendingKnownSavePathsUpdate
    {
        public Guid GameId{get;set;}
        public Guid OperationId{get;set;}
        public DateTimeOffset UpdatedUtc{get;set;}
        public List<RemoteKnownSavePath> Paths{get;set;}=[];
    }

    public async Task<RemoteCatalogResult> SynchronizeAsync(CancellationToken ct = default)
    {
        if(scraperCredentials is not null)
        {
            try { await scraperCredentials.RestoreMissingAsync(ct);if(scraperCredentials.HasLocalConsent)await scraperCredentials.PublishAsync(ct); }
            catch(OperationCanceledException) when(ct.IsCancellationRequested) { throw; }
            catch(Exception ex)
            {
                if(audit is not null)try { await audit.AppendAsync(new AuditEntry{EventType="ScraperCredentialSync",Operation="RestoreMissing",Result="Deferred",Message="No se pudieron recuperar las claves opcionales de scrapers: "+ex.GetType().Name},ct); } catch { }
            }
        }
        await lifecycle.Gate.WaitAsync(ct);
        try
        {
        await FlushPendingProfilesAsync(ct);
        await FlushPendingKnownSavePathsCoreAsync(ct);
        RemoteLibraryCatalog? remote;
        try { remote=await store.ReadAsync(ct); }
        catch(InvalidDataException) { remote=null; }
        if (remote is null || (remote.Games.Count==0&&remote.DeletedGames is null))
        {
            var discovery=await store.DiscoverAsync(ct);
            if((await games.GetAllAsync(ct)).Any(value=>value.LibraryStateSyncPending))
            {
                var pendingCatalog=await BuildLocalCatalogAsync(discovery.OperationId,ct);foreach(var discovered in discovery.Catalog.Games){var localEntry=pendingCatalog.Games.FirstOrDefault(value=>value.GameId==discovered.GameId);if(localEntry is null)pendingCatalog.Games.Add(discovered);else MergeCatalogEntry(localEntry,discovered);}await store.PublishAsync(pendingCatalog,ct);await MarkLifecyclePublishedAsync(pendingCatalog,ct);await CacheAsync(pendingCatalog,ct);var visibleItems=discovery.Items.Where(item=>!item.GameId.HasValue||pendingCatalog.Games.FirstOrDefault(value=>value.GameId==item.GameId.Value)?.IsRemovedFromLibrary!=true).ToArray();discovery=new RemoteLibraryDiscovery(pendingCatalog,visibleItems,discovery.OperationId);
            }
            if(discovery.ValidGames>0)
            {
                if((await games.GetAllAsync(ct)).Count==0&&discovery.Catalog.Games.Any(value=>value.MinimumReaderVersion=="0.5.11"))
                {
                    await store.PublishAsync(discovery.Catalog,ct);
                    var recovered=await ImportAsync(discovery.Catalog,ct);
                    await CacheAsync(discovery.Catalog,ct);
                    return recovered with{Message=RecoveryMessage(recovered.Imported),Catalog=discovery.Catalog,RequiresRecoveryConfirmation=false,Discovery=discovery};
                }
                return new(true,$"Hemos encontrado {discovery.ValidGames} juego{(discovery.ValidGames==1?"":"s")} recuperable{(discovery.ValidGames==1?"":"s")}.",discovery.Catalog,0,0,true,discovery);
            }
            if(discovery.Incomplete>0)return new(false,"Hay datos remotos incompletos. Puedes revisarlos en Opciones avanzadas.",discovery.Catalog,0,0,false,discovery);
            var local = await BuildLocalCatalogAsync(Guid.NewGuid(), ct);
            if (local.Games.Count == 0) return new(true, "No hay juegos guardados en esta cuenta.", local,Discovery:discovery);
            await store.PublishAsync(local, ct);
            await MarkLifecyclePublishedAsync(local,ct);
            await CacheAsync(local, ct);
            await PublishMissingProfilesAsync(ct);
            return new(true, "Biblioteca publicada por primera vez.", local, 0, local.Games.Count(value=>!value.IsRemovedFromLibrary));
        }
        var imported = await ImportAsync(remote, ct);
        await PublishMissingProfilesAsync(ct);
        var merged = await BuildLocalCatalogAsync(Guid.NewGuid(), ct);
        FileRemoteLibraryCatalogStore.PreserveDeletions(merged,remote);
        var remotelyDeleted=(await games.GetAllAsync(ct)).Where(value=>value.RemoteContentDeletedUtc is not null||value.RemoteDeletePending).Select(value=>value.Id).ToHashSet();
        merged.CatalogId = remote.CatalogId;
        foreach (var remoteGame in remote.Games)
        {
            if(remotelyDeleted.Contains(remoteGame.GameId))continue;
            var localGame = merged.Games.FirstOrDefault(local => local.GameId == remoteGame.GameId);
            if (localGame is null) merged.Games.Add(remoteGame);
            else MergeCatalogEntry(localGame, remoteGame);
        }
        if(FileRemoteLibraryCatalogStore.ContentHash(merged)==FileRemoteLibraryCatalogStore.ContentHash(remote))
        {
            await MarkLifecyclePublishedAsync(remote,ct);await CacheAsync(remote,ct);
            return imported with { Message = imported.Imported>0?RecoveryMessage(imported.Imported):"Biblioteca de Google Drive actualizada.", Catalog = remote };
        }
        merged.Revision = Math.Max(remote.Revision, merged.Revision) + 1;
        await store.PublishAsync(merged, ct);
        await MarkLifecyclePublishedAsync(merged,ct);
        await CacheAsync(merged, ct);
        return imported with { Message = imported.Imported>0?RecoveryMessage(imported.Imported):"Biblioteca de Google Drive actualizada.", Catalog = merged };
        }
        finally{lifecycle.Gate.Release();}
    }

    public async Task<RemoteCatalogResult> ConfirmRecoveryAsync(Guid operationId,CancellationToken ct=default)
    {
        RemoteLibraryCatalog? existing;try{existing=await store.ReadAsync(ct);}catch(InvalidDataException){existing=null;}
        if(existing is not null)
        {
            var already=await ImportAsync(existing,ct);
            return already with{Message="Hemos recuperado tu biblioteca.",Catalog=existing};
        }
        var discovery=await store.DiscoverAsync(ct);
        if(discovery.OperationId!=operationId||discovery.ValidGames==0)throw new InvalidOperationException("La vista previa remota ha cambiado; vuelve a revisarla.");
        await store.PublishAsync(discovery.Catalog,ct);
        var verified=await store.ReadAsync(ct)??throw new IOException("Drive no devolvió el catálogo reconstruido.");
        if(FileRemoteLibraryCatalogStore.CatalogHash(verified)!=FileRemoteLibraryCatalogStore.CatalogHash(discovery.Catalog))throw new InvalidDataException("El catálogo reconstruido no supera la verificación.");
        var imported=await ImportAsync(verified,ct);
        if(audit is not null)await audit.AppendAsync(new AuditEntry{EventType="RemoteLibraryRebuilt",Operation="ConfirmRemoteLibraryRecovery",Result="Completed",Message=$"Catálogo remoto reconstruido con {verified.Games.Count} juego(s), tras confirmación explícita.",CorrelationId=operationId},ct);
        return imported with{Message="Hemos recuperado tu biblioteca.",Catalog=verified};
    }

    public Task<RemoteLibraryDiscovery> ReviewRemoteDataAsync(CancellationToken ct=default)=>store.DiscoverAsync(ct);

    public async Task<RemoteLibraryCatalog> BuildLocalCatalogAsync(Guid operationId, CancellationToken ct = default)
    {
        var allGames = await games.GetAllAsync(ct);
        var allInstallations = await installations.GetAllAsync(ct);
        var allSets = await cloud.GetSaveSetsAsync(ct);
        var allSessions=sessions is null?Array.Empty<GameSession>():await sessions.GetAllAsync(ct);
        var allProfiles=profiles is null?Array.Empty<SaveProfile>():await profiles.GetAllAsync(ct);
        var catalog = new RemoteLibraryCatalog { OperationId = operationId, Revision = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), UpdatedUtc = DateTimeOffset.UtcNow };
        foreach(var deleted in allGames.Where(value=>value.RemoteContentDeletedUtc.HasValue))
            (catalog.DeletedGames??=new())[deleted.Id]=deleted.RemoteContentDeletedUtc!.Value;
        foreach (var game in allGames.Where(value=>value.RemoteContentDeletedUtc is null&&!value.RemoteDeletePending))
        {
            var install=allInstallations.Where(value=>value.GameId==game.Id).OrderByDescending(value=>value.LastVerifiedUtc).FirstOrDefault();
            var sets = allSets.Where(value => value.GameId == game.Id).ToArray();
            var confirmedSet=sets.Where(value=>value.HasValidLocalCopy&&value.PathMigrationOperationId is null&&value.State==CloudEngineState.Synced)
                .OrderByDescending(value=>value.UpdatedUtc).FirstOrDefault();
            var confirmedPath=confirmedSet?.Sources.Where(value=>value.Verified&&!string.IsNullOrWhiteSpace(value.OriginalPath))
                .Select(value=>value.OriginalPath).FirstOrDefault();
            var confirmedProfile=allProfiles.Where(value=>value.GameId==game.Id&&value.DeviceId==confirmedSet?.DeviceId
                &&value.LastPathConfirmedUtc.HasValue&&string.Equals(value.NormalizedPath,confirmedPath,StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(value=>value.LastPathConfirmedUtc).FirstOrDefault();
            if(confirmedProfile is null)confirmedPath=null;
            var completedSessions=allSessions.Where(value=>value.GameId==game.Id&&value.PlayTimeApplied&&value.EndUtc.HasValue&&value.Duration>TimeSpan.Zero).GroupBy(value=>value.Id).Select(group=>group.OrderByDescending(value=>value.Duration).First()).ToArray();
            var sessionTicks=completedSessions.Sum(value=>Math.Max(0,value.Duration.Ticks));var totalTicks=Math.Max(0,(game.TrackedPlayTime+game.ImportedPlayTime).Ticks);var unattributed=Math.Max(0,totalTicks-sessionTicks);
            var entry = new RemoteGameCatalogEntry
            {
                GameId = game.Id, AntiUacRequired = install is {IsInstalled:true} ? install.ForceAntiUac || !string.IsNullOrWhiteSpace(install.AntiUacRuleSignature) : game.AntiUacRequired, AntiUacRequirementUpdatedUtc=game.AntiUacRequirementUpdatedUtc??install?.AntiUacConfiguredUtc, IsRemovedFromLibrary=game.IsRemovedFromLibrary,LibraryStateUpdatedUtc=game.LibraryStateUpdatedUtc,Name = game.Name, SortName = game.SortName, ShortDescription = game.ShortDescription, Description = game.Description,
                Arguments = null, MainProcessName = install?.MainProcessName ?? game.MainProcessName, KnownExecutables = [], LastKnownExecutablePathHint = confirmedProfile is not null&&install is {IsInstalled:true,ExecutableExists:true}?install.ExecutablePath:null, LastKnownSavePathHint = confirmedPath, LastKnownSavePathPortable=PortableSavePath.TryNormalize(confirmedPath),LastKnownSavePathConfirmedUtc=confirmedProfile?.LastPathConfirmedUtc,
                Categories = [.. game.Categories], Genres = [.. game.Genres], Developer = game.Developer, Publisher = game.Publisher, ReleaseDate = game.ReleaseDate,
                UsageSchemaVersion=1,UnattributedPlayTimeTicks=unattributed,PlaySessions=completedSessions.Select(value=>new RemotePlaySessionEntry{SessionId=value.Id,StartUtc=value.StartUtc,EndUtc=value.EndUtc!.Value,DurationTicks=value.Duration.Ticks,Status=value.Status.ToString()}).ToList(),TotalSessionCount=completedSessions.Length,
                TotalPlayTimeTicks = unattributed+sessionTicks, LastPlayedUtc = completedSessions.Select(value=>value.EndUtc).Append(game.LastPlayedUtc).Max()
            };
            entry.KnownSavePaths=KnownPortablePaths(game,allProfiles.Where(value=>value.GameId==game.Id));
            foreach (var set in sets)
            {
                entry.SaveSets.Add(new()
                {
                    SaveSetId = set.Id, Name = "Partida principal", LastKnownSavePathHint = set==confirmedSet?confirmedPath:null,
                    CurrentCommitId = set.CurrentCommitId, CurrentPackageId = set.CurrentPackageId, PreviousPackageId = set.PreviousPackageId,
                    RemoteState = set.State.ToString()
                });
            }
            catalog.Games.Add(entry);
        }
        return catalog;
    }

    public async Task<RemoteCatalogResult> ImportAsync(RemoteLibraryCatalog catalog, CancellationToken ct = default)
    {
        catalog = FileRemoteLibraryCatalogStore.Normalize(catalog) ?? throw new InvalidDataException("Catálogo remoto vacío.");
        var existing = (await games.GetAllAsync(ct)).ToDictionary(value => value.Id);
        await ApplyDeletionMarkersAsync(catalog,ct);
        var imported = 0;
        foreach (var entry in catalog.Games)
        {
            if (existing.ContainsKey(entry.GameId))
            {
                // Read again: the card may have been edited while earlier cards were downloading.
                if(await games.GetAsync(entry.GameId,ct) is not {} current)continue;
                if(current.RemoteContentDeletedUtc is not null)continue;
                if(current.RemoteDeletePending)continue;
                var localUnattributed=await LocalUnattributedAsync(current,ct);await ImportPlaySessionsAsync(entry,ct);
                ApplyLifecycle(current,entry,catalog.UpdatedUtc);
                MergePortable(current, entry, false);
                await ApplyUsageAsync(current,entry,localUnattributed,ct);
                if(!await RestoreImportedProfileAsync(current,ct))continue;
                await games.UpsertAsync(current, ct);
                if(!entry.IsRemovedFromLibrary)await ImportRemoteSaveStateAsync(entry,ct);
                continue;
            }
            var game = new Game { Id = entry.GameId, CreatedUtc = catalog.UpdatedUtc };
            await ImportPlaySessionsAsync(entry,ct);
            ApplyLifecycle(game,entry,catalog.UpdatedUtc);
            MergePortable(game, entry, true);
            await ApplyUsageAsync(game,entry,0,ct);
            await RestoreImportedProfileAsync(game,ct);
            await games.UpsertAsync(game, ct);
            if(!entry.IsRemovedFromLibrary)await ImportRemoteSaveStateAsync(entry,ct);
            if(!entry.IsRemovedFromLibrary)imported++;
        }
        await CacheAsync(catalog, ct);
        return new(true, "Catálogo importado sin duplicar juegos.", catalog, imported, catalog.Games.Count(value=>!value.IsRemovedFromLibrary) - imported);
    }

    public async Task<IReadOnlyList<Guid>> ApplyRemoteDeletionsAsync(CancellationToken ct=default)
    {
        await lifecycle.Gate.WaitAsync(ct);
        try
        {
            var catalog=await store.ReadAsync(ct);
            return catalog is null?[]:await ApplyDeletionMarkersAsync(catalog,ct);
        }
        finally{lifecycle.Gate.Release();}
    }

    private async Task<IReadOnlyList<Guid>> ApplyDeletionMarkersAsync(RemoteLibraryCatalog catalog,CancellationToken ct)
    {
        var changed=new List<Guid>();
        if(catalog.DeletedGames is null)return changed;
        foreach(var (id,deletedUtc) in catalog.DeletedGames)
        {
            var game=await games.GetAsync(id,ct);
            if(game is null||game.RemoteContentDeletedUtc.HasValue||game.RemoteDeletePending)continue;
            game.IsRemovedFromLibrary=true;
            game.LibraryStateUpdatedUtc=deletedUtc;
            game.LibraryStateSyncPending=false;
            game.RemoteContentDeletedUtc=deletedUtc;
            game.RemoteDeleteError=null;
            await games.UpsertAsync(game,ct);
            changed.Add(id);
        }
        return changed;
    }

    private async Task ImportRemoteSaveStateAsync(RemoteGameCatalogEntry entry,CancellationToken ct)
    {
        foreach(var remote in entry.SaveSets.Where(value=>value.SaveSetId!=Guid.Empty))
        {
            if(await cloud.GetSaveSetAsync(entry.GameId,paths.CurrentDeviceId,ct) is not null)continue;
            await cloud.UpsertSaveSetAsync(new GameSaveSet
            {
                Id=remote.SaveSetId,GameId=entry.GameId,DeviceId=paths.CurrentDeviceId,
                State=CloudEngineState.Uninitialized,RemoteProtocolVersion=RemoteProtocolVersion.ResilientPackageV2,
                CurrentCommitId=remote.CurrentCommitId,CurrentPackageId=remote.CurrentPackageId,
                PreviousPackageId=remote.PreviousPackageId,BaseCommitId=null,HasValidLocalCopy=false,Sources=[]
            },ct);
        }
    }

    private static List<RemoteKnownSavePath> KnownPortablePaths(Game game,IEnumerable<SaveProfile> profiles)
    {
        var values=new List<RemoteKnownSavePath>();
        foreach(var profile in profiles)
        {
            var portable=PortableSavePath.TryNormalize(profile.OriginalPathTemplate)??PortableSavePath.TryNormalize(profile.NormalizedPath);
            if(portable is not null)values.Add(new(){PortablePath=portable,Source=profile.DetectionSource??"Confirmada por el usuario",UpdatedUtc=profile.ModifiedUtc});
        }
        return PortableSavePath.Deduplicate(values);
    }

    private async Task ImportPlaySessionsAsync(RemoteGameCatalogEntry entry,CancellationToken ct)
    {
        if(sessions is null||entry.UsageSchemaVersion<1)return;
        foreach(var remote in entry.PlaySessions)
        {
            if(await sessions.GetAsync(remote.SessionId,ct) is not null)continue;
            if(!Enum.TryParse<GameSessionStatus>(remote.Status,true,out var status))status=GameSessionStatus.Completed;
            await sessions.UpsertAsync(new GameSession{Id=remote.SessionId,GameId=entry.GameId,DeviceId=Guid.Empty,StartUtc=remote.StartUtc,EndUtc=remote.EndUtc,LastHeartbeatUtc=remote.EndUtc,Duration=TimeSpan.FromTicks(remote.DurationTicks),Status=status,CompletedNormally=status==GameSessionStatus.Completed,EndReason="ImportedRemoteUsage",PlayTimeApplied=true},ct);
        }
    }

    private async Task<long> LocalUnattributedAsync(Game game,CancellationToken ct)
    {
        if(sessions is null)return Math.Max(0,(game.TrackedPlayTime+game.ImportedPlayTime).Ticks);
        var tracked=(await sessions.GetAllAsync(ct)).Where(value=>value.GameId==game.Id&&value.PlayTimeApplied&&value.EndUtc.HasValue&&value.Duration>TimeSpan.Zero).GroupBy(value=>value.Id).Sum(group=>Math.Max(0,group.OrderByDescending(value=>value.Duration).First().Duration.Ticks));return Math.Max(0,(game.TrackedPlayTime+game.ImportedPlayTime).Ticks-tracked);
    }

    private async Task ApplyUsageAsync(Game game,RemoteGameCatalogEntry entry,long localUnattributed,CancellationToken ct)
    {
        if(entry.UsageSchemaVersion<1){var localTotal=game.TrackedPlayTime+game.ImportedPlayTime;var remoteTotal=TimeSpan.FromTicks(Math.Max(0,entry.TotalPlayTimeTicks));if(remoteTotal>localTotal)game.ImportedPlayTime+=remoteTotal-localTotal;if(entry.LastPlayedUtc.HasValue&&(!game.LastPlayedUtc.HasValue||entry.LastPlayedUtc>game.LastPlayedUtc))game.LastPlayedUtc=entry.LastPlayedUtc;return;}
        var values=sessions is null?entry.PlaySessions:(await sessions.GetAllAsync(ct)).Where(value=>value.GameId==game.Id&&value.PlayTimeApplied&&value.EndUtc.HasValue&&value.Duration>TimeSpan.Zero).Select(value=>new RemotePlaySessionEntry{SessionId=value.Id,StartUtc=value.StartUtc,EndUtc=value.EndUtc!.Value,DurationTicks=value.Duration.Ticks,Status=value.Status.ToString()}).ToList();var unique=values.GroupBy(value=>value.SessionId).Select(group=>group.OrderByDescending(value=>value.DurationTicks).First()).ToArray();game.TrackedPlayTime=TimeSpan.FromTicks(unique.Sum(value=>Math.Max(0,value.DurationTicks)));game.ImportedPlayTime=TimeSpan.FromTicks(Math.Max(localUnattributed,entry.UnattributedPlayTimeTicks));game.TotalSessionCount=unique.Length;var last=unique.Select(value=>(DateTimeOffset?)value.EndUtc).Append(entry.LastPlayedUtc).Max();if(last.HasValue)game.LastPlayedUtc=last;
    }

    private static string RecoveryMessage(int count)=>count==1?"Se ha recuperado 1 juego de Google Drive":$"Se han recuperado {count} juegos de Google Drive";

    public async Task<RemoteGameCatalogEntry?> GetRemoteGameAsync(Guid gameId, CancellationToken ct = default)
    {
        RemoteGameCatalogEntry? result=null;
        if(File.Exists(CachePath))
        {
            await using var stream = new FileStream(CachePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous);
            var catalog = FileRemoteLibraryCatalogStore.Normalize(await JsonSerializer.DeserializeAsync<RemoteLibraryCatalog>(stream, JsonOptions, ct));
            result=catalog?.Games.FirstOrDefault(value=>value.GameId==gameId);
        }
        var pending=(await ReadPendingKnownSavePathsAsync(ct)).Updates.LastOrDefault(value=>value.GameId==gameId);
        if(pending is null)return result;
        if(result is null)
        {
            var local=await games.GetAsync(gameId,ct);if(local is null)return null;
            result=new RemoteGameCatalogEntry{GameId=gameId,Name=local.Name,SortName=local.SortName};
        }
        result.KnownSavePaths=CloneKnownSavePaths(pending.Paths);
        return result;
    }

    public async Task UpdateKnownSavePathsAsync(Guid gameId,IReadOnlyList<RemoteKnownSavePath> knownPaths,CancellationToken ct=default)
    {
        if(await games.GetAsync(gameId,ct) is null)throw new KeyNotFoundException("El juego ya no existe en la biblioteca local.");
        var normalized=PortableSavePath.Deduplicate(knownPaths.Select(value=>new RemoteKnownSavePath{PortablePath=value.PortablePath,Source=string.IsNullOrWhiteSpace(value.Source)?"Editada por el usuario":value.Source,Variant=value.Variant,UpdatedUtc=DateTimeOffset.UtcNow}));
        await knownSavePathsLocalGate.WaitAsync(ct);
        try
        {
            var pending=await ReadPendingKnownSavePathsUnsafeAsync(ct);pending.Updates.RemoveAll(value=>value.GameId==gameId);pending.Updates.Add(new PendingKnownSavePathsUpdate{GameId=gameId,OperationId=Guid.NewGuid(),UpdatedUtc=DateTimeOffset.UtcNow,Paths=CloneKnownSavePaths(normalized)});await WritePendingKnownSavePathsUnsafeAsync(pending,ct);
        }
        finally{knownSavePathsLocalGate.Release();}
        QueuePendingKnownSavePathsPublish();
    }

    private void QueuePendingKnownSavePathsPublish()
    {
        lock(knownSavePathsWorkerGate)
        {
            if(knownSavePathsWorker is {IsCompleted:false})return;
            knownSavePathsWorker=PublishPendingKnownSavePathsInBackgroundAsync();
        }
    }

    private async Task PublishPendingKnownSavePathsInBackgroundAsync()
    {
        try
        {
            await lifecycle.Gate.WaitAsync();
            try{await FlushPendingKnownSavePathsCoreAsync(CancellationToken.None);}
            finally{lifecycle.Gate.Release();}
        }
        catch(Exception ex){System.Diagnostics.Trace.TraceWarning("No se pudieron publicar todavía las rutas conocidas: {0}",ex.Message);}
    }

    private async Task FlushPendingKnownSavePathsCoreAsync(CancellationToken ct)
    {
        while(true)
        {
            PendingKnownSavePathsUpdate[] snapshot;
            await knownSavePathsLocalGate.WaitAsync(ct);
            try{snapshot=(await ReadPendingKnownSavePathsUnsafeAsync(ct)).Updates.Select(ClonePendingKnownSavePaths).ToArray();}
            finally{knownSavePathsLocalGate.Release();}
            if(snapshot.Length==0)return;
            var catalog=await store.ReadAsync(ct)??await BuildLocalCatalogAsync(Guid.NewGuid(),ct);
            foreach(var pending in snapshot)
            {
                var game=catalog.Games.FirstOrDefault(value=>value.GameId==pending.GameId);
                if(game is null)
                {
                    var localCatalog=await BuildLocalCatalogAsync(Guid.NewGuid(),ct);game=localCatalog.Games.FirstOrDefault(value=>value.GameId==pending.GameId)??throw new KeyNotFoundException("El juego ya no existe en la biblioteca local.");catalog.Games.Add(game);
                }
                game.KnownSavePaths=CloneKnownSavePaths(pending.Paths);
            }
            catalog.Revision++;catalog.UpdatedUtc=DateTimeOffset.UtcNow;await store.PublishAsync(catalog,ct);await CacheAsync(catalog,ct);
            await knownSavePathsLocalGate.WaitAsync(ct);
            try
            {
                var current=await ReadPendingKnownSavePathsUnsafeAsync(ct);current.Updates.RemoveAll(value=>snapshot.Any(sent=>sent.GameId==value.GameId&&sent.OperationId==value.OperationId));await WritePendingKnownSavePathsUnsafeAsync(current,ct);
            }
            finally{knownSavePathsLocalGate.Release();}
        }
    }

    private async Task<PendingKnownSavePathsState> ReadPendingKnownSavePathsAsync(CancellationToken ct)
    {
        await knownSavePathsLocalGate.WaitAsync(ct);try{return await ReadPendingKnownSavePathsUnsafeAsync(ct);}finally{knownSavePathsLocalGate.Release();}
    }

    private async Task<PendingKnownSavePathsState> ReadPendingKnownSavePathsUnsafeAsync(CancellationToken ct)
    {
        if(!File.Exists(PendingKnownSavePathsPath))return new();
        await using var stream=new FileStream(PendingKnownSavePathsPath,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous);return await JsonSerializer.DeserializeAsync<PendingKnownSavePathsState>(stream,JsonOptions,ct)??throw new InvalidDataException("El estado local pendiente de rutas conocidas no es válido.");
    }

    private async Task WritePendingKnownSavePathsUnsafeAsync(PendingKnownSavePathsState state,CancellationToken ct)
    {
        Directory.CreateDirectory(paths.RemoteLibraryDirectory);var temp=PendingKnownSavePathsPath+".tmp";await File.WriteAllBytesAsync(temp,JsonSerializer.SerializeToUtf8Bytes(state,JsonOptions),ct);File.Move(temp,PendingKnownSavePathsPath,true);
    }

    private static List<RemoteKnownSavePath> CloneKnownSavePaths(IEnumerable<RemoteKnownSavePath> values)=>values.Select(value=>new RemoteKnownSavePath{PortablePath=value.PortablePath,Source=value.Source,Variant=value.Variant,UpdatedUtc=value.UpdatedUtc}).ToList();
    private static PendingKnownSavePathsUpdate ClonePendingKnownSavePaths(PendingKnownSavePathsUpdate value)=>new(){GameId=value.GameId,OperationId=value.OperationId,UpdatedUtc=value.UpdatedUtc,Paths=CloneKnownSavePaths(value.Paths)};

    public async Task SaveGameProfileAsync(Game game,CancellationToken ct=default)
    {
        var directory=ProfilePath(game.Id);Directory.CreateDirectory(directory);
        var profile=new RemoteGameProfile{GameId=game.Id,UpdatedUtc=DateTimeOffset.UtcNow,Name=game.Name,SortName=game.SortName,ShortDescription=game.ShortDescription,Description=game.Description,Developer=game.Developer,Publisher=game.Publisher,ReleaseDate=game.ReleaseDate,Platforms=[..game.Platforms],Genres=[..game.Genres],Provider=game.MetadataProviderId,ExternalId=game.MetadataExternalId,UserEditedFields=new(game.UserEditedMetadataFields,StringComparer.OrdinalIgnoreCase)};
        profile.Icon=await CacheImageAsync(game.IconPath,"icon",directory,ct);profile.Cover=await CacheImageAsync(game.CoverPath,"cover",directory,ct);profile.Background=await CacheImageAsync(game.BackgroundPath,"background",directory,ct);
        await WriteLocalProfileAsync(profile,directory,ct);await File.WriteAllTextAsync(Path.Combine(directory,"pending-upload"),profile.UpdatedUtc.ToString("O"),ct);
    }

    public async Task<bool> RestoreGameProfileAsync(Game game,CancellationToken ct=default)
    {
        RemoteGameProfile? profile=null;var target=ProfilePath(game.Id);Directory.CreateDirectory(target);
        if(store is IRemoteGameProfileStore profiles)try{profile=await profiles.ReadProfileAsync(game.Id,target,ct);}catch(Exception ex)when(ex is IOException or InvalidOperationException or GoogleDriveApiException){profile=null;}
            if(profile is null){var local=Path.Combine(ProfilePath(game.Id),"metadata.json");if(File.Exists(local))profile=JsonSerializer.Deserialize<RemoteGameProfile>(await File.ReadAllBytesAsync(local,ct),JsonOptions);}
        if(profile is null)return false;RemoteGameProfileFiles.Validate(profile,game.Id);ApplyProfile(game,profile,target,target);return true;
    }

    public async Task ForgetDeletedGameAsync(Guid gameId,CancellationToken ct=default)
    {
        var directory=ProfilePath(gameId);if(Directory.Exists(directory))Directory.Delete(directory,true);
        if(!File.Exists(CachePath))return;
        var catalog=JsonSerializer.Deserialize<RemoteLibraryCatalog>(await File.ReadAllBytesAsync(CachePath,ct),JsonOptions);if(catalog is null)return;
        if(catalog.Games.RemoveAll(value=>value.GameId==gameId)==0)return;
        await CacheAsync(catalog,ct);
    }

    private async Task FlushPendingProfilesAsync(CancellationToken ct)
    {
        if(store is not IRemoteGameProfileStore profiles||!Directory.Exists(ProfilesPath))return;
        var blocked=(await games.GetAllAsync(ct)).Where(value=>value.RemoteDeletePending||value.RemoteContentDeletedUtc is not null).Select(value=>value.Id).ToHashSet();
        foreach(var pending in Directory.EnumerateFiles(ProfilesPath,"pending-upload",SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();var directory=Path.GetDirectoryName(pending)!;var metadata=Path.Combine(directory,"metadata.json");if(!File.Exists(metadata))continue;
            // The marker stays after a failure, so the card is retried on the next synchronization.
            try{var profile=JsonSerializer.Deserialize<RemoteGameProfile>(await File.ReadAllBytesAsync(metadata,ct),JsonOptions);RemoteGameProfileFiles.Validate(profile,profile?.GameId??Guid.Empty);if(blocked.Contains(profile!.GameId))continue;await profiles.PublishProfileAsync(profile,directory,ct);File.Delete(pending);}
            catch(Exception ex)when(IsProfileFailure(ex)){await ReportProfileFailureAsync(Path.GetFileName(directory),"Upload",ex,ct);}
        }
    }

    // Returns false when the player saved this card while it was downloading: their copy must stay as saved.
    private async Task<bool> RestoreImportedProfileAsync(Game game,CancellationToken ct)
    {
        // A card still waiting to upload is newer than the Drive copy, which must not replace it.
        var pending=Path.Combine(ProfilePath(game.Id),"pending-upload");
        if(File.Exists(pending))return true;
        try{await RestoreGameProfileAsync(game,ct);}
        catch(Exception ex)when(IsProfileFailure(ex)){await ReportProfileFailureAsync(game.Id.ToString("N"),"Download",ex,ct);}
        return !File.Exists(pending);
    }

    // Cards with artwork but no profile were never uploaded, so no other PC could receive their images.
    // A profile that already exists in Drive is never replaced here.
    private async Task PublishMissingProfilesAsync(CancellationToken ct)
    {
        if(store is not IRemoteGameProfileStore profiles)return;
        static bool HasFile(string? path)=>!string.IsNullOrWhiteSpace(path)&&File.Exists(path);
        var created=false;
        foreach(var game in await games.GetAllAsync(ct))
        {
            if(game.IsRemovedFromLibrary||game.RemoteDeletePending||game.RemoteContentDeletedUtc is not null)continue;
            if(!HasFile(game.IconPath)&&!HasFile(game.CoverPath)&&!HasFile(game.BackgroundPath))continue;
            var directory=ProfilePath(game.Id);
            if(File.Exists(Path.Combine(directory,"metadata.json")))continue;
            try
            {
                if(await profiles.ReadProfileAsync(game.Id,directory,ct) is not null)continue;
                await SaveGameProfileAsync(game,ct);created=true;
            }
            catch(Exception ex)when(IsProfileFailure(ex)){await ReportProfileFailureAsync(game.Id.ToString("N"),"Create",ex,ct);}
        }
        if(created)await FlushPendingProfilesAsync(ct);
    }

    private static bool IsProfileFailure(Exception ex)=>ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or InvalidOperationException or GoogleDriveApiException;

    private async Task ReportProfileFailureAsync(string gameId,string operation,Exception ex,CancellationToken ct)
    {
        if(audit is null)return;
        try
        {
            // The player knows the game by its name, also inside the error text, which may quote its folder.
            var name=Guid.TryParse(gameId,out var id)?(await games.GetAsync(id,ct))?.Name:null;var label=string.IsNullOrWhiteSpace(name)?"un juego sin nombre":$"«{name}»";
            var detail=string.IsNullOrWhiteSpace(gameId)?ex.Message:ex.Message.Replace(gameId,name??"juego",StringComparison.OrdinalIgnoreCase);
            if(Guid.TryParse(gameId,out id))detail=detail.Replace(id.ToString("N"),name??"juego",StringComparison.OrdinalIgnoreCase).Replace(id.ToString("D"),name??"juego",StringComparison.OrdinalIgnoreCase);
            await audit.AppendAsync(new AuditEntry{EventType="GameProfileSync",Operation=operation,Result="Deferred",Message=$"Ficha de {label}: {ex.GetType().Name}. {detail}"},ct);
        }
        catch(Exception failure)when(failure is not OperationCanceledException){System.Diagnostics.Debug.WriteLine($"Audit unavailable: {failure.Message}");}
    }

    private string ProfilePath(Guid gameId)=>Path.Combine(ProfilesPath,gameId.ToString("N"));
    private static async Task<RemoteGameProfileImage?> CacheImageAsync(string? source,string role,string directory,CancellationToken ct)
    {
        if(string.IsNullOrWhiteSpace(source)||!File.Exists(source))return null;var extension=Path.GetExtension(source);if(string.IsNullOrWhiteSpace(extension)||extension.Length>8)extension=".img";var fileName=role+extension.ToLowerInvariant();var target=Path.Combine(directory,fileName);var sourceHash=await RemoteGameProfileFiles.HashAsync(source,ct);if(!Path.GetFullPath(source).Equals(Path.GetFullPath(target),StringComparison.OrdinalIgnoreCase)&&(!File.Exists(target)||await RemoteGameProfileFiles.HashAsync(target,ct)!=sourceHash))await RemoteGameProfileFiles.CopyVerifiedAsync(source,target,sourceHash,ct);return new(){FileName=fileName,Sha256=sourceHash};
    }
    private static async Task WriteLocalProfileAsync(RemoteGameProfile profile,string directory,CancellationToken ct){var temp=Path.Combine(directory,"metadata.json.tmp");await File.WriteAllBytesAsync(temp,JsonSerializer.SerializeToUtf8Bytes(profile,JsonOptions),ct);File.Move(temp,Path.Combine(directory,"metadata.json"),true);}
    private static void ApplyProfile(Game game,RemoteGameProfile profile,string incoming,string target)
    {
        bool Editable(string field)=>!game.UserEditedMetadataFields.Contains(field);
        if(Editable(nameof(Game.Name))){game.Name=profile.Name;game.SortName=profile.SortName??profile.Name;}if(Editable(nameof(Game.ShortDescription)))game.ShortDescription=profile.ShortDescription;if(Editable(nameof(Game.Description)))game.Description=profile.Description;if(Editable(nameof(Game.Developer)))game.Developer=profile.Developer;if(Editable(nameof(Game.Publisher)))game.Publisher=profile.Publisher;if(Editable(nameof(Game.ReleaseDate)))game.ReleaseDate=profile.ReleaseDate;if(Editable(nameof(Game.Platforms)))game.Platforms=[..profile.Platforms];if(Editable(nameof(Game.Genres)))game.Genres=[..profile.Genres];if(Editable(nameof(Game.MetadataProviderId)))game.MetadataProviderId=profile.Provider;if(Editable(nameof(Game.MetadataExternalId)))game.MetadataExternalId=profile.ExternalId;
        string? Materialize(RemoteGameProfileImage? image,string field){var current=field==nameof(Game.IconPath)?game.IconPath:field==nameof(Game.CoverPath)?game.CoverPath:game.BackgroundPath;if(image is null||!Editable(field)&&!string.IsNullOrWhiteSpace(current)&&File.Exists(current))return null;var source=Path.Combine(incoming,image.FileName);if(!File.Exists(source))source=Path.Combine(target,image.FileName);if(!File.Exists(source))return null;var destination=Path.Combine(target,image.FileName);if(!Path.GetFullPath(source).Equals(Path.GetFullPath(destination),StringComparison.OrdinalIgnoreCase))File.Copy(source,destination,true);return destination;}
        game.IconPath=Materialize(profile.Icon,nameof(Game.IconPath))??game.IconPath;game.CoverPath=Materialize(profile.Cover,nameof(Game.CoverPath))??game.CoverPath;game.BackgroundPath=Materialize(profile.Background,nameof(Game.BackgroundPath))??game.BackgroundPath;game.UserEditedMetadataFields.UnionWith(profile.UserEditedFields);game.MetadataUpdatedUtc=profile.UpdatedUtc;
    }

    private async Task CacheAsync(RemoteLibraryCatalog catalog, CancellationToken ct)
    {
        Directory.CreateDirectory(paths.RemoteLibraryDirectory);
        var temp = CachePath + ".tmp";
        await File.WriteAllBytesAsync(temp, JsonSerializer.SerializeToUtf8Bytes(catalog, JsonOptions), ct);
        File.Move(temp, CachePath, true);
    }

    private async Task MarkLifecyclePublishedAsync(RemoteLibraryCatalog catalog,CancellationToken ct)
    {
        foreach(var game in (await games.GetAllAsync(ct)).Where(value=>value.LibraryStateSyncPending))
        {
            var entry=catalog.Games.FirstOrDefault(value=>value.GameId==game.Id);if(entry is null||entry.IsRemovedFromLibrary!=game.IsRemovedFromLibrary)continue;game.LibraryStateSyncPending=false;await games.UpsertAsync(game,ct);
        }
    }

    private static void ApplyLifecycle(Game game,RemoteGameCatalogEntry entry,DateTimeOffset catalogUpdatedUtc)
    {
        if(game.LibraryStateSyncPending)return;var remoteUpdated=entry.LibraryStateUpdatedUtc??catalogUpdatedUtc;var localUpdated=game.LibraryStateUpdatedUtc??DateTimeOffset.MinValue;if(remoteUpdated<localUpdated)return;game.IsRemovedFromLibrary=entry.IsRemovedFromLibrary;if(entry.LibraryStateUpdatedUtc.HasValue||entry.IsRemovedFromLibrary)game.LibraryStateUpdatedUtc=remoteUpdated;game.IsArchived=false;game.ArchivedUtc=null;
    }

    private static void MergePortable(Game game, RemoteGameCatalogEntry entry, bool imported)
    {
        if (entry.AntiUacRequired.HasValue&&(imported||!game.AntiUacRequirementUpdatedUtc.HasValue||entry.AntiUacRequirementUpdatedUtc>game.AntiUacRequirementUpdatedUtc))
        {game.AntiUacRequired=entry.AntiUacRequired;game.AntiUacRequirementUpdatedUtc=entry.AntiUacRequirementUpdatedUtc;}
        game.Name = entry.Name.Trim();
        game.SortName = entry.SortName ?? game.SortName;
        game.ShortDescription = entry.ShortDescription ?? game.ShortDescription;
        game.Description = entry.Description ?? game.Description;
        game.Arguments = entry.Arguments ?? game.Arguments;
        game.MainProcessName = entry.MainProcessName ?? game.MainProcessName;
        game.KnownExecutables = entry.KnownExecutables.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        game.Categories = entry.Categories.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        game.Genres = entry.Genres.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        game.Developer = entry.Developer ?? game.Developer;
        game.Publisher = entry.Publisher ?? game.Publisher;
        game.ReleaseDate = entry.ReleaseDate ?? game.ReleaseDate;
        var localTotal=game.TrackedPlayTime+game.ImportedPlayTime;var remoteTotal=TimeSpan.FromTicks(Math.Max(0,entry.TotalPlayTimeTicks));
        if(remoteTotal>localTotal)game.ImportedPlayTime+=remoteTotal-localTotal;
        if(entry.LastPlayedUtc.HasValue&&(!game.LastPlayedUtc.HasValue||entry.LastPlayedUtc>game.LastPlayedUtc))game.LastPlayedUtc=entry.LastPlayedUtc;
        if (imported)
        {
            game.IsInstalled = false;
            game.ExecutablePath = null;
            game.WorkingDirectory = null;
        }
    }

    private static void MergeCatalogEntry(RemoteGameCatalogEntry target, RemoteGameCatalogEntry preserved)
    {
        if(preserved.AntiUacRequired.HasValue&&(!target.AntiUacRequired.HasValue||preserved.AntiUacRequirementUpdatedUtc>target.AntiUacRequirementUpdatedUtc))
        {target.AntiUacRequired=preserved.AntiUacRequired;target.AntiUacRequirementUpdatedUtc=preserved.AntiUacRequirementUpdatedUtc;}
        var targetStateUtc=target.LibraryStateUpdatedUtc??DateTimeOffset.MinValue;var preservedStateUtc=preserved.LibraryStateUpdatedUtc??DateTimeOffset.MinValue;if(preservedStateUtc>targetStateUtc||(preservedStateUtc==targetStateUtc&&preserved.IsRemovedFromLibrary)){target.IsRemovedFromLibrary=preserved.IsRemovedFromLibrary;target.LibraryStateUpdatedUtc=preserved.LibraryStateUpdatedUtc;}
        target.SortName ??= preserved.SortName;
        target.ShortDescription ??= preserved.ShortDescription;
        target.Description ??= preserved.Description;
        target.Arguments ??= preserved.Arguments;
        target.MainProcessName ??= preserved.MainProcessName;
        target.LastKnownExecutablePathHint ??= preserved.LastKnownExecutablePathHint;
        if(target.LastKnownSavePathHint is null||preserved.LastKnownSavePathConfirmedUtc>target.LastKnownSavePathConfirmedUtc)
        {target.LastKnownSavePathHint=preserved.LastKnownSavePathHint;target.LastKnownSavePathPortable=preserved.LastKnownSavePathPortable;target.LastKnownSavePathConfirmedUtc=preserved.LastKnownSavePathConfirmedUtc;}
        target.Developer ??= preserved.Developer;
        target.Publisher ??= preserved.Publisher;
        target.ReleaseDate ??= preserved.ReleaseDate;
        target.RemoteFolderId ??= preserved.RemoteFolderId;
        if(string.Compare(target.MinimumReaderVersion,preserved.MinimumReaderVersion,StringComparison.OrdinalIgnoreCase)<0)target.MinimumReaderVersion=preserved.MinimumReaderVersion;
        target.UsageSchemaVersion=Math.Max(target.UsageSchemaVersion,preserved.UsageSchemaVersion);
        target.UnattributedPlayTimeTicks=Math.Max(target.UnattributedPlayTimeTicks,preserved.UnattributedPlayTimeTicks);
        target.PlaySessions=target.PlaySessions.Concat(preserved.PlaySessions).Where(value=>value.SessionId!=Guid.Empty&&value.DurationTicks>0).GroupBy(value=>value.SessionId).Select(group=>group.OrderByDescending(value=>value.DurationTicks).First()).OrderBy(value=>value.EndUtc).ToList();
        target.TotalSessionCount=target.PlaySessions.Count;
        if(target.UsageSchemaVersion>=1)target.TotalPlayTimeTicks=target.UnattributedPlayTimeTicks+target.PlaySessions.Sum(value=>Math.Max(0,value.DurationTicks));
        target.TotalPlayTimeTicks=Math.Max(target.TotalPlayTimeTicks,preserved.TotalPlayTimeTicks);
        if(!target.LastPlayedUtc.HasValue||preserved.LastPlayedUtc>target.LastPlayedUtc)target.LastPlayedUtc=preserved.LastPlayedUtc;
        target.KnownExecutables = target.KnownExecutables.Concat(preserved.KnownExecutables).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        target.Categories = target.Categories.Concat(preserved.Categories).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        target.Genres = target.Genres.Concat(preserved.Genres).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var confirmedPaths=target.KnownSavePaths.Select(value=>PortableSavePath.CanonicalPortable(value.PortablePath)).Where(value=>value is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);
        target.KnownSavePaths=PortableSavePath.Deduplicate(target.KnownSavePaths.Concat(preserved.KnownSavePaths.Where(value=>!value.Source.Equals("1 Direcciones.txt",StringComparison.OrdinalIgnoreCase)||confirmedPaths.Contains(PortableSavePath.CanonicalPortable(value.PortablePath)))));
        foreach (var saveSet in preserved.SaveSets)
        {
            var local = target.SaveSets.FirstOrDefault(value => value.SaveSetId == saveSet.SaveSetId);
            if (local is null) target.SaveSets.Add(saveSet);
            else
            {
                local.LastKnownSavePathHint ??= saveSet.LastKnownSavePathHint;
                local.CurrentCommitId ??= saveSet.CurrentCommitId;
                local.CurrentPackageId ??= saveSet.CurrentPackageId;
                local.PreviousCommitId ??= saveSet.PreviousCommitId;
                local.PreviousPackageId ??= saveSet.PreviousPackageId;
                local.CurrentAvailable |= saveSet.CurrentAvailable;
                local.PreviousAvailable |= saveSet.PreviousAvailable;
                if(local.HistoryStatus==RemoteHistoryStatus.Unknown)local.HistoryStatus=saveSet.HistoryStatus;
                if(local.SessionStatus==RemoteSessionStatus.None)local.SessionStatus=saveSet.SessionStatus;
                local.RelativePathPatterns = local.RelativePathPatterns.Concat(saveSet.RelativePathPatterns).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            }
        }
    }
}
