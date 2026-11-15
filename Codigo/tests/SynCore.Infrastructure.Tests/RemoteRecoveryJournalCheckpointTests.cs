using System.Reflection;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class RemoteRecoveryJournalCheckpointTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-recovery-checkpoint-"+Guid.NewGuid().ToString("N"));
    private readonly AppPaths paths;
    public RemoteRecoveryJournalCheckpointTests(){paths=new(false,explicitDataRoot:root);}

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("")]
    public async Task TruncatedPrimaryKeepsItsOwnPendingTransactionAndTwoHealthyGamesReadable(string damage)
    {
        var journal=new RemoteRecoveryJournal(paths);var damaged=Operation();var healthy=Operation();var another=Operation();
        await journal.SaveAsync(damaged);await journal.SaveAsync(healthy);await journal.SaveAsync(another);
        damaged.Stage=RecoveryOperationStage.JunctionVerified;await journal.SaveAsync(damaged);
        var file=FileFor(damaged.OperationId);var previous=File.Exists(file+".previous")?await File.ReadAllBytesAsync(file+".previous"):null;
        await File.WriteAllTextAsync(file,damage);

        var restarted=new RemoteRecoveryJournal(paths);var all=await restarted.ListAsync();
        Assert.Equal(3,all.Count);Assert.Contains(all,item=>item.GameId==healthy.GameId);Assert.Contains(all,item=>item.GameId==another.GameId);
        var pending=Assert.IsType<RecoveryOperation>(await restarted.GetAsync(damaged.OperationId));
        Assert.Equal(damaged.GameId,pending.GameId);Assert.Equal(RecoveryOperationStage.SourcePrepared,pending.Stage);
        Assert.Equal(damage,await File.ReadAllTextAsync(file));Assert.NotNull(previous);Assert.Equal(previous,await File.ReadAllBytesAsync(file+".previous"));
        Assert.Equal(healthy.OperationId,(await FindPending(restarted,healthy))!.OperationId);
        Assert.Equal(damaged.OperationId,(await FindPending(restarted,damaged))!.OperationId);

        pending.Stage=RecoveryOperationStage.Registered;await restarted.SaveAsync(pending);
        Assert.Equal(RecoveryOperationStage.Registered,(await new RemoteRecoveryJournal(paths).GetAsync(pending.OperationId))!.Stage);
        var evidence=Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!,Path.GetFileName(file)+".corrupt-*"));
        Assert.Equal(damage,await File.ReadAllTextAsync(evidence));Assert.Equal(3,(await restarted.ListAsync()).Count);
    }

    [Fact]
    public async Task FirstDurableIntentAlreadyHasTwoIndependentCheckpoints()
    {
        var operation=Operation();var journal=new RemoteRecoveryJournal(paths);await journal.SaveAsync(operation);
        var file=FileFor(operation.OperationId);Assert.Equal(await File.ReadAllBytesAsync(file),await File.ReadAllBytesAsync(file+".previous"));
        await File.WriteAllTextAsync(file,"{");
        Assert.Equal(operation.OperationId,(await new RemoteRecoveryJournal(paths).GetAsync(operation.OperationId))!.OperationId);
    }

    [Fact]
    public async Task MissingPrimaryIsEnumeratedThroughItsPreviousCheckpoint()
    {
        var operation=Operation();var journal=new RemoteRecoveryJournal(paths);await journal.SaveAsync(operation);
        File.Delete(FileFor(operation.OperationId));
        var restored=Assert.Single(await new RemoteRecoveryJournal(paths).ListAsync());
        Assert.Equal(operation.OperationId,restored.OperationId);Assert.False(File.Exists(FileFor(operation.OperationId)));
    }

    [Fact]
    public async Task ValidPrimaryRemainsReadableWhenOnlyTheBackupIsDamaged()
    {
        var operation=Operation();var journal=new RemoteRecoveryJournal(paths);await journal.SaveAsync(operation);
        var file=FileFor(operation.OperationId);await File.WriteAllTextAsync(file+".previous","{");
        Assert.Equal(operation.OperationId,Assert.Single(await journal.ListAsync()).OperationId);
        Assert.Equal("{",await File.ReadAllTextAsync(file+".previous"));
    }

    [Fact]
    public async Task TwoInvalidCopiesNeverBecomeAnAbsentOwnOperationOrAllowOverwrite()
    {
        var operation=Operation();var healthy=Operation();var journal=new RemoteRecoveryJournal(paths);await journal.SaveAsync(operation);await journal.SaveAsync(healthy);
        var file=FileFor(operation.OperationId);await File.WriteAllTextAsync(file,"{");await File.WriteAllTextAsync(file+".previous","null");
        var restarted=new RemoteRecoveryJournal(paths);
        await Assert.ThrowsAsync<InvalidDataException>(()=>restarted.GetAsync(operation.OperationId));
        await Assert.ThrowsAsync<InvalidDataException>(()=>restarted.ListAsync());
        await Assert.ThrowsAsync<InvalidDataException>(()=>FindPending(restarted,operation));
        await Assert.ThrowsAsync<InvalidDataException>(()=>restarted.SaveAsync(operation));
        Assert.Equal("{",await File.ReadAllTextAsync(file));Assert.Equal("null",await File.ReadAllTextAsync(file+".previous"));
        Assert.Equal(healthy.GameId,(await restarted.GetAsync(healthy.OperationId))!.GameId);
    }

    [Fact]
    public async Task LegacyPlainJsonIsReadableAndACheckpointBoundToAnotherFilenameIsRejected()
    {
        var operation=Operation();var journal=new RemoteRecoveryJournal(paths);var file=FileFor(operation.OperationId);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);await File.WriteAllTextAsync(file,JsonSerializer.Serialize(operation));
        Assert.Equal(operation.GameId,(await journal.GetAsync(operation.OperationId))!.GameId);
        var another=Operation();await File.WriteAllTextAsync(file,JsonSerializer.Serialize(another));
        await Assert.ThrowsAsync<InvalidDataException>(()=>journal.GetAsync(operation.OperationId));
        Assert.Equal(JsonSerializer.Serialize(another),await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task ParseableChecksumDamageUsesTheOriginalCheckpointWithoutTrustingAlteredPaths()
    {
        var operation=Operation();var journal=new RemoteRecoveryJournal(paths);await journal.SaveAsync(operation);
        var file=FileFor(operation.OperationId);var original=await File.ReadAllTextAsync(file);
        var document=System.Text.Json.Nodes.JsonNode.Parse(original)!;document["OriginalSavePath"]=Path.Combine(root,"foreign-save");
        var altered=document.ToJsonString();await File.WriteAllTextAsync(file,altered);
        var recovered=(await journal.GetAsync(operation.OperationId))!;
        Assert.Equal(operation.OriginalSavePath,recovered.OriginalSavePath);Assert.Equal(altered,await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task ConflictingValidLegacyIdentitiesAreBlockedRatherThanChosenSilently()
    {
        var operation=Operation();var other=Operation();other.OperationId=operation.OperationId;
        var file=FileFor(operation.OperationId);Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file,JsonSerializer.Serialize(operation));await File.WriteAllTextAsync(file+".previous",JsonSerializer.Serialize(other));
        await Assert.ThrowsAsync<InvalidDataException>(()=>new RemoteRecoveryJournal(paths).GetAsync(operation.OperationId));
    }

    [Fact]
    public async Task ConcurrentWritesRemainReadableAndProgressObserversSeeTheDurableRecord()
    {
        var operation=Operation();var journal=new RemoteRecoveryJournal(paths);var observed=0;
        journal.Changed+=value=>{Assert.Equal(value.OperationId,journal.GetAsync(value.OperationId).GetAwaiter().GetResult()!.OperationId);Interlocked.Increment(ref observed);};
        await Task.WhenAll(Enumerable.Range(0,8).Select(_=>journal.SaveAsync(Clone(operation))));
        Assert.Equal(8,observed);Assert.Equal(operation.OperationId,Assert.Single(await journal.ListAsync()).OperationId);
    }

    [Fact]
    public async Task CancellationDoesNotTreatAnExistingCheckpointAsDamage()
    {
        var operation=Operation();var journal=new RemoteRecoveryJournal(paths);await journal.SaveAsync(operation);
        var bytes=await File.ReadAllBytesAsync(FileFor(operation.OperationId));using var canceled=new CancellationTokenSource();canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>journal.GetAsync(operation.OperationId,canceled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>journal.SaveAsync(operation,canceled.Token));
        Assert.Equal(bytes,await File.ReadAllBytesAsync(FileFor(operation.OperationId)));
    }

    [Theory]
    [InlineData("checksum")]
    [InlineData("format")]
    [InlineData("rename-checksum")]
    [InlineData("both")]
    public async Task RemovingOrRenamingModernIntegrityMarkersCannotDowngradeThePrimaryToLegacy(string damage)
    {
        var operation=Operation();var journal=new RemoteRecoveryJournal(paths);await journal.SaveAsync(operation);
        var file=FileFor(operation.OperationId);var document=System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(file))!;
        document["OriginalSavePath"]=Path.Combine(root,"foreign-route");
        if(damage is "checksum" or "both")document.AsObject().Remove("DurableChecksum");
        if(damage is "format" or "both")document.AsObject().Remove("JournalFormat");
        if(damage=="rename-checksum"){document["renamed-checksum"]=document["DurableChecksum"]!.DeepClone();document.AsObject().Remove("DurableChecksum");}
        var corrupt=document.ToJsonString();await File.WriteAllTextAsync(file,corrupt);
        var recovered=(await journal.GetAsync(operation.OperationId))!;
        Assert.Equal(operation.OriginalSavePath,recovered.OriginalSavePath);Assert.Equal(corrupt,await File.ReadAllTextAsync(file));
        recovered.Stage=RecoveryOperationStage.Registered;await journal.SaveAsync(recovered);
        Assert.Equal(RecoveryOperationStage.Registered,(await journal.GetAsync(operation.OperationId))!.Stage);
        Assert.Equal(corrupt,await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!,Path.GetFileName(file)+".corrupt-*"))));
    }

    [Fact]
    public async Task LegacyCheckpointUpgradesWithoutInvalidatingItsPreviousPlainJson()
    {
        var operation=Operation();var journal=new RemoteRecoveryJournal(paths);var file=FileFor(operation.OperationId);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);var legacy=JsonSerializer.Serialize(operation);await File.WriteAllTextAsync(file,legacy);
        operation.Stage=RecoveryOperationStage.Registered;await journal.SaveAsync(operation);
        Assert.Equal(legacy,await File.ReadAllTextAsync(file+".previous"));
        Assert.Equal(RecoveryOperationStage.Registered,(await journal.GetAsync(operation.OperationId))!.Stage);
    }

    [Fact]
    public async Task PlannedEmptySourceCanBeCompletedButConfirmedSourceOrChoiceCannotBeRedirected()
    {
        var operation=Operation();operation.OriginalSavePath="";operation.Stage=RecoveryOperationStage.Planned;
        var journal=new RemoteRecoveryJournal(paths);await journal.SaveAsync(operation);
        operation.OriginalSavePath=Path.Combine(root,"confirmed-source");operation.Stage=RecoveryOperationStage.SourcePrepared;await journal.SaveAsync(operation);
        var bytes=await File.ReadAllBytesAsync(FileFor(operation.OperationId));
        var redirected=Clone(operation);redirected.OriginalSavePath=Path.Combine(root,"foreign-source");
        await Assert.ThrowsAsync<InvalidDataException>(()=>journal.SaveAsync(redirected));
        redirected=Clone(operation);redirected.Choice=RemoteSaveChoice.KeepBoth;
        await Assert.ThrowsAsync<InvalidDataException>(()=>journal.SaveAsync(redirected));
        Assert.Equal(bytes,await File.ReadAllBytesAsync(FileFor(operation.OperationId)));
        Assert.Equal(operation.OriginalSavePath,(await journal.GetAsync(operation.OperationId))!.OriginalSavePath);
    }

    [Fact]
    public async Task CorruptEvidenceEnumerationDoesNotTruncateAParentDirectoryContainingJson()
    {
        var nested=new AppPaths(false,explicitDataRoot:Path.Combine(root,"parent.json-name"));
        var operation=Operation();var journal=new RemoteRecoveryJournal(nested);await journal.SaveAsync(operation);
        var file=Path.Combine(nested.RecoveryDirectory,"Journals",operation.OperationId.ToString("N")+".json");
        await File.WriteAllTextAsync(file,"{");var recovered=(await journal.GetAsync(operation.OperationId))!;await journal.SaveAsync(recovered);
        Assert.Equal(operation.OperationId,Assert.Single(await journal.ListAsync()).OperationId);
    }

    private RecoveryOperation Operation()=>new(){OperationId=Guid.NewGuid(),GameId=Guid.NewGuid(),DeviceId=paths.CurrentDeviceId,Choice=RemoteSaveChoice.Cloud,Stage=RecoveryOperationStage.SourcePrepared,OriginalSavePath=Path.Combine(root,Guid.NewGuid().ToString("N"),"Saves"),ManagedSavePath=Path.Combine(root,"managed"),PreviousJunctionTarget=Path.Combine(root,"previous-target")};
    private string FileFor(Guid operationId)=>Path.Combine(paths.RecoveryDirectory,"Journals",operationId.ToString("N")+".json");
    private static RecoveryOperation Clone(RecoveryOperation operation)=>JsonSerializer.Deserialize<RecoveryOperation>(JsonSerializer.Serialize(operation))!;
    private Task<RecoveryOperation?> FindPending(IRemoteRecoveryJournal journal,RecoveryOperation operation)
    {
        var service=new ConfigureThisDeviceService(null!,null!,null!,null!,null!,null!,null!,null!,null!,null!,null!,journal,paths);
        return(Task<RecoveryOperation?>)typeof(ConfigureThisDeviceService).GetMethod("FindPendingBrokenJunctionAsync",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(service,[operation.GameId,operation.OriginalSavePath,CancellationToken.None])!;
    }
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
}
