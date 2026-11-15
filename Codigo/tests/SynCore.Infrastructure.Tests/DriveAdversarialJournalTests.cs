using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

// Isolated synthetic saves, SQLite and a local immutable remote; no account or Drive requests.
public sealed class DriveAdversarialJournalTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-drive-adversarial-journal-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory]
    [InlineData("Revision",true)]
    [InlineData("RetryAfter",false)]
    public async Task ValidJsonPrimaryCorruptionCannotBypassTheVerifiedRetryBudget(string property,bool terminal)
    {
        var directory=Path.Combine(root,"retry");var clock=new RepairTestClock();var retries=new CloudRepairRetryJournal(directory,clock);
        var expected=await retries.FailedAsync("work","original-revision",terminal?new UnauthorizedAccessException("denied"):new TimeoutException("offline"));
        var file=Assert.Single(Directory.GetFiles(directory,"*.json"));
        await Corrupt(file,json=>json[property]=property=="Revision"?"corrupt-revision":clock.GetUtcNow().AddDays(-1).ToString("O"));
        var damaged=await File.ReadAllBytesAsync(file);var restarted=new CloudRepairRetryJournal(directory,clock);
        Assert.Equal(expected,await restarted.ReadAsync("work"));
        Assert.False(await restarted.CanAttemptAsync("work","original-revision"));
        Assert.Equal(damaged,await File.ReadAllBytesAsync(file));
        var next=await restarted.FailedAsync("work","original-revision",new TimeoutException("still offline"));
        Assert.Equal(expected.Attempts+1,next.Attempts);
        Assert.Equal(damaged,await File.ReadAllBytesAsync(Assert.Single(Directory.GetFiles(directory,"*.corrupt-*"))));
    }

    [Fact]
    public async Task TwoValidJsonDamagedRetryCopiesFailClosedWithoutResettingTheTerminalBudget()
    {
        var directory=Path.Combine(root,"both");var retries=new CloudRepairRetryJournal(directory);
        await retries.FailedAsync("work","revision",new UnauthorizedAccessException("denied"));
        var file=Assert.Single(Directory.GetFiles(directory,"*.json"));
        foreach(var path in new[]{file,file+".previous"})await Corrupt(path,json=>json["Revision"]="changed-"+Path.GetExtension(path));
        var primary=await File.ReadAllBytesAsync(file);var backup=await File.ReadAllBytesAsync(file+".previous");
        var restarted=new CloudRepairRetryJournal(directory);Assert.True((await restarted.ReadAsync("work"))!.InvalidJournal);
        Assert.False(await restarted.CanAttemptAsync("work","revision"));
        Assert.True(await restarted.CanAttemptAsync("other-game","revision"));
        Assert.Equal(primary,await File.ReadAllBytesAsync(file));Assert.Equal(backup,await File.ReadAllBytesAsync(file+".previous"));
    }

    [Theory]
    [InlineData("checksum-key")]
    [InlineData("format-key")]
    [InlineData("checksum-type")]
    public async Task DamagedIntegrityMetadataCannotDowngradeNewRetryCopiesToLegacy(string corruption)
    {
        var directory=Path.Combine(root,"integrity");var retries=new CloudRepairRetryJournal(directory);
        await retries.FailedAsync("work","revision",new UnauthorizedAccessException("denied"));
        var file=Assert.Single(Directory.GetFiles(directory,"*.json"));
        foreach(var path in new[]{file,file+".previous"})await Corrupt(path,json=>
        {
            if(corruption=="checksum-type")json["DurableChecksum"]=17;
            else
            {
                var property=corruption=="checksum-key"?"DurableChecksum":"DurableFormatVersion";
                json[property+"Damaged"]=json[property]?.DeepClone();json.Remove(property);
            }
        });
        var primary=await File.ReadAllBytesAsync(file);var backup=await File.ReadAllBytesAsync(file+".previous");
        var restarted=new CloudRepairRetryJournal(directory);Assert.True((await restarted.ReadAsync("work"))!.InvalidJournal);
        Assert.False(await restarted.CanAttemptAsync("work","revision"));Assert.True(await restarted.CanAttemptAsync("healthy-game","revision"));
        Assert.Equal(primary,await File.ReadAllBytesAsync(file));Assert.Equal(backup,await File.ReadAllBytesAsync(file+".previous"));
    }

    [Fact]
    public async Task LegacyRetryCopiesWithoutIntegrityMetadataKeepTheirExactTerminalBudget()
    {
        var directory=Path.Combine(root,"legacy-integrity");var retries=new CloudRepairRetryJournal(directory);
        var expected=await retries.FailedAsync("work","revision",new UnauthorizedAccessException("denied"));
        var file=Assert.Single(Directory.GetFiles(directory,"*.json"));
        foreach(var path in new[]{file,file+".previous"})await Corrupt(path,json=>{json.Remove("DurableChecksum");json.Remove("DurableFormatVersion");});
        var restarted=new CloudRepairRetryJournal(directory);Assert.Equal(expected,await restarted.ReadAsync("work"));
        Assert.False(await restarted.CanAttemptAsync("work","revision"));Assert.True(await restarted.CanAttemptAsync("work","new-revision"));
    }

    [Theory]
    [InlineData(0,false)]
    [InlineData(0,true)]
    [InlineData(-3,false)]
    [InlineData(-3,true)]
    [InlineData(-720,false)]
    [InlineData(-720,true)]
    public async Task ClockCorrectionCannotStrandADurableSaveBeyondTheMaximumBackoff(int correctionHours,bool restart)
    {
        var f=await CreateAsync();var engine=f.Engine();
        Assert.True((await engine.ProtectInitialAsync(f.Game)).Success);
        Assert.True((await engine.PrepareForPlayLocalAsync(f.Game)).Success);
        await File.WriteAllTextAsync(f.Save,"progress-after-clock-correction");
        var set=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;
        Assert.True((await engine.SealSessionForBackgroundAsync(f.Game,set.ActiveSessionId!.Value)).Success);
        var operation=Assert.Single(await f.Repository.GetIncompleteOperationsAsync());
        var package=(await f.Repository.GetPackageAsync(operation.PackageId!))!;var packageBytes=await File.ReadAllBytesAsync(package.LocalPath);
        var initial=(await f.Store.ReadStateAsync(f.Game))!;
        f.Store.FailUploads=true;await engine.ProcessRemoteQueueAsync();f.Store.FailUploads=false;
        Assert.Equal(1,f.Store.FailedUploads);Assert.NotEmpty(await f.Repository.GetIncompleteOperationsAsync());
        if(restart)engine=f.Engine();
        f.Clock.Advance(TimeSpan.FromHours(correctionHours));
        // A healthy clock still obeys the persisted two minute first backoff.
        if(correctionHours==0){await engine.ProcessRemoteQueueAsync();Assert.NotEmpty(await f.Repository.GetIncompleteOperationsAsync());}
        f.Clock.Advance(TimeSpan.FromMinutes(121));await engine.ProcessRemoteQueueAsync();
        Assert.Equal("progress-after-clock-correction",await File.ReadAllTextAsync(f.Save));
        Assert.Equal(packageBytes,await File.ReadAllBytesAsync(package.LocalPath));
        Assert.Empty(await f.Repository.GetIncompleteOperationsAsync());
        var final=(await f.Store.ReadStateAsync(f.Game))!;Assert.Equal(operation.CommitId,final.CurrentCommitId);Assert.Equal(initial.CurrentCommitId,final.PreviousCommitId);
        Assert.Single(await f.Store.ListCommitsAsync(f.Game),value=>value.PackageId==operation.PackageId);
    }

    [Fact]
    public async Task ForwardClockCorrectionDoesNotClearAnAuthorizationFailure()
    {
        var clock=new RepairTestClock();var directory=Path.Combine(root,"forward");var retries=new CloudRepairRetryJournal(directory,clock);
        var expected=await retries.FailedAsync("work","revision",new UnauthorizedAccessException("denied"));
        clock.Advance(TimeSpan.FromDays(365));var restarted=new CloudRepairRetryJournal(directory,clock);
        Assert.Equal(expected,await restarted.ReadAsync("work"));Assert.False(await restarted.CanAttemptAsync("work","revision"));
        Assert.True(await restarted.CanAttemptAsync("work","new-authorized-revision"));
    }

    private async Task<Fixture> CreateAsync()
    {
        var paths=new AppPaths(false,Path.Combine(root,"device"),deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();
        var database=new SqliteDatabase(paths);await database.InitializeAsync();var repository=new CloudStateRepository(database);var game=Guid.NewGuid();
        var active=Directory.CreateDirectory(Path.Combine(paths.CloudGamesDirectory,game.ToString("N"),"ActiveSave")).FullName;await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"initial");
        await repository.UpsertSaveSetAsync(new(){Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new(){SaveSetId=CloudIdentity.SaveSetId(game),ActivePath=active,OriginalPath=active,JunctionRequired=false,Verified=true}]});
        var codec=new SavePackageCodec();return new(paths,database,repository,game,Path.Combine(active,"slot.sav"),codec,new(new FileImmutableCloudStore(Path.Combine(root,"remote"),codec)),new());
    }
    private static async Task Corrupt(string file,Action<JsonObject> corrupt){var json=JsonNode.Parse(await File.ReadAllTextAsync(file))!.AsObject();corrupt(json);await File.WriteAllTextAsync(file,json.ToJsonString());}
    private sealed record Fixture(AppPaths Paths,SqliteDatabase Database,CloudStateRepository Repository,Guid Game,string Save,SavePackageCodec Codec,TransientStore Store,RepairTestClock Clock)
    {
        public ResilientCloudEngine Engine()=>new(Repository,new(Paths),new(),Codec,Store,Paths,new AuditTrailService(Paths,Database),repairClock:Clock);
    }
    private sealed class TransientStore(IImmutableCloudStore inner):IImmutableCloudStore
    {
        public bool FailUploads;public int FailedUploads;
        public Task PutPackageAsync(SavePackageRecord value,CancellationToken ct=default){if(FailUploads){FailedUploads++;throw new HttpRequestException("synthetic upload unavailable");}return inner.PutPackageAsync(value,ct);}
        public Task<RemoteCloudState?> ReadStateAsync(Guid game,CancellationToken ct=default)=>inner.ReadStateAsync(game,ct);
        public Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid game,CancellationToken ct=default)=>inner.ListCommitsAsync(game,ct);
        public Task<Stream> OpenPackageAsync(Guid game,string package,CancellationToken ct=default)=>inner.OpenPackageAsync(game,package,ct);
        public Task PutCommitAsync(RemoteCommit value,CancellationToken ct=default)=>inner.PutCommitAsync(value,ct);
        public Task WriteStateAsync(RemoteCloudState value,CancellationToken ct=default)=>inner.WriteStateAsync(value,ct);
        public Task<SessionLease?> ReadLeaseAsync(Guid game,CancellationToken ct=default)=>inner.ReadLeaseAsync(game,ct);
        public Task WriteLeaseAsync(SessionLease value,CancellationToken ct=default)=>inner.WriteLeaseAsync(value,ct);
        public Task<IReadOnlyList<string>> CollectGarbageAsync(Guid game,IReadOnlySet<string> retained,DateTimeOffset older,CancellationToken ct=default)=>inner.CollectGarbageAsync(game,retained,older,ct);
        public Task PublishManualRecoveryAsync(ManualRecoverySnapshot value,CancellationToken ct=default)=>inner.PublishManualRecoveryAsync(value,ct);
        public Task<ManualRecoveryPreparation?> PrepareManualRecoveryAsync(ManualRecoverySnapshot value,CancellationToken ct=default)=>inner.PrepareManualRecoveryAsync(value,ct);
        public Task PromoteManualRecoveryAsync(ManualRecoverySnapshot value,ManualRecoveryPreparation prep,CancellationToken ct=default)=>inner.PromoteManualRecoveryAsync(value,prep,ct);
        public Task AbortManualRecoveryPreparationAsync(ManualRecoverySnapshot value,ManualRecoveryPreparation prep,CancellationToken ct=default)=>inner.AbortManualRecoveryPreparationAsync(value,prep,ct);
        public Task<bool> IsManualRecoveryCurrentAsync(Guid game,string current,string? previous,string? route=null,CancellationToken ct=default)=>inner.IsManualRecoveryCurrentAsync(game,current,previous,route,ct);
    }
}
