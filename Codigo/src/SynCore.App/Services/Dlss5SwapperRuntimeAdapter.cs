using System.IO;
using System.Text.Json;

namespace SynCore.App.Services;

// Control through the helper; reuse the existing strict evidence checker, never infer Active from cfg/readback.
internal sealed class Dlss5SwapperRuntimeAdapter(Dlss5SwapperClient client):IDlss5Backend,IDlss5AvailabilityDetails
{
    public string UnavailableReason{get;private set;}="Canal DLSS 5 del juego sin verificar";
    private Dlss5Session? bound;private string? directory;private Dlss5RuntimeMonitor? monitor;private bool? setting;
    private readonly BridgeDlss5SessionInspector inspector=new();
    public async Task<Dlss5Route?> AnalyzeAsync(Dlss5Session session,Dlss5Gpu gpu,CancellationToken ct)
    {
        if(!Dlss5Capabilities.SupportsSwapper(gpu))return null;
        for(var dir=new DirectoryInfo(Path.GetDirectoryName(session.Executable)!);dir is not null;dir=dir.Parent)
        {if(File.Exists(Path.Combine(dir.FullName,"_DLSS5_Backup","manifest.json"))){directory=dir.FullName;break;}}
        if(directory is null){UnavailableReason="Sin preparación DLSS 5 verificada · Native/Feeder DX11/DX12, Vulkan, OpenGL o DX9 x64";return null;}
        var args=new{gameDir=directory};
        var check=await client.CallAsync("ValidatePreparation",args,ct).ConfigureAwait(false);
        if(!check.GetProperty("valid").GetBoolean()){UnavailableReason="Preparación DLSS 5 no válida; requiere revisión antes de activar";return null;}
        var installed=await client.CallAsync("GetInstalledRoute",args,ct).ConfigureAwait(false);
        var native=installed.GetProperty("route").GetString()=="native";
        if(!native&&installed.GetProperty("route").GetString()!="feeder")return null;
        var manifest=installed.GetProperty("manifest");var receipt=installed.GetProperty("receipt");var files=receipt.GetProperty("files");
        if(!Path.GetFullPath(Path.Combine(directory,manifest.GetProperty("game").GetProperty("exe").GetString()!)).Equals(session.Executable,StringComparison.OrdinalIgnoreCase))return null;
        var companion=manifest.GetProperty("game").TryGetProperty("bitness",out var bits)&&bits.GetInt32()==32;
        var exeDir=companion?Path.Combine(Path.GetDirectoryName(session.Executable)!,"host64"):Path.GetDirectoryName(session.Executable)!;
        string Hash(string name)=>files.GetProperty(Path.GetRelativePath(directory,Path.Combine(exeDir,name))).GetString()!;
        var name=native||companion?"syncore-renodx-control.addon64":"dlss5-feed.addon64";
        var file=new Dlss5ComponentFile(name,name,Hash(name));
        // These hashes come from the validated upstream installation, not a second component catalog.
        var component=new Dlss5Component("upstream",native?"6.5.3":manifest.GetProperty("feeder").GetProperty("version").GetString()!,new Uri("https://github.com/rakanki911/DLSS5-Swapper"),"","MIT",new Uri("https://github.com/rakanki911/DLSS5-Swapper/blob/main/LICENSE"),false,[file]);
        var recipe=new Dlss5Recipe("swapper",new Version(0,0),[component],Hash("nvngx_dlssnr.dll"),"upstream",Hash("renodx-dlss5.addon64"),2,"upstream");
        var api=receipt.GetProperty("api").GetString() switch{"DirectX 11"=>"D3D11","DirectX 12"=>"D3D12","vulkan"=>"Vulkan","opengl"=>"OpenGL","d3d9"=>"D3D9",var value=>value!};
        bound=session;monitor=new(session,gpu,recipe,api,inspector,native,companion);
        // Publish OFF only after the common control channel has real readback.
        // The NR runtime can load lazily on ON; it is not a launch prerequisite.
        await OpenBridgeAsync(session,ct).ConfigureAwait(false);
        var live=await client.CallAsync("GetRuntimeStatus",new{gameDir=directory,pid=session.Pid,started=session.Started},ct).ConfigureAwait(false);
        if(!inspector.Update(session,live)||!inspector.ControlLoaded(session,recipe))return null;
        if(!live.GetProperty("controlReadback").GetBoolean())return null;
        setting=live.GetProperty("settingEnabled").GetBoolean();monitor.ControlReadback(setting.Value,Serial(live));
        if(monitor.Read() is not {ConfirmedOff:true})return null;
        return new(Dlss5RouteKind.Adapted,recipe.RuntimeHash,recipe.MinimumDriver,true){EvidenceMaxAge=TimeSpan.FromSeconds(35),AllowsEvaluationEvidence=native,Experimental=companion||manifest.TryGetProperty("nativeMirror",out _) || api is "Vulkan" or "OpenGL" or "D3D9" or "DirectX 9"};
    }
    public Task PrepareAsync(Dlss5Session session,Dlss5Route route,CancellationToken ct)
    {ct.ThrowIfCancellationRequested();if(session!=bound)throw new IOException("Sesión distinta");return OpenBridgeAsync(session,ct);}
    private async Task OpenBridgeAsync(Dlss5Session session,CancellationToken ct)
    {await client.CallAsync("OpenRuntimeSession",new{gameDir=directory,pid=session.Pid,started=session.Started},ct).ConfigureAwait(false);}
    public async Task SetEnabledAsync(Dlss5Session session,bool enabled,CancellationToken ct)
    {
        if(session!=bound||directory is null||monitor is null)throw new IOException("Sesión distinta");
        await RefreshLiveAsync(session,ct).ConfigureAwait(false);
        monitor.Command(enabled);
        var control=await client.CallAsync("SetNeuralRendering",new{gameDir=directory,pid=session.Pid,started=session.Started,enabled},ct).ConfigureAwait(false);
        if(!inspector.Update(session,control))throw new IOException("El renderer no confirmó su sesión");
        if(control.GetProperty("controlReadback").GetBoolean()){setting=control.GetProperty("settingEnabled").GetBoolean();monitor.ControlReadback(setting.Value,Serial(control));}
        try
        {
        // Pinned consumer logs 30-second telemetry windows; OFF can need two
        // windows to exclude all evaluations made before the command.
        var deadline=DateTimeOffset.UtcNow.AddSeconds(70);
        while(DateTimeOffset.UtcNow<deadline)
        {
            ct.ThrowIfCancellationRequested();var proof=monitor.Read();
            if(enabled?proof is{Enabled:true}:proof is{ConfirmedOff:true})return;
            if(!inspector.Running(session)||monitor.Status==Dlss5RuntimeStatus.Failed)throw new IOException("No se confirmó procesamiento");
            await Task.Delay(500,ct).ConfigureAwait(false);
            await RefreshLiveAsync(session,ct).ConfigureAwait(false);
        }throw new TimeoutException("No se confirmó NR real");
        }
        catch
        {
            // Neither route may leave an unverified ON request active.
            if(enabled&&inspector.Running(session))
            {
                    var rollback=await client.CallAsync("SetNeuralRendering",new{gameDir=directory,pid=session.Pid,started=session.Started,enabled=false},CancellationToken.None).ConfigureAwait(false);
                    if(rollback.GetProperty("controlReadback").GetBoolean()){setting=false;monitor.ControlReadback(false);}
            }
            throw;
        }
        finally
        {
            if(enabled&&inspector.Running(session))await client.CallAsync("FinishRuntimeVerification",new{gameDir=directory,pid=session.Pid,started=session.Started},CancellationToken.None).ConfigureAwait(false);
        }
    }
    public async Task<Dlss5Evidence?> ReadEvidenceAsync(Dlss5Session session,CancellationToken ct)
    {
        if(session!=bound||monitor is null)return null;
        if(setting.HasValue)
        {
            var state=await client.CallAsync("GetRuntimeStatus",new{gameDir=directory,pid=session.Pid,started=session.Started},ct).ConfigureAwait(false);
            if(!inspector.Update(session,state))return null;
            if(!state.GetProperty("controlReadback").GetBoolean())return null;
            var current=state.GetProperty("settingEnabled").GetBoolean();
            setting=current;monitor.ControlReadback(current,Serial(state));
        }
        return monitor.Read();
    }
    private static long Serial(JsonElement state)=>state.TryGetProperty("controlSerial",out var serial)&&serial.ValueKind==JsonValueKind.Number?serial.GetInt64():0;
    private async Task RefreshLiveAsync(Dlss5Session session,CancellationToken ct)
    {
        var state=await client.CallAsync("GetRuntimeStatus",new{gameDir=directory,pid=session.Pid,started=session.Started},ct).ConfigureAwait(false);
        if(!inspector.Update(session,state))throw new IOException("Se perdió el canal verificado del renderer");
        if(state.GetProperty("controlReadback").GetBoolean()){setting=state.GetProperty("settingEnabled").GetBoolean();monitor?.ControlReadback(setting.Value,Serial(state));}
    }
    public async Task RestoreAsync(Dlss5Session session,CancellationToken ct)
    {
        if(directory is null)return;
        var live=await client.CallAsync("GetRuntimeStatus",new{gameDir=directory,pid=session.Pid,started=session.Started},ct).ConfigureAwait(false);inspector.Update(session,live);
        if(inspector.Running(session)){if(monitor?.Read() is not {ConfirmedOff:true})await SetEnabledAsync(session,false,ct).ConfigureAwait(false);return;}
        // Missing/stale renderer attestation is not proof that the process exited.
        // Keep files in place if that PID still exists or cannot be queried.
        if(!ProcessExited(session.Pid))throw new IOException("Canal del renderer sin confirmar; Restore aplazado hasta cerrar el juego");
        await client.CallAsync("RestoreOriginals",new{gameDir=directory},ct).ConfigureAwait(false);
    }
    internal static bool ProcessExited(int pid)
    {
        try{using var process=System.Diagnostics.Process.GetProcessById(pid);return process.HasExited;}
        catch(ArgumentException){return true;}
        catch{return false;}
    }
    public async Task EndSessionAsync(Dlss5Session session,CancellationToken ct)
    {
        var live=await client.CallAsync("GetRuntimeStatus",new{gameDir=directory,pid=session.Pid,started=session.Started},ct).ConfigureAwait(false);inspector.Update(session,live);
        try{if(inspector.Running(session)&&monitor?.Read() is not {ConfirmedOff:true})await SetEnabledAsync(session,false,ct).ConfigureAwait(false);}
        finally{if(directory is not null)await client.CallAsync("CloseRuntimeSession",new{pid=session.Pid,started=session.Started},ct).ConfigureAwait(false);}
    }
}

