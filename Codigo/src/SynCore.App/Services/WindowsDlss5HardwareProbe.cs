using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace SynCore.App.Services;

// Read-only DXGI/NVML inventory and per-process Windows GPU Engine counters.
// NVML is loaded only from Windows' driver installation, never downloaded.
internal sealed class WindowsDlss5HardwareProbe:IDlss5HardwareProbe
{
    private readonly SemaphoreSlim gate=new(1,1);private IReadOnlyList<Dlss5Gpu>? inventory;private DateTimeOffset inventoryAt;
    public async Task<Dlss5HardwareObservation> ReadAsync(int? pid,DateTimeOffset? started,CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if(inventory is null||DateTimeOffset.UtcNow-inventoryAt>TimeSpan.FromMinutes(1))
            {inventory=await Task.Run(ReadInventory,ct).ConfigureAwait(false);inventoryAt=DateTimeOffset.UtcNow;}
            if(pid is null||started is null)return new(inventory);
            using var process=Open(pid.Value,started.Value);if(process is null)return new(inventory);
            var executable=ProcessPath(process);var luid=await ReadRenderingLuidAsync(pid.Value,ct).ConfigureAwait(false);
            process.Refresh();return new(inventory,luid,executable,!process.HasExited);
        }
        catch(Exception ex)when(ex is Win32Exception or COMException or DllNotFoundException or EntryPointNotFoundException or InvalidOperationException or IOException)
        {return new(inventory??[]);}
        finally{gate.Release();}
    }
    private static Process? Open(int pid,DateTimeOffset started)
    {
        try{var p=Process.GetProcessById(pid);if(!p.HasExited&&Math.Abs((p.StartTime.ToUniversalTime()-started.UtcDateTime).TotalSeconds)<1)return p;p.Dispose();}catch(ArgumentException){}return null;
    }
    private static string ProcessPath(Process process)
    {
        var handle=OpenProcess(0x1000,false,process.Id);if(handle==0)throw new Win32Exception();
        try{var buffer=new StringBuilder(32768);uint size=(uint)buffer.Capacity;if(!QueryFullProcessImageName(handle,0,buffer,ref size))throw new Win32Exception();return buffer.ToString();}finally{CloseHandle(handle);}
    }
    private static IReadOnlyList<Dlss5Gpu> ReadInventory()
    {
        var result=new List<Dlss5Gpu>();var iid=new Guid("770aae78-f26f-4dba-a829-253c83d1b387");if(CreateDXGIFactory1(ref iid,out var factory)<0)return result;
        try
        {
            var enumerate=Vtable<EnumAdapter>(factory,12);
            for(uint index=0;index<32;index++)
            {
                if(enumerate(factory,index,out var adapter)<0)break;
                try
                {
                    var buffer=Marshal.AllocHGlobal(312);
                    try
                    {
                        if(Vtable<Desc>(adapter,10)(adapter,buffer)<0)continue;
                        uint Value(int offset)=>unchecked((uint)Marshal.ReadInt32(buffer,offset));
                        if((Value(304)&2)!=0)continue; // Software adapter.
                        result.Add(new($"luid_0x{Value(300):X8}_0x{Value(296):X8}",Value(256),Value(260),Value(264),Marshal.PtrToStringUni(buffer,128)!.TrimEnd('\0'),null,null));
                    }finally{Marshal.FreeHGlobal(buffer);}
                }finally{Marshal.Release(adapter);}
            }
        }finally{Marshal.Release(factory);}
        AddNvidiaDetails(result);return result;
    }
    private static void AddNvidiaDetails(List<Dlss5Gpu> adapters)
    {
        nint library=0;bool initialized=false;
        try
        {
            if(!NativeLibrary.TryLoad(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"nvml.dll"),out library))return;
            T Export<T>(string name)where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library,name));
            if(Export<NvmlInit>("nvmlInit_v2")()!=0)return;initialized=true;
            var driver=new StringBuilder(96);var version=Export<NvmlString>("nvmlSystemGetDriverVersion")(driver,96)==0?driver.ToString():null;
            if(Export<NvmlCount>("nvmlDeviceGetCount_v2")(out var count)!=0)return;
            var devices=new List<(uint Device,uint Subsystem,uint? Architecture)>();var buffer=Marshal.AllocHGlobal(68);
            try
            {
                for(uint i=0;i<count;i++)
                {
                    if(Export<NvmlDevice>("nvmlDeviceGetHandleByIndex_v2")(i,out var device)!=0||Export<NvmlPci>("nvmlDeviceGetPciInfo_v3")(device,buffer)!=0)continue;
                    var id=unchecked((uint)Marshal.ReadInt32(buffer,28));uint? architecture=Export<NvmlArchitecture>("nvmlDeviceGetArchitecture")(device,out var arch)==0?arch:null;
                    if((id&0xffff)==0x10de)devices.Add((id>>16,unchecked((uint)Marshal.ReadInt32(buffer,32)),architecture));
                }
            }finally{Marshal.FreeHGlobal(buffer);}
            for(int i=0;i<adapters.Count;i++)
            {
                var gpu=adapters[i];if(gpu.Vendor!=0x10de)continue;var matches=devices.Where(d=>d.Device==gpu.Device&&d.Subsystem==gpu.Subsystem).ToArray();
                // Do not misassociate identical boards. Their renderer LUID remains known, architecture unconfirmed.
                if(matches.Length==1&&adapters.Count(a=>a.Vendor==gpu.Vendor&&a.Device==gpu.Device&&a.Subsystem==gpu.Subsystem)==1)
                    adapters[i]=gpu with{Architecture=matches[0].Architecture,Driver=version};
            }
        }
        catch(Exception ex)when(ex is EntryPointNotFoundException or DllNotFoundException or BadImageFormatException){}
        finally{if(library!=0){if(initialized&&NativeLibrary.TryGetExport(library,"nvmlShutdown",out var shutdown))Marshal.GetDelegateForFunctionPointer<NvmlInit>(shutdown)();NativeLibrary.Free(library);}}
    }
    private static async Task<string?> ReadRenderingLuidAsync(int pid,CancellationToken ct)
    {
        if(PdhOpenQuery(null,0,out var query)!=0)return null;
        try
        {
            if(PdhAddEnglishCounter(query,@"\GPU Engine(*)\Utilization Percentage",0,out var counter)!=0||PdhCollectQueryData(query)!=0)return null;
            await Task.Delay(300,ct).ConfigureAwait(false);if(PdhCollectQueryData(query)!=0)return null;
            uint size=0,count=0;PdhGetFormattedCounterArray(counter,0x200,ref size,ref count,0);if(size==0)return null;var buffer=Marshal.AllocHGlobal(checked((int)size));
            try
            {
                if(PdhGetFormattedCounterArray(counter,0x200,ref size,ref count,buffer)!=0)return null;
                var samples=new List<(int,string,string,double)>();var stride=Marshal.SizeOf<CounterItem>();
                for(int i=0;i<count;i++)
                {
                    var item=Marshal.PtrToStructure<CounterItem>(buffer+i*stride);if(item.Value.Status>1)continue;
                    var match=Regex.Match(Marshal.PtrToStringUni(item.Name)??"",@"^pid_(\d+)_(luid_0x[0-9a-f]+_0x[0-9a-f]+)_phys_\d+_eng_\d+_engtype_(.+)$",RegexOptions.IgnoreCase);
                    if(match.Success&&int.TryParse(match.Groups[1].Value,out var process))samples.Add((process,match.Groups[2].Value,match.Groups[3].Value,item.Value.Number));
                }
                return Dlss5Capabilities.RenderingLuid(samples,pid);
            }finally{Marshal.FreeHGlobal(buffer);}
        }finally{PdhCloseQuery(query);}
    }
    private static T Vtable<T>(nint instance,int slot)where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance),slot*IntPtr.Size));
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int EnumAdapter(nint factory,uint index,out nint adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int Desc(nint adapter,nint description);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int NvmlInit();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int NvmlCount(out uint count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int NvmlDevice(uint index,out nint device);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int NvmlPci(nint device,nint info);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int NvmlArchitecture(nint device,out uint architecture);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl,CharSet=CharSet.Ansi)]private delegate int NvmlString(StringBuilder value,uint length);
    [StructLayout(LayoutKind.Explicit,Size=16)]private struct CounterValue{[FieldOffset(0)]public uint Status;[FieldOffset(8)]public double Number;}
    [StructLayout(LayoutKind.Sequential)]private struct CounterItem{public nint Name;public CounterValue Value;}
    [DllImport("dxgi.dll")]private static extern int CreateDXGIFactory1(ref Guid iid,out nint factory);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern nint OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern bool QueryFullProcessImageName(nint process,uint flags,StringBuilder name,ref uint size);
    [DllImport("kernel32.dll")]private static extern bool CloseHandle(nint handle);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode)]private static extern uint PdhOpenQuery(string? source,nint userData,out nint query);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode)]private static extern uint PdhAddEnglishCounter(nint query,string path,nint data,out nint counter);
    [DllImport("pdh.dll")]private static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode)]private static extern uint PdhGetFormattedCounterArray(nint counter,uint format,ref uint size,ref uint count,nint items);
    [DllImport("pdh.dll")]private static extern uint PdhCloseQuery(nint query);
}
