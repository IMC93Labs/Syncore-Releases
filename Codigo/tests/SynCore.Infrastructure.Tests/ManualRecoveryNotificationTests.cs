using Microsoft.Data.Sqlite;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ManualRecoveryNotificationTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"SynCore-backfill-notices-"+Guid.NewGuid());
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact]
    public async Task ThreeHealthCyclesKeepNoChangesSilentAndDoNotRetryAmbiguousCopies()
    {
        var unchanged=await Create("unchanged");var changed=await Create("changed");var failed=await Create("failed");
        unchanged.Store.Current=true;failed.Store.Failure=true;
        var errorStates=new List<TransferCenterSnapshot>();failed.Transfers.Changed+=(_,value)=>errorStates.Add(value);
        var workStates=new List<TransferCenterSnapshot>();changed.Transfers.Changed+=(_,value)=>workStates.Add(value);
        for(var cycle=0;cycle<3;cycle++)
        {
            if(cycle>0)failed.Clock.Advance(TimeSpan.FromMinutes(121));
            await File.WriteAllTextAsync(Path.Combine(changed.Active,"slot.sav"),"save-"+cycle);
            await changed.NewPackage();
            await unchanged.Engine.BackfillManualRecoveryAsync();
            await changed.Engine.BackfillManualRecoveryAsync();
            var before=errorStates.Count;
            await failed.Engine.BackfillManualRecoveryAsync();
            Assert.Empty(unchanged.Transfers.Current.Operations);Assert.Equal(0,unchanged.Store.Publications);
            Assert.Equal(cycle+1,changed.Store.Publications);
            Assert.Equal("save-"+cycle,changed.Store.LastPayload);
            Assert.Contains(workStates,value=>value.Operations.Any(operation=>operation.Stage==TransferStage.Uploading));
            Assert.DoesNotContain(workStates,value=>value.IsVisible);
            Assert.True(failed.Transfers.Current.HasError);
            Assert.True((await failed.Repository.GetSaveSetAsync(failed.Game,failed.Paths.CurrentDeviceId))!.ManualRecoveryPending);
            if(cycle>0)Assert.All(errorStates.Skip(before),value=>{Assert.True(value.HasError);Assert.DoesNotContain(value.Operations,operation=>operation.Stage==TransferStage.Preparing);});
            Assert.Equal(1,failed.Store.PublicationAttempts);
            Assert.Equal("save",await File.ReadAllTextAsync(Path.Combine(failed.Active,"slot.sav")));
        }
        // Verified recovery, not elapsed time, clears the error.
        failed.Store.Failure=false;failed.Store.Current=true;
        var restarted=failed.NewEngine();await restarted.RefreshManualRecoveryAsync(failed.Game);await restarted.BackfillManualRecoveryAsync();
        Assert.Empty(failed.Transfers.Current.Operations);
        Assert.False((await failed.Repository.GetSaveSetAsync(failed.Game,failed.Paths.CurrentDeviceId))!.ManualRecoveryPending);
    }

    [Fact]
    public async Task FailureBeforePreparationIsVisibleAndRetryDelayDoesNotClearIt()
    {
        var fixture=await Create("early-error");fixture.Store.ProbeFailure=true;
        await fixture.Engine.BackfillManualRecoveryAsync();
        var failure=Assert.Single(fixture.Transfers.Current.Operations);Assert.True(failure.IsOffline);
        await fixture.Engine.BackfillManualRecoveryAsync();
        Assert.Equal(failure,Assert.Single(fixture.Transfers.Current.Operations));
        Assert.Equal(0,fixture.Store.PublicationAttempts);
    }

    [Fact]
    public async Task CancelledRetryPreservesTheExistingVerifiedError()
    {
        var fixture=await Create("cancelled-retry");fixture.Store.Failure=true;fixture.Store.TransientFailure=true;
        await fixture.Engine.BackfillManualRecoveryAsync();
        var error=Assert.Single(fixture.Transfers.Current.Operations);
        fixture.Store.CancelPublication=true;fixture.Clock.Advance(TimeSpan.FromMinutes(3));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>fixture.NewEngine().BackfillManualRecoveryAsync());
        Assert.Equal(error,Assert.Single(fixture.Transfers.Current.Operations));
        Assert.True((await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!.ManualRecoveryPending);
    }

    [Theory] [InlineData(true)] [InlineData(false)]
    public async Task ImportedRemoteSetWithoutLocalSourcesVerifiesExistingAuxiliaryWithoutWriting(bool valid)
    {
        var f=await Create("remote-only-"+valid);var set=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;
        set.Sources.Clear();set.HasValidLocalCopy=false;set.ManualRecoveryPending=true;set.ManualRecoveryMessage="Sequence contains no elements";
        await f.Repository.UpsertSaveSetAsync(set);f.Store.Current=valid;f.Store.PortablePath=@"%DOCUMENTS%\Fictitious\Save";
        var updates=0;
        for(var i=0;i<3;i++){var engine=f.NewEngine();engine.RecoveryStateChanged+=ids=>{Assert.Contains(f.Game,ids);updates++;};await engine.BackfillManualRecoveryAsync();}
        Assert.Equal(valid?1:0,updates);
        var after=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;
        Assert.Equal(!valid,after.ManualRecoveryPending);Assert.Empty(after.Sources);Assert.False(after.HasValidLocalCopy);
        Assert.Equal(set.CurrentPackageId,after.CurrentPackageId);Assert.Equal(0,f.Store.PublicationAttempts);
        Assert.Equal("save",await File.ReadAllTextAsync(Path.Combine(f.Active,"slot.sav")));
        if(valid){Assert.Null(after.ManualRecoveryMessage);Assert.False(f.Transfers.Current.HasError);}
        else {Assert.DoesNotContain("Sequence contains",after.ManualRecoveryMessage);Assert.True(f.Transfers.Current.HasError);}
    }

    [Fact]
    public async Task PhysicalPcPureMetadataDoesNotAttemptOrAnnounceAnAuxiliaryRepair()
    {
        var f=await Create("pm");var set=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;
        set.State=CloudEngineState.Uninitialized;set.Sources.Clear();set.HasValidLocalCopy=false;set.HasLocalChanges=false;set.ManualRecoveryPending=false;
        await f.Repository.UpsertSaveSetAsync(set);f.Store.Failure=true;
        for(var i=0;i<3;i++)await f.NewEngine().BackfillManualRecoveryAsync();
        Assert.Equal(0,f.Store.PublicationAttempts);Assert.Empty(f.Transfers.Current.Operations);
        var after=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;Assert.False(after.ManualRecoveryPending);Assert.Empty(after.Sources);Assert.Equal(CloudEngineState.Uninitialized,after.State);
    }

    [Fact]
    public async Task PhysicalPcConfiguredSourceStillReportsAnInvalidAuxiliary()
    {
        var f=await Create("pi");f.Store.Failure=true;
        await f.Engine.BackfillManualRecoveryAsync();
        var pending=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;Assert.True(pending.ManualRecoveryPending);Assert.Contains("elementos no verificables",pending.ManualRecoveryMessage);Assert.Equal(1,f.Store.PublicationAttempts);Assert.True(f.Transfers.Current.HasError);
        Assert.Equal("save",await File.ReadAllTextAsync(Path.Combine(f.Active,"slot.sav")));
    }

    [Fact]
    public async Task PhysicalPcMetadataBecomingConfiguredIsRecheckedWithoutUserRetry()
    {
        var f=await Create("pc");var set=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;var sources=set.Sources;
        set.State=CloudEngineState.Uninitialized;set.Sources=[];set.HasValidLocalCopy=false;set.HasLocalChanges=false;set.ManualRecoveryPending=false;await f.Repository.UpsertSaveSetAsync(set);
        await f.Engine.BackfillManualRecoveryAsync();Assert.Equal(0,f.Store.PublicationAttempts);
        set=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;set.State=CloudEngineState.Synced;set.Sources=sources;set.HasValidLocalCopy=true;set.ManualRecoveryPending=true;await f.Repository.UpsertSaveSetAsync(set);
        await f.Store.WriteStateAsync(f.Store.State!);await f.Engine.BackfillManualRecoveryAsync();Assert.Equal(1,f.Store.PublicationAttempts);var after=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;Assert.True(!after.ManualRecoveryPending,after.ManualRecoveryMessage);Assert.False(f.Transfers.Current.HasError);
    }

    [Fact]
    public async Task ImportedRemoteSetWithoutVerifiedRouteRemainsPending()
    {
        var f=await Create("no-remote-route");var set=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;
        set.Sources.Clear();await f.Repository.UpsertSaveSetAsync(set);f.Store.Current=true;
        await f.Engine.BackfillManualRecoveryAsync();
        Assert.True((await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!.ManualRecoveryPending);
        Assert.Equal(0,f.Store.PublicationAttempts);
    }

    [Fact]
    public async Task RestartedImportedSetReusesActualVerifiedFileStoreManifestWithoutPublishingAgain()
    {
        var f=await Create("m");await f.Store.WriteStateAsync(f.Store.State!);await f.Engine.BackfillManualRecoveryAsync();Assert.True(f.Store.Publications==1,(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!.ManualRecoveryMessage);
        var set=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;
        set.Sources.Clear();set.HasValidLocalCopy=false;set.ManualRecoveryPending=true;set.ManualRecoveryMessage="Sequence contains no elements";await f.Repository.UpsertSaveSetAsync(set);f.Store.VerifyRealAux=true;
        await f.NewEngine().BackfillManualRecoveryAsync();
        var after=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;
        Assert.True(!after.ManualRecoveryPending,after.ManualRecoveryMessage);Assert.Empty(after.Sources);Assert.False(after.HasValidLocalCopy);
        Assert.Equal(1,f.Store.Publications);Assert.Equal("save",await File.ReadAllTextAsync(Path.Combine(f.Active,"slot.sav")));
    }

    private async Task<Fixture> Create(string name)
    {
        var paths=new AppPaths(true,explicitDataRoot:Path.Combine(root,name));var database=new SqliteDatabase(paths);await database.InitializeAsync();
        var repository=new CloudStateRepository(database);var game=Guid.NewGuid();var active=Directory.CreateDirectory(Path.Combine(paths.Root,"Active")).FullName;
        await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"save");
        var transfers=new TransferCenterService();var store=new Store(new FileImmutableCloudStore(Path.Combine(paths.Root,"Remote"),new SavePackageCodec()),transfers);
        var fixture=new Fixture(paths,database,repository,game,active,transfers,store);await fixture.NewPackage();fixture.Engine=fixture.NewEngine();return fixture;
    }

    [Fact] public async Task MissingRemoteHeadNeverClearsPendingOrAnnouncesSuccess()
    {
        var f=await Create("missing-head");f.Store.State=null;await f.Engine.BackfillManualRecoveryAsync();
        Assert.True((await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!.ManualRecoveryPending);
        Assert.True(f.Transfers.Current.HasError);Assert.Equal(0,f.Store.Publications);
        await f.Engine.ProcessDeferredHistoryAuditsAsync();Assert.Equal(2,f.Transfers.Current.Operations.Count);Assert.All(f.Transfers.Current.Operations,value=>Assert.True(value.IsError));
    }

    [Fact] public async Task PublicationWithoutReadbackConfirmationRemainsPending()
    {
        var f=await Create("no-confirmation");f.Store.SuppressConfirmation=true;await f.Engine.BackfillManualRecoveryAsync();
        Assert.True((await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!.ManualRecoveryPending);
        Assert.False(f.Transfers.Current.JustCompleted);Assert.True(Assert.Single(f.Transfers.Current.Operations).IsOffline);Assert.Equal(1,f.Store.Publications);
        Assert.Equal("save",await File.ReadAllTextAsync(Path.Combine(f.Active,"slot.sav")));
    }

    [Fact] public async Task StalledAuxiliaryProbeIsCancelledByExistingWatchdogWithoutFalseSuccess()
    {
        var f=await Create("stalled-probe");f.Store.StallProbe=true;
        var engine=f.NewEngine(new(TimeSpan.FromMilliseconds(80)));await engine.BackfillManualRecoveryAsync();
        Assert.True((await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!.ManualRecoveryPending);Assert.False(f.Transfers.Current.JustCompleted);Assert.Equal(0,f.Store.Publications);
    }

    [Fact] public async Task RestartRestoresAttentionWithoutRepeatingRemoteRepair()
    {
        var f=await Create("restart-attention");f.Store.Failure=true;await f.Engine.BackfillManualRecoveryAsync();
        var error=Assert.Single(f.Transfers.Current.Operations);f.Transfers.Clear(error.OperationId);await f.NewEngine().BackfillManualRecoveryAsync();
        Assert.True(f.Transfers.Current.HasError);Assert.Equal(1,f.Store.PublicationAttempts);
    }

    [Fact] public async Task FailedHistoryAuditIsVisibleAndDoesNotRetryEveryHealthCycle()
    {
        var f=await Create("history-error");await f.Engine.ProcessDeferredHistoryAuditsAsync();
        Assert.True(f.Transfers.Current.HasError);Assert.False(f.Transfers.Current.JustCompleted);
        var changes=0;f.Transfers.Changed+=(_,_)=>changes++;await f.Engine.ProcessDeferredHistoryAuditsAsync();Assert.Equal(0,changes);
        Assert.Equal("save",await File.ReadAllTextAsync(Path.Combine(f.Active,"slot.sav")));
    }

    [Theory]
    [InlineData("game-a")] [InlineData("game-b")] [InlineData("game-c")]
    public async Task Legacy_terminal_CAS_journal_is_reconciled_with_verified_completed_HEAD(string name)
    {
        var f=await Create(name);var set=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;
        f.Store.State!.HistoryAuditState=HistoryAuditStage.Completed;f.Store.State.HistoryAuditedThrough=set.CurrentCommitId;f.Store.State.HistoryAuditTarget=set.CurrentCommitId;
        var key="history:"+f.Game;var retry=new CloudRepairRetryJournal(Path.Combine(f.Paths.CloudJournalDirectory,"repair-retries"),f.Clock);
        await retry.FailedAsync(key,set.CurrentCommitId!,new GoogleDriveApiException(SaveSyncErrorCode.GenerationMismatch,"El estado remoto cambió desde la lectura original; no se sobrescribirá.",System.Net.HttpStatusCode.PreconditionFailed));
        Assert.True((await retry.ReadAsync(key))!.RequiresAttention);
        for(var i=0;i<3;i++)
        {
            var results=await f.NewEngine().ProcessDeferredHistoryAuditsAsync();Assert.Equal(HistoryAuditStage.Completed,Assert.Single(results).State);
            Assert.Null(await retry.ReadAsync(key));Assert.False(f.Transfers.Current.HasError);
        }
        Assert.Equal("save",await File.ReadAllTextAsync(Path.Combine(f.Active,"slot.sav")));Assert.Equal(0,f.Store.Publications);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task History_audit_waits_for_the_existing_remote_publication_lock(bool retention)
    {
        var f=await Create("publication-lock");var set=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;
        f.Store.State!.HistoryAuditState=HistoryAuditStage.Completed;f.Store.State.HistoryAuditedThrough=set.CurrentCommitId;
        Directory.CreateDirectory(f.Paths.CloudLockDirectory);
        var path=Path.Combine(f.Paths.CloudLockDirectory,set.Id.ToString("N")+".remote.lock");
        var owner=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
        Task work=retention?f.NewEngine().ProcessRetentionGcAsync():f.NewEngine().ProcessDeferredHistoryAuditsAsync();
        try{await Task.Delay(300);Assert.Equal(0,f.Store.StateReads);Assert.False(work.IsCompleted);}
        finally{owner.Dispose();File.Delete(path);await work.WaitAsync(TimeSpan.FromSeconds(5));}
        Assert.True(f.Store.StateReads>0);Assert.False(f.Transfers.Current.HasError);
    }

    private sealed class Fixture(AppPaths paths,SqliteDatabase database,CloudStateRepository repository,Guid game,string active,TransferCenterService transfers,Store store)
    {
        public AppPaths Paths=>paths;public CloudStateRepository Repository=>repository;public Guid Game=>game;public string Active=>active;public TransferCenterService Transfers=>transfers;public Store Store=>store;
        public RepairTestClock Clock{get;}=new();
        public ResilientCloudEngine Engine{get;set;}=null!;
        public ResilientCloudEngine NewEngine(CloudOperationWatchdogTiming? timing=null)=>new(repository,new DurableCloudJournalStore(paths),new StableSnapshotService(),new SavePackageCodec(),store,paths,new AuditTrailService(paths,database),transfers:transfers,repairClock:Clock,watchdogTiming:timing);
        public async Task NewPackage()
        {
            var package=await new SavePackageCodec().CreateAsync(active,Path.Combine(paths.CloudPackageDirectory,Guid.NewGuid()+".gshpack"),game,CloudIdentity.SaveSetId(game),paths.CurrentDeviceId,null,Guid.NewGuid());
            await repository.UpsertPackageAsync(package);
            var set=await repository.GetSaveSetAsync(game,paths.CurrentDeviceId)??new GameSaveSet{Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.Synced,HasValidLocalCopy=true,ResilientActivationVerified=true,Sources=[new SaveSource{SaveSetId=CloudIdentity.SaveSetId(game),OriginalPath=active,ActivePath=active,Verified=true}]};
            set.CurrentPackageId=package.PackageId;set.CurrentCommitId=package.CommitId;await repository.UpsertSaveSetAsync(set);
            store.State=new(){GameId=game,SaveSetId=set.Id,CurrentPackageId=package.PackageId,CurrentCommitId=package.CommitId};store.Current=false;
        }
    }

    private sealed class Store(FileImmutableCloudStore inner,TransferCenterService transfers):IImmutableCloudStore,IRetentionGcStore
    {
        public Task<IReadOnlyList<ArchivedPackageCandidate>> ListArchivedPackagesAsync(Guid gameId,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<ArchivedPackageCandidate>>([]);
        public Task<bool> DeleteArchivedPackageAsync(Guid gameId,ArchivedPackageCandidate candidate,CancellationToken ct=default)=>throw new InvalidOperationException("No deletes in this fixture");
        public RemoteCloudState? State;public bool Current,Failure,ProbeFailure,CancelPublication,TransientFailure,SuppressConfirmation,StallProbe;public int Publications,PublicationAttempts;public string? LastPayload;
        public string? PortablePath;
        public Task<string?> ReadManualRecoveryPortablePathAsync(Guid gameId,Guid saveSetId,string currentPackageId,CancellationToken ct=default)=>PortablePath is not null?Task.FromResult<string?>(PortablePath):inner.ReadManualRecoveryPortablePathAsync(gameId,saveSetId,currentPackageId,ct);
        public bool VerifyRealAux;
        public int StateReads;
        public Task<RemoteCloudState?> ReadStateAsync(Guid gameId,CancellationToken ct=default){Interlocked.Increment(ref StateReads);return Task.FromResult(State);}
        public async Task<bool> IsManualRecoveryCurrentAsync(Guid gameId,string currentPackageId,string? previousPackageId,string? portablePath=null,CancellationToken ct=default){if(StallProbe)await Task.Delay(Timeout.Infinite,ct);if(ProbeFailure)throw new IOException("Error de lectura");return VerifyRealAux?await inner.IsManualRecoveryCurrentAsync(gameId,currentPackageId,previousPackageId,portablePath,ct):Current;}
        public async Task PublishManualRecoveryAsync(ManualRecoverySnapshot snapshot,CancellationToken ct=default)
        {
            PublicationAttempts++;
            if(CancelPublication)throw new OperationCanceledException(ct);
            await Task.Delay(1150,ct); // Crosses the existing notification delay, including on failure.
            if(Failure&&TransientFailure)throw new IOException("temporary network error");
            if(Failure)throw new InvalidDataException("La recuperación manual existente contiene elementos no verificables; se conserva.");
            transfers.Report(snapshot.TransferOperationId!.Value,TransferStage.Uploading);
            await Task.Delay(1150,ct);await inner.PublishManualRecoveryAsync(snapshot,ct);LastPayload=await File.ReadAllTextAsync(Path.Combine(snapshot.CurrentSource,"slot.sav"),ct);Publications++;Current=!SuppressConfirmation;
        }
        public Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid gameId,CancellationToken ct=default)=>inner.ListCommitsAsync(gameId,ct);public Task PutPackageAsync(SavePackageRecord package,CancellationToken ct=default)=>inner.PutPackageAsync(package,ct);public Task<Stream> OpenPackageAsync(Guid gameId,string packageId,CancellationToken ct=default)=>inner.OpenPackageAsync(gameId,packageId,ct);public Task PutCommitAsync(RemoteCommit commit,CancellationToken ct=default)=>inner.PutCommitAsync(commit,ct);public Task WriteStateAsync(RemoteCloudState state,CancellationToken ct=default)=>inner.WriteStateAsync(state,ct);public Task<SessionLease?> ReadLeaseAsync(Guid gameId,CancellationToken ct=default)=>inner.ReadLeaseAsync(gameId,ct);public Task WriteLeaseAsync(SessionLease lease,CancellationToken ct=default)=>inner.WriteLeaseAsync(lease,ct);public Task<IReadOnlyList<string>> CollectGarbageAsync(Guid gameId,IReadOnlySet<string> retainedPackageIds,DateTimeOffset olderThan,CancellationToken ct=default)=>inner.CollectGarbageAsync(gameId,retainedPackageIds,olderThan,ct);
    }
}
