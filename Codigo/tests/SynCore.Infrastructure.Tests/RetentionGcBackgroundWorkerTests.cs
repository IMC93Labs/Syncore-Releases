using System.Threading.Channels;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class RetentionGcBackgroundWorkerTests
{
    [Fact] public async Task First_run_waits_ten_minutes_and_next_run_waits_a_day()
    {
        using var stop=new CancellationTokenSource();var waits=Channel.CreateUnbounded<(TimeSpan Span,TaskCompletionSource Tick)>();var runs=0;
        Task Delay(TimeSpan span,CancellationToken token){var tick=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);Assert.True(waits.Writer.TryWrite((span,tick)));return tick.Task.WaitAsync(token);}
        var worker=new RetentionGcBackgroundWorker(_=>{runs++;return Task.CompletedTask;},delay:Delay);
        var task=worker.RunAsync(stop.Token);var first=await waits.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));Assert.Equal(0,runs);Assert.Equal(RetentionGcBackgroundWorker.InitialDelay,first.Span);
        first.Tick.SetResult();var second=await waits.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));Assert.Equal(1,runs);Assert.Equal(RetentionGcBackgroundWorker.Interval,second.Span);
        second.Tick.SetResult();var third=await waits.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));Assert.Equal(2,runs);Assert.Equal(RetentionGcBackgroundWorker.Interval,third.Span);stop.Cancel();await task;
    }
    [Fact] public async Task MaintenanceCanRunImmediatelyWithoutBlockingOtherWorkAndCancelsInFlight()
    {
        using var stop=new CancellationTokenSource();var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var cancelled=false;
        var worker=new RetentionGcBackgroundWorker(async token=>{entered.SetResult();try{await Task.Delay(Timeout.InfiniteTimeSpan,token);}finally{cancelled=true;}},initialDelay:TimeSpan.Zero,interval:TimeSpan.FromSeconds(30));
        var maintenance=worker.RunAsync(stop.Token);await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Foreground queue work can run while maintenance is waiting on Drive.
        var queueRan=false;await Task.Run(()=>queueRan=true);Assert.True(queueRan);Assert.False(maintenance.IsCompleted);
        stop.Cancel();await maintenance.WaitAsync(TimeSpan.FromSeconds(5));Assert.True(cancelled);
    }
    [Fact] public async Task Slow_or_failed_gc_never_overlaps_and_shutdown_cancels_wait()
    {
        using var stop=new CancellationTokenSource();var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var intervalReached=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var runs=0;var errors=0;var waits=0;
        Task Delay(TimeSpan span,CancellationToken token){if(Interlocked.Increment(ref waits)==1)return Task.CompletedTask;intervalReached.TrySetResult();return Task.Delay(Timeout.InfiniteTimeSpan,token);}
        var worker=new RetentionGcBackgroundWorker(async _=>{runs++;entered.SetResult();await release.Task;throw new IOException("offline");},_=>errors++,Delay);
        var task=worker.RunAsync(stop.Token);await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));Assert.Equal(1,runs);Assert.Equal(1,waits);release.SetResult();await intervalReached.Task.WaitAsync(TimeSpan.FromSeconds(10));Assert.Equal(1,errors);Assert.Equal(1,runs);stop.Cancel();await task;
    }
}
