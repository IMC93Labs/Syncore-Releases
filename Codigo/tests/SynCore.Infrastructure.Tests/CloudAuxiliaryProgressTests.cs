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

public sealed class CloudAuxiliaryProgressTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-aux-progress-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
    private async Task<(GoogleDriveApiClient Api,ResilientCloudEngine Engine,TransferCenterService Transfers,GoogleDriveImmutableCloudStore Store)> Create(Handler handler)
    {
        var paths=new AppPaths(false,root);paths.EnsureDirectories();var center=new TransferCenterService();var credentials=new MemoryCredentialStore();
        var http=new HttpClient(handler);var tokens=new GoogleAccessTokenProvider(credentials,new GoogleOAuthService(http,new NoCallbackBrowser(),GoogleApiEndpoints.Official));tokens.SetTransient("fictitious",DateTimeOffset.UtcNow.AddHours(1));
        var api=new GoogleDriveApiClient(http,tokens,GoogleApiEndpoints.Official,new GoogleUploadSessionStore(paths),center);
        var db=new SqliteDatabase(paths);await db.InitializeAsync();var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);
        var engine=new ResilientCloudEngine(new CloudStateRepository(db),new DurableCloudJournalStore(paths),new StableSnapshotService(),new SavePackageCodec(),new FileImmutableCloudStore(Path.Combine(root,"remote"),new SavePackageCodec()),paths,new AuditTrailService(paths,db),transfers:center,watchdogTiming:new(TimeSpan.FromMilliseconds(400)));
        return(api,engine,center,store);
    }
    private static Task Watch(ResilientCloudEngine engine,Guid id,Func<CancellationToken,Task> action)
        =>(Task)typeof(ResilientCloudEngine).GetMethods(BindingFlags.Instance|BindingFlags.NonPublic).Single(m=>m.Name=="WatchRemoteAsync"&&!m.IsGenericMethod).Invoke(engine,[id,"RecoveryEnsureManualRecovery",action,CancellationToken.None])!;
    [Fact]public async Task DistinctMetadataUnderDifferentChildIdKeepsParentAliveWithoutPublishingSuccess()
    {
        var handler=new Handler{DelayMs=65};var f=await Create(handler);var parent=Guid.NewGuid();var child=Guid.NewGuid();var game=Guid.NewGuid();var watch=Stopwatch.StartNew();
        await Watch(f.Engine,parent,async ct=>{using var scope=((IGoogleDriveTransferScopeApi)f.Api).EnterTransferScope(child,game,"auxiliary");for(var i=0;i<14;i++)await f.Api.GetAsync("item-"+i,ct);});
        Assert.True(watch.ElapsedMilliseconds>=800);Assert.False(f.Transfers.Current.JustCompleted);Assert.False(f.Transfers.Current.HasError);
    }
    [Theory][InlineData(false)][InlineData(true)]public async Task RepeatedUnchangedMetadataOrListingsCannotHideAStalledOperation(bool list)
    {
        var f=await Create(new Handler{DelayMs=35});
        await Assert.ThrowsAsync<TimeoutException>(()=>Watch(f.Engine,Guid.NewGuid(),async ct=>{using var scope=((IGoogleDriveTransferScopeApi)f.Api).EnterTransferScope(Guid.NewGuid(),Guid.NewGuid(),"child");while(true){if(list)await f.Api.ListAsync("same",new Dictionary<string,string>(),ct);else await f.Api.GetAsync("same",ct);}}));
        Assert.False(f.Transfers.Current.JustCompleted);
    }
    [Fact]public async Task ActivityFromAnUnrelatedTaskCannotKeepAnOperationAlive()
    {
        var f=await Create(new Handler{DelayMs=30});using var stop=new CancellationTokenSource();
        var other=Task.Run(async()=>{for(var i=0;i<30;i++)await f.Api.GetAsync("other-"+i,stop.Token);});
        try{await Assert.ThrowsAsync<TimeoutException>(()=>Watch(f.Engine,Guid.NewGuid(),ct=>Task.Delay(Timeout.Infinite,ct)));}
        finally{stop.Cancel();try{await other;}catch(OperationCanceledException){}}
    }
    [Fact]public async Task CancellationStopsOutstandingReadsAndScopesDoNotLeak()
    {
        var handler=new Handler{DelayMs=1000};var f=await Create(handler);using var progress=f.Transfers.ObserveRemoteProgress();using var stop=new CancellationTokenSource(80);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>f.Api.GetAsync("cancel",stop.Token));Assert.Null(progress.Read());Assert.Equal(0,handler.Active);
    }
    [Fact]public async Task ProgressIsScopedDeduplicatedAndFreshAfterRestartOfAnAttempt()
    {
        var center=new TransferCenterService();DateTimeOffset first;
        using(var progress=center.ObserveRemoteProgress())
        {
            center.VerifiedRemoteStep("inventory-before:root");first=progress.Read()!.Value;await Task.Delay(10);
            center.VerifiedRemoteStep("inventory-before:root");Assert.Equal(first,progress.Read());
            using(var child=center.ObserveRemoteProgress()){center.VerifiedRemoteStep("inventory-after:root");Assert.True(progress.Read()>first);Assert.NotNull(child.Read());}
        }
        using(var next=center.ObserveRemoteProgress()){Assert.Null(next.Read());center.VerifiedRemoteStep("inventory-before:root");Assert.True(next.Read()>first);}
    }
    [Fact]public async Task MalformedResponsesNeverCountAsVerifiedProgress()
    {
        var f=await Create(new Handler{DelayMs=30,Malformed=true});
        await Assert.ThrowsAsync<TimeoutException>(()=>Watch(f.Engine,Guid.NewGuid(),async ct=>{while(true){try{await f.Api.GetAsync("bad",ct);}catch(JsonException){}}}));
        Assert.False(f.Transfers.Current.JustCompleted);
    }
    [Fact]public async Task LargeInventoryHasIdenticalFingerprintWithAtMostFourReadsAndLessLatency()
    {
        var handler=new Handler{DelayMs=35};var f=await Create(handler);var entries=new List<string>();
        var folders=Enumerable.Range(0,24).Select(i=>"Folder"+i).ToArray();handler.Tree["root"]=folders.Select(name=>Item(name,name,"application/vnd.google-apps.folder","root",name,"manual-recovery-folder")).ToArray();
        foreach(var name in folders){handler.Tree[name]=[Item(name+"-save","slot.sav","application/octet-stream",name,name+"/slot.sav","manual-recovery-file")];entries.Add("D|"+name);entries.Add("F|"+name+"/slot.sav|"+new string('A',64));}
        var before=Stopwatch.StartNew();await f.Api.ListAsync("root",new Dictionary<string,string>());foreach(var name in folders)await f.Api.ListAsync(name,new Dictionary<string,string>());before.Stop();var baselineRequests=handler.Requests;handler.Requests=0;handler.Maximum=0;
        var after=Stopwatch.StartNew();var result=await Inventory(f.Store);after.Stop();var layout=result.GetType().GetProperty("Layout")!.GetValue(result)!;
        Assert.Equal("237809C3CDBD9A68C13D285BFA983219BBB8750E681B60EEDCA8DE60719936B7",layout.GetType().GetProperty("Fingerprint")!.GetValue(layout));Assert.Equal(48,result.GetType().GetProperty("ItemCount")!.GetValue(result));Assert.Equal(baselineRequests,handler.Requests);Assert.InRange(handler.Maximum,2,4);Assert.Equal(0,handler.Active);
        Assert.True(after.Elapsed<before.Elapsed,$"Sequential={before.ElapsedMilliseconds}ms; bounded={after.ElapsedMilliseconds}ms");
        Console.WriteLine($"AUX_INVENTORY baseline_ms={before.ElapsedMilliseconds} bounded_ms={after.ElapsedMilliseconds} requests={handler.Requests} max_parallel={handler.Maximum}");
    }
    [Theory][InlineData(false)][InlineData(true)]public async Task InventoryStillRejectsCyclesAndPreservesCollisionDetection(bool cycle)
    {
        var handler=new Handler();var f=await Create(handler);
        handler.Tree["root"]=cycle?[Item("root","loop","application/vnd.google-apps.folder","root","loop","manual-recovery-folder")]:[Item("a","Save.sav","application/octet-stream","root","Save.sav","manual-recovery-file"),Item("b","save.sav","application/octet-stream","root","save.sav","manual-recovery-file")];
        if(cycle)await Assert.ThrowsAsync<InvalidDataException>(()=>Inventory(f.Store));else {var result=await Inventory(f.Store);Assert.Null(result.GetType().GetProperty("Layout")!.GetValue(result));}
    }
    private static async Task<object> Inventory(GoogleDriveImmutableCloudStore store)
    {
        var task=(Task)typeof(GoogleDriveImmutableCloudStore).GetMethod("ReadRemoteManualInventoryAsync",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(store,["root",CancellationToken.None,"fixture-verification"] )!;await task;return task.GetType().GetProperty("Result")!.GetValue(task)!;
    }
    private static object Item(string id,string name,string mime,string parent,string relative,string type)=>new{id,name,mimeType=mime,parents=new[]{parent},appProperties=new Dictionary<string,string>{{"gshType",type},{"gshRelative",relative},{"gshSha256",new('A',64)}},version="1"};
    private sealed class Handler:HttpMessageHandler
    {
        internal int DelayMs,Active,Maximum,Requests;internal bool Malformed;internal readonly Dictionary<string,object[]> Tree=[];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            var active=Interlocked.Increment(ref Active);int prior;do{prior=Maximum;if(prior>=active)break;}while(Interlocked.CompareExchange(ref Maximum,active,prior)!=prior);
            try
            {
                Interlocked.Increment(ref Requests);await Task.Delay(DelayMs,ct);if(Malformed)return new(HttpStatusCode.OK){Content=new StringContent("{",Encoding.UTF8,"application/json")};var uri=request.RequestUri!;var query=Uri.UnescapeDataString(uri.Query);var parent=Regex.Match(query,"'([^']+)' in parents");
                var value=parent.Success?(object)new{files=Tree.GetValueOrDefault(parent.Groups[1].Value)??[]}:new{id=uri.Segments[^1],name="fixture",mimeType="application/octet-stream",version="1"};
                return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(value),Encoding.UTF8,"application/json")};
            }finally{Interlocked.Decrement(ref Active);}
        }
    }
}
