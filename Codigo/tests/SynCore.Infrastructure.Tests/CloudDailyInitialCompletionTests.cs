using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed partial class CloudDriveFinalIntegrationTests
{
    [Fact]
    public async Task RealInitialPackageAuxiliaryAndQuietNoChange()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_DRIVE_DAILY_INITIAL")!="1")return;
        if(Environment.GetEnvironmentVariable("GSH_REAL_DRIVE_PROBE_APPROVED")!="1")throw new InvalidOperationException("Explicit isolated execution approval required");
        var output=Root();Directory.CreateDirectory(output);var c=await Connect(output);using var http=c.Http;var run=Guid.NewGuid().ToString("N");var games=new HashSet<string>();var rows=new List<object>();var findings=new List<string>();GoogleDriveItem? root=null;
        try
        {
            root=await c.Api.CreateFolderAsync("root","SYNCORE-CLOUD-DAILY-INITIAL-"+run,new Dictionary<string,string>{{"ProbeRunId",run}});
            var observed=await c.Api.GetAsync(root.Id);Assert.NotNull(observed);Assert.Equal(root.Name,observed!.Name);Assert.Equal(run,observed.AppProperties["ProbeRunId"]);Assert.False(observed.Trashed);await Save(output,"remote-root-verified.json",new{root.Id,root.Name,RunId=run});
            foreach(var spec in new[]{(Name:"small-many",Count:12,Size:4096),(Name:"medium",Count:4,Size:256*1024),(Name:"large",Count:1,Size:8*1024*1024)})
            {
                var selected=Environment.GetEnvironmentVariable("SYNCORE_DAILY_INITIAL_DATASET");if(!string.IsNullOrWhiteSpace(selected)&&selected!=spec.Name)continue;
                var game=Guid.NewGuid();games.Add(game.ToString("N"));var folder=await c.Api.CreateFolderAsync(root.Id,spec.Name,new Dictionary<string,string>{{"gshGame",game.ToString("N")}});
                var ids=new List<string>();foreach(var name in new[]{"Data","State","Commits","Recovery","Saves"}){var f=await c.Api.CreateFolderAsync(folder.Id,name,new Dictionary<string,string>{{"gshGame",game.ToString("N")}});var check=await c.Api.GetAsync(f.Id);Assert.Equal(folder.Id,Assert.Single(check!.Parents));ids.Add(f.Id);}
                var paths=new AppPaths(false,explicitDataRoot:Path.Combine(output,spec.Name),deviceIdOverride:Guid.NewGuid());Assert.True(paths.IsIsolatedTestMode);paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var repo=new CloudStateRepository(db);var active=Directory.CreateDirectory(Path.Combine(paths.Root,"active")).FullName;var rng=new Random(221102);
                await File.WriteAllBytesAsync(Path.Combine(active,"slot.sav"),new byte[8192]);for(var i=0;i<spec.Count;i++){var bytes=new byte[spec.Size];rng.NextBytes(bytes);await File.WriteAllBytesAsync(Path.Combine(active,$"payload-{i:D2}.bin"),bytes);}
                var portable=$@"%APPDATA%\SYNCORE-Initial-Probe-{run}\{spec.Name}\Save";
                await repo.UpsertSaveSetAsync(new(){GameId=game,Id=CloudIdentity.SaveSetId(game),DeviceId=paths.CurrentDeviceId,HasValidLocalCopy=true,State=CloudEngineState.LocalReady,Sources=[new(){SaveSetId=CloudIdentity.SaveSetId(game),ActivePath=active,OriginalPath=portable,Verified=true}]});
                var credentials=CopyCredentials(c.Credential);credentials.Credential!.RootFolderId=root.Id;var store=new GoogleDriveImmutableCloudStore(c.Api,credentials,new(),paths);var field=typeof(GoogleDriveImmutableCloudStore).GetField("cache",BindingFlags.NonPublic|BindingFlags.Instance)!;((IDictionary)field.GetValue(store)!)[game]=Activator.CreateInstance(field.FieldType.GetGenericArguments()[1],ids.Cast<object>().ToArray())!;
                var engine=new ResilientCloudEngine(repo,new(paths),new(),new(),store,paths,new AuditTrailService(paths,db),transfers:c.Transfers);
                async Task Measure(string phase,Func<Task> action)
                {
                    var check=await c.Api.GetAsync(root.Id);Assert.Equal(run,check!.AppProperties["ProbeRunId"]);await Save(output,"current-stage.json",new{Dataset=spec.Name,Phase=phase,StartedUtc=DateTimeOffset.UtcNow});c.Meter.Reset();var watch=Stopwatch.StartNew();var success=false;
                    try{await action();success=true;}finally{watch.Stop();rows.Add(new{Dataset=spec.Name,Phase=phase,Success=success,Seconds=watch.Elapsed.TotalSeconds,Wire=c.Meter.Snapshot()});await Save(output,"measurements.json",rows);}
                }
                await Measure("initial-package-publication",async()=>{var result=await engine.ProtectInitialAsync(game);Assert.True(result.Success,result.Message);});
                var initial=(await repo.GetSaveSetAsync(game,paths.CurrentDeviceId))!;var auxiliaryBefore=await store.IsManualRecoveryCurrentAsync(game,initial.CurrentPackageId!,initial.PreviousPackageId,portable);
                await Save(output,spec.Name+"-before-auxiliary.json",new{initial.State,initial.ManualRecoveryPending,AuxiliaryActuallyVerified=auxiliaryBefore});
                if(initial.State==CloudEngineState.Synced&&!initial.ManualRecoveryPending&&!auxiliaryBefore)findings.Add(spec.Name+": estado sincronizado sin copia auxiliar verificada ni bandera pendiente");
                await Measure("initial-auxiliary-completion",async()=>{await engine.BackfillManualRecoveryAsync();var set=(await repo.GetSaveSetAsync(game,paths.CurrentDeviceId))!;Assert.False(set.ManualRecoveryPending);});
                var auxiliarySet=(await repo.GetSaveSetAsync(game,paths.CurrentDeviceId))!;Assert.True(await store.IsManualRecoveryCurrentAsync(game,auxiliarySet.CurrentPackageId!,auxiliarySet.PreviousPackageId,portable));
                // Let the normal completion banner expire; no manual hide/suppression.
                await Task.Delay(TimeSpan.FromSeconds(4));var events=new ConcurrentQueue<TransferCenterSnapshot>();EventHandler<TransferCenterSnapshot> listener=(_,value)=>events.Enqueue(value);c.Transfers.Changed+=listener;
                try
                {
                    await Measure("quiet-open-without-changes",async()=>{var result=await engine.PrepareForPlayAsync(game);Assert.True(result.Success,result.Message);});
                    await Task.Delay(TimeSpan.FromSeconds(4));
                    var set=(await repo.GetSaveSetAsync(game,paths.CurrentDeviceId))!;
                    await Measure("quiet-close-without-changes",async()=>{var result=await engine.SealSessionForBackgroundAsync(game,set.ActiveSessionId!.Value);Assert.True(result.Success,result.Message);await engine.ProcessRemoteQueueAsync();});
                    await Task.Delay(TimeSpan.FromSeconds(4));Assert.Equal(initial.CurrentCommitId,(await store.ReadStateAsync(game))!.CurrentCommitId);
                    await Save(output,spec.Name+"-notification-model.json",new{ModelEvents=events.Count,VisibleEvents=events.Count(e=>e.IsVisible),ErrorEvents=events.Count(e=>e.HasError),PhysicalWindowsObserved=false,Events=events.Select(e=>new{e.IsVisible,e.JustCompleted,e.HasError,e.PendingCount,Statuses=e.Operations.Select(o=>new{o.Stage,o.Operation,o.GameId}).ToArray()}).ToArray()});
                    if(events.Any(e=>e.IsVisible))findings.Add(spec.Name+": una sesión sin cambios solicita mostrar Transferencias después de caducar el aviso anterior");
                }
                finally{c.Transfers.Changed-=listener;}
                await Save(output,spec.Name+"-integrity.json",new{Success=true,InitialPackageAndAuxiliaryVerified=true,UnchangedSessionCreatesNoCommit=true,Hash=await HashTree(active)});
            }
            await Save(output,"contract-findings.json",new{Findings=findings});Assert.True(findings.Count==0,string.Join(" | ",findings));
        }
        catch(Exception ex){await Save(output,"failure.json",new{Type=ex.GetType().Name,Message=ex.Message});throw;}
        finally
        {
            SqliteConnection.ClearAllPools();if(root is not null)
            {
                using var gate=new SemaphoreSlim(4);var removed=new ConcurrentBag<string>();
                async Task<T> Limited<T>(Func<Task<T>> action){await gate.WaitAsync();try{return await action();}finally{gate.Release();}}
                async Task Remove(string id,string? parent)
                {
                    var item=await Limited(()=>c.Api.GetAsync(id));if(item is null)return;if(id==root.Id){Assert.Equal(root.Name,item.Name);Assert.Equal(run,item.AppProperties["ProbeRunId"]);}else{Assert.Equal(parent,Assert.Single(item.Parents));var owner=item.AppProperties.GetValueOrDefault("gshGame");Assert.NotNull(owner);Assert.Contains(owner!,games);}
                    if(item.MimeType=="application/vnd.google-apps.folder"){var children=await Limited(()=>c.Api.ListAsync(id,new Dictionary<string,string>()));await Task.WhenAll(children.Select(child=>Remove(child.Id,id)));}
                    await gate.WaitAsync();try{var etag=await c.Api.ReadETagAsync(id,default);await c.Api.DeleteConditionalAsync(id,etag,default);Assert.Null(await c.Api.GetAsync(id));removed.Add(id);}finally{gate.Release();}
                }
                await Remove(root.Id,null);await Save(output,"cleanup.json",new{Success=true,RootAbsent=true,ConditionalDeletes=true,VerifiedResources=removed.Count});
            }
        }
    }
}
