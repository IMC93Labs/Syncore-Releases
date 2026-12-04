using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using SynCore.Infrastructure;
using SynCore.ControllerVirtualization.Shared;
using Microsoft.Extensions.Logging;

namespace SynCore.App.Services;

internal static class ControllerVirtualizationFeature
{
    internal const string EnableArgument="--controller-virtualization-test";
    internal const string DisableArgument="--disable-controller-virtualization";
    internal const string HelperArgument="--controller-virtualization-helper";
    internal static bool IsEnabled(IEnumerable<string> args)=>!args.Any(value=>value.Equals(DisableArgument,StringComparison.OrdinalIgnoreCase));
    internal static string CompanionPath(string fileName,string? processPath=null,string? appBaseDirectory=null)
    {
        string? executableDirectory=Path.GetDirectoryName(processPath??Environment.ProcessPath);
        string primary=Path.Combine(executableDirectory??appBaseDirectory??AppContext.BaseDirectory,fileName);
        if(File.Exists(primary))return primary;
        string fallback=Path.Combine(appBaseDirectory??AppContext.BaseDirectory,fileName);
        return File.Exists(fallback)?fallback:primary;
    }
}

/// <summary>Stops a helper that fails on every start from being reopened for ever.</summary>
internal sealed class HelperRestartBudget(int limit=3,TimeSpan? window=null)
{
    private readonly TimeSpan span=window??TimeSpan.FromMinutes(10);
    private readonly Queue<DateTimeOffset> taken=new();
    internal bool TryTake(DateTimeOffset now)
    {
        lock(taken)
        {
            while(taken.Count>0&&now-taken.Peek()>=span)taken.Dequeue();
            if(taken.Count>=limit)return false;
            taken.Enqueue(now);return true;
        }
    }
}

internal sealed record ControllerVirtualizationHelperStatus(bool Ready,string Message,string? PhysicalControllerId=null,string? VirtualControllerId=null,string State="VirtualizationActive");

internal sealed class WindowsControllerVirtualizationSession(AppPaths paths,ILogger<WindowsControllerVirtualizationSession> logger):IControllerVirtualizationSession,IControllerHostResidency,IControllerControlCenterHost,IDisposable
{
    private readonly ControllerVirtualizationStateMachine machine=new();
    private readonly SemaphoreSlim gate=new(1,1);
    private HostHelper? host;
    private TaskCompletionSource<bool>? backendRestored;
    private bool disposed,closing;
    private readonly HelperRestartBudget restarts=new();
    private ControlCenterQuickSnapshot? lastQuickState;private IReadOnlyList<ControllerControlCenterItem>? lastInventory;
    public event EventHandler? GuidePressed {add{} remove{}}
    public event Action<GuideButtonState>? GuideStateChanged;
    public event Action<ControlCenterQuickCommand>? QuickCommandReceived;
    public Task WaitForBackendRestoredAsync()=>Volatile.Read(ref backendRestored)?.Task??Task.CompletedTask;
    public void SetQuickState(ControlCenterQuickSnapshot state){lastQuickState=state;var current=host;if(current is not null)PublishSnapshot(current.StatusFile+".quick.json",state);}
    public void SetControllerInventory(IReadOnlyList<ControllerControlCenterItem> items){lastInventory=items;var current=host;if(current is not null)PublishSnapshot(current.StatusFile+".controllers.json",items);}
    private long lastSnapshotWarning;
    private void PublishSnapshot<T>(string file,T value)
    {
        if(TryPublishSnapshot(file,value,out var error))return;
        var now=Environment.TickCount64;if(now-lastSnapshotWarning<5000)return;lastSnapshotWarning=now;
        logger.LogWarning(error,"Control Center no pudo publicar su snapshot; conserva el anterior y volverá a intentarlo en la siguiente actualización.");
    }
    internal static bool TryPublishSnapshot<T>(string file,T value,out Exception? error)
    {
        // A helper/AV reader may deny atomic replacement briefly. This is a
        // replaceable UI snapshot, never a command or a user's durable data.
        // Do not wait/retry on the Dispatcher or publish a partial JSON file.
        var temporary=file+"."+Guid.NewGuid().ToString("N")+".tmp";error=null;
        try{File.WriteAllText(temporary,JsonSerializer.Serialize(value));File.Move(temporary,file,true);return true;}
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){error=ex;return false;}
        finally{try{File.Delete(temporary);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}}
    }
    public ControllerHostLifecycleState HostState
    {
        get{var current=host;if(current is null)return ControllerHostLifecycleState.Stopped;try{if(current.Process.HasExited)return ControllerHostLifecycleState.Stopped;}catch(InvalidOperationException){return ControllerHostLifecycleState.Stopped;}return machine.State is ControllerVirtualizationState.Forwarding or ControllerVirtualizationState.Neutralized?ControllerHostLifecycleState.VirtualizationActive:ControllerHostLifecycleState.HostReady;}
    }
    public ControllerVirtualizationState State
    {
        get
        {
            var current=host;if(current is not null){try{if(current.Process.HasExited)return ControllerVirtualizationState.Failed;}catch(InvalidOperationException){return ControllerVirtualizationState.Failed;}}
            if(current is not null&&machine.State is ControllerVirtualizationState.Forwarding or ControllerVirtualizationState.Neutralized&&ReadStatus(current.StatusFile)?.State!="VirtualizationActive")return ControllerVirtualizationState.Failed;
            return machine.State;
        }
    }

    public async Task<ControllerVirtualizationPreparation> PrepareAsync(Guid gameId,CancellationToken ct=default)
    {
        await gate.WaitAsync(ct);
        try
        {
            if(host is not null&&State==ControllerVirtualizationState.Failed)await ShutdownHostCoreAsync("HelperExited");
            if(machine.State==ControllerVirtualizationState.Forwarding&&host is not null)return new(true,"La sesión virtual ya está preparada.",host.PhysicalControllerId,host.VirtualControllerId);
            if(!machine.TryTransition(ControllerVirtualizationState.Idle,ControllerVirtualizationState.Preparing))return new(false,$"Estado no disponible: {machine.State}.");
            if(host is null)await StartHostAsync(ct);
            RuntimeLifecycleDiagnostics.Candidate("ControllerActivate begin");
            host!.Activated.Reset();host.Activate.Set();
            bool activated=await Task.Run(()=>host.Activated.WaitOne(TimeSpan.FromSeconds(20)),ct);
            ControllerVirtualizationHelperStatus? activationStatus=ReadStatus(host.StatusFile);RuntimeLifecycleDiagnostics.Candidate($"ControllerActivate end signaled={activated} state={activationStatus?.State}");
            if(!activated||activationStatus is not {Ready:true,State:"VirtualizationActive"})
            {
                if(!activated||activationStatus?.State=="Stopping")await ShutdownHostCoreAsync("ActivationFailed");
                machine.TryTransition(ControllerVirtualizationState.Preparing,ControllerVirtualizationState.Failed);machine.TryTransition(ControllerVirtualizationState.Failed,ControllerVirtualizationState.Idle);
                string reason=activationStatus?.Message??(activated?"El helper no confirmó aislamiento.":"Timeout preparando virtualización.");
                logger.LogWarning("Virtualización deshabilitada para {GameId}: {Reason}",gameId,reason);return new(false,reason);
            }
            host.PhysicalControllerId=activationStatus.PhysicalControllerId;host.VirtualControllerId=activationStatus.VirtualControllerId;
            backendRestored=new(TaskCreationOptions.RunContinuationsAsynchronously);
            machine.TryTransition(ControllerVirtualizationState.Preparing,ControllerVirtualizationState.Forwarding);
            logger.LogInformation("Virtualización preparada para {GameId}. Physical={Physical}; Virtual={Virtual}",gameId,activationStatus.PhysicalControllerId,activationStatus.VirtualControllerId);
            return new(true,activationStatus.Message,activationStatus.PhysicalControllerId,activationStatus.VirtualControllerId);
        }
        catch(OperationCanceledException){await StopCoreAsync("PreflightCancelled");throw;}
        catch(Exception ex)
        {
            if(machine.State is ControllerVirtualizationState.Forwarding or ControllerVirtualizationState.Neutralized)await StopCoreAsync("PreflightException");
            machine.TryTransition(ControllerVirtualizationState.Preparing,ControllerVirtualizationState.Failed);machine.TryTransition(ControllerVirtualizationState.Failed,ControllerVirtualizationState.Idle);
            logger.LogWarning(ex,"El preflight de virtualización falló; se conserva el lanzamiento normal.");return new(false,ex.Message);
        }
        finally{gate.Release();}
    }

    public async Task<ControllerHostReadiness> EnsureHostReadyAsync(CancellationToken ct=default)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if(host is not null&&State==ControllerVirtualizationState.Failed)await ShutdownHostCoreAsync("ResidentHelperExited").ConfigureAwait(false);
            if(host is null)await StartHostAsync(ct).ConfigureAwait(false);return new(true,"Host de mando disponible.");
        }
        catch(Exception ex)when(ex is not OperationCanceledException)
        {
            if(host is not null)try{await ShutdownHostCoreAsync("ResidentStartFailed").ConfigureAwait(false);}catch{}logger.LogWarning(ex,"No se pudo iniciar el host de mando para Console Home.");return new(false,ex.Message);
        }
        finally{gate.Release();}
    }

    public async Task ReleaseHostReadyAsync(CancellationToken ct=default)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try{logger.LogInformation("La consola libera su vista; se conserva el host Guide hasta cerrar SYNCORE. State={State}",HostState);}
        finally{gate.Release();}
    }

    private async Task StartHostAsync(CancellationToken ct)
    {
            string mainExecutable=Environment.ProcessPath??throw new InvalidOperationException("No se pudo resolver SynCore.exe.");
            string brokerDirectory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),ControllerVirtualizationPrivilegePolicy.BrokerService);
            string helperExe=Path.Combine(brokerDirectory,"Client",ControllerVirtualizationPrivilegePolicy.HelperExecutable);
            if(!File.Exists(helperExe))throw new FileNotFoundException("Configura una vez Controller Device Broker para utilizar virtualización sin UAC.",helperExe);
            string dotnetRoot=Path.Combine(brokerDirectory,"runtime");
            if(!File.Exists(Path.Combine(dotnetRoot,"dotnet.exe")))throw new InvalidOperationException("Falta el runtime protegido del helper de virtualización.");
            string directory=Path.Combine(paths.LogsDirectory,"ControllerVirtualization");Directory.CreateDirectory(directory);
            string sessionId=Guid.NewGuid().ToString("N");
            string readyName=$"Local\\GSH.ControllerVirtualization.Ready.{sessionId}";
            string activateName=$"Local\\GSH.ControllerVirtualization.Activate.{sessionId}";
            string activatedName=$"Local\\GSH.ControllerVirtualization.Activated.{sessionId}";
            string deactivateName=$"Local\\GSH.ControllerVirtualization.Deactivate.{sessionId}";
            string deactivatedName=$"Local\\GSH.ControllerVirtualization.Deactivated.{sessionId}";
            string stopName=$"Local\\GSH.ControllerVirtualization.Stop.{sessionId}";
            string statusPath=Path.Combine(directory,$"{sessionId}.status.json");
            string journalPath=Path.Combine(directory,$"{sessionId}.rollback.json");
            string logPath=Path.Combine(directory,$"{sessionId}.log");
            using var ready=new EventWaitHandle(false,EventResetMode.ManualReset,readyName);
            var guide=new EventWaitHandle(false,EventResetMode.AutoReset,$"Local\\GSH.ControllerVirtualization.Guide.{sessionId}");
            var quick=new EventWaitHandle(false,EventResetMode.AutoReset,$"Local\\GSH.ControllerVirtualization.Quick.{sessionId}");
            var activate=new EventWaitHandle(false,EventResetMode.AutoReset,activateName);
            var activated=new EventWaitHandle(false,EventResetMode.AutoReset,activatedName);
            var deactivate=new EventWaitHandle(false,EventResetMode.AutoReset,deactivateName);
            var deactivated=new EventWaitHandle(false,EventResetMode.AutoReset,deactivatedName);
            var stop=new EventWaitHandle(false,EventResetMode.ManualReset,stopName);
            string helperDirectory=Path.GetDirectoryName(helperExe)??throw new InvalidOperationException("Directorio del helper no disponible.");logger.LogInformation("Controller virtualization preflight. Helper={Helper}; Physical=Pending; Virtual=Pending; Forwarding=Pending; PhysicalHidden=Pending; Watchdog=Pending",helperExe);
            var start=ControllerVirtualizationPrivilegePolicy.RuntimeStart(helperExe,helperDirectory);
            start.Environment["DOTNET_ROOT_X64"]=dotnetRoot;start.Environment["DOTNET_ROOT"]=dotnetRoot;
            Add(start,ControllerVirtualizationFeature.HelperArgument,"--session-id",sessionId,"--parent-pid",Environment.ProcessId.ToString(),"--ready-event",readyName,"--activate-event",activateName,"--activated-event",activatedName,"--deactivate-event",deactivateName,"--deactivated-event",deactivatedName,"--stop-event",stopName,"--status-file",statusPath,"--journal-file",journalPath,"--log-file",logPath,"--main-exe",mainExecutable);
            Process process;
            try{process=Process.Start(start)??throw new InvalidOperationException("Windows no inició el helper de virtualización.");}
            catch(Win32Exception ex)when(ex.NativeErrorCode==1223)
            {
                quick.Dispose();guide.Dispose();activate.Dispose();activated.Dispose();deactivate.Dispose();deactivated.Dispose();stop.Dispose();throw new InvalidOperationException("Se canceló la autorización del host de mando; el juego seguirá con entrada normal.",ex);
            }
            catch{quick.Dispose();guide.Dispose();activate.Dispose();activated.Dispose();deactivate.Dispose();deactivated.Dispose();stop.Dispose();throw;}
            host=new(process,activate,activated,deactivate,deactivated,stop,statusPath,journalPath,guide,quick);
            var resident=host;resident.GuideMonitor=Task.Run(()=>
            {
                while(!resident.Process.HasExited){var signal=WaitHandle.WaitAny([resident.Stop,resident.Guide,resident.Quick],500);if(signal==0)break;if(signal==1)ReadGuideStates(resident);if(signal==2)ReadQuickCommands(resident);}
                // Not awaited: releasing the old host waits for this monitor to finish.
                if(!resident.Retired)_=Task.Run(()=>RecoverExitedHostAsync(resident));
            });
            bool signaled=await Task.Run(()=>ready.WaitOne(TimeSpan.FromSeconds(20)),ct);
            ControllerVirtualizationHelperStatus? status=ReadStatus(statusPath);
            if(!signaled||status is not {Ready:true,State:"HostReady"})
            {
                string reason=status?.Message??(signaled?"El helper no confirmó HostReady.":"Timeout iniciando host de mando.");await ShutdownHostCoreAsync("HostNotReady");throw new InvalidOperationException(reason);
            }
            logger.LogInformation("Controller helper HostReady. Helper={Helper}",helperExe);
    }

    public async Task StopAsync(string reason,CancellationToken ct=default)
    {
        if(reason is "GshShutdown" or "Dispose")closing=true;
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try{await StopCoreAsync(reason).ConfigureAwait(false);if(reason is "GshShutdown" or "Dispose")await ShutdownHostCoreAsync(reason).ConfigureAwait(false);backendRestored?.TrySetResult(true);}
        catch(Exception ex){backendRestored?.TrySetException(ex);throw;}
        finally{gate.Release();}
    }

    private async Task StopCoreAsync(string reason)
    {
            var current=host;if(current is null){if(machine.State==ControllerVirtualizationState.Failed)machine.TryTransition(ControllerVirtualizationState.Failed,ControllerVirtualizationState.Idle);return;}
            if(machine.State==ControllerVirtualizationState.Idle)return;
            if(machine.State==ControllerVirtualizationState.Forwarding)machine.TryTransition(ControllerVirtualizationState.Forwarding,ControllerVirtualizationState.Restoring);
            else if(machine.State==ControllerVirtualizationState.Neutralized)machine.TryTransition(ControllerVirtualizationState.Neutralized,ControllerVirtualizationState.Restoring);
            current.Deactivated.Reset();current.Deactivate.Set();
            bool restored=await Task.Run(()=>current.Deactivated.WaitOne(TimeSpan.FromSeconds(15))).ConfigureAwait(false);
            if(!restored)
            {
                logger.LogWarning("El backend no se desactivó a tiempo ({Reason}); se detiene el host para activar su watchdog.",reason);await ShutdownHostCoreAsync("DeactivateTimeout").ConfigureAwait(false);
            }
            await WaitForJournalCompletionAsync(current.JournalFile).ConfigureAwait(false);
            current.PhysicalControllerId=null;current.VirtualControllerId=null;
            if(machine.State==ControllerVirtualizationState.Restoring)machine.TryTransition(ControllerVirtualizationState.Restoring,ControllerVirtualizationState.Idle);else machine.Reset();
            logger.LogInformation("Sesión de virtualización restaurada; helper HostReady. Motivo={Reason}",reason);
    }

    private async Task ShutdownHostCoreAsync(string reason)
    {
        var current=host;if(current is null)return;current.Retired=true;current.Stop.Set();bool exited=await WaitForExitAsync(current.Process,TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        if(!exited){logger.LogWarning("El host no terminó a tiempo ({Reason}); se activa su watchdog de rollback.",reason);current.Process.Kill(true);await WaitForExitAsync(current.Process,TimeSpan.FromSeconds(10)).ConfigureAwait(false);}
        await WaitForJournalCompletionAsync(current.JournalFile).ConfigureAwait(false);
        current.Dispose();host=null;machine.Reset();logger.LogInformation("Controller helper detenido. Motivo={Reason}",reason);
    }
    // The Xbox button is read by the helper process: if it ends on its own, start another one.
    private async Task RecoverExitedHostAsync(HostHelper resident)
    {
        if(closing||disposed)return;
        if(!restarts.TryTake(DateTimeOffset.UtcNow)){logger.LogWarning("El host de mando se ha cerrado repetidamente; no se vuelve a abrir automáticamente.");return;}
        // The watchdog can need longer than one wait to give the controller back.
        for(var attempt=1;attempt<=5;attempt++)
        {
            await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            try{await gate.WaitAsync().ConfigureAwait(false);}catch(ObjectDisposedException){return;}
            try
            {
                if(closing||disposed||!ReferenceEquals(host,resident))return;
                await ShutdownHostCoreAsync("HelperExitedUnexpectedly").ConfigureAwait(false);
                await StartHostAsync(CancellationToken.None).ConfigureAwait(false);
                if(lastQuickState is {} state)SetQuickState(state);if(lastInventory is {} items)SetControllerInventory(items);
                logger.LogWarning("El host de mando se cerró de forma inesperada y se ha vuelto a abrir.");return;
            }
            catch(Exception ex){logger.LogWarning(ex,"No se pudo recuperar el host de mando. Intento={Attempt}",attempt);}
            finally{gate.Release();}
        }
    }
    private static async Task WaitForJournalCompletionAsync(string path)
    {
        if(!File.Exists(path))return;var deadline=DateTimeOffset.UtcNow.AddSeconds(20);
        while(!JournalCompleted(path)){if(DateTimeOffset.UtcNow>=deadline)throw new IOException("El watchdog todavía no ha confirmado la restauración del mando.");await Task.Delay(100).ConfigureAwait(false);}
    }
    private static bool JournalCompleted(string path)
    {
        try{return JsonSerializer.Deserialize<RollbackJournal>(File.ReadAllText(path)) is{Completed:true};}catch(IOException){return false;}catch(JsonException){return false;}
    }

    public void Dispose()
    {
        if(disposed)return;disposed=true;
        try{StopAsync("Dispose",CancellationToken.None).GetAwaiter().GetResult();}catch(Exception ex){logger.LogWarning(ex,"El watchdog completará el rollback tras Dispose.");}
        gate.Dispose();
    }

    private static ControllerVirtualizationHelperStatus? ReadStatus(string path)
    {
        try{return File.Exists(path)?JsonSerializer.Deserialize<ControllerVirtualizationHelperStatus>(File.ReadAllText(path)):null;}catch{return null;}
    }
    private static void Add(ProcessStartInfo info,params string[] arguments){foreach(string argument in arguments)info.ArgumentList.Add(argument);}
    private static async Task<bool> WaitForExitAsync(Process process,TimeSpan timeout)
    {
        try{await process.WaitForExitAsync().WaitAsync(timeout).ConfigureAwait(false);return true;}catch(TimeoutException){return false;}catch(InvalidOperationException){return true;}
    }
    public async Task CloseControlCenterAsync()
    {
        var current=host;if(current is null)return;
        try
        {
            if(current.Process.HasExited)return;var sessionId=Path.GetFileNameWithoutExtension(current.StatusFile).Replace(".status","");
            using var closed=EventWaitHandle.OpenExisting($@"Local\GSH.ControllerVirtualization.OverlayClosed.{sessionId}");
            using var close=EventWaitHandle.OpenExisting($@"Local\GSH.ControllerVirtualization.CloseOverlay.{sessionId}");
            closed.Reset();close.Set();if(!await Task.Run(()=>closed.WaitOne(TimeSpan.FromSeconds(2))))throw new InvalidOperationException("El helper no confirmó el cierre de Control Center.");
        }
        catch(Exception ex)when(ex is WaitHandleCannotBeOpenedException or InvalidOperationException or IOException)
        {logger.LogWarning(ex,"Se recupera el mando mediante la desactivación segura existente.");await StopAsync("ConsoleExitOverlayFailure");}
    }    private void ReadGuideStates(HostHelper resident)
    {
        try{using var file=new FileStream(resident.StatusFile+".guide.events",FileMode.Open,FileAccess.Read,FileShare.ReadWrite);file.Position=resident.GuideOffset;using var reader=new StreamReader(file);var text=reader.ReadToEnd();int end=text.LastIndexOf('\n');if(end<0)return;var complete=text[..(end+1)];resident.GuideOffset+=System.Text.Encoding.UTF8.GetByteCount(complete);foreach(var line in complete.Split('\n',StringSplitOptions.RemoveEmptyEntries))if(JsonSerializer.Deserialize<GuideButtonState>(line) is {} state)GuideStateChanged?.Invoke(state);}catch(Exception ex)when(ex is IOException or JsonException){logger.LogWarning(ex,"No se pudo leer la pulsación Guide.");}
    }
    private void ReadQuickCommands(HostHelper resident)
    {
        try
        {
            using var file=new FileStream(resident.StatusFile+".quick.commands",FileMode.Open,FileAccess.Read,FileShare.ReadWrite);file.Position=resident.QuickOffset;using var reader=new StreamReader(file);var text=reader.ReadToEnd();int end=text.LastIndexOf('\n');if(end<0)return;var complete=text[..(end+1)];resident.QuickOffset+=System.Text.Encoding.UTF8.GetByteCount(complete);
            foreach(var line in complete.Split('\n',StringSplitOptions.RemoveEmptyEntries))if(JsonSerializer.Deserialize<ControlCenterQuickCommand>(line) is {} command)QuickCommandReceived?.Invoke(command);
        }catch(Exception ex)when(ex is IOException or JsonException){logger.LogWarning(ex,"No se pudo leer un ajuste rápido del Control Center.");}
    }
    private sealed class HostHelper(Process process,EventWaitHandle activate,EventWaitHandle activated,EventWaitHandle deactivate,EventWaitHandle deactivated,EventWaitHandle stop,string statusFile,string journalFile,EventWaitHandle guide,EventWaitHandle quick):IDisposable
    {
        public volatile bool Retired;public long QuickOffset,GuideOffset;public EventWaitHandle Quick{get;}=quick;public EventWaitHandle Guide{get;}=guide;public Task GuideMonitor{get;set;}=Task.CompletedTask;
        public Process Process{get;}=process;public EventWaitHandle Activate{get;}=activate;public EventWaitHandle Activated{get;}=activated;public EventWaitHandle Deactivate{get;}=deactivate;public EventWaitHandle Deactivated{get;}=deactivated;public EventWaitHandle Stop{get;}=stop;public string StatusFile{get;}=statusFile;public string JournalFile{get;}=journalFile;public string? PhysicalControllerId{get;set;}public string? VirtualControllerId{get;set;}
        public void Dispose(){Stop.Set();try{GuideMonitor.GetAwaiter().GetResult();}catch{}Quick.Dispose();Guide.Dispose();Activate.Dispose();Activated.Dispose();Deactivate.Dispose();Deactivated.Dispose();Stop.Dispose();Process.Dispose();}
    }
}
