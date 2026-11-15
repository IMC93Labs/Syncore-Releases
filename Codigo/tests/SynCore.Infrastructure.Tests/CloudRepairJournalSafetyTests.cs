using System.Text.Json;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

// Synthetic journals only; no production profiles, credentials or saves.
public sealed class CloudRepairJournalSafetyTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-repair-journal-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{}")]
    public async Task DamagedPrimaryRecoversExactBudgetFromDurableCopy(string damaged)
    {
        var clock=new RepairTestClock();var directory=Path.Combine(root,"retry");var retries=new CloudRepairRetryJournal(directory,clock);
        await retries.FailedAsync("work","revision",new HttpRequestException("offline"));
        var expected=await retries.FailedAsync("work","revision",new UnauthorizedAccessException("denied"));
        var file=Assert.Single(Directory.GetFiles(directory,"*.json"));await File.WriteAllTextAsync(file,damaged);
        var restarted=new CloudRepairRetryJournal(directory,clock);clock.Advance(TimeSpan.FromDays(30));
        Assert.Equal(expected,await restarted.ReadAsync("work"));Assert.False(await restarted.CanAttemptAsync("work","revision"));
        Assert.Equal(damaged,await File.ReadAllTextAsync(file));
        var next=await restarted.FailedAsync("work","revision",new UnauthorizedAccessException("denied"));
        Assert.Equal(expected.Attempts+1,next.Attempts);
        Assert.Equal(damaged,await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(directory,"*.corrupt-*"))));
    }

    [Fact]
    public async Task CompletedRecoveryCopyPreventsBudgetRegressionAfterInterruptedPrimaryPublication()
    {
        var clock=new RepairTestClock();var directory=Path.Combine(root,"interrupted");var retries=new CloudRepairRetryJournal(directory,clock);
        await retries.FailedAsync("work","revision",new HttpRequestException("offline"));
        var file=Assert.Single(Directory.GetFiles(directory,"*.json"));var earlier=await File.ReadAllTextAsync(file);
        var terminal=await retries.FailedAsync("work","revision",new UnauthorizedAccessException("denied"));
        await File.WriteAllTextAsync(file,earlier);clock.Advance(TimeSpan.FromDays(30));
        Assert.Equal(terminal,await new CloudRepairRetryJournal(directory,clock).ReadAsync("work"));
        Assert.False(await retries.CanAttemptAsync("work","revision"));
    }

    [Theory]
    [InlineData(1,1)]
    [InlineData(1,2)]
    [InlineData(6,1)]
    public async Task LegacyTerminalBudgetWinsOverNewerRetryableSequence(int attempts,int backupAttempts)
    {
        var directory=Path.Combine(root,"legacy-budget");var clock=new RepairTestClock();var retries=new CloudRepairRetryJournal(directory,clock);
        CloudRepairRetryJournal.Entry seed=null!;
        for(var index=0;index<backupAttempts;index++)seed=await retries.FailedAsync("work","revision",new HttpRequestException("offline"));
        var file=Assert.Single(Directory.GetFiles(directory,"*.json"));
        await File.WriteAllTextAsync(file,JsonSerializer.Serialize(new{seed.Revision,Attempts=attempts,seed.RetryAfter,RequiresAttention=true,Error="Legacy terminal budget"}));
        var restored=await new CloudRepairRetryJournal(directory,clock).ReadAsync("work");
        Assert.Equal(attempts,restored!.Attempts);Assert.True(restored.RequiresAttention);Assert.Null(restored.Retryable);
        Assert.False(await retries.CanRevalidateLegacyAsync("work","revision"));
        clock.Advance(TimeSpan.FromMinutes(121));Assert.False(await retries.CanAttemptAsync("work","revision"));
        Assert.Equal(attempts>=6,await retries.CanRevalidateLegacyAsync("work","revision"));
    }

    [Fact]
    public async Task LegacyPrimaryRevisionRemainsAuthoritativeOverAnUnrelatedRecoveryCopy()
    {
        var directory=Path.Combine(root,"legacy-revision");var clock=new RepairTestClock();var retries=new CloudRepairRetryJournal(directory,clock);
        var seed=await retries.FailedAsync("work","other-revision",new HttpRequestException("offline"));
        var file=Assert.Single(Directory.GetFiles(directory,"*.json"));
        await File.WriteAllTextAsync(file,JsonSerializer.Serialize(new{Revision="legacy-revision",Attempts=6,seed.RetryAfter,RequiresAttention=true,Error="Legacy terminal budget"}));
        clock.Advance(TimeSpan.FromMinutes(121));
        var restored=await retries.ReadAsync("work");Assert.Equal("legacy-revision",restored!.Revision);Assert.True(restored.RequiresAttention);
        Assert.False(await retries.CanAttemptAsync("work","legacy-revision"));Assert.True(await retries.CanRevalidateLegacyAsync("work","legacy-revision"));
    }

    [Fact]
    public async Task DamagedCopiesFailClosedForOnlyTheirKeyAndExplicitResetPreservesEvidence()
    {
        var directory=Path.Combine(root,"both");var retries=new CloudRepairRetryJournal(directory);
        await retries.FailedAsync("damaged","revision",new UnauthorizedAccessException("denied"));
        var file=Assert.Single(Directory.GetFiles(directory,"*.json"));
        await File.WriteAllTextAsync(file,"{primary");await File.WriteAllTextAsync(file+".previous","{backup");
        var entry=await new CloudRepairRetryJournal(directory).ReadAsync("damaged");Assert.True(entry!.RequiresAttention);Assert.True(entry.InvalidJournal);
        Assert.False(await retries.CanAttemptAsync("damaged","revision"));Assert.False(await retries.CanAttemptAsync("damaged","new-revision"));
        Assert.False(await retries.CanRevalidateLegacyAsync("damaged","revision"));Assert.True(await retries.CanAttemptAsync("other-game","revision"));
        await Assert.ThrowsAsync<InvalidDataException>(()=>retries.FailedAsync("damaged","revision",new IOException("offline")));
        await retries.ResetAsync("damaged");Assert.Null(await retries.ReadAsync("damaged"));
        var preserved=Directory.GetFiles(directory,"*.corrupt-*");Assert.Equal(2,preserved.Length);
        Assert.Equal(new[]{"{backup","{primary"},(await Task.WhenAll(preserved.Select(path=>File.ReadAllTextAsync(path)))).Order().ToArray());
    }

    [Fact]
    public async Task ResetRemovesHealthyRecoveryCopySoOldBudgetCannotReappear()
    {
        var retries=new CloudRepairRetryJournal(Path.Combine(root,"reset"));
        await retries.FailedAsync("work","revision",new UnauthorizedAccessException("denied"));await retries.ResetAsync("work");
        Assert.Null(await retries.ReadAsync("work"));Assert.True(await retries.CanAttemptAsync("work","revision"));
    }

    [Fact]
    public async Task ExclusivelyLockedCopiesIsolateTheirKeyAndRecoverBudgetWhenReleased()
    {
        var directory=Path.Combine(root,"locked");var retries=new CloudRepairRetryJournal(directory);
        var expected=await retries.FailedAsync("locked","revision",new UnauthorizedAccessException("denied"));
        var file=Assert.Single(Directory.GetFiles(directory,"*.json"));
        using(var primary=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.None))
        using(var backup=new FileStream(file+".previous",FileMode.Open,FileAccess.Read,FileShare.None))
        {
            Assert.True((await retries.ReadAsync("locked"))!.InvalidJournal);
            Assert.False(await retries.CanAttemptAsync("locked","revision"));
            Assert.True(await retries.CanAttemptAsync("healthy-game","revision"));
        }
        Assert.Equal(expected,await new CloudRepairRetryJournal(directory).ReadAsync("locked"));
        Assert.False(await retries.CanAttemptAsync("locked","revision"));
        Assert.Empty(Directory.GetFiles(directory,"*.corrupt-*"));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{}")]
    public async Task MalformedRepairIntentCannotStopOtherGamesOrLoseEvidence(string damaged)
    {
        var directory=Path.Combine(root,"repair");var backend=new RepairBackend();var service=new RecoverableCorruptionAutoRepairService(directory,backend);
        Directory.CreateDirectory(directory);var file=Path.Combine(directory,Guid.NewGuid().ToString("N")+".json");await File.WriteAllTextAsync(file,damaged);
        var identity=new AutoRepairIdentity(Guid.NewGuid(),Guid.NewGuid(),"revision",null);
        var request=new AutoRepairRequest(Guid.NewGuid(),AutoRepairTargetKind.History,identity,[new("source",identity,"hash",true)],true);
        await service.EnqueueAsync(request);
        var results=await service.ResumePendingAsync();
        Assert.Contains(results,result=>result.Repaired&&result.AuditCompleted);Assert.Contains(results,result=>result.RepairRequired&&!result.CanPlaySafely);
        Assert.Equal(1,backend.Repairs);Assert.Equal(damaged,await File.ReadAllTextAsync(file));
        await service.ResumePendingAsync();Assert.Equal(1,backend.Repairs);
    }

    [Fact]
    public async Task JournalWithMismatchingIdentityNeverExecutesItsRepair()
    {
        var directory=Path.Combine(root,"identity");Directory.CreateDirectory(directory);
        var backend=new RepairBackend();var service=new RecoverableCorruptionAutoRepairService(directory,backend);
        var identity=new AutoRepairIdentity(Guid.NewGuid(),Guid.NewGuid(),"revision",null);var id=Guid.NewGuid();
        var request=new AutoRepairRequest(id,AutoRepairTargetKind.Current,identity,[new("source",identity,"hash",true)]);
        var file=Path.Combine(directory,Guid.NewGuid().ToString("N")+".json");
        var bytes=JsonSerializer.Serialize(new AutoRepairJournal{RepairId=id,Request=request});await File.WriteAllTextAsync(file,bytes);
        Assert.True(Assert.Single(await service.ResumePendingAsync()).RepairRequired);Assert.Equal(0,backend.Repairs);Assert.Equal(bytes,await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task ConcurrentRecoveryAndEnqueueAcrossServiceInstancesRepairOnlyOnce()
    {
        var directory=Path.Combine(root,"concurrent");
        var backend=new RepairBackend{Entered=new(TaskCreationOptions.RunContinuationsAsynchronously),Release=new(TaskCreationOptions.RunContinuationsAsynchronously)};
        var firstService=new RecoverableCorruptionAutoRepairService(directory,backend);var secondService=new RecoverableCorruptionAutoRepairService(directory,backend);
        var identity=new AutoRepairIdentity(Guid.NewGuid(),Guid.NewGuid(),"revision",null);
        var request=new AutoRepairRequest(Guid.NewGuid(),AutoRepairTargetKind.History,identity,[new("source",identity,"hash",true)],true);
        await firstService.EnqueueAsync(request);
        var first=firstService.ResumePendingAsync();await backend.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var second=secondService.RepairAsync(request);var enqueue=secondService.EnqueueAsync(request);
        try{Assert.False(second.IsCompleted);Assert.False(enqueue.IsCompleted);Assert.Equal(1,backend.Repairs);}
        finally{backend.Release.TrySetResult(true);}
        Assert.True(Assert.Single(await first).Repaired);Assert.True((await second).AuditCompleted);await enqueue;
        Assert.Equal(1,backend.Repairs);
        var journal=JsonSerializer.Deserialize<AutoRepairJournal>(await File.ReadAllTextAsync(Path.Combine(directory,request.RepairId.ToString("N")+".json")));
        Assert.Equal(AutoRepairJournalStage.Completed,journal!.Stage);Assert.Empty(Directory.GetFiles(directory,"*.tmp"));
    }

    private sealed class RepairBackend:IRecoverableCorruptionRepairBackend
    {
        public int Repairs;private bool healthy;public TaskCompletionSource<bool>? Entered,Release;
        public Task<bool> IsTargetHealthyAsync(AutoRepairRequest request,CancellationToken ct=default)=>Task.FromResult(healthy);
        public async Task RepairFromSourceAsync(AutoRepairRequest request,AutoRepairSource source,CancellationToken ct=default){Repairs++;Entered?.TrySetResult(true);if(Release is not null)await Release.Task.WaitAsync(ct);healthy=true;}
        public Task<bool> ReauditAsync(AutoRepairRequest request,CancellationToken ct=default)=>Task.FromResult(true);
    }
}
