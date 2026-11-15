using System.Text.Json;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

// Opt-in forensic recovery for a single synthetic probe journal. No production service is changed.
public sealed class DeferredDriveProbeRecoveryHarnessTests
{
    [Fact]
    public async Task InspectAndReconcileOnlyVerifiedSyntheticProbeResources()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_DEFERRED_PROBE_RECOVERY")!="1")return;
        var root=Environment.GetEnvironmentVariable("SYNCORE_BENCHMARK_ROOT")??throw new InvalidOperationException("Missing isolated probe root.");
        var journalName=Environment.GetEnvironmentVariable("SYNCORE_DEFERRED_PROBE_JOURNAL")??"4627bc1868ad459d88333ff1145a8978.json";
        var runtimeName=Environment.GetEnvironmentVariable("SYNCORE_DEFERRED_PROBE_RUNTIME")??"runtime";
        var journalPath=Path.Combine(root,runtimeName,"Operations","GoogleDriveProbes",journalName);
        var journal=JsonSerializer.Deserialize<GoogleDriveProbeJournal>(await File.ReadAllBytesAsync(journalPath))??throw new InvalidDataException("Invalid probe journal.");
        var productionCredentials=new GoogleCredentialStore(new AppPaths(false));
        using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(30)};
        var oauth=new GoogleOAuthService(http,new SystemExternalBrowserLauncher(),GoogleApiEndpoints.Official);
        var api=new GoogleDriveApiClient(http,new GoogleAccessTokenProvider(productionCredentials,oauth),GoogleApiEndpoints.Official,new GoogleUploadSessionStore(new AppPaths(false,Path.Combine(root,"recovery-runtime"))));
        var report=new List<object>(); var remaining=new List<string>();
        foreach(var id in journal.ResourceIds.Distinct(StringComparer.Ordinal))
        {
            GoogleDriveItem? item;
            try { item=await api.GetAsync(id); }
            catch(Exception ex) { report.Add(new{id,status="inspect-error",error=ex.GetType().Name}); remaining.Add(id); continue; }
            if(item is null){report.Add(new{id,status="absent"});continue;}
            var synthetic=item.AppProperties.GetValueOrDefault("IsSyntheticProbe")=="true"&&item.AppProperties.GetValueOrDefault("ProbeRunId")==journal.ProbeRunId.ToString("N");
            report.Add(new{id,status="present",item.Name,item.MimeType,parents=item.Parents,synthetic});
            if(!synthetic){remaining.Add(id);continue;}
            var removed=false;
            for(var attempt=0;attempt<4&&!removed;attempt++)
            {
                try { await api.DeleteAsync(id); removed=await api.GetAsync(id) is null; }
                catch(Exception ex) when(attempt<3&&(ex is HttpRequestException||ex is GoogleDriveApiException)){await Task.Delay(TimeSpan.FromMilliseconds(250*(1<<attempt)));}
            }
            if(!removed)remaining.Add(id);
        }
        journal.PendingIds=remaining; journal.CleanupVerified=remaining.Count==0; journal.State=journal.CleanupVerified?"RecoveredAndCleaned":"CleanupPending"; journal.Error=journal.CleanupVerified?null:"Verified resources remain or cannot be inspected.";
        await File.WriteAllBytesAsync(journalPath,JsonSerializer.SerializeToUtf8Bytes(journal,new JsonSerializerOptions{WriteIndented=true}));
        await File.WriteAllBytesAsync(Path.Combine(root,"recovery-inspection.json"),JsonSerializer.SerializeToUtf8Bytes(report,new JsonSerializerOptions{WriteIndented=true}));
        Assert.Empty(remaining);
    }
}
