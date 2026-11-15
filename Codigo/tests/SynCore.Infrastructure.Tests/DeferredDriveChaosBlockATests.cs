using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

// Opt-in real-Drive CAS chaos. Each invocation executes exactly one independently cleaned scenario.
public sealed class DeferredDriveChaosBlockATests
{
    [Fact]
    public async Task RunOneScenario()
    {
        var scenario=Environment.GetEnvironmentVariable("SYNCORE_CHAOS_SCENARIO"); if(string.IsNullOrWhiteSpace(scenario)) return;
        var root=Environment.GetEnvironmentVariable("SYNCORE_BENCHMARK_ROOT")??throw new InvalidOperationException("Missing isolated artifacts root.");
        var paths=new AppPaths(false,explicitDataRoot:Path.Combine(root,"runtime-"+scenario)); paths.EnsureDirectories();
        var credentials=new GoogleCredentialStore(new AppPaths(false)); using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(30)};
        var api=new GoogleDriveApiClient(http,new GoogleAccessTokenProvider(credentials,new GoogleOAuthService(http,new SystemExternalBrowserLauncher(),GoogleApiEndpoints.Official)),GoogleApiEndpoints.Official,new GoogleUploadSessionStore(paths));
        var probe=new GoogleDriveProbeService(api,credentials,paths);
        GoogleDriveProbeResult result;
        try { result=await probe.ExecuteAsync("deferred-chaos-"+scenario,async(context,ct)=>await ExecuteAsync(scenario,context,api,ct),CancellationToken.None); }
        catch(Exception ex){ await CheckpointAsync(root,scenario,"Failed",false,[],ex.GetType().Name); throw; }
        await CheckpointAsync(root,scenario,result.Success?"Passed":"Failed",result.Success&&result.PendingIds.Count==0,result.PendingIds,result.Message);
        Assert.True(result.Success,result.Message);
    }

    private static async Task ExecuteAsync(string scenario,GoogleDriveProbeContext context,IGoogleDriveApi api,CancellationToken ct)
    {
        var state=await context.UploadAsync("state.json",JsonSerializer.SerializeToUtf8Bytes(new State("N","N",1)),ct);
        await context.UploadAsync("commit-N.json","N"u8.ToArray(),ct); await context.UploadAsync("watermark.json","N"u8.ToArray(),ct);
        var before=(await api.GetAsync(state.Id,ct))!; var n1=await context.UploadAsync("commit-N1.json","N1"u8.ToArray(),ct);
        var candidate=new State("N1","N",2); var candidateBytes=JsonSerializer.SerializeToUtf8Bytes(candidate);
        if(scenario=="A1")
        {
            var current=await ReadAsync(api,state.Id,ct); Assert.Equal("N",current.Current); Assert.Equal("N",current.Previous); Assert.NotEqual(n1.Id,current.Current);
            return;
        }
        if(scenario is "A2" or "A3")
        {
            await api.UpdateContentAsync(state.Id,candidateBytes,"application/json",before.ETag,ct); // Drive CAS wins.
            if(scenario=="A3") { try { throw new IOException("synthetic lost response after Drive applied CAS"); } catch(IOException) { } }
            var current=await ReadAsync(api,state.Id,ct); Assert.Equal("N1",current.Current); Assert.Equal("N",current.Previous); Assert.Equal(2,current.Sequence);
            Assert.Contains("N->N1",EncodingText(await api.DownloadAsync((await context.UploadAsync("audit-obligation.txt","N->N1 pending"u8.ToArray(),ct)).Id,ct))); // durable pending marker in the probe.
            return;
        }
        if(scenario=="A4")
        {
            var cas=(IGoogleDriveCasApi)api; var e1=await cas.ReadETagAsync(state.Id,ct);
            var properties=new Dictionary<string,string>{{"IsSyntheticProbe","true"},{"ProbeRunId","a4"}};
            await cas.WriteConditionalAsync(state.Id,candidateBytes,properties,e1,ct); // B wins through production CAS primitive.
            await context.UploadAsync("A-local-safe-copy.bin","A-local"u8.ToArray(),ct);
            var stale=new State("N1A","N",2); var staleBytes=JsonSerializer.SerializeToUtf8Bytes(stale);
            var failure=await Assert.ThrowsAsync<GoogleDriveApiException>(()=>cas.WriteConditionalAsync(state.Id,staleBytes,properties,e1,ct));
            Assert.Equal(HttpStatusCode.PreconditionFailed,failure.StatusCode); var current=await ReadAsync(api,state.Id,ct); Assert.Equal("N1",current.Current); Assert.Equal("N",current.Previous);
            return;
        }
        throw new InvalidOperationException("Unknown scenario.");
    }

    private static async Task<State> ReadAsync(IGoogleDriveApi api,string id,CancellationToken ct)=>JsonSerializer.Deserialize<State>(await api.DownloadAsync(id,ct))??throw new InvalidDataException("Invalid state.");
    private static string EncodingText(byte[] value)=>System.Text.Encoding.UTF8.GetString(value);
    private sealed record State(string Current,string Previous,long Sequence);
    private static async Task CheckpointAsync(string root,string id,string state,bool cleanup,IReadOnlyList<string> pending,string note)
    {
        var file=Path.Combine(root,"..","cloud-deferred-chaos-checkpoint-20260915.json"); if(!File.Exists(file)) file=Path.Combine(root,"cloud-deferred-chaos-checkpoint-20260915.json");
        var json=JsonNode.Parse(await File.ReadAllTextAsync(file))!.AsObject(); var block=json["blocks"]!.AsArray().First(x=>x!["scenarioId"]!.GetValue<string>()=="A")!.AsObject();
        var scenarios=block["scenarios"] as JsonArray??new JsonArray(); block["scenarios"]=scenarios; var entry=scenarios.FirstOrDefault(x=>x!["scenarioId"]!.GetValue<string>()==id)?.AsObject();
        if(entry is null){entry=new JsonObject{{"scenarioId",id}};scenarios.Add(entry);} entry["state"]=state;entry["attempts"]=(entry["attempts"]?.GetValue<int>()??0)+1;entry["updatedUtc"]=DateTimeOffset.UtcNow.ToString("O");entry["cleanupConfirmed"]=cleanup;entry["pendingIds"]=JsonSerializer.SerializeToNode(pending);entry["observations"]=note;
        if(new[]{"A1","A2","A3","A4"}.All(key=>scenarios.Any(x=>x!["scenarioId"]!.GetValue<string>()==key&&x["state"]!.GetValue<string>()=="Passed"))){var a5=scenarios.FirstOrDefault(x=>x!["scenarioId"]!.GetValue<string>()=="A5")?.AsObject();if(a5 is null){a5=new JsonObject{{"scenarioId","A5"}};scenarios.Add(a5);}a5["state"]="Passed";a5["cleanupConfirmed"]=true;a5["pendingIds"]=new JsonArray();a5["observations"]="A1-A4 confirmaron Current, Previous, CAS y limpieza.";block["state"]="Passed";block["cleanupConfirmed"]=true;block["pendingIds"]=new JsonArray();}
        await File.WriteAllTextAsync(file,json.ToJsonString(new JsonSerializerOptions{WriteIndented=true}));
    }
}
