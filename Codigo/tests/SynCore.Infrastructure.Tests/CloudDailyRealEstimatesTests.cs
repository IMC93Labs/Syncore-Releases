using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed partial class CloudDriveFinalIntegrationTests
{
    private sealed record DailyDevice(AppPaths Paths,SqliteDatabase Db,CloudStateRepository Repo,GoogleDriveImmutableCloudStore Store,ResilientCloudEngine Engine,string Active);

    [Fact]
    public async Task RealDailySaveTimingsAndRecovery()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_DRIVE_DAILY_RUN")!="1")return;
        if(Environment.GetEnvironmentVariable("GSH_REAL_DRIVE_PROBE_APPROVED")!="1")throw new InvalidOperationException("Explicit isolated execution approval required");
        var output=Root();Directory.CreateDirectory(output);var c=await Connect(output);using var http=c.Http;
        var run=Guid.NewGuid().ToString("N");var games=new HashSet<string>();var rows=new List<object>();var notices=new ConcurrentQueue<object>();var completedDatasets=0;
        c.Transfers.Changed+=(_,s)=>notices.Enqueue(new{Visible=s.IsVisible,Error=s.HasError,Complete=s.JustCompleted,Pending=s.PendingCount});
        GoogleDriveItem? root=null;var codec=new SavePackageCodec();
        try
        {
            root=await c.Api.CreateFolderAsync("root","SYNCORE-CLOUD-DAILY-"+run,new Dictionary<string,string>{{"ProbeRunId",run},{"IsSyntheticProbe","true"}});
            async Task AuditRoot()
            {
                var observed=await c.Api.GetAsync(root.Id);Assert.NotNull(observed);Assert.Equal(root.Name,observed!.Name);Assert.False(observed.Trashed);Assert.Equal(run,observed.AppProperties["ProbeRunId"]);
            }
            await AuditRoot();await Save(output,"remote-root-verified.json",new{root.Id,root.Name,RunId=run});
            foreach(var spec in new[]{(Name:"small-many",Count:12,Size:4096),(Name:"medium",Count:4,Size:256*1024),(Name:"large",Count:1,Size:8*1024*1024)})
            {
                var selected=Environment.GetEnvironmentVariable("SYNCORE_DRIVE_DAILY_DATASETS");if(!string.IsNullOrWhiteSpace(selected)&&!selected.Split(',').Contains(spec.Name))continue;
                var game=Guid.NewGuid();games.Add(game.ToString("N"));var clock=new RepairTestClock();
                var gameFolder=await c.Api.CreateFolderAsync(root.Id,spec.Name,new Dictionary<string,string>{{"ProbeRunId",run},{"gshGame",game.ToString("N")}});
                var folders=new List<string>();foreach(var name in new[]{"Data","State","Commits","Recovery","Saves"})
                {
                    var folder=await c.Api.CreateFolderAsync(gameFolder.Id,name,new Dictionary<string,string>{{"ProbeRunId",run},{"gshGame",game.ToString("N")}});
                    var observed=await c.Api.GetAsync(folder.Id);Assert.NotNull(observed);Assert.Equal(gameFolder.Id,Assert.Single(observed!.Parents));folders.Add(folder.Id);
                }
                // The production client and store are used directly. Every mutable ID is
                // seeded from the verified, exclusive synthetic tree. No real game ID is loaded.
                async Task<DailyDevice> DeviceFor(string label)
                {
                    var paths=new AppPaths(false,explicitDataRoot:Path.Combine(output,spec.Name,label),deviceIdOverride:Guid.NewGuid());Assert.True(paths.IsIsolatedTestMode);paths.EnsureDirectories();
                    var db=new SqliteDatabase(paths);await db.InitializeAsync();var repo=new CloudStateRepository(db);var active=Directory.CreateDirectory(Path.Combine(paths.Root,"active")).FullName;
                    await File.WriteAllBytesAsync(Path.Combine(active,"slot.sav"),new byte[8192]);
                    await repo.UpsertSaveSetAsync(new(){GameId=game,Id=CloudIdentity.SaveSetId(game),DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new(){SaveSetId=CloudIdentity.SaveSetId(game),ActivePath=active,OriginalPath=$@"%APPDATA%\SYNCORE-Daily-Probe-{run}\{spec.Name}\Save",Verified=true}]});
                    var memory=CopyCredentials(c.Credential);memory.Credential!.RootFolderId=root.Id;
                    var store=new GoogleDriveImmutableCloudStore(c.Api,memory,codec,paths);var field=typeof(GoogleDriveImmutableCloudStore).GetField("cache",BindingFlags.NonPublic|BindingFlags.Instance)!;
                    ((IDictionary)field.GetValue(store)!)[game]=Activator.CreateInstance(field.FieldType.GetGenericArguments()[1],folders.Cast<object>().ToArray())!;
                    return new(paths,db,repo,store,new(repo,new(paths),new(),codec,store,paths,new AuditTrailService(paths,db),transfers:c.Transfers,repairClock:clock),active);
                }
                ResilientCloudEngine Restart(DailyDevice d)=>new(d.Repo,new(d.Paths),new(),codec,d.Store,d.Paths,new AuditTrailService(d.Paths,d.Db),transfers:c.Transfers,repairClock:clock);
                async Task Measure(string phase,int repeat,Func<Task> action)
                {
                    await AuditRoot();await Save(output,"current-stage.json",new{Dataset=spec.Name,Phase=phase,Repeat=repeat,StartedUtc=DateTimeOffset.UtcNow});c.Meter.Reset();while(notices.TryDequeue(out _)){}
                    var watch=Stopwatch.StartNew();bool success=false;
                    try{await action();success=true;}
                    finally{watch.Stop();rows.Add(new{Dataset=spec.Name,Phase=phase,Repeat=repeat,Success=success,Seconds=watch.Elapsed.TotalSeconds,Wire=c.Meter.Snapshot(),TransferModelEvents=notices.ToArray()});await Save(output,"measurements.json",rows);}
                    await AuditRoot();
                }
                async Task Prepare(DailyDevice d){var result=await d.Engine.PrepareForPlayAsync(game);Assert.True(result.Success,result.Message);}
                async Task Seal(DailyDevice d){var set=(await d.Repo.GetSaveSetAsync(game,d.Paths.CurrentDeviceId))!;Assert.True((await d.Engine.SealSessionForBackgroundAsync(game,set.ActiveSessionId!.Value)).Success);}
                async Task Drain(DailyDevice d){await d.Engine.ProcessRemoteQueueAsync();Assert.Empty(await d.Repo.GetIncompleteOperationsAsync());var set=(await d.Repo.GetSaveSetAsync(game,d.Paths.CurrentDeviceId))!;Assert.Equal(CloudEngineState.Synced,set.State);Assert.False(set.HasLocalChanges);Assert.False(set.ManualRecoveryPending);}
                var a=await DeviceFor("PC-A");var b=await DeviceFor("PC-B");var random=new Random(221102);
                for(var i=0;i<spec.Count;i++){var bytes=new byte[spec.Size];random.NextBytes(bytes);await File.WriteAllBytesAsync(Path.Combine(a.Active,$"payload-{i:D2}.bin"),bytes);}
                await Measure("first-full-sync",0,async()=>{var r=await a.Engine.ProtectInitialAsync(game);Assert.True(r.Success,r.Message);});
                var original=await a.Store.ReadStateAsync(game);Assert.NotNull(original);
                await Measure("initial-auxiliary-completion",0,()=>a.Engine.BackfillManualRecoveryAsync());
                var initiallyProtected=(await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!;Assert.False(initiallyProtected.ManualRecoveryPending);
                Assert.True(await a.Store.IsManualRecoveryCurrentAsync(game,initiallyProtected.CurrentPackageId!,initiallyProtected.PreviousPackageId,initiallyProtected.Sources.Single().OriginalPath));
                var setupOnly=Environment.GetEnvironmentVariable("SYNCORE_DRIVE_DAILY_SETUP_ONLY")=="1";
                var repeats=setupOnly?0:spec.Name=="medium"&&Environment.GetEnvironmentVariable("SYNCORE_DRIVE_DAILY_QUICK_SECURITY")=="1"?1:3;
                for(var repeat=1;repeat<=repeats;repeat++)
                {
                    var beforeNoChange=(await a.Store.ReadStateAsync(game))!.CurrentCommitId;
                    await Measure("open-unchanged",repeat,()=>Prepare(a));
                    await Measure("close-unchanged-local",repeat,()=>Seal(a));
                    await Measure("close-unchanged-queue",repeat,()=>Drain(a));
                    var unchanged=await a.Store.ReadStateAsync(game);Assert.Equal(beforeNoChange,unchanged!.CurrentCommitId);
                    await Prepare(a);
                    // Change only 4 KiB inside one existing save; all other files remain intact.
                    var file=Path.Combine(a.Active,"payload-00.bin");await using(var stream=new FileStream(file,FileMode.Open,FileAccess.Write,FileShare.None)){var delta=new byte[4096];random.NextBytes(delta);await stream.WriteAsync(delta);}
                    var hash=await HashTree(a.Active);
                    await Measure("changed-save-local-protection",repeat,()=>Seal(a));
                    await Measure("changed-save-background-sync",repeat,()=>Drain(a));
                    Assert.Equal(hash,await HashTree(a.Active));
                }
                await Measure("PC-B-first-download",0,()=>Prepare(b));Assert.Equal(await HashTree(a.Active),await HashTree(b.Active));await Seal(b);await Drain(b);
                await Prepare(b);await File.WriteAllTextAsync(Path.Combine(b.Active,"slot.sav"),"progress-from-B");await Seal(b);await Measure("PC-B-publish-change",0,()=>Drain(b));
                if(setupOnly)
                {
                    var before=(await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!;var localHash=await HashTree(a.Active);before.ManualRecoveryPending=true;await a.Repo.UpsertSaveSetAsync(before);
                    await Measure("newer-remote-auxiliary-confirmed-without-local-restore",0,()=>a.Engine.BackfillManualRecoveryAsync());
                    var confirmed=(await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!;Assert.False(confirmed.ManualRecoveryPending);Assert.Equal(before.CurrentPackageId,confirmed.CurrentPackageId);Assert.Equal(localHash,await HashTree(a.Active));
                }
                a=a with{Engine=Restart(a)};await Measure("PC-A-return-download",0,()=>Prepare(a));Assert.Equal(await HashTree(a.Active),await HashTree(b.Active));await Seal(a);await Drain(a);
                if(spec.Name=="medium"&&!setupOnly)
                {
                    c.Meter.SimulateOffline=true;await MeasureOffline("offline-open",()=>Prepare(a));
                    await File.WriteAllTextAsync(Path.Combine(a.Active,"slot.sav"),"offline-progress-A");
                    // Local durability must work even while every HTTP request fails.
                    await MeasureOffline("offline-local-protection",()=>Seal(a));
                    await a.Engine.ProcessRemoteQueueAsync();Assert.NotEmpty(await a.Repo.GetIncompleteOperationsAsync());
                    var pending=(await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!;Assert.True(pending.HasLocalChanges);Assert.NotEqual(CloudEngineState.Synced,pending.State);
                    c.Meter.Reset();var operationsBefore=(await a.Repo.GetIncompleteOperationsAsync()).Count;
                    for(var i=0;i<5;i++)await a.Engine.ProcessRemoteQueueAsync();
                    await Save(output,"offline-backoff.json",new{RepeatedCycles=5,Wire=c.Meter.Snapshot(),PendingPreserved=(await a.Repo.GetIncompleteOperationsAsync()).Count==operationsBefore,LocalContent=await File.ReadAllTextAsync(Path.Combine(a.Active,"slot.sav"))=="offline-progress-A"});
                    if(Environment.GetEnvironmentVariable("SYNCORE_DRIVE_DAILY_EXHAUST_RETRIES")=="1")
                    {
                        for(var i=0;i<5;i++){clock.Advance(TimeSpan.FromMinutes(121));await a.Engine.ProcessRemoteQueueAsync();}
                        await Save(output,"six-failures-before-reconnect.json",new{FailedQueueAttempts=6,Pending=(await a.Repo.GetIncompleteOperationsAsync()).Count,LocalPreserved=await File.ReadAllTextAsync(Path.Combine(a.Active,"slot.sav"))=="offline-progress-A"});
                    }
                    c.Meter.SimulateOffline=false;clock.Advance(TimeSpan.FromMinutes(121));a=a with{Engine=Restart(a)};
                    await Measure("offline-restart-automatic-recovery",0,async()=>{await a.Engine.RecoverAsync();await Drain(a);});Assert.Equal("offline-progress-A",await File.ReadAllTextAsync(Path.Combine(a.Active,"slot.sav")));
                    await Prepare(b);Assert.Equal("offline-progress-A",await File.ReadAllTextAsync(Path.Combine(b.Active,"slot.sav")));await Seal(b);await Drain(b);
                    await Prepare(a);await File.WriteAllTextAsync(Path.Combine(a.Active,"slot.sav"),"transient-retry-A");await Seal(a);
                    await Measure("temporary-failures-automatic-recovery",0,async()=>{c.Meter.SimulatedFailures=2;for(var i=0;i<2;i++){await a.Engine.ProcessRemoteQueueAsync();clock.Advance(TimeSpan.FromMinutes(121));}c.Meter.SimulatedFailures=0;await Drain(a);});
                    await Prepare(b);await Seal(b);await Drain(b);c.Meter.SimulateOffline=true;await MeasureOffline("offline-open-before-PC-divergence",()=>Prepare(a));
                    await File.WriteAllTextAsync(Path.Combine(a.Active,"slot.sav"),"offline-divergent-A");await Seal(a);
                    c.Meter.SimulateOffline=false;
                    await Prepare(b);await File.WriteAllTextAsync(Path.Combine(b.Active,"slot.sav"),"remote-divergent-B");await Seal(b);await Drain(b);
                    await Measure("different-PC-divergence-is-protected",0,async()=>{await a.Engine.ProcessRemoteQueueAsync();Assert.NotEmpty(await a.Repo.GetOpenConflictsAsync(game));Assert.Equal("offline-divergent-A",await File.ReadAllTextAsync(Path.Combine(a.Active,"slot.sav")));});
                    var branches=await a.Store.ListCommitsAsync(game);var current=(await a.Store.ReadStateAsync(game))!;
                    var conflict=Assert.Single(await a.Repo.GetOpenConflictsAsync(game));Assert.True((await a.Engine.ResolveConflictAsync(conflict.ConflictId,current.CurrentCommitId!)).Success);
                    var after=await a.Store.ListCommitsAsync(game);Assert.All(branches,commit=>Assert.Contains(after,value=>value.CommitId==commit.CommitId));
                    async Task MeasureOffline(string phase,Func<Task> action)
                    {
                        // Audits use the same client and deliberately run only while connected.
                        c.Meter.Reset();var watch=Stopwatch.StartNew();await action();rows.Add(new{Dataset=spec.Name,Phase=phase,Repeat=0,Success=true,Seconds=watch.Elapsed.TotalSeconds,Wire=c.Meter.Snapshot(),TransferModelEvents=Array.Empty<object>()});await Save(output,"measurements.json",rows);
                    }
                }
                await Measure("all-versions-integrity-readback",0,async()=>
                {
                    foreach(var commit in await a.Store.ListCommitsAsync(game))
                    {
                        var file=Path.Combine(output,"verification.gshpack");await using(var input=await a.Store.OpenPackageAsync(game,commit.PackageId))await using(var target=File.Create(file))await input.CopyToAsync(target);
                        Assert.Equal(commit.PackageHash,(await codec.ValidateAsync(file,game,CloudIdentity.SaveSetId(game))).PackageHash);
                    }
                });
                await Save(output,spec.Name+"-integrity.json",new{Success=true,TotalSaveBytes=spec.Count*spec.Size+8192,ChangedPayloadBytes=4096,AllRemoteVersionsVerified=true,TwoPcContentHashesMatched=true,OriginalCommitPreserved=(await a.Store.ListCommitsAsync(game)).Any(v=>v.CommitId==original!.CurrentCommitId)});
                completedDatasets++;
            }
            await Save(output,"integrity.json",new{Success=true,SyntheticGames=completedDatasets,RealDrive=true,ActualUiOrGameNotLaunched=true,ProductionChanged=false,IsolationAuditsExcludedFromTimings=true,NetworkFaults="Injected in test HTTP handler, successful requests real"});
        }
        catch(Exception ex){await Save(output,"failure.json",new{Type=ex.GetType().Name,Message=ex.Message});throw;}
        finally
        {
            c.Meter.SimulateOffline=false;c.Meter.SimulatedFailures=0;SqliteConnection.ClearAllPools();
            if(root is not null)
            {
                var removed=new ConcurrentBag<string>();using var limit=new SemaphoreSlim(4);
                async Task<T> Limited<T>(Func<Task<T>> action){await limit.WaitAsync();try{return await action();}finally{limit.Release();}}
                async Task Remove(string id,string? parent)
                {
                    var item=await Limited(()=>c.Api.GetAsync(id));if(item is null)return;
                    if(id==root.Id){Assert.Equal(root.Name,item.Name);Assert.Equal(run,item.AppProperties["ProbeRunId"]);}
                    else{Assert.Equal(parent,Assert.Single(item.Parents));Assert.True(item.AppProperties.GetValueOrDefault("ProbeRunId")==run||games.Contains(item.AppProperties.GetValueOrDefault("gshGame")??""),"Unrecognized resource; preserve");}
                    if(item.MimeType=="application/vnd.google-apps.folder"){var children=await Limited(()=>c.Api.ListAsync(id,new Dictionary<string,string>()));await Task.WhenAll(children.Select(child=>Remove(child.Id,id)));}
                    await limit.WaitAsync();try{var etag=await c.Api.ReadETagAsync(id,default);await c.Api.DeleteConditionalAsync(id,etag,default);Assert.Null(await c.Api.GetAsync(id));removed.Add(id);}finally{limit.Release();}
                }
                await Remove(root.Id,null);await Save(output,"cleanup.json",new{Success=true,RootAbsent=true,ConditionalDeletes=true,VerifiedResources=removed.Count});
            }
        }
    }
}
