using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SynCore.Core;

namespace SynCore.App.Services;

public readonly record struct SemanticVersion(int Major,int Minor,int Patch) : IComparable<SemanticVersion>
{
    public static bool TryParse(string? value,out SemanticVersion version)
    {
        version=default;if(string.IsNullOrWhiteSpace(value))return false;value=value.Trim();if(value.StartsWith('v'))value=value[1..];
        var parts=value.Split('.',StringSplitOptions.TrimEntries);if(parts.Length!=3)return false;
        return int.TryParse(parts[0],NumberStyles.None,CultureInfo.InvariantCulture,out var major)&&int.TryParse(parts[1],NumberStyles.None,CultureInfo.InvariantCulture,out var minor)&&int.TryParse(parts[2],NumberStyles.None,CultureInfo.InvariantCulture,out var patch)&&major>=0&&minor>=0&&patch>=0&&(version=new(major,minor,patch)).Major>=0;
    }
    public int CompareTo(SemanticVersion other){var value=Major.CompareTo(other.Major);if(value!=0)return value;value=Minor.CompareTo(other.Minor);return value!=0?value:Patch.CompareTo(other.Patch);}
    public override string ToString()=>$"{Major}.{Minor}.{Patch}";
}

public sealed record UpdateManifest(int SchemaVersion,string Version,string Channel,string Asset,string Sha256,DateTimeOffset PublishedAt,string MinimumUpdaterVersion,string? NotesEn=null,string? NotesEs=null,[property:JsonPropertyName("notes")] Dictionary<string,string>? LocalizedNotes=null,string? SourceCommit=null,long Size=0,string? ProductVersion=null);
public sealed record UpdateCheckResult(bool IsAvailable,string Message,UpdateManifest? Manifest=null,Uri? AssetUri=null,Uri? ReleaseUri=null,string? Notes=null)
{
    public static UpdateCheckResult None(string message)=>new(false,message);
    public static UpdateCheckResult Available(UpdateManifest manifest,Uri asset,Uri release,string? notes)=>new(true,$"Actualización disponible: {manifest.Version}",manifest,asset,release,notes);
}
public sealed record UpdateDownloadResult(bool Success,string Message,string? FilePath=null,UpdateManifest? Manifest=null);
public sealed record SetupUpdatePlan(Guid OperationId,string Nonce,string SetupPath,long ExpectedSetupSize,string ExpectedSetupSha256,string JournalPath,string InstalledExecutable,string HelperExecutable,int CurrentProcessId,string TargetVersion,string SourceCommit,string ProductVersion);
public sealed record UpdateInstallResult(bool Success,string Message,SetupUpdatePlan? Plan=null);

public interface IPublicReleaseUpdater
{
    string? InstallationProblem => null;
    Task<UpdateCheckResult> CheckAsync(bool manual,CancellationToken ct=default);
    Task<UpdateDownloadResult> DownloadAsync(UpdateCheckResult update,IProgress<double?>? progress=null,CancellationToken ct=default);
    Task<UpdateInstallResult> PrepareInstallAsync(UpdateDownloadResult download,Func<bool> isSafeToClose,CancellationToken ct=default);
}

public sealed class StartupUpdateCheckCoordinator
{
    private readonly IPublicReleaseUpdater updater;private readonly object gate=new();private Task<UpdateCheckResult?>? check;
    public StartupUpdateCheckCoordinator(IPublicReleaseUpdater updater)=>this.updater=updater;
    internal Task<UpdateCheckResult?> CheckOnceAsync(CancellationToken ct=default)
    {
        lock(gate)return check??=Task.Run<UpdateCheckResult?>(async()=>await updater.CheckAsync(false,ct),ct);
    }
}

internal sealed class StartupUpdatePromptCoordinator
{
    private UpdateCheckResult? pending;private bool handled;
    internal void Queue(UpdateCheckResult? result){if(!handled&&result?.IsAvailable==true)pending=result;}
    internal bool TryTake(bool libraryReady,bool desktopVisible,bool consoleActive,out UpdateCheckResult? result)
    {
        result=null;if(handled||pending is null||!libraryReady||!desktopVisible||consoleActive)return false;
        result=pending;pending=null;handled=true;return true;
    }
    internal bool TryTakeForConsole(bool consoleReady,bool transitionActive,out UpdateCheckResult? result)
    {
        result=null;if(handled||pending is null||!consoleReady||transitionActive)return false;
        result=pending;pending=null;handled=true;return true;
    }
}

public sealed class PublicReleaseUpdater : IPublicReleaseUpdater
{
    internal const string LatestVersionMessage="Ya tienes la última versión disponible.";
    public const string Owner="IMC93Labs";
    public const string Repository="Syncore-Releases";
    public const string StableChannel="stable";
    public const string ManifestAssetName="update.json";
    public const string LatestManifestUrl="https://github.com/IMC93Labs/Syncore-Releases/releases/latest/download/update.json";
    public const string MinimumUpdaterVersion="1.1.0";
    private readonly Uri releasesUri;
    private readonly bool allowLoopback;
    private static readonly Uri latestManifestUri=new(LatestManifestUrl);
    private readonly JsonSerializerOptions jsonOptions=new(){PropertyNameCaseInsensitive=true};
    private readonly HttpClient http;
    private readonly string updatesRoot;
    private readonly object checkGate=new();
    private Task<UpdateCheckResult>? activeCheck;

    public PublicReleaseUpdater(HttpClient http,ISettingsRepository settings) : this(http,settings,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SynCore","Updates")) {}
    public PublicReleaseUpdater(HttpClient http,ISettingsRepository settings,string updatesRoot,Uri? releasesUri=null,bool allowLoopback=false){this.http=http;_=settings;this.updatesRoot=updatesRoot;this.releasesUri=releasesUri??new($"https://api.github.com/repos/{Owner}/{Repository}/releases");this.allowLoopback=allowLoopback;if(allowLoopback&&!IsLoopbackFeed(this.releasesUri))throw new ArgumentException("El feed E2E debe ser loopback local.");}

    public Task<UpdateCheckResult> CheckAsync(bool manual,CancellationToken ct=default)
    {
        Task<UpdateCheckResult> check;
        lock(checkGate)
        {
            if(activeCheck is null||activeCheck.IsCompleted)activeCheck=CheckCoreAsync(manual,ct);
            check=activeCheck;
        }
        return ct.CanBeCanceled?check.WaitAsync(ct):check;
    }

    private async Task<UpdateCheckResult> CheckCoreAsync(bool manual,CancellationToken ct)
    {
        try
        {
            using var request=new HttpRequestMessage(HttpMethod.Get,releasesUri);request.Headers.UserAgent.ParseAdd("GameSyncHub/"+AppVersionInfo.Version);
            using var response=await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
            if(!response.IsSuccessStatusCode)
            {
                if(await IsRateLimitedAsync(response,ct))
                {
                    await WriteDiagnosticAsync("GitHub API limitada; actualización comprobada mediante manifiesto Latest.");
                    return await CheckLatestManifestAsync(ct);
                }
            return UpdateCheckResult.None($"No se pudieron comprobar las actualizaciones en este momento. GitHub respondió con el código {(int)response.StatusCode}.");
            }
            var releases=JsonSerializer.Deserialize<List<GitHubRelease>>(await response.Content.ReadAsStringAsync(ct),jsonOptions)??[];
            foreach(var release in releases.Where(value=>!value.Draft&&!value.Prerelease))
            {
                var manifestAsset=release.Assets.FirstOrDefault(value=>value.Name.Equals(ManifestAssetName,StringComparison.Ordinal));
                if(manifestAsset is null||!TryCreateTrustedUri(manifestAsset.BrowserDownloadUrl,out var manifestUri))continue;
                var manifest=await ReadManifestAsync(manifestUri,ct);var expectedAsset=SetupAssetName(manifest.Version);
                var exeAsset=release.Assets.FirstOrDefault(value=>value.Name.Equals(expectedAsset,StringComparison.Ordinal));
                if(exeAsset is null)continue;
                if(!TryCreateTrustedUri(exeAsset.BrowserDownloadUrl,out var assetUri)||!TryCreateTrustedUri(release.HtmlUrl,out var releaseUri))return UpdateCheckResult.None("URL de actualización no segura.");
                var validation=ValidateManifest(manifest,release,exeAsset);
                if(validation is not null)return UpdateCheckResult.None(validation);
                var current=SemanticVersion.TryParse(AppVersionInfo.Version,out var currentVersion)?currentVersion:new(0,0,0);
                var remote=SemanticVersion.TryParse(manifest.Version,out var remoteVersion)?remoteVersion:current;
                if(remote.CompareTo(current)<=0)return UpdateCheckResult.None(LatestVersionMessage);
                return UpdateCheckResult.Available(manifest,assetUri,releaseUri,SelectLocalizedNotes(release.Body,manifest));
            }
            return UpdateCheckResult.None(LatestVersionMessage);
        }
        catch(Exception ex)when(ex is HttpRequestException or TaskCanceledException or JsonException or IOException)
        {
            return UpdateCheckResult.None("No se pudo comprobar actualizaciones: "+ex.Message);
        }
    }

    private async Task<UpdateCheckResult> CheckLatestManifestAsync(CancellationToken ct)
    {
        try
        {
            var manifest=await ReadManifestAsync(latestManifestUri,ct);
            if(!SemanticVersion.TryParse(manifest.Version,out var version))return UpdateCheckResult.None("Versión SemVer inválida.");
            var tag="v"+version;
            var assetName=SetupAssetName(manifest.Version);var assetUrl=$"https://github.com/{Owner}/{Repository}/releases/download/{tag}/{assetName}";
            var releaseUrl=$"https://github.com/{Owner}/{Repository}/releases/tag/{tag}";
            if(!TryCreateHttpsUri(assetUrl,out var assetUri)||!TryCreateHttpsUri(releaseUrl,out var releaseUri))return UpdateCheckResult.None("URL de actualización no segura.");
            var release=new GitHubRelease(tag,releaseUrl,false,false,null,[new GitHubAsset(assetName,assetUrl,manifest.Size)]);
            var validation=ValidateManifest(manifest,release,release.Assets[0]);
            if(validation is not null)return UpdateCheckResult.None(validation);
            var current=SemanticVersion.TryParse(AppVersionInfo.Version,out var currentVersion)?currentVersion:new(0,0,0);
            if(version.CompareTo(current)<=0)return UpdateCheckResult.None(LatestVersionMessage);
            return UpdateCheckResult.Available(manifest,assetUri,releaseUri,SelectLocalizedNotes(null,manifest));
        }
        catch(Exception ex)when(ex is HttpRequestException or TaskCanceledException or JsonException or IOException)
        {
            await WriteDiagnosticAsync("LatestManifestFailed "+ex.GetType().Name+": "+ex.Message);
            return UpdateCheckResult.None("No se pudo comprobar actualizaciones mediante manifiesto Latest: "+ex.Message);
        }
    }

    public async Task<UpdateDownloadResult> DownloadAsync(UpdateCheckResult update,IProgress<double?>? progress=null,CancellationToken ct=default)
    {
        if(!update.IsAvailable||update.Manifest is null||update.AssetUri is null)return new(false,"No hay actualización descargable.");
        var expectedAsset=SetupAssetName(update.Manifest.Version);
        if(!SemanticVersion.TryParse(update.Manifest.Version,out _)||update.Manifest.SchemaVersion!=1||update.Manifest.Asset!=expectedAsset||update.Manifest.Size<=0||!IsTrustedUri(update.AssetUri))return new(false,"Paquete de actualización no válido.");
        var directory=Path.Combine(updatesRoot,update.Manifest.Version);
        Directory.CreateDirectory(directory);var path=Path.Combine(directory,expectedAsset);var temp=path+".download";
        await WriteDiagnosticAsync($"DownloadStart version={update.Manifest.Version} uri={update.AssetUri}");
        try
        {
            using var response=await http.GetAsync(update.AssetUri,HttpCompletionOption.ResponseHeadersRead,ct);if(!response.IsSuccessStatusCode)return new(false,$"Descarga fallida: {(int)response.StatusCode}.");
            await using(var source=await response.Content.ReadAsStreamAsync(ct))await using(var target=File.Create(temp))
            {
                var buffer=new byte[1024*128];long read=0,total=response.Content.Headers.ContentLength??-1;int chunk;
                while((chunk=await source.ReadAsync(buffer,ct))>0){await target.WriteAsync(buffer.AsMemory(0,chunk),ct);read+=chunk;progress?.Report(total>0?read*100d/total:null);}
            }
            File.Move(temp,path,true);var length=new FileInfo(path).Length;if(length!=update.Manifest.Size){File.Delete(path);return new(false,"El tamaño de la descarga no coincide.");}var hash=await Sha256FileAsync(path,ct);
            if(!hash.Equals(NormalizeSha(update.Manifest.Sha256),StringComparison.OrdinalIgnoreCase)){File.Delete(path);await WriteDiagnosticAsync($"DownloadHashMismatch expected={update.Manifest.Sha256} actual={hash}");return new(false,"SHA-256 de la descarga no coincide.");}
            await WriteDiagnosticAsync($"DownloadVerified path={path} sha256={hash}");
            return new(true,"Actualización descargada y verificada.",path,update.Manifest);
        }
        catch(Exception ex)when(ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            TryDelete(temp);await WriteDiagnosticAsync("DownloadFailed "+ex.GetType().Name+": "+ex.Message);return new(false,"No se pudo descargar la actualización: "+ex.Message);
        }
    }

    public string? InstallationProblem => Environment.ProcessPath is {} current && IsOfficialInstallPath(current)
        ? null
        : "Esta copia de SYNCORE es de prueba o portátil. Para actualizar la instalación, cierra esta copia y abre SYNCORE desde el acceso oficial de Windows (Program Files), o ejecuta el instalador oficial descargado. No se ha iniciado ninguna instalación.";

    public async Task<UpdateInstallResult> PrepareInstallAsync(UpdateDownloadResult download,Func<bool> isSafeToClose,CancellationToken ct=default)
    {
        if(!download.Success||download.FilePath is null||download.Manifest is null)return new(false,download.Message);
        await WriteDiagnosticAsync($"PrepareStart version={download.Manifest.Version} file={download.FilePath}");
        if(!isSafeToClose()){await WriteDiagnosticAsync("PrepareBlocked unsafe-state");return new(false,"Esperando a que finalice una operación crítica antes de actualizar.");}
        try
        {
            var current=Environment.ProcessPath??throw new InvalidOperationException("No se pudo resolver SynCore.exe.");
            if(InstallationProblem is {} problem){await WriteDiagnosticAsync("PrepareBlocked unofficial-instance");return new(false,problem);}
            var plan=await SetupUpdateTransaction.PrepareAsync(current,download,updatesRoot,ct);
            if(!isSafeToClose())return new(false,"Esperando a que finalice una operación crítica antes de actualizar.");
            return new(true,"Actualización preparada.",plan);
        }
        catch(Exception ex)when(ex is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException or JsonException or OperationCanceledException)
        {await WriteDiagnosticAsync("PrepareFailed "+ex.GetType().Name+": "+ex.Message);return new(false,"No se pudo preparar la actualización: "+ex.Message);}
    }

    public static string? ValidateManifest(UpdateManifest manifest,GitHubRelease release,GitHubAsset exeAsset)
    {
        if(manifest.SchemaVersion!=1)return "Manifest con schema inválido.";
        if(!manifest.Channel.Equals(StableChannel,StringComparison.OrdinalIgnoreCase))return "Canal no estable.";
        if(!SemanticVersion.TryParse(manifest.Version,out var version))return "Versión SemVer inválida.";
        var expectedAsset=SetupAssetName(manifest.Version);if(!manifest.Asset.Equals(expectedAsset,StringComparison.Ordinal)||!exeAsset.Name.Equals(expectedAsset,StringComparison.Ordinal))return "Asset no permitido.";
        if(!release.TagName.Equals("v"+version,StringComparison.OrdinalIgnoreCase))return "Tag y manifest no coinciden.";
        if(!SemanticVersion.TryParse(manifest.MinimumUpdaterVersion,out var minimum)||!SemanticVersion.TryParse(AppVersionInfo.Version,out var current)||minimum.CompareTo(current)>0)return "MinimumUpdaterVersion inválida o requiere un updater posterior.";
        if(!SetupUpdateTransaction.IsHex(manifest.SourceCommit,40))return "SourceCommit inválido.";
        if(manifest.ProductVersion!=$"{manifest.Version}+{manifest.SourceCommit}")return "ProductVersion y SourceCommit no coinciden.";
        if(manifest.Size<=0||exeAsset.Size!=manifest.Size)return "Tamaño de asset incoherente.";
        return !SetupUpdateTransaction.IsHex(manifest.Sha256,64)?"SHA-256 inválido.":null;
    }
    public static async Task<string> Sha256FileAsync(string path,CancellationToken ct=default){await using var stream=File.OpenRead(path);return Convert.ToHexString(await SHA256.HashDataAsync(stream,ct));}
    internal static string NormalizeSha(string value)=>value.Replace(" ","",StringComparison.Ordinal).Replace("-","",StringComparison.Ordinal).Trim().ToUpperInvariant();
    private async Task<UpdateManifest> ReadManifestAsync(Uri uri,CancellationToken ct){using var response=await http.GetAsync(uri,ct);response.EnsureSuccessStatusCode();return ParseInstallerManifest(await response.Content.ReadAsStringAsync(ct));}
    internal static UpdateManifest ParseInstallerManifest(string json)
    {
        using var document=JsonDocument.Parse(json);var root=document.RootElement;
        JsonElement Required(string name){if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty(name,out var value))throw new JsonException($"Falta el campo obligatorio '{name}'.");return value;}
        string Read(string name){var value=Required(name);if(value.ValueKind!=JsonValueKind.String||string.IsNullOrWhiteSpace(value.GetString()))throw new JsonException($"El campo obligatorio '{name}' no es válido.");return value.GetString()!;}
        int ReadInt(string name){var value=Required(name);if(value.ValueKind!=JsonValueKind.Number||!value.TryGetInt32(out var result))throw new JsonException($"El campo obligatorio '{name}' no es válido.");return result;}
        long ReadLong(string name){var value=Required(name);if(value.ValueKind!=JsonValueKind.Number||!value.TryGetInt64(out var result))throw new JsonException($"El campo obligatorio '{name}' no es válido.");return result;}
        return new(ReadInt("schema"),Read("version"),Read("channel"),Read("assetName"),Read("sha256"),default,Read("minimumUpdaterVersion"),SourceCommit:Read("sourceCommit"),Size:ReadLong("size"),ProductVersion:Read("productVersion"));
    }
    public static string SetupAssetName(string version)=>SemanticVersion.TryParse(version,out var parsed)?$"{(parsed.Major>=2?"SynCore-Setup-v":LegacyGameSyncHubCompatibility.SetupUpdateAssetPrefix)}{parsed}.exe":string.Empty;
    internal static bool IsOfficialInstallPath(string path,string? programFiles=null){programFiles??=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);var full=Path.GetFullPath(path);var root=Path.GetFullPath(programFiles);return full.Equals(Path.Combine(root,"SYNCORE",ProductIdentity.ExecutableFileName),StringComparison.OrdinalIgnoreCase)||full.Equals(Path.Combine(root,LegacyGameSyncHubCompatibility.InstallDirectoryName,ProductIdentity.ExecutableFileName),StringComparison.OrdinalIgnoreCase);}
    private static bool TryCreateHttpsUri(string value,out Uri uri)=>Uri.TryCreate(value,UriKind.Absolute,out uri!)&&uri.Scheme.Equals(Uri.UriSchemeHttps,StringComparison.OrdinalIgnoreCase);
    private bool TryCreateTrustedUri(string value,out Uri uri)=>Uri.TryCreate(value,UriKind.Absolute,out uri!)&&IsTrustedUri(uri);
    private bool IsTrustedUri(Uri uri)=>uri.Scheme==Uri.UriSchemeHttps||allowLoopback&&IsLoopbackFeed(uri);
    internal static bool IsLoopbackFeed(Uri uri)=>uri.Scheme==Uri.UriSchemeHttp&&uri.IsLoopback&&string.IsNullOrEmpty(uri.UserInfo);
    private static async Task<bool> IsRateLimitedAsync(HttpResponseMessage response,CancellationToken ct)
    {
        if(response.StatusCode==HttpStatusCode.TooManyRequests)return true;
        if(response.StatusCode!=HttpStatusCode.Forbidden)return false;
        if(response.Headers.TryGetValues("X-RateLimit-Remaining",out var remaining)&&remaining.Any(value=>value.Trim().Equals("0",StringComparison.Ordinal)))return true;
        var body=await response.Content.ReadAsStringAsync(ct);
        return body.Contains("rate limit",StringComparison.OrdinalIgnoreCase);
    }
    internal static string? SelectLocalizedNotes(string? body,UpdateManifest manifest,CultureInfo? culture=null)
    {
        var selectedCulture=culture??CultureInfo.CurrentUICulture;var notes=ReadLocalizedSections(body);
        if(!string.IsNullOrWhiteSpace(manifest.NotesEn))notes["en"]=manifest.NotesEn;
        if(!string.IsNullOrWhiteSpace(manifest.NotesEs))notes["es"]=manifest.NotesEs;
        if(manifest.LocalizedNotes is not null)foreach(var entry in manifest.LocalizedNotes.Where(entry=>!string.IsNullOrWhiteSpace(entry.Key)&&!string.IsNullOrWhiteSpace(entry.Value)))notes[NormalizeCultureKey(entry.Key)]=entry.Value;
        foreach(var key in new[]{NormalizeCultureKey(selectedCulture.Name),NormalizeCultureKey(selectedCulture.TwoLetterISOLanguageName),"en"}.Where(value=>value.Length>0).Distinct(StringComparer.OrdinalIgnoreCase))if(notes.TryGetValue(key,out var localized))return SummarizeNotes(localized);
        return SummarizeNotes(body);
    }
    private static Dictionary<string,string> ReadLocalizedSections(string? body)
    {
        var result=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);if(string.IsNullOrWhiteSpace(body))return result;
        string? language=null;var lines=new List<string>();
        void Commit(){if(language is not null&&lines.Count>0)result[language]=string.Join(Environment.NewLine,lines);lines.Clear();}
        foreach(var raw in body.Replace("\r",string.Empty,StringComparison.Ordinal).Split('\n'))
        {
            var detected=ResolveCultureHeading(raw);
            if(detected is not null){Commit();language=detected;continue;}if(language is not null)lines.Add(raw);
        }
        Commit();return result;
    }
    private static string NormalizeCultureKey(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return string.Empty;var candidate=value.Trim().Replace('_','-');
        try{return CultureInfo.GetCultureInfo(candidate).Name;}catch(CultureNotFoundException){return candidate;}
    }
    private static string? ResolveCultureHeading(string raw)
    {
        var trimmed=raw.Trim();if(!trimmed.StartsWith('#'))return null;var label=trimmed.TrimStart('#').Trim().TrimEnd(':').Trim();if(label.Length==0)return null;
        try{return CultureInfo.GetCultureInfo(label.Replace('_','-')).Name;}catch(CultureNotFoundException){}
        return CultureInfo.GetCultures(CultureTypes.NeutralCultures|CultureTypes.SpecificCultures).OrderBy(value=>value.IsNeutralCulture?0:1).FirstOrDefault(value=>value.EnglishName.Equals(label,StringComparison.OrdinalIgnoreCase)||value.NativeName.Equals(label,StringComparison.OrdinalIgnoreCase)||value.DisplayName.Equals(label,StringComparison.OrdinalIgnoreCase))?.Name;
    }
    private static string? SummarizeNotes(string? body)=>string.IsNullOrWhiteSpace(body)?null:string.Join(Environment.NewLine,body.Replace("\r",string.Empty,StringComparison.Ordinal).Split('\n').Select(value=>value.Trim()).Where(value=>value.Length>0&&!value.StartsWith('#')&&!value.All(character=>character is '-' or '_' or '*')).Take(12));
    private async Task WriteDiagnosticAsync(string message){try{Directory.CreateDirectory(updatesRoot);await File.AppendAllTextAsync(Path.Combine(updatesRoot,"updater.log"),$"{DateTimeOffset.UtcNow:O}|{message}{Environment.NewLine}",Encoding.UTF8);}catch{}}
    private static void TryDelete(string path){try{if(File.Exists(path))File.Delete(path);}catch{}}
}

public sealed record GitHubRelease(
    [property:JsonPropertyName("tag_name")] string TagName,
    [property:JsonPropertyName("html_url")] string HtmlUrl,
    [property:JsonPropertyName("draft")] bool Draft,
    [property:JsonPropertyName("prerelease")] bool Prerelease,
    [property:JsonPropertyName("body")] string? Body,
    [property:JsonPropertyName("assets")] List<GitHubAsset> Assets);
public sealed record GitHubAsset([property:JsonPropertyName("name")] string Name,[property:JsonPropertyName("browser_download_url")] string BrowserDownloadUrl,[property:JsonPropertyName("size")] long Size=0);
