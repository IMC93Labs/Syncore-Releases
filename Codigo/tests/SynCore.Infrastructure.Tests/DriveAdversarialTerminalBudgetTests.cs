using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DriveAdversarialTerminalBudgetTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-terminal-budget-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact]
    public Task LateTransientFailureCannotReopenAnAuthorizationFailure()=>AssertTerminalSurvivesAsync(1);

    [Fact]
    public Task ConcurrentLateTransientFailuresCannotReopenAnAuthorizationFailure()=>AssertTerminalSurvivesAsync(12);

    private async Task AssertTerminalSurvivesAsync(int failures)
    {
        var clock=new RepairTestClock();var retries=new CloudRepairRetryJournal(root,clock);
        var terminal=await retries.FailedAsync("work","revision",new UnauthorizedAccessException("authorization revoked"));
        var writes=Enumerable.Range(0,failures).Select(index=>retries.FailedAsync("work","revision",new TimeoutException("late transient "+index))).ToArray();
        foreach(var entry in await Task.WhenAll(writes)){Assert.True(entry.RequiresAttention);Assert.False(entry.Retryable);}
        clock.Advance(TimeSpan.FromDays(30));var restarted=new CloudRepairRetryJournal(root,clock);
        var durable=(await restarted.ReadAsync("work"))!;Assert.Equal(terminal.Attempts+failures,durable.Attempts);
        Assert.True(durable.RequiresAttention);Assert.False(durable.Retryable);
        Assert.False(await restarted.CanAttemptAsync("work","revision"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewRevisionOrExplicitResetAllowsAClassifiedTransientRetry(bool reset)
    {
        var clock=new RepairTestClock();var retries=new CloudRepairRetryJournal(root,clock);
        await retries.FailedAsync("work","revision",new UnauthorizedAccessException("authorization revoked"));
        if(reset)await retries.ResetAsync("work");
        var revision=reset?"revision":"new-authorized-revision";
        var transient=await retries.FailedAsync("work",revision,new TimeoutException("temporary outage"));
        Assert.Equal(1,transient.Attempts);Assert.False(transient.RequiresAttention);Assert.True(transient.Retryable);
        var restarted=new CloudRepairRetryJournal(root,clock);Assert.Equal(transient,await restarted.ReadAsync("work"));
        Assert.False(await restarted.CanAttemptAsync("work",revision));clock.Advance(TimeSpan.FromMinutes(3));
        Assert.True(await restarted.CanAttemptAsync("work",revision));
    }
}
