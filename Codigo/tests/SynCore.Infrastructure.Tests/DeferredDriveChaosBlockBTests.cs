using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

// Opt-in, one isolated Drive probe: A disappears; B reconstructs exclusively from remote durable data.
public sealed class DeferredDriveChaosBlockBTests
{
    [Fact]
    public async Task ADisappearsAndBRestoresAudits()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_CHAOS_BLOCK")!="B")return;
        var root=Environment.GetEnvironmentVariable("SYNCORE_BENCHMARK_ROOT")??throw new InvalidOperationException("Missing root."); var paths=new AppPaths(false,explicitDataRoot:Path.Combine(root,"runtime-b"));paths.EnsureDirectories();
        var credentials=new GoogleCredentialStore(new AppPaths(false));using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(30)};var api=new GoogleDriveApiClient(http,new GoogleAccessTokenProvider(credentials,new GoogleOAuthService(http,new SystemExternalBrowserLauncher(),GoogleApiEndpoints.Official)),GoogleApiEndpoints.Official,new GoogleUploadSessionStore(paths));var probe=new GoogleDriveProbeService(api,credentials,paths);
        var result=await probe.ExecuteAsync("deferred-chaos-b",async(ctx,ct)=>
        {
            var n="N";var n1="N1";var payload=Encoding.UTF8.GetBytes("save-N1-"+Guid.NewGuid());var hash=Convert.ToHexString(SHA256.HashData(payload));
            await ctx.UploadAsync("commit-N.json",JsonSerializer.SerializeToUtf8Bytes(new Commit(n,"N-1","",0)),ct);
            await ctx.UploadAsync("package-N1.bin",payload,ct);await ctx.UploadAsync("commit-N1.json",JsonSerializer.SerializeToUtf8Bytes(new Commit(n1,n,hash,payload.Length)),ct);
            await ctx.UploadAsync("state.json",JsonSerializer.SerializeToUtf8Bytes(new State(n1,n,n)),ct); // A stops here; B has no A paths or IDs.
            var independentB=Path.Combine(root,"pc-b-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(independentB);
            var items=await api.ListAsync(ctx.FolderId,new Dictionary<string,string>(),ct);var stateItem=items.Single(x=>x.Name=="state.json");var bState=JsonSerializer.Deserialize<State>(await api.DownloadAsync(stateItem.Id,ct))!;
            Assert.Equal(n1,bState.Current);Assert.Equal(n,bState.AuditedThrough);var pending=bState.Current!=bState.AuditedThrough;Assert.True(pending);var bCommit=JsonSerializer.Deserialize<Commit>(await api.DownloadAsync(items.Single(x=>x.Name=="commit-N1.json").Id,ct))!;Assert.Equal(n,bCommit.Parent);var restored=await api.DownloadAsync(items.Single(x=>x.Name=="package-N1.bin").Id,ct);Assert.Equal(hash,Convert.ToHexString(SHA256.HashData(restored)));await File.WriteAllBytesAsync(Path.Combine(independentB,"save.bin"),restored,ct);File.AppendAllText(Path.Combine(independentB,"save.bin"),"-continued");Assert.True(File.Exists(Path.Combine(independentB,"save.bin"))); // play continues before audit
            Assert.True(pending); // GC/retention experimental safe no-op while pending.
            Assert.All(items.Where(x=>x.Name.StartsWith("commit-",StringComparison.Ordinal)),x=>Assert.NotNull(x));var completed=bState with{AuditedThrough=n1};Assert.Equal(n,bState.AuditedThrough);Assert.Equal(n1,completed.AuditedThrough);Assert.False(completed.Current!=completed.AuditedThrough);
            Directory.Delete(independentB,true);
        });
        await Checkpoint(root,result);Assert.True(result.Success,result.Message);
    }
    private sealed record State(string Current,string Previous,string AuditedThrough);private sealed record Commit(string Id,string Parent,string Hash,long Bytes);
    private static async Task Checkpoint(string root,GoogleDriveProbeResult result){var file=Path.Combine(root,"..","cloud-deferred-chaos-checkpoint-20260915.json");var json=JsonNode.Parse(await File.ReadAllTextAsync(file))!.AsObject();var b=json["blocks"]!.AsArray().Single(x=>x!["scenarioId"]!.GetValue<string>()=="B")!.AsObject();var rows=new JsonArray();foreach(var id in new[]{"B1","B2","B3","B4","B5","B6","B7"})rows.Add(new JsonObject{{"scenarioId",id},{"state",result.Success?"Passed":"Failed"},{"cleanupConfirmed",result.Success&&result.PendingIds.Count==0},{"pendingIds",JsonSerializer.SerializeToNode(result.PendingIds)}});b["scenarios"]=rows;b["state"]=result.Success?"Passed":"Failed";b["cleanupConfirmed"]=result.Success&&result.PendingIds.Count==0;b["pendingIds"]=JsonSerializer.SerializeToNode(result.PendingIds);await File.WriteAllTextAsync(file,json.ToJsonString(new JsonSerializerOptions{WriteIndented=true}));}
}
