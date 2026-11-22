using SynCore.Core;
using SynCore.Infrastructure;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Security.Cryptography;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SaveCloudFinalStabilizationTests : IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsf-"+Guid.NewGuid().ToString("N")[..8]);

    [Fact]
    public void Technical_logger_never_throws_when_sink_is_exclusively_locked()
    {
        var paths=new AppPaths(false,root);paths.EnsureDirectories();
        var file=Path.Combine(paths.LogsDirectory,$"gamesynchub-{DateTime.UtcNow:yyyyMMdd}.log");
        using var provider=new TechnicalFileLoggerProvider(paths);var logger=provider.CreateLogger("locked-fixture");
        using(var owner=new FileStream(file,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
            logger.LogError(new IOException("fixture"),"Cloud checkpoint remains authoritative");
        logger.LogInformation("Cloud operation continued after sink recovery");
        Assert.Contains("Cloud operation continued",File.ReadAllText(file),StringComparison.Ordinal);
    }

    [Fact]
    public async Task Technical_logger_serializes_concurrent_category_writers()
    {
        var paths=new AppPaths(false,root);paths.EnsureDirectories();
        using var provider=new TechnicalFileLoggerProvider(paths);
        var loggers=Enumerable.Range(0,16).Select(index=>provider.CreateLogger("writer-"+index)).ToArray();
        await Task.WhenAll(Enumerable.Range(0,1600).Select(index=>Task.Run(()=>loggers[index%loggers.Length].LogInformation("line {Index}",index))));
        var file=Path.Combine(paths.LogsDirectory,$"gamesynchub-{DateTime.UtcNow:yyyyMMdd}.log");
        Assert.Equal(1600,File.ReadLines(file).Count());
    }

    [Fact]
    public async Task Locked_log_for_the_entire_cloud_sync_cannot_change_the_result()
    {
        var fixture=await CreateAsync("locked-sync");Assert.True((await fixture.Engine.PrepareForPlayLocalAsync(fixture.GameId)).Success);await File.WriteAllTextAsync(Path.Combine(fixture.Active,"slot.sav"),"B");var session=(await fixture.Repository.GetSaveSetAsync(fixture.GameId,fixture.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;
        using var provider=new TechnicalFileLoggerProvider(fixture.Paths);using var factory=LoggerFactory.Create(builder=>builder.AddProvider(provider));var engine=NewEngine(fixture,factory.CreateLogger<ResilientCloudEngine>());var log=Path.Combine(fixture.Paths.LogsDirectory,$"gamesynchub-{DateTime.UtcNow:yyyyMMdd}.log");
        using(var owner=new FileStream(log,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))Assert.True((await engine.CompleteSessionAsync(fixture.GameId,session)).Success);
        Assert.Equal("B",await File.ReadAllTextAsync(Path.Combine(fixture.Active,"slot.sav")));Assert.Empty(await fixture.Repository.GetIncompleteOperationsAsync());
    }

    [Fact]
    public async Task Throwing_logger_provider_is_never_a_cloud_dependency()
    {
        var fixture=await CreateAsync("throwing-logger");Assert.True((await fixture.Engine.PrepareForPlayLocalAsync(fixture.GameId)).Success);await File.WriteAllTextAsync(Path.Combine(fixture.Active,"slot.sav"),"B");var session=(await fixture.Repository.GetSaveSetAsync(fixture.GameId,fixture.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;
        var result=await NewEngine(fixture,new ThrowingLogger<ResilientCloudEngine>()).CompleteSessionAsync(fixture.GameId,session);Assert.True(result.Success,result.Message);Assert.Empty(await fixture.Repository.GetIncompleteOperationsAsync());
    }

    [Fact]
    public async Task Three_background_generations_are_immutable_ordered_and_restartable()
    {
        var fixture=await CreateAsync("abc-generations");var sealedOperations=new List<CloudSyncOperation>();var packageHashes=new Dictionary<Guid,string>();
        foreach(var version in new[]{"A","B","C"})
        {
            Assert.True((await fixture.Engine.PrepareForPlayLocalAsync(fixture.GameId)).Success);await File.WriteAllTextAsync(Path.Combine(fixture.Active,"slot.sav"),version);var session=(await fixture.Repository.GetSaveSetAsync(fixture.GameId,fixture.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;var result=await fixture.Engine.SealSessionForBackgroundAsync(fixture.GameId,session);Assert.True(result.Success,result.Message);Assert.Equal(CloudEngineState.PackagePending,result.State);var afterSeal=(await fixture.Repository.GetSaveSetAsync(fixture.GameId,fixture.Paths.CurrentDeviceId))!;Assert.Null(afterSeal.ActiveSessionId);Assert.Equal(result.CommitId,afterSeal.LocalHeadCommitId);Assert.True((await fixture.Engine.CanLaunchGameAsync(fixture.GameId)).CanLaunch);
            var operation=(await fixture.Repository.GetIncompleteOperationsAsync()).Where(value=>value.BackgroundGeneration).OrderBy(value=>value.GenerationSequence).Last();sealedOperations.Add(operation);var bytes=await File.ReadAllBytesAsync(Path.Combine(fixture.Paths.CloudPackageDirectory,operation.OperationId.ToString("N")+".gshpack"));packageHashes[operation.OperationId]=Convert.ToHexString(SHA256.HashData(bytes));
        }
        Assert.Equal(sealedOperations[0].GenerationSequence+1,sealedOperations[1].GenerationSequence);Assert.Equal(sealedOperations[1].GenerationSequence+1,sealedOperations[2].GenerationSequence);Assert.Null(sealedOperations[0].PredecessorOperationId);Assert.Equal(sealedOperations[0].OperationId,sealedOperations[1].PredecessorOperationId);Assert.Equal(sealedOperations[1].OperationId,sealedOperations[2].PredecessorOperationId);
        var restarted=NewEngine(fixture);for(var index=0;index<3;index++){var batch=await restarted.ProcessRemoteQueueAsync();var remoteNow=await fixture.Remote.ReadStateAsync(fixture.GameId);Assert.True(batch.Any(value=>value.Success),$"queue index={index}; result={string.Join(" | ",batch.Select(value=>value.State+":"+value.Message))}; remote={remoteNow?.CurrentCommitId}; expectedParent={sealedOperations[index].BaseCommitId}; predecessor={sealedOperations[index].PredecessorOperationId}");}
        foreach(var operation in sealedOperations){var path=Path.Combine(fixture.Paths.CloudPackageDirectory,operation.OperationId.ToString("N")+".gshpack");Assert.Equal(packageHashes[operation.OperationId],Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path))));Assert.Equal(CloudOperationStage.Completed,(await fixture.Repository.GetOperationAsync(operation.OperationId))!.Stage);}
        var state=Assert.IsType<RemoteCloudState>(await fixture.Remote.ReadStateAsync(fixture.GameId));Assert.Equal(sealedOperations[2].CommitId,state.CurrentCommitId);Assert.Equal(sealedOperations[1].PackageId,state.PreviousPackageId);Assert.Empty(await fixture.Repository.GetIncompleteOperationsAsync());var set=(await fixture.Repository.GetSaveSetAsync(fixture.GameId,fixture.Paths.CurrentDeviceId))!;Assert.Equal(CloudEngineState.Synced,set.State);Assert.True(!set.HasLocalChanges,$"localHead={set.LocalHeadCommitId}; current={set.CurrentCommitId}; active={set.ActiveSessionId}");
        Assert.Empty(await NewEngine(fixture).ProcessRemoteQueueAsync());
    }

    [Fact]
    public async Task Startup_recovery_processes_a_durable_locally_sealed_generation()
    {
        var fixture=await CreateAsync("startup-queue");Assert.True((await fixture.Engine.PrepareForPlayLocalAsync(fixture.GameId)).Success);await File.WriteAllTextAsync(Path.Combine(fixture.Active,"slot.sav"),"sealed-before-restart");var session=(await fixture.Repository.GetSaveSetAsync(fixture.GameId,fixture.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;Assert.True((await fixture.Engine.SealSessionForBackgroundAsync(fixture.GameId,session)).Success);
        Assert.Contains(await NewEngine(fixture).RecoverAsync(),value=>value.Success&&value.State==CloudEngineState.Synced);Assert.Empty(await fixture.Repository.GetIncompleteOperationsAsync());Assert.Empty(await NewEngine(fixture).RecoverAsync());
    }

    [Fact]
    public async Task Startup_clears_a_terminal_session_reference_left_after_remote_completion()
    {
        var fixture=await CreateAsync("terminal-session-reference");var session=new CloudSessionJournal{GameId=fixture.GameId,SaveSetId=CloudIdentity.SaveSetId(fixture.GameId),DeviceId=fixture.Paths.CurrentDeviceId,State=CloudEngineState.Synced};await fixture.Repository.UpsertSessionAsync(session);var set=(await fixture.Repository.GetSaveSetAsync(fixture.GameId,fixture.Paths.CurrentDeviceId))!;set.State=CloudEngineState.Synced;set.ActiveSessionId=session.SessionId;await fixture.Repository.UpsertSaveSetAsync(set);
        Assert.Contains(fixture.GameId,await NewEngine(fixture).ReconcileDurableStateAsync());Assert.Null((await fixture.Repository.GetSaveSetAsync(fixture.GameId,fixture.Paths.CurrentDeviceId))!.ActiveSessionId);Assert.Empty(await NewEngine(fixture).ReconcileDurableStateAsync());
    }

    [Fact]
    public async Task Launch_waits_only_for_local_seal_and_not_for_remote_queue()
    {
        var fixture=await CreateAsync("launch-decision");Assert.True((await fixture.Engine.PrepareForPlayLocalAsync(fixture.GameId)).Success);await File.WriteAllBytesAsync(Path.Combine(fixture.Active,"large.sav"),new byte[2*1024*1024]);var session=(await fixture.Repository.GetSaveSetAsync(fixture.GameId,fixture.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;var sealing=fixture.Engine.SealSessionForBackgroundAsync(fixture.GameId,session);await Task.Delay(25);var during=await fixture.Engine.CanLaunchGameAsync(fixture.GameId);Assert.False(during.CanLaunch);Assert.True(during.WaitForLocalCritical);await fixture.Engine.WaitForLocalCriticalAsync(fixture.GameId);Assert.True((await sealing).Success);var queued=await fixture.Engine.CanLaunchGameAsync(fixture.GameId);Assert.True(queued.CanLaunch);Assert.False(queued.WaitForLocalCritical);
    }

    [Fact]
    public async Task Reopen_delays_are_independent_from_remote_work_and_measure_local_critical_duration()
    {
        var delays=new[]{100,500,1000,2000,5000,15000,30000};var measurements=await Task.WhenAll(delays.Select(async delay=>
        {
            var fixture=await CreateAsync("reopen-"+delay);Assert.True((await fixture.Engine.PrepareForPlayLocalAsync(fixture.GameId)).Success);await File.WriteAllBytesAsync(Path.Combine(fixture.Active,"payload.sav"),new byte[1024*1024]);var session=(await fixture.Repository.GetSaveSetAsync(fixture.GameId,fixture.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;var watch=Stopwatch.StartNew();var sealing=fixture.Engine.SealSessionForBackgroundAsync(fixture.GameId,session);var localDuration=sealing.ContinueWith(_=>watch.Elapsed.TotalMilliseconds,CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);await Task.Delay(delay);var requested=watch.Elapsed;var decision=await fixture.Engine.CanLaunchGameAsync(fixture.GameId);if(decision.WaitForLocalCritical)await fixture.Engine.WaitForLocalCriticalAsync(fixture.GameId);Assert.True((await sealing).Success);var duration=await localDuration;Assert.True((await fixture.Engine.CanLaunchGameAsync(fixture.GameId)).CanLaunch);return(delay,RequestedMs:requested.TotalMilliseconds,LocalMs:duration);
        }));
        var sorted=measurements.Select(value=>value.LocalMs).Order().ToArray();static double P(double[] values,double percentile)=>values[Math.Clamp((int)Math.Ceiling(percentile*values.Length)-1,0,values.Length-1)];Console.WriteLine($"LOCAL_CRITICAL_METRICS mean={sorted.Average():F3} p50={P(sorted,.50):F3} p95={P(sorted,.95):F3} p99={P(sorted,.99):F3} max={sorted.Max():F3}");Assert.Equal(delays,measurements.Select(value=>value.delay).Order().ToArray());
    }

    [Fact]
    public async Task Rdr2_interrupted_after_complete_package_upload_recovers_without_changing_local_bytes()
    {
        var fixture=await CreateAsync("rdr2-real-state",Guid.Parse("57e7fdff-f580-460e-885d-151756d7d324"));Assert.True((await fixture.Engine.PrepareForPlayLocalAsync(fixture.GameId)).Success);await File.WriteAllTextAsync(Path.Combine(fixture.Active,"slot.sav"),"RDR2-E6691398");var before=await new StableSnapshotService().CalculateContentHashAsync(fixture.Active);var session=(await fixture.Repository.GetSaveSetAsync(fixture.GameId,fixture.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;var failed=await NewEngine(fixture,faults:new ThrowAt(CloudFaultPoint.AfterUpload)).CompleteSessionAsync(fixture.GameId,session);Assert.False(failed.Success);var operation=Assert.Single(await fixture.Repository.GetIncompleteOperationsAsync());Assert.Equal(CloudOperationStage.Interrupted,operation.Stage);Assert.NotNull(operation.PackageId);Assert.DoesNotContain(await fixture.Remote.ListCommitsAsync(fixture.GameId),value=>value.OperationId==operation.OperationId);
        Assert.Contains(await NewEngine(fixture).RecoverAsync(),value=>value.Success&&value.State==CloudEngineState.Synced);Assert.Equal(before,await new StableSnapshotService().CalculateContentHashAsync(fixture.Active));Assert.Empty(await fixture.Repository.GetIncompleteOperationsAsync());Assert.Empty(await NewEngine(fixture).RecoverAsync());
    }

    [Theory]
    [InlineData(CloudEngineState.PackagePending)][InlineData(CloudEngineState.Uploading)][InlineData(CloudEngineState.VerifyingRemote)][InlineData(CloudEngineState.Publishing)][InlineData(CloudEngineState.CleanupPending)][InlineData(CloudEngineState.OfflinePending)]
    public async Task Remote_only_states_never_block_launch(CloudEngineState state)
    {
        var fixture=await CreateAsync("remote-launch-"+state);var set=(await fixture.Repository.GetSaveSetAsync(fixture.GameId,fixture.Paths.CurrentDeviceId))!;set.State=state;set.ActiveSessionId=null;set.HasValidLocalCopy=true;await fixture.Repository.UpsertSaveSetAsync(set);var decision=await fixture.Engine.CanLaunchGameAsync(fixture.GameId);Assert.True(decision.CanLaunch);Assert.False(decision.WaitForLocalCritical);
    }

    [Fact]
    public async Task Remote_completion_while_next_session_is_playing_preserves_that_session()
    {
        var fixture=await CreateAsync("remote-while-playing");Assert.True((await fixture.Engine.PrepareForPlayLocalAsync(fixture.GameId)).Success);await File.WriteAllTextAsync(Path.Combine(fixture.Active,"slot.sav"),"A");var aSession=(await fixture.Repository.GetSaveSetAsync(fixture.GameId,fixture.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;Assert.True((await fixture.Engine.SealSessionForBackgroundAsync(fixture.GameId,aSession)).Success);Assert.True((await fixture.Engine.PrepareForPlayLocalAsync(fixture.GameId)).Success);var bSession=(await fixture.Repository.GetSaveSetAsync(fixture.GameId,fixture.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;
        Assert.Contains(await fixture.Engine.ProcessRemoteQueueAsync(),value=>value.Success);var playing=(await fixture.Repository.GetSaveSetAsync(fixture.GameId,fixture.Paths.CurrentDeviceId))!;Assert.Equal(CloudEngineState.Playing,playing.State);Assert.Equal(bSession,playing.ActiveSessionId);await File.WriteAllTextAsync(Path.Combine(fixture.Active,"slot.sav"),"B");Assert.True((await fixture.Engine.SealSessionForBackgroundAsync(fixture.GameId,bSession)).Success);Assert.Contains(await fixture.Engine.ProcessRemoteQueueAsync(),value=>value.Success);Assert.Equal("B",await File.ReadAllTextAsync(Path.Combine(fixture.Active,"slot.sav")));
    }

    [Fact]
    public async Task Remote_advance_on_another_pc_blocks_the_generation_chain_without_overwriting_it()
    {
        var fixture=await CreateAsync("multi-pc-queued");var initial=Assert.IsType<RemoteCloudState>(await fixture.Remote.ReadStateAsync(fixture.GameId));foreach(var version in new[]{"A","B"}){Assert.True((await fixture.Engine.PrepareForPlayLocalAsync(fixture.GameId)).Success);await File.WriteAllTextAsync(Path.Combine(fixture.Active,"slot.sav"),version);var session=(await fixture.Repository.GetSaveSetAsync(fixture.GameId,fixture.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;Assert.True((await fixture.Engine.SealSessionForBackgroundAsync(fixture.GameId,session)).Success);}
        var other=Path.Combine(fixture.Paths.Root,"OtherPc");Directory.CreateDirectory(other);await File.WriteAllTextAsync(Path.Combine(other,"slot.sav"),"C");var codec=new SavePackageCodec();var operationId=Guid.NewGuid();var package=await codec.CreateAsync(other,Path.Combine(fixture.Paths.Root,"other.gshpack"),fixture.GameId,CloudIdentity.SaveSetId(fixture.GameId),Guid.NewGuid(),initial.CurrentCommitId,operationId);var commit=new RemoteCommit{CommitId=package.CommitId,ParentCommitId=initial.CurrentCommitId,PackageId=package.PackageId,PackageHash=package.PackageHash,ManifestHash=package.ManifestHash,GameId=fixture.GameId,SaveSetId=CloudIdentity.SaveSetId(fixture.GameId),DeviceId=Guid.NewGuid(),OperationId=operationId,FileCount=1,TotalBytes=1,CreatedUtc=DateTimeOffset.UtcNow};await fixture.Remote.PutPackageAsync(package);await fixture.Remote.PutCommitAsync(commit);await fixture.Remote.WriteStateAsync(new(){SchemaVersion=2,GameId=fixture.GameId,SaveSetId=CloudIdentity.SaveSetId(fixture.GameId),CurrentCommitId=commit.CommitId,CurrentPackageId=commit.PackageId,PreviousCommitId=initial.CurrentCommitId,PreviousPackageId=initial.CurrentPackageId,OperationId=operationId,Sequence=initial.Sequence+1,UpdatedUtc=DateTimeOffset.UtcNow});
        Assert.Contains(await fixture.Engine.ProcessRemoteQueueAsync(),value=>!value.Success&&value.State==CloudEngineState.Conflict);Assert.Equal(commit.CommitId,(await fixture.Remote.ReadStateAsync(fixture.GameId))!.CurrentCommitId);Assert.Equal("B",await File.ReadAllTextAsync(Path.Combine(fixture.Active,"slot.sav")));var queued=(await fixture.Repository.GetOperationsForGameAsync(fixture.GameId)).Where(value=>value.BackgroundGeneration&&value.GenerationSequence>1).OrderBy(value=>value.GenerationSequence).ToArray();/* generation 1 is the already-published initial protection */Assert.Equal(CloudOperationStage.Blocked,queued[0].Stage);Assert.NotEqual(CloudOperationStage.Completed,queued[1].Stage);Assert.Single(await fixture.Repository.GetOpenConflictsAsync(fixture.GameId));
    }

    [Fact]
    public async Task Transfer_center_projects_a_durable_interrupted_package_as_queue_not_error()
    {
        var fixture=await CreateAsync("transfer-projection");var games=new GameRepository(fixture.Database);await games.UpsertAsync(new Game{Id=fixture.GameId,Name="RDR2 fixture"});Assert.True((await fixture.Engine.PrepareForPlayLocalAsync(fixture.GameId)).Success);await File.WriteAllTextAsync(Path.Combine(fixture.Active,"slot.sav"),"queued");var session=(await fixture.Repository.GetSaveSetAsync(fixture.GameId,fixture.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;Assert.True((await fixture.Engine.SealSessionForBackgroundAsync(fixture.GameId,session)).Success);var operation=Assert.Single(await fixture.Repository.GetIncompleteOperationsAsync(),value=>value.BackgroundGeneration);operation.Stage=CloudOperationStage.Interrupted;operation.Error="network";await fixture.Repository.UpsertOperationAsync(operation);var center=new TransferCenterService();await center.RestorePendingAsync(fixture.Repository,games,fixture.Paths.CurrentDeviceId);var projected=Assert.Single(center.Current.Operations);Assert.Equal(TransferStage.Queued,projected.Stage);Assert.False(projected.IsError);
    }

    private async Task<Fixture> CreateAsync(string name,Guid? gameId=null)
    {
        var paths=new AppPaths(false,Path.Combine(root,name));paths.EnsureDirectories();var database=new SqliteDatabase(paths);await database.InitializeAsync();var repository=new CloudStateRepository(database);var game=gameId??Guid.NewGuid();var active=Path.Combine(paths.CloudGamesDirectory,game.ToString("N"),"ActiveSave");Directory.CreateDirectory(active);await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"seed");var set=new GameSaveSet{Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new SaveSource{SaveSetId=CloudIdentity.SaveSetId(game),OriginalPath=@"%APPDATA%\GSH-FinalFixture",ActivePath=active,Verified=true}]};await repository.UpsertSaveSetAsync(set);var remote=new FileImmutableCloudStore(Path.Combine(paths.Root,"Remote"),new SavePackageCodec());var fixture=new Fixture(paths,database,repository,remote,active,game,null!);fixture=fixture with{Engine=NewEngine(fixture)};var initial=await fixture.Engine.ProtectInitialAsync(game);Assert.True(initial.Success,initial.Message);return fixture;
    }

    private static ResilientCloudEngine NewEngine(Fixture fixture,ILogger<ResilientCloudEngine>? logger=null,ICloudFaultInjector? faults=null)=>new(fixture.Repository,new DurableCloudJournalStore(fixture.Paths),new StableSnapshotService(),new SavePackageCodec(),fixture.Remote,fixture.Paths,new AuditTrailService(fixture.Paths,fixture.Database),faults,logger:logger);
    private sealed record Fixture(AppPaths Paths,SqliteDatabase Database,CloudStateRepository Repository,FileImmutableCloudStore Remote,string Active,Guid GameId,ResilientCloudEngine Engine);
    private sealed class ThrowAt(CloudFaultPoint target):ICloudFaultInjector{private int thrown;public Task HitAsync(CloudFaultPoint point,Guid operationId,CancellationToken ct=default){if(point==target&&Interlocked.Exchange(ref thrown,1)==0)throw new IOException("fixture "+point);return Task.CompletedTask;}}
    private sealed class ThrowingLogger<T>:ILogger<T>{public IDisposable? BeginScope<TState>(TState state)where TState:notnull=>null;public bool IsEnabled(LogLevel logLevel)=>true;public void Log<TState>(LogLevel logLevel,EventId eventId,TState state,Exception? exception,Func<TState,Exception?,string> formatter)=>throw new IOException("logger fixture");}

    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}
}
