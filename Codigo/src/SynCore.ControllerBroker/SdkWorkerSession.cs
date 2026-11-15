using System.Diagnostics;
using System.IO.Pipes;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using HIDMaestro;
using SynCore.ControllerVirtualization.Shared;

namespace SynCore.ControllerBroker;

// Private SYSTEM pipe. The public helper protocol and its authorization remain unchanged.
internal sealed class SdkWorkerSession:IAsyncDisposable
{
    internal const int Magic=0x53444B31;
    private NamedPipeServerStream? pipe;private Process? child;private WorkerJob? job;
    private BinaryReader? reader;private BinaryWriter? writer;private IReadOnlySet<HMAxis> axes=new HashSet<HMAxis>();
    private int disposed;
    internal async Task StartAsync(CancellationToken ct,Action<int,long> started,Action<string[]> created)
    {
        string name="GameSyncHub.SDK."+Guid.NewGuid().ToString("N");
        var acl=new PipeSecurity();acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.LocalSystemSid,null),PipeAccessRights.FullControl,AccessControlType.Allow));
        pipe=NamedPipeServerStreamAcl.Create(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous,4096,4096,acl);
        job=new();
        var start=new ProcessStartInfo(Environment.ProcessPath??throw new IOException("Runtime no identificado.")){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=AppContext.BaseDirectory};
        // Service deployment is dotnet + protected assembly; apphost is supported for tests.
        if(Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))start.ArgumentList.Add(Assembly.GetEntryAssembly()!.Location);
        start.ArgumentList.Add("--sdk-worker");start.ArgumentList.Add(name);start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        child=Process.Start(start)??throw new IOException("No se pudo iniciar el worker.");job.Assign(child);
        started(child.Id,child.StartTime.ToUniversalTime().Ticks);
        await pipe.WaitForConnectionAsync(ct).WaitAsync(TimeSpan.FromSeconds(10),ct);
        if(!GetNamedPipeClientProcessId(pipe.SafePipeHandle.DangerousGetHandle(),out uint actual)||actual!=child.Id)throw new UnauthorizedAccessException("Worker no autorizado.");
        reader=new(new BufferedStream(pipe,4096),Encoding.UTF8,true);writer=new(new BufferedStream(pipe,4096),Encoding.UTF8,true);
        writer.Write(Magic);writer.Flush();
        await Task.Run(()=>
        {
            byte response=reader.ReadByte();if(response==255)throw new IOException(reader.ReadString());if(response!=14)throw new InvalidDataException("Inicio del worker inválido.");
            if(reader.ReadInt32()!=Magic)throw new InvalidDataException("Versión del worker incompatible.");
            int count=reader.ReadInt32();if(count<1||count>16)throw new InvalidDataException("Inventario del worker inválido.");
            var instances=new string[count];
            for(int i=0;i<count;i++){instances[i]=reader.ReadString();if(instances[i].Length>512||!ControllerVirtualizationPrivilegePolicy.IsFixedXbox360Instance(instances[i]))throw new InvalidDataException("Dispositivo fuera del ámbito.");}
            count=reader.ReadInt32();if(count<1||count>Enum.GetValues<HMAxis>().Length)throw new InvalidDataException("Ejes inválidos.");
            var allowed=new HashSet<HMAxis>();for(int i=0;i<count;i++){var axis=(HMAxis)reader.ReadInt32();if(!Enum.IsDefined(axis)||!allowed.Add(axis))throw new InvalidDataException("Ejes inválidos.");}axes=allowed;
            created(instances);writer.Write((byte)14);writer.Flush();
            if(reader.ReadByte()!=10)throw new InvalidDataException("Worker no preparado.");
        },ct).WaitAsync(TimeSpan.FromSeconds(30),ct);
    }
    internal async Task RelayAsync(BinaryReader client,BinaryWriter response,object outputGate,Action closeClient,CancellationToken ct)
    {
        using var cancelled=ct.Register(()=>{pipe?.Dispose();closeClient();});
        var input=Task.Run(()=>
        {
            while(true){byte operation=client.ReadByte();if(operation==4){writer!.Write(operation);writer.Flush();return;}if(operation!=3)throw new InvalidDataException("Operación no permitida.");var frame=BrokerFrame.Read(client,axes);writer!.Write(operation);frame.Write(writer);writer.Flush();}
        });
        var output=Task.Run(()=>
        {
            while(true)
            {
                byte operation=reader!.ReadByte();
                if(operation==13)return;
                if(operation==255)throw new IOException(reader.ReadString());
                if(operation==11){int sequence=reader.ReadInt32();lock(outputGate){response.Write(operation);response.Write(sequence);response.Flush();}continue;}
                if(operation!=12)throw new InvalidDataException("Respuesta del worker inválida.");
                byte source=reader.ReadByte(),id=reader.ReadByte();uint sequenceNo=reader.ReadUInt32();int count=reader.ReadInt32();
                if(source!=(byte)HMOutputSource.XInput||count<0||count>64)throw new InvalidDataException("Feedback inválido.");
                byte[] bytes=reader.ReadBytes(count);if(bytes.Length!=count)throw new EndOfStreamException();
                lock(outputGate){response.Write(operation);response.Write(source);response.Write(id);response.Write(sequenceNo);response.Write(count);response.Write(bytes);response.Flush();}
            }
        });
        try
        {
            var first=await Task.WhenAny(input,output);
            if(first==output){await output;if(!input.IsCompleted)throw new IOException("El worker terminó sin una retirada solicitada.");}
            await input;await output.WaitAsync(TimeSpan.FromSeconds(30),ct);
        }
        catch{pipe?.Dispose();closeClient();_ = Task.WhenAll(input,output).ContinueWith(t=>_ = t.Exception,TaskContinuationOptions.OnlyOnFaulted);throw;}
    }
    public async ValueTask DisposeAsync()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        // EOF requests SDK disposal, even if startup or the helper failed.
        pipe?.Dispose();
        try{if(child is not null&&!child.HasExited)await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8));}
        catch(TimeoutException){job?.Dispose();job=null;if(child is not null)await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));}
        finally{job?.Dispose();child?.Dispose();}
    }
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool GetNamedPipeClientProcessId(nint pipe,out uint pid);
}

// Closing the service/lease handle kills only its worker tree, never a physical controller.
internal sealed class WorkerJob:IDisposable
{
    private nint handle;
    internal WorkerJob()
    {
        handle=CreateJobObject(0,null);if(handle==0)throw new System.ComponentModel.Win32Exception();
        var limits=new ExtendedLimits{Basic=new BasicLimits{Flags=0x2000}};
        if(!SetInformationJobObject(handle,9,ref limits,Marshal.SizeOf<ExtendedLimits>())){Dispose();throw new System.ComponentModel.Win32Exception();}
    }
    internal void Assign(Process child){if(!AssignProcessToJobObject(handle,child.Handle))throw new System.ComponentModel.Win32Exception();}
    public void Dispose(){if(handle!=0){CloseHandle(handle);handle=0;}}
    [StructLayout(LayoutKind.Sequential)]private struct BasicLimits{public long PerProcess,PerJob;public uint Flags;public nuint MinWorkingSet,MaxWorkingSet;public uint ActiveProcessLimit;public nuint Affinity;public uint PriorityClass,SchedulingClass;}
    [StructLayout(LayoutKind.Sequential)]private struct IoCounters{public ulong ReadOperations,WriteOperations,OtherOperations,ReadBytes,WriteBytes,OtherBytes;}
    [StructLayout(LayoutKind.Sequential)]private struct ExtendedLimits{public BasicLimits Basic;public IoCounters Io;public nuint ProcessMemory,JobMemory,PeakProcessMemory,PeakJobMemory;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern nint CreateJobObject(nint attributes,string? name);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool SetInformationJobObject(nint job,int kind,ref ExtendedLimits limits,int size);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool AssignProcessToJobObject(nint job,nint process);
    [DllImport("kernel32.dll")]private static extern bool CloseHandle(nint handle);
}
