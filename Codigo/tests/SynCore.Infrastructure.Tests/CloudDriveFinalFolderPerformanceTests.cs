using System.Diagnostics;
using System.Reflection;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed partial class CloudDriveFinalIntegrationTests
{
    [Fact]
    public async Task RealFolderPreparationBeforeAfter()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_DRIVE_FOLDER_BENCH")!="1")return;
        if(Environment.GetEnvironmentVariable("GSH_REAL_DRIVE_PROBE_APPROVED")!="1")throw new InvalidOperationException("Explicit isolated run approval required");
        var output=Root();Directory.CreateDirectory(output);var c=await Connect(output);using var http=c.Http;
        var run=Guid.NewGuid().ToString("N");var game=Guid.NewGuid();GoogleDriveItem? root=null;
        var rows=new List<object>();var ids=new HashSet<string>();
        try
        {
            root=await c.Api.CreateFolderAsync("root","SYNCORE-CLOUD-FOLDER-BENCH-"+run,new Dictionary<string,string>{{"ProbeRunId",run},{"IsSyntheticProbe","true"}});
            var check=await c.Api.GetAsync(root.Id);Assert.NotNull(check);Assert.Equal(root.Name,check!.Name);Assert.Equal(run,check.AppProperties["ProbeRunId"]);Assert.False(check.Trashed);Assert.Equal("application/vnd.google-apps.folder",check.MimeType);
            await Save(output,"remote-root-verified.json",new{root.Id,root.Name,RunId=run,GameId=game,Verified=true});
            var paths=new AppPaths(false,explicitDataRoot:Path.Combine(output,"runtime"));paths.EnsureDirectories();
            var store=new GoogleDriveImmutableCloudStore(c.Api,CopyCredentials(c.Credential),new SavePackageCodec(),paths);
            var snapshot=new ManualRecoverySnapshot(game,Guid.NewGuid(),"Fictitious folder benchmark","",null,"Save","%DOCUMENTS%","","readme","synthetic-package");
            var required=Enumerable.Range(0,8).SelectMany(i=>new[]{$"branch-{i:D2}",$"branch-{i:D2}/nested",$"branch-{i:D2}/nested/leaf"}).ToArray();
            var sequential=typeof(GoogleDriveImmutableCloudStore).GetMethod("GetOrCreateManualFolderAsync",BindingFlags.Instance|BindingFlags.NonPublic)!;
            var optimized=typeof(GoogleDriveImmutableCloudStore).GetMethod("PrepareManualFoldersAsync",BindingFlags.Instance|BindingFlags.NonPublic)!;
            for(var sample=0;sample<3;sample++)
            foreach(var parallel in sample%2==0?new[]{false,true}:new[]{true,false})
            {
                var group=await c.Api.CreateFolderAsync(root.Id,$"sample-{sample}-"+(parallel?"parallel":"sequential"),new Dictionary<string,string>{{"gshGame",game.ToString("N")},{"ProbeRunId",run}});ids.Add(group.Id);
                var observed=await c.Api.GetAsync(group.Id);Assert.NotNull(observed);Assert.Equal(root.Id,Assert.Single(observed!.Parents));
                c.Meter.Reset();var watch=Stopwatch.StartNew();Dictionary<string,GoogleDriveItem> folders;
                if(parallel)
                    folders=await (Task<Dictionary<string,GoogleDriveItem>>)optimized.Invoke(store,[required,new Dictionary<string,GoogleDriveItem>(),group.Id,snapshot,CancellationToken.None])!;
                else
                {
                    folders=new(StringComparer.OrdinalIgnoreCase);
                    foreach(var relative in required.OrderBy(x=>x.Count(ch=>ch=='/')).ThenBy(x=>x,StringComparer.OrdinalIgnoreCase))
                    {
                        var parent=Path.GetDirectoryName(relative)?.Replace('\\','/');
                        folders[relative]=await (Task<GoogleDriveItem>)sequential.Invoke(store,[string.IsNullOrEmpty(parent)?group.Id:folders[parent].Id,Path.GetFileName(relative),relative,snapshot,CancellationToken.None])!;
                    }
                }
                watch.Stop();var wire=c.Meter.Snapshot();Assert.Equal(required.Length,folders.Count);
                foreach(var (relative,folder) in folders)
                {
                    var parent=Path.GetDirectoryName(relative)?.Replace('\\','/');var expected=string.IsNullOrEmpty(parent)?group.Id:folders[parent].Id;
                    var actual=await c.Api.GetAsync(folder.Id);Assert.NotNull(actual);Assert.Equal(expected,Assert.Single(actual!.Parents));Assert.Equal(game.ToString("N"),actual.AppProperties["gshGame"]);ids.Add(actual.Id);
                }
                rows.Add(new{sample,parallel,seconds=watch.Elapsed.TotalSeconds,folders=folders.Count,wire});await Save(output,"folder-measurements.json",rows);
                Console.WriteLine($"REAL_FOLDER_SAMPLE={sample};PARALLEL={parallel};SECONDS={watch.Elapsed.TotalSeconds:F3}");
            }
            await Save(output,"folder-result.json",new{Success=true,RunId=run,Rows=rows,SameQueriesAndIntegrityChecks=true,Scope="Only preparation of new synthetic directories; not full sync duration"});
        }
        finally
        {
            if(root is not null)
            {
                // This helper can only create folders below the just-verified root. Cleanup
                // rejects any item with a different game marker or unexpected parent/type.
                async Task Remove(string id,string? expectedParent)
                {
                    var current=await c.Api.GetAsync(id);if(current is null)return;
                    Assert.Equal("application/vnd.google-apps.folder",current.MimeType);
                    if(id==root.Id)Assert.Equal(run,current.AppProperties["ProbeRunId"]);
                    else{Assert.Equal(expectedParent,Assert.Single(current.Parents));Assert.Equal(game.ToString("N"),current.AppProperties["gshGame"]);}
                    foreach(var child in await c.Api.ListAsync(id,new Dictionary<string,string>()))await Remove(child.Id,id);
                    await c.Api.DeleteAsync(id);Assert.Null(await c.Api.GetAsync(id));
                }
                await Remove(root.Id,null);foreach(var id in ids)Assert.Null(await c.Api.GetAsync(id));
                await Save(output,"cleanup.json",new{Success=true,RootAbsent=true,VerifiedIds=ids.Count});
            }
        }
    }
}
