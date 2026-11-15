using SynCore.Core;

namespace SynCore.App.Services;

internal sealed class RealOsdTelemetryProvider:IOsdTelemetryProvider
{
    private readonly SemaphoreSlim lifecycle=new(1,1);private readonly object sync=new();private readonly IOsdHardwareSampler hardware;private readonly IOsdFrameTelemetrySource frames;private readonly TimeSpan loopInterval,cpuMemoryInterval,hardwareInterval,temperatureInterval;private CancellationTokenSource? cancellation;private Task? worker;private OsdTelemetrySnapshot? current;private bool disposed;private DateTimeOffset lastTimestamp=DateTimeOffset.MinValue;private int activeWorkers;private Guid? currentGame,currentSession;
    internal RealOsdTelemetryProvider():this(new WindowsOsdHardwareSampler(),DefaultFrames(),TimeSpan.FromMilliseconds(125),TimeSpan.FromMilliseconds(500),TimeSpan.FromSeconds(1),TimeSpan.FromSeconds(2)){}
    private static IOsdFrameTelemetrySource DefaultFrames()
    {
        IOsdFrameTelemetrySource source=new PresentMonFrameTelemetrySource();
#if SYNCORE_NR_DIAGNOSTIC
        var args=Environment.GetCommandLineArgs();var index=Array.IndexOf(args,"--native-visual-state");
        if(index>=0&&index+1<args.Length)source=new DiagnosticFrameSource(source,args[index+1]);
#endif
        return source;
    }
    internal RealOsdTelemetryProvider(IOsdHardwareSampler hardware,TimeSpan fastInterval,TimeSpan hardwareInterval,TimeSpan temperatureInterval):this(hardware,DefaultFrames(),fastInterval,fastInterval,hardwareInterval,temperatureInterval){}
    internal RealOsdTelemetryProvider(IOsdHardwareSampler hardware,IOsdFrameTelemetrySource frames,TimeSpan fastInterval,TimeSpan hardwareInterval,TimeSpan temperatureInterval):this(hardware,frames,fastInterval,fastInterval,hardwareInterval,temperatureInterval){}
    internal RealOsdTelemetryProvider(IOsdHardwareSampler hardware,IOsdFrameTelemetrySource frames,TimeSpan loopInterval,TimeSpan cpuMemoryInterval,TimeSpan hardwareInterval,TimeSpan temperatureInterval){this.hardware=hardware;this.frames=frames;this.loopInterval=loopInterval;this.cpuMemoryInterval=cpuMemoryInterval;this.hardwareInterval=hardwareInterval;this.temperatureInterval=temperatureInterval;}
    public OsdTelemetrySnapshot? CurrentSnapshot{get{lock(sync)return current;}}
    public event EventHandler<OsdTelemetrySnapshot>? SnapshotChanged;
    internal int WorkerStarts{get;private set;}internal int SampleCount{get;private set;}internal int MaxConcurrentWorkers{get;private set;}
    public async Task StartAsync(Guid? gameId=null,Guid? sessionId=null,int? primaryProcessId=null,int? launchedProcessId=null,CancellationToken ct=default)
    {
        await lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            lock(sync){ObjectDisposedException.ThrowIf(disposed,this);if(currentGame!=gameId||currentSession!=sessionId)current=null;}
            var started=System.Diagnostics.Stopwatch.StartNew();RuntimeLifecycleDiagnostics.Candidate("FramesStart begin");
            try{await Task.Run(()=>frames.StartAsync(new[]{primaryProcessId,launchedProcessId}.Where(value=>value.HasValue).Select(value=>value!.Value).Distinct().ToArray(),ct),ct).ConfigureAwait(false);}catch when(!ct.IsCancellationRequested){}
            finally{RuntimeLifecycleDiagnostics.Candidate($"FramesStart end elapsedMs={started.ElapsedMilliseconds}");}
            lock(sync){ObjectDisposedException.ThrowIf(disposed,this);currentGame=gameId;currentSession=sessionId;if(worker is {IsCompleted:false})return;hardware.Reset();cancellation=new();WorkerStarts++;var token=cancellation.Token;worker=Task.Run(()=>RunAsync(token));}
        }
        finally{lifecycle.Release();}
    }
    public async Task StopAsync(CancellationToken ct=default)
    {
        await lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Task? pending;lock(sync){if(cancellation is null)return;cancellation.Cancel();pending=worker;}
            if(pending is not null)try{await pending.WaitAsync(ct).ConfigureAwait(false);}catch(OperationCanceledException) when(!ct.IsCancellationRequested){}
            try{await frames.StopAsync(ct).ConfigureAwait(false);}catch when(!ct.IsCancellationRequested){}
            lock(sync){cancellation?.Dispose();cancellation=null;worker=null;current=null;}
        }
        finally{lifecycle.Release();}
    }
    private async Task RunAsync(CancellationToken ct)
    {
        var workers=Interlocked.Increment(ref activeWorkers);MaxConcurrentWorkers=Math.Max(MaxConcurrentWorkers,workers);double? cpu=null,cpuTemperature=null,gpuUsage=null,gpuTemperature=null;ulong? ram=null,vram=null;var lastCpuMemory=DateTimeOffset.MinValue;var lastHardware=DateTimeOffset.MinValue;var lastTemperature=DateTimeOffset.MinValue;
        try
        {
            while(true)
            {
                ct.ThrowIfCancellationRequested();var now=NextTimestamp();if(now-lastCpuMemory>=cpuMemoryInterval){cpu=Try(hardware.ReadCpuUsagePercent);ram=Try(hardware.ReadRamUsageBytes);lastCpuMemory=now;}if(now-lastHardware>=hardwareInterval){var gpu=Try(hardware.ReadGpu);if(gpu is not null){gpuUsage=gpu.UsagePercent;gpuTemperature=gpu.TemperatureCelsius;vram=gpu.DedicatedUsageBytes;}else{gpuUsage=gpuTemperature=null;vram=null;}lastHardware=now;}if(now-lastTemperature>=temperatureInterval){cpuTemperature=Try(hardware.ReadCpuTemperatureCelsius);lastTemperature=now;}
                OsdTelemetrySnapshot snapshot;lock(sync){var frame=Try(()=>frames.Read(now));snapshot=new OsdTelemetrySnapshot(now,frame?.FramesPerSecond,frame?.FrameTimeMilliseconds,cpu,cpuTemperature,gpuUsage,gpuTemperature,vram,ram,currentGame,currentSession);current=snapshot;SampleCount++;}SnapshotChanged?.Invoke(this,snapshot);await Task.Delay(loopInterval,ct).ConfigureAwait(false);
            }
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){}
        finally{hardware.Stop();Interlocked.Decrement(ref activeWorkers);}
    }
    private DateTimeOffset NextTimestamp(){lock(sync){var value=DateTimeOffset.UtcNow;if(value<=lastTimestamp)value=lastTimestamp.AddTicks(1);lastTimestamp=value;return value;}}
    private static T? Try<T>(Func<T?> read) where T:struct{try{return read();}catch{return null;}}
    private static T? Try<T>(Func<T> read) where T:class{try{return read();}catch{return null;}}
    public void Dispose(){lock(sync){if(disposed)return;disposed=true;cancellation?.Cancel();}try{worker?.GetAwaiter().GetResult();}catch(OperationCanceledException){}try{frames.StopAsync().GetAwaiter().GetResult();}catch{}lock(sync){cancellation?.Dispose();cancellation=null;worker=null;current=null;}frames.Dispose();hardware.Dispose();}
}
