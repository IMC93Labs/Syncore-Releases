using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class Audit4DurableIntegrityTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-durable-integrity-audit4-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact]
    public async Task ValidJsonStageCorruptionCannotCompleteAnUnpublishedOperationDuringReconciliation()
    {
        var paths=Paths();var database=new SqliteDatabase(paths);await database.InitializeAsync();var repository=new CloudStateRepository(database);var operation=Operation();
        var journals=new DurableCloudJournalStore(paths);await journals.WriteOperationAsync(operation);await journals.WriteOperationAsync(operation);await repository.UpsertOperationAsync(operation);
        await repository.UpsertSaveSetAsync(new(){Id=operation.SaveSetId,GameId=operation.GameId,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.InterruptedSession});
        var file=OperationFile(paths,operation.OperationId);await Modify(file,json=>json["Stage"]=(int)CloudOperationStage.Completed);var damaged=await File.ReadAllBytesAsync(file);
        var codec=new SavePackageCodec();var remote=new FileImmutableCloudStore(Path.Combine(paths.Root,"remote"),codec);
        var engine=new ResilientCloudEngine(repository,journals,new(),codec,remote,paths,new AuditTrailService(paths,database));
        Assert.Empty(await engine.ReconcileDurableStateAsync());
        Assert.Equal(CloudOperationStage.Interrupted,(await repository.GetOperationAsync(operation.OperationId))!.Stage);
        Assert.Equal(CloudOperationStage.Interrupted,(await journals.ReadOperationAsync(operation.OperationId))!.Stage);
        Assert.Equal(damaged,await File.ReadAllBytesAsync(file));Assert.Null(await remote.ReadStateAsync(operation.GameId));
    }

    [Fact]
    public async Task ValidJsonCorruptionInBothOperationCopiesDoesNotAuthorizeACompletedCheckpoint()
    {
        var paths=Paths();var journals=new DurableCloudJournalStore(paths);var operation=Operation();await journals.WriteOperationAsync(operation);await journals.WriteOperationAsync(operation);
        var file=OperationFile(paths,operation.OperationId);await Modify(file,json=>json["Stage"]=(int)CloudOperationStage.Completed);await Modify(file+".previous",json=>json["Stage"]=(int)CloudOperationStage.Completed);
        var primary=await File.ReadAllBytesAsync(file);var previous=await File.ReadAllBytesAsync(file+".previous");
        Assert.Null(await journals.ReadOperationAsync(operation.OperationId));Assert.Equal(primary,await File.ReadAllBytesAsync(file));Assert.Equal(previous,await File.ReadAllBytesAsync(file+".previous"));
    }

    [Fact]
    public async Task LocalApplyStageCorruptionUsesItsVerifiedPreviousCheckpoint()
    {
        var paths=Paths();var journals=new DurableCloudJournalStore(paths);var apply=Apply(paths);await journals.WriteLocalApplyAsync(apply);await journals.WriteLocalApplyAsync(apply with{Stage=LocalApplyStage.ActivePromoted});
        var file=ApplyFile(paths,apply.SaveSetId);await Modify(file,json=>json["Stage"]=(int)LocalApplyStage.MetadataCommitted);
        var result=await journals.ReadLocalApplyRecoveryAsync();Assert.Empty(result.Errors);Assert.Equal(apply,Assert.Single(result.Journals));
    }

    [Fact]
    public async Task LocalApplyPathCorruptionInBothCopiesCannotRedirectPromotionOrCleanup()
    {
        var paths=Paths();var journals=new DurableCloudJournalStore(paths);var apply=Apply(paths);await journals.WriteLocalApplyAsync(apply);await journals.WriteLocalApplyAsync(apply);
        var file=ApplyFile(paths,apply.SaveSetId);foreach(var path in new[]{file,file+".previous"})await Modify(path,json=>json["StagingPath"]=Path.Combine(paths.Root,"unrelated"));
        var result=await journals.ReadLocalApplyRecoveryAsync();Assert.Empty(result.Journals);Assert.Equal(apply.SaveSetId,Assert.Single(result.Errors).Key);
    }

    [Theory]
    [InlineData("")]
    [InlineData("GG")]
    [InlineData(null)]
    public async Task MalformedChecksumCannotBecomeAnUncheckedLegacyOperation(string? checksum)
    {
        var paths=Paths();var journals=new DurableCloudJournalStore(paths);var operation=Operation();await journals.WriteOperationAsync(operation);await Modify(OperationFile(paths,operation.OperationId),json=>json["DurableChecksum"]=checksum);
        Assert.Null(await journals.ReadOperationAsync(operation.OperationId));
    }

    [Fact]
    public async Task LegacyOperationAndLocalApplyRemainReadableWithoutChecksumMetadata()
    {
        var paths=Paths();var journals=new DurableCloudJournalStore(paths);var operation=Operation();var apply=Apply(paths);
        Directory.CreateDirectory(Path.GetDirectoryName(OperationFile(paths,operation.OperationId))!);Directory.CreateDirectory(Path.GetDirectoryName(ApplyFile(paths,apply.SaveSetId))!);
        await File.WriteAllTextAsync(OperationFile(paths,operation.OperationId),JsonSerializer.Serialize(operation));await File.WriteAllTextAsync(ApplyFile(paths,apply.SaveSetId),JsonSerializer.Serialize(apply));
        Assert.Equal(operation.OperationId,(await journals.ReadOperationAsync(operation.OperationId))!.OperationId);Assert.Equal(apply,Assert.Single(await journals.ReadLocalAppliesAsync()));
    }

    [Fact]
    public async Task RetryAfterPrimaryCorruptionKeepsTheLastVerifiedBackupAndDamagedEvidence()
    {
        var paths=Paths();var journals=new DurableCloudJournalStore(paths);var operation=Operation();await journals.WriteOperationAsync(operation);var previous=await File.ReadAllBytesAsync(OperationFile(paths,operation.OperationId));
        operation.Stage=CloudOperationStage.Durable;await journals.WriteOperationAsync(operation);var file=OperationFile(paths,operation.OperationId);await File.WriteAllTextAsync(file,"{damaged primary");
        operation.Stage=CloudOperationStage.Verified;await journals.WriteOperationAsync(operation);Assert.Equal(previous,await File.ReadAllBytesAsync(file+".previous"));
        Assert.Equal("{damaged primary",await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!,"*.corrupt-*"))));
        await File.WriteAllTextAsync(file,"{second damage");Assert.Equal(CloudOperationStage.Interrupted,(await journals.ReadOperationAsync(operation.OperationId))!.Stage);
    }

    [Theory]
    [InlineData(CloudOperationStage.Completed)]
    [InlineData(CloudOperationStage.Superseded)]
    [InlineData(CloudOperationStage.Blocked)]
    public async Task RepeatedStaleOperationWritesCannotRotateAwayTerminalEvidence(CloudOperationStage terminal)
    {
        var paths=Paths();var journals=new DurableCloudJournalStore(paths);var operation=Operation();operation.Stage=terminal;await journals.WriteOperationAsync(operation);
        operation.Stage=CloudOperationStage.Interrupted;await journals.WriteOperationAsync(operation);await journals.WriteOperationAsync(operation);
        Assert.Equal(terminal,(await new DurableCloudJournalStore(paths).ReadOperationAsync(operation.OperationId))!.Stage);
    }

    [Fact]
    public async Task RepeatedStaleSessionWritesCannotRotateAwayTerminalEvidence()
    {
        var paths=Paths();var journals=new DurableCloudJournalStore(paths);var session=Session(paths);session.State=CloudEngineState.Synced;await journals.WriteSessionAsync(session);
        session.State=CloudEngineState.InterruptedSession;await journals.WriteSessionAsync(session);await journals.WriteSessionAsync(session);
        Assert.Equal(CloudEngineState.Synced,(await journals.ReadSessionAsync(session.SessionId))!.State);
    }

    [Fact]
    public async Task ConcurrentStoresSerializeCheckpointTemporaryFiles()
    {
        var paths=Paths();var pause=new PauseAt(DurableJournalWritePoint.DuringTemporaryWrite);var operation=Operation();var later=Clone(operation);later.Stage=CloudOperationStage.Verified;
        var first=new DurableCloudJournalStore(paths,pause).WriteOperationAsync(operation);await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));var second=new DurableCloudJournalStore(paths).WriteOperationAsync(later);
        try{await Task.Delay(50);Assert.False(second.IsCompleted);}finally{pause.Release.TrySetResult();await first.WaitAsync(TimeSpan.FromSeconds(5));await second.WaitAsync(TimeSpan.FromSeconds(5));}
        Assert.Equal(CloudOperationStage.Verified,(await new DurableCloudJournalStore(paths).ReadOperationAsync(operation.OperationId))!.Stage);Assert.Empty(Directory.GetFiles(paths.CloudJournalDirectory,"*.tmp",SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ConcurrentSharedSessionCannotPublishAnOutdatedChecksum()
    {
        var paths=Paths();var pause=new PauseAt(DurableJournalWritePoint.DuringTemporaryWrite);var session=Session(paths);
        var first=new DurableCloudJournalStore(paths,pause).WriteSessionAsync(session);await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));var second=new DurableCloudJournalStore(paths).WriteSessionAsync(session);
        try{await Task.Delay(50);Assert.False(second.IsCompleted);}finally{pause.Release.TrySetResult();await first.WaitAsync(TimeSpan.FromSeconds(5));await second.WaitAsync(TimeSpan.FromSeconds(5));}
        var read=(await new DurableCloudJournalStore(paths).ReadSessionAsync(session.SessionId))!;Assert.Equal(2,read.Sequence);Assert.Equal(session.Checksum,read.Checksum);
    }

    [Fact]
    public async Task WaitingWriterCancellationLeavesTheWinningCheckpointReadable()
    {
        var paths=Paths();var pause=new PauseAt(DurableJournalWritePoint.DuringTemporaryWrite);var operation=Operation();var first=new DurableCloudJournalStore(paths,pause).WriteOperationAsync(operation);await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var cancellation=new CancellationTokenSource();var second=new DurableCloudJournalStore(paths).WriteOperationAsync(Clone(operation),cancellation.Token);cancellation.Cancel();
        try{await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>second);}finally{pause.Release.TrySetResult();await first.WaitAsync(TimeSpan.FromSeconds(5));}
        Assert.Equal(operation.OperationId,(await new DurableCloudJournalStore(paths).ReadOperationAsync(operation.OperationId))!.OperationId);
    }

    [Fact]
    public async Task JournalDeletionWaitsForInFlightPromotionCheckpointWithoutResurrection()
    {
        var paths=Paths();var pause=new PauseAt(DurableJournalWritePoint.AfterTemporaryFlush);var journals=new DurableCloudJournalStore(paths,pause);var apply=Apply(paths);
        var write=journals.WriteLocalApplyAsync(apply);await pause.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));var deletion=new DurableCloudJournalStore(paths).DeleteLocalApplyAsync(apply.SaveSetId);
        try{await Task.Delay(50);Assert.False(deletion.IsCompleted);}finally{pause.Release.TrySetResult();await write.WaitAsync(TimeSpan.FromSeconds(5));await deletion.WaitAsync(TimeSpan.FromSeconds(5));}
        Assert.False(journals.HasLocalApplyJournal(apply.SaveSetId));Assert.Empty(await journals.ReadLocalAppliesAsync());
    }

    private AppPaths Paths(){var paths=new AppPaths(false,root,deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();return paths;}
    private static CloudSyncOperation Operation()=>new(){GameId=Guid.NewGuid(),SaveSetId=Guid.NewGuid(),Stage=CloudOperationStage.Interrupted};
    private static CloudSessionJournal Session(AppPaths paths)=>new(){GameId=Guid.NewGuid(),SaveSetId=Guid.NewGuid(),DeviceId=paths.CurrentDeviceId};
    private static CloudSyncOperation Clone(CloudSyncOperation operation)=>JsonSerializer.Deserialize<CloudSyncOperation>(JsonSerializer.Serialize(operation))!;
    private static string OperationFile(AppPaths paths,Guid id)=>Path.Combine(paths.CloudJournalDirectory,"operations",id.ToString("N")+".json");
    private static string ApplyFile(AppPaths paths,Guid id)=>Path.Combine(paths.CloudJournalDirectory,"local-apply",id.ToString("N")+".json");
    private static LocalApplyJournal Apply(AppPaths paths)=>new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,Guid.NewGuid(),"commit","package",null,Path.Combine(paths.Root,"active"),Path.Combine(paths.Root,"staging"),Path.Combine(paths.Root,"previous"),Path.Combine(paths.Root,"download.gshpack"),LocalApplyStage.Prepared,"original");
    private static async Task Modify(string file,Action<JsonObject> modify){var json=JsonNode.Parse(await File.ReadAllTextAsync(file))!.AsObject();modify(json);await File.WriteAllTextAsync(file,json.ToJsonString());}
    private sealed class PauseAt(DurableJournalWritePoint target):IDurableJournalFaultInjector
    {
        public TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously),Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task HitAsync(DurableJournalWritePoint point,string path,CancellationToken ct=default){if(point==target){Entered.TrySetResult();await Release.Task.WaitAsync(ct);}}
    }
}
