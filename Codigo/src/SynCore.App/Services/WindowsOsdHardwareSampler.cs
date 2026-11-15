using System.Runtime.InteropServices;

namespace SynCore.App.Services;

internal sealed record OsdGpuMetrics(double? UsagePercent,double? TemperatureCelsius,ulong? DedicatedUsageBytes,string? AdapterId);
internal interface IOsdHardwareSampler:IDisposable
{
    double? ReadCpuUsagePercent();
    ulong? ReadRamUsageBytes();
    double? ReadCpuTemperatureCelsius();
    OsdGpuMetrics ReadGpu();
    void Reset();
    void Stop(){}
}

internal sealed class WindowsOsdHardwareSampler:IOsdHardwareSampler
{
    private ulong? previousIdle,previousKernel,previousUser;private readonly PdhGpuSampler gpu=new();private readonly OsdTemperatureSensors temperatures=new();
    public double? ReadCpuUsagePercent()
    {
        if(!GetSystemTimes(out var idleValue,out var kernelValue,out var userValue))return null;var idle=ToUInt64(idleValue);var kernel=ToUInt64(kernelValue);var user=ToUInt64(userValue);var priorIdle=previousIdle;var priorKernel=previousKernel;var priorUser=previousUser;previousIdle=idle;previousKernel=kernel;previousUser=user;if(priorIdle is not ulong oldIdle||priorKernel is not ulong oldKernel||priorUser is not ulong oldUser||kernel<=oldKernel||user<oldUser)return null;var total=(kernel-oldKernel)+(user-oldUser);if(total==0)return null;return Math.Clamp((1d-(idle-oldIdle)/(double)total)*100d,0d,100d);
    }
    public ulong? ReadRamUsageBytes(){var status=new MemoryStatusEx{Length=(uint)Marshal.SizeOf<MemoryStatusEx>()};return GlobalMemoryStatusEx(ref status)&&status.TotalPhysical>=status.AvailablePhysical?status.TotalPhysical-status.AvailablePhysical:null;}
    public double? ReadCpuTemperatureCelsius()=>temperatures.Cpu();
    public OsdGpuMetrics ReadGpu(){var result=gpu.Read();return result with{TemperatureCelsius=temperatures.Gpu(result.AdapterId)};}
    public void Reset(){previousIdle=previousKernel=previousUser=null;gpu.ResetSelection();}
    public void Stop()=>temperatures.StopCpu();
    public void Dispose(){gpu.Dispose();temperatures.Dispose();}
    private static ulong ToUInt64(FileTime value)=>((ulong)value.HighDateTime<<32)|value.LowDateTime;
    [StructLayout(LayoutKind.Sequential)]private struct FileTime{public uint LowDateTime,HighDateTime;}
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Auto)]private struct MemoryStatusEx{public uint Length,MemoryLoad;public ulong TotalPhysical,AvailablePhysical,TotalPageFile,AvailablePageFile,TotalVirtual,AvailableVirtual,AvailableExtendedVirtual;}
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool GetSystemTimes(out FileTime idle,out FileTime kernel,out FileTime user);
    [DllImport("kernel32.dll",CharSet=CharSet.Auto,SetLastError=true)]private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);
}

internal sealed class PdhGpuSampler:IDisposable
{
    private const uint PdhFmtDouble=0x200,PdhFmtLarge=0x400;private IntPtr query,usageCounter,memoryCounter;private bool initialized,hasBaseline;private readonly StableGpuSelector selector=new();
    public OsdGpuMetrics Read()
    {
        if(!EnsureInitialized()||PdhCollectQueryData(query)!=0)return new(null,null,null,selector.Selected);var usage=ReadValues(usageCounter,PdhFmtDouble);var memory=ReadValues(memoryCounter,PdhFmtLarge);if(!hasBaseline){hasBaseline=true;return new(null,null,null,selector.Selected);}
        var usageByAdapter=usage.Select(value=>(Id:AdapterId(value.Name),value.DoubleValue)).Where(value=>value.Id is not null&&double.IsFinite(value.DoubleValue)&&value.DoubleValue>=0).GroupBy(value=>value.Id!,StringComparer.OrdinalIgnoreCase).ToDictionary(group=>group.Key,group=>Math.Clamp(group.Max(value=>value.DoubleValue),0,100),StringComparer.OrdinalIgnoreCase);
        var selected=selector.Choose(usageByAdapter);if(selected is null)return new(null,null,null,null);var dedicatedValues=memory.Where(value=>string.Equals(AdapterId(value.Name),selected,StringComparison.OrdinalIgnoreCase)&&value.LargeValue>=0).Select(value=>(ulong)value.LargeValue).ToArray();return new(usageByAdapter.GetValueOrDefault(selected),null,dedicatedValues.Length==0?null:dedicatedValues.Max(),selected);
    }
    public void ResetSelection(){selector.Reset();hasBaseline=false;}
    private bool EnsureInitialized()
    {
        if(initialized)return query!=IntPtr.Zero;initialized=true;if(PdhOpenQuery(null,IntPtr.Zero,out query)!=0)return false;if(PdhAddEnglishCounter(query,@"\GPU Engine(*)\Utilization Percentage",IntPtr.Zero,out usageCounter)!=0||PdhAddEnglishCounter(query,@"\GPU Adapter Memory(*)\Dedicated Usage",IntPtr.Zero,out memoryCounter)!=0){Dispose();return false;}return true;
    }
    private static IReadOnlyList<PdhValue> ReadValues(IntPtr counter,uint format)
    {
        uint size=0,count=0;var first=PdhGetFormattedCounterArray(counter,format,ref size,ref count,IntPtr.Zero);if(first!=unchecked((uint)0x800007D2)||size==0||count==0)return [];var buffer=Marshal.AllocHGlobal((int)size);try{if(PdhGetFormattedCounterArray(counter,format,ref size,ref count,buffer)!=0)return [];var itemSize=Marshal.SizeOf<PdhFormattedCounterValueItem>();var result=new List<PdhValue>((int)count);for(var index=0;index<count;index++){var item=Marshal.PtrToStructure<PdhFormattedCounterValueItem>(buffer+index*itemSize);if(item.Value.Status==0)result.Add(new(Marshal.PtrToStringUni(item.Name)??string.Empty,item.Value.DoubleValue,item.Value.LargeValue));}return result;}finally{Marshal.FreeHGlobal(buffer);}
    }
    internal static string? AdapterId(string instance){var start=instance.IndexOf("luid_",StringComparison.OrdinalIgnoreCase);if(start<0)return null;var end=instance.IndexOf("_phys_",start,StringComparison.OrdinalIgnoreCase);return end>start?instance[start..end]:instance[start..];}
    public void Dispose(){if(query!=IntPtr.Zero){PdhCloseQuery(query);query=usageCounter=memoryCounter=IntPtr.Zero;}initialized=false;hasBaseline=false;}
    private sealed record PdhValue(string Name,double DoubleValue,long LargeValue);
    [StructLayout(LayoutKind.Sequential)]private struct PdhFormattedCounterValueItem{public IntPtr Name;public PdhFormattedCounterValue Value;}
    [StructLayout(LayoutKind.Explicit)]private struct PdhFormattedCounterValue{[FieldOffset(0)]public uint Status;[FieldOffset(8)]public double DoubleValue;[FieldOffset(8)]public long LargeValue;}
    [DllImport("pdh.dll",CharSet=CharSet.Unicode)]private static extern uint PdhOpenQuery(string? source,IntPtr userData,out IntPtr query);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode)]private static extern uint PdhAddEnglishCounter(IntPtr query,string path,IntPtr userData,out IntPtr counter);
    [DllImport("pdh.dll")]private static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll",CharSet=CharSet.Unicode)]private static extern uint PdhGetFormattedCounterArray(IntPtr counter,uint format,ref uint bufferSize,ref uint itemCount,IntPtr items);
    [DllImport("pdh.dll")]private static extern uint PdhCloseQuery(IntPtr query);
}

internal sealed class StableGpuSelector
{
    private string? candidate;private int candidateWins;public string? Selected{get;private set;}
    public string? Choose(IReadOnlyDictionary<string,double> values)
    {
        if(values.Count==0)return Selected;var strongest=values.MaxBy(value=>value.Value);if(Selected is null){Selected=strongest.Key;return Selected;}var current=values.GetValueOrDefault(Selected);if(strongest.Key.Equals(Selected,StringComparison.OrdinalIgnoreCase)||strongest.Value<current+15){candidate=null;candidateWins=0;return Selected;}if(!strongest.Key.Equals(candidate,StringComparison.OrdinalIgnoreCase)){candidate=strongest.Key;candidateWins=1;}else candidateWins++;if(candidateWins>=3){Selected=candidate;candidate=null;candidateWins=0;}return Selected;
    }
    public void Reset(){Selected=candidate=null;candidateWins=0;}
}
