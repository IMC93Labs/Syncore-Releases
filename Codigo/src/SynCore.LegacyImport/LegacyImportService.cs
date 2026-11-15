using System.Text.Json;
using SynCore.Core;

namespace SynCore.LegacyImport;

public sealed class LegacyImportService(IPathSafetyService pathSafety, IGameRepository games, ILibraryService library) : ILegacyImportService
{
    public async Task<LegacyImportPreview> PreviewAsync(string folder, CancellationToken ct = default)
    {
        var root = Path.GetFullPath(folder); var warnings = new List<string>(); var items = new List<LegacyImportItem>(); var libraryGames = await games.GetAllAsync(ct);
        var profilesPath = FindReadOnly(root, "profiles.json"); var settingsPath = FindReadOnly(root, "settings.json");
        if (profilesPath is null) warnings.Add("No se encontró profiles.json.");
        else
        {
            await using var stream = new FileStream(profilesPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var array = document.RootElement.ValueKind == JsonValueKind.Array ? document.RootElement : document.RootElement.TryGetProperty("profiles", out var property) && property.ValueKind == JsonValueKind.Array ? property : default;
            if (array.ValueKind != JsonValueKind.Array) warnings.Add("profiles.json no contiene una colección 'profiles' válida.");
            else foreach (var element in array.EnumerateArray())
            {
                ct.ThrowIfCancellationRequested(); if (element.ValueKind != JsonValueKind.Object) { warnings.Add("Se omitió un perfil que no es objeto."); continue; }
                var name = ReadString(element, "name", "game_name", "gameName") ?? "Juego Legacy"; var source = ReadString(element, "original_save_path", "originalPath", "save_path", "path") ?? ""; var expanded = Environment.ExpandEnvironmentVariables(source);
                PathSafetyResult safety; try { safety = pathSafety.Evaluate(expanded); } catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { safety = new(PathSafetyLevel.Blocked, null, [ex.Message]); }
                string portable; try { portable = string.IsNullOrWhiteSpace(expanded) ? "" : pathSafety.ToPortableTemplate(expanded); } catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { portable = source; warnings.Add($"{name}: no se pudo convertir la ruta ({ex.Message})."); }
                var icon = ReadString(element, "custom_icon_path", "icon", "icon_path"); var shortcut = ReadString(element, "shortcut_path", "shortcut"); var executable = ReadString(element, "game_exe_path", "executable_path", "exe_path");
                var duplicate = libraryGames.FirstOrDefault(value => value.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || (!string.IsNullOrWhiteSpace(executable) && Normalize(value.ExecutablePath) == Normalize(executable)));
                if (duplicate is not null) warnings.Add($"{name}: posible coincidencia con un registro existente.");
                if (Directory.Exists(expanded) && new DirectoryInfo(expanded).Attributes.HasFlag(FileAttributes.ReparsePoint)) warnings.Add($"{name}: la ruta detectada es un punto de reanálisis; solo se informa.");
                items.Add(new(name, source, portable, safety, icon, shortcut, false, executable, duplicate?.Id));
            }
        }
        var settings = await ReadSettingsAsync(settingsPath, warnings, ct); return new(items, warnings, settings);
    }

    public async Task<int> ImportAsync(IEnumerable<LegacyImportItem> selected, CancellationToken ct = default)
    {
        var imported = 0; foreach (var item in selected.Where(value => value.Selected)) { ct.ThrowIfCancellationRequested(); if (await library.ImportLegacyAsync(item, ct) is not null) imported++; } return imported;
    }

    private static string? FindReadOnly(string root, string name) { var direct = Path.Combine(root, name); if (File.Exists(direct)) return direct; var config = Path.Combine(root, "_SaveSync", name); return File.Exists(config) ? config : null; }
    private static async Task<IReadOnlyDictionary<string, string>> ReadSettingsAsync(string? path, List<string> warnings, CancellationToken ct)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); if (path is null) { warnings.Add("No se encontró settings.json."); return result; }
        try { await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct); if (document.RootElement.ValueKind == JsonValueKind.Object) foreach (var property in document.RootElement.EnumerateObject()) result[property.Name] = property.Value.ToString(); else warnings.Add("settings.json no es un objeto JSON."); }
        catch (JsonException ex) { warnings.Add($"settings.json inválido: {ex.Message}"); } return result;
    }
    private static string? ReadString(JsonElement element, params string[] names) { foreach (var name in names) if (element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String) return value.GetString(); return null; }
    private static string? Normalize(string? path) { if (string.IsNullOrWhiteSpace(path)) return null; try { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant(); } catch { return path.Trim().ToUpperInvariant(); } }
}
