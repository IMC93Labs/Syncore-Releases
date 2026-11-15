using System.Text.Json;

namespace SynCore.Infrastructure;

// Explicitly enabled in a diagnostic copy only. Never logs device paths or user data.
internal static class RgbCommandDiagnostics
{
    private static readonly object Gate = new();
    private static readonly string Marker = Path.Combine(AppContext.BaseDirectory, "rgb-diagnostic.enabled");
    private static readonly string Output = Path.Combine(AppContext.BaseDirectory,
        $"rgb-commands-{Environment.ProcessId}-{DateTime.UtcNow:yyyyMMddHHmmssfff}.jsonl");
    private static int entries;

    internal static void Write(string stage, ReadOnlyMemory<byte> report, string? error = null, string? context = null)
    {
        try
        {
            if (!File.Exists(Marker)) return;
            lock (Gate)
            {
                if (entries >= 2048) return;
                File.AppendAllText(Output, JsonSerializer.Serialize(new
                {
                    utc = DateTimeOffset.UtcNow, pid = Environment.ProcessId, stage,
                    bytes = Convert.ToHexString(report.Span), error, context
                }) + Environment.NewLine);
                entries++;
            }
        }
        catch { /* Diagnostics must not alter delivery or application behaviour. */ }
    }
}
