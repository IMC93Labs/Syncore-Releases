using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

// Every positive NR evidence below is a protocol fixture, NOT a claim of GPU execution.
public sealed class Dlss5OfficialCapabilityTests
{
    private const string RuntimeHash="AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private static readonly DateTimeOffset Started=new(2026,10,4,10,0,0,TimeSpan.Zero);
    private static Dlss5Gpu Gpu(string name="NVIDIA GeForce RTX 5070",uint vendor=0x10de,uint? arch=10,string? driver="617.14",string luid="luid_0x00000000_0x00012345")=>new(luid,vendor,0x2820,1,name,arch,driver);
    [Theory]
    [InlineData("NVIDIA GeForce RTX 5050")][InlineData("NVIDIA GeForce RTX 5060")][InlineData("NVIDIA GeForce RTX 5060 Ti")]
    [InlineData("NVIDIA GeForce RTX 5070")][InlineData("NVIDIA GeForce RTX 5070 Ti")][InlineData("NVIDIA GeForce RTX 5080")]
    [InlineData("NVIDIA GeForce RTX 5090")][InlineData("NVIDIA GeForce RTX 5070 Laptop GPU")][InlineData("NVIDIA GeForce RTX 5055 Laptop GPU")]
    public void BlackwellGeForce50FamilyDoesNotUseAnSkuWhitelist(string name)=>Assert.True(Dlss5Capabilities.Supports(Gpu(name)));
    [Theory]
    [InlineData("NVIDIA GeForce RTX 4070 Laptop GPU",0x10de,8)][InlineData("NVIDIA GeForce RTX 3080",0x10de,7)]
    [InlineData("NVIDIA GeForce RTX 2080",0x10de,6)][InlineData("NVIDIA RTX PRO 5000 Blackwell",0x10de,10)]
    [InlineData("NVIDIA RTX 5000",0x10de,10)][InlineData("NVIDIA GeForce RTX 5090",0x1002,10)]
    [InlineData("NVIDIA GeForce RTX 5090",0x10de,9)]
    public void UnsupportedVendorFamilyOrArchitectureCannotEnableNr(string name,int vendor,int arch)=>Assert.False(Dlss5Capabilities.Supports(Gpu(name,(uint)vendor,(uint)arch)));
    [Fact]public void MissingDriverOrArchitectureIsNotSupport(){Assert.False(Dlss5Capabilities.Supports(Gpu(driver:null)));Assert.False(Dlss5Capabilities.Supports(Gpu(arch:null)));}
    [Fact]public void ProcessGpuCannotBeInferredFromSystemWideUsageOrHybridCopyEngine()
    {
        var samples=new[]{(4,"rtx50","3D",99d),(7,"igpu","Copy",90d),(7,"rtx40","3D",3d)};
        Assert.Equal("rtx40",Dlss5Capabilities.RenderingLuid(samples,7));Assert.Null(Dlss5Capabilities.RenderingLuid(samples,8));
        Assert.Null(Dlss5Capabilities.RenderingLuid(samples.Append((7,"rtx50","3D",1d)),7));
    }
    [Fact]public void HistoricalPrototypeIsNotInTheProductionAssembly()
    {
        Assert.Null(typeof(MainWindow).Assembly.GetType("SynCore.App.Services.ExperimentalDlss5Prototype"));
        Assert.Null(Dlss5Orchestration.Shared.Find(new(7,Started,"game.exe"),Gpu()));
    }
    [Fact]public async Task Rtx4070RejectsWithoutBackendDownloadPreparationOrGameChangesEvenWithOldApproval()
    {
        using var fixture=new Fixture(Gpu("NVIDIA GeForce RTX 4070 Laptop GPU",arch:8));
        File.WriteAllText(Path.Combine(fixture.Root,"experimental-dlss5.json"),"{\"ForceRtx50\":true}");
        await fixture.Service.RefreshAsync(7,Started);await fixture.Service.SetEnabledAsync(7,Started,true);
        var state=fixture.Service.Capture(7,Started);Assert.Equal("No disponible en esta GPU",state.Text);Assert.False(state.Available);Assert.False(state.Active);
        Assert.Equal(0,fixture.Catalog.Calls);Assert.Equal(0,fixture.Backend.Preparations);Assert.Equal("original",File.ReadAllText(fixture.GameFile));
    }
    [Fact]public async Task ExperimentalRouteIsClearlyLabeledAlsoOnRtx50WithoutBypassingEvidence()
    {
        using var fixture=new Fixture(Gpu());fixture.Backend.Experimental=true;
        await fixture.Service.RefreshAsync(7,Started);Assert.Contains("Experimental",fixture.Service.Capture(7,Started).Text);
        await fixture.Service.SetEnabledAsync(7,Started,true);Assert.True(fixture.Service.Capture(7,Started).Active);Assert.Contains("Experimental",fixture.Service.Capture(7,Started).Text);
        await fixture.Service.SetEnabledAsync(7,Started,false);Assert.False(fixture.Service.Capture(7,Started).Active);
    }
    [Theory][InlineData("NVIDIA GeForce RTX 5070")][InlineData("NVIDIA GeForce RTX 5080")][InlineData("NVIDIA GeForce RTX 5090")]
    public async Task SimulatedRtx50UsesConfirmedTransitionsAndTheSameControlCenterCommands(string name)
    {
        using var fixture=new Fixture(Gpu(name));var store=new Store();var shell=new ConsoleShellService(store,new ConsolePreferencesService(store));await shell.InitializeAsync();
        var session=new GameSession{TrackedProcessId=7,TrackedProcessStartUtc=Started,Status=GameSessionStatus.Running};
        var controls=new ControlCenterQuickCoordinator(shell,()=>session,()=>"fixture",dlss5:fixture.Service);
        await fixture.Service.RefreshAsync(7,Started);Assert.True(controls.Capture().DlssAvailable);Assert.Equal("OFF",controls.Capture().DlssStatus);
        await controls.ApplyAsync(new("dlss-enable","True"));Assert.Equal(ControlCenterDlssState.Active,controls.Capture().DlssState);
        await controls.ApplyAsync(new("dlss-enable","False"));Assert.Equal("OFF",controls.Capture().DlssStatus);Assert.NotEqual(ControlCenterDlssState.Active,controls.Capture().DlssState);
        await controls.ApplyAsync(new("dlss-enable","True"));Assert.Equal(ControlCenterDlssState.Active,controls.Capture().DlssState);
        await fixture.Service.RefreshAsync(null,null);Assert.False(fixture.Service.Capture(null,null).Active);Assert.Equal("original",File.ReadAllText(fixture.GameFile));
        var phases=File.ReadLines(fixture.Journal).Select(line=>JsonDocument.Parse(line).RootElement.GetProperty("phase").GetInt32()).ToArray();
        Assert.Contains((int)Dlss5Phase.Preparing,phases);Assert.Contains((int)Dlss5Phase.Activating,phases);Assert.Contains((int)Dlss5Phase.Active,phases);
    }
    [Fact]public async Task NativeRouteDoesNotInstallProxiesOrPrepareFiles()
    {
        using var fixture=new Fixture(Gpu());fixture.Backend.Native=true;await fixture.Service.RefreshAsync(7,Started);await fixture.Service.SetEnabledAsync(7,Started,true);
        Assert.True(fixture.Service.Capture(7,Started).Active);Assert.Equal(0,fixture.Backend.Preparations);Assert.Equal("original",File.ReadAllText(fixture.GameFile));
    }
    [Theory][InlineData(false)][InlineData(true)]public async Task PartialPreparationAndUnconfirmedActivationRollBackRealIsolatedFiles(bool interrupted)
    {
        using var fixture=new Fixture(Gpu());fixture.Backend.Interrupt=interrupted;fixture.Backend.Unconfirmed=!interrupted;
        await fixture.Service.RefreshAsync(7,Started);await fixture.Service.SetEnabledAsync(7,Started,true);
        Assert.Equal(Dlss5Phase.Error,fixture.Service.Capture(7,Started).Phase);Assert.False(fixture.Service.Capture(7,Started).Active);
        Assert.Equal("original",File.ReadAllText(fixture.GameFile));Assert.False(File.Exists(Path.Combine(fixture.Game,"added.dll")));Assert.True(fixture.Backend.Restores>0);
    }
    [Fact]public async Task FailedActivationShowsItsReasonAndCanBeRetriedAfterTheGameWasRestored()
    {
        using var fixture=new Fixture(Gpu());fixture.Backend.Unconfirmed=true;
        await fixture.Service.RefreshAsync(7,Started);await fixture.Service.SetEnabledAsync(7,Started,true);
        var failed=fixture.Service.Capture(7,Started);
        Assert.Equal(Dlss5Phase.Error,failed.Phase);Assert.True(failed.Available);Assert.False(failed.Active);Assert.Contains("NR no confirmado",failed.Detail);
        Assert.Contains("NR no confirmado",fixture.Service.Describe(7,Started));Assert.Equal("original",File.ReadAllText(fixture.GameFile));
        fixture.Backend.Unconfirmed=false;await fixture.Service.SetEnabledAsync(7,Started,true);
        Assert.True(fixture.Service.Capture(7,Started).Active);
    }
    [Fact]public async Task RetriesAfterFailedActivationAreLimitedPerGameSession()
    {
        using var fixture=new Fixture(Gpu());fixture.Backend.Unconfirmed=true;await fixture.Service.RefreshAsync(7,Started);
        for(var attempt=0;attempt<3;attempt++)await fixture.Service.SetEnabledAsync(7,Started,true);
        var latched=fixture.Service.Capture(7,Started);Assert.Equal(Dlss5Phase.Error,latched.Phase);Assert.False(latched.Available);
        fixture.Backend.Unconfirmed=false;await fixture.Service.SetEnabledAsync(7,Started,true);
        Assert.False(fixture.Service.Capture(7,Started).Active);Assert.Equal("original",File.ReadAllText(fixture.GameFile));
    }
    [Fact]public async Task UnsupportedDriverAndUnconfirmedBackendCannotStartPreparing()
    {
        using var fixture=new Fixture(Gpu(driver:"500.0"));await fixture.Service.RefreshAsync(7,Started);await fixture.Service.SetEnabledAsync(7,Started,true);Assert.False(fixture.Service.Capture(7,Started).Available);Assert.Equal(0,fixture.Backend.Preparations);
    }
    [Fact]public void InstalledOrStaleEvidenceWrongPidAdapterAndFramesDoNotConfirmNr()
    {
        var gpu=Gpu();var session=new Dlss5Session(7,Started,"game.exe");var route=new Dlss5Route(Dlss5RouteKind.Native,RuntimeHash,new(600,0),true);
        var proof=new Dlss5Evidence(7,Started,gpu.Luid,RuntimeHash,"D3D12",true,true,10,10,true,false,DateTimeOffset.UtcNow);
        Assert.True(Dlss5Service.Confirms(proof,session,gpu,route,9));
        foreach(var bad in new[]{proof with{CreateFeatureSucceeded=false},proof with{FeatureReady=false},proof with{Evaluations=0},proof with{FramesProcessed=0},proof with{Pid=8},proof with{Started=Started.AddSeconds(1)},proof with{AdapterLuid="igpu"},proof with{RuntimeSha256=new('B',64)},proof with{Timestamp=DateTimeOffset.UtcNow.AddSeconds(-10)},proof with{Enabled=false}})
            Assert.False(Dlss5Service.Confirms(bad,session,gpu,route,0));
        Assert.False(Dlss5Service.Confirms(proof,session,gpu,route,10));
    }
    [Fact]public async Task OffAcknowledgementBeforeCommandCannotConfirmTheTransition()
    {
        using var fixture=new Fixture(Gpu());await fixture.Service.RefreshAsync(7,Started);await fixture.Service.SetEnabledAsync(7,Started,true);
        Assert.True(fixture.Service.Capture(7,Started).Active);fixture.Backend.OldOff=true;
        await fixture.Service.SetEnabledAsync(7,Started,false);
        Assert.Equal(Dlss5Phase.Error,fixture.Service.Capture(7,Started).Phase);Assert.False(fixture.Service.Capture(7,Started).Active);
        Assert.Equal("original",File.ReadAllText(fixture.GameFile));Assert.True(fixture.Backend.Restores>0);
    }
    [Fact]public async Task JournalUsesOnlyFreshTelemetryOfTheSameRealSession()
    {
        using var fixture=new Fixture(Gpu());await fixture.Service.RefreshAsync(7,Started);
        fixture.Service.RecordTelemetry(7,Started,new(DateTimeOffset.UtcNow,FramesPerSecond:60));
        await fixture.Service.SetEnabledAsync(7,Started,true);
        using(var log=JsonDocument.Parse(File.ReadLines(fixture.Journal).Last()))Assert.Equal(60,log.RootElement.GetProperty("metrics").GetProperty("FramesPerSecond").GetDouble());
        fixture.Service.RecordTelemetry(8,Started,new(DateTimeOffset.UtcNow,FramesPerSecond:99));
        await fixture.Service.SetEnabledAsync(7,Started,false);
        using(var log=JsonDocument.Parse(File.ReadLines(fixture.Journal).Last()))Assert.Equal(JsonValueKind.Null,log.RootElement.GetProperty("metrics").ValueKind);
    }
    [Fact]public async Task OfficialPackageRequiresPinnedHashSignatureAndPermittedSource()
    {
        using var fixture=new Fixture(Gpu());var bytes=Encoding.UTF8.GetBytes("isolated signature fixture, not an NR binary");var handler=new Download(bytes);using var http=new HttpClient(handler);var cache=Path.Combine(fixture.Root,"downloads");
        var package=new OfficialDlss5Package(new("https://download.nvidia.com/test/nr.dll"),Convert.ToHexString(SHA256.HashData(bytes)),"fixture",new("https://developer.nvidia.com/license"),true);
        var store=new OfficialDlss5PackageStore(http,cache,_=>true);var path=await store.GetAsync(package,default);Assert.Equal(bytes,File.ReadAllBytes(path));
        foreach(var bad in new[]{package with{Download=new("https://github.com/RankFTW/RHI/releases/download/test/nr.dll")},package with{Download=new("http://download.nvidia.com/nr.dll")},package with{RedistributionReviewed=false}})
            await Assert.ThrowsAsync<InvalidOperationException>(()=>store.GetAsync(bad,default));
        await Assert.ThrowsAsync<IOException>(()=>store.GetAsync(package with{Sha256=new('B',64)},default));
        await Assert.ThrowsAsync<IOException>(()=>new OfficialDlss5PackageStore(http,cache,_=>false).GetAsync(package,default));
        Assert.Empty(Directory.GetFiles(cache,"*.partial"));
    }
    [Fact]public async Task LiveRtx4070DetectionWhenExplicitlyRequested()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_TEST_LIVE_DLSS5_CAPABILITY")!="1")return;
        var probe=new WindowsDlss5HardwareProbe();var result=await probe.ReadAsync(null,null,default);Assert.Contains(result.Adapters,g=>g.Vendor==0x10de&&g.Model.Contains("4070")&&g.Architecture==8&&!string.IsNullOrWhiteSpace(g.Driver));
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../artifacts/dlss5-rtx50"));Directory.CreateDirectory(root);
        var service=new Dlss5Service(probe,Dlss5Orchestration.Shared,Path.Combine(root,"live-capability.jsonl"));await service.RefreshAsync(null,null);
        Assert.Equal("No disponible en esta GPU",service.Capture(null,null).Text);Assert.False(service.Capture(null,null).Available);
        File.WriteAllText(Path.Combine(root,"live-hardware.json"),JsonSerializer.Serialize(new{At=DateTimeOffset.UtcNow,Hardware=result,State=service.Capture(null,null)},new JsonSerializerOptions{WriteIndented=true}));
    }
    [Fact]public void ControlCenterDisabledGpuAndActiveStatesAreLegibleAndNavigateAt1080And4K()=>WpfTestHost.Run(async()=>
    {
        var view=new ControlCenterView();var canvas=new Canvas();canvas.Children.Add(view);var window=new Window{Content=canvas,ShowActivated=false,ShowInTaskbar=false,Left=-10000};
        try
        {
            foreach(var scale in new[]{1d,2d})
            {
                window.Width=1920*scale;window.Height=1080*scale;view.Height=960;view.LayoutTransform=new ScaleTransform(scale,scale);window.Show();
                view.SetQuickSnapshot(new(false,true,true,true,true,true,true,true,7,Started,"fixture","60 Hz",DlssStatus:"No disponible en esta GPU"));
                view.BeginNavigation();for(int i=0;i<30&&view.FocusedQuickKey!="section-3";i++)view.Navigate(ControlCenterNavigation.Down);view.Navigate(ControlCenterNavigation.Accept);view.Navigate(ControlCenterNavigation.Down);
                await view.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ContextIdle);view.UpdateLayout();
                Assert.Equal("dlss-enable",view.FocusedQuickKey);var toggle=Descendants<CheckBox>(Descendants<Border>(view).Single(b=>Equals(b.Tag,"dlss-enable"))).Single();Assert.False(toggle.IsEnabled);Assert.Null(toggle.IsChecked);
                Assert.Equal("No disponible en esta GPU",toggle.ToolTip);Assert.Equal(Visibility.Collapsed,toggle.Visibility);Assert.Contains(Descendants<TextBlock>(view),t=>t.Text=="No disponible"&&t.IsVisible);Assert.DoesNotContain(Descendants<Border>(view),b=>Equals(b.Tag,"dlss-state"));var row=Descendants<Border>(view).Single(b=>Equals(b.Tag,"dlss-enable"));var scroll=(ScrollViewer)view.FindName("MainScroll");var bounds=row.TransformToAncestor(scroll).TransformBounds(new Rect(row.RenderSize));Assert.True(bounds.Bottom<=scroll.ViewportHeight+1);
                view.SetQuickSnapshot(new(false,true,true,true,true,true,true,true,7,Started,"fixture","60 Hz",DlssState:ControlCenterDlssState.Active,DlssAvailable:true,DlssStatus:"Activo"));Assert.True(toggle.IsEnabled);Assert.True(toggle.IsChecked);Assert.Equal(Visibility.Visible,toggle.Visibility);Assert.Equal("dlss-enable",view.FocusedQuickKey);Assert.Equal(5,view.QuickControlCount);Assert.Equal("ON",toggle.ToolTip);
                view.SetQuickSnapshot(new(false,true,true,true,true,true,true,true,7,Started,"fixture","60 Hz",DlssAvailable:true,DlssStatus:"OFF"));Assert.False(toggle.IsChecked);
                foreach(var phase in new[]{"Preparando…","Activando…","Desactivando…","Error"})
                {view.SetQuickSnapshot(new(false,true,true,true,true,true,true,true,7,Started,"fixture","60 Hz",DlssStatus:phase+" · Experimental"));Assert.False(toggle.IsEnabled);Assert.Equal(phase+" · Experimental",toggle.ToolTip);Assert.Contains(Descendants<TextBlock>(view),t=>t.IsVisible&&t.Text==phase);}
            }
        }finally{window.Close();}
    });
    private static IEnumerable<T> Descendants<T>(DependencyObject root)where T:DependencyObject{for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var child=VisualTreeHelper.GetChild(root,i);if(child is T value)yield return value;foreach(var next in Descendants<T>(child))yield return next;}}
    private sealed class Store:ISettingsRepository{private readonly Dictionary<string,string> values=[];public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));public Task SetAsync(string key,string value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}}
    private sealed class Download(byte[] bytes):HttpMessageHandler{protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(bytes),RequestMessage=request});}
    private sealed class Hardware(Dlss5Gpu gpu,string exe):IDlss5HardwareProbe{public Task<Dlss5HardwareObservation> ReadAsync(int? pid,DateTimeOffset? start,CancellationToken ct)=>Task.FromResult(new Dlss5HardwareObservation([gpu],pid is null?null:gpu.Luid,exe,pid is not null));}
    private sealed class Catalog(Backend backend):IDlss5BackendCatalog{public int Calls;public IDlss5Backend? Find(Dlss5Session session,Dlss5Gpu gpu){Calls++;return backend;}}
    private sealed class Backend(string game):IDlss5Backend
    {
        public bool Native,Interrupt,Unconfirmed,OldOff,Experimental;public int Preparations,Restores;private bool enabled;private long frames;private string Backup=>Path.Combine(Path.GetDirectoryName(game)!,"backup");
        public Task<Dlss5Route?> AnalyzeAsync(Dlss5Session session,Dlss5Gpu gpu,CancellationToken ct)=>Task.FromResult<Dlss5Route?>(new(Native?Dlss5RouteKind.Native:Dlss5RouteKind.Adapted,RuntimeHash,new(600,0),true){Experimental=Experimental});
        public Task PrepareAsync(Dlss5Session session,Dlss5Route route,CancellationToken ct){Preparations++;if(Directory.Exists(Backup))return Task.CompletedTask;var source=Path.Combine(Path.GetDirectoryName(game)!,"payload.dll");File.WriteAllText(source,"prepared");ExperimentalGameFileTransaction.Prepare(game,Backup,new Dictionary<string,string>{{"original.dll",source},{"added.dll",source}},true);if(Interrupt)throw new IOException("interrupted fixture");return Task.CompletedTask;}
        public Task SetEnabledAsync(Dlss5Session session,bool value,CancellationToken ct){enabled=value;if(value)frames++;return Task.CompletedTask;}
        public Task<Dlss5Evidence?> ReadEvidenceAsync(Dlss5Session session,CancellationToken ct)=>Task.FromResult<Dlss5Evidence?>(new(session.Pid,session.Started,"luid_0x00000000_0x00012345",RuntimeHash,"D3D12",!Unconfirmed,!Unconfirmed,frames,Unconfirmed?0:frames,enabled,!enabled,DateTimeOffset.UtcNow.AddSeconds(OldOff&&!enabled?-1:0)));
        public Task RestoreAsync(Dlss5Session session,CancellationToken ct){Restores++;if(Directory.Exists(Backup))ExperimentalGameFileTransaction.Restore(Backup);return Task.CompletedTask;}
    }
    private sealed class Fixture:IDisposable
    {
        public readonly string Root=Path.Combine(Path.GetTempPath(),"syncore-official-nr-"+Guid.NewGuid());public string Game=>Path.Combine(Root,"game");public string GameFile=>Path.Combine(Game,"original.dll");public string Journal=>Path.Combine(Root,"events.jsonl");public readonly Backend Backend;public readonly Catalog Catalog;public readonly Dlss5Service Service;
        public Fixture(Dlss5Gpu gpu){Directory.CreateDirectory(Game);File.WriteAllText(GameFile,"original");Backend=new(Game);Catalog=new(Backend);Service=new(new Hardware(gpu,Path.Combine(Game,"game.exe")),Catalog,Journal);}
        public void Dispose()=>Directory.Delete(Root,true);
    }
}
