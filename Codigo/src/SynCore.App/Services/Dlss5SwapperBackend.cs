using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace SynCore.App.Services;

internal sealed class Dlss5SwapperBackend : IDlss5BackendCatalog
{
    internal static readonly Dlss5SwapperBackend Shared = new();
    private readonly Dlss5SwapperClient client;
    private readonly IDlss5HardwareProbe hardware;
    private readonly Dlss5VulkanLaunchEnvironment launchEnvironment=new();
    internal IReadOnlyDictionary<string,string>? LaunchEnvironment(string executable)=>launchEnvironment.ForExecutable(executable);
    internal Dlss5PreparationPhase PreparationPhase {get;private set;}=Dlss5PreparationPhase.NotPrepared;
    internal Dlss5SwapperBackend(IDlss5HardwareProbe? hardware=null,Dlss5SwapperClient? client=null)
    {this.hardware=hardware??new WindowsDlss5HardwareProbe();this.client=client??Dlss5SwapperBackendUpdater.CreateActiveClient(BundledDirectory(Environment.ProcessPath,AppContext.BaseDirectory));}
    // External content remains beside the executable when the single-file WPF assembly is extracted.
    internal static string BundledDirectory(string? executable,string assemblyDirectory)=>Path.Combine(executable is null?assemblyDirectory:Path.GetDirectoryName(executable)!,"Dlss5SwapperBackend");
    public IDlss5Backend? Find(Dlss5Session session, Dlss5Gpu gpu) => Dlss5Capabilities.SupportsSwapper(gpu)?new Dlss5SwapperRuntimeAdapter(client):null;
    internal Task<JsonElement> AnalyzeGameAsync(string directory, string? executable = null, CancellationToken ct = default) =>
        client.CallAsync("AnalyzeGame", new { gameDir = directory, executable }, ct);
    internal async Task<bool> PrepareForLaunchAsync(string? executable, string? arguments = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable)) return true;
        launchEnvironment.Forget(executable);
        var directory=Path.GetDirectoryName(executable)!;
        for(var parent=new DirectoryInfo(directory);parent is not null;parent=parent.Parent)
            if(Directory.Exists(Path.Combine(parent.FullName,"_DLSS5_Backup"))){directory=parent.FullName;break;}
        try
        {
            if(File.Exists(Path.Combine(directory,"_DLSS5_Backup","pending-switch.json")))
                await client.CallAsync("RecoverPreparation",new{gameDir=directory},ct).ConfigureAwait(false);
            var reading = await hardware.ReadAsync(null, null, ct).ConfigureAwait(false);
            if (!reading.Adapters.Any(Dlss5Capabilities.SupportsSwapper)){PreparationPhase=Dlss5PreparationPhase.Unsupported;if(File.Exists(Path.Combine(directory,"_DLSS5_Backup","manifest.json")))throw new IOException("Preparación anterior incompatible con esta GPU");return true;}
            PreparationPhase=Dlss5PreparationPhase.Analyzing;
            var analysis=await AnalyzeGameAsync(directory,executable,ct).ConfigureAwait(false);
            if(analysis.GetProperty("antiCheat").GetBoolean()||analysis.GetProperty("recommendedRoute").ValueKind==JsonValueKind.Null||
                analysis.GetProperty("conflict").ValueKind!=JsonValueKind.Null||
                analysis.TryGetProperty("productionPreparationAvailable",out var automatic)&&!automatic.GetBoolean())
            {PreparationPhase=Dlss5PreparationPhase.Unsupported;if(File.Exists(Path.Combine(directory,"_DLSS5_Backup","manifest.json")))throw new IOException("Preparación anterior incompatible");return true;}
            var args=new{gameDir=analysis.GetProperty("gameDir").GetString()};
            directory=args.gameDir!;
            var check=await client.CallAsync("ValidatePreparation",args,ct).ConfigureAwait(false);
            if(!check.GetProperty("valid").GetBoolean())
            {
                PreparationPhase=check.GetProperty("state").GetString()=="NotPrepared"?Dlss5PreparationPhase.Preparing:Dlss5PreparationPhase.NeedsRepair;
                await client.CallAsync(PreparationPhase==Dlss5PreparationPhase.Preparing?"PrepareGame":"RepairGame",args,ct).ConfigureAwait(false);
                check=await client.CallAsync("ValidatePreparation",args,ct).ConfigureAwait(false);
            }
            else check=await client.CallAsync("PrepareGame",args,ct).ConfigureAwait(false); // Reset persisted NR to OFF before every launch.
            PreparationPhase=check.GetProperty("valid").GetBoolean()?Dlss5PreparationPhase.Ready:Dlss5PreparationPhase.Failed;
            if(PreparationPhase!=Dlss5PreparationPhase.Ready)throw new IOException("Preparación no válida");
            if(analysis.TryGetProperty("chosen",out var target)&&target.TryGetProperty("api",out var api)&&api.GetString()=="vulkan")
            {
                var launch=await client.CallAsync("GetLaunchEnvironment",args,ct).ConfigureAwait(false);
                if(launch.TryGetProperty("plan",out var plan)&&plan.ValueKind==JsonValueKind.Object)launchEnvironment.Remember(plan);
            }
            return true;
        }
        catch (Exception ex)
        {
            PreparationPhase=Dlss5PreparationPhase.Failed;Debug.WriteLine($"DLSS5 unavailable: {ex.Message}");
            // Launch normally only after rollback, or if no managed preparation exists.
            if(File.Exists(Path.Combine(directory,"_DLSS5_Backup","manifest.json"))||File.Exists(Path.Combine(directory,"_DLSS5_Backup","pending-switch.json")))
            {
                try{var restore=await client.CallAsync("RestoreOriginals",new{gameDir=directory},CancellationToken.None).ConfigureAwait(false);if(!restore.GetProperty("restored").GetBoolean())return false;}
                catch(Exception recovery){Debug.WriteLine($"DLSS5 recovery pending: {recovery.Message}");return false;}
            }
            ct.ThrowIfCancellationRequested();return true;
        }
    }
}
internal enum Dlss5PreparationPhase {Unsupported,NotPrepared,Analyzing,Preparing,Ready,NeedsRepair,Updating,Failed}

internal sealed class Dlss5SwapperClient : IDisposable
{
    internal const int AdapterRevision = 7;
    internal const string ReviewedCommit = "9fb0b7c3563d350aa46eaa01d3e5ca4cbab4a7cb";
    internal const string ConsumerHash = "342341f669f1d64e0c70c8593a07a2fab5075e073dfae97c331c9a6776260a0a";
    internal const string BridgeHash = "67342f936a492bf82e060e017417ce0b607e2124c23219dd87e7602b94ba4ee2";
    private readonly string directory, entry, expectedCommit;
    private readonly bool sandbox;
    private readonly TimeSpan timeout;
    private readonly bool customTimeout;
    private readonly SemaphoreSlim gate = new(1, 1);
    private Process? process;
    private long sequence;
    private bool compatible;
    internal Dlss5SwapperClient(string directory, string entry = "index.js", bool sandbox = false, TimeSpan? timeout = null, string expectedCommit = ReviewedCommit)
    { this.directory = Path.GetFullPath(directory); this.entry = entry; this.sandbox = sandbox; this.customTimeout=timeout.HasValue;this.timeout = timeout ?? TimeSpan.FromSeconds(5); this.expectedCommit = expectedCommit; }
    internal async Task<JsonElement> CallAsync(string method, object? args = null, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(!customTimeout&&(method is "PrepareGame" or "RepairGame" or "UpdatePreparation")?TimeSpan.FromMinutes(12):!customTimeout&&method=="SetNeuralRendering"?TimeSpan.FromSeconds(20):timeout);
            if (process is null || process.HasExited)
            {
                Stop();
                var start = new ProcessStartInfo(Path.Combine(directory, "runtime", "node.exe"))
                { WorkingDirectory = directory, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
                start.ArgumentList.Add(Path.GetFullPath(Path.Combine(directory, entry)));
                process = Process.Start(start) ?? throw new IOException("No se pudo iniciar el backend Swapper");
                process.ErrorDataReceived += (_, _) => { }; process.BeginErrorReadLine();
            }
            if (!compatible)
            {
                var version = await ExchangeAsync("GetVersion", null, deadline.Token).ConfigureAwait(false);
                if (version.GetProperty("protocol").GetInt32() != 1 || version.GetProperty("commit").GetString() != expectedCommit ||
                    version.GetProperty("simulated").GetBoolean() != sandbox || version.GetProperty("electron").GetBoolean()||version.GetProperty("adapterRevision").GetInt32()!=AdapterRevision||
                    version.GetProperty("consumerSha256").GetString()!=ConsumerHash||version.GetProperty("bridgeProtocol").GetInt32()!=1||version.GetProperty("bridgeSha256").GetString()!=BridgeHash)
                    throw new IOException("Backend Swapper incompatible o no revisado");
                compatible = true;
            }
            return await ExchangeAsync(method, args, deadline.Token).ConfigureAwait(false);
        }
        // A valid remote rejection does not invalidate the transport. Restarting
        // it would disconnect the authenticated renderer and force its safe OFF.
        catch (IOException ex) when (ex.Data.Contains("Dlss5RemoteError")) { throw; }
        catch { Stop(); throw; }
        finally { gate.Release(); }
    }
    private async Task<JsonElement> ExchangeAsync(string method, object? args, CancellationToken ct)
    {
        var id = ++sequence;
        await process!.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { id, protocol = 1, method, args = args ?? new { } }).AsMemory(), ct).ConfigureAwait(false);
        await process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
        var line = new System.Text.StringBuilder(); var buffer = new char[1];
        while (true)
        {
            if (await process.StandardOutput.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false) == 0) throw new IOException("Backend cerrado sin respuesta");
            if (buffer[0] == '\n') break;
            if (line.Length >= 1024 * 1024) throw new IOException("Respuesta del backend demasiado grande");
            line.Append(buffer[0]);
        }
        using var document = JsonDocument.Parse(line.ToString()); var response = document.RootElement;
        if (response.GetProperty("id").GetInt64() != id || response.GetProperty("protocol").GetInt32() != 1) throw new IOException("Respuesta IPC incorrecta");
        if (response.TryGetProperty("error", out var error))
        {
            var failure = new IOException($"{error.GetProperty("code").GetString()}: {error.GetProperty("message").GetString()}");
            failure.Data["Dlss5RemoteError"] = true;
            throw failure;
        }
        return response.GetProperty("result").Clone();
    }
    private void Stop()
    {
        compatible = false; if (process is null) return;
        try { process.StandardInput.Close(); if (!process.WaitForExit(500)) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        finally { process.Dispose(); process = null; }
    }
    public void Dispose() => Stop();
}

