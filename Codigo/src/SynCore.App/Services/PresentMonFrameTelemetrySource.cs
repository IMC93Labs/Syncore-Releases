using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;

namespace SynCore.App.Services;

// The portable collector runs with the caller's token. No automatic elevation,
// installation, RTSS fallback or changes to Windows permissions.
internal sealed class PresentMonFrameTelemetrySource : IOsdFrameTelemetrySource
{
    internal const string BinaryHash = "B2A706BC6AD475749E3B7E3409263AA1E6906D45BDCF993F6DBC0F660188F1AF";
    private readonly SemaphoreSlim lifecycle = new(1, 1);
    private readonly PresentMonFrameBuffer buffer = new();
    private readonly string binary;
    private readonly string session = "SYNCORE-Own-" + Environment.ProcessId;
    private Process? collector;
    private Task? reader;
    private int[] targets = [];
    private bool disposed;
    internal string? Error { get; private set; }
    internal PresentMonFrameTelemetrySource(string? binary = null) => this.binary = binary ?? Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory, "PresentMon", "PresentMon.exe");

    public async Task StartAsync(IReadOnlyList<int> processIds, CancellationToken ct = default)
    {
        await lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            var next = processIds.Where(x => x > 0).Distinct().ToArray();
            if (targets.SequenceEqual(next) && collector is { HasExited: false }) return;
            await StopCoreAsync().ConfigureAwait(false);
            targets = next; buffer.Reset(next); Error = null;
            if (next.Length == 0) return;
            ValidateBinary();
            var start = new ProcessStartInfo(binary) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            // Track the renderer, not every process on the PC. Handoff restarts
            // this source when SYNCORE publishes a different renderer PID.
            foreach (var arg in new[] { "--process_id", next[0].ToString(CultureInfo.InvariantCulture), "--output_stdout", "--v1_metrics", "--qpc_time", "--no_console_stats", "--no_track_input", "--no_track_gpu", "--no_track_display", "--terminate_on_proc_exit", "--session_name", session }) start.ArgumentList.Add(arg);
            collector = Process.Start(start) ?? throw new IOException("No se pudo iniciar PresentMon.");
            var current = collector;
            current.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) { Error = e.Data.Length > 512 ? e.Data[..512] : e.Data; Debug.WriteLine("OSD PresentMon: " + Error); } };
            current.BeginErrorReadLine();
            reader = Task.Run(async () =>
            {
                try { while (await current.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line) buffer.Accept(line, Stopwatch.GetTimestamp()); }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { Debug.WriteLine("OSD PresentMon: " + ex.Message); }
                finally { buffer.Reset([]); }
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { Error = ex.Message; Debug.WriteLine("OSD PresentMon: " + Error); buffer.Reset([]); }
        finally { lifecycle.Release(); }
    }
    public OsdFrameTelemetrySample Read(DateTimeOffset timestamp) => buffer.Read(timestamp, Stopwatch.GetTimestamp());
    private void ValidateBinary()
    {
        using var file = File.OpenRead(binary);
        if (!Convert.ToHexString(SHA256.HashData(file)).Equals(BinaryHash, StringComparison.Ordinal)) throw new InvalidDataException("PresentMon incompatible o modificado.");
    }
    public async Task StopAsync(CancellationToken ct = default)
    {
        await lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try { await StopCoreAsync().ConfigureAwait(false); } finally { lifecycle.Release(); }
    }
    private async Task StopCoreAsync()
    {
        if (collector is { } current)
        {
            try
            {
                if (!current.HasExited)
                {
                    ValidateBinary();
                    // Stop only our named trace; never terminate another collector.
                    var stop = new ProcessStartInfo(binary) { UseShellExecute = false, CreateNoWindow = true };
                    stop.ArgumentList.Add("--session_name"); stop.ArgumentList.Add(session); stop.ArgumentList.Add("--terminate_existing_session");
                    using var stopper = Process.Start(stop);
                    if (stopper is not null) { using var timeout = new CancellationTokenSource(2000); try { await stopper.WaitForExitAsync(timeout.Token).ConfigureAwait(false); } catch (OperationCanceledException) { stopper.Kill(); } }
                    using var exit = new CancellationTokenSource(2000);
                    try { await current.WaitForExitAsync(exit.Token).ConfigureAwait(false); } catch (OperationCanceledException) { current.Kill(); }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
            { Debug.WriteLine(ex.Message); try { if (!current.HasExited) current.Kill(); } catch (Exception kill) when (kill is InvalidOperationException or System.ComponentModel.Win32Exception) { Debug.WriteLine(kill.Message); } }
            if (reader is not null) try { await reader.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch (Exception ex) when (ex is IOException or TimeoutException) { Debug.WriteLine(ex.Message); }
            current.Dispose(); collector = null; reader = null;
        }
        targets = []; buffer.Reset([]);
    }
    public void Dispose() { lifecycle.Wait(); try { if (disposed) return; disposed = true; StopCoreAsync().GetAwaiter().GetResult(); } finally { lifecycle.Release(); } }
}

// Uses observed Present intervals, not the requested FPS or a UI timer.
internal sealed class PresentMonFrameBuffer
{
    private readonly object gate = new();
    private readonly Dictionary<(int Pid, string Swap), Queue<(long Qpc, double Ms)>> streams = new();
    private int[] targets = [];
    private string[] columns = [];
    internal void Reset(int[] targets) { lock (gate) { this.targets = targets; streams.Clear(); columns = []; } }
    internal void Accept(string line, long now)
    {
        if (line.Length > 16384) return;
        var cells = Csv(line);
        lock (gate)
        {
            if (cells.Contains("ProcessID") && cells.Contains("msBetweenPresents")) { columns = cells; streams.Clear(); return; }
            string Field(string name) { var index = Array.IndexOf(columns, name); return index < 0 || index >= cells.Length ? "" : cells[index]; }
            if (!int.TryParse(Field("ProcessID"), out var pid) || !targets.Contains(pid) ||
                !long.TryParse(Field("QPCTime"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var qpc) ||
                !double.TryParse(Field("msBetweenPresents"), NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) || !double.IsFinite(ms) || ms is <= 0 or > 1000 ||
                qpc > now || now - qpc > Stopwatch.Frequency * 2.5) return;
            var swap = Field("SwapChainAddress"); if (swap.Length is 0 or > 32) return;
            var key = (pid, swap);
            if (!streams.TryGetValue(key, out var frames)) { if (streams.Count >= 16) return; streams[key] = frames = new(); }
            if (frames.Count > 0 && qpc <= frames.Last().Qpc) return;
            frames.Enqueue((qpc, ms));
            while (frames.Count > 4096 || frames.Count > 1 && qpc - frames.Peek().Qpc > Stopwatch.Frequency / 2) frames.Dequeue();
        }
    }
    internal OsdFrameTelemetrySample Read(DateTimeOffset timestamp, long now)
    {
        lock (gate)
        {
            foreach (var pid in targets)
            {
                var frames = streams.Where(x => x.Key.Pid == pid && x.Value.Count >= 2 && now >= x.Value.Last().Qpc && now - x.Value.Last().Qpc <= Stopwatch.Frequency * 2.5)
                    .OrderByDescending(x => x.Value.Count).Select(x => x.Value).FirstOrDefault();
                if (frames is null) continue;
                var mean = frames.Average(x => x.Ms); var fps = 1000 / mean;
                if (fps is > 0 and <= 2000) return new(timestamp, fps, mean, pid, null, true);
            }
            return new(timestamp, null, null, null, null, false);
        }
    }
    private static string[] Csv(string line)
    {
        var cells = new List<string>(); var value = new System.Text.StringBuilder(); bool quoted = false;
        for (int i = 0; i < line.Length; ++i)
        {
            var c = line[i];
            if (c == '"') { if (quoted && i + 1 < line.Length && line[i + 1] == '"') { value.Append(c); ++i; } else quoted = !quoted; }
            else if (c == ',' && !quoted) { cells.Add(value.ToString()); value.Clear(); }
            else value.Append(c);
        }
        if (quoted) return []; cells.Add(value.ToString()); return cells.ToArray();
    }
}
