using System.Diagnostics;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;
using Xunit.Abstractions;

namespace SynCore.Infrastructure.Tests;

public sealed class SynCoreOsdO2ATests(ITestOutputHelper output)
{
    [Fact] public async Task RealProviderStartStopIsIdempotentAndTimestampsAreMonotonic()
    {
        using var provider=new RealOsdTelemetryProvider(new FakeSampler(),TimeSpan.FromMilliseconds(10),TimeSpan.FromMilliseconds(10),TimeSpan.FromMilliseconds(20));var values=new List<OsdTelemetrySnapshot>();provider.SnapshotChanged+=(_,value)=>values.Add(value);await provider.StartAsync();await provider.StartAsync();await WaitUntilAsync(()=>values.Count>=3);await provider.StopAsync();await provider.StopAsync();Assert.Equal(1,provider.WorkerStarts);Assert.Equal(1,provider.MaxConcurrentWorkers);Assert.True(values.Zip(values.Skip(1),(left,right)=>right.Timestamp>left.Timestamp).All(value=>value));
    }

    [Fact] public async Task CpuRamAndVramKeepRangesAndByteUnitsWhileFpsStaysUnavailable()
    {
        const ulong ram=12UL*1024*1024*1024,vram=3UL*1024*1024*1024;using var provider=new RealOsdTelemetryProvider(new FakeSampler(cpu:37.5,ram:ram,gpu:new(68,null,vram,"gpu-a")),TimeSpan.FromMilliseconds(10),TimeSpan.FromMilliseconds(10),TimeSpan.FromMilliseconds(20));await provider.StartAsync();await WaitUntilAsync(()=>provider.CurrentSnapshot is not null);var value=provider.CurrentSnapshot!;Assert.InRange(value.CpuUsagePercent!.Value,0,100);Assert.Equal(ram,value.RamUsageBytes);Assert.InRange(value.GpuUsagePercent!.Value,0,100);Assert.Equal(vram,value.GpuVramUsageBytes);Assert.Null(value.FramesPerSecond);Assert.Null(value.FrameTimeMilliseconds);await provider.StopAsync();
    }

    [Fact] public async Task WindowsCpuDeltaAndPhysicalRamAreAvailableWithoutLocalizedCounters()
    {
        using var sampler=new WindowsOsdHardwareSampler();Assert.Null(sampler.ReadCpuUsagePercent());var ram=sampler.ReadRamUsageBytes();Assert.True(ram>0);await Task.Delay(100);var cpu=sampler.ReadCpuUsagePercent();Assert.NotNull(cpu);Assert.InRange(cpu!.Value,0,100);
    }

    [Fact] public async Task IndividualSensorFailuresBecomeNullWithoutStoppingOtherMetrics()
    {
        using var provider=new RealOsdTelemetryProvider(new FakeSampler(cpu:25,ram:8UL*1024*1024*1024,throwCpuTemperature:true,throwGpu:true),TimeSpan.FromMilliseconds(10),TimeSpan.FromMilliseconds(10),TimeSpan.FromMilliseconds(10));await provider.StartAsync();await WaitUntilAsync(()=>provider.CurrentSnapshot is not null);var value=provider.CurrentSnapshot!;Assert.Equal(25,value.CpuUsagePercent);Assert.NotNull(value.RamUsageBytes);Assert.Null(value.CpuTemperatureCelsius);Assert.Null(value.GpuUsagePercent);Assert.Null(value.GpuTemperatureCelsius);Assert.Null(value.GpuVramUsageBytes);await provider.StopAsync();Assert.True(provider.SampleCount>0);
    }

    [Fact] public void MultiGpuSelectionUsesFifteenPointHysteresisAndThreeWins()
    {
        var selector=new StableGpuSelector();Assert.Equal("igpu",selector.Choose(new Dictionary<string,double>{{"igpu",40},{"dgpu",35}}));Assert.Equal("igpu",selector.Choose(new Dictionary<string,double>{{"igpu",40},{"dgpu",50}}));Assert.Equal("igpu",selector.Choose(new Dictionary<string,double>{{"igpu",30},{"dgpu",70}}));Assert.Equal("igpu",selector.Choose(new Dictionary<string,double>{{"igpu",31},{"dgpu",72}}));Assert.Equal("dgpu",selector.Choose(new Dictionary<string,double>{{"igpu",32},{"dgpu",71}}));selector.Reset();Assert.Null(selector.Selected);
    }

    [Fact] public async Task IdleSuspendResumeAndTwentyCyclesNeverDuplicatePolling()
    {
        var sampler=new FakeSampler();using var provider=new RealOsdTelemetryProvider(sampler,TimeSpan.FromMilliseconds(5),TimeSpan.FromMilliseconds(5),TimeSpan.FromMilliseconds(10));await Task.Delay(20);Assert.Equal(0,sampler.CpuReads);for(var index=0;index<20;index++){await provider.StartAsync();await WaitUntilAsync(()=>provider.CurrentSnapshot is not null);await provider.StopAsync();var reads=sampler.CpuReads;await Task.Delay(8);Assert.Equal(reads,sampler.CpuReads);}Assert.Equal(20,provider.WorkerStarts);Assert.Equal(1,provider.MaxConcurrentWorkers);
    }

    [Fact] public async Task TwentyLifecycleSuspendResumeCyclesStopPollingAndDisposeCleanly()
    {
        var launcher=new FakeLauncher();var sampler=new FakeSampler();var provider=new RealOsdTelemetryProvider(sampler,TimeSpan.FromMilliseconds(5),TimeSpan.FromMilliseconds(5),TimeSpan.FromMilliseconds(10));var overlay=new FakeOverlay();var ownership=new ConsoleOverlayOwnershipCoordinator();ownership.EnterConsole();var host=new OsdLifecycleHost(launcher,provider,overlay,ownership,true);host.Start();launcher.Active=Session();await host.ApplySessionAsync(launcher.Active);for(var index=0;index<20;index++){await host.SuspendAsync();var reads=sampler.CpuReads;await Task.Delay(8);Assert.Equal(reads,sampler.CpuReads);await host.ResumeAsync();await WaitUntilAsync(()=>provider.CurrentSnapshot is not null);}host.Dispose();Assert.Equal(21,provider.WorkerStarts);Assert.Equal(1,provider.MaxConcurrentWorkers);Assert.True(sampler.Disposed);Assert.True(overlay.Disposed);
    }

    [Fact] public async Task SyntheticProviderAndPartialOverlayPresentationRemainSupported()
    {
        using var synthetic=new SyntheticOsdTelemetryProvider(TimeSpan.FromMilliseconds(5));await synthetic.StartAsync();await WaitUntilAsync(()=>synthetic.CurrentSnapshot is not null);Assert.NotNull(synthetic.CurrentSnapshot!.FramesPerSecond);await synthetic.StopAsync();var viewModel=new OsdOverlayViewModel{Snapshot=new OsdTelemetrySnapshot(DateTimeOffset.UtcNow,CpuUsagePercent:22,RamUsageBytes:4UL*1024*1024*1024)};Assert.Equal("—  ·  22%",viewModel.GpuCpu);Assert.StartsWith("4",viewModel.Memory);Assert.EndsWith("GB  ·  —",viewModel.Memory);
    }

    [Fact] public async Task HardwareHarnessRunsForThirtySecondsWithOneWorker()
    {
        using var provider=new RealOsdTelemetryProvider();var samples=new List<OsdTelemetrySnapshot>();provider.SnapshotChanged+=(_,value)=>samples.Add(value);var process=Process.GetCurrentProcess();var cpuStart=process.TotalProcessorTime;var allocatedStart=GC.GetTotalAllocatedBytes();var watch=Stopwatch.StartNew();await provider.StartAsync();await Task.Delay(TimeSpan.FromSeconds(30));await provider.StopAsync();watch.Stop();process.Refresh();var ownCpu=(process.TotalProcessorTime-cpuStart).TotalMilliseconds/(watch.Elapsed.TotalMilliseconds*Environment.ProcessorCount)*100;var allocated=GC.GetTotalAllocatedBytes()-allocatedStart;var last=samples.LastOrDefault();output.WriteLine($"samples={samples.Count}; rate={samples.Count/watch.Elapsed.TotalSeconds:0.00}/s; ownCpu={ownCpu:0.00}%; allocated={allocated}; cpu={last?.CpuUsagePercent?.ToString("0.0")??"unavailable"}; ramBytes={last?.RamUsageBytes?.ToString()??"unavailable"}; gpu={last?.GpuUsagePercent?.ToString("0.0")??"unavailable"}; cpuTemp={last?.CpuTemperatureCelsius?.ToString("0.0")??"unavailable"}; gpuTemp={last?.GpuTemperatureCelsius?.ToString("0.0")??"unavailable"}; vramBytes={last?.GpuVramUsageBytes?.ToString()??"unavailable"}");/* ~8 samples/s expected; the lower bound leaves room for a loaded machine while still rejecting a stalled or runaway sampler */Assert.InRange(samples.Count,150,280);Assert.Equal(1,provider.MaxConcurrentWorkers);Assert.True(ownCpu<10);Assert.NotNull(last?.RamUsageBytes);
    }

    private static async Task WaitUntilAsync(Func<bool> condition){var deadline=DateTime.UtcNow.AddSeconds(2);while(!condition()&&DateTime.UtcNow<deadline)await Task.Delay(5);Assert.True(condition());}
    private static GameSession Session()=>new(){Id=Guid.NewGuid(),GameId=Guid.NewGuid(),DeviceId=Guid.NewGuid(),StartUtc=DateTimeOffset.UtcNow,Status=GameSessionStatus.Running};
    private sealed class FakeSampler(double? cpu=35,ulong? ram=8UL*1024*1024*1024,OsdGpuMetrics? gpu=null,bool throwCpuTemperature=false,bool throwGpu=false):IOsdHardwareSampler
    {
        public int CpuReads;public bool Disposed;public double? ReadCpuUsagePercent(){CpuReads++;return cpu;}public ulong? ReadRamUsageBytes()=>ram;public double? ReadCpuTemperatureCelsius()=>throwCpuTemperature?throw new InvalidOperationException():null;public OsdGpuMetrics ReadGpu()=>throwGpu?throw new InvalidOperationException():gpu??new(null,null,null,null);public void Reset(){}public void Dispose()=>Disposed=true;
    }
    private sealed class FakeOverlay:IOsdOverlay{public bool IsVisible{get;private set;}public bool Disposed;public void Show(OsdTelemetrySnapshot snapshot)=>IsVisible=true;public void Update(OsdTelemetrySnapshot snapshot){}public void Hide()=>IsVisible=false;public void Dispose(){Disposed=true;IsVisible=false;}}
    private sealed class FakeLauncher:IGameLauncherService
    {
        private EventHandler<GameSession>? changed;public GameSession? Active;public event EventHandler<GameSession>? SessionChanged{add=>changed+=value;remove=>changed-=value;}public GameSession? ActiveSession=>Active;public Task<GameLaunchPreparation> PrepareAsync(Game game,GameInstallation installation,CancellationToken ct=default)=>throw new NotSupportedException();public Task ConfirmAsync(GameInstallation installation,GameLaunchPreparation preparation,CancellationToken ct=default)=>throw new NotSupportedException();public Task CancelAsync(Game game,CancellationToken ct=default)=>throw new NotSupportedException();public Task<GameLaunchResult> LaunchAsync(Game game,GameInstallation installation,CancellationToken ct=default)=>throw new NotSupportedException();public Task<IReadOnlyList<GameSession>> RecoverAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameSession>>([]);public Task PrepareForShutdownAsync(CancellationToken ct=default)=>Task.CompletedTask;
    }
}
