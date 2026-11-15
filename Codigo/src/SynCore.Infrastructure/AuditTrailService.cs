using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed class AuditTrailService(AppPaths paths, SqliteDatabase database) : IAuditTrailService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = false };
    private readonly SemaphoreSlim gate = new(1, 1);

    public async Task<AuditEntry> AppendAsync(AuditEntry entry, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            paths.EnsureDirectories();
            var entries = await ReadCoreAsync(ct);
            var verification = VerifyEntries(entries);
            if (!verification.IsValid) throw new InvalidDataException($"Audit trail inválido; se rechaza append: {verification.Message}");
            entry.Sequence = entries.Count == 0 ? 1 : entries[^1].Sequence + 1;
            entry.TimestampUtc = entry.TimestampUtc == default ? DateTimeOffset.UtcNow : entry.TimestampUtc;
            entry.PreviousHash = entries.Count == 0 ? "GENESIS" : entries[^1].CurrentHash;
            entry.CurrentHash = ComputeHash(entry);
            var line = JsonSerializer.Serialize(entry, JsonOptions) + Environment.NewLine;
            await using (var stream = new FileStream(paths.AuditPath, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                var bytes = Encoding.UTF8.GetBytes(line); await stream.WriteAsync(bytes, ct); await stream.FlushAsync(ct); stream.Flush(true);
            }
            await IndexAsync(entry, ct);
            return entry;
        }
        finally { gate.Release(); }
    }

    public async Task<(bool IsValid, string Message, long Entries)> VerifyAsync(CancellationToken ct = default)
    {
        try { var entries = await ReadCoreAsync(ct); return VerifyEntries(entries); }
        catch (Exception ex) when (ex is JsonException or InvalidDataException) { return (false, ex.Message, 0); }
    }

    public async Task<IReadOnlyList<AuditEntry>> ReadAsync(CancellationToken ct = default) => await ReadCoreAsync(ct);

    public async Task ExportAsync(string destination, bool redactPersonalPaths, CancellationToken ct = default)
    {
        var entries = await ReadCoreAsync(ct); var parent = Path.GetDirectoryName(Path.GetFullPath(destination));
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        await using var writer = new StreamWriter(destination, false, new UTF8Encoding(false));
        foreach (var source in entries)
        {
            var entry = JsonSerializer.Deserialize<AuditEntry>(JsonSerializer.Serialize(source, JsonOptions), JsonOptions)!;
            if (redactPersonalPaths && entry.LocalPath is not null) entry.LocalPath = "[REDACTED]";
            await writer.WriteLineAsync(JsonSerializer.Serialize(entry, JsonOptions).AsMemory(), ct);
        }
    }

    private async Task<List<AuditEntry>> ReadCoreAsync(CancellationToken ct)
    {
        var result = new List<AuditEntry>(); if (!File.Exists(paths.AuditPath)) return result;
        using var stream = new FileStream(paths.AuditPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, FileOptions.Asynchronous);
        using var reader = new StreamReader(stream, Encoding.UTF8, true);
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            result.Add(JsonSerializer.Deserialize<AuditEntry>(line, JsonOptions) ?? throw new InvalidDataException("Entrada de auditoría vacía."));
        }
        return result;
    }

    private static (bool IsValid, string Message, long Entries) VerifyEntries(IReadOnlyList<AuditEntry> entries)
    {
        var previous = "GENESIS"; long expected = 1;
        foreach (var entry in entries)
        {
            if (entry.Sequence != expected) return (false, $"Secuencia esperada {expected}, encontrada {entry.Sequence}.", entries.Count);
            if (!string.Equals(entry.PreviousHash, previous, StringComparison.Ordinal)) return (false, $"PreviousHash inválido en secuencia {entry.Sequence}.", entries.Count);
            if (!string.Equals(entry.CurrentHash, ComputeHash(entry), StringComparison.OrdinalIgnoreCase)) return (false, $"Hash inválido en secuencia {entry.Sequence}.", entries.Count);
            previous = entry.CurrentHash; expected++;
        }
        return (true, $"Cadena válida ({entries.Count} entradas).", entries.Count);
    }

    private static string ComputeHash(AuditEntry entry)
    {
        var current = entry.CurrentHash; entry.CurrentHash = "";
        try
        {
            var canonical = JsonSerializer.Serialize(entry, JsonOptions);
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(entry.PreviousHash + "\n" + canonical)));
        }
        finally { entry.CurrentHash = current; }
    }

    private async Task IndexAsync(AuditEntry entry, CancellationToken ct)
    {
        await using var connection = database.CreateConnection(); await connection.OpenAsync(ct); var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO AuditEntries(Sequence,TimestampUtc,EventType,CurrentHash,Json) VALUES($sequence,$time,$type,$hash,$json)";
        command.Parameters.AddWithValue("$sequence", entry.Sequence); command.Parameters.AddWithValue("$time", entry.TimestampUtc.ToString("O"));
        command.Parameters.AddWithValue("$type", entry.EventType); command.Parameters.AddWithValue("$hash", entry.CurrentHash);
        command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(entry, JsonOptions)); await command.ExecuteNonQueryAsync(ct);
    }
}
