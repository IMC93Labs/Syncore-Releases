using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SynCoreOsdO1Tests
{
    [Fact] public async Task RendererHandoffUpdatesSourceWithoutDuplicatingProviderForUnchangedPid()
    {
        var launcher=new FakeLauncher();var provider=new FakeProvider();var ownership=new ConsoleOverlayOwnershipCoordinator();
        using var host=new OsdLifecycleHost(launcher,provider,new FakeOverlay(),ownership,true);host.Start();
        var session=Session(GameSessionStatus.Running);session.LaunchedProcessId=100;session.TrackedProcessId=100;launcher.Active=session;
        await host.ApplySessionAsync(session);Assert.Equal(1,provider.StartCalls);
        await host.ApplySessionAsync(session);Assert.Equal(1,provider.StartCalls);
        session.TrackedProcessId=200;await host.ApplySessionAsync(session);Assert.Equal(2,provider.StartCalls);
        await host.ApplySessionAsync(session);Assert.Equal(2,provider.StartCalls);
        Assert.Equal(1,provider.MaxConcurrent);
    }

    [Fact] public void SnapshotUsesNullableRawValuesInsteadOfZeroSentinels()
    {
        var snapshot=new OsdTelemetrySnapshot(DateTimeOffset.UtcNow,FramesPerSecond:null,CpuTemperatureCelsius:null,GpuTemperatureCelsius:null);
        Assert.Null(snapshot.FramesPerSecond);Assert.Null(snapshot.CpuTemperatureCelsius);Assert.Null(snapshot.GpuTemperatureCelsius);Assert.IsAssignableFrom<IDisposable>(new FakeProvider());
    }

    [Fact] public async Task DisabledOrIdleNeverShowsOverlayAndProviderFailureDegradesSafely()
    {
        var launcher=new FakeLauncher();var overlay=new FakeOverlay();var ownership=new ConsoleOverlayOwnershipCoordinator();using(var disabled=new OsdLifecycleHost(launcher,new FakeProvider(),overlay,ownership)){disabled.Start();await disabled.ApplySessionAsync(Session(GameSessionStatus.Running));Assert.Equal(OsdLifecycleState.Disabled,disabled.State);Assert.False(overlay.IsVisible);}
        overlay=new();using var unavailable=new OsdLifecycleHost(launcher,new FakeProvider(failStart:true),overlay,ownership,true);unavailable.Start();await unavailable.ApplySessionAsync(Session(GameSessionStatus.Running));Assert.Equal(OsdLifecycleState.Idle,unavailable.State);Assert.False(overlay.IsVisible);
    }

    [Fact] public async Task SessionLifecycleUsesOnePassiveRegistrationWithoutChangingInteractiveOwnership()
    {
        var launcher=new FakeLauncher();var provider=new FakeProvider();var overlay=new FakeOverlay();var ownership=new ConsoleOverlayOwnershipCoordinator();ownership.EnterConsole();Assert.True(ownership.TryOpen(new("control-center",ConsoleOverlayKind.ControlCenter,ConsoleOverlayInteraction.Interactive)));
        using var host=new OsdLifecycleHost(launcher,provider,overlay,ownership,true);host.Start();host.Start();var running=Session(GameSessionStatus.Running);launcher.Active=running;await host.ApplySessionAsync(running);provider.Emit(Snapshot(running));Assert.True(overlay.IsVisible);Assert.Equal(OsdLifecycleState.Active,host.State);Assert.Equal(ConsoleFocusOwner.InteractiveOverlay,ownership.FocusOwner);var osd=Assert.Single(ownership.Active,value=>value.Kind==ConsoleOverlayKind.Osd);Assert.Equal(ConsoleOverlayInteraction.Passive,osd.Interaction);
        await host.ApplySessionAsync(Session(GameSessionStatus.Completed));Assert.False(overlay.IsVisible);Assert.Equal(OsdLifecycleState.Idle,host.State);Assert.Equal(ConsoleFocusOwner.InteractiveOverlay,ownership.FocusOwner);Assert.Equal(1,launcher.Adds);Assert.Equal(1,provider.MaxConcurrent);
    }

    [Fact] public async Task QuickMenuAltTabSuspendResumeAndShutdownPreserveLifecycleWithoutDuplicates()
    {
        var launcher=new FakeLauncher();var provider=new FakeProvider();var overlay=new FakeOverlay();var ownership=new ConsoleOverlayOwnershipCoordinator();ownership.EnterConsole();Assert.True(ownership.TryOpen(new("quick-menu",ConsoleOverlayKind.ModalDialog,ConsoleOverlayInteraction.Interactive)));var host=new OsdLifecycleHost(launcher,provider,overlay,ownership,true);host.Start();var running=Session(GameSessionStatus.Running);launcher.Active=running;await host.ApplySessionAsync(running);var starts=provider.StartCalls;
        Assert.Equal(OsdLifecycleState.Active,host.State);Assert.Equal(ConsoleFocusOwner.InteractiveOverlay,ownership.FocusOwner);Assert.Equal(starts,provider.StartCalls);
        await host.SuspendAsync();Assert.Equal(OsdLifecycleState.Suspended,host.State);Assert.False(overlay.IsVisible);await host.ResumeAsync();Assert.Equal(OsdLifecycleState.Active,host.State);Assert.Equal(starts+1,provider.StartCalls);await host.ResumeAsync();Assert.Equal(starts+1,provider.StartCalls);host.Dispose();Assert.True(provider.Disposed);Assert.True(overlay.Disposed);Assert.Equal(1,launcher.Removes);
    }

    [Fact] public async Task TwentyStartStopCyclesHaveNoDuplicateWorkerOrOverlay()
    {
        var launcher=new FakeLauncher();var provider=new FakeProvider();var overlay=new FakeOverlay();var ownership=new ConsoleOverlayOwnershipCoordinator();ownership.EnterConsole();using var host=new OsdLifecycleHost(launcher,provider,overlay,ownership,true);host.Start();
        for(var index=0;index<20;index++){var running=Session(GameSessionStatus.Running);launcher.Active=running;await host.ApplySessionAsync(running);provider.Emit(Snapshot(running));launcher.Active=null;await host.ApplySessionAsync(Session(GameSessionStatus.Completed));}
        Assert.Equal(20,provider.StartCalls);Assert.Equal(20,provider.StopCalls);Assert.Equal(1,provider.MaxConcurrent);Assert.False(overlay.IsVisible);Assert.DoesNotContain(ownership.Active,value=>value.Kind==ConsoleOverlayKind.Osd);
    }

    [Fact] public void OverlayRendersAtAllTargetResolutionsAndDpiWithoutClipping()=>OnSta(() =>
    {
        var app=WpfTestHost.Application;var window=new OsdOverlayWindow();window.Present(Snapshot(Session(GameSessionStatus.Running)));window.UpdateLayout();var style=GetWindowLongPtr(new WindowInteropHelper(window).Handle,-20).ToInt64();Assert.False(window.ShowActivated);Assert.False(window.ShowInTaskbar);Assert.False(window.Focusable);Assert.False(window.IsHitTestVisible);Assert.NotEqual(0,style&0x20);Assert.NotEqual(0,style&0x80);Assert.NotEqual(0,style&0x08000000);foreach(var screen in new[]{new Size(1920,1080),new Size(2560,1440),new Size(3840,2160)})foreach(var dpi in new[]{96d,120d,144d,192d}){window.Place(new Rect(screen),OsdOverlayPlacement.TopRight);Assert.True(window.Left>=0&&window.Top>=0&&window.Left+window.Width<=screen.Width&&window.Top+window.Height<=screen.Height);var bitmap=new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth*dpi/96),(int)Math.Ceiling(window.ActualHeight*dpi/96),dpi,dpi,PixelFormats.Pbgra32);bitmap.Render(window);Assert.True(bitmap.PixelWidth>0&&bitmap.PixelHeight>0);}window.Close();
    });

    [Fact] public void CompositionIsIndependentAndKeepsRtssAndControllerUntouched()
    {
        var codigo=FindCodigo();var app=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","App.xaml.cs"));var host=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","Services","OsdLifecycleHost.cs"));var provider=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","Services","SyntheticOsdTelemetryProvider.cs"));Assert.Contains("IConsoleShellService",app);Assert.Contains("IOsdTelemetryProvider",app);Assert.Contains("TimeSpan.FromMilliseconds(250)",host);Assert.Contains("TimeSpan.FromMilliseconds(500)",provider);Assert.DoesNotContain("ControllerVirtualization",host);Assert.Contains("OsdModePolicy",host);Assert.True(File.Exists(Path.Combine(codigo,"src","SynCore.App","Services","PerformanceOverlayService.cs")));
    }

    private static GameSession Session(GameSessionStatus status)=>new(){Id=Guid.NewGuid(),GameId=Guid.NewGuid(),DeviceId=Guid.NewGuid(),StartUtc=DateTimeOffset.UtcNow,Status=status,EndUtc=status is GameSessionStatus.Completed or GameSessionStatus.Interrupted?DateTimeOffset.UtcNow:null};
    private static OsdTelemetrySnapshot Snapshot(GameSession session)=>new(DateTimeOffset.UtcNow,60,16.7,25,null,40,null,3072,8192,session.GameId,session.Id);
    private static void OnSta(Action action)=>WpfTestHost.Run(action);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]private static extern IntPtr GetWindowLongPtr(IntPtr window,int index);
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}

    private sealed class FakeProvider(bool failStart=false):IOsdTelemetryProvider
    {
        private int active;public int StartCalls,StopCalls,MaxConcurrent;public bool Disposed;public OsdTelemetrySnapshot? CurrentSnapshot{get;private set;}public event EventHandler<OsdTelemetrySnapshot>? SnapshotChanged;
        public Task StartAsync(Guid? gameId=null,Guid? sessionId=null,int? primaryProcessId=null,int? launchedProcessId=null,CancellationToken ct=default){ct.ThrowIfCancellationRequested();StartCalls++;if(failStart)throw new InvalidOperationException("unavailable");if(active==0)active=1;MaxConcurrent=Math.Max(MaxConcurrent,active);return Task.CompletedTask;}
        public Task StopAsync(CancellationToken ct=default){ct.ThrowIfCancellationRequested();StopCalls++;active=0;CurrentSnapshot=null;return Task.CompletedTask;}
        public void Emit(OsdTelemetrySnapshot value){CurrentSnapshot=value;SnapshotChanged?.Invoke(this,value);}public void Dispose(){Disposed=true;active=0;}
    }
    private sealed class FakeOverlay:IOsdOverlay{public bool IsVisible{get;private set;}public bool Disposed;public void Show(OsdTelemetrySnapshot snapshot)=>IsVisible=true;public void Update(OsdTelemetrySnapshot snapshot){}public void Hide()=>IsVisible=false;public void Dispose(){Disposed=true;IsVisible=false;}}
    private sealed class FakeLauncher:IGameLauncherService
    {
        private EventHandler<GameSession>? changed;public int Adds,Removes;public GameSession? Active;public event EventHandler<GameSession>? SessionChanged{add{Adds++;changed+=value;}remove{Removes++;changed-=value;}}public GameSession? ActiveSession=>Active;
        public Task<GameLaunchPreparation> PrepareAsync(Game game,GameInstallation installation,CancellationToken ct=default)=>throw new NotSupportedException();public Task ConfirmAsync(GameInstallation installation,GameLaunchPreparation preparation,CancellationToken ct=default)=>throw new NotSupportedException();public Task CancelAsync(Game game,CancellationToken ct=default)=>throw new NotSupportedException();public Task<GameLaunchResult> LaunchAsync(Game game,GameInstallation installation,CancellationToken ct=default)=>throw new NotSupportedException();public Task<IReadOnlyList<GameSession>> RecoverAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameSession>>([]);public Task PrepareForShutdownAsync(CancellationToken ct=default)=>Task.CompletedTask;
    }
}
