using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed class RemoteLifecycleCoordinator
{
    public static RemoteLifecycleCoordinator Shared { get; }=new();
    internal SemaphoreSlim Gate { get; }=new(1,1);
}

public sealed class GoogleDriveRemoteGameDeletionService(IGoogleDriveApi api,IGoogleCredentialStore credentials,IGoogleDriveAccountService? account=null,RemoteLifecycleCoordinator? lifecycle=null):IRemoteGameDeletionService
{
    private const string FolderMime="application/vnd.google-apps.folder";
    private static readonly JsonSerializerOptions JsonOptions=new(){WriteIndented=true,PropertyNameCaseInsensitive=true};
    private readonly RemoteLifecycleCoordinator lifecycle=lifecycle??RemoteLifecycleCoordinator.Shared;

    public async Task<RemoteGameDeletionResult> DeleteAsync(Guid gameId,CancellationToken ct=default)
    {
        await lifecycle.Gate.WaitAsync(ct);
        try{return await DeleteCoreAsync(gameId,ct);}
        finally{lifecycle.Gate.Release();}
    }

    private async Task<RemoteGameDeletionResult> DeleteCoreAsync(Guid gameId,CancellationToken ct)
    {
        if(account is not null){try{var status=await account.TestConnectionAsync(ct);if(status.State!=GoogleDriveConnectionState.Connected||!status.CanOpenRoot)return Fail(gameId,"No se puede eliminar de Google Drive mientras no haya conexión.");}catch(OperationCanceledException){throw;}catch{return Fail(gameId,"No se puede eliminar de Google Drive mientras no haya conexión.");}}
        var credential=await credentials.LoadCredentialAsync(ct);if(credential is null||string.IsNullOrWhiteSpace(credential.RootFolderId))return Fail(gameId,"No se puede eliminar de Google Drive mientras no haya conexión.");
        try
        {
            var root=await api.GetAsync(credential.RootFolderId,ct);var accountId=GoogleDriveRemoteLocator.AccountNamespace(credential.AccountId);if(root is not{Trashed:false,MimeType:FolderMime}||root.AppProperties.GetValueOrDefault("gshType")!="root"||root.AppProperties.GetValueOrDefault("gshApp")!=LegacyGameSyncHubCompatibility.DriveAppMarker||root.AppProperties.GetValueOrDefault("gshAccount")!=accountId)return Fail(gameId,"La raíz de SYNCORE no se pudo validar; no se eliminó nada.");
            var inventory=await InventoryAsync(root,ct);var byId=inventory.ToDictionary(value=>value.Item.Id,StringComparer.Ordinal);var identities=new Dictionary<string,Guid?>();
            foreach(var entry in inventory)identities[entry.Item.Id]=await IdentityAsync(entry.Item,ct);
            var catalogs=inventory.Where(value=>value.Item.AppProperties.GetValueOrDefault("gshType")=="library-catalog").ToArray();
            var immutableGlobalTypes=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"root","games","game-profiles"};var referenceOnlyGlobalTypes=new HashSet<string>(StringComparer.OrdinalIgnoreCase){"system","app-info","indices"};
            var allMatching=inventory.Where(value=>value.Item.Id!=root.Id&&identities.GetValueOrDefault(value.Item.Id)==gameId&&value.Item.AppProperties.GetValueOrDefault("gshType")!="library-catalog").ToArray();
            if(allMatching.Any(value=>immutableGlobalTypes.Contains(value.Item.AppProperties.GetValueOrDefault("gshType")??"")))return Fail(gameId,"Una identidad de juego aparece en un contenedor global canónico; no se eliminó contenido ambiguo.");
            var globalReferences=allMatching.Where(value=>referenceOnlyGlobalTypes.Contains(value.Item.AppProperties.GetValueOrDefault("gshType")??"")).ToArray();var matching=allMatching.Except(globalReferences).ToArray();
            var matchingIds=matching.Select(value=>value.Item.Id).ToHashSet(StringComparer.Ordinal);var targets=matching.Where(value=>!HasMatchingAncestor(value,matchingIds,byId)).ToArray();
            foreach(var target in targets)
            {
                var descendants=Descendants(target.Item.Id,inventory).ToArray();foreach(var child in descendants)if(child.Item.AppProperties.TryGetValue("gshGame",out var childGame)&&!childGame.Equals(gameId.ToString("N"),StringComparison.OrdinalIgnoreCase))return Fail(gameId,"Se detectó contenido de otro juego dentro del ámbito; no se eliminó nada.");if(descendants.Any(value=>identities.GetValueOrDefault(value.Item.Id) is Guid foreign&&foreign!=gameId))return Fail(gameId,"Se detectó contenido de otro juego dentro del ámbito; no se eliminó nada.");
                var verified=await api.GetAsync(target.Item.Id,ct);if(verified is null)continue;
                if(verified.Trashed||!SameParents(verified.Parents,target.Item.Parents)||await IdentityAsync(verified,ct)!=gameId)return Fail(gameId,"El contenido cambió de identidad o ubicación durante la validación; no se eliminó nada.");
            }
            foreach(var target in targets)
            {
                var current=await api.GetAsync(target.Item.Id,ct);if(current is null)continue;
                if(current.Id!=target.Item.Id||current.MimeType!=target.Item.MimeType||!SameParents(current.Parents,target.Item.Parents)||await IdentityAsync(current,ct)!=gameId)throw new IOException("El contenido cambió durante el borrado; no se eliminó la nueva ubicación.");
                if(current.Trashed)continue;
                await api.DeleteAsync(target.Item.Id,ct);
            }
            foreach(var reference in globalReferences)
            {
                var properties=new Dictionary<string,string>(reference.Item.AppProperties);foreach(var key in new[]{"gshGame","gshGameId","gameId"})if(properties.ContainsKey(key))properties[key]="";await api.UpdateMetadataAsync(reference.Item.Id,properties,ct);
            }
            var finalInventory=await InventoryAsync(root,ct);foreach(var entry in finalInventory)
            {
                if(entry.Item.AppProperties.GetValueOrDefault("gshType")=="library-catalog")continue;
                if(await IdentityAsync(entry.Item,ct)==gameId)throw new IOException("Drive conserva contenido asociado al GameId eliminado.");
            }
            var finalCatalogs=finalInventory.Where(value=>value.Item.AppProperties.GetValueOrDefault("gshType")=="library-catalog").ToArray();
            if(catalogs.Any(original=>!finalCatalogs.Any(value=>value.Item.Id==original.Item.Id)))throw new IOException("El catálogo cambió durante el borrado.");
            foreach(var catalog in finalCatalogs)await MarkCatalogDeletionAsync(catalog.Item,gameId,ct);
            return new(true,targets.Length==0&&globalReferences.Length==0&&catalogs.Length==0?"No había contenido remoto asociado a este juego.":"Todo el contenido remoto del juego se eliminó de Google Drive.",gameId);
        }
        catch(OperationCanceledException){throw;}
        catch(GoogleDriveApiException ex)when(ex.StatusCode==HttpStatusCode.Forbidden&&ex.Reason is "appNotAuthorizedToChild" or "childAccess")
        {
            return Fail(gameId,"Drive no autoriza gestionar archivos añadidos desde fuera de SYNCORE. Completa de nuevo la conexión con Google desde Ajustes > Google Drive. El borrado permanece pendiente y las copias locales se conservan.");
        }
        catch(Exception ex)when(ex is HttpRequestException or GoogleDriveApiException or IOException or UnauthorizedAccessException or JsonException or InvalidDataException){return Fail(gameId,"No se completó el borrado remoto ni se confirmará como correcto. "+ex.Message);}
    }

    private async Task MarkCatalogDeletionAsync(GoogleDriveItem item,Guid gameId,CancellationToken ct)
    {
        // Bind the revision before reading content: a second PC must never have its
        // new catalog entries overwritten using a newer ETag with older bytes.
        var cas=api as IGoogleDriveCasApi;var etag=cas is null?null:await cas.ReadETagAsync(item.Id,ct);
        if(cas is not null&&(string.IsNullOrWhiteSpace(etag)||etag.StartsWith("W/",StringComparison.Ordinal)))throw new InvalidDataException("El catálogo no tiene una revisión CAS fuerte; se conserva el borrado pendiente.");
        var current=await api.GetAsync(item.Id,ct)??throw new IOException("El catálogo desapareció durante el borrado.");if(cas is null)etag=current.ETag;
        if(current.Id!=item.Id||current.Trashed||current.MimeType!="application/json"||current.AppProperties.GetValueOrDefault("gshType")!="library-catalog"||!SameParents(current.Parents,item.Parents))throw new IOException("El catálogo cambió de identidad o ubicación; se conserva el borrado pendiente.");
        var bytes=await api.DownloadAsync(item.Id,ct);var raw=JsonSerializer.Deserialize<RemoteLibraryCatalog>(bytes,JsonOptions);
        var needsRemoval=raw?.Games?.Any(value=>value.GameId==gameId)==true;
        var catalog=FileRemoteLibraryCatalogStore.Normalize(raw)??throw new InvalidDataException("Catálogo remoto inválido.");
        if(catalog.DeletedGames?.ContainsKey(gameId)==true&&!needsRemoval)return;
        catalog.Games.RemoveAll(value=>value.GameId==gameId);
        var now=DateTimeOffset.UtcNow;
        var deletedUtc=catalog.DeletedGames is not null&&catalog.DeletedGames.TryGetValue(gameId,out var prior)?prior:now;
        (catalog.DeletedGames??=new())[gameId]=deletedUtc;
        catalog.OperationId=Guid.NewGuid();catalog.Revision=Math.Max(catalog.Revision+1,now.ToUnixTimeMilliseconds());catalog.UpdatedUtc=now;var updatedBytes=JsonSerializer.SerializeToUtf8Bytes(catalog,JsonOptions);
        var properties=new Dictionary<string,string>(current.AppProperties){["gshSchema"]="3",["gshOperation"]=catalog.OperationId.ToString("N"),["gshSha256"]=Convert.ToHexString(SHA256.HashData(updatedBytes))};
        if(cas is not null)await cas.WriteConditionalAsync(item.Id,updatedBytes,properties,etag!,ct);
        else{var updated=await api.UpdateContentAsync(item.Id,updatedBytes,"application/json",etag,ct);await api.UpdateMetadataAsync(updated.Id,properties,ct);}
        var verified=JsonSerializer.Deserialize<RemoteLibraryCatalog>(await api.DownloadAsync(item.Id,ct),JsonOptions);
        if(verified is null||verified.DeletedGames?.GetValueOrDefault(gameId)!=deletedUtc||verified.Games?.Any(value=>value.GameId==gameId)!=false)throw new IOException("Drive no confirmó la retirada del catálogo.");
    }

    private async Task<List<Entry>> InventoryAsync(GoogleDriveItem root,CancellationToken ct)
    {
        var result=new List<Entry>{new(root)};var queue=new Queue<GoogleDriveItem>();queue.Enqueue(root);var seen=new HashSet<string>(StringComparer.Ordinal){root.Id};
        while(queue.Count>0){var parent=queue.Dequeue();foreach(var child in await api.ListAsync(parent.Id,new Dictionary<string,string>(),ct)){if(!seen.Add(child.Id))throw new InvalidDataException("La raíz contiene referencias duplicadas o cíclicas.");result.Add(new(child));if(child.MimeType==FolderMime)queue.Enqueue(child);}}
        return result;
    }
    private async Task<Guid?> IdentityAsync(GoogleDriveItem item,CancellationToken ct)
    {
        foreach(var key in new[]{"gshGame","gshGameId","gameId"})if(item.AppProperties.TryGetValue(key,out var value)&&Guid.TryParse(value,out var id))return id;
        if(item.MimeType==FolderMime||item.AppProperties.GetValueOrDefault("gshType")=="library-catalog")return null;
        if(item.Name.EndsWith(".json",StringComparison.OrdinalIgnoreCase)||item.MimeType.Equals("application/json",StringComparison.OrdinalIgnoreCase))
        {using var document=JsonDocument.Parse(await api.DownloadAsync(item.Id,ct));return FindGameId(document.RootElement);}
        if(item.Name.EndsWith(".gshpack",StringComparison.OrdinalIgnoreCase))
        {var bytes=await api.DownloadAsync(item.Id,ct);using var stream=new MemoryStream(bytes,false);using var archive=new ZipArchive(stream,ZipArchiveMode.Read);var manifest=archive.GetEntry("manifest.json");if(manifest is null)return null;await using var content=manifest.Open();using var document=await JsonDocument.ParseAsync(content,cancellationToken:ct);return FindGameId(document.RootElement);}
        return null;
    }
    private static Guid? FindGameId(JsonElement value)
    {
        if(value.ValueKind==JsonValueKind.Object)foreach(var property in value.EnumerateObject()){if(property.Name.Equals("gameId",StringComparison.OrdinalIgnoreCase)&&property.Value.ValueKind==JsonValueKind.String&&Guid.TryParse(property.Value.GetString(),out var id))return id;var nested=FindGameId(property.Value);if(nested.HasValue)return nested;}
        else if(value.ValueKind==JsonValueKind.Array)foreach(var item in value.EnumerateArray()){var nested=FindGameId(item);if(nested.HasValue)return nested;}return null;
    }
    private static bool HasMatchingAncestor(Entry entry,IReadOnlySet<string> matching,IReadOnlyDictionary<string,Entry> byId){var parent=entry.Item.Parents.FirstOrDefault();while(parent is not null&&byId.TryGetValue(parent,out var ancestor)){if(matching.Contains(parent))return true;parent=ancestor.Item.Parents.FirstOrDefault();}return false;}
    private static bool SameParents(IReadOnlyList<string> left,IReadOnlyList<string> right)=>left.Count==right.Count&&left.ToHashSet(StringComparer.Ordinal).SetEquals(right);
    private static IEnumerable<Entry> Descendants(string parent,IReadOnlyList<Entry> inventory){var pending=new Queue<string>();pending.Enqueue(parent);while(pending.Count>0){var current=pending.Dequeue();foreach(var child in inventory.Where(value=>value.Item.Parents.Contains(current))){yield return child;pending.Enqueue(child.Item.Id);}}}
    private static RemoteGameDeletionResult Fail(Guid gameId,string message)=>new(false,message,gameId);
    private sealed record Entry(GoogleDriveItem Item);
}

public sealed class UnavailableRemoteGameDeletionService:IRemoteGameDeletionService
{
    public Task<RemoteGameDeletionResult> DeleteAsync(Guid gameId,CancellationToken ct=default)=>Task.FromResult(new RemoteGameDeletionResult(false,"No se puede eliminar de Google Drive mientras no haya conexión.",gameId));
}
