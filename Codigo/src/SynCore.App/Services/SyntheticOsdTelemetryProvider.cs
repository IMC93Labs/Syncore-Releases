using SynCore.Core;

namespace SynCore.App.Services;

internal sealed class SyntheticOsdTelemetryProvider(TimeSpan? acquisitionInterval=null):IOsdTelemetryProvider
{
    private readonly object sync=new();private readonly TimeSpan interval=acquisitionInterval??TimeSpan.FromMilliseconds(500);private CancellationTokenSource? cancellation;private Task? worker;private OsdTelemetrySnapshot? current;private bool disposed;
    public OsdTelemetrySnapshot? CurrentSnapshot{get{lock(sync)return current;}}
    public event EventHandler<OsdTelemetrySnapshot>? SnapshotChanged;

    public Task StartAsync(Guid? gameId=null,Guid? sessionId=null,int? primaryProcessId=null,int? launchedProcessId=null,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();lock(sync){ObjectDisposedException.ThrowIf(disposed,this);if(worker is {IsCompleted:false})return Task.CompletedTask;cancellation=new();worker=RunAsync(gameId,sessionId,cancellation.Token);}return Task.CompletedTask;
    }
    public async Task StopAsync(CancellationToken ct=default)
    {
        Task? pending;lock(sync){if(cancellation is null)return;cancellation.Cancel();pending=worker;}
        if(pending is not null)try{await pending.WaitAsync(ct).ConfigureAwait(false);}catch(OperationCanceledException) when(!ct.IsCancellationRequested){}
        lock(sync){cancellation?.Dispose();cancellation=null;worker=null;current=null;}
    }
    private async Task RunAsync(Guid? gameId,Guid? sessionId,CancellationToken ct)
    {
        var sample=0;try{while(true){ct.ThrowIfCancellationRequested();var wave=Math.Sin(sample++/4d);var snapshot=new OsdTelemetrySnapshot(DateTimeOffset.UtcNow,60+wave*2,16.7-wave*.4,24+wave*3,null,42+wave*5,null,(ulong)((3072+wave*64)*1024*1024),(ulong)((8192+wave*96)*1024*1024),gameId,sessionId);lock(sync)current=snapshot;SnapshotChanged?.Invoke(this,snapshot);await Task.Delay(interval,ct).ConfigureAwait(false);}}catch(OperationCanceledException) when(ct.IsCancellationRequested){}
    }
    public void Dispose(){lock(sync){if(disposed)return;disposed=true;cancellation?.Cancel();}try{worker?.GetAwaiter().GetResult();}catch(OperationCanceledException){}lock(sync){cancellation?.Dispose();cancellation=null;worker=null;current=null;}}
}
