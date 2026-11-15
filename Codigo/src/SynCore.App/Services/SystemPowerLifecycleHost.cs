namespace SynCore.App.Services;

public sealed class SystemPowerLifecycleHost(ISystemPowerEventSource source,SystemPowerLifecycleCoordinator coordinator):IDisposable
{
    private readonly object sync=new();private readonly CancellationTokenSource shutdown=new();private Task queue=Task.CompletedTask;private bool started,disposed;

    public void Start()
    {
        lock(sync){if(disposed)throw new ObjectDisposedException(nameof(SystemPowerLifecycleHost));if(started)return;source.PowerChanged+=OnPowerChanged;source.Start();started=true;}
    }

    internal Task WhenIdleAsync(){lock(sync)return queue;}

    public void Dispose()
    {
        lock(sync){if(disposed)return;disposed=true;shutdown.Cancel();if(started)source.PowerChanged-=OnPowerChanged;source.Dispose();}
    }

    private void OnPowerChanged(object? sender,SystemPowerEvent powerEvent)
    {
        lock(sync)
        {
            if(disposed)return;
            RuntimeLifecycleDiagnostics.Write("PowerLifecycle",$"{powerEvent} received");
            queue=queue.ContinueWith(_=>ProcessAsync(powerEvent,shutdown.Token),CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default).Unwrap();
        }
    }

    private async Task ProcessAsync(SystemPowerEvent powerEvent,CancellationToken ct)
    {
        try
        {
            RuntimeLifecycleDiagnostics.Write("PowerLifecycle",$"{powerEvent} transition started");
            var result=powerEvent==SystemPowerEvent.Suspend?await coordinator.SuspendAsync(ct).ConfigureAwait(false):await coordinator.ResumeAsync(ct).ConfigureAwait(false);
            RuntimeLifecycleDiagnostics.Write("PowerLifecycle",result.Rejected?$"{powerEvent} duplicate ignored":result.Completed?$"{powerEvent} transition completed":$"{powerEvent} transition failed: {result.Error?.GetType().Name}: {result.Error?.Message}");
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){RuntimeLifecycleDiagnostics.Write("PowerLifecycle",$"{powerEvent} cancelled during shutdown");}
        catch(Exception ex){RuntimeLifecycleDiagnostics.Write("PowerLifecycle",$"{powerEvent} transition failed: {ex.GetType().Name}: {ex.Message}");}
    }
}
