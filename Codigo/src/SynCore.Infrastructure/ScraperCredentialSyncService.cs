using System.Security.Cryptography;
using System.Text.Json;
using SynCore.Core;

namespace SynCore.Infrastructure;

// Google Drive encrypts this private account file in transit and at rest. This is not end-to-end encryption.
public sealed class ScraperCredentialSyncService(
    IGoogleDriveApi api, IGoogleCredentialStore googleCredentials, AppPaths paths,
    ISteamGridDbCredentialStore steamGridDb, ITheGamesDbCredentialStore theGamesDb)
{
    private static readonly IReadOnlyDictionary<string,string> Identity = new Dictionary<string,string>
    {
        ["gshType"] = "private-scraper-credentials", ["gshSchema"] = "1"
    };
    private readonly SemaphoreSlim gate = new(1,1);
    private string ConsentPath => Path.Combine(paths.ConfigDirectory,"Secure","scraper-drive-consent.json");

    public bool HasLocalConsent => File.Exists(ConsentPath);

    public async Task SetConsentAsync(bool enabled,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if (!enabled)
        {
            if(!HasLocalConsent)return;
            await gate.WaitAsync(ct);
            try
            {
                var folder=await SystemFolderAsync(false,ct);
                if(folder is not null)
                {
                    var item=await SingleAsync(folder,ct);
                    if(item is not null)await api.DeleteAsync(item.Id,ct);
                }
                File.Delete(ConsentPath);
            }
            finally { gate.Release(); }
            return;
        }
        var alreadyEnabled=HasLocalConsent;
        Directory.CreateDirectory(Path.GetDirectoryName(ConsentPath)!);
        await File.WriteAllTextAsync(ConsentPath,"{\"consented\":true}",ct);
        try { await RestoreMissingAsync(ct);await PublishAsync(ct); }
        catch { if(!alreadyEnabled && File.Exists(ConsentPath))File.Delete(ConsentPath); throw; }
    }

    public async Task PublishAsync(CancellationToken ct=default)
    {
        if(!HasLocalConsent)return;
        await gate.WaitAsync(ct);
        try
        {
            var folder=await SystemFolderAsync(true,ct) ?? throw new InvalidDataException("La carpeta privada de SYNCORE no está disponible.");
            var existing=await SingleAsync(folder,ct);
            var localSteam=await steamGridDb.LoadAsync(ct);
            var localGames=await theGamesDb.LoadAsync(ct);
            var remote=existing is null?new Payload():ReadPayload(await api.DownloadAsync(existing.Id,ct));
            // A different local value is never allowed to silently overwrite a remote credential.
            if(!string.IsNullOrWhiteSpace(localSteam)&&!string.IsNullOrWhiteSpace(remote.SteamGridDb)&&localSteam!=remote.SteamGridDb)throw new InvalidOperationException("La clave local de SteamGridDB difiere de la guardada en Drive; se conservan ambas sin sustituirlas.");
            if(!string.IsNullOrWhiteSpace(localGames)&&!string.IsNullOrWhiteSpace(remote.TheGamesDb)&&localGames!=remote.TheGamesDb)throw new InvalidOperationException("La clave local de TheGamesDB difiere de la guardada en Drive; se conservan ambas sin sustituirlas.");
            var merged=new Payload(localSteam??remote.SteamGridDb,localGames??remote.TheGamesDb);
            if(merged==remote || (merged.SteamGridDb is null && merged.TheGamesDb is null))return;
            var bytes=JsonSerializer.SerializeToUtf8Bytes(merged);
            try
            {
                GoogleDriveItem published;
                if(existing is not null)published=await api.UpdateContentAsync(existing.Id,bytes,"application/json",existing.ETag,ct);
                else
                {
                    var temp=Path.Combine(paths.TempDirectory,"scraper-credentials-"+Guid.NewGuid().ToString("N")+".tmp");
                    Directory.CreateDirectory(paths.TempDirectory);
                    try { await File.WriteAllTextAsync(temp,"{}",ct);var item=await api.UploadAsync(new(Guid.NewGuid(),folder,"scraper-credentials.json",temp,"application/json",Identity),ct);published=await api.UpdateContentAsync(item.Id,bytes,"application/json",item.ETag,ct); }
                    finally { if(File.Exists(temp))File.Delete(temp); }
                }
                var verified=await api.DownloadAsync(published.Id,ct);
                try { if(!CryptographicOperations.FixedTimeEquals(SHA256.HashData(verified),SHA256.HashData(bytes)))throw new InvalidDataException("Drive no devolvió la configuración privada verificada."); }
                finally { CryptographicOperations.ZeroMemory(verified); }
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        finally { gate.Release(); }
    }

    public async Task RestoreMissingAsync(CancellationToken ct=default)
    {
        if(!HasLocalConsent)return;
        await gate.WaitAsync(ct);
        try
        {
            var folder=await SystemFolderAsync(false,ct);
            if(folder is null)return;
            var item=await SingleAsync(folder,ct);
            if(item is null)return;
            var remote=ReadPayload(await api.DownloadAsync(item.Id,ct));
            if(string.IsNullOrWhiteSpace(await steamGridDb.LoadAsync(ct)) && !string.IsNullOrWhiteSpace(remote.SteamGridDb))await steamGridDb.SaveAsync(remote.SteamGridDb,ct);
            if(string.IsNullOrWhiteSpace(await theGamesDb.LoadAsync(ct)) && !string.IsNullOrWhiteSpace(remote.TheGamesDb))await theGamesDb.SaveAsync(remote.TheGamesDb,ct);
        }
        finally { gate.Release(); }
    }

    public async Task RemoveRemoteAsync(bool steam,CancellationToken ct=default)
    {
        if(!HasLocalConsent)return;
        await gate.WaitAsync(ct);
        try
        {
            var folder=await SystemFolderAsync(false,ct);
            if(folder is null)return;
            var item=await SingleAsync(folder,ct);
            if(item is null)return;
            var current=ReadPayload(await api.DownloadAsync(item.Id,ct));
            var updated=steam?current with { SteamGridDb=null }:current with { TheGamesDb=null };
            if(updated==current)return;
            var bytes=JsonSerializer.SerializeToUtf8Bytes(updated);
            try { await api.UpdateContentAsync(item.Id,bytes,"application/json",item.ETag,ct); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        finally { gate.Release(); }
    }

    private async Task<string?> SystemFolderAsync(bool create,CancellationToken ct)
    {
        var credentials=await googleCredentials.LoadCredentialAsync(ct);
        if(string.IsNullOrWhiteSpace(credentials?.RootFolderId))throw new InvalidOperationException("Conecta primero Google Drive.");
        var root=await api.GetAsync(credentials.RootFolderId,ct);
        if(root is not { Trashed:false, MimeType:"application/vnd.google-apps.folder" })throw new InvalidDataException("La carpeta privada de SYNCORE no está verificada.");
        if(create)return (await GoogleDriveUnifiedLayout.GetGlobalsAsync(api,root.Id,true,ct)).System.Id;
        var system=await GoogleDriveUnifiedLayout.GetOrCreateCanonicalFolderAsync(api,root.Id,"Sistema - no tocar",new Dictionary<string,string>{{"gshType","system"}},new Dictionary<string,string>{{"gshType","system"}},false,ct);
        return system?.Id;
    }

    private async Task<GoogleDriveItem?> SingleAsync(string folder,CancellationToken ct)
    {
        var items=await api.ListAsync(folder,Identity,ct);
        if(items.Count>1)throw new InvalidDataException("Hay varias configuraciones privadas de scrapers; no se eligió ninguna.");
        return items.SingleOrDefault();
    }

    private static Payload ReadPayload(byte[] bytes)
    {
        try
        {
            if(bytes.Length==0)return new Payload();
            if(bytes.Length>16_384)throw new InvalidDataException("La configuración privada de scrapers excede el tamaño esperado.");
            var value=JsonSerializer.Deserialize<Payload>(bytes)??throw new InvalidDataException("La configuración privada de scrapers está vacía.");
            if(value.Schema!=1)throw new InvalidDataException("Versión de configuración privada de scrapers desconocida.");
            return value;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public sealed record Payload(string? SteamGridDb=null,string? TheGamesDb=null,int Schema=1);
}
