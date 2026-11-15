using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SynCoreOsdO3Tests
{
    [Fact] public async Task SurvivingAuxiliaryProcessWithoutRendererCannotKeepOwnOverlayVisible()
    {
        var renderer=true;using var h=await Harness(OsdMode.Own,false,rendererVisible:_=>renderer);Assert.True(h.Overlay.IsVisible);
        renderer=false;h.Provider.Emit(Snapshot(60,16.7));Assert.False(h.Overlay.IsVisible);Assert.True(h.Provider.Running);
        renderer=true;h.Provider.Emit(Snapshot(60,16.7));Assert.True(h.Overlay.IsVisible);
        renderer=false;await h.Apply();Assert.False(h.Overlay.IsVisible);
    }
    [Fact] public async Task LateHardwareSamplesCannotReshowOverlayAfterSessionEnds()
    {
        using var h=await Harness(OsdMode.Own,false);Assert.True(h.Overlay.IsVisible);
        h.Launcher.Active=null;await h.Host.ApplySessionAsync(Session(GameSessionStatus.Completed));
        for(var i=0;i<10;i++)h.Provider.Emit(Snapshot(60,16.7,25,40));
        Assert.False(h.Overlay.IsVisible);Assert.Equal(OsdLifecycleState.Idle,h.Host.State);
        h.Launcher.Active=Session(GameSessionStatus.Running);await h.Apply();Assert.True(h.Overlay.IsVisible);
    }
    [Fact] public async Task NewInstallDefaultsToDisabledWithoutSurprise(){var p=await new ConsolePreferencesService(new MemorySettings()).LoadAsync();Assert.Equal(OsdMode.Disabled,p.Osd.Mode);Assert.Equal(OsdPosition.TopRight,p.Osd.Position);Assert.True(p.Osd.ShowFps&&p.Osd.ShowFrameTime&&p.Osd.ShowCpu&&p.Osd.ShowGpu&&p.Osd.ShowRam&&p.Osd.ShowVram);}
    [Fact] public async Task LegacyRtssEnabledMigratesToRtss(){var db=new MemorySettings();await db.SetAsync(ConsolePreferencesService.Key,"{\"SchemaVersion\":13,\"PerformanceOverlayShortcut\":true}");Assert.Equal(OsdMode.Rtss,(await new ConsolePreferencesService(db).LoadAsync()).Osd.Mode);}
    [Fact] public async Task LegacyRtssDisabledMigratesToDisabled(){var db=new MemorySettings();await db.SetAsync(ConsolePreferencesService.Key,"{\"SchemaVersion\":13,\"PerformanceOverlayShortcut\":false}");Assert.Equal(OsdMode.Disabled,(await new ConsolePreferencesService(db).LoadAsync()).Osd.Mode);}
    [Fact] public async Task ModePersists(){var h=await Persistence();h.Value.Osd.Mode=OsdMode.Auto;await h.Service.SaveAsync(h.Value);Assert.Equal(OsdMode.Auto,(await h.Service.LoadAsync()).Osd.Mode);}
    [Fact] public async Task PositionPersists(){var h=await Persistence();h.Value.Osd.Position=OsdPosition.BottomLeft;await h.Service.SaveAsync(h.Value);Assert.Equal(OsdPosition.BottomLeft,(await h.Service.LoadAsync()).Osd.Position);}
    [Fact] public async Task MetricSelectionPersists(){var h=await Persistence();h.Value.Osd.ShowFps=false;h.Value.Osd.ShowGpu=false;h.Value.Osd.ShowVram=false;await h.Service.SaveAsync(h.Value);var p=await h.Service.LoadAsync();Assert.False(p.Osd.ShowFps);Assert.False(p.Osd.ShowGpu);Assert.False(p.Osd.ShowVram);Assert.True(p.Osd.ShowCpu);}
    [Fact] public async Task PcAndConsoleUseSameBackingInstance(){var shell=await Shell();var osd=shell.Preferences.Osd;var pc=new MainViewModel(true,validationConsoleShell:shell);pc.OsdModeSelection="SYNCORE";Assert.Same(osd,shell.Preferences.Osd);Assert.Equal(OsdMode.Own,shell.Preferences.Osd.Mode);}

    [Fact] public void DisabledPolicyHidesBoth(){var d=new OsdModePolicy().Decide(OsdMode.Disabled,true,true);Assert.False(d.ShowOwnOverlay);Assert.False(d.ShowRtssOverlay);}
    [Fact] public void OwnPolicyShowsOnlyOwn(){var d=new OsdModePolicy().Decide(OsdMode.Own,true,true);Assert.True(d.ShowOwnOverlay);Assert.False(d.ShowRtssOverlay);}
    [Fact] public void RtssPolicyShowsOnlyRtss(){var d=new OsdModePolicy().Decide(OsdMode.Rtss,true,true);Assert.False(d.ShowOwnOverlay);Assert.True(d.ShowRtssOverlay);}
    [Theory][InlineData(true,true,true,false,false)][InlineData(false,true,false,true,false)][InlineData(false,false,true,false,true)] public void AutoPolicyHasOneRenderer(bool frames,bool rtss,bool own,bool external,bool hardwareOnly){var d=new OsdModePolicy().Decide(OsdMode.Auto,frames,rtss);Assert.Equal(own,d.ShowOwnOverlay);Assert.Equal(external,d.ShowRtssOverlay);Assert.Equal(hardwareOnly,d.HardwareOnly);Assert.False(d.ShowOwnOverlay&&d.ShowRtssOverlay);}
    [Fact] public async Task RtssUnavailableIsSafe(){var h=await Harness(OsdMode.Rtss,false);await h.Apply();Assert.False(h.Overlay.IsVisible);Assert.False(h.Rtss.Visible);Assert.Equal(OsdLifecycleState.Active,h.Host.State);h.Dispose();}
    [Fact] public async Task OwnWithoutFramesRemainsHardwareOnly(){var h=await Harness(OsdMode.Own,true);await h.Apply();Assert.True(h.Overlay.IsVisible);Assert.False(h.Rtss.Visible);h.Dispose();}

    [Fact] public void NullMetricsNeverRenderAsZero(){var vm=new OsdOverlayViewModel{Snapshot=Snapshot()};Assert.Equal("—",vm.Fps);Assert.Equal("—",vm.FrameTime);Assert.Equal("—",vm.Cpu);Assert.Equal("—",vm.Gpu);Assert.Equal("—",vm.Ram);Assert.Equal("—",vm.Vram);}
    [Fact] public void FpsUsesWholeNumber(){var vm=new OsdOverlayViewModel{Snapshot=Snapshot(fps:119.6)};Assert.Equal("120",vm.Fps);}
    [Fact] public void FrameTimeUsesOneDecimalMilliseconds(){var vm=new OsdOverlayViewModel{Snapshot=Snapshot(frame:8.347)};Assert.Equal("8.3 ms",vm.FrameTime);}
    [Fact] public void MemoryUsesGigabytesWithOneDecimal(){var vm=new OsdOverlayViewModel{Snapshot=Snapshot(ram:12UL*1024*1024*1024,vram:6657199309)};Assert.Equal("12.0 GB",vm.Ram);Assert.Equal("6.2 GB",vm.Vram);}

    [Fact] public async Task LivePositionChangeReconfiguresExistingOverlay(){var h=await Harness(OsdMode.Own,true);await h.Apply();h.Shell.Preferences.Osd.Position=OsdPosition.BottomRight;await h.Host.ApplyPreferencesAsync();Assert.Equal(OsdPosition.BottomRight,h.Overlay.Settings.Position);Assert.Equal(1,h.Overlay.Instances);h.Dispose();}
    [Fact] public async Task LiveMetricChangeReconfiguresExistingOverlay(){var h=await Harness(OsdMode.Own,true);await h.Apply();h.Shell.Preferences.Osd.ShowFps=false;await h.Host.ApplyPreferencesAsync();Assert.False(h.Overlay.Settings.ShowFps);Assert.Equal(1,h.Overlay.Instances);h.Dispose();}
    [Fact] public async Task LiveModeChangeNeverOverlapsRenderers(){var h=await Harness(OsdMode.Own,true);await h.Apply();Assert.True(h.Overlay.IsVisible);h.Shell.Preferences.Osd.Mode=OsdMode.Rtss;await h.Host.ApplyPreferencesAsync();Assert.False(h.Overlay.IsVisible);Assert.True(h.Rtss.Visible);h.Shell.Preferences.Osd.Mode=OsdMode.Own;await h.Host.ApplyPreferencesAsync();Assert.False(h.Rtss.Visible);Assert.True(h.Overlay.IsVisible);Assert.False(h.Rtss.OverlapObserved);h.Dispose();}
    [Fact] public async Task GameEndHidesBoth(){var h=await Harness(OsdMode.Own,true);await h.Apply();h.Launcher.Active=null;await h.Host.ApplySessionAsync(Session(GameSessionStatus.Completed));Assert.False(h.Overlay.IsVisible);Assert.False(h.Rtss.Visible);Assert.Equal(OsdLifecycleState.Idle,h.Host.State);h.Dispose();}
    [Fact] public async Task SuspendResumeRestoresContinuingSession(){var h=await Harness(OsdMode.Own,true);await h.Apply();await h.Host.SuspendAsync();Assert.False(h.Overlay.IsVisible);Assert.Equal(OsdLifecycleState.Suspended,h.Host.State);await h.Host.ResumeAsync();Assert.True(h.Overlay.IsVisible);Assert.Equal(OsdLifecycleState.Active,h.Host.State);h.Dispose();}
    [Fact] public async Task OwnRegistrationRemainsPassive(){var h=await Harness(OsdMode.Own,true,true);await h.Apply();Assert.Equal(ConsoleOverlayInteraction.Passive,Assert.Single(h.Ownership.Active,x=>x.Kind==ConsoleOverlayKind.Osd).Interaction);h.Dispose();}
    [Fact] public async Task TwentyModeSwitchesDoNotDuplicateOverlay(){var h=await Harness(OsdMode.Own,true);await h.Apply();for(var i=0;i<20;i++){h.Shell.Preferences.Osd.Mode=i%2==0?OsdMode.Rtss:OsdMode.Own;await h.Host.ApplyPreferencesAsync();Assert.False(h.Overlay.IsVisible&&h.Rtss.Visible);}Assert.Equal(1,h.Overlay.Instances);Assert.False(h.Rtss.OverlapObserved);h.Dispose();}
    [Fact] public async Task DisposeStopsProviderAndClosesBothRenderers(){var h=await Harness(OsdMode.Own,true);await h.Apply();h.Dispose();Assert.True(h.Provider.Disposed);Assert.True(h.Overlay.Disposed);Assert.False(h.Rtss.Visible);}

    [Fact] public void FinalOverlayAndPcConsoleSettingsRenderAtTargetDpi()=>OnSta(()=>
    {
        var app=WpfTestHost.Application;var settings=new OsdSettings{Mode=OsdMode.Own};var overlay=new OsdOverlayWindow();foreach(var snapshot in new[]{Snapshot(120,8.3,37,84,12UL*1024*1024*1024,6657199309),Snapshot(cpu:37,gpu:84,ram:12UL*1024*1024*1024,vram:6657199309),Snapshot(cpu:37,ram:12UL*1024*1024*1024)})foreach(var position in Enum.GetValues<OsdPosition>())foreach(var size in new[]{new Size(1920,1080),new Size(2560,1440),new Size(3840,2160)})foreach(var dpi in new[]{96d,120d,144d,192d}){settings.Position=position;overlay.Present(snapshot,settings);overlay.UpdateLayout();overlay.Place(new Rect(size),position);var bitmap=new RenderTargetBitmap(Math.Max(1,(int)Math.Ceiling(overlay.ActualWidth*dpi/96)),Math.Max(1,(int)Math.Ceiling(overlay.ActualHeight*dpi/96)),dpi,dpi,PixelFormats.Pbgra32);bitmap.Render(overlay);Assert.True(bitmap.PixelWidth>0&&bitmap.PixelHeight>0);Assert.True(overlay.Left>=0&&overlay.Top>=0&&overlay.Left+overlay.ActualWidth<=size.Width&&overlay.Top+overlay.ActualHeight<=size.Height);}overlay.Close();var main=new MainWindow(new MainViewModel(true),true);main.Show();main.DataContext.As<MainViewModel>().NavigateCommand.Execute("Settings");main.UpdateLayout();Assert.True(((FrameworkElement)main.FindName("OsdSettingsCard")).IsVisible);Render(main,96);main.Close();var db=new MemorySettings();var shell=new ConsoleShellService(db,new ConsolePreferencesService(db));shell.InitializeAsync().GetAwaiter().GetResult();var consoleModel=new ConsoleShellViewModel(new MainViewModel(true),shell,new ConsoleNavigationService(),new Pad(),new AppPaths(true,Path.Combine(Path.GetTempPath(),"syncore-osd-o3-render")));consoleModel.Open(ConsoleView.Settings);consoleModel.SelectedSettingsCategory=Assert.Single(consoleModel.SettingsCategories,x=>x.Key=="Osd");var console=new ConsoleShellView{DataContext=consoleModel};console.Measure(new Size(1920,1080));console.Arrange(new Rect(0,0,1920,1080));console.UpdateLayout();Assert.Equal(11,consoleModel.CurrentSettings.Count);Render(console,192);consoleModel.Dispose();
    });

    [Fact] public async Task OwnChordAndControlCenterDriveTheSameLiveOverlayWithoutRtss()
    {
        using var h=await Harness(OsdMode.Own,false);
        var coordinator=new ControlCenterQuickCoordinator(h.Shell,()=>h.Launcher.Active,()=>"Ficticio");
        var processor=new GamepadStateProcessor(new ChordClock());
        for(int cycle=0;cycle<4;cycle++)
        {
            var actions=processor.Process(new(0x0030,0,0));Assert.Equal(new[]{ConsoleAction.PerformanceOverlay},actions);
            foreach(var action in actions)Assert.True((await coordinator.ToggleOverlayAsync(h.Rtss,true)).Sent);
            Assert.Empty(processor.Process(new(0x0030,0,0)));await h.Apply();
            Assert.Equal(coordinator.Capture().OsdEnabled,h.Overlay.IsVisible);Assert.True(h.Provider.Running);Assert.False(h.Rtss.Visible);
            processor.Process(new(0,0,0));
        }
        await coordinator.ApplyAsync(new("osd","False"));await h.Apply();Assert.False(h.Overlay.IsVisible);
        await coordinator.ToggleOverlayAsync(h.Rtss,true);await h.Apply();Assert.True(h.Overlay.IsVisible);Assert.Equal(1,h.Overlay.Instances);
    }
    private sealed class ChordClock:IMonotonicGamepadClock{public TimeSpan Now=>TimeSpan.FromSeconds(1);}
    [Fact] public async Task HardwareTelemetryContinuesWithoutGameAndWithOverlayDisabled()
    {
        using var h=await Harness(OsdMode.Disabled,false,startRunning:false);
        h.Launcher.Active=null;await h.Host.ApplySessionAsync(Session(GameSessionStatus.Completed));
        Assert.True(h.Provider.Running);Assert.False(h.Overlay.IsVisible);Assert.False(h.Rtss.Visible);
        await h.Host.SuspendAsync();Assert.False(h.Provider.Running);await h.Host.ResumeAsync();Assert.True(h.Provider.Running);Assert.False(h.Overlay.IsVisible);
        h.Launcher.Active=Session(GameSessionStatus.Running);await h.Apply();Assert.True(h.Provider.Running);Assert.False(h.Overlay.IsVisible);
        h.Shell.Preferences.Osd.Mode=OsdMode.Own;await h.Apply();Assert.True(h.Overlay.IsVisible);
        h.Launcher.Active=null;await h.Host.ApplySessionAsync(Session(GameSessionStatus.Completed));Assert.False(h.Overlay.IsVisible);Assert.True(h.Provider.Running);
        h.Dispose();Assert.False(h.Provider.Running);
    }
    private static void Render(FrameworkElement value,double dpi){var bitmap=new RenderTargetBitmap(Math.Max(1,(int)Math.Ceiling(value.ActualWidth*dpi/96)),Math.Max(1,(int)Math.Ceiling(value.ActualHeight*dpi/96)),dpi,dpi,PixelFormats.Pbgra32);bitmap.Render(value);Assert.True(bitmap.PixelWidth>0);}
    private static OsdTelemetrySnapshot Snapshot(double? fps=null,double? frame=null,double? cpu=null,double? gpu=null,ulong? ram=null,ulong? vram=null)=>new(DateTimeOffset.UtcNow,fps,frame,cpu,null,gpu,null,vram,ram,Guid.NewGuid(),Guid.NewGuid());
    private static async Task<(ConsolePreferencesService Service,ConsolePreferences Value)> Persistence(){var service=new ConsolePreferencesService(new MemorySettings());return(service,await service.LoadAsync());}
    private static async Task<ConsoleShellService> Shell(){var db=new MemorySettings();var shell=new ConsoleShellService(db,new ConsolePreferencesService(db));await shell.InitializeAsync();return shell;}
    private static async Task<HarnessState> Harness(OsdMode mode,bool rtssAvailable,bool console=false,bool startRunning=true,Func<GameSession,bool>? rendererVisible=null){var shell=await Shell();shell.Preferences.Osd.Mode=mode;var launcher=new Launcher{Active=startRunning?Session(GameSessionStatus.Running):null};var provider=new Provider{Current=Snapshot(cpu:37,gpu:84,ram:12UL*1024*1024*1024,vram:6657199309)};var overlay=new Overlay();var ownership=new ConsoleOverlayOwnershipCoordinator();if(console)ownership.EnterConsole();var rtss=new Rtss(rtssAvailable,()=>overlay.IsVisible);var host=new OsdLifecycleHost(launcher,provider,overlay,ownership,shell,rtss,rendererVisible);host.Start();return new(host,shell,launcher,provider,overlay,rtss,ownership);}
    private static GameSession Session(GameSessionStatus status)=>new(){Id=Guid.NewGuid(),GameId=Guid.NewGuid(),DeviceId=Guid.NewGuid(),StartUtc=DateTimeOffset.UtcNow,Status=status,EndUtc=status is GameSessionStatus.Completed or GameSessionStatus.Interrupted?DateTimeOffset.UtcNow:null};
    private static void OnSta(Action action)=>WpfTestHost.Run(action);

    private sealed class MemorySettings:ISettingsRepository{private readonly Dictionary<string,string> values=[];public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));public Task SetAsync(string key,string value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}}
    private sealed class Pad:IGamepadInputProvider{public bool IsConnected=>false;public bool IsPhysicalDevice=>false;public ConsoleControllerFamily ControllerFamily=>ConsoleControllerFamily.GenericHid;public int? BatteryPercent=>null;public event EventHandler<bool>? ConnectionChanged{add{}remove{}}public event EventHandler<ConsoleControllerFamily>? ControllerFamilyChanged{add{}remove{}}public event EventHandler<int?>? BatteryChanged{add{}remove{}}public event EventHandler<ConsoleAction>? ActionPressed{add{}remove{}}public void Poll(){}public void Configure(int deadZonePercent,string repeatSpeed){}public Task<bool> TryPowerOffAsync(CancellationToken ct=default)=>Task.FromResult(false);}
    private sealed class Launcher:IGameLauncherService{public GameSession? Active;public GameSession? ActiveSession=>Active;public event EventHandler<GameSession>? SessionChanged{add{}remove{}}public Task<GameLaunchPreparation> PrepareAsync(Game game,GameInstallation installation,CancellationToken ct=default)=>throw new NotSupportedException();public Task ConfirmAsync(GameInstallation installation,GameLaunchPreparation preparation,CancellationToken ct=default)=>throw new NotSupportedException();public Task CancelAsync(Game game,CancellationToken ct=default)=>throw new NotSupportedException();public Task<GameLaunchResult> LaunchAsync(Game game,GameInstallation installation,CancellationToken ct=default)=>throw new NotSupportedException();public Task<IReadOnlyList<GameSession>> RecoverAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameSession>>([]);public Task PrepareForShutdownAsync(CancellationToken ct=default)=>Task.CompletedTask;}
    private sealed class Provider:IOsdTelemetryProvider{public OsdTelemetrySnapshot? Current;public bool Running,Disposed;public OsdTelemetrySnapshot? CurrentSnapshot=>Current;public event EventHandler<OsdTelemetrySnapshot>? SnapshotChanged;public Task StartAsync(Guid? gameId=null,Guid? sessionId=null,int? primaryProcessId=null,int? launchedProcessId=null,CancellationToken ct=default){Running=true;if(Current is not null)Current=Current with{GameId=gameId,SessionId=sessionId};return Task.CompletedTask;}public Task StopAsync(CancellationToken ct=default){Running=false;return Task.CompletedTask;}public void Emit(OsdTelemetrySnapshot snapshot){snapshot=snapshot with{GameId=Current?.GameId,SessionId=Current?.SessionId};Current=snapshot;SnapshotChanged?.Invoke(this,snapshot);}public void Dispose(){Disposed=true;Running=false;}}
    private sealed class Overlay:IOsdOverlay,IConfigurableOsdOverlay{public bool IsVisible{get;private set;}public bool Disposed;public int Instances;public OsdSettings Settings{get;private set;}=new();public void Configure(OsdSettings settings)=>Settings=settings;public void Show(OsdTelemetrySnapshot snapshot){if(Instances==0)Instances=1;IsVisible=true;}public void Update(OsdTelemetrySnapshot snapshot){}public void Hide()=>IsVisible=false;public void Dispose(){Disposed=true;IsVisible=false;}}
    private sealed class Rtss(bool available,Func<bool> ownVisible):IPerformanceOverlayService{public bool Visible,OverlapObserved;public PerformanceOverlayStatus Inspect(string configuredHotkey)=>available?new(true,true,new(0x79),"ok",RtssRoot:"rtss"):new(false,false,null,"no disponible");public Task<PerformanceOverlayToggleResult> ToggleAsync(bool enabled,bool gameRunning,string configuredHotkey,CancellationToken ct=default)=>SetVisibleAsync(!Visible,configuredHotkey,ct);public Task<PerformanceOverlayToggleResult> SetVisibleAsync(bool visible,string configuredHotkey,CancellationToken ct=default){if(!available)return Task.FromResult(new PerformanceOverlayToggleResult(false,"no disponible"));Visible=visible;if(visible&&ownVisible())OverlapObserved=true;return Task.FromResult(new PerformanceOverlayToggleResult(true,"ok"));}}
    private sealed record HarnessState(OsdLifecycleHost Host,ConsoleShellService Shell,Launcher Launcher,Provider Provider,Overlay Overlay,Rtss Rtss,ConsoleOverlayOwnershipCoordinator Ownership):IDisposable{public Task Apply()=>Host.ApplyPreferencesAsync();public void Dispose()=>Host.Dispose();}
}

internal static class OsdO3TestExtensions{public static T As<T>(this object value)=>Assert.IsType<T>(value);}
