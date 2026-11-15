using System.Text.RegularExpressions;
using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed class LaunchTargetResolver(IShortcutInspectionService shortcuts,Func<string,string>? expandVariables=null,int maxDepth=8):ILaunchTargetResolver
{
    private static readonly Regex QuotedPath=new("[\\\"](?<path>[^\\\"\\r\\n]+\\.(?:exe|bat|cmd|lnk))[\\\"]",RegexOptions.IgnoreCase|RegexOptions.Compiled);
    private static readonly Regex PlainPath=new(@"(?<![\w.])(?<path>[^\s\""&|<>]+\.(?:exe|bat|cmd|lnk))",RegexOptions.IgnoreCase|RegexOptions.Compiled);
    private static readonly string[] Avoid=["launcher","updater","update","uninstall","unins","setup","installer","crashreporter","helper","cmd","powershell"];
    private static readonly HashSet<string> CommandWrappers=new(["cmd","powershell","pwsh","wscript","cscript"],StringComparer.OrdinalIgnoreCase);
    private readonly Func<string,string> expand=expandVariables??Environment.ExpandEnvironmentVariables;

    public async Task<LaunchTargetResolution> ResolveAsync(string launchPath,CancellationToken ct=default)
    {
        var launch=Path.GetFullPath(launchPath);var warnings=new List<string>();if(!File.Exists(launch))return new(false,launch,null,null,Path.GetDirectoryName(launch),null,false,["El launcher no existe."]);
        var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);string? arguments=null,working=null,icon=null;var complex=false;
        var resolved=await ResolveNodeAsync(launch,0,visited,warnings,value=>arguments??=value,value=>working??=value,value=>icon??=value,()=>complex=true,ct);if(string.IsNullOrWhiteSpace(resolved)||!Path.IsPathFullyQualified(resolved)||!Path.GetExtension(resolved).Equals(".exe",StringComparison.OrdinalIgnoreCase)||!File.Exists(resolved))resolved=null;
        return new(resolved is not null,launch,resolved,arguments,working??Path.GetDirectoryName(launch),icon,complex,warnings);
    }

    private async Task<string?> ResolveNodeAsync(string path,int depth,ISet<string> visited,List<string> warnings,Action<string?> captureArguments,Action<string?> captureWorking,Action<string?> captureIcon,Action markComplex,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();if(depth>maxDepth){warnings.Add("Se alcanzó el límite de resolución del launcher.");markComplex();return null;}path=Path.GetFullPath(path);if(!visited.Add(path)){warnings.Add("Se detectó un ciclo entre launchers.");markComplex();return null;}if(!File.Exists(path)){warnings.Add($"No existe {Path.GetFileName(path)}.");return null;}
        var extension=Path.GetExtension(path).ToLowerInvariant();if(extension==".exe")return path;
        if(extension==".lnk")
        {
            var shortcut=await shortcuts.InspectAsync(path,ct);warnings.AddRange(shortcut.Warnings);captureArguments(shortcut.Arguments);captureWorking(shortcut.WorkingDirectory);captureIcon(shortcut.IconLocation);if(string.IsNullOrWhiteSpace(shortcut.TargetPath)){markComplex();return null;}var shortcutBase=shortcut.WorkingDirectory??Path.GetDirectoryName(path)!;var target=ResolvePath(shortcut.TargetPath,shortcutBase);
            if(IsCommandWrapper(target))
            {
                foreach(var candidate in ExtractCandidates(shortcut.Arguments,shortcutBase).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(value=>Score(value,shortcutBase))){var resolved=await ResolveNodeAsync(candidate,depth+1,visited,warnings,captureArguments,captureWorking,captureIcon,markComplex,ct);if(resolved is not null){warnings.Add($"Se resolvió {Path.GetFileName(path)} mediante el EXE declarado en sus argumentos.");return resolved;}}
                warnings.Add("El acceso directo usa un intérprete de comandos, pero no declara un EXE resoluble de forma segura.");markComplex();return null;
            }
            return await ResolveNodeAsync(target,depth+1,visited,warnings,captureArguments,captureWorking,captureIcon,markComplex,ct);
        }
        if(extension is not (".bat" or ".cmd")){markComplex();warnings.Add("Tipo de launcher no compatible.");return null;}
        string text;try{var info=new FileInfo(path);if(info.Length>512*1024){warnings.Add("El script es demasiado grande para analizarlo con seguridad.");markComplex();return null;}text=await File.ReadAllTextAsync(path,ct);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){warnings.Add(ex.Message);return null;}
        var baseDirectory=Path.GetDirectoryName(path)!;var candidates=new List<string>();foreach(var raw in text.Split(['\r','\n'],StringSplitOptions.RemoveEmptyEntries)){ct.ThrowIfCancellationRequested();var line=raw.Trim();if(line.Length==0||line.StartsWith("rem ",StringComparison.OrdinalIgnoreCase)||line.StartsWith("::",StringComparison.Ordinal))continue;candidates.AddRange(ExtractCandidates(line,baseDirectory));}
        foreach(var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(value=>Score(value,baseDirectory))){var resolved=await ResolveNodeAsync(candidate,depth+1,visited,warnings,captureArguments,captureWorking,captureIcon,markComplex,ct);if(resolved is not null)return resolved;}
        warnings.Add("El script no contiene un EXE resoluble de forma segura.");markComplex();return null;
    }
    private IEnumerable<string> ExtractCandidates(string? commandLine,string baseDirectory){if(string.IsNullOrWhiteSpace(commandLine))yield break;var expanded=expand(commandLine);var found=new HashSet<string>(StringComparer.OrdinalIgnoreCase);foreach(Match match in QuotedPath.Matches(expanded))if(TryResolveCandidate(match.Groups["path"].Value,baseDirectory) is { } quoted&&found.Add(quoted))yield return quoted;foreach(Match match in PlainPath.Matches(expanded))if(TryResolveCandidate(match.Groups["path"].Value,baseDirectory) is { } plain&&found.Add(plain))yield return plain;}
    private static string? TryResolveCandidate(string value,string baseDirectory){var cleaned=value.Trim().Trim('"');if(cleaned.Length==0)return null;try{return ResolvePath(cleaned,baseDirectory);}catch(Exception ex)when(ex is ArgumentException or NotSupportedException or PathTooLongException){return null;}}
    private static bool IsCommandWrapper(string path)=>CommandWrappers.Contains(Path.GetFileNameWithoutExtension(path));
    private static int Score(string value,string baseDirectory){var name=Path.GetFileNameWithoutExtension(value);var score=Path.GetExtension(value).Equals(".exe",StringComparison.OrdinalIgnoreCase)?20:5;if(Path.GetDirectoryName(value)?.StartsWith(baseDirectory,StringComparison.OrdinalIgnoreCase)==true)score+=5;if(name.Equals(Path.GetFileName(baseDirectory),StringComparison.OrdinalIgnoreCase))score+=5;if(Avoid.Any(token=>name.Contains(token,StringComparison.OrdinalIgnoreCase)))score-=20;return score;}
    private static string ResolvePath(string value,string baseDirectory)=>Path.GetFullPath(Path.IsPathFullyQualified(value)?value:Path.Combine(baseDirectory,value));
}
