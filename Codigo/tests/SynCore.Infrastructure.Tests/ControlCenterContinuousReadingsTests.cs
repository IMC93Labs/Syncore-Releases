using System.Diagnostics;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class ControlCenterContinuousReadingsTests
{
    [Fact]public async Task RetargetsOneHardwareWorkerAndNeverKeepsOldSessionFrames()
    {
        using var provider=new RealOsdTelemetryProvider(new Hardware(),new Frames(),TimeSpan.FromMilliseconds(5),TimeSpan.FromMilliseconds(5),TimeSpan.FromMilliseconds(5));
        await provider.StartAsync();await Until(()=>provider.CurrentSnapshot?.CpuUsagePercent==25);Assert.Null(provider.CurrentSnapshot!.SessionId);Assert.Null(provider.CurrentSnapshot.FramesPerSecond);
        var first=Guid.NewGuid();await provider.StartAsync(sessionId:first,primaryProcessId:123);await Until(()=>provider.CurrentSnapshot?.SessionId==first);Assert.Equal(60,provider.CurrentSnapshot!.FramesPerSecond);
        var second=Guid.NewGuid();await provider.StartAsync(sessionId:second,primaryProcessId:456);await Until(()=>provider.CurrentSnapshot?.SessionId==second);
        await provider.StartAsync();await Until(()=>provider.CurrentSnapshot is {SessionId:null});Assert.Null(provider.CurrentSnapshot!.FramesPerSecond);Assert.Equal(65,provider.CurrentSnapshot.CpuTemperatureCelsius);Assert.Equal(1,provider.WorkerStarts);Assert.Equal(1,provider.MaxConcurrentWorkers);await provider.StopAsync();Assert.Null(provider.CurrentSnapshot);
    }
    [Fact]public void LiveReadingsWhenRequested()=>WpfTestHost.Run(async()=>
    {
        var phase=Environment.GetEnvironmentVariable("SYNCORE_TEST_LIVE_METRICS");if(phase is not ("idle" or "game"))return;
        Assert.False(new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator));
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));
        var before=Process.GetProcessesByName("SynCore.ControllerVirtualization").Select(p=>{using(p)return p.Id;}).ToHashSet();
        var shell=new ConsoleShellService(new Store(),new ConsolePreferencesService(new Store()));await shell.InitializeAsync();shell.Preferences.Osd.Mode=OsdMode.Disabled;
        shell.Preferences.Osd.ShowCpuTemperature=shell.Preferences.Osd.ShowGpuTemperature=shell.Preferences.Osd.ShowCpu=shell.Preferences.Osd.ShowGpu=shell.Preferences.Osd.ShowRam=shell.Preferences.Osd.ShowVram=shell.Preferences.Osd.ShowFps=shell.Preferences.Osd.ShowFrameTime=false;
        GameSession? session=phase=="game"?new(){Id=Guid.NewGuid(),Status=GameSessionStatus.Running,TrackedProcessId=int.Parse(Environment.GetEnvironmentVariable("SYNCORE_TEST_LIVE_GAME_PID")!),StartUtc=DateTimeOffset.UtcNow}:null;
        var launcher=new Launcher{Active=session};var process=Process.GetCurrentProcess();var cpuStart=process.TotalProcessorTime;var timer=Stopwatch.StartNew();
        var frames=new PresentMonFrameTelemetrySource(Path.Combine(root,"tools/PresentMon/PresentMon.exe"));
        var provider=new RealOsdTelemetryProvider(new WindowsOsdHardwareSampler(),frames,TimeSpan.FromMilliseconds(125),TimeSpan.FromMilliseconds(500),TimeSpan.FromSeconds(1),TimeSpan.FromSeconds(2));
        var readings=new List<ControlCenterQuickSnapshot>();
        using(var host=new OsdLifecycleHost(launcher,provider,new Overlay(),new ConsoleOverlayOwnershipCoordinator(),shell,new Rtss()))
        {
            host.Start();var coordinator=new ControlCenterQuickCoordinator(shell,()=>session,()=>"Sonda",()=>provider.CurrentSnapshot);var view=new ControlCenterView();var window=new Window{Content=view,Width=740,Height=1000,Left=-10000,ShowActivated=false,ShowInTaskbar=false};window.Show();view.BeginNavigation();view.Navigate(ControlCenterNavigation.Accept);try{
            for(int i=0;i<10;i++){await Task.Delay(700);var snapshot=coordinator.Capture();readings.Add(snapshot);view.SetQuickSnapshot(snapshot);}
            var latest=readings.Last();File.WriteAllText(Path.Combine(root,$"artifacts/control-center-live-20261018/observed-{phase}.json"),JsonSerializer.Serialize(readings,new JsonSerializerOptions{WriteIndented=true}));Assert.NotNull(latest.CpuUsagePercent);Assert.NotNull(latest.GpuUsagePercent);Assert.NotNull(latest.CpuTemperature);Assert.NotNull(latest.GpuTemperature);Assert.NotNull(latest.RamUsageBytes);Assert.NotNull(latest.GpuVramUsageBytes);Assert.False(latest.OsdEnabled);Assert.False(latest.ShowCpuTemperature);
            Assert.Contains(Walk<TextBlock>(view),t=>t.Text==$"{latest.CpuTemperature:0} °C");Assert.Equal(1,provider.WorkerStarts);Assert.Equal(1,provider.MaxConcurrentWorkers);
            if(session is null){Assert.Null(latest.FramesPerSecond);Assert.Null(latest.FrameTimeMilliseconds);}else{Assert.True(latest.FramesPerSecond>0);Assert.True(latest.FrameTimeMilliseconds>0);}}finally{window.Close();}
        }
        timer.Stop();process.Refresh();var after=Process.GetProcessesByName("SynCore.ControllerVirtualization").Select(p=>{using(p)return p.Id;}).ToHashSet();Assert.Empty(after.Except(before));
        File.WriteAllText(Path.Combine(root,$"artifacts/control-center-live-20261018/live-{phase}.json"),JsonSerializer.Serialize(new{Phase=phase,Elevated=false,Readings=readings,provider.WorkerStarts,provider.MaxConcurrentWorkers,ExtraHelpers=after.Except(before).Count(),OwnCpuPercent=(process.TotalProcessorTime-cpuStart).TotalMilliseconds/timer.Elapsed.TotalMilliseconds/Environment.ProcessorCount*100,FrameError=frames.Error},new JsonSerializerOptions{WriteIndented=true}));
    });
    private static async Task Until(Func<bool> condition){for(int i=0;i<200&&!condition();i++)await Task.Delay(5);Assert.True(condition());}
    private static IEnumerable<T> Walk<T>(DependencyObject root)where T:DependencyObject{for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var child=VisualTreeHelper.GetChild(root,i);if(child is T value)yield return value;foreach(var nested in Walk<T>(child))yield return nested;}}
    private sealed class Hardware:IOsdHardwareSampler{public double? ReadCpuUsagePercent()=>25;public double? ReadCpuTemperatureCelsius()=>65;public ulong? ReadRamUsageBytes()=>12UL<<30;public OsdGpuMetrics ReadGpu()=>new(70,48,6UL<<30,"gpu");public void Reset(){}public void Dispose(){}}
    private sealed class Frames:IOsdFrameTelemetrySource{private bool active;public Task StartAsync(IReadOnlyList<int> p,CancellationToken ct=default){active=p.Count>0;return Task.CompletedTask;}public OsdFrameTelemetrySample Read(DateTimeOffset t)=>new(t,active?60:null,active?16.7:null,null,null,false);public Task StopAsync(CancellationToken ct=default){active=false;return Task.CompletedTask;}public void Dispose(){}}
    private sealed class Store:ISettingsRepository{private readonly Dictionary<string,string> values=[];public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));public Task SetAsync(string key,string value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}}
    private sealed class Overlay:IOsdOverlay{public bool IsVisible=>false;public void Show(OsdTelemetrySnapshot s){}public void Update(OsdTelemetrySnapshot s){}public void Hide(){}public void Dispose(){}}
    private sealed class Rtss:IPerformanceOverlayService{public PerformanceOverlayStatus Inspect(string h)=>new(false,false,null,"RTSS no utilizado");public Task<PerformanceOverlayToggleResult> ToggleAsync(bool a,bool b,string h,CancellationToken ct=default)=>Task.FromResult(new PerformanceOverlayToggleResult(false,""));public Task<PerformanceOverlayToggleResult> SetVisibleAsync(bool v,string h,CancellationToken ct=default)=>Task.FromResult(new PerformanceOverlayToggleResult(false,""));}
    private sealed class Launcher:IGameLauncherService{public GameSession? Active;public GameSession? ActiveSession=>Active;public event EventHandler<GameSession>? SessionChanged{add{}remove{}}public Task<GameLaunchPreparation> PrepareAsync(Game g,GameInstallation i,CancellationToken ct=default)=>throw new NotSupportedException();public Task ConfirmAsync(GameInstallation i,GameLaunchPreparation p,CancellationToken ct=default)=>throw new NotSupportedException();public Task CancelAsync(Game g,CancellationToken ct=default)=>throw new NotSupportedException();public Task<GameLaunchResult> LaunchAsync(Game g,GameInstallation i,CancellationToken ct=default)=>throw new NotSupportedException();public Task<IReadOnlyList<GameSession>> RecoverAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameSession>>([]);public Task PrepareForShutdownAsync(CancellationToken ct=default)=>Task.CompletedTask;}
}
