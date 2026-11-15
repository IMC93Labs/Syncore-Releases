using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace SynCore.Infrastructure;

public enum SteamGridDbAssetType { Grid,Hero,Logo,Icon }
public enum SteamGridDbValidationState { Connected,InvalidKey,Offline }
public sealed record SteamGridDbValidationResult(SteamGridDbValidationState State,string Message);
public sealed record SteamGridDbVisualAsset(string Provider,long AssetId,SteamGridDbAssetType Type,string OriginalUrl,string? ThumbnailUrl,int Width,int Height,string? MimeType,double Score,IReadOnlyList<string> Tags)
{
    public double AspectRatio=>Height>0?(double)Width/Height:0;
}
public sealed record SteamGridDbCandidateSet(string? SteamAppId,string GameName,DateTimeOffset UpdatedUtc,IReadOnlyList<SteamGridDbVisualAsset> Assets);

public interface ISteamGridDbCredentialStore
{
    Task<string?> LoadAsync(CancellationToken ct=default);
    Task SaveAsync(string apiKey,CancellationToken ct=default);
    Task DeleteAsync(CancellationToken ct=default);
}

[SupportedOSPlatform("windows")]
public sealed class SteamGridDbCredentialStore(AppPaths paths):ISteamGridDbCredentialStore
{
    private readonly DpapiFileProtector protector=new("steamgriddb-api-key");
    private string FilePath=>Path.Combine(paths.ConfigDirectory,"Secure","steamgriddb-key.dat");

    public async Task<string?> LoadAsync(CancellationToken ct=default)
    {
        if(!File.Exists(FilePath))return null;
        var encrypted=await File.ReadAllBytesAsync(FilePath,ct);var clear=protector.Unprotect(encrypted);
        try{return Encoding.UTF8.GetString(clear);}finally{CryptographicOperations.ZeroMemory(clear);CryptographicOperations.ZeroMemory(encrypted);}
    }

    public async Task SaveAsync(string apiKey,CancellationToken ct=default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(apiKey);Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var clear=Encoding.UTF8.GetBytes(apiKey.Trim());byte[]? encrypted=null;
        try
        {
            encrypted=protector.Protect(clear);var temporary=FilePath+".tmp-"+Guid.NewGuid().ToString("N");
            await File.WriteAllBytesAsync(temporary,encrypted,ct);File.Move(temporary,FilePath,true);
        }
        finally{CryptographicOperations.ZeroMemory(clear);if(encrypted is not null)CryptographicOperations.ZeroMemory(encrypted);}
    }

    public Task DeleteAsync(CancellationToken ct=default){ct.ThrowIfCancellationRequested();if(File.Exists(FilePath))File.Delete(FilePath);return Task.CompletedTask;}
}

public sealed class SteamGridDbApiClient(HttpClient http)
{
    public const string ApiRoot="https://www.steamgriddb.com/api/v2/";

    public async Task<SteamGridDbValidationResult> ValidateAsync(string apiKey,CancellationToken ct=default)
    {
        try
        {
            using var response=await SendAsync("search/autocomplete/Portal",apiKey,ct);
            if(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)return new(SteamGridDbValidationState.InvalidKey,"La API key no es válida.");
            if(!response.IsSuccessStatusCode)return new(SteamGridDbValidationState.Offline,"SteamGridDB no está disponible temporalmente.");
            return new(SteamGridDbValidationState.Connected,"SteamGridDB conectado.");
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){return new(SteamGridDbValidationState.Offline,"SteamGridDB no respondió a tiempo.");}
        catch(HttpRequestException){return new(SteamGridDbValidationState.Offline,"No se pudo conectar con SteamGridDB.");}
    }

    public async Task<IReadOnlyList<SteamGridDbVisualAsset>> GetAssetsAsync(SteamGridDbAssetType type,string identityType,string identity,string apiKey,CancellationToken ct=default)
    {
        var plural=type switch{SteamGridDbAssetType.Grid=>"grids",SteamGridDbAssetType.Hero=>"heroes",SteamGridDbAssetType.Logo=>"logos",_=>"icons"};
        var query=type==SteamGridDbAssetType.Icon?"?nsfw=false&humor=false":"?types=static&nsfw=false&humor=false";
        using var response=await SendAsync($"{plural}/{identityType}/{Uri.EscapeDataString(identity)}{query}",apiKey,ct);
        if(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)throw new UnauthorizedAccessException("SteamGridDB rechazó la credencial.");
        response.EnsureSuccessStatusCode();using var document=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        if(!document.RootElement.TryGetProperty("data",out var data)||data.ValueKind!=JsonValueKind.Array)return [];
        var assets=new List<SteamGridDbVisualAsset>();
        foreach(var item in data.EnumerateArray())
        {
            var url=String(item,"url");if(string.IsNullOrWhiteSpace(url)||!Uri.TryCreate(url,UriKind.Absolute,out var uri)||uri.Scheme!=Uri.UriSchemeHttps)continue;
            var width=Int(item,"width");var height=Int(item,"height");var id=Long(item,"id");if(id<=0)continue;
            assets.Add(new("steamgriddb",id,type,url,String(item,"thumb"),width,height,MimeFromUrl(url),Double(item,"score"),ReadTags(item)));
        }
        return assets;
    }

    public async Task<string?> FindGameIdAsync(string gameName,string apiKey,CancellationToken ct=default)
    {
        using var response=await SendAsync("search/autocomplete/"+Uri.EscapeDataString(gameName.Trim()),apiKey,ct);
        if(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)throw new UnauthorizedAccessException("SteamGridDB rechazó la credencial.");
        response.EnsureSuccessStatusCode();using var document=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        if(!document.RootElement.TryGetProperty("data",out var data)||data.ValueKind!=JsonValueKind.Array)return null;
        foreach(var item in data.EnumerateArray()){var id=Long(item,"id");if(id>0)return id.ToString(CultureInfo.InvariantCulture);}return null;
    }

    private async Task<HttpResponseMessage> SendAsync(string relative,string apiKey,CancellationToken ct)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,ApiRoot+relative);request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",apiKey.Trim());request.Headers.UserAgent.ParseAdd("GameSyncHub/1.0");
        return await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
    }
    private static string? String(JsonElement value,string name)=>value.TryGetProperty(name,out var item)&&item.ValueKind==JsonValueKind.String?item.GetString():null;
    private static int Int(JsonElement value,string name)=>value.TryGetProperty(name,out var item)&&item.TryGetInt32(out var result)?result:0;
    private static long Long(JsonElement value,string name)=>value.TryGetProperty(name,out var item)&&item.TryGetInt64(out var result)?result:0;
    private static double Double(JsonElement value,string name)=>value.TryGetProperty(name,out var item)&&item.TryGetDouble(out var result)?result:0;
    private static IReadOnlyList<string> ReadTags(JsonElement value)
    {
        var values=value.TryGetProperty("tags",out var tags)&&tags.ValueKind==JsonValueKind.Array?tags.EnumerateArray().Select(tag=>tag.ValueKind==JsonValueKind.String?tag.GetString():tag.ValueKind==JsonValueKind.Object?String(tag,"name"):null).Where(tag=>!string.IsNullOrWhiteSpace(tag)).Cast<string>().ToList():[];var style=String(value,"style");if(!string.IsNullOrWhiteSpace(style))values.Add("style:"+style);return values.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
    private static string? MimeFromUrl(string value)=>Path.GetExtension(new Uri(value).AbsolutePath).ToLowerInvariant() switch{".png"=>"image/png",".webp"=>"image/webp",".jpg" or ".jpeg"=>"image/jpeg",".ico"=>"image/x-icon",_=>null};
}

public sealed class SteamGridDbCandidateCatalog(AppPaths paths)
{
    private static readonly JsonSerializerOptions JsonOptions=new(){WriteIndented=true};
    public async Task SaveAsync(SteamGridDbCandidateSet value,CancellationToken ct=default)
    {
        var directory=Path.Combine(paths.MetadataCacheDirectory,"SteamGridDB");Directory.CreateDirectory(directory);
        var identity=!string.IsNullOrWhiteSpace(value.SteamAppId)?"steam-"+value.SteamAppId:"name-"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value.GameName.Trim().ToLowerInvariant())))[..16];
        var path=Path.Combine(directory,identity+".candidates.json");var temporary=path+".tmp-"+Guid.NewGuid().ToString("N");
        await File.WriteAllBytesAsync(temporary,JsonSerializer.SerializeToUtf8Bytes(value,JsonOptions),ct);File.Move(temporary,path,true);
    }
}

public interface ISteamGridDbVisualProvider
{
    Task<bool> IsConfiguredAsync(CancellationToken ct=default);
    Task<SteamGridDbCandidateSet?> DiscoverAsync(string? steamAppId,string gameName,CancellationToken ct=default);
}

public sealed class SteamGridDbVisualProvider(ISteamGridDbCredentialStore credentials,SteamGridDbApiClient api,SteamGridDbCandidateCatalog catalog,ILogger<SteamGridDbVisualProvider>? logger=null):ISteamGridDbVisualProvider
{
    public async Task<bool> IsConfiguredAsync(CancellationToken ct=default)=>!string.IsNullOrWhiteSpace(await credentials.LoadAsync(ct));
    public async Task<SteamGridDbCandidateSet?> DiscoverAsync(string? steamAppId,string gameName,CancellationToken ct=default)
    {
        var key=await credentials.LoadAsync(ct);if(string.IsNullOrWhiteSpace(key)||string.IsNullOrWhiteSpace(gameName))return null;
        try
        {
            var identityType="steam";var identity=steamAppId;
            if(string.IsNullOrWhiteSpace(identity)||!int.TryParse(identity,NumberStyles.None,CultureInfo.InvariantCulture,out _)){identityType="game";identity=await api.FindGameIdAsync(gameName,key,ct);}
            if(string.IsNullOrWhiteSpace(identity)){logger?.LogInformation("SteamGridDB: identidad no resuelta para {GameName}; 0 candidatos.",gameName);return null;}
            var tasks=Enum.GetValues<SteamGridDbAssetType>().Select(type=>api.GetAssetsAsync(type,identityType,identity,key,ct)).ToArray();
            await Task.WhenAll(tasks);var result=new SteamGridDbCandidateSet(steamAppId,gameName,DateTimeOffset.UtcNow,tasks.SelectMany(task=>task.Result).ToArray());await catalog.SaveAsync(result,ct);logger?.LogInformation("SteamGridDB: {HeroCount} Heroes y {AssetCount} assets para {GameName}.",result.Assets.Count(value=>value.Type==SteamGridDbAssetType.Hero),result.Assets.Count,gameName);return result;
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(HttpRequestException ex){logger?.LogWarning(ex,"SteamGridDB: error API/red para {GameName}.",gameName);return null;}
        catch(UnauthorizedAccessException ex){logger?.LogWarning(ex,"SteamGridDB: credencial rechazada para {GameName}.",gameName);return null;}
        catch(JsonException ex){logger?.LogWarning(ex,"SteamGridDB: respuesta API inválida para {GameName}.",gameName);return null;}
    }
}
