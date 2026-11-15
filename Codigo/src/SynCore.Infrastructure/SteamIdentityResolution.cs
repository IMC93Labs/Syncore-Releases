using SynCore.Core;
using Microsoft.Win32;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SynCore.Infrastructure;

public sealed record SteamIdentityResolution(string AppId,string Origin);

public sealed partial class SteamInstallationIdentityResolver(IEnumerable<string>? steamRoots=null,bool includeRegistry=true)
{
    private readonly IReadOnlyList<string> configuredRoots=(steamRoots??[]).ToArray();

    public Task<SteamIdentityResolution?> ResolveAsync(GameCandidate analysis,CancellationToken ct=default)
    {
        var executable=analysis.ResolvedTarget??analysis.SourcePath;if(string.IsNullOrWhiteSpace(executable))return Task.FromResult<SteamIdentityResolution?>(null);var full=Path.GetFullPath(executable);var directory=Path.GetDirectoryName(full);if(directory is null)return Task.FromResult<SteamIdentityResolution?>(null);
        foreach(var nearby in NearbyDirectories(directory)){ct.ThrowIfCancellationRequested();var appId=ReadAppIdFile(Path.Combine(nearby,"steam_appid.txt"))??ReadShortcutAppId(nearby);if(appId is not null)return Task.FromResult<SteamIdentityResolution?>(new(appId,"Detectado mediante instalación de Steam"));}
        foreach(var library in DiscoverLibraries(ct)){ct.ThrowIfCancellationRequested();var steamApps=Path.Combine(library,"steamapps");if(!Directory.Exists(steamApps))continue;foreach(var manifest in Directory.EnumerateFiles(steamApps,"appmanifest_*.acf",SearchOption.TopDirectoryOnly)){var identity=ReadManifest(manifest,full);if(identity is not null)return Task.FromResult<SteamIdentityResolution?>(new(identity,"Detectado mediante instalación de Steam"));}}
        return Task.FromResult<SteamIdentityResolution?>(null);
    }

    private IEnumerable<string> DiscoverLibraries(CancellationToken ct)
    {
        var roots=configuredRoots.Concat(includeRegistry?RegistryRoots():[]).Where(Directory.Exists).Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToList();var result=new HashSet<string>(roots,StringComparer.OrdinalIgnoreCase);
        foreach(var root in roots){ct.ThrowIfCancellationRequested();var file=Path.Combine(root,"steamapps","libraryfolders.vdf");if(!File.Exists(file))continue;foreach(Match match in VdfPath().Matches(File.ReadAllText(file))){var path=match.Groups["path"].Value.Replace("\\\\","\\");if(Path.IsPathFullyQualified(path)&&Directory.Exists(path))result.Add(Path.GetFullPath(path));}}
        return result;
    }
    private static IEnumerable<string> RegistryRoots()
    {
        if(!OperatingSystem.IsWindows())yield break;foreach(var pair in new[]{(RegistryHive.CurrentUser,@"Software\Valve\Steam","SteamPath"),(RegistryHive.LocalMachine,@"Software\WOW6432Node\Valve\Steam","InstallPath"),(RegistryHive.LocalMachine,@"Software\Valve\Steam","InstallPath")})
        {
            string? value=null;try{using var baseKey=RegistryKey.OpenBaseKey(pair.Item1,RegistryView.Default);using var key=baseKey.OpenSubKey(pair.Item2);value=key?.GetValue(pair.Item3) as string;}catch{}if(!string.IsNullOrWhiteSpace(value))yield return value;
        }
    }
    private static IEnumerable<string> NearbyDirectories(string start){var current=new DirectoryInfo(start);for(var depth=0;depth<3&&current is not null;depth++,current=current.Parent)yield return current.FullName;}
    private static string? ReadAppIdFile(string path){if(!File.Exists(path))return null;try{return ValidAppId(File.ReadAllText(path).Trim());}catch(IOException){return null;}catch(UnauthorizedAccessException){return null;}}
    private static string? ReadShortcutAppId(string directory)
    {
        try{foreach(var file in Directory.EnumerateFiles(directory,"*.url",SearchOption.TopDirectoryOnly)){var match=SteamUrl().Match(File.ReadAllText(file));if(match.Success&&ValidAppId(match.Groups["id"].Value) is { } appId)return appId;}}catch(IOException){}catch(UnauthorizedAccessException){}return null;
    }
    private static string? ReadManifest(string path,string executable)
    {
        try
        {
            var filename=Path.GetFileNameWithoutExtension(path);if(!filename.StartsWith("appmanifest_",StringComparison.OrdinalIgnoreCase))return null;var fileAppId=ValidAppId(filename[12..]);if(fileAppId is null)return null;var text=File.ReadAllText(path);var appId=VdfAppId().Match(text);var installDir=VdfInstallDir().Match(text);if(!appId.Success||!installDir.Success||ValidAppId(appId.Groups["id"].Value)!=fileAppId)return null;var value=installDir.Groups["dir"].Value;if(string.IsNullOrWhiteSpace(value)||value.IndexOfAny(Path.GetInvalidFileNameChars())>=0||value is "." or "..")return null;var library=Directory.GetParent(Path.GetDirectoryName(path)!)?.FullName;if(library is null)return null;var installation=Path.GetFullPath(Path.Combine(library,"steamapps","common",value));return IsInside(executable,installation)?fileAppId:null;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException){return null;}
    }
    private static bool IsInside(string path,string parent){var normalized=Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));var candidate=Path.GetFullPath(path);return candidate.StartsWith(normalized+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);}
    public static string? ValidAppId(string? value)=>uint.TryParse(value,out var appId)&&appId>0?appId.ToString():null;
    public static string? ParseAppIdInput(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return null;var trimmed=value.Trim();if(ValidAppId(trimmed) is { } direct)return direct;var match=StoreUrl().Match(trimmed);return match.Success?ValidAppId(match.Groups["id"].Value):null;
    }
    [GeneratedRegex("\"path\"\\s*\"(?<path>[^\"]+)\"",RegexOptions.IgnoreCase)]private static partial Regex VdfPath();
    [GeneratedRegex("\"appid\"\\s*\"(?<id>\\d+)\"",RegexOptions.IgnoreCase)]private static partial Regex VdfAppId();
    [GeneratedRegex("\"installdir\"\\s*\"(?<dir>[^\"]+)\"",RegexOptions.IgnoreCase)]private static partial Regex VdfInstallDir();
    [GeneratedRegex("steam://(?:run|rungameid)/(?<id>\\d+)",RegexOptions.IgnoreCase)]private static partial Regex SteamUrl();
    [GeneratedRegex("^(?:https?://)?store\\.steampowered\\.com/app/(?<id>\\d+)(?:/|$)",RegexOptions.IgnoreCase)]private static partial Regex StoreUrl();
}

public sealed class SteamIdentityCorrectionStore
{
    private readonly string path;private readonly SemaphoreSlim gate=new(1,1);
    public SteamIdentityCorrectionStore(AppPaths paths)=>path=Path.Combine(paths.ConfigDirectory,"steam-identity-corrections.json");
    public async Task<string?> FindAsync(GameCandidate analysis,CancellationToken ct=default)
    {
        await gate.WaitAsync(ct);try{var values=await ReadAsync(ct);foreach(var key in Keys(analysis))if(values.TryGetValue(key,out var appId)&&SteamInstallationIdentityResolver.ValidAppId(appId) is { } valid)return valid;return null;}finally{gate.Release();}
    }
    public async Task RememberAsync(GameCandidate analysis,string appId,CancellationToken ct=default)
    {
        appId=SteamInstallationIdentityResolver.ValidAppId(appId)??throw new ArgumentException("AppID no válido.",nameof(appId));await gate.WaitAsync(ct);try{var values=await ReadAsync(ct);foreach(var key in Keys(analysis))values[key]=appId;Directory.CreateDirectory(Path.GetDirectoryName(path)!);var temporary=path+"."+Guid.NewGuid().ToString("N")+".tmp";try{await File.WriteAllTextAsync(temporary,JsonSerializer.Serialize(values),ct);File.Move(temporary,path,true);}finally{if(File.Exists(temporary))File.Delete(temporary);}}finally{gate.Release();}
    }
    private async Task<Dictionary<string,string>> ReadAsync(CancellationToken ct){if(!File.Exists(path))return new(StringComparer.OrdinalIgnoreCase);try{return JsonSerializer.Deserialize<Dictionary<string,string>>(await File.ReadAllTextAsync(path,ct)) is { } values?new(values,StringComparer.OrdinalIgnoreCase):new(StringComparer.OrdinalIgnoreCase);}catch(JsonException){return new(StringComparer.OrdinalIgnoreCase);}}
    private static IEnumerable<string> Keys(GameCandidate analysis)
    {
        var executable=analysis.ResolvedTarget??analysis.SourcePath;if(!string.IsNullOrWhiteSpace(executable)){yield return "path:"+Path.GetFullPath(executable).ToUpperInvariant();yield return "exe:"+Path.GetFileName(executable).ToUpperInvariant();}
        foreach(var name in new[]{analysis.ProductName,analysis.FileDescription,analysis.SuggestedName}.Where(value=>!string.IsNullOrWhiteSpace(value)).Select(GameMetadataAssistant.NormalizeSearchText).Where(value=>value.Length>0).Distinct(StringComparer.OrdinalIgnoreCase))yield return "name:"+name.ToUpperInvariant();
    }
}

public sealed class SteamTitleAliasResolver
{
    public string NormalizeSymbols(string value)=>value.Replace("\u0394"," Delta ",StringComparison.OrdinalIgnoreCase).Replace("\u2206"," Delta ",StringComparison.OrdinalIgnoreCase);
    public IReadOnlyList<string> Expand(string value)
    {
        var normalized=GameMetadataAssistant.NormalizeSearchVariant(NormalizeSymbols(value));var compact=normalized.Replace(" ","",StringComparison.Ordinal).ToUpperInvariant();var result=new List<string>();
        if(compact=="MGSDELTA")result.Add("Metal Gear Solid Delta Snake Eater");
        if(compact.StartsWith("MGS",StringComparison.Ordinal))result.Add("Metal Gear Solid "+normalized[Math.Min(normalized.Length,3)..].Trim());
        if(compact.StartsWith("RDR",StringComparison.Ordinal))result.Add("Red Dead Redemption "+normalized[Math.Min(normalized.Length,3)..].Trim());
        if(compact.StartsWith("PROJECTCARS",StringComparison.Ordinal)){var suffix=compact["PROJECTCARS".Length..];result.Add("Project CARS"+(suffix.Length>0?" "+suffix:""));}
        if(compact.StartsWith("PCARS",StringComparison.Ordinal)){var suffix=compact["PCARS".Length..];result.Add("Project CARS"+(suffix.Length>0?" "+suffix:""));}
        return result.Select(value=>string.Join(' ',value.Split(' ',StringSplitOptions.RemoveEmptyEntries))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
