using SynCore.Core;
using System.Security;

namespace SynCore.Infrastructure;

public sealed class PathSafetyService : IPathSafetyService
{
    private readonly StringComparison comparison = StringComparison.OrdinalIgnoreCase;

    public PathSafetyResult Evaluate(string path, bool communityOnly = false)
        => EvaluateCore(path,communityOnly,false);

    public PathSafetyResult EvaluateRecoveryJunctionSource(string path)
        => EvaluateCore(path,false,true);

    private PathSafetyResult EvaluateCore(string path,bool communityOnly,bool skipExistingEntryInspection)
    {
        var blocked = new List<string>();var suspicious = new List<string>();
        if (string.IsNullOrWhiteSpace(path)) return new(PathSafetyLevel.Blocked, null, ["La ruta está vacía."]);
        string normalized;
        try
        {
            var expanded = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')).Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
            normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(expanded));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException or SecurityException)
        {
            return new(PathSafetyLevel.Blocked, null, [$"Ruta inválida: {ex.Message}"]);
        }

        if (normalized.StartsWith("\\\\", comparison)) blocked.Add("Las rutas UNC no están autorizadas.");
        var root = Path.GetPathRoot(normalized);
        if (!string.IsNullOrEmpty(root) && Same(normalized, Path.TrimEndingDirectorySeparator(root))) blocked.Add("No se permite la raíz de una unidad.");

        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var critical = new[]
        {
            user,
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData))??"",
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Path.Combine(user, "Downloads"), Path.Combine(user, "Saved Games"),
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Path.GetTempPath()
        }.Where(value => !string.IsNullOrWhiteSpace(value)).Select(Path.TrimEndingDirectorySeparator).Distinct(StringComparer.OrdinalIgnoreCase);

        foreach (var candidate in critical)
        {
            if (Same(normalized, candidate)) blocked.Add($"La ruta coincide con una carpeta crítica ({Path.GetFileName(candidate)}).");
            else if (IsParentOf(normalized, candidate)) blocked.Add("La ruta es padre de una carpeta crítica.");
        }

        if (blocked.Count > 0) return new(PathSafetyLevel.Blocked, normalized, blocked.Distinct().ToArray());

        var leaf = Path.GetFileName(normalized);
        if (leaf.Equals("My Games", comparison) || leaf.Equals("Saved Games", comparison) || leaf.Equals("Save Games", comparison))
            suspicious.Add("Parece un contenedor compartido de varios juegos.");
        if (path.IndexOfAny(['*', '?']) >= 0) suspicious.Add("La ruta contiene comodines amplios.");
        if (communityOnly) suspicious.Add("El resultado procede exclusivamente del catálogo comunitario.");
        try
        {
            if (!skipExistingEntryInspection&&Directory.Exists(normalized))
            {
                var info = new DirectoryInfo(normalized);
                if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) suspicious.Add("La ruta es un enlace o punto de reanálisis y requiere revisión.");
                if (Directory.EnumerateDirectories(normalized).Take(101).Count() > 100) suspicious.Add("La carpeta contiene demasiadas subcarpetas.");
            }
        }
        catch (Exception ex) when(ex is UnauthorizedAccessException or IOException or ArgumentException or NotSupportedException or SecurityException){return new(PathSafetyLevel.Blocked,normalized,[$"No se pudo inspeccionar la ruta de forma segura: {ex.Message}"]);}
        return new(suspicious.Count == 0 ? PathSafetyLevel.Allowed : PathSafetyLevel.Suspicious, normalized, suspicious);
    }

    public string ToPortableTemplate(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return path;
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'))));
        var mappings = new[]
        {
            (Path.Combine(Directory.GetParent(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))?.FullName??Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LocalLow"), "%LOCALLOW%"),
            (Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "%APPDATA%"),
            (Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "%LOCALAPPDATA%"),
            (Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "%DOCUMENTS%"),
            (Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "%USERPROFILE%")
        }.Where(x => !string.IsNullOrWhiteSpace(x.Item1)).OrderByDescending(x => x.Item1.Length);
        foreach (var (value, variable) in mappings)
        {
            var basePath = Path.TrimEndingDirectorySeparator(value);
            if (Same(normalized, basePath)) return variable;
            if (IsContainedBy(normalized, basePath)) return variable + normalized[basePath.Length..];
        }
        return normalized;
    }

    private bool Same(string left, string right) => string.Equals(Path.TrimEndingDirectorySeparator(left), Path.TrimEndingDirectorySeparator(right), comparison);
    private bool IsParentOf(string parent, string child) => IsContainedBy(child, parent);
    private bool IsContainedBy(string path, string parent) => path.StartsWith(Path.TrimEndingDirectorySeparator(parent) + Path.DirectorySeparatorChar, comparison);
}
