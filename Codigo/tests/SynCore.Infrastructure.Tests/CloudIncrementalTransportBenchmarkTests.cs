using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

// Transport feasibility only. No production format, HEAD, CAS, GC or manual recovery is replaced.
public sealed class CloudIncrementalTransportBenchmarkTests
{
    [Fact]
    public async Task OptInRealIncrementalTransportWithFullReferenceVerification()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_INCREMENTAL_TRANSPORT_BENCHMARK")!="1")return;
        var root=Environment.GetEnvironmentVariable("SYNCORE_BENCHMARK_ROOT")??throw new InvalidOperationException("Missing isolated output root");
        var paths=new AppPaths(false,explicitDataRoot:Path.Combine(root,"runtime"));paths.EnsureDirectories();
        var credentials=new GoogleCredentialStore(new AppPaths(false));
        var meter=new CloudUploadBenchmarkTests.RequestMeter();using var http=new HttpClient(meter){Timeout=TimeSpan.FromSeconds(100)};
        var api=new GoogleDriveApiClient(http,new GoogleAccessTokenProvider(credentials,new GoogleOAuthService(http,new SystemExternalBrowserLauncher(),GoogleApiEndpoints.Official)),GoogleApiEndpoints.Official,new GoogleUploadSessionStore(paths));
        var probe=new GoogleDriveProbeService(api,credentials,paths);var rows=new List<object>();
        var result=await probe.ExecuteAsync("incremental-transport-only-20260915",async(context,ct)=>
        {
            var folder=await context.CreateFolderAsync("Synthetic objects and manifests",ct);
            var active=Path.Combine(paths.Root,"SyntheticSave");Directory.CreateDirectory(active);
            var game=Guid.NewGuid();var set=Guid.NewGuid();var codec=new SavePackageCodec();var snapshots=new StableSnapshotService();
            var objects=new Dictionary<string,string>();
            for(var iteration=0;iteration<5;iteration++)
            {
                var large=iteration>=3;var changed=iteration==0?12:iteration is 1 or 3?1:2;
                var random=new Random(9271+iteration);
                for(var i=0;i<changed;i++){var index=iteration>0&&large?i+2:i;var data=new byte[index<2?32*1024:2*1024*1024];random.NextBytes(data);await File.WriteAllBytesAsync(Path.Combine(active,$"save-{index:D2}.sav"),data,ct);}
                await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"history-23",ct);
                meter.Reset();var total=Stopwatch.StartNew();var stage=Stopwatch.StartNew();
                var snapshot=await snapshots.CreateAsync(active,Path.Combine(paths.Root,$"Snapshot-{iteration}"),ct:ct);var snapshotSeconds=stage.Elapsed.TotalSeconds;
                stage.Restart();var package=await codec.CreateAsync(snapshot.Path,Path.Combine(paths.CloudPackageDirectory,$"transport-{iteration}.gshpack"),game,set,paths.CurrentDeviceId,null,Guid.NewGuid(),ct:ct);var valid=await codec.ValidateAsync(package.LocalPath,game,set,ct);var sealPackageSeconds=stage.Elapsed.TotalSeconds;
                stage.Restart();var entries=valid.Manifest.Entries.Where(e=>!e.IsDirectory).ToArray();var hashes=new Dictionary<string,string>();
                foreach(var e in entries){await using var file=File.OpenRead(Path.Combine(snapshot.Path,e.RelativePath));hashes[e.RelativePath]=Convert.ToHexString(await SHA256.HashDataAsync(file,ct));Assert.Equal(e.Sha256,hashes[e.RelativePath]);}
                var hashingSeconds=stage.Elapsed.TotalSeconds;
                stage.Restart();var missing=entries.Where(e=>!objects.ContainsKey(e.Sha256)).ToArray();var dedupeSeconds=stage.Elapsed.TotalSeconds;
                var uploaded=new System.Collections.Concurrent.ConcurrentDictionary<string,string>();stage.Restart();
                await Parallel.ForEachAsync(missing,new ParallelOptions{MaxDegreeOfParallelism=4,CancellationToken=ct},async(e,t)=>
                {
                    var item=await api.UploadAsync(new(Guid.NewGuid(),folder.Id,e.Sha256,Path.Combine(snapshot.Path,e.RelativePath),"application/octet-stream",new Dictionary<string,string>{{"synthetic","true"}}),t);uploaded[e.Sha256]=item.Id;
                });
                var uploadSeconds=stage.Elapsed.TotalSeconds;foreach(var pair in uploaded)objects[pair.Key]=pair.Value;
                // Verify ALL references, including reused objects. Never just trust stored appProperties.
                stage.Restart();await Parallel.ForEachAsync(entries,new ParallelOptions{MaxDegreeOfParallelism=4,CancellationToken=ct},async(e,t)=>
                {
                    var bytes=await api.DownloadAsync(objects[e.Sha256],t);Assert.Equal(e.Size,bytes.LongLength);Assert.Equal(e.Sha256,Convert.ToHexString(SHA256.HashData(bytes)));
                });var verificationSeconds=stage.Elapsed.TotalSeconds;
                var manifest=new{schema="LAB-NOT-PRODUCTION",game,iteration,files=entries.Select(e=>new{path=e.RelativePath,size=e.Size,sha256=e.Sha256,objectId=objects[e.Sha256]}).ToArray()};
                var manifestBytes=JsonSerializer.SerializeToUtf8Bytes(manifest);var manifestPath=Path.Combine(paths.TempDirectory,$"manifest-{iteration}.json");await File.WriteAllBytesAsync(manifestPath,manifestBytes,ct);
                stage.Restart();var remoteManifest=await api.UploadAsync(new(Guid.NewGuid(),folder.Id,$"manifest-{iteration}.json",manifestPath,"application/json",new Dictionary<string,string>{{"synthetic","true"}}),ct);
                Assert.Equal(Convert.ToHexString(SHA256.HashData(manifestBytes)),Convert.ToHexString(SHA256.HashData(await api.DownloadAsync(remoteManifest.Id,ct))));var manifestSeconds=stage.Elapsed.TotalSeconds;
                rows.Add(new{iteration,changedFiles=changed,changedBytes=missing.Sum(e=>e.Size),snapshotSeconds,sealPackageSeconds,hashingSeconds,dedupeSeconds,uploadSeconds,verificationSeconds,manifestSeconds,transportAndLocalSeconds=total.Elapsed.TotalSeconds,network=meter.Snapshot(),manifestBytes=manifestBytes.Length,verifiedReferences=entries.Length,excludes="durable remote queue, HEAD/CAS publication, history, manual recovery, GC, crash recovery"});
                await File.WriteAllTextAsync(Path.Combine(root,"transport-measurements.json"),JsonSerializer.Serialize(rows,new JsonSerializerOptions{WriteIndented=true}),ct);
            }
        });
        await File.WriteAllTextAsync(Path.Combine(root,"probe-result.json"),JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));Assert.True(result.Success,result.Message);
    }
}
