using System.IO;
using System.IO.MemoryMappedFiles;

namespace SynCore.App.Services;

internal sealed record OsdFrameTelemetrySample(DateTimeOffset Timestamp,double? FramesPerSecond,double? FrameTimeMilliseconds,int? ProcessId,uint? RtssVersion,bool SharedMemoryAvailable);
internal interface IOsdFrameTelemetrySource:IDisposable
{
    Task StartAsync(IReadOnlyList<int> processIds,CancellationToken ct=default);
    Task StopAsync(CancellationToken ct=default);
    OsdFrameTelemetrySample Read(DateTimeOffset timestamp);
}
internal interface IRtssSharedMemoryAccessor:IDisposable{long Capacity{get;}uint ReadUInt32(long offset);}
internal interface IRtssSharedMemoryAccess{IRtssSharedMemoryAccessor? TryOpenReadOnly();}

internal sealed class RtssSharedMemoryFrameTelemetrySource(IRtssSharedMemoryAccess? memory=null,TimeSpan? staleTimeout=null):IOsdFrameTelemetrySource
{
    internal const uint Signature=0x52545353;private const uint MinimumVersion=0x00020000;private const long HeaderSize=20,MinimumEntrySize=284,MaximumMappingSize=512L*1024*1024;private readonly IRtssSharedMemoryAccess memory=memory??new WindowsRtssSharedMemoryAccess();private readonly TimeSpan timeout=staleTimeout??TimeSpan.FromMilliseconds(2500);private readonly object sync=new();private int[] processIds=[];private bool started,disposed;
    internal int Starts{get;private set;}internal int Reads{get;private set;}
    public Task StartAsync(IReadOnlyList<int> processIds,CancellationToken ct=default){ct.ThrowIfCancellationRequested();lock(sync){ObjectDisposedException.ThrowIf(disposed,this);var normalized=processIds.Where(value=>value>0).Distinct().ToArray();if(started&&this.processIds.SequenceEqual(normalized))return Task.CompletedTask;this.processIds=normalized;started=true;Starts++;}return Task.CompletedTask;}
    public Task StopAsync(CancellationToken ct=default){ct.ThrowIfCancellationRequested();lock(sync){started=false;processIds=[];}return Task.CompletedTask;}
    public OsdFrameTelemetrySample Read(DateTimeOffset timestamp)
    {
        int[] targets;lock(sync){if(!started||disposed||processIds.Length==0)return Unavailable(timestamp);targets=processIds;Reads++;}try{using var view=memory.TryOpenReadOnly();if(view is null||view.Capacity<HeaderSize)return Unavailable(timestamp);var signature=view.ReadUInt32(0);var version=view.ReadUInt32(4);var entrySize=view.ReadUInt32(8);var arrayOffset=view.ReadUInt32(12);var arraySize=view.ReadUInt32(16);if(signature!=Signature||(version&0xFFFF0000)!=MinimumVersion||entrySize<MinimumEntrySize||arraySize==0||arraySize>4096)return new(timestamp,null,null,null,version,true);var required=(long)arrayOffset+(long)entrySize*arraySize;if(arrayOffset<HeaderSize||required>view.Capacity||required>MaximumMappingSize)return new(timestamp,null,null,null,version,true);
            foreach(var target in targets){for(uint index=0;index<arraySize;index++){var offset=(long)arrayOffset+(long)index*entrySize;if(view.ReadUInt32(offset)!=target)continue;var time0=view.ReadUInt32(offset+268);var time1=view.ReadUInt32(offset+272);var frames=view.ReadUInt32(offset+276);var frameTimeUs=view.ReadUInt32(offset+280);var age=unchecked((uint)Environment.TickCount-time1);if(time1==0||age>timeout.TotalMilliseconds)return new(timestamp,null,null,target,version,true);var duration=unchecked(time1-time0);double? fps=duration>0&&frames>0?frames*1000d/duration:null;double? frameTime=frameTimeUs>0?frameTimeUs/1000d:null;if(fps is not (>0 and <=2000)||!double.IsFinite(fps.Value))fps=null;if(frameTime is not (>0 and <=1000)||!double.IsFinite(frameTime.Value))frameTime=null;return new(timestamp,fps,frameTime,target,version,true);}}
            return new(timestamp,null,null,null,version,true);
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentOutOfRangeException or ObjectDisposedException){return Unavailable(timestamp);}
    }
    private static OsdFrameTelemetrySample Unavailable(DateTimeOffset timestamp)=>new(timestamp,null,null,null,null,false);
    public void Dispose(){lock(sync){disposed=true;started=false;processIds=[];}}
}

internal sealed class WindowsRtssSharedMemoryAccess:IRtssSharedMemoryAccess
{
    public IRtssSharedMemoryAccessor? TryOpenReadOnly(){try{return new Accessor(MemoryMappedFile.OpenExisting("RTSSSharedMemoryV2",MemoryMappedFileRights.Read));}catch(Exception ex) when(ex is FileNotFoundException or UnauthorizedAccessException or IOException or PlatformNotSupportedException){return null;}}
    private sealed class Accessor:IRtssSharedMemoryAccessor
    {
        private readonly MemoryMappedFile mapping;private readonly MemoryMappedViewAccessor view;public Accessor(MemoryMappedFile mapping){this.mapping=mapping;view=mapping.CreateViewAccessor(0,0,MemoryMappedFileAccess.Read);}public long Capacity=>view.Capacity;public uint ReadUInt32(long offset)=>view.ReadUInt32(offset);public void Dispose(){view.Dispose();mapping.Dispose();}
    }
}

internal sealed record OsdModeDecision(bool ShowOwnOverlay,bool ShowRtssOverlay,bool HardwareOnly);
internal sealed class OsdModePolicy
{
    public OsdModeDecision Decide(OsdMode mode,bool frameSourceAvailable,bool rtssFallbackAvailable)=>mode switch{OsdMode.Disabled=>new(false,false,false),OsdMode.Own=>new(true,false,!frameSourceAvailable),OsdMode.Rtss=>new(false,rtssFallbackAvailable,false),OsdMode.Auto when frameSourceAvailable=>new(true,false,false),OsdMode.Auto when rtssFallbackAvailable=>new(false,true,false),_=>new(true,false,true)};
}
