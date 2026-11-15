using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed record SaveCollisionCandidate(GoogleDriveItem Item, string RelativePath);
public sealed record SaveCollisionVariant(string BackupId, string RelativePath, string Sha256, long Size, GoogleDriveItem Original, string SourceETag);
public sealed record SaveCollisionBackup(string Id, Guid GameId, Guid SaveSetId, string SourceRootId, string WindowsPath, SaveCollisionVariant[] Variants, bool DecisionRequired);
public sealed record SaveCollisionRecovery(bool Restored, string? PendingDecision);

/// <summary>Independent, immutable backup of incompatible Windows paths. Never mutates Drive or selects a winner.</summary>
public sealed class SaveCollisionBackupStore(string directory)
{
    private readonly string root = Path.GetFullPath(directory);
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase) { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };
    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static string Key(string value) => Hash(Encoding.UTF8.GetBytes(value));
    private static string GroupId(Guid gameId, Guid saveSetId, string sourceRootId, IEnumerable<SaveCollisionCandidate> candidates)
        => Key(JsonSerializer.Serialize(new { gameId, saveSetId, sourceRootId, Sources = candidates.OrderBy(c => c.Item.Id, StringComparer.Ordinal).Select(c => new { c.Item.Id, c.Item.Name, c.Item.MimeType, c.Item.Parents, c.Item.Version, Properties = c.Item.AppProperties.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray(), c.RelativePath }) }));
    public static string WindowsPath(string value) => string.Join('/', value.Replace('\\', '/').Split('/').Select(s => s.TrimEnd(' ', '.').ToUpperInvariant()));
    public static bool IsWindowsCompatible(string value) => value.Split('/').All(s => s.Length > 0 && s is not "." and not ".." && s == s.TrimEnd(' ', '.') && s.All(c => c >= 32 && !"<>:\"/\\|?*".Contains(c)) && !Reserved.Contains(s.Split('.')[0]));

    public static IReadOnlyList<SaveCollisionCandidate[]> Detect(IEnumerable<SaveCollisionCandidate> candidates)
        => candidates.GroupBy(c => WindowsPath(c.RelativePath), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1 || g.Any(c => !IsWindowsCompatible(c.RelativePath)))
            .Select(g => g.OrderBy(c => c.Item.Id, StringComparer.Ordinal).ToArray()).ToArray();

    public async Task<SaveCollisionBackup> PreserveAsync(Guid gameId, Guid saveSetId, string sourceRootId, SaveCollisionCandidate[] candidates, IGoogleDriveApi api, CancellationToken ct = default)
    {
        if (candidates.Length == 0 || Detect(candidates).Count != 1 || candidates.Select(c => WindowsPath(c.RelativePath)).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1 || candidates.Select(c => c.Item.Id).Distinct(StringComparer.Ordinal).Count() != candidates.Length || candidates.Any(c => c.RelativePath.Replace('\\','/').Split('/').Any(s => s is "." or ".."))) throw new InvalidDataException("Grupo de colisión inválido.");
        if (api is not IGoogleDriveConditionalMetadataApi revisions) throw new InvalidDataException("No hay revisión fuerte para preservar la colisión.");
        var id = GroupId(gameId, saveSetId, sourceRootId, candidates);
        Directory.CreateDirectory(root);
        RejectLink(root);
        await using var lease = new FileStream(Path.Combine(root, id + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var completed = Path.Combine(root, id); var pending = Path.Combine(root, id + ".pending");
        if (Directory.Exists(completed)) return await ReadAsync(id, gameId, saveSetId, ct);
        Directory.CreateDirectory(pending); RejectLink(pending);
        // Only unfinished writes owned by this private transaction can be discarded after a crash.
        foreach (var temp in Directory.EnumerateFiles(pending))
            if (System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(temp), @"^(?:[0-9A-F]{64}\.bin|manifest\.json)\.tmp-[0-9a-f]{32}$")) { RejectLink(temp); File.Delete(temp); }
        var variants = new List<SaveCollisionVariant>();
        foreach (var candidate in candidates.OrderBy(c => c.Item.Id, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            var etag = await revisions.ReadETagAsync(candidate.Item.Id, ct);
            if (string.IsNullOrWhiteSpace(etag) || etag.StartsWith("W/", StringComparison.Ordinal)) throw new InvalidDataException("Revisión de colisión no verificable.");
            var item = await api.GetAsync(candidate.Item.Id, ct) ?? throw new IOException("La variante ya no está accesible.");
            if (item.Trashed || item.Name != candidate.Item.Name || item.Version != candidate.Item.Version || !item.Parents.SequenceEqual(candidate.Item.Parents) || item.AppProperties.Count != candidate.Item.AppProperties.Count || item.AppProperties.Any(p => candidate.Item.AppProperties.GetValueOrDefault(p.Key) != p.Value) || item.AppProperties.GetValueOrDefault("gshGame") != gameId.ToString("N") || item.AppProperties.GetValueOrDefault("gshType") != "manual-recovery-file" || item.AppProperties.TryGetValue("gshSaveSet", out var set) && set != saveSetId.ToString("N")) throw new InvalidDataException("La identidad de la variante cambió; se conserva el original.");
            var bytes = await api.DownloadAsync(item.Id, ct); var sha = Hash(bytes);
            if (!sha.Equals(item.AppProperties.GetValueOrDefault("gshSha256"), StringComparison.OrdinalIgnoreCase) || etag != await revisions.ReadETagAsync(item.Id, ct)) throw new InvalidDataException("La variante no supera la verificación de contenido/revisión.");
            var backupId = Key(item.Id + "|" + item.Version + "|" + sha);
            var payload = Path.Combine(pending, backupId + ".bin");
            if (File.Exists(payload)) { if (Hash(await File.ReadAllBytesAsync(payload, ct)) != sha) throw new InvalidDataException("Respaldo interrumpido corrupto; no se sustituye."); }
            else await WriteNewAsync(payload, bytes, ct);
            variants.Add(new(backupId, candidate.RelativePath, sha, bytes.Length, item, etag));
        }
        var backup = new SaveCollisionBackup(id, gameId, saveSetId, sourceRootId, WindowsPath(candidates[0].RelativePath), variants.ToArray(), variants.Select(v => v.Sha256).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1 || candidates.Any(c => !IsWindowsCompatible(c.RelativePath)));
        // Source CAS readback precedes the single publication; interruption leaves only a resumable private staging.
        foreach (var variant in variants) if (await revisions.ReadETagAsync(variant.Original.Id, ct) != variant.SourceETag) throw new IOException("Una variante cambió antes de confirmar su respaldo.");
        var manifest = Path.Combine(pending, "manifest.json");
        if (!File.Exists(manifest)) await WriteNewAsync(manifest, JsonSerializer.SerializeToUtf8Bytes(backup), ct);
        await VerifyAsync(pending, backup, ct);
        Directory.Move(pending, completed); // No replacement of an already published generation.
        return await ReadAsync(id, gameId, saveSetId, ct);
    }

    public async Task<SaveCollisionBackup> ReadAsync(string id, Guid gameId, Guid saveSetId, CancellationToken ct = default)
    {
        if (id.Length != 64 || id.Any(c => !Uri.IsHexDigit(c))) throw new InvalidDataException("ID de respaldo inválido.");
        var folder = Path.Combine(root, id); RejectLink(folder);
        var backup = JsonSerializer.Deserialize<SaveCollisionBackup>(await File.ReadAllBytesAsync(Path.Combine(folder, "manifest.json"), ct)) ?? throw new InvalidDataException("Manifest de colisión vacío.");
        if (backup.Id != id || backup.GameId != gameId || backup.SaveSetId != saveSetId || GroupId(gameId, saveSetId, backup.SourceRootId, backup.Variants.Select(v => new SaveCollisionCandidate(v.Original, v.RelativePath))) != id) throw new InvalidDataException("El respaldo pertenece a otra partida o su procedencia cambió.");
        await VerifyAsync(folder, backup, ct); return backup;
    }

    public async Task<SaveCollisionRecovery> RecoverFromVerifiedPackageAsync(string id, Guid gameId, Guid saveSetId, string packagePath, RemoteCloudState verifiedDestinationState, string relativePath, string destinationRoot, CancellationToken ct = default)
    {
        var backup = await ReadAsync(id, gameId, saveSetId, ct);
        var package = await new SavePackageCodec().ValidateAsync(packagePath, gameId, saveSetId, ct);
        if (verifiedDestinationState.GameId != gameId || verifiedDestinationState.SaveSetId != saveSetId || verifiedDestinationState.CurrentCommitId != package.Manifest.CommitId || verifiedDestinationState.CurrentPackageId != package.Manifest.PackageId) return new(false, "El paquete no es la revisión verificada del destino.");
        if (!IsWindowsCompatible(relativePath)) return new(false, "El destino no es compatible con Windows.");
        var entry = package.Manifest.Entries.SingleOrDefault(e => !e.IsDirectory && e.RelativePath.Equals(relativePath, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return new(false, "La revisión verificada no determina el contenido del destino.");
        var matches = backup.Variants.Where(v => WindowsPath(v.RelativePath).EndsWith("/" + WindowsPath(relativePath), StringComparison.Ordinal) || WindowsPath(v.RelativePath) == WindowsPath(relativePath)).Where(v => v.Sha256.Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length == 0) return new(false, "Ninguna variante coincide con la revisión verificada; se conservan todas.");
        var destination = Path.GetFullPath(Path.Combine(destinationRoot, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        var destRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationRoot));
        if (!destination.StartsWith(destRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Destino fuera de la raíz.");
        for (var parent = Path.GetDirectoryName(destination); parent is not null; parent = Path.GetDirectoryName(parent)) if (Directory.Exists(parent)) RejectLink(parent);
        if (File.Exists(destination)) return Hash(await File.ReadAllBytesAsync(destination, ct)).Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase) ? new(true, null) : new(false, "El destino contiene otra versión; no se sobrescribe.");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var bytes = await File.ReadAllBytesAsync(Path.Combine(root, id, matches[0].BackupId + ".bin"), ct);
        if (!Hash(bytes).Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("El respaldo cambió antes de recuperarlo.");
        try { await WriteNewAsync(destination, bytes, ct); } // File.Move without overwrite is the conditional destination commit.
        catch (IOException) when (File.Exists(destination))
        {
            return Hash(await File.ReadAllBytesAsync(destination, ct)).Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase) ? new(true, null) : new(false, "El destino cambió durante la recuperación; no se sobrescribe.");
        }
        return new(true, null);
    }

    private static async Task VerifyAsync(string folder, SaveCollisionBackup backup, CancellationToken ct)
    {
        if (backup.Variants.Length == 0 || backup.Variants.Select(v => v.BackupId).Distinct().Count() != backup.Variants.Length) throw new InvalidDataException("Variantes de respaldo inválidas.");
        var allowed = backup.Variants.Select(v => v.BackupId + ".bin").Append("manifest.json").ToHashSet(StringComparer.Ordinal);
        if (Directory.EnumerateFiles(folder).Any(p => !allowed.Contains(Path.GetFileName(p))) || Directory.EnumerateDirectories(folder).Any()) throw new InvalidDataException("El respaldo contiene elementos adicionales no verificados.");
        foreach (var v in backup.Variants)
        {
            if (v.BackupId.Length != 64 || v.BackupId.Any(c => !Uri.IsHexDigit(c)) || v.BackupId != Key(v.Original.Id + "|" + v.Original.Version + "|" + v.Sha256) || !v.Sha256.Equals(v.Original.AppProperties.GetValueOrDefault("gshSha256"), StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("ID/procedencia de variante inválidos.");
            var path = Path.Combine(folder, v.BackupId + ".bin"); RejectLink(path);
            var bytes = await File.ReadAllBytesAsync(path, ct);
            if (bytes.LongLength != v.Size || Hash(bytes) != v.Sha256) throw new InvalidDataException("Integridad del respaldo de colisión incorrecta.");
        }
    }
    private static void RejectLink(string path) { if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("El respaldo/destino no puede ser un enlace."); }
    private static async Task WriteNewAsync(string destination, byte[] bytes, CancellationToken ct)
    {
        var temp = destination + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough | FileOptions.Asynchronous)) { await stream.WriteAsync(bytes, ct); await stream.FlushAsync(ct); stream.Flush(true); }
            if (Hash(await File.ReadAllBytesAsync(temp, ct)) != Hash(bytes)) throw new IOException("No se confirmó la escritura del respaldo.");
            File.Move(temp, destination, false);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
