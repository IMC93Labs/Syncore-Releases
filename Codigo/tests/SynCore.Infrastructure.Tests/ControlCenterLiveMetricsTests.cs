using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class ControlCenterLiveMetricsTests
{
    [Fact] public async Task SnapshotCarriesAllFreshMetricsEvenWhenEveryMetricIsOffAndRejectsOtherSessions()
    {
        var store=new Store();var shell=new ConsoleShellService(store,new ConsolePreferencesService(store));await shell.InitializeAsync();
        var session=new GameSession{Id=Guid.NewGuid(),Status=GameSessionStatus.Running};
        OsdTelemetrySnapshot? sample=new(DateTimeOffset.UtcNow,120,8.33,24,62,77,48,6UL<<30,12UL<<30,SessionId:session.Id);
        var coordinator=new ControlCenterQuickCoordinator(shell,()=>session,()=>"Ficticio",()=>sample);
        foreach(var key in new[]{"fps","frametime","cpu","gpu","ram","vram","cpu-temperature","gpu-temperature"})await coordinator.ApplyAsync(new(key,"False"));
        var value=coordinator.Capture();Assert.Equal(120,value.FramesPerSecond);Assert.Equal(8.33,value.FrameTimeMilliseconds);Assert.Equal(24,value.CpuUsagePercent);Assert.Equal(77,value.GpuUsagePercent);Assert.Equal(62,value.CpuTemperature);Assert.Equal(48,value.GpuTemperature);Assert.Equal(12UL<<30,value.RamUsageBytes);Assert.Equal(6UL<<30,value.GpuVramUsageBytes);
        Assert.Equal(value,JsonSerializer.Deserialize<ControlCenterQuickSnapshot>(JsonSerializer.Serialize(value)));
        sample=sample with{Timestamp=DateTimeOffset.UtcNow.AddSeconds(-5)};Assert.Null(coordinator.Capture().FramesPerSecond);Assert.Null(coordinator.Capture().RamUsageBytes);
        sample=sample with{Timestamp=DateTimeOffset.UtcNow,SessionId=Guid.NewGuid()};Assert.Null(coordinator.Capture().FramesPerSecond);Assert.Equal(48,coordinator.Capture().GpuTemperature);
        sample=sample with{SessionId=session.Id};session.Status=GameSessionStatus.Completed;Assert.Null(coordinator.Capture().FramesPerSecond);Assert.Equal(24,coordinator.Capture().CpuUsagePercent);
    }
    [Theory][InlineData(OsdMode.Own)][InlineData(OsdMode.Auto)][InlineData(OsdMode.Disabled)][InlineData(OsdMode.Rtss)]
    public async Task ChordUsesSharedPreferenceAndOnlyExplicitRtssCallsRtss(OsdMode mode)
    {
        var store=new Store();var shell=new ConsoleShellService(store,new ConsolePreferencesService(store));await shell.InitializeAsync();shell.Preferences.Osd.Mode=mode;
        var coordinator=new ControlCenterQuickCoordinator(shell,()=>null,()=>"");var rtss=new Rtss();int notifications=0;shell.PreferencesChanged+=(_,_)=>notifications++;
        Assert.True((await coordinator.ToggleOverlayAsync(rtss,true)).Sent);
        if(mode==OsdMode.Rtss){Assert.Equal(1,rtss.Calls);Assert.Equal(OsdMode.Rtss,shell.Preferences.Osd.Mode);return;}
        Assert.Equal(0,rtss.Calls);var expected=mode==OsdMode.Disabled?OsdMode.Own:OsdMode.Disabled;
        Assert.Equal(expected,(await new ConsolePreferencesService(store).LoadAsync()).Osd.Mode);Assert.Equal(expected!=OsdMode.Disabled,coordinator.Capture().OsdEnabled);Assert.Equal(1,notifications);
        await coordinator.ApplyAsync(new("osd","True"));Assert.True(coordinator.Capture().OsdEnabled);
        await coordinator.ToggleOverlayAsync(rtss,true);Assert.False(coordinator.Capture().OsdEnabled);
        shell.Preferences.PerformanceOverlayShortcut=false;Assert.False((await coordinator.ToggleOverlayAsync(rtss,true)).Sent);shell.Preferences.PerformanceOverlayShortcut=true;Assert.False((await coordinator.ToggleOverlayAsync(rtss,false)).Sent);Assert.False(coordinator.Capture().OsdEnabled);
    }
    [Fact] public async Task TemperaturesPersistWithoutGameOrSensor()
    {
        var store=new Store();var shell=new ConsoleShellService(store,new ConsolePreferencesService(store));await shell.InitializeAsync();var coordinator=new ControlCenterQuickCoordinator(shell,()=>null,()=>"");
        await coordinator.ApplyAsync(new("cpu-temperature","True"));await coordinator.ApplyAsync(new("gpu-temperature","True"));var saved=await new ConsolePreferencesService(store).LoadAsync();Assert.True(saved.Osd.ShowCpuTemperature&&saved.Osd.ShowGpuTemperature);Assert.Null(coordinator.Capture().CpuTemperature);Assert.Null(coordinator.Capture().GpuTemperature);
    }
    [Fact] public void ValuesStayVisibleToLeftOfUncheckedSwitchesAndRefreshWithoutCommands()=>WpfTestHost.Run(()=>
    {
        var view=new ControlCenterView();var commands=new List<ControlCenterQuickCommand>();view.Configure(c=>{commands.Add(c);return Task.CompletedTask;});
        var sample=new ControlCenterQuickSnapshot(true,false,false,false,false,false,false,true,123,DateTimeOffset.UtcNow,"Ficticio","240 Hz",GpuTemperature:48,CpuTemperature:62,FramesPerSecond:120,FrameTimeMilliseconds:8.3,CpuUsagePercent:24,GpuUsagePercent:77,RamUsageBytes:12UL<<30,GpuVramUsageBytes:6UL<<30);
        view.SetQuickSnapshot(sample);view.BeginNavigation();view.Navigate(ControlCenterNavigation.Accept);
        var host=new Window{Content=view,Width=740,Height=1000,Left=-10000,ShowActivated=false,ShowInTaskbar=false};
        try{host.Show();view.UpdateLayout();var content=((StackPanel)view.FindName("QuickRows")).Children.OfType<StackPanel>().First();
            foreach(var key in new[]{"fps","frametime","cpu","gpu","ram","vram","cpu-temperature","gpu-temperature"}){var row=content.Children.OfType<Border>().Single(x=>Equals(x.Tag,key));var toggle=Walk<CheckBox>(row).Single();Assert.False(toggle.IsChecked);Assert.True(toggle.IsEnabled);var text=Walk<TextBlock>(row).Single(t=>t.IsVisible&&t.Text.Length>0&&char.IsDigit(t.Text[0])&&t.Text.EndsWith(key.EndsWith("temperature")?"°C":key is "cpu" or "gpu"?"%":key is "ram" or "vram"?"GB":key=="fps"?"FPS":"ms"));Assert.True(text.IsVisible);Assert.True(text.TranslatePoint(new(0,0),row).X+text.ActualWidth<=toggle.TranslatePoint(new(0,0),row).X);}
            var folder=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../artifacts/osd-control-center-20261017/visual"));Directory.CreateDirectory(folder);var image=new RenderTargetBitmap((int)host.ActualWidth,(int)host.ActualHeight,96,96,PixelFormats.Pbgra32);image.Render(host);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using(var file=File.Create(Path.Combine(folder,"live-metrics-switches-off.png")))encoder.Save(file);
            view.SetQuickSnapshot(sample with{FramesPerSecond=60,CpuTemperature=null});Assert.Contains(Walk<TextBlock>(view),t=>t.Text=="60 FPS");Assert.Contains(Walk<TextBlock>(content.Children.OfType<Border>().Single(b=>Equals(b.Tag,"cpu-temperature"))),t=>t.Text=="—");Assert.Empty(commands);
        }finally{host.Close();}
    });
    private static IEnumerable<T> Walk<T>(DependencyObject root)where T:DependencyObject{for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var child=VisualTreeHelper.GetChild(root,i);if(child is T value)yield return value;foreach(var nested in Walk<T>(child))yield return nested;}}
    private sealed class Store:ISettingsRepository{private readonly Dictionary<string,string> values=[];public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));public Task SetAsync(string key,string value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}}
    private sealed class Rtss:IPerformanceOverlayService{public int Calls;public PerformanceOverlayStatus Inspect(string hotkey)=>throw new InvalidOperationException();public Task<PerformanceOverlayToggleResult> SetVisibleAsync(bool visible,string hotkey,CancellationToken ct=default)=>throw new InvalidOperationException();public Task<PerformanceOverlayToggleResult> ToggleAsync(bool enabled,bool gameRunning,string hotkey,CancellationToken ct=default){Calls++;return Task.FromResult(new PerformanceOverlayToggleResult(true,"RTSS"));}}
}
