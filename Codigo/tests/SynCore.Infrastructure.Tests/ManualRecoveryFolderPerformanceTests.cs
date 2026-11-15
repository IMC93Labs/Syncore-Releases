using System.Diagnostics;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ManualRecoveryFolderPerformanceTests
{
    [Fact]
    public async Task MeasureExistingFolderPreparation()
    {
        var samples=new List<object>();
        for(var repeat=0;repeat<3;repeat++)
        {
            using var run=new Fixture();var watch=Stopwatch.StartNew();
            var folders=await run.Sequential();
            samples.Add(new{repeat,mode="before",milliseconds=watch.Elapsed.TotalMilliseconds,requests=run.Handler.Requests,folders=folders.Count,peak=run.Handler.Peak});
            Assert.Equal(run.Paths.Length,folders.Count);Assert.Equal(1,run.Handler.Peak);
        }
        Write("folders-before.json",samples);
    }

    [Fact]
    public async Task IndependentFoldersAreBoundedAndParentsExistBeforeChildren()
    {
        var samples=new List<object>();
        for(var repeat=0;repeat<3;repeat++)
        {
            using var run=new Fixture();var watch=Stopwatch.StartNew();var folders=await run.Parallel();
            samples.Add(new{repeat,mode="after",milliseconds=watch.Elapsed.TotalMilliseconds,requests=run.Handler.Requests,folders=folders.Count,peak=run.Handler.Peak});
            Assert.Equal(run.Paths.Length,folders.Count);Assert.InRange(run.Handler.Peak,2,4);
            foreach(var relative in run.Paths)
            {
                var parent=Path.GetDirectoryName(relative)?.Replace('\\','/');
                Assert.Contains(string.IsNullOrEmpty(parent)?"staging":folders[parent].Id,folders[relative].Parents);
            }
            var creates=run.Handler.Creates;await run.Parallel();Assert.Equal(creates,run.Handler.Creates);
        }
        Write("folders-after.json",samples);
    }

    [Fact]
    public async Task CancellationPreservesCreatedFoldersAndRetryDoesNotDuplicate()
    {
        using var run=new Fixture();using var ct=new CancellationTokenSource();
        run.Handler.AfterCreate=()=>{if(run.Handler.Creates>=3)ct.Cancel();};
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>run.Parallel(ct.Token));
        run.Handler.AfterCreate=null;var folders=await run.Parallel();
        Assert.Equal(run.Paths.Length,folders.Count);Assert.Equal(run.Paths.Length,run.Handler.Creates);
        Assert.InRange(run.Handler.Peak,1,4);
    }

    [Fact]
    public async Task DuplicateRemoteIdentityStillStopsPreparation()
    {
        using var run=new Fixture();await run.Sequential();run.Handler.Duplicate=true;
        await Assert.ThrowsAnyAsync<InvalidDataException>(()=>run.Parallel());
    }

    private static void Write(string name,object data)
    {
        var output=Environment.GetEnvironmentVariable("SYNCORE_CLOUD_PERF_OUTPUT");
        if(string.IsNullOrWhiteSpace(output))return;
        Directory.CreateDirectory(output);File.WriteAllText(Path.Combine(output,name),JsonSerializer.Serialize(data,new JsonSerializerOptions{WriteIndented=true}));
    }

    private sealed class Fixture:IDisposable
    {
        private readonly string root=Path.Combine(Path.GetTempPath(),"SynCore-folder-perf-"+Guid.NewGuid().ToString("N"));
        public readonly FolderHandler Handler=new();private readonly HttpClient http;
        private readonly GoogleDriveImmutableCloudStore store;
        public readonly string[] Paths=Enumerable.Range(0,12).SelectMany(i=>new[]{$"branch-{i:D2}",$"branch-{i:D2}/nested",$"branch-{i:D2}/nested/leaf"}).ToArray();
        private readonly ManualRecoverySnapshot snapshot=new(Guid.NewGuid(),Guid.NewGuid(),"Fictitious game","","","Save","%DOCUMENTS%","","readme","current");
        public Fixture()
        {
            var paths=new AppPaths(false,explicitDataRoot:root);http=new HttpClient(Handler);
            var credentials=new MemoryCredentialStore();var tokens=new GoogleAccessTokenProvider(credentials,new GoogleOAuthService(http,null!,GoogleApiEndpoints.Official));tokens.SetTransient("synthetic",DateTimeOffset.UtcNow.AddHours(1));
            var api=new GoogleDriveApiClient(http,tokens,GoogleApiEndpoints.Official,new GoogleUploadSessionStore(paths));
            store=new(api,credentials,new SavePackageCodec(),paths);
        }
        public async Task<Dictionary<string,GoogleDriveItem>> Sequential()
        {
            var method=typeof(GoogleDriveImmutableCloudStore).GetMethod("GetOrCreateManualFolderAsync",BindingFlags.Instance|BindingFlags.NonPublic)!;
            var folders=new Dictionary<string,GoogleDriveItem>(StringComparer.OrdinalIgnoreCase);
            foreach(var relative in Paths.OrderBy(x=>x.Count(c=>c=='/')).ThenBy(x=>x,StringComparer.OrdinalIgnoreCase))
            {
                var parent=Path.GetDirectoryName(relative)?.Replace('\\','/');
                folders[relative]=await (Task<GoogleDriveItem>)method.Invoke(store,[string.IsNullOrEmpty(parent)?"staging":folders[parent].Id,Path.GetFileName(relative),relative,snapshot,CancellationToken.None])!;
            }
            return folders;
        }
        public async Task<Dictionary<string,GoogleDriveItem>> Parallel(CancellationToken ct=default)
        {
            var method=typeof(GoogleDriveImmutableCloudStore).GetMethod("PrepareManualFoldersAsync",BindingFlags.Instance|BindingFlags.NonPublic)??throw new InvalidOperationException("Optimized method not implemented");
            return await (Task<Dictionary<string,GoogleDriveItem>>)method.Invoke(store,[Paths,new Dictionary<string,GoogleDriveItem>(),"staging",snapshot,ct])!;
        }
        public void Dispose(){http.Dispose();if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    private sealed class FolderHandler:HttpMessageHandler
    {
        private readonly object gate=new();private readonly Dictionary<string,GoogleDriveItem> items=[];private int active,sequence;
        public int Requests,Creates,Peak;public bool Duplicate;public Action? AfterCreate;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            var running=Interlocked.Increment(ref active);lock(gate){Requests++;Peak=Math.Max(Peak,running);}
            try
            {
                // Identical, deterministic simulated network latency for both passes.
                await Task.Delay(15,ct);
                if(request.Method==HttpMethod.Get)
                {
                    var query=request.RequestUri!.Query.TrimStart('?').Split('&').Select(x=>x.Split('=',2)).Single(x=>x[0]=="q")[1];query=Uri.UnescapeDataString(query);
                    var parent=Regex.Match(query,"'([^']+)' in parents").Groups[1].Value;
                    var filters=Regex.Matches(query,"key='([^']+)' and value='([^']*)'").Select(m=>(m.Groups[1].Value,m.Groups[2].Value)).ToArray();
                    GoogleDriveItem[] matches;lock(gate)matches=items.Values.Where(x=>x.Parents.Contains(parent)&&filters.All(p=>x.AppProperties.GetValueOrDefault(p.Item1)==p.Item2)).ToArray();
                    if(Duplicate&&matches.Length>0)matches=[matches[0],matches[0] with{Id="duplicate"}];
                    return Json(new{files=matches.Select(Wire).ToArray()});
                }
                Assert.Equal(HttpMethod.Post,request.Method);using var body=JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));var doc=body.RootElement;
                var parents=doc.GetProperty("parents").EnumerateArray().Select(x=>x.GetString()!).ToArray();
                var properties=doc.GetProperty("appProperties").EnumerateObject().ToDictionary(x=>x.Name,x=>x.Value.GetString()!);
                GoogleDriveItem created;
                lock(gate)
                {
                    Assert.True(parents.All(p=>p=="staging"||items.ContainsKey(p)),"Child created before parent");
                    created=new("folder-"+(++sequence),doc.GetProperty("name").GetString()!,"application/vnd.google-apps.folder",parents,properties,false,null,null,null,1);items.Add(created.Id,created);Creates++;
                }
                AfterCreate?.Invoke();return Json(Wire(created));
            }
            finally{Interlocked.Decrement(ref active);}
        }
        private static object Wire(GoogleDriveItem item)=>new{id=item.Id,name=item.Name,mimeType=item.MimeType,parents=item.Parents,appProperties=item.AppProperties,trashed=false,version="1"};
        private static HttpResponseMessage Json(object value)=>new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(value),Encoding.UTF8,"application/json")};
    }
}
