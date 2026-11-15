using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DurableLocalApplyRecoveryTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"SynCore-apply-audit-"+Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("{}")]
    public async Task Damaged_primary_uses_previous_without_rewriting_evidence(string damage)
    {
        var paths=Paths();var store=new DurableCloudJournalStore(paths);var journal=Journal(paths);
        await store.WriteLocalApplyAsync(journal);await store.WriteLocalApplyAsync(journal with{Stage=LocalApplyStage.ActivePromoted});
        var file=FileFor(paths,journal.SaveSetId);var previous=await File.ReadAllBytesAsync(file+".previous");await File.WriteAllTextAsync(file,damage);

        var result=await store.ReadLocalApplyRecoveryAsync();

        Assert.Empty(result.Errors);Assert.Equal(journal,Assert.Single(result.Journals));
        Assert.Equal(damage,await File.ReadAllTextAsync(file));Assert.Equal(previous,await File.ReadAllBytesAsync(file+".previous"));
        Assert.Equal(journal,Assert.Single(await store.ReadLocalAppliesAsync()));
    }

    [Fact]
    public async Task Missing_primary_uses_previous_checkpoint()
    {
        var paths=Paths();var store=new DurableCloudJournalStore(paths);var journal=Journal(paths);
        await store.WriteLocalApplyAsync(journal);await store.WriteLocalApplyAsync(journal with{Stage=LocalApplyStage.ActivePromoted});File.Delete(FileFor(paths,journal.SaveSetId));
        var result=await store.ReadLocalApplyRecoveryAsync();
        Assert.Empty(result.Errors);Assert.Equal(journal,Assert.Single(result.Journals));Assert.False(File.Exists(FileFor(paths,journal.SaveSetId)));
    }

    [Fact]
    public async Task Unrecoverable_journal_is_isolated_and_healthy_games_remain_readable()
    {
        var paths=Paths();var store=new DurableCloudJournalStore(paths);var damaged=Journal(paths);var healthy=Journal(paths);
        await store.WriteLocalApplyAsync(damaged);await store.WriteLocalApplyAsync(damaged);await store.WriteLocalApplyAsync(healthy);
        var file=FileFor(paths,damaged.SaveSetId);await File.WriteAllTextAsync(file,"{");await File.WriteAllTextAsync(file+".previous","null");

        var result=await store.ReadLocalApplyRecoveryAsync();

        Assert.Equal(healthy,Assert.Single(result.Journals));Assert.Equal(damaged.SaveSetId,Assert.Single(result.Errors).Key);
        Assert.Equal("{",await File.ReadAllTextAsync(file));Assert.Equal("null",await File.ReadAllTextAsync(file+".previous"));
        await Assert.ThrowsAsync<InvalidDataException>(()=>store.ReadLocalAppliesAsync());
    }

    [Fact]
    public async Task Different_save_set_in_primary_cannot_redirect_recovery()
    {
        var paths=Paths();var store=new DurableCloudJournalStore(paths);var journal=Journal(paths);await store.WriteLocalApplyAsync(journal);
        var file=FileFor(paths,journal.SaveSetId);await File.WriteAllTextAsync(file,JsonSerializer.Serialize(journal with{SaveSetId=Guid.NewGuid()}));
        var result=await store.ReadLocalApplyRecoveryAsync();
        Assert.Empty(result.Journals);Assert.Equal(journal.SaveSetId,Assert.Single(result.Errors).Key);
    }

    [Fact]
    public async Task Incomplete_but_parseable_journal_cannot_reach_recovery()
    {
        var paths=Paths();var store=new DurableCloudJournalStore(paths);var journal=Journal(paths);await store.WriteLocalApplyAsync(journal);
        await File.WriteAllTextAsync(FileFor(paths,journal.SaveSetId),JsonSerializer.Serialize(journal with{OperationId=Guid.Empty,DownloadPath=null!}));
        var result=await store.ReadLocalApplyRecoveryAsync();
        Assert.Empty(result.Journals);Assert.Equal(journal.SaveSetId,Assert.Single(result.Errors).Key);
    }

    [Fact]
    public async Task Cancellation_is_not_interpreted_as_damage()
    {
        var paths=Paths();var store=new DurableCloudJournalStore(paths);await store.WriteLocalApplyAsync(Journal(paths));using var cancelled=new CancellationTokenSource();cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>store.ReadLocalApplyRecoveryAsync(cancelled.Token));
    }

    [Fact]
    public async Task Previous_apply_checkpoint_keeps_recovery_guard_active_until_deleted()
    {
        var paths=Paths();var store=new DurableCloudJournalStore(paths);var journal=Journal(paths);Assert.False(store.HasLocalApplyJournal(journal.SaveSetId));
        await store.WriteLocalApplyAsync(journal);await store.WriteLocalApplyAsync(journal);File.Delete(FileFor(paths,journal.SaveSetId));
        Assert.True(store.HasLocalApplyJournal(journal.SaveSetId));await store.DeleteLocalApplyAsync(journal.SaveSetId);Assert.False(store.HasLocalApplyJournal(journal.SaveSetId));
    }

    [Fact]
    public async Task Valid_session_copied_under_another_id_is_rejected()
    {
        var paths=Paths();var store=new DurableCloudJournalStore(paths);var session=Session(paths);await store.WriteSessionAsync(session);
        var requested=Guid.NewGuid();File.Copy(SessionFile(paths,session.SessionId),SessionFile(paths,requested));
        await Assert.ThrowsAsync<InvalidDataException>(()=>store.ReadSessionAsync(requested));Assert.Equal(session.SessionId,(await store.ReadSessionAsync(session.SessionId))!.SessionId);
    }

    [Fact]
    public async Task Foreign_session_primary_cannot_override_valid_previous_session()
    {
        var paths=Paths();var store=new DurableCloudJournalStore(paths);var session=Session(paths);await store.WriteSessionAsync(session);await store.WriteSessionAsync(session);
        var foreign=Session(paths);await store.WriteSessionAsync(foreign);File.Copy(SessionFile(paths,foreign.SessionId),SessionFile(paths,session.SessionId),true);
        Assert.Equal(session.SessionId,(await store.ReadSessionAsync(session.SessionId))!.SessionId);
    }

    [Fact]
    public async Task Session_with_empty_identity_is_rejected_even_with_valid_checksum()
    {
        var paths=Paths();var store=new DurableCloudJournalStore(paths);var session=Session(paths);session.GameId=Guid.Empty;await store.WriteSessionAsync(session);
        await Assert.ThrowsAsync<InvalidDataException>(()=>store.ReadSessionAsync(session.SessionId));
    }

    [Fact]
    public async Task Damaged_orphan_session_previous_is_not_silently_omitted()
    {
        var paths=Paths();var store=new DurableCloudJournalStore(paths);var session=Session(paths);await store.WriteSessionAsync(session);await store.WriteSessionAsync(session);
        File.Delete(SessionFile(paths,session.SessionId));await File.WriteAllTextAsync(SessionFile(paths,session.SessionId)+".previous","{");
        await Assert.ThrowsAsync<InvalidDataException>(()=>store.ReadSessionAsync(session.SessionId));
    }

    [Fact]
    public async Task Foreign_operation_primary_falls_back_to_its_own_checkpoint()
    {
        var paths=Paths();var store=new DurableCloudJournalStore(paths);var operation=Operation();await store.WriteOperationAsync(operation);await store.WriteOperationAsync(operation);
        var foreign=Operation();foreign.Stage=CloudOperationStage.Completed;await store.WriteOperationAsync(foreign);File.Copy(OperationFile(paths,foreign.OperationId),OperationFile(paths,operation.OperationId),true);
        var recovered=await store.ReadOperationAsync(operation.OperationId);
        Assert.NotNull(recovered);Assert.Equal(operation.OperationId,recovered!.OperationId);Assert.Equal(operation.Stage,recovered.Stage);
    }

    [Fact]
    public async Task Foreign_operation_in_both_checkpoints_returns_null_without_rewriting_them()
    {
        var paths=Paths();var store=new DurableCloudJournalStore(paths);var operation=Operation();await store.WriteOperationAsync(operation);await store.WriteOperationAsync(operation);
        var foreign=Operation();await store.WriteOperationAsync(foreign);var bytes=await File.ReadAllBytesAsync(OperationFile(paths,foreign.OperationId));
        var file=OperationFile(paths,operation.OperationId);await File.WriteAllBytesAsync(file,bytes);await File.WriteAllBytesAsync(file+".previous",bytes);
        Assert.Null(await store.ReadOperationAsync(operation.OperationId));Assert.Equal(bytes,await File.ReadAllBytesAsync(file));Assert.Equal(bytes,await File.ReadAllBytesAsync(file+".previous"));
    }

    [Theory]
    [InlineData("game")]
    [InlineData("set")]
    [InlineData("stage")]
    public async Task Operation_with_incomplete_identity_or_unknown_stage_is_rejected(string damage)
    {
        var paths=Paths();var store=new DurableCloudJournalStore(paths);var operation=Operation();
        if(damage=="game")operation.GameId=Guid.Empty;else if(damage=="set")operation.SaveSetId=Guid.Empty;else operation.Stage=(CloudOperationStage)int.MaxValue;
        await store.WriteOperationAsync(operation);Assert.Null(await store.ReadOperationAsync(operation.OperationId));
    }

    private AppPaths Paths(){var paths=new AppPaths(false,root,deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();return paths;}
    private static string FileFor(AppPaths paths,Guid id)=>Path.Combine(paths.CloudJournalDirectory,"local-apply",id.ToString("N")+".json");
    private static string SessionFile(AppPaths paths,Guid id)=>Path.Combine(paths.CloudJournalDirectory,"sessions",id.ToString("N")+".json");
    private static string OperationFile(AppPaths paths,Guid id)=>Path.Combine(paths.CloudJournalDirectory,"operations",id.ToString("N")+".json");
    private static CloudSyncOperation Operation()=>new(){GameId=Guid.NewGuid(),SaveSetId=Guid.NewGuid(),Stage=CloudOperationStage.Started};
    private static CloudSessionJournal Session(AppPaths paths)=>new(){GameId=Guid.NewGuid(),SaveSetId=Guid.NewGuid(),DeviceId=paths.CurrentDeviceId};
    private static LocalApplyJournal Journal(AppPaths paths)=>new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,Guid.NewGuid(),"commit","package",null,Path.Combine(paths.Root,"active"),Path.Combine(paths.Root,"staging"),Path.Combine(paths.Root,"previous"),Path.Combine(paths.Root,"download.gshpack"),LocalApplyStage.Prepared,"original");
    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}
}
