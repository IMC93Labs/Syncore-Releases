using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class GoogleDriveFinalSavesBenchmarkTests
{
    private const string Prefix="SYNCORE-FINAL-SAVES-BENCHMARK-";

    [Fact] public async Task Final_benchmark_orphan_scan_read_only_real()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_FINAL_BENCH_SCAN")!="1")return;
        var output=Environment.GetEnvironmentVariable("SYNCORE_FINAL_BENCH_SCAN_JSON")??throw new InvalidOperationException("Missing scan output path");
        try{var (api,credential,_,http,_meter)=await ContextAsync();using(http){var roots=(await api.ListAsync(credential.RootFolderId!,new Dictionary<string,string>())).Where(IsProbe).Select(x=>new{x.Id,x.Name,Properties=x.AppProperties}).ToArray();Directory.CreateDirectory(Path.GetDirectoryName(output)!);await File.WriteAllTextAsync(output,JsonSerializer.Serialize(new{Status="PASS",Count=roots.Length,Resources=roots}));Console.WriteLine($"FINAL_BENCH_ORPHAN_COUNT={roots.Length}");}}
        catch(Exception ex){Directory.CreateDirectory(Path.GetDirectoryName(output)!);await File.WriteAllTextAsync(output,JsonSerializer.Serialize(new{Status="FAIL",Count=-1,Error=ex.GetType().Name}));throw;}
    }

    [Fact] public async Task Final_productive_saves_cloud_benchmark_real()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_FINAL_BENCH_REAL")!="1")return;
        var output=Environment.GetEnvironmentVariable("SYNCORE_FINAL_BENCH_RESULT_JSON")??throw new InvalidOperationException("Missing result output path");
        var probe=Guid.NewGuid();var local=Path.Combine(Path.GetTempPath(),"SynCore-final-bench-"+probe.ToString("N"));GoogleDriveItem? root=null;
        var (api,credential,client,http,meter)=await ContextAsync(metered:true);using(http)try
        {
            Directory.CreateDirectory(local);var marker=new Dictionary<string,string>{{"DeferredChaos","true"},{"ProbeId",probe.ToString("N")},{"GameId",Guid.Empty.ToString("N")},{"SaveSetId",Guid.Empty.ToString("N")}};
            root=await api.CreateFolderAsync(credential.RootFolderId!,Prefix+probe.ToString("N"),marker);
            var memory=new MemoryCredentialStore();await memory.SaveClientConfigurationAsync(client);await memory.SaveCredentialAsync(new(){FormatVersion=credential.FormatVersion,RefreshToken=credential.RefreshToken,ClientId=credential.ClientId,AccountId=credential.AccountId,RootFolderId=root.Id,Scopes=credential.Scopes.ToList(),AuthorizedUtc=credential.AuthorizedUtc,LastVerifiedUtc=credential.LastVerifiedUtc});
            var rows=new List<BenchmarkRow>();var codec=new SavePackageCodec();
            foreach(var megabytes in new[]{9,20})
            {
                var game=Guid.NewGuid();var set=CloudIdentity.SaveSetId(game);var aPaths=new AppPaths(false,Path.Combine(local,$"A-{megabytes}"),deviceIdOverride:Guid.NewGuid());aPaths.EnsureDirectories();var db=new SqliteDatabase(aPaths);await db.InitializeAsync();var repo=new CloudStateRepository(db);
                var source=Path.Combine(aPaths.Root,"SyntheticSave");Directory.CreateDirectory(source);await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),"seed");
                var original=$@"%APPDATA%\SYNCORE-FinalBenchmark-{probe:N}-{megabytes}";
                await repo.UpsertSaveSetAsync(new(){Id=set,GameId=game,DeviceId=aPaths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new(){SaveSetId=set,OriginalPath=original,ActivePath=source,Verified=true}]});
                var store=new GoogleDriveImmutableCloudStore(api,memory,codec,aPaths);var remote=DispatchProxy.Create<IImmutableCloudStore,PublishTimingProxy>();var timing=(PublishTimingProxy)(object)remote;timing.Inner=store;
                var engine=new ResilientCloudEngine(repo,new DurableCloudJournalStore(aPaths),new StableSnapshotService(),codec,remote,aPaths,new AuditTrailService(aPaths,db));var initial=await engine.ProtectInitialAsync(game);Assert.True(initial.Success,initial.Message);
                for(var sample=1;sample<=3;sample++)
                {
                    var ready=await engine.PrepareForPlayLocalAsync(game);Assert.True(ready.Success,ready.Message);
                    var bytes=new byte[megabytes*1024*1024];RandomNumberGenerator.Fill(bytes);await File.WriteAllBytesAsync(Path.Combine(source,"slot.sav"),bytes);
                    var session=(await repo.GetSaveSetAsync(game,aPaths.CurrentDeviceId))!.ActiveSessionId!.Value;
                    meter!.Reset();timing.PublishedSeconds=-1;var watch=Stopwatch.StartNew();timing.Watch=watch;var seal=await engine.SealSessionForBackgroundAsync(game,session);var t1=watch.Elapsed.TotalSeconds;Assert.True(seal.Success,seal.Message);
                    var queued=await engine.ProcessRemoteQueueAsync();Assert.All(queued,x=>Assert.True(x.Success,x.Message));var t3=watch.Elapsed.TotalSeconds;Assert.True(timing.PublishedSeconds>=t1,"No se observó el CAS productivo de Current.");var t2=timing.PublishedSeconds;
                    var state=await store.ReadStateAsync(game)??throw new InvalidDataException("Current ausente tras T2.");Assert.Equal(state.CurrentCommitId,(await repo.GetSaveSetAsync(game,aPaths.CurrentDeviceId))!.CurrentCommitId);Assert.True(await store.IsManualRecoveryCurrentAsync(game,state.CurrentPackageId!,state.PreviousPackageId,PortableSavePath.TryNormalize(original)));
                    var calls=meter.Trace();var measured=calls.Where(x=>x.CompletedSeconds<=t3).ToArray();var bPaths=new AppPaths(false,Path.Combine(local,$"B-{megabytes}-{sample}"),deviceIdOverride:Guid.NewGuid());bPaths.EnsureDirectories();var bStore=new GoogleDriveImmutableCloudStore(api,memory,codec,bPaths);var bState=await bStore.ReadStateAsync(game)??throw new InvalidDataException("PC B no descubre Current.");Assert.Equal(state.CurrentCommitId,bState.CurrentCommitId);
                    var package=Path.Combine(bPaths.TempDirectory,"download.gshpack");await using(var input=await bStore.OpenPackageAsync(game,bState.CurrentPackageId!))await using(var file=File.Create(package))await input.CopyToAsync(file);
                    var restored=Path.Combine(bPaths.TempDirectory,"restored");await codec.ExtractVerifiedAsync(package,restored,game,set);Assert.Equal(SHA256.HashData(bytes),SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(restored,"slot.sav"))));
                    rows.Add(new(megabytes,sample,t1,t2,t3,measured.Count(x=>x.CompletedSeconds<=t2),measured.Length,measured.GroupBy(x=>x.Method).ToDictionary(x=>x.Key,x=>x.Count())));Console.WriteLine($"FINAL_BENCH_SAMPLE_MB={megabytes};SAMPLE={sample};T1={t1:F3};T2={t2:F3};T3={t3:F3};T2_CALLS={rows[^1].T2Calls};T3_CALLS={rows[^1].T3Calls};PC_B_BYTES=PASS");
                }
            }
            var medians=rows.GroupBy(x=>x.Megabytes).ToDictionary(x=>x.Key,x=>new{T1=Median(x.Select(v=>v.T1Seconds)),T2=Median(x.Select(v=>v.T2Seconds)),T3=Median(x.Select(v=>v.T3Seconds)),T2Calls=Median(x.Select(v=>(double)v.T2Calls)),T3Calls=Median(x.Select(v=>(double)v.T3Calls))});
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);await File.WriteAllTextAsync(output,JsonSerializer.Serialize(new{Status="PASS",ProbeId=probe,Rows=rows,Medians=medians,BaselineDeferred9Mb=new{MinSeconds=15.47,MaxSeconds=18.76},NineMbT2DeltaFromBaselineMin=medians[9].T2-15.47,NineMbT2DeltaFromBaselineMax=medians[9].T2-18.76},new JsonSerializerOptions{WriteIndented=true}));
            Console.WriteLine($"FINAL_BENCH_MEDIAN_9MB_T2={medians[9].T2:F3};BASELINE=15.47-18.76");Console.WriteLine($"FINAL_BENCH_MEDIAN_20MB_T2={medians[20].T2:F3}");Console.WriteLine("FINAL_BENCH_MEASUREMENTS=PASS");
        }
        finally
        {
            if(root is not null){await DeleteProbeAsync(api,root.Id,probe);Assert.Null(await api.GetAsync(root.Id));Console.WriteLine("FINAL_BENCH_CLEANUP_ZERO=PASS");}
            SqliteConnection.ClearAllPools();if(Directory.Exists(local))Directory.Delete(local,true);
        }
    }

    private sealed record BenchmarkRow(int Megabytes,int Sample,double T1Seconds,double T2Seconds,double T3Seconds,int T2Calls,int T3Calls,IReadOnlyDictionary<string,int> Methods);
    private static double Median(IEnumerable<double> values){var sorted=values.Order().ToArray();return sorted[sorted.Length/2];}
    private static async Task<(IGoogleDriveApi Api,GoogleCredentialRecord Credential,GoogleOAuthClientConfiguration Client,HttpClient Http,CloudUploadBenchmarkTests.RequestMeter? Meter)> ContextAsync(bool metered=false)
    {
        var paths=new AppPaths(false);var persisted=new GoogleCredentialStore(paths);var credential=await persisted.LoadCredentialAsync()??throw new InvalidOperationException("Google Drive no conectado");var client=await persisted.LoadClientConfigurationAsync()??throw new InvalidOperationException("Configuración OAuth ausente");var meter=metered?new CloudUploadBenchmarkTests.RequestMeter():null;var http=meter is null?new HttpClient():new HttpClient(meter);http.Timeout=TimeSpan.FromSeconds(100);var api=new GoogleDriveApiClient(http,new GoogleAccessTokenProvider(persisted,new GoogleOAuthService(http,new SystemExternalBrowserLauncher(),GoogleApiEndpoints.Official)),GoogleApiEndpoints.Official,new GoogleUploadSessionStore(paths));return(api,credential,client,http,meter);
    }
    private static bool IsProbe(GoogleDriveItem item)=>item.Name.StartsWith(Prefix,StringComparison.Ordinal)&&item.AppProperties.GetValueOrDefault("DeferredChaos")=="true"&&Guid.TryParseExact(item.AppProperties.GetValueOrDefault("ProbeId"),"N",out _);
    private static async Task DeleteProbeAsync(IGoogleDriveApi api,string id,Guid probe){var root=await api.GetAsync(id);if(root is null)return;if(!IsProbe(root)||root.AppProperties.GetValueOrDefault("ProbeId")!=probe.ToString("N"))throw new InvalidOperationException("Cleanup fuera del probe sintético.");await DeleteChildrenAsync(api,id);await api.DeleteAsync(id);}
    private static async Task DeleteChildrenAsync(IGoogleDriveApi api,string parent){foreach(var child in await api.ListAsync(parent,new Dictionary<string,string>())){if(child.MimeType=="application/vnd.google-apps.folder")await DeleteChildrenAsync(api,child.Id);await api.DeleteAsync(child.Id);if(await api.GetAsync(child.Id) is not null)throw new IOException("Cleanup no confirmado.");}}
    public class PublishTimingProxy:DispatchProxy
    {
        public IImmutableCloudStore Inner=null!;public double PublishedSeconds=-1;public Stopwatch? Watch;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            try{if(method!.Name==nameof(IImmutableCloudStore.WriteStateAsync))return PublishAsync((RemoteCloudState)args![0]!, (CancellationToken)args[1]!);return method.Invoke(Inner,args);}
            catch(TargetInvocationException ex)when(ex.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();throw;}
        }
        private async Task PublishAsync(RemoteCloudState state,CancellationToken ct){await Inner.WriteStateAsync(state,ct);if(Watch is not null)PublishedSeconds=Watch.Elapsed.TotalSeconds;}
    }
}
