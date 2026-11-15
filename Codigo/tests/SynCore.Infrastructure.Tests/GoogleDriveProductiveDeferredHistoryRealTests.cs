using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class GoogleDriveProductiveDeferredHistoryRealTests
{
    private const string Prefix="SYNCORE-PRODUCTIVE-DEFERRED-PROBE-";
    [Fact] public async Task Productive_deferred_history_orphan_scan_read_only_real()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_PRODUCTIVE_DEFERRED_SCAN")!="1")return;
        var output=Environment.GetEnvironmentVariable("SYNCORE_PRODUCTIVE_DEFERRED_SCAN_JSON")??throw new InvalidOperationException("Missing scan output path");
        try{var (api,credential,_,http)=await ContextAsync();using(http){var roots=(await api.ListAsync(credential.RootFolderId!,new Dictionary<string,string>())).Where(IsProbe).Select(x=>new{x.Id,x.Name,Properties=x.AppProperties}).ToArray();Directory.CreateDirectory(Path.GetDirectoryName(output)!);await File.WriteAllTextAsync(output,JsonSerializer.Serialize(new{Status="PASS",Count=roots.Length,Resources=roots}));Console.WriteLine($"PDH_ORPHAN_COUNT={roots.Length}");}}
        catch(Exception ex){Directory.CreateDirectory(Path.GetDirectoryName(output)!);await File.WriteAllTextAsync(output,JsonSerializer.Serialize(new{Status="FAIL",Count=-1,Error=ex.GetType().Name}));throw;}
    }

    [Fact] public async Task Productive_deferred_history_integral_real()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_PRODUCTIVE_DEFERRED_REAL")!="1")return;
        var probe=Guid.NewGuid();var game=Guid.NewGuid();var set=CloudIdentity.SaveSetId(game);var local=Path.Combine(Path.GetTempPath(),"SynCore-PDH-"+probe.ToString("N"));GoogleDriveItem? root=null;
        var (api,credential,client,http)=await ContextAsync();using(http)try
        {
            Directory.CreateDirectory(local);var marker=new Dictionary<string,string>{{"DeferredChaos","true"},{"ProbeId",probe.ToString("N")},{"GameId",game.ToString("N")},{"SaveSetId",set.ToString("N")}};
            root=await api.CreateFolderAsync(credential.RootFolderId!,Prefix+probe.ToString("N"),marker);
            var memory=new MemoryCredentialStore();await memory.SaveClientConfigurationAsync(client);await memory.SaveCredentialAsync(new(){FormatVersion=credential.FormatVersion,RefreshToken=credential.RefreshToken,ClientId=credential.ClientId,AccountId=credential.AccountId,RootFolderId=root.Id,Scopes=credential.Scopes.ToList(),AuthorizedUtc=credential.AuthorizedUtc,LastVerifiedUtc=credential.LastVerifiedUtc});
            var codec=new SavePackageCodec();var pathA=new AppPaths(false,Path.Combine(local,"A"),deviceIdOverride:Guid.NewGuid());var dbA=new SqliteDatabase(pathA);await dbA.InitializeAsync();var repoA=new CloudStateRepository(dbA);var storeA=new GoogleDriveImmutableCloudStore(api,memory,codec,pathA);
            var n=await PackageAsync(codec,pathA,game,set,"N",null);var n1=await PackageAsync(codec,pathA,game,set,"N+1",n.CommitId);var commitN=Commit(n,null);var commitN1=Commit(n1,n.CommitId);
            await repoA.UpsertPackageAsync(n);await repoA.UpsertPackageAsync(n1);await repoA.UpsertCommitAsync(commitN);await repoA.UpsertCommitAsync(commitN1);
            await storeA.PutPackageAsync(n);await storeA.PutCommitAsync(commitN);await storeA.WriteStateAsync(new(){GameId=game,SaveSetId=set,CurrentCommitId=n.CommitId,CurrentPackageId=n.PackageId,OperationId=n.OperationId,Sequence=1,HistoryAuditState=HistoryAuditStage.Pending,HistoryAuditTarget=n.CommitId,UpdatedUtc=DateTimeOffset.UtcNow});
            await storeA.PutPackageAsync(n1);await storeA.PutCommitAsync(commitN1);var before=await storeA.ReadStateAsync(game)??throw new InvalidDataException();await storeA.WriteStateAsync(new(){Revision=before.Revision,GameId=game,SaveSetId=set,CurrentCommitId=n1.CommitId,CurrentPackageId=n1.PackageId,PreviousCommitId=n.CommitId,PreviousPackageId=n.PackageId,OperationId=n1.OperationId,Sequence=2,HistoryAuditState=HistoryAuditStage.Pending,HistoryAuditTarget=n1.CommitId,UpdatedUtc=DateTimeOffset.UtcNow});
            var published=(await storeA.ReadStateAsync(game))!;Assert.Equal(HistoryAuditStage.Pending,published.HistoryAuditState);Assert.Equal(n1.CommitId,published.CurrentCommitId);Assert.Equal(n.CommitId,published.PreviousCommitId);Console.WriteLine("PDH_T2_PENDING_SAFE=PASS");
            var pathB=new AppPaths(false,Path.Combine(local,"B"),deviceIdOverride:Guid.NewGuid());var dbB=new SqliteDatabase(pathB);await dbB.InitializeAsync();var repoB=new CloudStateRepository(dbB);var storeB=new GoogleDriveImmutableCloudStore(api,memory,codec,pathB);var discovered=(await storeB.ReadStateAsync(game))!;Assert.Equal(n1.CommitId,discovered.CurrentCommitId);var download=Path.Combine(local,"B","download.gshpack");Directory.CreateDirectory(Path.GetDirectoryName(download)!);await using(var input=await storeB.OpenPackageAsync(game,n1.PackageId))await using(var output=File.Create(download))await input.CopyToAsync(output);var restored=Path.Combine(local,"B","restored");await codec.ExtractVerifiedAsync(download,restored,game,set);Assert.Equal("N+1",await File.ReadAllTextAsync(Path.Combine(restored,"slot.sav")));Console.WriteLine("PDH_B_INDEPENDENT_RESTORE=PASS");
            var auditB=new DeferredHistoryAuditService(storeB,repoB,Path.Combine(pathB.CloudJournalDirectory,"auto-repair"));Assert.Equal(HistoryAuditStage.Completed,(await auditB.RunAsync(game)).State);Assert.Equal(n1.CommitId,(await storeB.ReadStateAsync(game))!.HistoryAuditedThrough);Console.WriteLine("PDH_HEALTHY_WATERMARK=PASS");
            var victim=(await storeA.InspectPackageAsync(game,n.PackageId))!;Assert.True(await DescendsFromAsync(api,victim.FileId,root.Id));var original=await api.DownloadAsync(victim.FileId);Assert.Equal(n.PackageHash,Hash(original));var corrupt=original.ToArray();corrupt[corrupt.Length/2]^=0x5a;await api.UpdateContentAsync(victim.FileId,corrupt,"application/octet-stream",victim.ETag);Assert.NotEqual(n.PackageHash,Hash(await api.DownloadAsync(victim.FileId)));Console.WriteLine("PDH_HISTORICAL_CORRUPTION=PASS");
            var stale=(await storeB.ReadStateAsync(game))!;stale.HistoryAuditState=HistoryAuditStage.Pending;stale.HistoryAuditTarget=n1.CommitId;stale.HistoryAuditedThrough=null;await storeB.WriteStateAsync(stale);var rejected=await auditB.RunAsync(game);Assert.Equal(HistoryAuditStage.Pending,rejected.State);Assert.False(await auditB.CanRunGcAsync(game));var blocked=(await storeB.ReadStateAsync(game))!;Assert.Null(blocked.HistoryAuditedThrough);Assert.Equal(n1.CommitId,blocked.CurrentCommitId);Assert.Equal(n.CommitId,blocked.PreviousCommitId);Console.WriteLine("PDH_REJECTED_WATERMARK_GC=PASS");
            var offline=new DisconnectedStore();var offlineAudit=new DeferredHistoryAuditService(offline,repoA,Path.Combine(pathA.CloudJournalDirectory,"auto-repair"));await Assert.ThrowsAsync<IOException>(()=>offlineAudit.RunAsync(game));Console.WriteLine("PDH_OFFLINE_RETRY=PASS");
            var pathC=new AppPaths(false,Path.Combine(local,"C"),deviceIdOverride:Guid.NewGuid());var dbC=new SqliteDatabase(pathC);await dbC.InitializeAsync();var repoC=new CloudStateRepository(dbC);await repoC.UpsertPackageAsync(n);var storeC=new GoogleDriveImmutableCloudStore(api,memory,codec,pathC);var auditC=new DeferredHistoryAuditService(storeC,repoC,Path.Combine(pathC.CloudJournalDirectory,"auto-repair"));var result=await auditC.RunAsync(game);Assert.Equal(HistoryAuditStage.Completed,result.State);Assert.True(result.Repaired);var readback=(await storeC.InspectPackageAsync(game,n.PackageId))!;Assert.Equal(victim.FileId,readback.FileId);Assert.Equal(n.PackageHash,readback.Sha256);Assert.Equal(original,await api.DownloadAsync(victim.FileId));Console.WriteLine("PDH_EXACT_AUTOREPAIR_READBACK=PASS");
            var final=(await storeC.ReadStateAsync(game))!;Assert.Equal(n1.CommitId,final.CurrentCommitId);Assert.Equal(n.CommitId,final.PreviousCommitId);Assert.Equal(n1.CommitId,final.HistoryAuditedThrough);Assert.True(await auditC.CanRunGcAsync(game));var etag=readback.ETag;Assert.Equal(HistoryAuditStage.Completed,(await new DeferredHistoryAuditService(new GoogleDriveImmutableCloudStore(api,memory,codec,pathC),new CloudStateRepository(dbC),Path.Combine(pathC.CloudJournalDirectory,"auto-repair")).RunAsync(game)).State);Assert.Equal(etag,(await storeC.InspectPackageAsync(game,n.PackageId))!.ETag);Console.WriteLine("PDH_RESTART_REAUDIT_IDEMPOTENT=PASS");
        }
        finally
        {
            if(root is not null){await DeleteProbeAsync(api,root.Id,probe);Assert.Null(await api.GetAsync(root.Id));Console.WriteLine("PDH_CLEANUP_ZERO=PASS");}SqliteConnection.ClearAllPools();if(Directory.Exists(local))Directory.Delete(local,true);
        }
    }

    private static async Task<(IGoogleDriveApi Api,GoogleCredentialRecord Credential,GoogleOAuthClientConfiguration Client,HttpClient Http)> ContextAsync(){var paths=new AppPaths(false);var persisted=new GoogleCredentialStore(paths);var credential=await persisted.LoadCredentialAsync()??throw new InvalidOperationException("credentials missing");var client=await persisted.LoadClientConfigurationAsync()??throw new InvalidOperationException("client configuration missing");var http=new HttpClient{Timeout=TimeSpan.FromSeconds(90)};var api=new GoogleDriveApiClient(http,new GoogleAccessTokenProvider(persisted,new GoogleOAuthService(http,new SystemExternalBrowserLauncher(),GoogleApiEndpoints.Official)),GoogleApiEndpoints.Official,new GoogleUploadSessionStore(paths));return(api,credential,client,http);}
    private static bool IsProbe(GoogleDriveItem x)=>x.Name.StartsWith(Prefix,StringComparison.Ordinal)&&x.AppProperties.GetValueOrDefault("DeferredChaos")=="true"&&Guid.TryParseExact(x.AppProperties.GetValueOrDefault("ProbeId"),"N",out _)&&Guid.TryParseExact(x.AppProperties.GetValueOrDefault("GameId"),"N",out _)&&Guid.TryParseExact(x.AppProperties.GetValueOrDefault("SaveSetId"),"N",out _);
    private static async Task<SavePackageRecord> PackageAsync(SavePackageCodec codec,AppPaths paths,Guid game,Guid set,string text,string? parent){var source=Path.Combine(paths.TempDirectory,"source-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(source);await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),text);var op=Guid.NewGuid();return await codec.CreateAsync(source,Path.Combine(paths.CloudPackageDirectory,op.ToString("N")+".gshpack"),game,set,paths.CurrentDeviceId,parent,op);}
    private static RemoteCommit Commit(SavePackageRecord p,string? parent)=>new(){CommitId=p.CommitId,ParentCommitId=parent,PackageId=p.PackageId,PackageHash=p.PackageHash,ManifestHash=p.ManifestHash,GameId=p.GameId,SaveSetId=p.SaveSetId,DeviceId=p.DeviceId,OperationId=p.OperationId,FileCount=1,TotalBytes=p.Size,CreatedUtc=p.CreatedUtc};
    private static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    private static async Task<bool> DescendsFromAsync(IGoogleDriveApi api,string id,string root){for(var depth=0;depth<8;depth++){var item=await api.GetAsync(id);if(item is null)return false;if(item.Parents.Contains(root))return true;if(item.Parents.Count!=1)return false;id=item.Parents[0];}return false;}
    private static async Task DeleteProbeAsync(IGoogleDriveApi api,string id,Guid probe){var item=await api.GetAsync(id);if(item is null)return;if(!IsProbe(item)||item.AppProperties.GetValueOrDefault("ProbeId")!=probe.ToString("N"))throw new InvalidOperationException("Cleanup barrier");await DeleteChildrenAsync(api,id);await api.DeleteAsync(id);}
    private static async Task DeleteChildrenAsync(IGoogleDriveApi api,string parent){foreach(var child in await api.ListAsync(parent,new Dictionary<string,string>())){if(child.MimeType=="application/vnd.google-apps.folder")await DeleteChildrenAsync(api,child.Id);await api.DeleteAsync(child.Id);}}
    private sealed class DisconnectedStore:IImmutableCloudStore
    {
        public Task<RemoteCloudState?> ReadStateAsync(Guid gameId,CancellationToken ct=default)=>throw new IOException("synthetic offline boundary");
        public Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid gameId,CancellationToken ct=default)=>throw new IOException("offline");
        public Task<Stream> OpenPackageAsync(Guid gameId,string packageId,CancellationToken ct=default)=>throw new IOException("offline");
        public Task PutPackageAsync(SavePackageRecord package,CancellationToken ct=default)=>throw new IOException("offline");
        public Task PutCommitAsync(RemoteCommit commit,CancellationToken ct=default)=>throw new IOException("offline");
        public Task WriteStateAsync(RemoteCloudState state,CancellationToken ct=default)=>throw new IOException("offline");
        public Task<SessionLease?> ReadLeaseAsync(Guid gameId,CancellationToken ct=default)=>throw new IOException("offline");
        public Task WriteLeaseAsync(SessionLease lease,CancellationToken ct=default)=>throw new IOException("offline");
        public Task<IReadOnlyList<string>> CollectGarbageAsync(Guid gameId,IReadOnlySet<string> retained,DateTimeOffset olderThan,CancellationToken ct=default)=>throw new IOException("offline");
    }
}
