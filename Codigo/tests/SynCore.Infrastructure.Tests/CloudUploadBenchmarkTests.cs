using System.Collections;
using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

// Opt-in laboratory: only synthetic probe resources are written.
public sealed class CloudUploadBenchmarkTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OptimizedQueueSurvivesOfflineRestartAndTransfersBetweenDevices(bool incremental)
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-two-device-bench-"+Guid.NewGuid().ToString("N"));
        try
        {
            var clock=new RepairTestClock();var game=Guid.NewGuid();var api=new FakeGoogleDriveApi();var codec=new SavePackageCodec();var aPaths=new AppPaths(false,Path.Combine(root,"A"),deviceIdOverride:Guid.NewGuid());aPaths.EnsureDirectories();
            var store=new GoogleDriveImmutableCloudStore(api,null!,codec,aPaths);var folders=new List<string>();foreach(var name in new[]{"Data","State","Commits","Recovery","Saves"})folders.Add((await api.CreateFolderAsync("test-root",name,new Dictionary<string,string>())).Id);
            var field=typeof(GoogleDriveImmutableCloudStore).GetField("cache",BindingFlags.NonPublic|BindingFlags.Instance)!;((IDictionary)field.GetValue(store)!)[game]=Activator.CreateInstance(field.FieldType.GetGenericArguments()[1],folders.Cast<object>().ToArray())!;
            var remote=DispatchProxy.Create<IImmutableCloudStore,HistoryProbeProxy>();var proxy=(HistoryProbeProxy)(object)remote;proxy.Inner=store;proxy.Api=api;proxy.CommitsFolder=folders[2];proxy.Parallel=true;
            if(incremental){var laboratory=DispatchProxy.Create<IImmutableCloudStore,IncrementalPackagePrototype>();var adapter=(IncrementalPackagePrototype)(object)laboratory;adapter.Inner=store;adapter.Api=api;adapter.Paths=aPaths;adapter.Folder=(await api.CreateFolderAsync("test-root","Prototype",new Dictionary<string,string>())).Id;proxy.Inner=laboratory;}
            async Task<(ResilientCloudEngine Engine,CloudStateRepository Repo,SqliteDatabase Db,string Active,AppPaths Paths)> Device(AppPaths paths)
            {
                paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var repo=new CloudStateRepository(db);var active=Path.Combine(paths.Root,"ActiveSave");Directory.CreateDirectory(active);await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"seed");
                await repo.UpsertSaveSetAsync(new GameSaveSet{Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new SaveSource{SaveSetId=CloudIdentity.SaveSetId(game),ActivePath=active,OriginalPath=@"%APPDATA%\SYNCORE-SafetyBenchmark",Verified=true}]});
                return(EngineTestExtensions.WithShortLease(new ResilientCloudEngine(repo,new DurableCloudJournalStore(paths),new StableSnapshotService(),codec,remote,paths,new AuditTrailService(paths,db),repairClock:clock)),repo,db,active,paths);
            }
            var a=await Device(aPaths);Assert.True((await a.Engine.ProtectInitialAsync(game)).Success);Assert.True((await a.Engine.PrepareForPlayLocalAsync(game)).Success);
            api.Offline=true;await File.WriteAllTextAsync(Path.Combine(a.Active,"slot.sav"),"A-offline-progress");var session=(await a.Repo.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;Assert.True((await a.Engine.SealSessionForBackgroundAsync(game,session)).Success);
            await a.Engine.ProcessRemoteQueueAsync();Assert.NotEmpty(await a.Repo.GetIncompleteOperationsAsync());Assert.True((await a.Engine.CanLaunchGameAsync(game)).CanLaunch);Assert.Equal("A-offline-progress",await File.ReadAllTextAsync(Path.Combine(a.Active,"slot.sav")));
            api.Offline=false;proxy.FailAfterPackage=true;await a.Engine.ProcessRemoteQueueAsync();Assert.True(proxy.FailAfterPackage); // Persisted backoff survives connectivity changes.
            clock.Advance(TimeSpan.FromMinutes(121));await a.Engine.ProcessRemoteQueueAsync();Assert.False(proxy.FailAfterPackage);Assert.NotEmpty(await a.Repo.GetIncompleteOperationsAsync());
            clock.Advance(TimeSpan.FromMinutes(121));var restarted=EngineTestExtensions.WithShortLease(new ResilientCloudEngine(a.Repo,new DurableCloudJournalStore(a.Paths),new StableSnapshotService(),codec,remote,a.Paths,new AuditTrailService(a.Paths,a.Db),repairClock:clock));await restarted.ProcessRemoteQueueAsync();Assert.Empty(await a.Repo.GetIncompleteOperationsAsync());
            var packageIds=api.Items.Where(i=>i.AppProperties.GetValueOrDefault("gshType")=="package").Select(i=>i.AppProperties["gshPackage"]).ToArray();Assert.Equal(packageIds.Length,packageIds.Distinct().Count());
            if(incremental){var identities=api.Items.Where(i=>i.AppProperties.GetValueOrDefault("prototypeType")=="manifest").Select(i=>i.AppProperties["prototypePackage"]).ToArray();Assert.NotEmpty(identities);Assert.Equal(identities.Length,identities.Distinct().Count());}
            var b=await Device(new AppPaths(false,Path.Combine(root,"B"),deviceIdOverride:Guid.NewGuid()));var prepared=await b.Engine.PrepareForPlayAsync(game);Assert.True(prepared.Success,prepared.Message);Assert.Equal("A-offline-progress",await File.ReadAllTextAsync(Path.Combine(b.Active,"slot.sav")));
            await File.WriteAllTextAsync(Path.Combine(b.Active,"slot.sav"),"B-progress");session=(await b.Repo.GetSaveSetAsync(game,b.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;Assert.True((await b.Engine.SealSessionForBackgroundAsync(game,session)).Success);await b.Engine.ProcessRemoteQueueAsync();Assert.Empty(await b.Repo.GetIncompleteOperationsAsync());
            prepared=await restarted.PrepareForPlayAsync(game);Assert.True(prepared.Success,prepared.Message);Assert.Equal("B-progress",await File.ReadAllTextAsync(Path.Combine(a.Active,"slot.sav")));
        }
        finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    [Fact]
    public async Task ParallelHistoryRejectsCorruptionAndOfflineAndRecovers()
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-history-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try
        {
            var api=new FakeGoogleDriveApi();var game=Guid.NewGuid();var saveSet=CloudIdentity.SaveSetId(game);var properties=new Dictionary<string,string>{{"gshType","commit"},{"gshGame",game.ToString("N")},{"gshSaveSet",saveSet.ToString("N")},{"gshSchema","12"},{"gshCommit","expected"},{"gshParent","initial"},{"gshPackage","package-expected"}};
            var file=Path.Combine(root,"commit.json");var expected=new RemoteCommit{GameId=game,SaveSetId=saveSet,CommitId="expected",PackageId="package-expected"};await File.WriteAllTextAsync(file,JsonSerializer.Serialize(expected));
            var item=await api.UploadAsync(new(Guid.NewGuid(),"commits","commit.json",file,"application/json",properties));
            var paths=new AppPaths(false,Path.Combine(root,"runtime"));var store=new GoogleDriveImmutableCloudStore(api,null!,new SavePackageCodec(),paths);
            var field=typeof(GoogleDriveImmutableCloudStore).GetField("cache",BindingFlags.NonPublic|BindingFlags.Instance)!;
            ((IDictionary)field.GetValue(store)!)[game]=Activator.CreateInstance(field.FieldType.GetGenericArguments()[1],new object[]{"data","state","commits","recovery","saves"})!;
            IImmutableCloudStore remote=store;
            Assert.Equal("expected",Assert.Single(await remote.ListCommitsAsync(game)).CommitId);
            await api.UpdateContentAsync(item.Id,JsonSerializer.SerializeToUtf8Bytes(new RemoteCommit{GameId=Guid.NewGuid(),CommitId="expected"}),"application/json",null);
            await Assert.ThrowsAsync<InvalidDataException>(()=>remote.ListCommitsAsync(game));
            await api.UpdateContentAsync(item.Id,"truncated{"u8.ToArray(),"application/json",null);await Assert.ThrowsAsync<JsonException>(()=>remote.ListCommitsAsync(game));
            await api.UpdateContentAsync(item.Id,JsonSerializer.SerializeToUtf8Bytes(expected),"application/json",null);api.Offline=true;await Assert.ThrowsAsync<HttpRequestException>(()=>remote.ListCommitsAsync(game));api.Offline=false;
            using var cancellation=new CancellationTokenSource();cancellation.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>remote.ListCommitsAsync(game,cancellation.Token));
            Assert.Equal("expected",Assert.Single(await remote.ListCommitsAsync(game)).CommitId);
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task RealDriveBaselineAndParallelHistory()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_UPLOAD_BENCHMARK")!="1")return;
        if(Environment.GetEnvironmentVariable("GSH_REAL_DRIVE_PROBE")!="1"||Environment.GetEnvironmentVariable("GSH_REAL_DRIVE_PROBE_APPROVED")!="1")throw new InvalidOperationException("Real Drive requires explicit isolated-probe approval.");
        var root=Environment.GetEnvironmentVariable("SYNCORE_BENCHMARK_ROOT")??throw new InvalidOperationException("Missing isolated output root");
        var paths=new AppPaths(false,explicitDataRoot:Path.Combine(root,"runtime"));paths.EnsureDirectories();
        var productionCredentials=new GoogleCredentialStore(new AppPaths(false));
        var client=await productionCredentials.LoadClientConfigurationAsync();var credential=await productionCredentials.LoadCredentialAsync();
        Assert.NotNull(client);Assert.NotNull(credential);
        // Read credentials once; refreshes belong to this probe, never to the real profile.
        var probeCredentials=new MemoryCredentialStore();
        await probeCredentials.SaveClientConfigurationAsync(client);
        await probeCredentials.SaveCredentialAsync(JsonSerializer.Deserialize<GoogleCredentialRecord>(JsonSerializer.Serialize(credential))!);
        var meter=new RequestMeter();using var http=new HttpClient(meter){Timeout=TimeSpan.FromSeconds(100)};
        var oauth=new GoogleOAuthService(http,new SystemExternalBrowserLauncher(),GoogleApiEndpoints.Official);
        var tokens=new GoogleAccessTokenProvider(probeCredentials,oauth);
        var api=new GoogleDriveApiClient(http,tokens,GoogleApiEndpoints.Official,new GoogleUploadSessionStore(paths));
        var rows=new List<object>();
        var probe=new GoogleDriveProbeService(api,probeCredentials,paths);
        if(Environment.GetEnvironmentVariable("SYNCORE_RECOVER_PROBES")=="1")
        {
            var recovered=await probe.RecoverInterruptedAsync();
            Assert.All(recovered,value=>Assert.True(value.Success,value.Message));
            return;
        }
        var result=await probe.ExecuteAsync("cloud-benchmark-20260914",async(context,ct)=>
        {try
        {
            var folders=new List<string>();foreach(var name in new[]{"Data","State","Commits","Recovery","Saves"})folders.Add((await context.CreateFolderAsync(name,ct)).Id);
            var storeCredentials=new MemoryCredentialStore();
            var scopedCredential=JsonSerializer.Deserialize<GoogleCredentialRecord>(JsonSerializer.Serialize(credential))!;
            scopedCredential.RootFolderId=context.FolderId;await storeCredentials.SaveCredentialAsync(scopedCredential);
            var game=Guid.NewGuid();var codec=new SavePackageCodec();var store=new GoogleDriveImmutableCloudStore(api,storeCredentials,codec,paths);
            var field=typeof(GoogleDriveImmutableCloudStore).GetField("cache",BindingFlags.NonPublic|BindingFlags.Instance)!;
            ((IDictionary)field.GetValue(store)!)[game]=Activator.CreateInstance(field.FieldType.GetGenericArguments()[1],folders.Cast<object>().ToArray())!;
            var proxy=new ProfilingCloudStore(store,meter){UseOperationHistoryCache=Environment.GetEnvironmentVariable("SYNCORE_OPERATION_HISTORY_CACHE")=="1",UseDeferredHistory=Environment.GetEnvironmentVariable("SYNCORE_DEFERRED_HISTORY")=="1",Api=api,CommitsFolder=folders[2]};IImmutableCloudStore remote=proxy;
            if(Environment.GetEnvironmentVariable("SYNCORE_INTEGRAL_PROTOTYPE")=="1"){var laboratory=DispatchProxy.Create<IImmutableCloudStore,IncrementalPackagePrototype>();var adapter=(IncrementalPackagePrototype)(object)laboratory;adapter.Inner=store;adapter.Api=api;adapter.Paths=paths;adapter.Folder=(await context.CreateFolderAsync("Integral prototype objects",ct)).Id;proxy.Inner=laboratory;}
            var db=new SqliteDatabase(paths);await db.InitializeAsync();var repo=new CloudStateRepository(db);var audit=new AuditTrailService(paths,db);
            var active=Path.Combine(paths.Root,"synthetic-save");Directory.CreateDirectory(active);await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"seed",ct);
            var original=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"SYNCORE-SyntheticBenchmark");
            var set=new GameSaveSet{Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new SaveSource{SaveSetId=CloudIdentity.SaveSetId(game),OriginalPath=original,ActivePath=active,Verified=true}]};await repo.UpsertSaveSetAsync(set,ct);
            var engine=EngineTestExtensions.WithShortLease(new ResilientCloudEngine(repo,new DurableCloudJournalStore(paths),new StableSnapshotService(),codec,remote,paths,audit));
            var initial=await engine.ProtectInitialAsync(game,ct);Assert.True(initial.Success,initial.Message);
            // Build a valid immutable ancestor chain, outside the measured interval.
            var state=(await store.ReadStateAsync(game,ct))!;var parent=state.CurrentCommitId;var records=new List<(SavePackageRecord Package,RemoteCommit Commit)>();
            for(var i=0;i<24;i++)
            {
                await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"history-"+i,ct);
                var package=await codec.CreateAsync(active,Path.Combine(paths.CloudPackageDirectory,$"history-{i}.gshpack"),game,set.Id,paths.CurrentDeviceId,parent,Guid.NewGuid(),ct:ct);
                var valid=await codec.ValidateAsync(package.LocalPath,game,set.Id,ct);
                var commit=new RemoteCommit{CommitId=package.CommitId,ParentCommitId=parent,PackageId=package.PackageId,PackageHash=package.PackageHash,ManifestHash=package.ManifestHash,GameId=game,SaveSetId=set.Id,DeviceId=paths.CurrentDeviceId,OperationId=package.OperationId,FileCount=valid.Manifest.FileCount,TotalBytes=valid.Manifest.TotalBytes,CreatedUtc=valid.Manifest.CreatedUtc};
                records.Add((package,commit));parent=commit.CommitId;await repo.UpsertPackageAsync(package,ct);await repo.UpsertCommitAsync(commit,ct);
            }
            if(Environment.GetEnvironmentVariable("SYNCORE_T2_PROFILE")=="1")
                foreach(var record in records){await store.PutPackageAsync(record.Package,ct);await store.PutCommitAsync(record.Commit,ct);}
            else await Parallel.ForEachAsync(records,new ParallelOptions{MaxDegreeOfParallelism=4,CancellationToken=ct},async(r,t)=>{await store.PutPackageAsync(r.Package,t);await store.PutCommitAsync(r.Commit,t);});
            var last=records[^1];state.CurrentCommitId=last.Commit.CommitId;state.CurrentPackageId=last.Package.PackageId;state.PreviousCommitId=records[^2].Commit.CommitId;state.PreviousPackageId=records[^2].Package.PackageId;state.Sequence+=24;await store.WriteStateAsync(state,ct);
            set=(await repo.GetSaveSetAsync(game,paths.CurrentDeviceId,ct))!;set.CurrentCommitId=last.Commit.CommitId;set.CurrentPackageId=last.Package.PackageId;set.LocalHeadCommitId=last.Commit.CommitId;set.LocalHeadPackageId=last.Package.PackageId;await repo.UpsertSaveSetAsync(set,ct);
            var realistic=Environment.GetEnvironmentVariable("SYNCORE_REALISTIC_BENCHMARK")=="1";
            var casPerformance=Environment.GetEnvironmentVariable("SYNCORE_CAS_PERFORMANCE")=="1";
            var modes=casPerformance?new[]{true,true,true}:realistic?new[]{true,false,true,true,false,false,true,true,false}:new[]{false,false,true,false,true};
            foreach(var mode in modes)
            {
                proxy.HistorySeconds=0;proxy.Phases.Clear();
                Assert.True((await engine.PrepareForPlayLocalAsync(game,ct)).Success);
                // Same size and number of changed files on every iteration; deterministic, incompressible saves.
                var random=new Random(1234+rows.Count);
                var changedFiles=casPerformance&&rows.Count>0?rows.Count:realistic&&rows.Count>0?(rows.Count<=4?1:2):12;
                var large=rows.Count is 3 or 4 or 7 or 8;
                long changedBytes=0;
                for(var i=0;i<changedFiles;i++){var index=realistic&&rows.Count>0&&large?i+2:i;var bytes=new byte[realistic?(index<2?32*1024:2*1024*1024):768*1024];random.NextBytes(bytes);await File.WriteAllBytesAsync(Path.Combine(active,$"save-{index:D2}.sav"),bytes,ct);changedBytes+=bytes.Length;}
                var session=(await repo.GetSaveSetAsync(game,paths.CurrentDeviceId,ct))!.ActiveSessionId!.Value;
                meter.Reset();proxy.BeginOperation();
                var timer=Stopwatch.StartNew();var seal=await engine.SealSessionForBackgroundAsync(game,session,ct);var sealSeconds=timer.Elapsed.TotalSeconds;Assert.True(seal.Success,seal.Message);
                timer.Restart();var upload=engine.ProcessRemoteQueueAsync(ct);var launchTimer=Stopwatch.StartNew();var launch=await engine.CanLaunchGameAsync(game,ct);var launchMs=launchTimer.Elapsed.TotalMilliseconds;Assert.True(launch.CanLaunch);
                var completed=await upload;Assert.All(completed,value=>Assert.True(value.Success,value.Message));var remoteSeconds=timer.Elapsed.TotalSeconds;Assert.Empty(await repo.GetIncompleteOperationsAsync(ct));
                var t2Calls=meter.Trace().Where(value=>value.CompletedSeconds<=proxy.PublishCompletedSeconds).ToArray();
                var network=meter.Snapshot();var phases=proxy.Phases.ToDictionary(p=>p.Key,p=>p.Value);
                var current=(await store.ReadStateAsync(game,ct))!;await using var downloaded=await remote.OpenPackageAsync(game,current.CurrentPackageId!,ct);var verification=Path.Combine(paths.TempDirectory,"check.gshpack");await using(var output=File.Create(verification))await downloaded.CopyToAsync(output,ct);var validation=await codec.ValidateAsync(verification,game,set.Id,ct);Assert.Equal(current.CurrentCommitId,validation.Manifest.CommitId);
                var bPaths=new AppPaths(false,explicitDataRoot:Path.Combine(root,"device-b-"+rows.Count));bPaths.EnsureDirectories();var bStore=new GoogleDriveImmutableCloudStore(api,storeCredentials,codec,bPaths);((IDictionary)field.GetValue(bStore)!)[game]=Activator.CreateInstance(field.FieldType.GetGenericArguments()[1],folders.Cast<object>().ToArray())!;var bCurrent=(await bStore.ReadStateAsync(game,ct))!;await using var bDownload=await bStore.OpenPackageAsync(game,bCurrent.CurrentPackageId!,ct);var bVerification=Path.Combine(bPaths.TempDirectory,"pc-b.gshpack");await using(var output=File.Create(bVerification))await bDownload.CopyToAsync(output,ct);var bValidation=await codec.ValidateAsync(bVerification,game,set.Id,ct);Assert.Equal(current.CurrentCommitId,bValidation.Manifest.CommitId);
                double auditSeconds=0;object? auditNetwork=null;
                if(proxy.UseDeferredHistory){meter.Reset();var auditTimer=Stopwatch.StartNew();var audited=await proxy.AuditFullHistoryAsync(game,ct);Assert.Contains(audited,value=>value.CommitId==current.CurrentCommitId);proxy.AuditCompleted=true;auditSeconds=auditTimer.Elapsed.TotalSeconds;auditNetwork=meter.Snapshot();}
                foreach(var entry in validation.Manifest.Entries.Where(e=>!e.IsDirectory)){var local=Path.Combine(active,entry.RelativePath);Assert.Equal(entry.Sha256,Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(local,ct))));}
                var portable=PortableSavePath.TryNormalize(original)??"";
                Assert.True(await store.IsManualRecoveryCurrentAsync(game,current.CurrentPackageId!,current.PreviousPackageId,portable,ct),"Manual recovery must finish before calling this an end-to-end result");
                var driveCalls=meter.Trace();var recoveryCalls=driveCalls.Where(value=>value.Phase.StartsWith("ManualRecovery",StringComparison.Ordinal)).ToArray();
                rows.Add(new{mode=mode?"parallel-history-4":"baseline",deferredHistory=proxy.UseDeferredHistory,operationHistoryCache=proxy.UseOperationHistoryCache,changedFiles,changedBytes,large,t1Seconds=sealSeconds,t2Seconds=sealSeconds+proxy.PublishCompletedSeconds,t3Seconds=sealSeconds+remoteSeconds,sealSeconds,remoteSeconds,totalSeconds=sealSeconds+remoteSeconds,historySeconds=proxy.HistorySeconds,auditSeconds,auditNetwork,launchMs,verifiedFiles=validation.Manifest.FileCount,bytes=validation.Manifest.TotalBytes,network,phases,t2=new{calls=t2Calls.Length,totalCallSeconds=t2Calls.Sum(value=>value.Seconds),maxCallSeconds=t2Calls.Select(value=>value.Seconds).DefaultIfEmpty().Max(),medianCallSeconds=t2Calls.Select(value=>value.Seconds).OrderBy(value=>value).Skip(t2Calls.Length/2).FirstOrDefault(),byPhase=t2Calls.GroupBy(value=>value.Phase).ToDictionary(group=>group.Key,group=>new{calls=group.Count(),wallCallSeconds=group.Sum(value=>value.Seconds),methods=group.GroupBy(value=>value.Method).ToDictionary(method=>method.Key,method=>method.Count())}),trace=t2Calls},recovery=new{calls=recoveryCalls.Length,totalCallSeconds=recoveryCalls.Sum(value=>value.Seconds),byPhase=recoveryCalls.GroupBy(value=>value.Phase).ToDictionary(group=>group.Key,group=>new{calls=group.Count(),wallCallSeconds=group.Sum(value=>value.Seconds),methods=group.GroupBy(value=>value.Method).ToDictionary(method=>method.Key,method=>method.Count())}),trace=recoveryCalls}});
                await File.WriteAllTextAsync(Path.Combine(root,"measurements.json"),JsonSerializer.Serialize(rows,new JsonSerializerOptions{WriteIndented=true}),ct);
            }
        }
        catch(Exception ex){await File.WriteAllTextAsync(Path.Combine(root,"benchmark-failure.txt"),ex.ToString(),CancellationToken.None);throw;}});
        await File.WriteAllTextAsync(Path.Combine(root,"probe-result.json"),JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));Assert.True(result.Success,result.Message);
    }

    public sealed class ProfilingCloudStore(IImmutableCloudStore inner,RequestMeter meter):IImmutableCloudStore
    {
        public IImmutableCloudStore Inner{get;set;}=inner;public bool UseOperationHistoryCache;public bool UseDeferredHistory;public bool AuditCompleted;public IGoogleDriveApi? Api;public string? CommitsFolder;public double HistorySeconds;public double PublishCompletedSeconds;public Dictionary<string,double> Phases=new();private Stopwatch? operationTimer;private IReadOnlyList<RemoteCommit>? validatedHistory;private RemoteCloudState? baseState;private RemoteCommit? candidate;
        public void BeginOperation(){operationTimer=Stopwatch.StartNew();PublishCompletedSeconds=0;validatedHistory=null;baseState=null;candidate=null;AuditCompleted=false;}
        private async Task<T> Timed<T>(string phase,Func<Task<T>> action){using var scope=meter.EnterPhase(phase);var timer=Stopwatch.StartNew();try{return await action();}finally{Phases[phase]=Phases.GetValueOrDefault(phase)+timer.Elapsed.TotalSeconds;}}
        private async Task Timed(string phase,Func<Task> action){using var scope=meter.EnterPhase(phase);var timer=Stopwatch.StartNew();try{await action();}finally{Phases[phase]=Phases.GetValueOrDefault(phase)+timer.Elapsed.TotalSeconds;}}
        public async Task<RemoteCloudState?> ReadStateAsync(Guid gameId,CancellationToken ct=default){var state=await Timed("ReadState",()=>Inner.ReadStateAsync(gameId,ct));baseState??=state;return state;}
        public async Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid gameId,CancellationToken ct=default){if(UseDeferredHistory&&candidate?.ParentCommitId is string parentCommit&&Api is not null&&CommitsFolder is not null){var timer=Stopwatch.StartNew();try{var items=await Timed("CriticalParent",()=>Api.ListAsync(CommitsFolder,new Dictionary<string,string>{{"gshType","commit"},{"gshCommit",parentCommit}},ct));if(items.Count!=1)throw new InvalidDataException("Parent inmediato remoto ambiguo o ausente.");var parent=JsonSerializer.Deserialize<RemoteCommit>(await Timed("CriticalParent",()=>Api.DownloadAsync(items[0].Id,ct)) )??throw new InvalidDataException("Parent remoto vacío.");if(parent.GameId!=gameId||parent.CommitId!=parentCommit||candidate.ParentCommitId!=parent.CommitId)throw new InvalidDataException("Parent inmediato inválido.");return [parent,candidate];}finally{HistorySeconds+=timer.Elapsed.TotalSeconds;}}if(UseOperationHistoryCache&&validatedHistory is not null)return validatedHistory;return await AuditFullHistoryAsync(gameId,ct);}
        public async Task<IReadOnlyList<RemoteCommit>> AuditFullHistoryAsync(Guid gameId,CancellationToken ct=default){var full=Stopwatch.StartNew();try{var result=await Timed("HistoryAudit",()=>Inner.ListCommitsAsync(gameId,ct));if(UseOperationHistoryCache)validatedHistory=result;return result;}finally{HistorySeconds+=full.Elapsed.TotalSeconds;}}
        public Task PutPackageAsync(SavePackageRecord package,CancellationToken ct=default)=>Timed("Canonical.PutPackage",()=>Inner.PutPackageAsync(package,ct));
        public Task<Stream> OpenPackageAsync(Guid gameId,string packageId,CancellationToken ct=default)=>Inner.OpenPackageAsync(gameId,packageId,ct);
        public async Task PutCommitAsync(RemoteCommit commit,CancellationToken ct=default){await Timed("Canonical.PutCommit",()=>Inner.PutCommitAsync(commit,ct));candidate=commit;}
        public async Task WriteStateAsync(RemoteCloudState state,CancellationToken ct=default){await Timed("Canonical.CAS",()=>Inner.WriteStateAsync(state,ct));PublishCompletedSeconds=operationTimer?.Elapsed.TotalSeconds??0;}
        public Task<SessionLease?> ReadLeaseAsync(Guid gameId,CancellationToken ct=default)=>Inner.ReadLeaseAsync(gameId,ct);
        public Task WriteLeaseAsync(SessionLease lease,CancellationToken ct=default)=>Inner.WriteLeaseAsync(lease,ct);
        public Task<IReadOnlyList<string>> CollectGarbageAsync(Guid gameId,IReadOnlySet<string> retained,DateTimeOffset olderThan,CancellationToken ct=default)=>UseDeferredHistory&&!AuditCompleted?Task.FromResult<IReadOnlyList<string>>([]):Inner.CollectGarbageAsync(gameId,retained,olderThan,ct);
        public Task RepairReferencesAsync(Guid gameId,CancellationToken ct=default)=>Inner.RepairReferencesAsync(gameId,ct);
        public Task PublishManualRecoveryAsync(ManualRecoverySnapshot snapshot,CancellationToken ct=default)=>Timed("ManualRecovery.Fallback",()=>Inner.PublishManualRecoveryAsync(snapshot,ct));
        public Task<ManualRecoveryPreparation?> PrepareManualRecoveryAsync(ManualRecoverySnapshot snapshot,CancellationToken ct=default)=>Timed("ManualRecovery.Prepare",()=>Inner.PrepareManualRecoveryAsync(snapshot,ct));
        public Task PromoteManualRecoveryAsync(ManualRecoverySnapshot snapshot,ManualRecoveryPreparation preparation,CancellationToken ct=default)=>Timed("ManualRecovery.Promote",()=>Inner.PromoteManualRecoveryAsync(snapshot,preparation,ct));
        public Task AbortManualRecoveryPreparationAsync(ManualRecoverySnapshot snapshot,ManualRecoveryPreparation preparation,CancellationToken ct=default)=>Inner.AbortManualRecoveryPreparationAsync(snapshot,preparation,ct);
        public Task<bool> IsManualRecoveryCurrentAsync(Guid gameId,string currentPackageId,string? previousPackageId,string? portablePath=null,CancellationToken ct=default)=>Inner.IsManualRecoveryCurrentAsync(gameId,currentPackageId,previousPackageId,portablePath,ct);
    }

    public class HistoryProbeProxy:DispatchProxy
    {
        public IImmutableCloudStore Inner=null!;public IGoogleDriveApi Api=null!;public string CommitsFolder="";public bool Parallel;public double HistorySeconds;public bool FailAfterPackage;public RequestMeter? Meter;public double PublishCompletedSeconds;
        private Stopwatch? operationTimer;
        public Dictionary<string,double> Phases=new();
        public void BeginOperation(){operationTimer=Stopwatch.StartNew();PublishCompletedSeconds=0;}
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(method!.Name==nameof(IImmutableCloudStore.ListCommitsAsync))return ReadAsync((Guid)args![0]!, (CancellationToken)args[1]!);
            if(method.Name==nameof(IImmutableCloudStore.PutPackageAsync)&&FailAfterPackage){FailAfterPackage=false;return LoseResponseAsync((SavePackageRecord)args![0]!, (CancellationToken)args[1]!);}
            if(method.Name==nameof(IImmutableCloudStore.PrepareManualRecoveryAsync))return ProfilePrepare((ManualRecoverySnapshot)args![0]!, (CancellationToken)args[1]!);
            if(method.Name==nameof(IImmutableCloudStore.PromoteManualRecoveryAsync))return ProfilePromote((ManualRecoverySnapshot)args![0]!, (ManualRecoveryPreparation)args[1]!, (CancellationToken)args[2]!);
            if(method.Name==nameof(IImmutableCloudStore.WriteStateAsync))return ProfilePublish((RemoteCloudState)args![0]!, (CancellationToken)args[1]!);
            try
            {
                var timer=Stopwatch.StartNew();var result=method.Invoke(Inner,args);
                if(result is Task task&&method.ReturnType==typeof(Task))return Measure(task,method.Name,timer);
                return result;
            }catch(TargetInvocationException ex)when(ex.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();throw;}
        }
        private async Task Measure(Task task,string name,Stopwatch timer){try{await task;}finally{Phases[name]=Phases.GetValueOrDefault(name)+timer.Elapsed.TotalSeconds;}}
        private async Task<ManualRecoveryPreparation?> ProfilePrepare(ManualRecoverySnapshot snapshot,CancellationToken ct){using var scope=Meter?.EnterPhase("ManualRecovery.Prepare");var timer=Stopwatch.StartNew();try{return await Inner.PrepareManualRecoveryAsync(snapshot,ct);}finally{Phases["PrepareManualRecoveryAsync"]=Phases.GetValueOrDefault("PrepareManualRecoveryAsync")+timer.Elapsed.TotalSeconds;}}
        private async Task ProfilePromote(ManualRecoverySnapshot snapshot,ManualRecoveryPreparation preparation,CancellationToken ct){using var scope=Meter?.EnterPhase("ManualRecovery.Promote");var timer=Stopwatch.StartNew();try{await Inner.PromoteManualRecoveryAsync(snapshot,preparation,ct);}finally{Phases["PromoteManualRecoveryAsync"]=Phases.GetValueOrDefault("PromoteManualRecoveryAsync")+timer.Elapsed.TotalSeconds;}}
        private async Task ProfilePublish(RemoteCloudState state,CancellationToken ct){using var scope=Meter?.EnterPhase("Canonical.CAS");await Inner.WriteStateAsync(state,ct);PublishCompletedSeconds=operationTimer?.Elapsed.TotalSeconds??0;}
        private async Task LoseResponseAsync(SavePackageRecord package,CancellationToken ct){await Inner.PutPackageAsync(package,ct);throw new IOException("Synthetic lost response after verified upload");}
        private async Task<IReadOnlyList<RemoteCommit>> ReadAsync(Guid game,CancellationToken ct)
        {
            var timer=Stopwatch.StartNew();try
            {
                if(Parallel)return await Inner.ListCommitsAsync(game,ct);
                var items=await Api.ListAsync(CommitsFolder,new Dictionary<string,string>{{"gshType","commit"},{"gshGame",game.ToString("N")},{"gshSchema","12"}},ct);
                var commits=new RemoteCommit[items.Count];
                for(var i=0;i<items.Count;i++){var item=items[i];var commit=JsonSerializer.Deserialize<RemoteCommit>(await Api.DownloadAsync(item.Id,ct))??throw new InvalidDataException("Empty commit");if(commit.GameId!=game||item.AppProperties.GetValueOrDefault("gshCommit")!=commit.CommitId)throw new InvalidDataException("Invalid commit identity");commits[i]=commit;}
                return commits;
            }finally{HistorySeconds+=timer.Elapsed.TotalSeconds;}
        }
    }

    public sealed class RequestMeter:DelegatingHandler
    {
        private long calls,bytes;private readonly AsyncLocal<string?> phase=new();private readonly System.Collections.Concurrent.ConcurrentQueue<DriveCall> trace=new();
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string,int> methods=new();
        public sealed record DriveCall(int Sequence,string Phase,string Method,string Path,double StartedSeconds,double CompletedSeconds,double Seconds,int Status,long RequestBytes,long ResponseBytes);
        private sealed class Scope(AsyncLocal<string?> slot,string? prior):IDisposable{public void Dispose()=>slot.Value=prior;}
        public RequestMeter():base(new HttpClientHandler()){}
        public IDisposable EnterPhase(string value){var prior=phase.Value;phase.Value=value;return new Scope(phase,prior);}
        private Stopwatch operationTimer=new();
        public void Reset(){Interlocked.Exchange(ref calls,0);Interlocked.Exchange(ref bytes,0);methods.Clear();trace.Clear();operationTimer=Stopwatch.StartNew();}
        public DriveCall[] Trace()=>trace.OrderBy(value=>value.Sequence).ToArray();
        public object Snapshot()=>new{calls=Interlocked.Read(ref calls),requestBodyBytes=Interlocked.Read(ref bytes),methods=methods.ToDictionary(p=>p.Key,p=>p.Value)};
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            var sequence=checked((int)Interlocked.Increment(ref calls));var requestBytes=request.Content?.Headers.ContentLength??0;Interlocked.Add(ref bytes,requestBytes);methods.AddOrUpdate(request.Method.Method,1,(_,value)=>value+1);var started=operationTimer.Elapsed.TotalSeconds;var timer=Stopwatch.StartNew();
            var response=await base.SendAsync(request,ct);trace.Enqueue(new(sequence,phase.Value??"Other",request.Method.Method,request.RequestUri?.PathAndQuery??"",started,operationTimer.Elapsed.TotalSeconds,timer.Elapsed.TotalSeconds,(int)response.StatusCode,requestBytes,response.Content.Headers.ContentLength??0));return response;
        }
    }
}
