using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class GoogleDriveProductiveRetentionRealTests
{
    private const string Prefix="SYNCORE-RETENTION-G-PROBE-";

    [Fact] public async Task G_read_only_orphan_scan_real()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_RETENTION_G_SCAN")!="1")return;
        var output=Environment.GetEnvironmentVariable("SYNCORE_RETENTION_G_SCAN_JSON")??throw new InvalidOperationException("Missing scan JSON path.");
        try
        {
            var (api,credential,_,http)=await ContextAsync();using(http)
            {
                var roots=(await api.ListAsync(credential.RootFolderId!,new Dictionary<string,string>())).Where(IsProbe).Select(x=>new{x.Id,x.Name,Properties=x.AppProperties}).ToArray();
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);await File.WriteAllTextAsync(output,JsonSerializer.Serialize(new{Status="PASS",Count=roots.Length,Resources=roots}));Console.WriteLine($"G_ORPHAN_COUNT={roots.Length}");
            }
        }
        catch(Exception ex){Directory.CreateDirectory(Path.GetDirectoryName(output)!);await File.WriteAllTextAsync(output,JsonSerializer.Serialize(new{Status="FAIL",Count=-1,Error=ex.GetType().Name}));throw;}
    }

    [Fact] public async Task G1_productive_safe_delete_real()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_RETENTION_G1_REAL")!="1")return;
        var f=await Fixture.CreateAsync();try
        {
            var n=(await f.Store.InspectPackageAsync(f.Game,f.N.PackageId))!;var orphanBefore=(await f.Store.InspectPackageAsync(f.Game,f.Orphan.PackageId))!;Assert.Equal("package",orphanBefore.Metadata["gshType"]);var originalParent=Assert.Single((await f.Api.GetAsync(orphanBefore.FileId))!.Parents);var original=await f.Api.DownloadAsync(n.FileId);var corrupt=original.ToArray();corrupt[corrupt.Length/2]^=0x51;
            Assert.True(await DescendsFromAsync(f.Api,n.FileId,f.Root.Id));await f.Api.UpdateContentAsync(n.FileId,corrupt,"application/octet-stream",n.ETag);
            f.Now=f.Start.AddDays(31);var blocked=await f.Gc().RunAsync(f.Game);Assert.Equal(0,blocked.Deleted);Assert.True(blocked.Blocked>0);Assert.Equal("package",(await f.Store.InspectPackageAsync(f.Game,f.Orphan.PackageId))!.Metadata["gshType"]);Assert.False(await f.Audit().CanRunGcAsync(f.Game));Console.WriteLine("G1_CORRUPT_BLOCKS_DELETE=PASS");
            await f.Repo.UpsertPackageAsync(f.N);var repaired=await f.Audit().RunAsync(f.Game,force:true);Assert.Equal(HistoryAuditStage.Completed,repaired.State);Assert.True(repaired.Repaired);Assert.Equal(original,await f.Api.DownloadAsync(n.FileId));Console.WriteLine("G1_EXACT_REPAIR_REAUDIT=PASS");
            var archived=await f.Gc().RunAsync(f.Game);Assert.Equal(0,archived.Deleted);Assert.Equal(0,archived.Blocked);var candidates=await f.Store.ListArchivedPackagesAsync(f.Game);var candidate=Assert.Single(candidates,x=>x.PackageId==f.Orphan.PackageId);Assert.Equal(orphanBefore.FileId,candidate.FileId);Assert.NotEqual(originalParent,candidate.ParentId);Assert.True(await DescendsFromAsync(f.Api,candidate.FileId,f.Root.Id));Assert.Equal(f.Now,candidate.ArchivedUtc);var archivedItem=(await f.Api.GetAsync(candidate.FileId))!;Assert.Equal("orphan-package",archivedItem.AppProperties["gshType"]);Assert.Contains(candidate.ParentId,archivedItem.Parents);Console.WriteLine("G1_DATA_TO_RECOVERY=PASS");
            f.Now=f.Start.AddDays(62);Assert.Equal(1,(await f.Gc().RunAsync(f.Game)).Deleted);Assert.Null(await f.Api.GetAsync(candidate.FileId));Console.WriteLine("G1_IF_MATCH_DELETE_READBACK=PASS");
            await f.AssertProtectedAsync();Console.WriteLine("G1_PROTECTED_SET=PASS");Assert.Equal(0,(await f.Gc().RunAsync(f.Game)).Deleted);Console.WriteLine("G1_IDEMPOTENT=PASS");
        }
        finally{await f.CleanupAsync();Console.WriteLine("G1_CLEANUP_ZERO=PASS");}
    }

    [Fact] public async Task G2_productive_post_delete_crash_restart_real()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_RETENTION_G2_REAL")!="1")return;
        var f=await Fixture.CreateAsync();try
        {
            f.Now=f.Start.AddDays(31);Assert.Equal(0,(await f.Gc().RunAsync(f.Game)).Deleted);var candidate=Assert.Single(await f.Store.ListArchivedPackagesAsync(f.Game));Assert.Equal(f.Orphan.PackageId,candidate.PackageId);Assert.True(await DescendsFromAsync(f.Api,candidate.FileId,f.Root.Id));Console.WriteLine("G2_ELIGIBLE_SYNTHETIC=PASS");
            f.Now=f.Start.AddDays(62);var barrierReached=false;var interrupted=f.Gc(_=>{barrierReached=true;throw new OperationCanceledException("deterministic post-DELETE boundary");});await Assert.ThrowsAsync<OperationCanceledException>(()=>interrupted.RunAsync(f.Game));Assert.True(barrierReached);Assert.Null(await f.Api.GetAsync(candidate.FileId));var journal=JsonSerializer.Deserialize<RetentionGcJournal>(await File.ReadAllTextAsync(Assert.Single(Directory.EnumerateFiles(f.GcJournal,"*.json"))))!;Assert.Equal(RetentionGcStage.Retired,journal.Stage);Console.WriteLine("G2_DELETE_BEFORE_CHECKPOINT=PASS");
            var context=new AppPaths(false,Path.Combine(f.Local,"context-c"),deviceIdOverride:Guid.NewGuid());var db=new SqliteDatabase(context);await db.InitializeAsync();var repo=new CloudStateRepository(db);var freshStore=new GoogleDriveImmutableCloudStore(f.Api,f.Credentials,new SavePackageCodec(),context,retentionClock:()=>f.Now);var audit=new DeferredHistoryAuditService(freshStore,repo,Path.Combine(context.CloudJournalDirectory,"auto-repair"));var resumed=new RetentionGcService(freshStore,audit,f.GcJournal,()=>f.Now);
            var reconciled=await resumed.RunAsync(f.Game);Assert.Equal(1,reconciled.Deleted);Assert.Equal(0,reconciled.Blocked);Assert.Null(await f.Api.GetAsync(candidate.FileId));Console.WriteLine("G2_RESTART_RECONCILED=PASS");
            await f.AssertProtectedAsync();Console.WriteLine("G2_CURRENT_PREVIOUS=PASS");Assert.Equal(0,(await resumed.RunAsync(f.Game)).Deleted);Console.WriteLine("G2_IDEMPOTENT=PASS");
        }
        finally{await f.CleanupAsync();Console.WriteLine("G2_CLEANUP_ZERO=PASS");}
    }

    private sealed class Fixture
    {
        public required IGoogleDriveApi Api;public required HttpClient Http;public required GoogleDriveItem Root;public required MemoryCredentialStore Credentials;public required GoogleDriveImmutableCloudStore Store;public required CloudStateRepository Repo;public required SavePackageRecord N,N1,Orphan;public required string Local,GcJournal;public required Guid Probe,Game,Set;public required DateTimeOffset Start,Now;
        public RetentionGcService Gc(Func<ArchivedPackageCandidate,Task>? afterDelete=null)=>new(Store,Audit(),GcJournal,()=>Now,afterDelete);
        public DeferredHistoryAuditService Audit()=>new(Store,Repo,Path.Combine(Local,"audit-journal"));
        public static async Task<Fixture> CreateAsync()
        {
            var probe=Guid.NewGuid();var game=Guid.NewGuid();var set=CloudIdentity.SaveSetId(game);var local=Path.Combine(Path.GetTempPath(),"SynCore-G-"+probe.ToString("N"));Directory.CreateDirectory(local);
            var (api,persisted,client,http)=await ContextAsync();GoogleDriveItem? root=null;
            try
            {
                var marker=new Dictionary<string,string>{{"DeferredChaos","true"},{"ProbeId",probe.ToString("N")},{"GameId",game.ToString("N")},{"SaveSetId",set.ToString("N")}};
                root=await api.CreateFolderAsync(persisted.RootFolderId!,Prefix+probe.ToString("N"),marker);
                var credentials=new MemoryCredentialStore();await credentials.SaveClientConfigurationAsync(client);await credentials.SaveCredentialAsync(new(){FormatVersion=persisted.FormatVersion,RefreshToken=persisted.RefreshToken,ClientId=persisted.ClientId,AccountId=persisted.AccountId,RootFolderId=root.Id,Scopes=persisted.Scopes.ToList(),AuthorizedUtc=persisted.AuthorizedUtc,LastVerifiedUtc=persisted.LastVerifiedUtc});
                var start=DateTimeOffset.UtcNow.AddDays(-61);var fixture=new Fixture{Api=api,Http=http,Root=root,Credentials=credentials,Local=local,Probe=probe,Game=game,Set=set,Start=start,Now=start,GcJournal=Path.Combine(local,"gc"),Store=null!,Repo=null!,N=null!,N1=null!,Orphan=null!};
                var paths=new AppPaths(false,Path.Combine(local,"device-a"),deviceIdOverride:Guid.NewGuid());var db=new SqliteDatabase(paths);await db.InitializeAsync();fixture.Repo=new CloudStateRepository(db);var codec=new SavePackageCodec();fixture.Store=new GoogleDriveImmutableCloudStore(api,credentials,codec,paths,retentionClock:()=>fixture.Now);
                fixture.N=await PackageAsync(codec,paths,game,set,"N",null);fixture.N1=await PackageAsync(codec,paths,game,set,"N+1",fixture.N.CommitId);fixture.Orphan=await PackageAsync(codec,paths,game,set,"orphan",null);
                var cN=Commit(fixture.N,null);var cN1=Commit(fixture.N1,fixture.N.CommitId);await fixture.Store.PutPackageAsync(fixture.N);await fixture.Store.PutCommitAsync(cN);await fixture.Store.PutPackageAsync(fixture.N1);await fixture.Store.PutCommitAsync(cN1);await fixture.Store.PutPackageAsync(fixture.Orphan);
                await fixture.Store.WriteStateAsync(new(){GameId=game,SaveSetId=set,CurrentCommitId=fixture.N1.CommitId,CurrentPackageId=fixture.N1.PackageId,PreviousCommitId=fixture.N.CommitId,PreviousPackageId=fixture.N.PackageId,OperationId=fixture.N1.OperationId,Sequence=2,HistoryAuditState=HistoryAuditStage.Pending,HistoryAuditTarget=fixture.N1.CommitId,UpdatedUtc=DateTimeOffset.UtcNow});
                return fixture;
            }
            catch{if(root is not null)await DeleteProbeAsync(api,root.Id,probe);http.Dispose();SqliteConnection.ClearAllPools();if(Directory.Exists(local))Directory.Delete(local,true);throw;}
        }
        public async Task AssertProtectedAsync()
        {
            var state=(await Store.ReadStateAsync(Game))!;Assert.Equal(N1.CommitId,state.CurrentCommitId);Assert.Equal(N.CommitId,state.PreviousCommitId);Assert.Equal(N1.CommitId,state.HistoryAuditedThrough);Assert.Equal(N.PackageHash,(await Store.InspectPackageAsync(Game,N.PackageId))!.Sha256);Assert.Equal(N1.PackageHash,(await Store.InspectPackageAsync(Game,N1.PackageId))!.Sha256);
        }
        public async Task CleanupAsync(){await DeleteProbeAsync(Api,Root.Id,Probe);Assert.Null(await Api.GetAsync(Root.Id));SqliteConnection.ClearAllPools();Http.Dispose();if(Directory.Exists(Local))Directory.Delete(Local,true);}
    }
    private static async Task<(IGoogleDriveApi Api,GoogleCredentialRecord Credential,GoogleOAuthClientConfiguration Client,HttpClient Http)> ContextAsync(){var paths=new AppPaths(false);var persisted=new GoogleCredentialStore(paths);var credential=await persisted.LoadCredentialAsync()??throw new InvalidOperationException("credentials missing");var client=await persisted.LoadClientConfigurationAsync()??throw new InvalidOperationException("client configuration missing");var http=new HttpClient{Timeout=TimeSpan.FromSeconds(90)};return(new GoogleDriveApiClient(http,new GoogleAccessTokenProvider(persisted,new GoogleOAuthService(http,new SystemExternalBrowserLauncher(),GoogleApiEndpoints.Official)),GoogleApiEndpoints.Official,new GoogleUploadSessionStore(paths)),credential,client,http);}
    private static bool IsProbe(GoogleDriveItem item)=>item.Name.StartsWith(Prefix,StringComparison.Ordinal)&&item.AppProperties.GetValueOrDefault("DeferredChaos")=="true"&&Guid.TryParseExact(item.AppProperties.GetValueOrDefault("ProbeId"),"N",out _)&&Guid.TryParseExact(item.AppProperties.GetValueOrDefault("GameId"),"N",out _)&&Guid.TryParseExact(item.AppProperties.GetValueOrDefault("SaveSetId"),"N",out _);
    private static async Task<SavePackageRecord> PackageAsync(SavePackageCodec codec,AppPaths paths,Guid game,Guid set,string text,string? parent){var source=Path.Combine(paths.TempDirectory,"source-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(source);await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),text);var op=Guid.NewGuid();return await codec.CreateAsync(source,Path.Combine(paths.CloudPackageDirectory,op.ToString("N")+".gshpack"),game,set,paths.CurrentDeviceId,parent,op);}
    private static RemoteCommit Commit(SavePackageRecord p,string? parent)=>new(){CommitId=p.CommitId,ParentCommitId=parent,PackageId=p.PackageId,PackageHash=p.PackageHash,ManifestHash=p.ManifestHash,GameId=p.GameId,SaveSetId=p.SaveSetId,DeviceId=p.DeviceId,OperationId=p.OperationId,FileCount=1,TotalBytes=p.Size,CreatedUtc=p.CreatedUtc};
    private static async Task<bool> DescendsFromAsync(IGoogleDriveApi api,string id,string root){for(var depth=0;depth<8;depth++){var item=await api.GetAsync(id);if(item is null)return false;if(item.Parents.Contains(root))return true;if(item.Parents.Count!=1)return false;id=item.Parents[0];}return false;}
    private static async Task DeleteProbeAsync(IGoogleDriveApi api,string id,Guid probe){var root=await api.GetAsync(id);if(root is null)return;if(!IsProbe(root)||root.AppProperties.GetValueOrDefault("ProbeId")!=probe.ToString("N"))throw new InvalidOperationException("Cleanup ownership barrier.");await DeleteChildrenAsync(api,id);await api.DeleteAsync(id);}
    private static async Task DeleteChildrenAsync(IGoogleDriveApi api,string parent){foreach(var child in await api.ListAsync(parent,new Dictionary<string,string>())){if(child.MimeType=="application/vnd.google-apps.folder")await DeleteChildrenAsync(api,child.Id);await api.DeleteAsync(child.Id);}}
}
