using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using SynCore.ControllerVirtualization.Shared;
using HIDMaestro;

namespace SynCore.ControllerBroker;

internal static class Program
{
    internal static readonly string DataDirectory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),ControllerVirtualizationPrivilegePolicy.BrokerService);
    public static int Main(string[] args)
    {
        if(args.Length==0)return WindowsService.Run(ct=>new DeviceBroker().RunAsync(ct));
        if(args.Length==3&&args[0]=="--sdk-worker"&&int.TryParse(args[2],out int parentPid))return SdkSessionWorker.Run(args[1],parentPid);
        if(args.Length==1&&args[0].Equals("--install-driver",StringComparison.OrdinalIgnoreCase))
        {
            if(!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))return 3;
            using var context=new HMContext();
            context.LoadDefaultProfiles();
            if(!context.IsDriverInstalled)context.InstallDriver();
            return context.IsDriverInstalled?0:1;
        }
        if(args.Length==1&&args[0].Equals("--contract-smoke",StringComparison.OrdinalIgnoreCase))
        {
            _=typeof(HMContext).Assembly.GetName();
            return ControllerVirtualizationPrivilegePolicy.ProtocolMagic!=0&&!string.IsNullOrWhiteSpace(ControllerVirtualizationPrivilegePolicy.BrokerPipe)&&!string.IsNullOrWhiteSpace(ControllerVirtualizationPrivilegePolicy.BrokerService)?0:1;
        }
        return 2;
    }
}

internal sealed record BrokerConfiguration(string AllowedUserSid);

// No executable names, file paths, device IDs or profiles are accepted from the client.
// Only the fixed Xbox 360 profile and journals written by this service can reach PnP.
internal sealed class DeviceBroker
{
    private readonly SemaphoreSlim deviceGate=new(1,1);
    private readonly List<Task> clients=[];
    private readonly string sid=JsonSerializer.Deserialize<BrokerConfiguration>(File.ReadAllText(Path.Combine(Program.DataDirectory,"configuration.json")))!.AllowedUserSid;
    public async Task RunAsync(CancellationToken ct)
    {
        _=new SecurityIdentifier(sid);
        await RecoverAsync(null,ct);
        try
        {
            while(!ct.IsCancellationRequested)
            {
                var acl=BrokerAuthorization.PipeAcl(sid);
                var pipe=NamedPipeServerStreamAcl.Create(ControllerVirtualizationPrivilegePolicy.BrokerPipe,PipeDirection.InOut,4,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,4096,4096,acl);
                try{await pipe.WaitForConnectionAsync(ct);}catch{pipe.Dispose();throw;}
                clients.RemoveAll(task=>task.IsCompleted);clients.Add(Task.Run(()=>ServeAsync(pipe,ct)));
            }
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        finally{await Task.WhenAll(clients);}
    }

    private async Task ServeAsync(NamedPipeServerStream pipe,CancellationToken shutdown)
    {
        using(pipe)
        {
            // Separate buffers preserve full duplex and send each validated frame/response in one pipe write.
            // The outer pipe scope owns the handle; these wrappers must not close it independently.
            var reader=new BinaryReader(new BufferedStream(pipe,4096),Encoding.UTF8,true);var writer=new BinaryWriter(new BufferedStream(pipe,4096),Encoding.UTF8,true);
            var outputGate=new object();SdkWorkerSession? worker=null;DeviceJournal? journal=null;bool acquired=false;string[]? before=null;
            using var ownerExited=new CancellationTokenSource();
            using var closeOnShutdown=shutdown.Register(()=>pipe.Dispose());
            try
            {
                var header=new byte[21];await pipe.ReadExactlyAsync(header,shutdown).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
                int pid=BrokerAuthorization.ValidateClient(pipe,sid,Path.Combine(AppContext.BaseDirectory,"Client",ControllerVirtualizationPrivilegePolicy.HelperExecutable));
                using var owner=Process.GetProcessById(pid);long started=owner.StartTime.ToUniversalTime().Ticks;
                _ = WatchOwnerAsync(owner,pipe,ownerExited.Token);
                if(BitConverter.ToInt32(header)!=ControllerVirtualizationPrivilegePolicy.ProtocolMagic)throw new InvalidDataException("Protocolo no compatible.");
                byte command=header[4];var id=new Guid(header.AsSpan(5,16));if(id==Guid.Empty)throw new InvalidDataException("Sesión inválida.");
                if(command==2){await RecoverAsync(id,shutdown);lock(outputGate){writer.Write((byte)13);writer.Flush();}ownerExited.Cancel();return;}
                if(command==3){Log($"ClientAccepted command=Cpu pid={pid}");CpuTemperatureSession.Serve(reader,writer,outputGate);return;}
                if(command!=1)throw new InvalidDataException("Operación no permitida.");Log($"ClientAccepted command=Controller pid={pid}");
                if(!await deviceGate.WaitAsync(0,shutdown))throw new InvalidOperationException("El dispositivo virtual ya tiene un propietario.");acquired=true;
                var journalPath=JournalPath(id);if(File.Exists(journalPath))throw new InvalidOperationException("La identidad de sesión ya fue utilizada.");
                before=Native.Instances();
                journal=new(id,owner.Id,started,[],false,BeforeInstances:before.Where(ControllerVirtualizationPrivilegePolicy.IsFixedXbox360Instance).ToArray());WriteJournal(journal);
                worker=new();
                await worker.StartAsync(shutdown,(workerPid,workerStart)=>{journal=journal with{WorkerPid=workerPid,WorkerStartTicks=workerStart};WriteJournal(journal);Log($"WorkerStarted session={id:N} pid={workerPid}");},instances=>{journal=journal with{InstanceIds=instances};WriteJournal(journal);Log($"WorkerReady session={id:N} instances={instances.Length}");});
                lock(outputGate){writer.Write((byte)10);writer.Flush();}
                await worker.RelayAsync(reader,writer,outputGate,()=>pipe.Dispose(),shutdown);
                ownerExited.Cancel();
            }
            catch(Exception ex)when(ex is not OutOfMemoryException)
            {
                try{Log($"ClientFailed type={ex.GetType().Name} message={ex.Message}");}catch{}
                try{lock(outputGate){writer.Write((byte)255);writer.Write(ex.Message.Length>512?ex.Message[..512]:ex.Message);writer.Flush();}}catch{}
            }
            finally
            {
                ownerExited.Cancel();
                try
                {
                    if(worker is not null)await worker.DisposeAsync();
                    if(journal is not null&&before is not null){var instances=journal.InstanceIds.Union(Native.Instances().Except(before,StringComparer.OrdinalIgnoreCase).Where(ControllerVirtualizationPrivilegePolicy.IsFixedXbox360Instance),StringComparer.OrdinalIgnoreCase).ToArray();journal=journal with{InstanceIds=instances};WriteJournal(journal);}
                    if(journal is not null){foreach(string instance in journal.InstanceIds.Intersect(Native.Instances(),StringComparer.OrdinalIgnoreCase))Native.RemoveOwned(instance);if(journal.InstanceIds.Intersect(Native.Instances(),StringComparer.OrdinalIgnoreCase).Any())throw new IOException("Rollback pendiente.");WriteJournal(journal with{Completed=true});Log($"WorkerCompleted session={journal.SessionId:N} pid={journal.WorkerPid}");}
                    try{lock(outputGate){writer.Write((byte)13);writer.Flush();}}catch{}
                }
                catch(Exception ex){File.AppendAllText(Path.Combine(Program.DataDirectory,"recovery.log"),$"{DateTimeOffset.UtcNow:O} RecoveryPending {ex.Message}\n");}
                finally{if(acquired)deviceGate.Release();}
            }
        }
    }
    private async Task RecoverAsync(Guid? requested,CancellationToken ct)
    {
        await deviceGate.WaitAsync(ct);
        try
        {
            var files=requested.HasValue?(File.Exists(JournalPath(requested.Value))?new[]{JournalPath(requested.Value)}:[]):Directory.GetFiles(Program.DataDirectory,"*.lease.json");
            foreach(string file in files)
            {
                var journal=JsonSerializer.Deserialize<DeviceJournal>(File.ReadAllText(file));if(journal is null||journal.Completed)continue;
                if(Native.SameProcessAlive(journal.OwnerPid,journal.OwnerStartTicks))throw new InvalidOperationException("El propietario del dispositivo todavía está activo.");
                if(journal.WorkerPid!=0&&Native.SameProcessAlive(journal.WorkerPid,journal.WorkerStartTicks))throw new InvalidOperationException("El worker del dispositivo todavía está activo.");
                if(journal.BeforeInstances is not null){journal=journal with{InstanceIds=journal.RecoveryInstances(Native.Instances())};WriteJournal(journal);}
                foreach(string instance in journal.InstanceIds.Intersect(Native.Instances(),StringComparer.OrdinalIgnoreCase))Native.RemoveOwned(instance);
                if(journal.InstanceIds.Intersect(Native.Instances(),StringComparer.OrdinalIgnoreCase).Any())throw new IOException("La recuperación PnP no se ha completado.");WriteJournal(journal with{Completed=true});
            }
        }
        finally{deviceGate.Release();}
    }
    private static string JournalPath(Guid id)=>Path.Combine(Program.DataDirectory,id.ToString("N")+".lease.json");
    private static void Log(string text)=>File.AppendAllText(Path.Combine(Program.DataDirectory,"worker-sessions.log"),$"{DateTimeOffset.UtcNow:O} {text}\n");
    private static void WriteJournal(DeviceJournal value){string path=JournalPath(value.SessionId);File.WriteAllText(path+".tmp",JsonSerializer.Serialize(value));File.Move(path+".tmp",path,true);}
    private static async Task WatchOwnerAsync(Process owner,NamedPipeServerStream pipe,CancellationToken ct){try{await owner.WaitForExitAsync(ct);pipe.Dispose();}catch(OperationCanceledException){}catch(InvalidOperationException){pipe.Dispose();}}
}

internal static class Native
{
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]private static extern int CM_Get_Device_ID_List_SizeW(out uint length,string filter,uint flags);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode)]private static extern int CM_Get_Device_ID_ListW(string filter,char[] buffer,uint length,uint flags);
    internal static string[] Instances(){if(CM_Get_Device_ID_List_SizeW(out uint length,"HIDMaestro",0x100)!=0||length<=1)return [];var buffer=new char[length];if(CM_Get_Device_ID_ListW("HIDMaestro",buffer,length,0x100)!=0)return [];return new string(buffer).Split('\0',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);}
    internal static bool SameProcessAlive(int pid,long ticks){try{using var process=Process.GetProcessById(pid);return !process.HasExited&&process.StartTime.ToUniversalTime().Ticks==ticks;}catch(ArgumentException){return false;}}
    internal static void RemoveOwned(string instance)
    {
        if(!ControllerVirtualizationPrivilegePolicy.IsFixedXbox360Instance(instance))throw new InvalidDataException("Dispositivo fuera del ámbito del broker.");
        var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"pnputil.exe")){UseShellExecute=false,CreateNoWindow=true};info.ArgumentList.Add("/remove-device");info.ArgumentList.Add(instance);info.ArgumentList.Add("/subtree");
        using var process=Process.Start(info)??throw new IOException("No se inició recuperación PnP.");if(!process.WaitForExit(30_000)||(process.ExitCode!=0&&Instances().Contains(instance,StringComparer.OrdinalIgnoreCase)))throw new IOException("No se completó recuperación PnP.");
    }
}

internal static class WindowsService
{
    private static readonly CancellationTokenSource stop=new();private static nint statusHandle;private static Func<CancellationToken,Task>? run;
    private static readonly ServiceMain main=ServiceEntry;private static readonly Handler handler=Control;
    public static int Run(Func<CancellationToken,Task> action)
    {
        run=action;var table=new[]{new TableEntry{Name=ControllerVirtualizationPrivilegePolicy.BrokerService,Main=Marshal.GetFunctionPointerForDelegate(main)},new TableEntry()};
        return StartServiceCtrlDispatcher(table)?0:Marshal.GetLastWin32Error();
    }
    private static void ServiceEntry(int count,nint args)
    {
        statusHandle=RegisterServiceCtrlHandler(ControllerVirtualizationPrivilegePolicy.BrokerService,handler);Set(2);Set(4);
        try{run!(stop.Token).GetAwaiter().GetResult();Set(1);}catch{Set(1,1);}
    }
    private static void Control(uint control){if(control==1){Set(3);stop.Cancel();}}
    private static void Set(uint state,uint exit=0){var status=new Status{Type=0x10,State=state,Accepted=state==4?1u:0u,Exit=exit,WaitHint=state is 2 or 3?30_000u:0u};_ = SetServiceStatus(statusHandle,ref status);}
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]private struct TableEntry{[MarshalAs(UnmanagedType.LPWStr)]public string? Name;public nint Main;}
    [StructLayout(LayoutKind.Sequential)]private struct Status{public uint Type,State,Accepted,Exit,SpecificExit,Checkpoint,WaitHint;}
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]private delegate void ServiceMain(int count,nint args);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]private delegate void Handler(uint control);
    [DllImport("advapi32.dll",EntryPoint="StartServiceCtrlDispatcherW",CharSet=CharSet.Unicode,SetLastError=true)]private static extern bool StartServiceCtrlDispatcher([In] TableEntry[] table);
    [DllImport("advapi32.dll",EntryPoint="RegisterServiceCtrlHandlerW",CharSet=CharSet.Unicode,SetLastError=true)]private static extern nint RegisterServiceCtrlHandler(string name,Handler callback);
    [DllImport("advapi32.dll",SetLastError=true)]private static extern bool SetServiceStatus(nint handle,ref Status status);
}
