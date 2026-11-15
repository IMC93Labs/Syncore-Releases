using System.Globalization;
using System.Net;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace SynCore.Infrastructure;

public enum TheGamesDbAssetType { FullscreenBackground,Cover,Logo }
public enum TheGamesDbValidationState { Connected,InvalidKey,Offline }
public sealed record TheGamesDbValidationResult(TheGamesDbValidationState State,string Message);
public sealed record TheGamesDbVisualAsset(string Provider,long AssetId,TheGamesDbAssetType Type,string OriginalUrl,string? ThumbnailUrl,int Width,int Height,string? MimeType,string SourceType,bool IsFallback)
{
    public double AspectRatio=>Height>0?(double)Width/Height:0;
}
public sealed record TheGamesDbCandidateSet(long TheGamesDbGameId,string GameName,DateTimeOffset UpdatedUtc,IReadOnlyList<TheGamesDbVisualAsset> Assets);

public interface ITheGamesDbCredentialStore
{
    Task<string?> LoadAsync(CancellationToken ct=default);
    Task SaveAsync(string apiKey,CancellationToken ct=default);
    Task DeleteAsync(CancellationToken ct=default);
}

[SupportedOSPlatform("windows")]
public sealed class TheGamesDbCredentialStore(AppPaths paths):ITheGamesDbCredentialStore
{
    private readonly DpapiFileProtector protector=new("thegamesdb-api-key");
    private string FilePath=>Path.Combine(paths.ConfigDirectory,"Secure","thegamesdb-key.dat");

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
        try{encrypted=protector.Protect(clear);var temporary=FilePath+".tmp-"+Guid.NewGuid().ToString("N");await File.WriteAllBytesAsync(temporary,encrypted,ct);File.Move(temporary,FilePath,true);}
        finally{CryptographicOperations.ZeroMemory(clear);if(encrypted is not null)CryptographicOperations.ZeroMemory(encrypted);}
    }

    public Task DeleteAsync(CancellationToken ct=default){ct.ThrowIfCancellationRequested();if(File.Exists(FilePath))File.Delete(FilePath);return Task.CompletedTask;}
}

public sealed class TheGamesDbApiClient(HttpClient http)
{
    public const string ApiRoot="https://api.thegamesdb.net/v1/";

    public async Task<TheGamesDbValidationResult> ValidateAsync(string apiKey,CancellationToken ct=default)
    {
        try
        {
            using var response=await SendAsync("API/Limit",apiKey,null,ct);
            if(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)return new(TheGamesDbValidationState.InvalidKey,"La API key no es válida.");
            if(!response.IsSuccessStatusCode)return new(TheGamesDbValidationState.Offline,"TheGamesDB no está disponible temporalmente.");
            return new(TheGamesDbValidationState.Connected,"TheGamesDB conectado.");
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){return new(TheGamesDbValidationState.Offline,"TheGamesDB no respondió a tiempo.");}
        catch(HttpRequestException){return new(TheGamesDbValidationState.Offline,"No se pudo conectar con TheGamesDB.");}
    }

    public async Task<(long Id,string Name)?> FindGameAsync(string gameName,string apiKey,CancellationToken ct=default)
    {
        using var response=await SendAsync("Games/ByGameName",apiKey,new Dictionary<string,string>{{"name",gameName.Trim()}},ct);
        if(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)throw new UnauthorizedAccessException("TheGamesDB rechazó la credencial.");
        response.EnsureSuccessStatusCode();using var document=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        if(!document.RootElement.TryGetProperty("data",out var data)||!data.TryGetProperty("games",out var games)||games.ValueKind!=JsonValueKind.Array)return null;
        var values=games.EnumerateArray().Select(item=>(Id:Long(item,"id"),Name:String(item,"game_title")??"")).Where(item=>item.Id>0&&!string.IsNullOrWhiteSpace(item.Name)).ToArray();
        var selected=values.OrderByDescending(item=>TitleScore(gameName,item.Name)).ThenBy(item=>item.Id).FirstOrDefault();return selected.Id>0?selected:null;
    }

    public async Task<IReadOnlyList<TheGamesDbVisualAsset>> GetImagesAsync(long gameId,string apiKey,CancellationToken ct=default)
    {
        using var response=await SendAsync("Games/Images",apiKey,new Dictionary<string,string>{{"games_id",gameId.ToString(CultureInfo.InvariantCulture)},{"filter[type]","fanart,boxart,clearlogo,screenshot"}},ct);
        if(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)throw new UnauthorizedAccessException("TheGamesDB rechazó la credencial.");
        response.EnsureSuccessStatusCode();using var document=JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        if(!document.RootElement.TryGetProperty("data",out var data)||!data.TryGetProperty("images",out var images)||images.ValueKind!=JsonValueKind.Object)return [];
        var original=ReadBaseUrl(data,"original");var thumbnail=ReadBaseUrl(data,"thumb");if(string.IsNullOrWhiteSpace(original))return [];
        if(!images.TryGetProperty(gameId.ToString(CultureInfo.InvariantCulture),out var items)||items.ValueKind!=JsonValueKind.Array)return [];
        var assets=new List<TheGamesDbVisualAsset>();
        foreach(var item in items.EnumerateArray())
        {
            var source=(String(item,"type")??"").ToLowerInvariant();var side=(String(item,"side")??"").ToLowerInvariant();
            var mapped=source switch{"fanart"=>TheGamesDbAssetType.FullscreenBackground,"screenshot"=>TheGamesDbAssetType.FullscreenBackground,"clearlogo"=>TheGamesDbAssetType.Logo,"boxart" when side=="front"=>TheGamesDbAssetType.Cover,_=>(TheGamesDbAssetType?)null};if(mapped is null)continue;
            var filename=String(item,"filename");if(string.IsNullOrWhiteSpace(filename))continue;var url=Combine(original,filename);if(url is null)continue;
            var (width,height)=Resolution(String(item,"resolution"));var thumb=Combine(thumbnail,filename);assets.Add(new("thegamesdb",Long(item,"id"),mapped.Value,url,thumb,width,height,MimeFromUrl(url),source,source=="screenshot"));
        }
        return assets;
    }

    private async Task<HttpResponseMessage> SendAsync(string relative,string apiKey,IReadOnlyDictionary<string,string>? parameters,CancellationToken ct)
    {
        var query=new List<string>{"apikey="+Uri.EscapeDataString(apiKey.Trim())};if(parameters is not null)query.AddRange(parameters.Select(value=>Uri.EscapeDataString(value.Key)+"="+Uri.EscapeDataString(value.Value)));
        using var request=new HttpRequestMessage(HttpMethod.Get,ApiRoot+relative+"?"+string.Join("&",query));request.Headers.UserAgent.ParseAdd("GameSyncHub/1.0");return await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
    }
    private static int TitleScore(string expected,string candidate){var left=Normalize(expected);var right=Normalize(candidate);if(left==right)return 1000;if(right.Contains(left,StringComparison.Ordinal)||left.Contains(right,StringComparison.Ordinal))return 500-Math.Abs(left.Length-right.Length);return left.Split(' ',StringSplitOptions.RemoveEmptyEntries).Intersect(right.Split(' ',StringSplitOptions.RemoveEmptyEntries),StringComparer.Ordinal).Count()*10;}
    private static string Normalize(string value)=>new string(value.Normalize(NormalizationForm.FormD).Where(character=>(CharUnicodeInfo.GetUnicodeCategory(character)!=UnicodeCategory.NonSpacingMark&&char.IsLetterOrDigit(character))||character==' ').Select(char.ToLowerInvariant).ToArray()).Trim();
    private static string? ReadBaseUrl(JsonElement data,string name)=>data.TryGetProperty("base_url",out var root)&&root.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString():null;
    private static string? Combine(string? root,string child){if(string.IsNullOrWhiteSpace(root)||!Uri.TryCreate(new Uri(root,UriKind.Absolute),child,out var uri)||uri.Scheme!=Uri.UriSchemeHttps)return null;return uri.AbsoluteUri;}
    private static (int Width,int Height) Resolution(string? value){if(string.IsNullOrWhiteSpace(value))return(0,0);var parts=value.Split('x','X');return parts.Length==2&&int.TryParse(parts[0],NumberStyles.None,CultureInfo.InvariantCulture,out var width)&&int.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out var height)?(width,height):(0,0);}
    private static string? String(JsonElement value,string name)=>value.TryGetProperty(name,out var item)&&item.ValueKind==JsonValueKind.String?item.GetString():null;
    private static long Long(JsonElement value,string name)=>value.TryGetProperty(name,out var item)&&item.TryGetInt64(out var result)?result:0;
    private static string? MimeFromUrl(string value)=>Path.GetExtension(new Uri(value).AbsolutePath).ToLowerInvariant() switch{".png"=>"image/png",".webp"=>"image/webp",".jpg" or ".jpeg"=>"image/jpeg",_=>null};
}

public sealed class TheGamesDbCandidateCatalog(AppPaths paths)
{
    private static readonly JsonSerializerOptions JsonOptions=new(){WriteIndented=true,Converters={new JsonStringEnumConverter()}};
    public async Task SaveAsync(TheGamesDbCandidateSet value,CancellationToken ct=default)
    {
        var directory=Path.Combine(paths.MetadataCacheDirectory,"TheGamesDB");Directory.CreateDirectory(directory);var path=Path.Combine(directory,"game-"+value.TheGamesDbGameId.ToString(CultureInfo.InvariantCulture)+".candidates.json");var temporary=path+".tmp-"+Guid.NewGuid().ToString("N");await File.WriteAllBytesAsync(temporary,JsonSerializer.SerializeToUtf8Bytes(value,JsonOptions),ct);File.Move(temporary,path,true);
    }
}

public interface ITheGamesDbVisualProvider
{
    Task<bool> IsConfiguredAsync(CancellationToken ct=default);
    Task<TheGamesDbCandidateSet?> DiscoverAsync(string gameName,CancellationToken ct=default);
}

public sealed class TheGamesDbVisualProvider(ITheGamesDbCredentialStore credentials,TheGamesDbApiClient api,TheGamesDbCandidateCatalog catalog,ILogger<TheGamesDbVisualProvider>? logger=null):ITheGamesDbVisualProvider
{
    public async Task<bool> IsConfiguredAsync(CancellationToken ct=default)=>!string.IsNullOrWhiteSpace(await credentials.LoadAsync(ct));
    public async Task<TheGamesDbCandidateSet?> DiscoverAsync(string gameName,CancellationToken ct=default)
    {
        var key=await credentials.LoadAsync(ct);if(string.IsNullOrWhiteSpace(key)||string.IsNullOrWhiteSpace(gameName))return null;
        try{var game=await api.FindGameAsync(gameName,key,ct);if(game is null){logger?.LogInformation("TheGamesDB: identidad no resuelta para {GameName}; 0 Fanarts.",gameName);return null;}var assets=await api.GetImagesAsync(game.Value.Id,key,ct);var result=new TheGamesDbCandidateSet(game.Value.Id,game.Value.Name,DateTimeOffset.UtcNow,assets);await catalog.SaveAsync(result,ct);logger?.LogInformation("TheGamesDB: {FanartCount} Fanarts para {GameName}; identidad={Identity}; assets filtrados válidos={AssetCount}.",assets.Count(value=>value.Type==TheGamesDbAssetType.FullscreenBackground&&value.SourceType.Equals("fanart",StringComparison.OrdinalIgnoreCase)),gameName,game.Value.Id,assets.Count);return result;}
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception ex) when(ex is HttpRequestException or UnauthorizedAccessException or JsonException){logger?.LogWarning(ex,"TheGamesDB: error API/credencial/respuesta para {GameName}; 0 Fanarts.",gameName);return null;}
    }
}
