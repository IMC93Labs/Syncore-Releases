using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

// No credentials, real Drive, real game processes or production profile.
public sealed class CloudReliabilityPerformanceTests:IDisposable
{
    [Theory]
    [InlineData(false,null)] [InlineData(true,null)]
    [InlineData(true,"hash")] [InlineData(true,"missing")] [InlineData(true,"auth")]
    public async Task ObserveRecoveryAfterSixConsecutiveOfflineFailures(bool legacy,string? unsafeCase)
    {
        var game=Guid.NewGuid();var r=await Remote(game,"six-offline-store");var a=await Create("six-offline-A",game,r.Store);var clock=new RepairTestClock();
        a=a with{Engine=new(a.Repo,new(a.Paths),new(),new(),r.Store,a.Paths,new AuditTrailService(a.Paths,a.Db),repairClock:clock)};
        Assert.True((await a.Engine.PrepareForPlayAsync(game)).Success);await Finish(a,game);Assert.True((await a.Engine.PrepareForPlayAsync(game)).Success);
        await File.WriteAllTextAsync(Path.Combine(a.Active,"slot.sav"),"preserve-offline-progress");var set=(await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!;Assert.True((await a.Engine.SealSessionForBackgroundAsync(game,set.ActiveSessionId!.Value)).Success);
        r.Meter.Inner.Offline=true;
        for(var i=0;i<6;i++){await a.Engine.ProcessRemoteQueueAsync();clock.Advance(TimeSpan.FromMinutes(121));}
        if(legacy)
        {
            var operation=Assert.Single(await a.Repo.GetIncompleteOperationsAsync());var key="queue:"+operation.OperationId;
            var file=Path.Combine(a.Paths.CloudJournalDirectory,"repair-retries",Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)))+".json");
            var old=JsonSerializer.Deserialize<CloudRepairRetryJournal.Entry>(await File.ReadAllTextAsync(file))!;
            await File.WriteAllTextAsync(file,JsonSerializer.Serialize(old with{RequiresAttention=true,Retryable=null}));
        }
        var pendingBefore=(await a.Repo.GetIncompleteOperationsAsync()).Count;r.Meter.Inner.Offline=false;clock.Advance(TimeSpan.FromDays(1));
        var protectedState=(await r.Store.ReadStateAsync(game))!;
        if(unsafeCase=="hash"){var op=Assert.Single(await a.Repo.GetIncompleteOperationsAsync());await File.WriteAllTextAsync(Path.Combine(a.Paths.CloudPackageDirectory,op.OperationId.ToString("N")+".gshpack"),"corrupt-probe");}
        if(unsafeCase=="missing")foreach(var item in r.Meter.Inner.Items.Where(i=>i.AppProperties.GetValueOrDefault("gshType")=="cloud-state").ToArray())await r.Meter.Inner.DeleteAsync(item.Id);
        if(unsafeCase=="auth")r.Meter.AlwaysError=new GoogleDriveApiException(SaveSyncErrorCode.AccessRevoked,"revoked",System.Net.HttpStatusCode.Forbidden);
        var restarted=EngineTestExtensions.WithShortLease(new ResilientCloudEngine(a.Repo,new(a.Paths),new(),new(),r.Store,a.Paths,new AuditTrailService(a.Paths,a.Db),repairClock:clock));
        r.Meter.Reset();await restarted.RecoverAsync();await restarted.ProcessRemoteQueueAsync();var pendingAfter=(await a.Repo.GetIncompleteOperationsAsync()).Count;set=(await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!;
        Assert.Equal("preserve-offline-progress",await File.ReadAllTextAsync(Path.Combine(a.Active,"slot.sav")));if(pendingAfter>0){Assert.True(set.HasLocalChanges);Assert.NotEqual(CloudEngineState.Synced,set.State);}
        var output=Environment.GetEnvironmentVariable("SYNCORE_CLOUD_LAB_OUTPUT");if(!string.IsNullOrWhiteSpace(output)){Directory.CreateDirectory(output);await File.WriteAllTextAsync(Path.Combine(output,(legacy?"legacy-":"")+(unsafeCase is null?"":unsafeCase+"-")+"six-offline-recovery-policy.json"),JsonSerializer.Serialize(new{Failures=6,Legacy=legacy,Case=unsafeCase??"safe",ClockSimulated=true,NetworkSimulated=true,PendingBefore=pendingBefore,PendingAfter=pendingAfter,RecoveredAutomatically=pendingAfter==0,LocalPreserved=true,QueueAndStateAgree=true,RecoveryApiCalls=r.Meter.Calls},new JsonSerializerOptions{WriteIndented=true}));}
        if(unsafeCase is null)Assert.True(pendingAfter==0,"La cola no recupera automáticamente una indisponibilidad temporal tras seis fallos, ni con conexión y reinicio.");
        else{Assert.Equal(1,pendingAfter);var calls=r.Meter.Calls;await restarted.ProcessRemoteQueueAsync();Assert.Equal(calls,r.Meter.Calls);r.Meter.AlwaysError=null;if(unsafeCase!="missing")Assert.Equal(protectedState.CurrentCommitId,(await r.Store.ReadStateAsync(game))!.CurrentCommitId);else Assert.Null(await r.Store.ReadStateAsync(game));}
    }

    [Fact]
    public async Task AuxiliaryPendingIsVisibleUntilVerifiedAndStaleConfirmationCannotClearNewGeneration()
    {
        var game=Guid.NewGuid();var r=await Remote(game,"auxiliary-state-store");var a=await Create("auxiliary-state-A",game,r.Store);var transfers=new TransferCenterService();
        a=a with{Engine=new(a.Repo,new(a.Paths),new(),new(),r.Store,a.Paths,new AuditTrailService(a.Paths,a.Db),transfers:transfers)};
        Assert.True((await a.Engine.ProtectInitialAsync(game)).Success);var initial=(await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!;
        Assert.True(initial.ManualRecoveryPending);Assert.True(transfers.Current.HasBlockingWork);Assert.NotEqual("Todo sincronizado",transfers.Current.GlobalStatus);
        await a.Engine.BackfillManualRecoveryAsync();var verified=(await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!;Assert.False(verified.ManualRecoveryPending);Assert.False(transfers.Current.HasBlockingWork);
        var newer=(await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!;newer.CurrentPackageId="new-generation";newer.ManualRecoveryPending=true;await a.Repo.UpsertSaveSetAsync(newer);
        var confirm=typeof(ResilientCloudEngine).GetMethod("RecordVerifiedManualRecoveryAsync",BindingFlags.Instance|BindingFlags.NonPublic)!;
        Assert.False(await (Task<bool>)confirm.Invoke(a.Engine,[verified,await r.Store.ReadStateAsync(game),CancellationToken.None])!);Assert.True((await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!.ManualRecoveryPending);
    }

    [Fact]
    public async Task AuxiliaryCanConfirmNewerRemoteGenerationWithoutRestoringOverOlderLocalSave()
    {
        var game=Guid.NewGuid();var r=await Remote(game,"remote-auxiliary-store");var a=await Create("remote-auxiliary-A",game,r.Store);var b=await Create("remote-auxiliary-B",game,r.Store);
        Assert.True((await a.Engine.ProtectInitialAsync(game)).Success);await a.Engine.BackfillManualRecoveryAsync();
        var original=(await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!;
        Assert.True((await b.Engine.PrepareForPlayAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(b.Active,"slot.sav"),"remote-generation");await Finish(b,game);
        var pending=(await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!;pending.ManualRecoveryPending=true;await a.Repo.UpsertSaveSetAsync(pending);
        await a.Engine.BackfillManualRecoveryAsync();var final=(await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!;
        Assert.False(final.ManualRecoveryPending);Assert.Equal(original.CurrentPackageId,final.CurrentPackageId);Assert.Equal("seed",await File.ReadAllTextAsync(Path.Combine(a.Active,"slot.sav")));
        var state=(await r.Store.ReadStateAsync(game))!;Assert.True(await r.Store.IsManualRecoveryCurrentAsync(game,state.CurrentPackageId!,state.PreviousPackageId,ManualRecoveryDestination.Normalize(a.Active)));
    }

    [Fact]
    public async Task BackfillRetriesAfterConcurrentLocalRevisionInsteadOfKeepingRunningMarker()
    {
        var game=Guid.NewGuid();var r=await Remote(game,"auxiliary-race-store");var a=await Create("auxiliary-race-A",game,r.Store);
        Assert.True((await a.Engine.ProtectInitialAsync(game)).Success);
        r.Meter.BeforeRequest=async()=>{r.Meter.BeforeRequest=null;var set=(await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!;set.ManualRecoveryPending=true;set.ManualRecoveryMessage="newer revision";await a.Repo.UpsertSaveSetAsync(set);};
        await a.Engine.BackfillManualRecoveryAsync();Assert.True((await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!.ManualRecoveryPending);
        await a.Engine.BackfillManualRecoveryAsync();Assert.False((await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!.ManualRecoveryPending);
    }

    [Fact]
    public async Task SnapshotFailureRemainsVisibleWhileUnchangedDetectionIsSilent()
    {
        var game=Guid.NewGuid();var r=await Remote(game,"snapshot-error-store");var a=await Create("snapshot-error-A",game,r.Store);var transfers=new TransferCenterService();
        a=a with{Engine=new(a.Repo,new(a.Paths),new(),new(),r.Store,a.Paths,new AuditTrailService(a.Paths,a.Db),new StopAt(CloudFaultPoint.BeforeSnapshot),transfers:transfers)};
        Assert.True((await a.Engine.PrepareForPlayAsync(game)).Success);var set=(await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!;Assert.False((await a.Engine.CompleteSessionAsync(game,set.ActiveSessionId!.Value)).Success);
        Assert.True(transfers.Current.HasError);Assert.True(transfers.Current.IsVisible);
    }
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-cloud-lab-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
    private sealed record Device(AppPaths Paths,SqliteDatabase Db,CloudStateRepository Repo,ResilientCloudEngine Engine,string Active);
    private async Task<Device> Create(string name,Guid game,IImmutableCloudStore store)
    {
        var paths=new AppPaths(false,Path.Combine(root,name),deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();
        var db=new SqliteDatabase(paths);await db.InitializeAsync();var repo=new CloudStateRepository(db);
        var active=Directory.CreateDirectory(Path.Combine(paths.Root,"active")).FullName;
        await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"seed");
        await repo.UpsertSaveSetAsync(new(){Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=paths.CurrentDeviceId,HasValidLocalCopy=true,State=CloudEngineState.LocalReady,Sources=[new(){SaveSetId=CloudIdentity.SaveSetId(game),OriginalPath=active,ActivePath=active,Verified=true}]});
        return new(paths,db,repo,EngineTestExtensions.WithShortLease(new ResilientCloudEngine(repo,new(paths),new(),new(),store,paths,new AuditTrailService(paths,db))),active);
    }
    private static async Task Finish(Device d,Guid game)
    {
        var set=(await d.Repo.GetSaveSetAsync(game,d.Paths.CurrentDeviceId))!;
        var result=await d.Engine.CompleteSessionAsync(game,set.ActiveSessionId!.Value);Assert.True(result.Success,result.Message);
    }
    private async Task<(IGoogleDriveApi Api,ApiMeter Meter,GoogleDriveImmutableCloudStore Store,MemoryCredentialStore Credentials)> Remote(Guid game,string name)
    {
        var api=DispatchProxy.Create<IGoogleDriveApi,ApiMeter>();var meter=(ApiMeter)(object)api;meter.Inner=new FakeGoogleDriveApi();
        var folders=new List<string>();foreach(var folder in new[]{"data","state","commits","recovery","saves"})folders.Add((await api.CreateFolderAsync("synthetic",folder,new Dictionary<string,string>())).Id);
        var credentials=new MemoryCredentialStore();await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId="synthetic"});
        var store=new GoogleDriveImmutableCloudStore(api,credentials,new(),new AppPaths(false,Path.Combine(root,name)));
        var field=typeof(GoogleDriveImmutableCloudStore).GetField("cache",BindingFlags.NonPublic|BindingFlags.Instance)!;
        ((IDictionary)field.GetValue(store)!)[game]=Activator.CreateInstance(field.FieldType.GetGenericArguments()[1],folders.Cast<object>().ToArray())!;
        return(api,meter,store,credentials);
    }

    [Fact] public async Task ReauthorizationAutomaticallyVerifiesAuxiliaryAndClearsOnlyItsPendingFailure()
    {
        var game=Guid.NewGuid();var r=await Remote(game,"reauthorize-store");var a=await Create("reauthorize-A",game,r.Store);
        Assert.True((await a.Engine.PrepareForPlayAsync(game)).Success);await Finish(a,game);
        var transfers=new TransferCenterService();var engine=EngineTestExtensions.WithShortLease(new ResilientCloudEngine(a.Repo,new(a.Paths),new(),new(),r.Store,a.Paths,new AuditTrailService(a.Paths,a.Db),transfers:transfers));
        r.Meter.Inner.Offline=true;await engine.BackfillManualRecoveryAsync();
        Assert.True((await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!.ManualRecoveryPending);Assert.True(transfers.Current.HasBlockingWork);
        var credential=(await r.Credentials.LoadCredentialAsync())!;await r.Credentials.DeleteCredentialAsync();r.Meter.Reset();
        await File.WriteAllTextAsync(Path.Combine(a.Active,"slot.sav"),"unpublished-local-progress");
        await engine.BackfillManualRecoveryAsync();Assert.Equal(0,r.Meter.Calls);Assert.True(transfers.Current.HasBlockingWork);
        r.Meter.Inner.Offline=false;credential.AuthorizedUtc=credential.AuthorizedUtc.AddMinutes(1);await r.Credentials.SaveCredentialAsync(credential);
        await engine.BackfillManualRecoveryAsync();
        Assert.False((await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!.ManualRecoveryPending);Assert.False(transfers.Current.HasBlockingWork);
        Assert.Equal("unpublished-local-progress",await File.ReadAllTextAsync(Path.Combine(a.Active,"slot.sav")));
        var calls=r.Meter.Calls;await engine.BackfillManualRecoveryAsync();Assert.Equal(calls,r.Meter.Calls);
    }

    [Fact] public async Task DisconnectedBackgroundCyclesPreserveLocalChangesAndReconnectUsesExistingConflictProtection()
    {
        var game=Guid.NewGuid();var r=await Remote(game,"reconnect-store");var a=await Create("reconnect-A",game,r.Store);var b=await Create("reconnect-B",game,r.Store);
        Assert.True((await a.Engine.PrepareForPlayAsync(game)).Success);await Finish(a,game);
        Assert.True((await b.Engine.PrepareForPlayAsync(game)).Success);await Finish(b,game);
        var credential=(await r.Credentials.LoadCredentialAsync())!;await r.Credentials.DeleteCredentialAsync();
        await File.WriteAllTextAsync(Path.Combine(a.Active,"slot.sav"),"local-offline-progress");
        var before=await File.ReadAllBytesAsync(Path.Combine(a.Active,"slot.sav"));r.Meter.Reset();
        for(var i=0;i<3;i++)
        {
            var engine=EngineTestExtensions.WithShortLease(new ResilientCloudEngine(a.Repo,new(a.Paths),new(),new(),r.Store,a.Paths,new AuditTrailService(a.Paths,a.Db)));
            Assert.Empty(await engine.ProcessRemoteQueueAsync());await engine.BackfillManualRecoveryAsync();Assert.Empty(await engine.ProcessDeferredHistoryAuditsAsync());Assert.Empty(await engine.ProcessRetentionGcAsync());
        }
        Assert.Equal(0,r.Meter.Calls);Assert.Equal(before,await File.ReadAllBytesAsync(Path.Combine(a.Active,"slot.sav")));
        await r.Credentials.SaveCredentialAsync(credential);
        Assert.True((await b.Engine.PrepareForPlayAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(b.Active,"slot.sav"),"remote-other-PC-progress");await Finish(b,game);
        var result=await a.Engine.PrepareForPlayAsync(game);Assert.Equal(CloudEngineState.Conflict,result.State);
        Assert.Equal(before,await File.ReadAllBytesAsync(Path.Combine(a.Active,"slot.sav")));Assert.NotEmpty(await a.Repo.GetOpenConflictsAsync(game));
        await a.Engine.BackfillManualRecoveryAsync();Assert.Equal(before,await File.ReadAllBytesAsync(Path.Combine(a.Active,"slot.sav")));
    }

    [Theory]
    [InlineData("small",32,4096,false)]
    [InlineData("large",1,8*1024*1024,false)]
    [InlineData("compressible",1,8*1024*1024,true)]
    public async Task MeasureSameTwoPcFlow(string dataset,int count,int size,bool compressible)
    {
        var rows=new List<object>();
        for(var repeat=0;repeat<3;repeat++)
        {
            var game=Guid.NewGuid();var remote=await Remote(game,dataset+repeat+"-store");
            var a=await Create(dataset+repeat+"-A",game,remote.Store);var b=await Create(dataset+repeat+"-B",game,remote.Store);
            var rng=new Random(21012);for(var i=0;i<count;i++){var bytes=new byte[size];if(!compressible)rng.NextBytes(bytes);await File.WriteAllBytesAsync(Path.Combine(a.Active,$"save-{i:D3}.bin"),bytes);}
            Assert.True((await a.Engine.PrepareForPlayAsync(game)).Success);await Finish(a,game);
            remote.Meter.Reset();var timer=Stopwatch.StartNew();
            Assert.True((await b.Engine.PrepareForPlayAsync(game)).Success);var firstPullMs=timer.Elapsed.TotalMilliseconds;await Finish(b,game);
            var firstPull=remote.Meter.Snapshot();
            Assert.True((await b.Engine.PrepareForPlayAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(b.Active,"slot.sav"),"B-version-2");
            remote.Meter.Reset();timer.Restart();await Finish(b,game);var publishMs=timer.Elapsed.TotalMilliseconds;var publication=remote.Meter.Snapshot();
            // A retains the previous verified package. Restart the engine before pulling.
            var restarted=EngineTestExtensions.WithShortLease(new ResilientCloudEngine(a.Repo,new(a.Paths),new(),new(),remote.Store,a.Paths,new AuditTrailService(a.Paths,a.Db)));
            remote.Meter.Reset();timer.Restart();Assert.True((await restarted.PrepareForPlayAsync(game)).Success);var pullMs=timer.Elapsed.TotalMilliseconds;var nextPull=remote.Meter.Snapshot();
            Assert.Equal("B-version-2",await File.ReadAllTextAsync(Path.Combine(a.Active,"slot.sav")));
            Assert.Equal(await new StableSnapshotService().CalculateContentHashAsync(b.Active),await new StableSnapshotService().CalculateContentHashAsync(a.Active));
            await Finish(a with{Engine=restarted},game);
            rows.Add(new{dataset,repeat,count,size,compressible,simulatedApiLatencyMs=5,firstPullMs,firstPull,publishMs,publication,pullMs,nextPull,totalMeasuredMs=firstPullMs+publishMs+pullMs});
        }
        var output=Environment.GetEnvironmentVariable("SYNCORE_CLOUD_LAB_OUTPUT");
        if(!string.IsNullOrWhiteSpace(output)){Directory.CreateDirectory(output);await File.WriteAllTextAsync(Path.Combine(output,dataset+".json"),JsonSerializer.Serialize(rows,new JsonSerializerOptions{WriteIndented=true}));}
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public async Task ExternalChangeWithoutRemoteAdvanceIsPublishedEvenIfNextSessionIsUnchanged(bool offline,bool pulled)
    {
        var game=Guid.NewGuid();var r=await Remote(game,"external-store");var a=await Create("external-A",game,r.Store);
        Assert.True((await a.Engine.PrepareForPlayAsync(game)).Success);await Finish(a,game);
        if(pulled){a=await Create("pulled-A",game,r.Store);Assert.True((await a.Engine.PrepareForPlayAsync(game)).Success);await Finish(a,game);}
        var before=(await r.Store.ReadStateAsync(game))!;
        await File.WriteAllTextAsync(Path.Combine(a.Active,"slot.sav"),"external-progress");
        r.Meter.Inner.Offline=offline;
        Assert.True((await a.Engine.PrepareForPlayAsync(game)).Success);await Finish(a,game);
        r.Meter.Inner.Offline=false;
        if(offline)await a.Engine.RecoverAsync();
        var after=(await r.Store.ReadStateAsync(game))!;Assert.NotEqual(before.CurrentCommitId,after.CurrentCommitId);
        var b=await Create("external-B",game,r.Store);Assert.True((await b.Engine.PrepareForPlayAsync(game)).Success);
        Assert.Equal("external-progress",await File.ReadAllTextAsync(Path.Combine(b.Active,"slot.sav")));
    }

    [Theory]
    [InlineData(CloudFaultPoint.DuringDownload,true)]
    [InlineData(CloudFaultPoint.BeforeLocalSwap,true)]
    [InlineData(CloudFaultPoint.DuringDownload,false)]
    [InlineData(CloudFaultPoint.BeforeLocalSwap,false)]
    [InlineData(CloudFaultPoint.AfterLocalSwap,true)]
    [InlineData(CloudFaultPoint.AfterLocalSwap,false)]
    public async Task RestartCannotReplaceExternalChangeAfterInterruptedDownload(CloudFaultPoint fault,bool changed)
    {
        var game=Guid.NewGuid();var r=await Remote(game,"restart-store");var a=await Create("restart-A",game,r.Store);var b=await Create("restart-B",game,r.Store);
        Assert.True((await a.Engine.PrepareForPlayAsync(game)).Success);await Finish(a,game);
        Assert.True((await b.Engine.PrepareForPlayAsync(game)).Success);await Finish(b,game);
        Assert.True((await a.Engine.PrepareForPlayAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(a.Active,"slot.sav"),"remote-progress-20");await Finish(a,game);
        var failing=EngineTestExtensions.WithShortLease(new ResilientCloudEngine(b.Repo,new(b.Paths),new(),new(),r.Store,b.Paths,new AuditTrailService(b.Paths,b.Db),new StopAt(fault)));
        Assert.False((await failing.PrepareForPlayAsync(game)).Success);
        if(changed)await File.WriteAllTextAsync(Path.Combine(b.Active,"slot.sav"),"external-progress-90");
        var restarted=EngineTestExtensions.WithShortLease(new ResilientCloudEngine(b.Repo,new(b.Paths),new(),new(),r.Store,b.Paths,new AuditTrailService(b.Paths,b.Db)));
        await restarted.RecoverAsync();
        Assert.Equal(changed?"external-progress-90":"remote-progress-20",await File.ReadAllTextAsync(Path.Combine(b.Active,"slot.sav")));
        var set=(await b.Repo.GetSaveSetAsync(game,b.Paths.CurrentDeviceId))!;
        if(changed)
        {
            Assert.NotEqual(CloudEngineState.Synced,set.State);
            var history=new ProtectedSaveHistoryStore(Path.Combine(b.Paths.Root,"ProtectedSaveHistory"),new());var versions=await history.ListAsync(game);Assert.True(versions.Count>=3);
            await restarted.RecoverAsync();Assert.Equal(versions.Count,(await history.ListAsync(game)).Count);
            Assert.Equal("external-progress-90",await File.ReadAllTextAsync(Path.Combine(b.Active,"slot.sav")));
            Assert.False((await restarted.PrepareForPlayAsync(game)).Success);
        }
        else{Assert.Equal(CloudEngineState.Synced,set.State);Assert.Empty(await new DurableCloudJournalStore(b.Paths).ReadLocalAppliesAsync());}
        // Independent games must remain usable while this choice is protected.
        var other=Guid.NewGuid();var c=await Create("independent",other,(await Remote(other,"independent-store")).Store);
        Assert.True((await c.Engine.PrepareForPlayAsync(other)).Success);
    }

    private sealed class StopAt(CloudFaultPoint target):ICloudFaultInjector
    {
        public Task HitAsync(CloudFaultPoint point,Guid operation,CancellationToken ct=default)=>point==target?Task.FromException(new IOException("Interrupted at "+point)):Task.CompletedTask;
    }

    [Fact]
    public async Task HistoricalRestoreCannotReportAuxiliaryProtectionCompleteBeforeReadback()
    {
        var game=Guid.NewGuid();var r=await Remote(game,"restore-status-store");var a=await Create("restore-status-A",game,r.Store);
        Assert.True((await a.Engine.PrepareForPlayAsync(game)).Success);await Finish(a,game);
        Assert.True((await a.Engine.PrepareForPlayAsync(game)).Success);
        var history=new ProtectedSaveHistoryStore(Path.Combine(a.Paths.Root,"ProtectedSaveHistory"),new());var original=Assert.Single(await history.ListAsync(game));
        await File.WriteAllTextAsync(Path.Combine(a.Active,"slot.sav"),"newer-progress");await Finish(a,game);
        Assert.True((await a.Engine.RestoreProtectedVersionAsync(game,original.Id)).Success);
        var set=(await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!;
        var portable=ManualRecoveryDestination.Normalize(a.Active);
        if(!await r.Store.IsManualRecoveryCurrentAsync(game,set.CurrentPackageId!,set.PreviousPackageId,portable))Assert.True(set.ManualRecoveryPending,"The auxiliary copy does not match the restored HEAD but is not marked pending.");
        Assert.Equal("seed",await File.ReadAllTextAsync(Path.Combine(a.Active,"slot.sav")));
        await a.Engine.BackfillManualRecoveryAsync();set=(await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!;
        Assert.False(set.ManualRecoveryPending);Assert.True(await r.Store.IsManualRecoveryCurrentAsync(game,set.CurrentPackageId!,set.PreviousPackageId,portable));
        Assert.True((await history.ListAsync(game)).Count>=2);
    }

    [Fact]
    public async Task ExplicitConflictChoiceMarksChangedAuxiliaryRevisionPending()
    {
        var game=Guid.NewGuid();var r=await Remote(game,"conflict-status-store");var a=await Create("conflict-status-A",game,r.Store);var b=await Create("conflict-status-B",game,r.Store);
        Assert.True((await a.Engine.PrepareForPlayAsync(game)).Success);await Finish(a,game);
        Assert.True((await b.Engine.PrepareForPlayAsync(game)).Success);await Finish(b,game);
        foreach(var d in new[]{a,b}){Assert.True((await d.Engine.PrepareForPlayLocalAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(d.Active,"slot.sav"),d==a?"branch-A":"branch-B");}
        await Finish(a,game);var session=(await b.Repo.GetSaveSetAsync(game,b.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;
        Assert.Equal(CloudEngineState.Conflict,(await b.Engine.CompleteSessionAsync(game,session)).State);
        var conflict=Assert.Single(await b.Repo.GetOpenConflictsAsync(game));var chosen=(await r.Store.ReadStateAsync(game))!.CurrentCommitId!;
        Assert.True((await b.Engine.ResolveConflictAsync(conflict.ConflictId,chosen)).Success);
        var set=(await b.Repo.GetSaveSetAsync(game,b.Paths.CurrentDeviceId))!;var portable=ManualRecoveryDestination.Normalize(b.Active);
        if(!await r.Store.IsManualRecoveryCurrentAsync(game,set.CurrentPackageId!,set.PreviousPackageId,portable))Assert.True(set.ManualRecoveryPending,"Conflict choice changed the auxiliary revision without invalidating its attestation.");
        await b.Engine.BackfillManualRecoveryAsync();set=(await b.Repo.GetSaveSetAsync(game,b.Paths.CurrentDeviceId))!;Assert.False(set.ManualRecoveryPending);
        Assert.True(await r.Store.IsManualRecoveryCurrentAsync(game,set.CurrentPackageId!,set.PreviousPackageId,portable));Assert.Equal("branch-A",await File.ReadAllTextAsync(Path.Combine(b.Active,"slot.sav")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AlternatingPcsPublishFromTheLatestDownloadedBase(bool offline)
    {
        var game=Guid.NewGuid();var r=await Remote(game,"alternating-store");var a=await Create("alternating-A",game,r.Store);var b=await Create("alternating-B",game,r.Store);
        foreach(var d in new[]{a,b,a})
        {
            Assert.True((await d.Engine.PrepareForPlayAsync(game)).Success);
            if(offline&&d==a&&(await r.Store.ListCommitsAsync(game)).Count==2){await Finish(d,game);r.Meter.Inner.Offline=true;Assert.True((await d.Engine.PrepareForPlayAsync(game)).Success);}
            await File.WriteAllTextAsync(Path.Combine(d.Active,"slot.sav"),Guid.NewGuid().ToString("N"));await Finish(d,game);
            if(r.Meter.Inner.Offline){r.Meter.Inner.Offline=false;await d.Engine.RecoverAsync();Assert.Equal(CloudEngineState.Synced,(await d.Repo.GetSaveSetAsync(game,d.Paths.CurrentDeviceId))!.State);}
            Assert.Empty(await d.Repo.GetOpenConflictsAsync(game));
        }
    }

    [Fact]
    public async Task ExternalSynchronizerChangingSecondFileDuringSnapshotCannotPublishMixedSave()
    {
        var source=Directory.CreateDirectory(Path.Combine(root,"external-sync")).FullName;
        await File.WriteAllTextAsync(Path.Combine(source,"a.sav"),"generation-1");await File.WriteAllTextAsync(Path.Combine(source,"b.sav"),"generation-1");
        await Assert.ThrowsAsync<IOException>(()=>new StableSnapshotService().CreateAsync(source,Path.Combine(root,"mixed"),interval:TimeSpan.Zero,duringCopy:async ct=>await File.WriteAllTextAsync(Path.Combine(source,"b.sav"),"generation-2",ct)));
        Assert.False(Directory.Exists(Path.Combine(root,"mixed")));
        Assert.Equal("generation-1",await File.ReadAllTextAsync(Path.Combine(source,"a.sav")));
        Assert.Equal("generation-2",await File.ReadAllTextAsync(Path.Combine(source,"b.sav")));
    }

    [Fact]
    public async Task FreezeAuditCorruptProtectedBaseRecoversFromExactRemoteSource()
    {
        var game=Guid.NewGuid();var remote=new FileImmutableCloudStore(Path.Combine(root,"freeze-fictitious-remote"),new SavePackageCodec());
        var a=await Create("freeze-corrupt-cache-A",game,remote);var b=await Create("freeze-corrupt-cache-B",game,remote);
        Assert.True((await a.Engine.PrepareForPlayAsync(game)).Success);await Finish(a,game);
        var original=(await remote.ReadStateAsync(game))!;
        Assert.True((await b.Engine.PrepareForPlayAsync(game)).Success);await Finish(b,game);
        var history=new ProtectedSaveHistoryStore(Path.Combine(b.Paths.Root,"ProtectedSaveHistory"),new SavePackageCodec());
        var cached=(await history.ListAsync(game)).Single(v=>v.PackageId==original.CurrentPackageId);
        Assert.True((await a.Engine.PrepareForPlayAsync(game)).Success);
        await File.WriteAllTextAsync(Path.Combine(a.Active,"slot.sav"),"remote-new-progress");await Finish(a,game);
        var exact=Path.Combine(root,"freeze-verified-remote-base.gshpack");
        await using(var input=await remote.OpenPackageAsync(game,original.CurrentPackageId!))
        await using(var output=File.Create(exact))await input.CopyToAsync(output);
        Assert.Equal(cached.PackageHash,(await new SavePackageCodec().ValidateAsync(exact,game,cached.SaveSetId)).PackageHash);
        await File.WriteAllTextAsync(cached.BlobPath,"synthetic-corruption");
        var local=await File.ReadAllTextAsync(Path.Combine(b.Active,"slot.sav"));
        for(var boot=0;boot<2;boot++)
        {
            var restarted=EngineTestExtensions.WithShortLease(new ResilientCloudEngine(b.Repo,new(b.Paths),new(),new(),remote,b.Paths,new AuditTrailService(b.Paths,b.Db)));
            await restarted.RecoverAsync();
            var result=await restarted.PrepareForPlayAsync(game);Assert.True(result.Success,result.Message);
            var state=(await b.Repo.GetSaveSetAsync(game,b.Paths.CurrentDeviceId))!;
            Assert.False(state.RemoteRepairPending);
            Assert.False(state.ProtectedHistoryRecoveryPending);
            Assert.Equal("remote-new-progress",await File.ReadAllTextAsync(Path.Combine(b.Active,"slot.sav")));
            Assert.Equal(cached.PackageHash,(await new SavePackageCodec().ValidateAsync(cached.BlobPath,game,cached.SaveSetId)).PackageHash);
            await Finish(b with{Engine=restarted},game);
        }
        Assert.Contains(Directory.GetFiles(Path.Combine(Path.GetDirectoryName(cached.BlobPath)!,"CorruptHistory")),file=>File.ReadAllText(file)=="synthetic-corruption");
        var protectedCurrent=Assert.Single(Directory.GetFiles(Path.Combine(b.Paths.CloudGamesDirectory,game.ToString("N"),"HistoryStaging"),"current.gshpack",SearchOption.AllDirectories));
        var old=Path.Combine(root,"freeze-before-repair");await new SavePackageCodec().ExtractVerifiedAsync(protectedCurrent,old,game,cached.SaveSetId);
        Assert.Equal(local,await File.ReadAllTextAsync(Path.Combine(old,"slot.sav")));
        Assert.Equal(cached.PackageHash,(await new SavePackageCodec().ValidateAsync(exact,game,cached.SaveSetId)).PackageHash);
    }

    public class ApiMeter:DispatchProxy,IGoogleDriveContentCopyApi
    {
        internal FakeGoogleDriveApi Inner=null!;
        internal Exception? AlwaysError;
        internal Func<Task>? BeforeRequest;
        private readonly SemaphoreSlim gate=new(1,1);
        private readonly ConcurrentQueue<Call> calls=new();
        public sealed record Call(string Method,double Ms,long Sent,long Received,bool Failed);
        public int Calls=>calls.Count;
        public void Reset(){calls.Clear();}
        public object Snapshot(){var c=calls.ToArray();return new{apiCalls=c.Length,methods=c.GroupBy(v=>v.Method).ToDictionary(g=>g.Key,g=>g.Count()),sentBytes=c.Sum(v=>v.Sent),receivedBytes=c.Sum(v=>v.Received),latencyMeanMs=c.Length==0?0:c.Average(v=>v.Ms),failed=c.Count(v=>v.Failed)};}
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            var type=method!.ReturnType;
            if(type.IsGenericType)return typeof(ApiMeter).GetMethod(nameof(Run),BindingFlags.NonPublic|BindingFlags.Instance)!.MakeGenericMethod(type.GetGenericArguments()[0]).Invoke(this,[method,args]);
            return RunVoid(method,args!);
        }
        private async Task<T> Run<T>(MethodInfo method,object?[] args)
        {
            var ct=args.LastOrDefault() is CancellationToken token?token:default;var watch=Stopwatch.StartNew();long sent=0,received=0;var failed=true;
            try
            {
                await Task.Delay(5,ct);await gate.WaitAsync(ct);
                try
                {
                    if(BeforeRequest is not null)await BeforeRequest();if(AlwaysError is not null)throw AlwaysError;
                    if(args.FirstOrDefault() is GoogleDriveUploadRequest request)sent=new FileInfo(request.LocalPath).Length;
                    else if(method.Name==nameof(IGoogleDriveApi.UpdateContentAsync))sent=((ReadOnlyMemory<byte>)args[1]!).Length;
                    T result;try{result=await (Task<T>)method.Invoke(Inner,args)!;}catch(TargetInvocationException e)when(e.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();throw;}
                    received=result is byte[] bytes?bytes.Length:JsonSerializer.SerializeToUtf8Bytes(result).Length;failed=false;return result;
                }finally{gate.Release();}
            }finally{calls.Enqueue(new(method.Name,watch.Elapsed.TotalMilliseconds,sent,received,failed));}
        }
        private async Task RunVoid(MethodInfo method,object?[] args){await Task.Delay(5);await gate.WaitAsync();var w=Stopwatch.StartNew();try{await (Task)method.Invoke(Inner,args)!;}finally{gate.Release();calls.Enqueue(new(method.Name,w.Elapsed.TotalMilliseconds,0,0,false));}}
        public Task<GoogleDriveItem> CopyAsync(string id,string parent,string name,IReadOnlyDictionary<string,string> properties,CancellationToken ct=default)=>(Task<GoogleDriveItem>)Invoke(typeof(IGoogleDriveContentCopyApi).GetMethod(nameof(CopyAsync)),[id,parent,name,properties,ct])!;
    }
}
