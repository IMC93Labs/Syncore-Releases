using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

// Opt-in diagnostic only. No application, game, real save path or production worker is started.
public sealed partial class CloudDriveFinalIntegrationTests
{
    private static readonly JsonSerializerOptions Json=new(){WriteIndented=true};
    private static string Root()=>Environment.GetEnvironmentVariable("SYNCORE_DRIVE_FINAL_ROOT")??throw new InvalidOperationException("Missing isolated output root.");
    private static Task Save(string root,string name,object value)=>File.WriteAllTextAsync(Path.Combine(root,name),JsonSerializer.Serialize(value,Json));
    private static MemoryCredentialStore CopyCredentials(GoogleCredentialRecord value)=>new(){Credential=JsonSerializer.Deserialize<GoogleCredentialRecord>(JsonSerializer.Serialize(value))};
    private static async Task<(GoogleDriveApiClient Api,HttpClient Http,WireMeter Meter,GoogleCredentialRecord Credential,AppPaths Paths,TransferCenterService Transfers)> Connect(string root)
    {
        // This opt-in integration reads only the authorized credential source. All
        // mutable state and workers use the explicit isolated paths below.
        var profile=new AppPaths(false,environmentReader:_=>null);var paths=new AppPaths(false,explicitDataRoot:Path.Combine(root,"probe"));
        Assert.True(paths.IsIsolatedTestMode);Assert.False(paths.Root.StartsWith(profile.Root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase));paths.EnsureDirectories();
        var source=new GoogleCredentialStore(profile);var credential=await source.LoadCredentialAsync()??throw new InvalidOperationException("Drive requiere reconexión.");
        var memory=CopyCredentials(credential);memory.Client=await source.LoadClientConfigurationAsync()??throw new InvalidOperationException("Falta configuración OAuth.");
        var meter=new WireMeter();var http=new HttpClient(meter){Timeout=TimeSpan.FromSeconds(100)};
        var transfers=new TransferCenterService();
        var api=new GoogleDriveApiClient(http,new(memory,new GoogleOAuthService(http,new SystemExternalBrowserLauncher(),GoogleApiEndpoints.Official)),GoogleApiEndpoints.Official,new(paths),transfers);
        var identity=await api.GetIdentityAsync();Assert.Equal(credential.AccountId,identity.AccountId);
        return(api,http,meter,credential,paths,transfers);
    }
    [Fact]
    public async Task RealReadOnlyPreflight()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_DRIVE_FINAL_PREFLIGHT")!="1")return;
        var root=Root();Directory.CreateDirectory(root);var c=await Connect(root);using var http=c.Http;
        var remote=await c.Api.GetAsync(c.Credential.RootFolderId!);Assert.NotNull(remote);Assert.False(remote!.Trashed);
        await Save(root,"preflight.json",new{Utc=DateTimeOffset.UtcNow,Authentication="Verified",AccountMatches=true,IsolatedProfile=c.Paths.Root,ProductionCredentialWrites=false,RemoteWrites=0,ProposedFolder="Mi unidad / SYNCORE-CLOUD-FINAL-<run-id>",Runtime=c.Meter.Snapshot()});
    }
    [Fact]
    public async Task ScopedApiRejectsEveryOutOfScopeMutation()
    {
        var inner=new FakeGoogleDriveApi();var own=await inner.CreateFolderAsync("root","probe",new Dictionary<string,string>{{"ProbeRunId","fixture"}});
        var foreign=await inner.CreateFolderAsync("root","foreign",new Dictionary<string,string>());
        var api=DispatchProxy.Create<IGoogleDriveApi,ScopedApi>();var scope=(ScopedApi)(object)api;scope.Inner=inner;scope.RootId=own.Id;scope.RunId="fixture";
        foreach(var action in new Func<Task>[] {
            ()=>api.CreateFolderAsync(foreign.Id,"bad",new Dictionary<string,string>()),
            ()=>api.DeleteAsync(foreign.Id),()=>api.UpdateContentAsync(foreign.Id,new byte[]{1},"text/plain",null),
            ()=>api.UpdateMetadataAsync(foreign.Id,new Dictionary<string,string>()),
            ()=>api.MoveAsync(own.Id,foreign.Id,"bad",new Dictionary<string,string>()),
            ()=>((IGoogleDriveCasApi)api).WriteConditionalAsync(foreign.Id,[],new Dictionary<string,string>(),"etag",default),
            ()=>((IGoogleDriveCasApi)api).EnsureStateSlotAsync(foreign.Id,new Dictionary<string,string>(),default),
            ()=>((IGoogleDriveContentCopyApi)api).CopyAsync(foreign.Id,own.Id,"bad",new Dictionary<string,string>()),
            ()=>api.UploadAsync(new(Guid.NewGuid(),foreign.Id,"bad","not-opened","text/plain",new Dictionary<string,string>()))})
            await Assert.ThrowsAsync<InvalidOperationException>(action);
        var child=await api.CreateFolderAsync(own.Id,"allowed",new Dictionary<string,string>());Assert.Equal("fixture",child.AppProperties["ProbeRunId"]);
        await api.DeleteAsync(child.Id);Assert.NotNull(await inner.GetAsync(foreign.Id));Assert.Empty(await api.ListAsync(own.Id,new Dictionary<string,string>()));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>api.DeleteAsync(own.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(()=>api.ListAsync(null,new Dictionary<string,string>()));
        var game=Guid.NewGuid().ToString("N");await api.CreateFolderAsync(own.Id,"owned-game",new Dictionary<string,string>{{"gshGame",game}});
        Assert.Single(await api.ListAsync(null,new Dictionary<string,string>{{"gshGame",game}}));
        await inner.UpdateMetadataAsync(foreign.Id,new Dictionary<string,string>{{"gshGame",game}});
        await Assert.ThrowsAsync<InvalidOperationException>(()=>api.ListAsync(null,new Dictionary<string,string>{{"gshGame",game}}));
        Assert.NotNull(await inner.GetAsync(foreign.Id));
    }

    [Fact]
    public async Task RealScopedTwoPcLifecycle()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_DRIVE_FINAL_RUN")!="1")return;
        if(Environment.GetEnvironmentVariable("GSH_REAL_DRIVE_PROBE_APPROVED")!="1")throw new InvalidOperationException("Explicit approval for this run is required.");
        var root=Root();Directory.CreateDirectory(root);var c=await Connect(root);using var http=c.Http;
        var run=Guid.NewGuid().ToString("N");var watch=Stopwatch.StartNew();GoogleDriveItem? folder=null;
        var api=DispatchProxy.Create<IGoogleDriveApi,ScopedApi>();var scope=(ScopedApi)(object)api;scope.Inner=c.Api;scope.RunId=run;scope.ArtifactRoot=root;scope.Meter=c.Meter;
        var stages=new List<object>();var errors=new List<string>();
        try
        {
            folder=await c.Api.CreateFolderAsync("root","SYNCORE-CLOUD-FINAL-"+run,new Dictionary<string,string>{{"ProbeRunId",run},{"IsSyntheticProbe","true"}});
            var checkedFolder=await c.Api.GetAsync(folder.Id);Assert.NotNull(checkedFolder);Assert.Equal(folder.Name,checkedFolder!.Name);Assert.Equal(run,checkedFolder.AppProperties["ProbeRunId"]);Assert.False(checkedFolder.Trashed);Assert.Equal("application/vnd.google-apps.folder",checkedFolder.MimeType);
            scope.RootId=folder.Id;await Save(root,"remote-root-verified.json",new{folder.Id,folder.Name,RunId=run,VerifiedUtc=DateTimeOffset.UtcNow});
            var folders=new List<string>();foreach(var name in new[]{"Data","State","Commits","Recovery","Saves"})folders.Add((await api.CreateFolderAsync(folder.Id,name,new Dictionary<string,string>())).Id);
            var game=Guid.NewGuid();var clock=new RepairTestClock();var codec=new SavePackageCodec();
            var portableSave=$@"%APPDATA%\SYNCORE-Cloud-Probe-{run}\Save";
            GoogleDriveImmutableCloudStore Store(AppPaths paths)
            {
                var credentials=CopyCredentials(c.Credential);credentials.Credential!.RootFolderId=folder.Id;
                var store=new GoogleDriveImmutableCloudStore(api,credentials,codec,paths);
                var field=typeof(GoogleDriveImmutableCloudStore).GetField("cache",BindingFlags.NonPublic|BindingFlags.Instance)!;
                ((IDictionary)field.GetValue(store)!)[game]=Activator.CreateInstance(field.FieldType.GetGenericArguments()[1],folders.Cast<object>().ToArray())!;return store;
            }
            async Task<Device> DeviceFor(string name)
            {
                var paths=new AppPaths(false,explicitDataRoot:Path.Combine(root,name),deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var repo=new CloudStateRepository(db);
                var active=Directory.CreateDirectory(Path.Combine(paths.Root,"fictitious-save")).FullName;await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"seed");
                await repo.UpsertSaveSetAsync(new(){Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=paths.CurrentDeviceId,HasValidLocalCopy=true,State=CloudEngineState.LocalReady,Sources=[new(){SaveSetId=CloudIdentity.SaveSetId(game),ActivePath=active,OriginalPath=portableSave,Verified=true}]});
                var store=Store(paths);return new(paths,db,repo,store,new(repo,new(paths),new(),codec,store,paths,new AuditTrailService(paths,db),transfers:c.Transfers,repairClock:clock),active);
            }
            async Task Measure(string name,Func<Task> action)
            {
                await Save(root,"current-stage.json",new{Name=name,StartedUtc=DateTimeOffset.UtcNow});
                c.Meter.Reset();var t=Stopwatch.StartNew();try{await action();stages.Add(new{name,success=true,ms=t.Elapsed.TotalMilliseconds,wire=c.Meter.Snapshot()});}
                catch(Exception ex){stages.Add(new{name,success=false,ms=t.Elapsed.TotalMilliseconds,error=ex.GetType().Name,wire=c.Meter.Snapshot()});throw;}
                finally{await Save(root,"stages.json",stages);}
            }
            ResilientCloudEngine Restart(Device d,ICloudFaultInjector? fault=null)=>new(d.Repo,new(d.Paths),new(),codec,d.Store,d.Paths,new AuditTrailService(d.Paths,d.Db),fault,transfers:c.Transfers,repairClock:clock);
            async Task Finish(Device d){await Save(root,"activity.json",new{Action="CompleteSession",Device=Path.GetFileName(d.Paths.Root),StartedUtc=DateTimeOffset.UtcNow});var s=(await d.Repo.GetSaveSetAsync(game,d.Paths.CurrentDeviceId))!;var result=await d.Engine.CompleteSessionAsync(game,s.ActiveSessionId!.Value);Assert.True(result.Success,result.Message);}
            async Task Pull(Device d){await Save(root,"activity.json",new{Action="PrepareForPlay",Device=Path.GetFileName(d.Paths.Root),StartedUtc=DateTimeOffset.UtcNow});var result=await d.Engine.PrepareForPlayAsync(game);Assert.True(result.Success,result.Message);}
            var a=await DeviceFor("PC-A");var b=await DeviceFor("PC-B");
            var restoreOnly=Environment.GetEnvironmentVariable("SYNCORE_DRIVE_FINAL_RESTORE_ONLY")=="1";
            var data=new byte[restoreOnly?16384:1024*1024];new Random(21012).NextBytes(data);await File.WriteAllBytesAsync(Path.Combine(a.Active,"large.bin"),data);
            for(var i=0;i<(restoreOnly?2:8);i++)await File.WriteAllTextAsync(Path.Combine(a.Active,$"small-{i}.sav"),new string('x',4096));
            await Measure("initial-preflight-cold",()=>Pull(a));await Measure("first-upload-and-readback",()=>Finish(a));
            var first=(await a.Store.ReadStateAsync(game))!;var initialCommits=(await a.Store.ListCommitsAsync(game)).Count;
            await Measure("second-preflight-warm-no-change",()=>Pull(a));await Measure("second-close-no-change",()=>Finish(a));Assert.Equal(initialCommits,(await a.Store.ListCommitsAsync(game)).Count);
            if(Environment.GetEnvironmentVariable("SYNCORE_DRIVE_FINAL_RESTORE_ONLY")=="1")
            {
                await Pull(a);var restoredHistory=new ProtectedSaveHistoryStore(Path.Combine(a.Paths.Root,"ProtectedSaveHistory"),codec);var original=(await restoredHistory.ListAsync(game)).Single(v=>v.PackageId==first.CurrentPackageId);
                await File.WriteAllTextAsync(Path.Combine(a.Active,"slot.sav"),"newer-progress");await Measure("advance-before-restoration",()=>Finish(a));
                await Measure("restore-marks-auxiliary-pending",async()=>
                {
                    var restored=await a.Engine.RestoreProtectedVersionAsync(game,original.Id);Assert.True(restored.Success,restored.Message);
                    var set=(await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!;Assert.True(set.ManualRecoveryPending);
                    Assert.False(await a.Store.IsManualRecoveryCurrentAsync(game,set.CurrentPackageId!,set.PreviousPackageId,portableSave));
                });
                a=a with{Engine=Restart(a)};
                await Measure("restart-automatic-auxiliary-repair-and-readback",async()=>
                {
                    await a.Engine.BackfillManualRecoveryAsync();var set=(await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!;
                    Assert.False(set.ManualRecoveryPending);Assert.True(await a.Store.IsManualRecoveryCurrentAsync(game,set.CurrentPackageId!,set.PreviousPackageId,portableSave));
                    Assert.Equal("seed",await File.ReadAllTextAsync(Path.Combine(a.Active,"slot.sav")));Assert.True((await restoredHistory.ListAsync(game)).Count>=2);
                });
                var ids=scope.Ids.Count;
                await Measure("repeat-repair-is-idempotent",async()=>{await a.Engine.BackfillManualRecoveryAsync();Assert.Equal(ids,scope.Ids.Count);});
                await Measure("exact-route-and-auxiliary-content-readback",async()=>
                {
                    var set=(await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!;var path=portableSave;
                    Assert.Equal(path,await a.Store.ReadManualRecoveryPortablePathAsync(game,set.Id,set.CurrentPackageId!));
                    var manual=Assert.Single(await api.ListAsync(folders[4],new Dictionary<string,string>{{"gshType","manual-recovery"}}));
                    var documents=(await api.ListAsync(manual.Id,new Dictionary<string,string>())).Where(i=>i.Name==ManualRecoveryRouteManifest.FileName).ToArray();
                    byte[] bytes=[];
                    if(ManualRecoveryRouteManifest.IsReference(manual.AppProperties["gshRecoveryPath"]))
                    {
                        var document=Assert.Single(documents);bytes=await api.DownloadAsync(document.Id);Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)),document.AppProperties["gshSha256"]);
                        Assert.Equal(path,ManualRecoveryRouteManifest.Read(bytes,manual));
                    }
                    else{Assert.Empty(documents);Assert.Equal(path,manual.AppProperties["gshRecoveryPath"]);}
                    var parent=path[..path.LastIndexOf('\\')];var relative=ManualRecoveryMaterializer.RecoveryRelativePath(parent,Path.GetFileName(path)).Replace('\\','/');var payload=manual.Id;
                    foreach(var part in relative.Split('/'))payload=Assert.Single(await api.ListAsync(payload,new Dictionary<string,string>()),i=>i.Name==part).Id;
                    var restored=Path.Combine(root,"auxiliary-readback");Directory.CreateDirectory(restored);
                    async Task DownloadTree(string folderId,string destination)
                    {
                        foreach(var child in await api.ListAsync(folderId,new Dictionary<string,string>()))
                        {
                            var target=Path.Combine(destination,child.Name);
                            if(child.MimeType=="application/vnd.google-apps.folder"){Directory.CreateDirectory(target);await DownloadTree(child.Id,target);}
                            else{var content=await api.DownloadAsync(child.Id);Assert.Equal(Convert.ToHexString(SHA256.HashData(content)),child.AppProperties["gshSha256"]);await File.WriteAllBytesAsync(target,content);}
                        }
                    }
                    await DownloadTree(payload,restored);Assert.Equal(await HashTree(a.Active),await HashTree(restored));
                    await Save(root,"route-manifest-cost.json",new{PortablePath=path,PropertyUtf8Bytes=Encoding.UTF8.GetByteCount("gshRecoveryPath"+manual.AppProperties["gshRecoveryPath"]),ManifestBytes=bytes.Length,Calls=scope.ManifestCalls.ToArray(),ExtraPathReadApiCalls=documents.Length==0?0:2,GuardHttpExcludedFromManifestCalls=true});
                });
                await Save(root,"integrity.json",new{AuxiliaryPendingUntilVerified=true,RepairedAfterRestart=true,Readback=true,HistoryPreserved=true,RepeatCreatesNoResource=true,TotalMs=watch.Elapsed.TotalMilliseconds});
                return;
            }
            await Measure("PC-B-download-cold",()=>Pull(b));Assert.Equal(await HashTree(a.Active),await HashTree(b.Active));await Finish(b);
            await Pull(b);await File.WriteAllTextAsync(Path.Combine(b.Active,"slot.sav"),"B-progress");await Measure("PC-B-upload-change",()=>Finish(b));
            a=a with{Engine=Restart(a)};await Measure("PC-A-download-reused-protected-base",()=>Pull(a));Assert.Equal("B-progress",await File.ReadAllTextAsync(Path.Combine(a.Active,"slot.sav")));await Finish(a);
            await File.WriteAllTextAsync(Path.Combine(a.Active,"slot.sav"),"external-progress");await Pull(a);await Measure("external-change-publication",()=>Finish(a));
            await Pull(b);Assert.Equal("external-progress",await File.ReadAllTextAsync(Path.Combine(b.Active,"slot.sav")));await Finish(b);
            scope.Offline=true;await Pull(b);await File.WriteAllTextAsync(Path.Combine(b.Active,"slot.sav"),"offline-progress");await Finish(b);Assert.NotEmpty(await b.Repo.GetIncompleteOperationsAsync());scope.Offline=false;
            clock.Advance(TimeSpan.FromMinutes(121));b=b with{Engine=Restart(b)};await Measure("offline-restart-recovery",async()=>{await b.Engine.RecoverAsync();Assert.Empty(await b.Repo.GetIncompleteOperationsAsync());});
            await Pull(b);await File.WriteAllTextAsync(Path.Combine(b.Active,"slot.sav"),"interrupted-upload-progress");b=b with{Engine=Restart(b,new ThrowOnce(CloudFaultPoint.AfterUpload))};
            var session=(await b.Repo.GetSaveSetAsync(game,b.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;Assert.False((await b.Engine.CompleteSessionAsync(game,session)).Success);
            b=b with{Engine=Restart(b)};await Measure("restart-after-upload-before-publish",async()=>{await b.Engine.RecoverAsync();Assert.Empty(await b.Repo.GetIncompleteOperationsAsync());});
            await Pull(a);await Finish(a);
            await a.Engine.PrepareForPlayLocalAsync(game);await File.WriteAllTextAsync(Path.Combine(a.Active,"slot.sav"),"transient-progress");var activeSession=(await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;
            Assert.True((await a.Engine.SealSessionForBackgroundAsync(game,activeSession)).Success);scope.Failures=2;
            for(var i=0;i<2;i++){await a.Engine.ProcessRemoteQueueAsync();Assert.NotEmpty(await a.Repo.GetIncompleteOperationsAsync());clock.Advance(TimeSpan.FromMinutes(121));}
            await Measure("consecutive-failures-recovery",async()=>{await a.Engine.ProcessRemoteQueueAsync();Assert.Empty(await a.Repo.GetIncompleteOperationsAsync());});
            await Pull(b);await Finish(b);await Pull(a);await Finish(a);
            var raceBase=(await a.Store.ReadStateAsync(game))!;
            foreach(var d in new[]{a,b}){Assert.True((await d.Engine.PrepareForPlayLocalAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(d.Active,"slot.sav"),d==a?"race-A":"race-B");var s=(await d.Repo.GetSaveSetAsync(game,d.Paths.CurrentDeviceId))!;Assert.True((await d.Engine.SealSessionForBackgroundAsync(game,s.ActiveSessionId!.Value)).Success);}
            await Measure("simultaneous-publications",async()=>{await Task.WhenAll(a.Engine.ProcessRemoteQueueAsync(),b.Engine.ProcessRemoteQueueAsync());});
            var commits=await a.Store.ListCommitsAsync(game);var race=commits.Where(v=>v.ParentCommitId==raceBase.CurrentCommitId).ToArray();Assert.Equal(2,race.Length);
            var winner=(await a.Store.ReadStateAsync(game))!;Assert.Contains(race,v=>v.CommitId==winner.CurrentCommitId);
            var loser=(await a.Repo.GetOpenConflictsAsync(game)).Count>0?a:b;var conflict=Assert.Single(await loser.Repo.GetOpenConflictsAsync(game));
            await Measure("explicit-fictitious-conflict-choice",async()=>{var resolved=await loser.Engine.ResolveConflictAsync(conflict.ConflictId,winner.CurrentCommitId!);Assert.True(resolved.Success,resolved.Message);});
            var retained=await a.Store.ListCommitsAsync(game);Assert.All(race,v=>Assert.Contains(retained,x=>x.CommitId==v.CommitId));
            var history=new ProtectedSaveHistoryStore(Path.Combine(loser.Paths.Root,"ProtectedSaveHistory"),codec);var versions=await history.ListAsync(game);Assert.True(versions.Count>=2);
            var selected=versions.First(v=>v.PackageId==first.CurrentPackageId);var versionCount=versions.Count;
            await Measure("restore-protected-original",async()=>{var restored=await loser.Engine.RestoreProtectedVersionAsync(game,selected.Id);Assert.True(restored.Success,restored.Message);});
            Assert.Equal("seed",await File.ReadAllTextAsync(Path.Combine(loser.Active,"slot.sav")));Assert.True((await history.ListAsync(game)).Count>=versionCount);
            await Measure("final-integrity-verification",async()=>{foreach(var commit in await a.Store.ListCommitsAsync(game)){await using var input=await a.Store.OpenPackageAsync(game,commit.PackageId);var file=Path.Combine(root,"verify.gshpack");await using(var output=File.Create(file))await input.CopyToAsync(output);var v=await codec.ValidateAsync(file,game,CloudIdentity.SaveSetId(game));Assert.Equal(commit.PackageHash,v.PackageHash);}});
            await Save(root,"integrity.json",new{EveryRemotePackageVerified=true,OriginalProtected=true,ConcurrentBranchesProtected=true,NoChangeCreatesNoCommit=true,RealDrive=true,OfflineAndFaults="Injected locally, real successful requests to Drive",Restart="Engine reconstruction using durable profiles, not OS power loss",TotalMs=watch.Elapsed.TotalMilliseconds});
        }
        catch(Exception ex){errors.Add(ex.GetType().Name+": "+ex.Message);await Save(root,"failure.json",new{errors});throw;}
        finally
        {
            scope.Offline=false;scope.Failures=0;SqliteConnection.ClearAllPools();
            if(folder is not null&&scope.RootId==folder.Id)
            {
                try{await scope.Cleanup();await Save(root,"cleanup.json",new{Success=true,RootId=folder.Id,MissingIds=scope.Ids.ToArray()});}
                catch(Exception ex){await Save(root,"cleanup.json",new{Success=false,RootId=folder.Id,error=ex.GetType().Name+": "+ex.Message});throw;}
            }
        }
    }
    private sealed record Device(AppPaths Paths,SqliteDatabase Db,CloudStateRepository Repo,GoogleDriveImmutableCloudStore Store,ResilientCloudEngine Engine,string Active);
    private static Task<string> HashTree(string path)=>new StableSnapshotService().CalculateContentHashAsync(path);
    private sealed class ThrowOnce(CloudFaultPoint target):ICloudFaultInjector{private bool thrown;public Task HitAsync(CloudFaultPoint point,Guid id,CancellationToken ct=default){if(point==target&&!thrown){thrown=true;throw new IOException("Diagnostic interruption "+point);}return Task.CompletedTask;}}

    public class ScopedApi:DispatchProxy,IGoogleDriveCasApi,IGoogleDriveContentCopyApi,IGoogleDriveConditionalDeleteApi,IGoogleDriveConditionalMetadataApi,IGoogleDriveTransferScopeApi,IGoogleDriveInternalReadScopeApi
    {
        public IGoogleDriveApi Inner=null!;public string RootId="",RunId="";public string? ArtifactRoot;public bool Offline;public int Failures;public WireMeter? Meter;public Action? PackageUploaded;
        private readonly ConcurrentDictionary<string,string> names=new();public readonly ConcurrentQueue<object> ManifestCalls=new();
        private sealed class NoScope:IDisposable { public void Dispose(){} }
        IDisposable IGoogleDriveTransferScopeApi.EnterTransferScope(Guid operationId,Guid gameId,string operation)=>Inner is IGoogleDriveTransferScopeApi scopes?scopes.EnterTransferScope(operationId,gameId,operation):new NoScope();
        IDisposable IGoogleDriveInternalReadScopeApi.EnterInternalReadScope()=>Inner is IGoogleDriveInternalReadScopeApi scopes?scopes.EnterInternalReadScope():new NoScope();
        public readonly ConcurrentDictionary<string,bool> Ids=new();private readonly ConcurrentDictionary<string,bool> games=new();private readonly SemaphoreSlim journalGate=new(1,1);
        private async Task Owned(string id,CancellationToken ct)
        {
            using var diagnostic=Meter?.EnterIsolationGuard();
            if(string.IsNullOrEmpty(RootId)||id=="root")throw new InvalidOperationException("Remote isolation barrier.");
            var item=await Inner.GetAsync(id,ct);if(item is null){if(Ids.ContainsKey(id))return;throw new InvalidOperationException("Unknown remote ID.");}
            if(item.Id==RootId){if(item.AppProperties.GetValueOrDefault("ProbeRunId")!=RunId)throw new InvalidOperationException("Root marker changed.");return;}
            if(item.AppProperties.GetValueOrDefault("ProbeRunId")!=RunId)throw new InvalidOperationException("Foreign resource.");
            var parent=item.Parents.SingleOrDefault()??throw new InvalidOperationException("Ambiguous parent.");await Owned(parent,ct);Ids[id]=true;
        }
        private async Task Remember(GoogleDriveItem item,CancellationToken ct)
        {
            using var diagnostic=Meter?.EnterIsolationGuard();
            var actual=await Inner.GetAsync(item.Id,ct)??throw new InvalidDataException("No creation readback.");await Owned(actual.Id,ct);Ids[item.Id]=true;
            names[item.Id]=actual.Name;
            if(actual.AppProperties.TryGetValue("gshGame",out var game))games[game]=true;
            if(ArtifactRoot is null)return;await journalGate.WaitAsync(ct);try{var file=Path.Combine(ArtifactRoot,"owned-ids.json");await File.WriteAllTextAsync(file+".tmp",JsonSerializer.Serialize(new{RootId,RunId,Ids=Ids.Keys.ToArray()},Json),ct);File.Move(file+".tmp",file,true);}finally{journalGate.Release();}
        }
        private Dictionary<string,string> Mark(IReadOnlyDictionary<string,string> p)=>new(p){["ProbeRunId"]=RunId};
        protected override object? Invoke(MethodInfo? m,object?[]? arguments)
        {
            var type=m!.ReturnType;var args=arguments!;
            if(type.IsGenericType)return typeof(ScopedApi).GetMethod(nameof(Generic),BindingFlags.NonPublic|BindingFlags.Instance)!.MakeGenericMethod(type.GetGenericArguments()[0]).Invoke(this,[m,args]);
            return Void(m,args);
        }
        private async Task Prepare(MethodInfo m,object?[] args)
        {
            if(Offline)throw new HttpRequestException("Diagnostic offline.");if(Failures>0){Failures--;throw new HttpRequestException("Diagnostic transient failure.");}
            var ct=args.LastOrDefault() is CancellationToken token?token:default;
            if(m.Name==nameof(IGoogleDriveApi.GetIdentityAsync))return;
            if(m.Name==nameof(IGoogleDriveApi.ListAsync)&&args[0] is null)
            {
                var query=(IReadOnlyDictionary<string,string>)args[1]!;
                if(!query.TryGetValue("gshGame",out var game)||!games.ContainsKey(game))throw new InvalidOperationException("Unbounded metadata query rejected.");
                return; // Read-only lookup for the owned fictitious game; validate every result below.
            }
            if(m.Name==nameof(IGoogleDriveApi.UploadAsync)){var r=(GoogleDriveUploadRequest)args[0]!;await Owned(r.ParentId,ct);args[0]=r with{AppProperties=Mark(r.AppProperties)};return;}
            await Owned((string)args[0]!,ct);
            if(m.Name is nameof(IGoogleDriveApi.DeleteAsync) or nameof(IGoogleDriveConditionalDeleteApi.DeleteConditionalAsync)&&args[0]?.ToString()==RootId)throw new InvalidOperationException("Root may only be deleted by verified cleanup.");
            if(m.Name==nameof(IGoogleDriveApi.MoveAsync)||m.Name==nameof(IGoogleDriveContentCopyApi.CopyAsync))await Owned((string)args[1]!,ct);
            for(var i=0;i<args.Length;i++)if(args[i] is IReadOnlyDictionary<string,string> p&&m.Name!=nameof(IGoogleDriveApi.ListAsync))args[i]=Mark(p);
        }
        private async Task<T> Generic<T>(MethodInfo m,object?[] args)
        {
            await Prepare(m,args);var manifest=args[0] is GoogleDriveUploadRequest upload?upload.Name==ManualRecoveryRouteManifest.FileName:args[0] is string id&&names.GetValueOrDefault(id)==ManualRecoveryRouteManifest.FileName;var start=Meter?.Count??0;
            T result;try{result=await (Task<T>)m.Invoke(Inner,args)!;}catch(TargetInvocationException e)when(e.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();throw;}
            if(manifest)ManifestCalls.Enqueue(new{Method=m.Name,PayloadSent=args[0] is GoogleDriveUploadRequest r?new FileInfo(r.LocalPath).Length:args.Length>1&&args[1] is ReadOnlyMemory<byte> content?content.Length:0,PayloadReceived=result is byte[] bytes?bytes.Length:0,Wire=Meter?.Since(start)});
            if(m.Name==nameof(IGoogleDriveApi.ListAsync)&&args[0] is null&&result is IReadOnlyList<GoogleDriveItem> found)foreach(var entry in found)await Owned(entry.Id,args.LastOrDefault() is CancellationToken token?token:default);
            if(result is GoogleDriveItem item&&m.Name!=nameof(IGoogleDriveApi.GetAsync))await Remember(item,args.LastOrDefault() is CancellationToken ct?ct:default);
            if(m.Name==nameof(IGoogleDriveApi.UploadAsync)&&args[0] is GoogleDriveUploadRequest uploaded&&uploaded.Name.EndsWith(".gshpack",StringComparison.Ordinal))PackageUploaded?.Invoke();
            return result;
        }
        private async Task Void(MethodInfo m,object?[] args){await Prepare(m,args);try{await (Task)m.Invoke(Inner,args)!;}catch(TargetInvocationException e)when(e.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();}}
        public Task<string> ReadETagAsync(string id,CancellationToken ct)=>(Task<string>)Invoke(typeof(IGoogleDriveCasApi).GetMethod(nameof(ReadETagAsync)),[id,ct])!;
        public Task WriteConditionalAsync(string id,byte[] bytes,IReadOnlyDictionary<string,string> p,string etag,CancellationToken ct)=>(Task)Invoke(typeof(IGoogleDriveCasApi).GetMethod(nameof(WriteConditionalAsync)),[id,bytes,p,etag,ct])!;
        public Task<GoogleDriveItem> EnsureStateSlotAsync(string folder,IReadOnlyDictionary<string,string> p,CancellationToken ct)=>(Task<GoogleDriveItem>)Invoke(typeof(IGoogleDriveCasApi).GetMethod(nameof(EnsureStateSlotAsync)),[folder,p,ct])!;
        public Task<GoogleDriveItem> CopyAsync(string id,string parent,string name,IReadOnlyDictionary<string,string> p,CancellationToken ct=default)=>(Task<GoogleDriveItem>)Invoke(typeof(IGoogleDriveContentCopyApi).GetMethod(nameof(CopyAsync)),[id,parent,name,p,ct])!;
        public Task DeleteConditionalAsync(string id,string etag,CancellationToken ct)=>(Task)Invoke(typeof(IGoogleDriveConditionalDeleteApi).GetMethod(nameof(DeleteConditionalAsync)),[id,etag,ct])!;
        public Task PatchMetadataConditionalAsync(string id,IReadOnlyDictionary<string,string?> changes,string etag,CancellationToken ct)=>(Task)Invoke(typeof(IGoogleDriveConditionalMetadataApi).GetMethod(nameof(PatchMetadataConditionalAsync)),[id,changes,etag,ct])!;
        public async Task Cleanup()
        {
            async Task RemoveChildren(string parent){foreach(var child in await Inner.ListAsync(parent,new Dictionary<string,string>())){await Owned(child.Id,default);Ids[child.Id]=true;if(child.MimeType=="application/vnd.google-apps.folder")await RemoveChildren(child.Id);await Inner.DeleteAsync(child.Id);Assert.Null(await Inner.GetAsync(child.Id));}}
            await Owned(RootId,default);await RemoveChildren(RootId);await Owned(RootId,default);await Inner.DeleteAsync(RootId);Assert.Null(await Inner.GetAsync(RootId));foreach(var id in Ids.Keys)Assert.Null(await Inner.GetAsync(id));
        }
    }
    public sealed class WireMeter:DelegatingHandler
    {
        public bool SimulateOffline;public int SimulatedFailures;
        public sealed record Call(string Method,string Endpoint,double Ms,long Sent,long Received,int Status,string? Error,bool IsolationGuard);
        private readonly AsyncLocal<int> guardDepth=new();
        public IDisposable EnterIsolationGuard(){var previous=guardDepth.Value;guardDepth.Value=previous+1;return new Scope(()=>guardDepth.Value=previous);}
        private sealed class Scope(Action restore):IDisposable{public void Dispose()=>restore();}
        private readonly ConcurrentQueue<Call> calls=new();public WireMeter():base(new HttpClientHandler()){}
        public int Count=>calls.Count;public object Since(int start){var rows=calls.ToArray().Skip(start).ToArray();return new{HttpRequests=rows.Length,SentBytes=rows.Sum(x=>x.Sent),ReceivedBytes=rows.Sum(x=>x.Received),Calls=rows};}
        public void Reset()=>calls.Clear();public object Snapshot(){var rows=calls.ToArray();return new{HttpRequests=rows.Length,SentBytes=rows.Sum(x=>x.Sent),ReceivedBytes=rows.Sum(x=>x.Received),Calls=rows};}
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
        {
            var t=Stopwatch.StartNew();long sent=0,received=0;int status=0;string? error=null;var isolationGuard=guardDepth.Value>0;
            try{if(SimulateOffline)throw new HttpRequestException("Isolated diagnostic offline");if(SimulatedFailures>0){Interlocked.Decrement(ref SimulatedFailures);throw new HttpRequestException("Isolated diagnostic temporary failure");}if(req.Content is not null){await req.Content.LoadIntoBufferAsync();sent=(await req.Content.ReadAsByteArrayAsync(ct)).LongLength;}var response=await base.SendAsync(req,ct);status=(int)response.StatusCode;await response.Content.LoadIntoBufferAsync();received=(await response.Content.ReadAsByteArrayAsync(ct)).LongLength;return response;}
            catch(Exception ex){error=ex.GetType().Name;throw;}
            finally{calls.Enqueue(new(req.Method.Method,req.RequestUri!.Host+req.RequestUri.AbsolutePath,t.Elapsed.TotalMilliseconds,sent,received,status,error,isolationGuard));}
        }
    }
}
