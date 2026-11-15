using System.IO;
using System.Runtime.InteropServices;
namespace SynCore.App.Services;
internal sealed class OsdTemperatureSensors:IDisposable
{
    private readonly CpuTemperatureBrokerSource cpuBroker=new();
    private nint library;private bool initialized;private string? cpuNamespace;private DateTimeOffset nextCpuProbe;
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int Init();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int Count(out uint count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int Device(uint index,out nint device);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int Pci(nint device,nint info);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate int Temperature(nint device,uint sensor,out uint value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int EnumAdapter(nint factory,uint index,out nint adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate int Desc(nint adapter,nint description);
    [DllImport("dxgi.dll")]private static extern int CreateDXGIFactory1(ref Guid iid,out nint factory);
    private T Function<T>(string name) where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library,name));
    internal double? Gpu(string? adapterId)
    {
        if(adapterId is null)return null;
        try
        {
            if(!initialized){initialized=true;var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"nvml.dll");if(!NativeLibrary.TryLoad(path,out library))return null;if(Function<Init>("nvmlInit_v2")()!=0){NativeLibrary.Free(library);library=0;return null;}}
            if(library==0)return null;var identity=AdapterIdentity(adapterId);if(identity is null||identity.Value.Vendor!=0x10de)return null;
            if(Function<Count>("nvmlDeviceGetCount_v2")(out var count)!=0)return null;var matches=new List<nint>();var buffer=Marshal.AllocHGlobal(68);
            try{for(uint index=0;index<count;index++)if(Function<Device>("nvmlDeviceGetHandleByIndex_v2")(index,out var device)==0&&Function<Pci>("nvmlDeviceGetPciInfo_v3")(device,buffer)==0){var id=unchecked((uint)Marshal.ReadInt32(buffer,28));var sub=unchecked((uint)Marshal.ReadInt32(buffer,32));if((id&0xffff)==identity.Value.Vendor&&(id>>16)==identity.Value.Device&&sub==identity.Value.Subsystem)matches.Add(device);}}finally{Marshal.FreeHGlobal(buffer);}
            // Identical boards cannot be distinguished by these IDs; do not guess.
            return matches.Count==1&&Function<Temperature>("nvmlDeviceGetTemperature")(matches[0],0,out var value)==0&&value<=150?value:null;
        }catch(Exception ex)when(ex is EntryPointNotFoundException or DllNotFoundException or BadImageFormatException or COMException){return null;}
    }
    private static (uint Vendor,uint Device,uint Subsystem)? AdapterIdentity(string id)
    {
        var iid=new Guid("770aae78-f26f-4dba-a829-253c83d1b387");if(CreateDXGIFactory1(ref iid,out var factory)<0)return null;
        try{var enumerate=Marshal.GetDelegateForFunctionPointer<EnumAdapter>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(factory),12*IntPtr.Size));for(uint i=0;i<32;i++){if(enumerate(factory,i,out var adapter)<0)break;try{var get=Marshal.GetDelegateForFunctionPointer<Desc>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(adapter),10*IntPtr.Size));var data=Marshal.AllocHGlobal(312);try{if(get(adapter,data)<0)continue;var low=unchecked((uint)Marshal.ReadInt32(data,296));var high=unchecked((uint)Marshal.ReadInt32(data,300));if(string.Equals(id,$"luid_0x{high:X8}_0x{low:X8}",StringComparison.OrdinalIgnoreCase))return(unchecked((uint)Marshal.ReadInt32(data,256)),unchecked((uint)Marshal.ReadInt32(data,260)),unchecked((uint)Marshal.ReadInt32(data,264)));}finally{Marshal.FreeHGlobal(data);}}finally{Marshal.Release(adapter);}}return null;}finally{Marshal.Release(factory);}
    }
    internal double? Cpu()=>ReadCpuWmi()??cpuBroker.Read();
    internal void StopCpu()=>cpuBroker.Stop();
    private double? ReadCpuWmi()
    {
        if(cpuNamespace is null&&DateTimeOffset.UtcNow<nextCpuProbe)return null;
        object? locator=null,service=null,sensors=null;
        try
        {
            var type=Type.GetTypeFromProgID("WbemScripting.SWbemLocator");if(type is null)return null;locator=Activator.CreateInstance(type);
            foreach(var space in cpuNamespace is null?new[]{@"root\LibreHardwareMonitor",@"root\OpenHardwareMonitor"}:new[]{cpuNamespace})
            {
                try{service=((dynamic)locator!).ConnectServer(".",space);sensors=((dynamic)service).ExecQuery("SELECT Value, Identifier, Parent, Name FROM Sensor WHERE SensorType = 'Temperature'");var values=new List<double>();for(int index=0;index<(int)((dynamic)sensors).Count;index++){var sensor=((dynamic)sensors).ItemIndex(index);try{string parent=(string)((dynamic)sensor).Parent;string name=(string)((dynamic)sensor).Name;if(!(parent.StartsWith("/intelcpu/",StringComparison.OrdinalIgnoreCase)||parent.StartsWith("/amdcpu/",StringComparison.OrdinalIgnoreCase))||!(name.Contains("Package",StringComparison.OrdinalIgnoreCase)||name.Contains("Tctl",StringComparison.OrdinalIgnoreCase)||name.Contains("Tdie",StringComparison.OrdinalIgnoreCase)))continue;object? raw=((dynamic)sensor).Value;if(raw is null)continue;double value=Convert.ToDouble(raw);if(double.IsFinite(value)&&value is >=0 and <=150)values.Add(value);}finally{if(Marshal.IsComObject(sensor))Marshal.ReleaseComObject(sensor);}}cpuNamespace=space;return values.Count==0?null:values.Max();}catch(COMException){cpuNamespace=null;}finally{if(sensors is not null&&Marshal.IsComObject(sensors))Marshal.ReleaseComObject(sensors);sensors=null;if(service is not null&&Marshal.IsComObject(service))Marshal.ReleaseComObject(service);service=null;}
            }
            nextCpuProbe=DateTimeOffset.UtcNow.AddMinutes(1);return null;
        }catch(Exception ex)when(ex is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException){return null;}
        finally{if(locator is not null&&Marshal.IsComObject(locator))Marshal.ReleaseComObject(locator);}
    }
    public void Dispose(){cpuBroker.Dispose();if(library!=0){try{Function<Init>("nvmlShutdown")();}catch(EntryPointNotFoundException){}NativeLibrary.Free(library);library=0;}}
}
