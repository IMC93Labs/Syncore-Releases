using System.Buffers.Binary;
using System.Diagnostics;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;
using Xunit.Abstractions;

namespace SynCore.Infrastructure.Tests;

public sealed class SynCoreOsdO2BTests(ITestOutputHelper output)
{
    [Fact] public async Task ValidV2HeaderUsesDynamicOffsetEntrySizePidAndRtssMeasurements()
    {
        var memory=Fixture(entrySize:356,arrayOffset:96,arraySize:3,entry:(900,1,16667));using var source=new RtssSharedMemoryFrameTelemetrySource(memory);await source.StartAsync([900]);var value=source.Read(DateTimeOffset.UtcNow);Assert.True(value.SharedMemoryAvailable);Assert.Equal(0x00020015u,value.RtssVersion);Assert.Equal(900,value.ProcessId);Assert.Equal(60,value.FramesPerSecond);Assert.Equal(16.667,value.FrameTimeMilliseconds!.Value,3);
    }

    [Fact] public async Task InvalidSignatureVersionMissingAndCorruptMappingsDegradeToNull()
    {
        foreach(var memory in new IRtssSharedMemoryAccess[]{Fixture(signature:0),Fixture(version:0x00030000),new MissingMemory(),new CorruptMemory()}){using var source=new RtssSharedMemoryFrameTelemetrySource(memory);await source.StartAsync([900]);var value=source.Read(DateTimeOffset.UtcNow);Assert.Null(value.FramesPerSecond);Assert.Null(value.FrameTimeMilliseconds);}
    }

    [Fact] public async Task ForeignPidIsIgnoredAndKnownHandoffChildIsAcceptedDeterministically()
    {
        var memory=Fixture(entries:[(444,0,8000),(901,1,10000)]);using var source=new RtssSharedMemoryFrameTelemetrySource(memory);await source.StartAsync([900,901]);var child=source.Read(DateTimeOffset.UtcNow);Assert.Equal(901,child.ProcessId);Assert.Equal(60,child.FramesPerSecond);await source.StopAsync();await source.StartAsync([444,901]);var primary=source.Read(DateTimeOffset.UtcNow);Assert.Equal(444,primary.ProcessId);
    }

    [Fact] public async Task StaleOrInvalidMeasurementsNeverBecomeZeroOrNonFinite()
    {
        var stale=Fixture(ageMilliseconds:3000);using var source=new RtssSharedMemoryFrameTelemetrySource(stale,TimeSpan.FromMilliseconds(2500));await source.StartAsync([900]);var value=source.Read(DateTimeOffset.UtcNow);Assert.Null(value.FramesPerSecond);Assert.Null(value.FrameTimeMilliseconds);
    }

    [Fact] public async Task SourceStartStopIsIdempotentAndTwentyCyclesDisposeCleanly()
    {
        var memory=Fixture();var source=new RtssSharedMemoryFrameTelemetrySource(memory);await source.StartAsync([900]);await source.StartAsync([900]);Assert.Equal(1,source.Starts);await source.StopAsync();for(var index=0;index<20;index++){await source.StartAsync([900]);_ = source.Read(DateTimeOffset.UtcNow);await source.StopAsync();}Assert.Equal(21,source.Starts);Assert.Equal(20,source.Reads);source.Dispose();Assert.Null(source.Read(DateTimeOffset.UtcNow).FramesPerSecond);
    }

    [Fact] public async Task HardwareTelemetryContinuesWhenRtssReadFails()
    {
        using var provider=new RealOsdTelemetryProvider(new Hardware(),new ThrowingFrames(),TimeSpan.FromMilliseconds(5),TimeSpan.FromMilliseconds(5),TimeSpan.FromMilliseconds(10));await provider.StartAsync(primaryProcessId:900);await WaitUntilAsync(()=>provider.CurrentSnapshot is not null);var value=provider.CurrentSnapshot!;Assert.Equal(30,value.CpuUsagePercent);Assert.NotNull(value.RamUsageBytes);Assert.Null(value.FramesPerSecond);Assert.Null(value.FrameTimeMilliseconds);await provider.StopAsync();
    }

    [Fact] public void ModePolicyGuaranteesOwnAndRtssMutualExclusion()
    {
        var policy=new OsdModePolicy();var disabled=policy.Decide(OsdMode.Disabled,true,true);Assert.False(disabled.ShowOwnOverlay||disabled.ShowRtssOverlay);var own=policy.Decide(OsdMode.Own,true,true);Assert.True(own.ShowOwnOverlay);Assert.False(own.ShowRtssOverlay);var rtss=policy.Decide(OsdMode.Rtss,true,true);Assert.False(rtss.ShowOwnOverlay);Assert.True(rtss.ShowRtssOverlay);var autoOwn=policy.Decide(OsdMode.Auto,true,true);Assert.True(autoOwn.ShowOwnOverlay);Assert.False(autoOwn.ShowRtssOverlay);var autoRtss=policy.Decide(OsdMode.Auto,false,true);Assert.False(autoRtss.ShowOwnOverlay);Assert.True(autoRtss.ShowRtssOverlay);var hardware=policy.Decide(OsdMode.Auto,false,false);Assert.True(hardware.ShowOwnOverlay&&hardware.HardwareOnly);foreach(var mode in Enum.GetValues<OsdMode>()){var decision=policy.Decide(mode,true,true);Assert.False(decision.ShowOwnOverlay&&decision.ShowRtssOverlay);}
    }

    [Fact] public async Task TwentySuspendResumeCyclesDoNotDuplicateFrameSource()
    {
        var launcher=new Launcher();var frames=new CountingFrames();var provider=new RealOsdTelemetryProvider(new Hardware(),frames,TimeSpan.FromMilliseconds(5),TimeSpan.FromMilliseconds(5),TimeSpan.FromMilliseconds(10));var overlay=new Overlay();var ownership=new ConsoleOverlayOwnershipCoordinator();ownership.EnterConsole();var host=new OsdLifecycleHost(launcher,provider,overlay,ownership,true);host.Start();launcher.Active=Session();await host.ApplySessionAsync(launcher.Active);for(var index=0;index<20;index++){await host.SuspendAsync();var reads=frames.Reads;await Task.Delay(8);Assert.Equal(reads,frames.Reads);await host.ResumeAsync();await WaitUntilAsync(()=>provider.CurrentSnapshot is not null);}host.Dispose();Assert.Equal(21,frames.Starts);Assert.Equal(21,frames.Stops);Assert.True(frames.Disposed);
    }

    [Fact] public async Task RealRtssHarnessReadsForThirtySecondsWithoutWritingSharedMemory()
    {
        using var source=new RtssSharedMemoryFrameTelemetrySource();await source.StartAsync([Environment.ProcessId]);var process=Process.GetCurrentProcess();var cpuStart=process.TotalProcessorTime;var allocationStart=GC.GetTotalAllocatedBytes();var watch=Stopwatch.StartNew();OsdFrameTelemetrySample? last=null;var observed=0;while(watch.Elapsed<TimeSpan.FromSeconds(30)){last=source.Read(DateTimeOffset.UtcNow);if(last.FramesPerSecond.HasValue)observed++;await Task.Delay(125);}await source.StopAsync();watch.Stop();process.Refresh();var cpu=(process.TotalProcessorTime-cpuStart).TotalMilliseconds/(watch.Elapsed.TotalMilliseconds*Environment.ProcessorCount)*100;var allocations=GC.GetTotalAllocatedBytes()-allocationStart;output.WriteLine($"available={last?.SharedMemoryAvailable}; version=0x{last?.RtssVersion:X8}; pid={last?.ProcessId?.ToString()??"not-observed"}; frameSamples={observed}; reads={source.Reads}; fps={last?.FramesPerSecond?.ToString("0.00")??"not-observed"}; frametimeMs={last?.FrameTimeMilliseconds?.ToString("0.000")??"not-observed"}; cpu={cpu:0.00}%; allocations={allocations}");Assert.InRange(source.Reads,200,260);Assert.True(cpu<5);
    }

    private static FixtureMemory Fixture(uint signature=RtssSharedMemoryFrameTelemetrySource.Signature,uint version=0x00020015,uint entrySize=320,uint arrayOffset=64,uint arraySize=2,(int Pid,uint Index,uint FrameTimeUs)? entry=null,(int Pid,uint Index,uint FrameTimeUs)[]? entries=null,uint ageMilliseconds=50)
    {
        var bytes=new byte[arrayOffset+entrySize*arraySize];Write(bytes,0,signature);Write(bytes,4,version);Write(bytes,8,entrySize);Write(bytes,12,arrayOffset);Write(bytes,16,arraySize);foreach(var value in entries??(entry.HasValue?[entry.Value]:[(900,0,16667)])){var offset=(int)(arrayOffset+entrySize*value.Index);var time1=unchecked((uint)Environment.TickCount-ageMilliseconds);Write(bytes,offset,(uint)value.Pid);Write(bytes,offset+268,time1-1000);Write(bytes,offset+272,time1);Write(bytes,offset+276,60);Write(bytes,offset+280,value.FrameTimeUs);}return new(bytes);
    }
    private static void Write(byte[] bytes,int offset,uint value)=>BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset,4),value);
    private static async Task WaitUntilAsync(Func<bool> condition){var deadline=DateTime.UtcNow.AddSeconds(2);while(!condition()&&DateTime.UtcNow<deadline)await Task.Delay(5);Assert.True(condition());}
    private static GameSession Session()=>new(){Id=Guid.NewGuid(),GameId=Guid.NewGuid(),DeviceId=Guid.NewGuid(),StartUtc=DateTimeOffset.UtcNow,Status=GameSessionStatus.Running,TrackedProcessId=900,LaunchedProcessId=899};
    private sealed class FixtureMemory(byte[] bytes):IRtssSharedMemoryAccess{public IRtssSharedMemoryAccessor TryOpenReadOnly()=>new Accessor(bytes);private sealed class Accessor(byte[] bytes):IRtssSharedMemoryAccessor{public long Capacity=>bytes.Length;public uint ReadUInt32(long offset)=>BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan((int)offset,4));public void Dispose(){}}}
    private sealed class MissingMemory:IRtssSharedMemoryAccess{public IRtssSharedMemoryAccessor? TryOpenReadOnly()=>null;}
    private sealed class CorruptMemory:IRtssSharedMemoryAccess{public IRtssSharedMemoryAccessor TryOpenReadOnly()=>new Corrupt();private sealed class Corrupt:IRtssSharedMemoryAccessor{public long Capacity=>1024;public uint ReadUInt32(long offset)=>throw new IOException("corrupt");public void Dispose(){}}}
    private sealed class Hardware:IOsdHardwareSampler{public double? ReadCpuUsagePercent()=>30;public ulong? ReadRamUsageBytes()=>8UL*1024*1024*1024;public double? ReadCpuTemperatureCelsius()=>null;public OsdGpuMetrics ReadGpu()=>new(40,null,2UL*1024*1024*1024,"gpu");public void Reset(){}public void Dispose(){}}
    private sealed class ThrowingFrames:IOsdFrameTelemetrySource{public Task StartAsync(IReadOnlyList<int> processIds,CancellationToken ct=default)=>Task.CompletedTask;public Task StopAsync(CancellationToken ct=default)=>Task.CompletedTask;public OsdFrameTelemetrySample Read(DateTimeOffset timestamp)=>throw new IOException();public void Dispose(){}}
    private sealed class CountingFrames:IOsdFrameTelemetrySource{public int Starts,Stops,Reads;public bool Disposed;private bool active;public Task StartAsync(IReadOnlyList<int> processIds,CancellationToken ct=default){if(!active){active=true;Starts++;}return Task.CompletedTask;}public Task StopAsync(CancellationToken ct=default){if(active){active=false;Stops++;}return Task.CompletedTask;}public OsdFrameTelemetrySample Read(DateTimeOffset timestamp){Reads++;return new(timestamp,60,16.667,900,0x00020015,true);}public void Dispose()=>Disposed=true;}
    private sealed class Overlay:IOsdOverlay{public bool IsVisible{get;private set;}public void Show(OsdTelemetrySnapshot snapshot)=>IsVisible=true;public void Update(OsdTelemetrySnapshot snapshot){}public void Hide()=>IsVisible=false;public void Dispose(){}}
    private sealed class Launcher:IGameLauncherService{private EventHandler<GameSession>? changed;public GameSession? Active;public event EventHandler<GameSession>? SessionChanged{add=>changed+=value;remove=>changed-=value;}public GameSession? ActiveSession=>Active;public Task<GameLaunchPreparation> PrepareAsync(Game game,GameInstallation installation,CancellationToken ct=default)=>throw new NotSupportedException();public Task ConfirmAsync(GameInstallation installation,GameLaunchPreparation preparation,CancellationToken ct=default)=>throw new NotSupportedException();public Task CancelAsync(Game game,CancellationToken ct=default)=>throw new NotSupportedException();public Task<GameLaunchResult> LaunchAsync(Game game,GameInstallation installation,CancellationToken ct=default)=>throw new NotSupportedException();public Task<IReadOnlyList<GameSession>> RecoverAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameSession>>([]);public Task PrepareForShutdownAsync(CancellationToken ct=default)=>Task.CompletedTask;}
}
