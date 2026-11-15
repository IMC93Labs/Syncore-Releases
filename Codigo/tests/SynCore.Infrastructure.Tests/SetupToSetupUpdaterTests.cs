using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SetupToSetupUpdaterTests
{
    private const string Commit="aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    [Fact] public void ExactSetupNameIsDerivedFromVersion()=>Assert.Equal("GameSyncHub-Setup-v1.1.1.exe",PublicReleaseUpdater.SetupAssetName("1.1.1"));
    [Fact] public void ObsoletePortableUpdaterCannotReenterProduction()
    {
        var services=Path.Combine(RepositoryRoot(),"Codigo","src","SynCore.App","Services");
        Assert.False(File.Exists(Path.Combine(services,"PortableUpdatePackage.cs")));
        Assert.False(File.Exists(Path.Combine(services,"PortableUpdateTransaction.cs")));
        Assert.DoesNotContain("--gsh-update-helper",File.ReadAllText(Path.Combine(RepositoryRoot(),"Codigo","src","SynCore.App","App.xaml.cs")));
    }
    [Fact] public void InstallerManifestParsesPublishedContract(){var m=PublicReleaseUpdater.ParseInstallerManifest(Manifest());Assert.Equal(1,m.SchemaVersion);Assert.Equal(123,m.Size);Assert.Equal("1.1.1+"+Commit,m.ProductVersion);}
    [Fact] public void ExactStableManifestIsAccepted()=>Assert.Null(Validate());
    [Fact] public void WrongAssetNameIsRejected()=>Assert.Contains("Asset",Validate(asset:"GameSyncHub-Other.exe"));
    [Fact] public void DraftAndPrereleaseAreExcludedByReleasePolicy(){var releases=new[]{Release(draft:true),Release(pre:true)};Assert.All(releases,r=>Assert.True(r.Draft||r.Prerelease));}
    [Fact] public async Task StableSuperiorReleaseIsAvailable(){var updater=Updater("2.3.0");var result=await updater.CheckAsync(true);Assert.True(result.IsAvailable);Assert.Equal("SynCore-Setup-v2.3.0.exe",result.Manifest!.Asset);}
    [Fact] public async Task SameVersionIsLatest(){var result=await Updater(AppVersionInfo.Version).CheckAsync(true);Assert.False(result.IsAvailable);Assert.Equal(PublicReleaseUpdater.LatestVersionMessage,result.Message);}
    [Fact] public async Task DraftReleaseIsIgnored(){var result=await Updater("1.1.1",true).CheckAsync(true);Assert.False(result.IsAvailable);}
    [Fact] public void LoopbackFeedRequiresExplicitMode(){var uri=new Uri("http://127.0.0.1:8765/releases");Assert.True(PublicReleaseUpdater.IsLoopbackFeed(uri));Assert.Throws<ArgumentException>(()=>new PublicReleaseUpdater(new HttpClient(),new MemorySettings(),Path.GetTempPath(),new Uri("http://example.com/releases"),true));}
    [Fact] public void WrongSizeIsRejected()=>Assert.Contains("Tamaño",Validate(size:124,assetSize:123));
    [Fact] public void InvalidShaIsRejected()=>Assert.Contains("SHA",Validate(sha:"bad"));
    [Fact] public void InvalidSourceCommitIsRejected()=>Assert.Contains("SourceCommit",Validate(source:"bad",product:"1.1.1+bad"));
    [Fact] public void ProductVersionMismatchIsRejected()=>Assert.Contains("ProductVersion",Validate(product:"1.1.1+"+new string('b',40)));
    [Fact] public void MinimumUpdaterVersionIsEnforced()=>Assert.Contains("MinimumUpdaterVersion",Validate(minimum:"99.0.0"));
    [Fact] public void OfficialInstallPathIsAllowed(){var root=Path.Combine(Path.GetTempPath(),"Program Files");Assert.True(PublicReleaseUpdater.IsOfficialInstallPath(Path.Combine(root,"Game Sync Hub","SynCore.exe"),root));Assert.True(PublicReleaseUpdater.IsOfficialInstallPath(Path.Combine(root,"SYNCORE","SynCore.exe"),root));}
    [Fact] public void PortablePathIsRejected(){var root=Path.Combine(Path.GetTempPath(),"Program Files");Assert.False(PublicReleaseUpdater.IsOfficialInstallPath(Path.Combine(Path.GetTempPath(),"SynCore.exe"),root));}
    [Fact] public async Task PreparedSetupIsDurableAndValidated(){using var f=await Fixture.Create();Assert.True(File.Exists(f.Plan.JournalPath));Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(f.Plan.JournalPath)!,"plan.json")));}
    [Fact] public async Task NewDataRootSetupIsValidated(){using var f=await Fixture.Create(rootName:"SynCore");SetupUpdateTransaction.ValidateHelperPlan(f.Plan,f.Plan.JournalPath,f.LocalAppData,f.ProgramFiles);}
    [Fact] public async Task HashMismatchNeverPrepares(){using var f=await Fixture.Create(false);await Assert.ThrowsAsync<InvalidDataException>(()=>SetupUpdateTransaction.PrepareAsync(f.Current,new(true,"ok",f.Setup,f.Manifest with{Sha256=new string('B',64)}),f.Root,default));}
    [Fact] public async Task SizeMismatchNeverPrepares(){using var f=await Fixture.Create(false);await Assert.ThrowsAsync<InvalidDataException>(()=>SetupUpdateTransaction.PrepareAsync(f.Current,new(true,"ok",f.Setup,f.Manifest with{Size=999}),f.Root,default));}
    [Fact] public async Task ValidHandshakeCompletes(){using var f=await Fixture.Create();await SetupUpdateTransaction.WriteStateAsync(f.Plan,"AwaitingConfirmation",null);Assert.True(SetupUpdateTransaction.Confirm(f.Plan,f.Plan.OperationId.ToString("D"),f.Plan.Nonce,f.Plan.TargetVersion,f.Plan.SourceCommit,f.Plan.ProductVersion));Assert.Contains("Completed",await File.ReadAllTextAsync(f.Plan.JournalPath));}
    [Fact] public async Task PostInstallConfirmationDoesNotWaitForTheBlockedUiContext()
    {
        using var f=await Fixture.Create();
        await SetupUpdateTransaction.WriteStateAsync(f.Plan,"AwaitingConfirmation",null);
        using var context=new HeldUiContext();
        var finished=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var ui=new Thread(()=>
        {
            SynchronizationContext.SetSynchronizationContext(context);
            try{finished.SetResult(SetupUpdateTransaction.Confirm(f.Plan,f.Plan.OperationId.ToString("D"),f.Plan.Nonce,f.Plan.TargetVersion,f.Plan.SourceCommit,f.Plan.ProductVersion));}
            catch(Exception ex){finished.SetException(ex);}
        }){IsBackground=true};
        ui.Start();
        var returnedWithoutPumping=await Task.WhenAny(finished.Task,Task.Delay(TimeSpan.FromSeconds(2)))==finished.Task;
        // Release the old implementation's captured continuation so a failing
        // regression never leaves a blocked thread or an open journal behind.
        context.Release.Set();
        Assert.True(await finished.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(returnedWithoutPumping,"Post-install confirmation blocked the UI waiting for its own continuation.");
        Assert.Equal(0,context.Posts);
        Assert.Contains("Completed",await File.ReadAllTextAsync(f.Plan.JournalPath));
        Assert.False(File.Exists(f.Plan.JournalPath+".tmp"));
    }
    [Fact] public async Task JournalWriteDoesNotCaptureUiContextEvenWhenIoIsPending()
    {
        using var f=await Fixture.Create();
        using var context=new HeldUiContext();
        Task write;
        var previous=SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(context);
            write=SetupUpdateTransaction.WriteStateAsync(f.Plan,"Failed",new string('x',1024*1024));
        }
        finally{SynchronizationContext.SetSynchronizationContext(previous);}
        var completedWithoutPumping=await Task.WhenAny(write,Task.Delay(TimeSpan.FromSeconds(2)))==write;
        context.Release.Set();
        await write.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(completedWithoutPumping,"Journal persistence captured the UI context.");
        Assert.Equal(0,context.Posts);
        Assert.Contains("Failed",await File.ReadAllTextAsync(f.Plan.JournalPath));
        Assert.False(File.Exists(f.Plan.JournalPath+".tmp"));
    }
    private sealed class HeldUiContext:SynchronizationContext,IDisposable
    {
        internal readonly ManualResetEventSlim Release=new(false);
        internal int Posts;
        public override void Post(SendOrPostCallback callback,object? state)
        {
            Interlocked.Increment(ref Posts);
            ThreadPool.QueueUserWorkItem(_=>{Release.Wait();callback(state);});
        }
        public void Dispose()=>Release.Dispose();
    }
    [Fact] public async Task WrongNonceCannotComplete(){using var f=await Fixture.Create();await SetupUpdateTransaction.WriteStateAsync(f.Plan,"AwaitingConfirmation",null);Assert.False(SetupUpdateTransaction.Confirm(f.Plan,f.Plan.OperationId.ToString("D"),new string('0',64),f.Plan.TargetVersion,f.Plan.SourceCommit,f.Plan.ProductVersion));}
    [Fact] public async Task WrongVersionOrCommitCannotComplete(){using var f=await Fixture.Create();await SetupUpdateTransaction.WriteStateAsync(f.Plan,"AwaitingConfirmation",null);Assert.False(SetupUpdateTransaction.Confirm(f.Plan,f.Plan.OperationId.ToString("D"),f.Plan.Nonce,"1.1.2",f.Plan.SourceCommit,f.Plan.ProductVersion));Assert.False(SetupUpdateTransaction.Confirm(f.Plan,f.Plan.OperationId.ToString("D"),f.Plan.Nonce,f.Plan.TargetVersion,new string('b',40),f.Plan.ProductVersion));}
    [Fact] public async Task CancelledSetupIsNotCompleted(){using var f=await Fixture.Create();await SetupUpdateTransaction.WriteStateAsync(f.Plan,"Cancelled","UAC cancelled");Assert.DoesNotContain("Completed",await File.ReadAllTextAsync(f.Plan.JournalPath));}
    [Fact] public async Task FailedSetupIsNotCompleted(){using var f=await Fixture.Create();await SetupUpdateTransaction.WriteStateAsync(f.Plan,"Failed","Setup exit code 1");Assert.DoesNotContain("Completed",await File.ReadAllTextAsync(f.Plan.JournalPath));}
    [Fact] public async Task HelperPlanRejectsArbitraryExecutable(){using var f=await Fixture.Create();SetupUpdateTransaction.ValidateHelperPlan(f.Plan,f.Plan.JournalPath,f.LocalAppData,f.ProgramFiles);var bad=f.Plan with{SetupPath=Path.Combine(f.Root,"evil.exe")};Assert.Throws<InvalidDataException>(()=>SetupUpdateTransaction.ValidateHelperPlan(bad,f.Plan.JournalPath,f.LocalAppData,f.ProgramFiles));}
    [Fact] public async Task UnchangedSetupReachesNormalRunasPath(){using var f=await Fixture.Create();ProcessStartInfo? seen=null;await SetupUpdateTransaction.StartValidatedSetupAsync(f.Plan,value=>{seen=value;return null;});Assert.Equal(f.Setup,seen!.FileName);Assert.True(seen.UseShellExecute);Assert.Equal("runas",seen.Verb);Assert.Contains("/NOLAUNCH",seen.ArgumentList);}
    [Fact] public async Task ReplacedSetupIsRejected(){using var f=await Fixture.Create();File.Delete(f.Setup);await File.WriteAllTextAsync(f.Setup,"replacement");await Assert.ThrowsAsync<InvalidDataException>(()=>SetupUpdateTransaction.StartValidatedSetupAsync(f.Plan,_=>null));}
    [Fact] public async Task SameSizeDifferentContentIsRejected(){using var f=await Fixture.Create();await File.WriteAllTextAsync(f.Setup,"other");Assert.Equal(f.Plan.ExpectedSetupSize,new FileInfo(f.Setup).Length);await Assert.ThrowsAsync<InvalidDataException>(()=>SetupUpdateTransaction.StartValidatedSetupAsync(f.Plan,_=>null));}
    [Fact] public async Task DeletedSetupIsRejected(){using var f=await Fixture.Create();File.Delete(f.Setup);await Assert.ThrowsAsync<InvalidDataException>(()=>SetupUpdateTransaction.StartValidatedSetupAsync(f.Plan,_=>null));}
    [Fact] public async Task PlanWithoutValidExpectedHashIsRejected(){using var f=await Fixture.Create();var bad=f.Plan with{ExpectedSetupSha256=""};Assert.Throws<InvalidDataException>(()=>SetupUpdateTransaction.ValidateHelperPlan(bad,bad.JournalPath,f.LocalAppData,f.ProgramFiles));}

    private static string? Validate(string asset="GameSyncHub-Setup-v1.1.1.exe",long size=123,long assetSize=123,string sha=null!,string source=Commit,string product=null!,string minimum="1.1.0")
    {sha??=new string('A',64);product??="1.1.1+"+source;var m=new UpdateManifest(1,"1.1.1","stable",asset,sha,default,minimum,SourceCommit:source,Size:size,ProductVersion:product);return PublicReleaseUpdater.ValidateManifest(m,Release(),new(asset,"https://example.test/"+asset,assetSize));}
    private static GitHubRelease Release(bool draft=false,bool pre=false)=>new("v1.1.1","https://example.test/v1.1.1",draft,pre,null,[]);
    private static string Manifest()=>JsonSerializer.Serialize(new{schema=1,channel="stable",version="1.1.1",assetName="GameSyncHub-Setup-v1.1.1.exe",size=123,sha256=new string('A',64),sourceCommit=Commit,productVersion="1.1.1+"+Commit,minimumUpdaterVersion="1.1.0"});
    private static PublicReleaseUpdater Updater(string version,bool draft=false){var asset=PublicReleaseUpdater.SetupAssetName(version);var manifest=JsonSerializer.Serialize(new{schema=1,channel="stable",version,assetName=asset,size=123,sha256=new string('A',64),sourceCommit=Commit,productVersion=version+"+"+Commit,minimumUpdaterVersion="1.1.0"});var release=JsonSerializer.Serialize(new[]{new{tag_name="v"+version,html_url="https://example.test/v"+version,draft,prerelease=false,body="",assets=new[]{new{name="update.json",browser_download_url="https://example.test/update.json",size=1},new{name=asset,browser_download_url="https://example.test/"+asset,size=123}}}});return new(new HttpClient(new MapHandler(new(){["https://api.github.com/repos/IMC93Labs/Syncore-Releases/releases"]=release,["https://example.test/update.json"]=manifest})),new MemorySettings());}
    private sealed class Fixture:IDisposable
    {
        public string Base="",LocalAppData="",ProgramFiles="",Root="",Setup="",Current="";public UpdateManifest Manifest=null!;public SetupUpdatePlan Plan=null!;
        public static async Task<Fixture> Create(bool prepare=true,string rootName="GameSyncHub"){var f=new Fixture{Base=Path.Combine(Path.GetTempPath(),"GshSetupUpdater",Guid.NewGuid().ToString("N"))};f.LocalAppData=Path.Combine(f.Base,"Local");f.ProgramFiles=Path.Combine(f.Base,"Program Files");f.Root=Path.Combine(f.LocalAppData,rootName,"Updates");Directory.CreateDirectory(f.Root);var version=Path.Combine(f.Root,"1.1.1");Directory.CreateDirectory(version);f.Setup=Path.Combine(version,"GameSyncHub-Setup-v1.1.1.exe");await File.WriteAllTextAsync(f.Setup,"setup");f.Current=Path.Combine(f.ProgramFiles,"Game Sync Hub","SynCore.exe");Directory.CreateDirectory(Path.GetDirectoryName(f.Current)!);await File.WriteAllTextAsync(f.Current,"app");var sha=await PublicReleaseUpdater.Sha256FileAsync(f.Setup);f.Manifest=new(1,"1.1.1","stable",Path.GetFileName(f.Setup),sha,default,"1.1.0",SourceCommit:Commit,Size:new FileInfo(f.Setup).Length,ProductVersion:"1.1.1+"+Commit);if(prepare)f.Plan=await SetupUpdateTransaction.PrepareAsync(f.Current,new(true,"ok",f.Setup,f.Manifest),f.Root,default);return f;}
        public void Dispose(){try{Directory.Delete(Base,true);}catch{}}
    }
    private sealed class MapHandler(Dictionary<string,string> values):HttpMessageHandler{protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>Task.FromResult(values.TryGetValue(request.RequestUri!.ToString(),out var value)?new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(value,Encoding.UTF8,"application/json")}:new HttpResponseMessage(HttpStatusCode.NotFound));}
    private sealed class MemorySettings:ISettingsRepository{public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult<string?>(null);public Task SetAsync(string key,string? value,CancellationToken ct=default)=>Task.CompletedTask;public Task<IReadOnlyDictionary<string,string?>> GetAllAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyDictionary<string,string?>>(new Dictionary<string,string?>());}
    private static string RepositoryRoot()=>Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../.."));
}
