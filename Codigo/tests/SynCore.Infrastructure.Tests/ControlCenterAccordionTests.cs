using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Text.Json;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class ControlCenterAccordionTests
{
    [Fact]public void OnlyOneSectionAndEveryVisibleRowIsReachableAt1080And4K()=>WpfTestHost.Run(async()=>
    {
        var view=new ControlCenterView();view.SetQuickSnapshot(new(true,true,true,true,true,true,true,true,null,null,"","60 Hz",GpuTemperature:58,CpuTemperature:64));var commands=new List<ControlCenterQuickCommand>();view.Configure(c=>{commands.Add(c);return Task.CompletedTask;});var canvas=new Canvas();canvas.Children.Add(view);view.Height=960;var host=new Window{Content=canvas,ShowActivated=false,ShowInTaskbar=false,Left=-10000};
        try{foreach(double scale in new[]{1d,2d}){canvas.Width=1920*scale;canvas.Height=1080*scale;host.Width=1920*scale;host.Height=1080*scale;view.LayoutTransform=new ScaleTransform(scale,scale);view.MaxHeight=960;host.Show();view.BeginNavigation();await Flush(view);var scroll=(ScrollViewer)view.FindName("MainScroll");var content=(StackPanel)view.FindName("QuickRows");Assert.Single(Descendants<ScrollViewer>(view));Assert.Equal(4,content.Children.OfType<Border>().Count());Assert.DoesNotContain(content.Children.OfType<StackPanel>(),x=>x.IsVisible);
        foreach(var header in content.Children.OfType<Border>()){var rect=header.TransformToAncestor(scroll).TransformBounds(new Rect(header.RenderSize));Assert.True(rect.Bottom<=scroll.ViewportHeight+1,$"{header.Tag}: bottom={rect.Bottom}, viewport={scroll.ViewportHeight}, view={view.ActualHeight}, host={host.ActualHeight}, scale={scale}");}
        for(int section=0;section<4;section++){Seek(view,$"section-{section}");view.Navigate(ControlCenterNavigation.Accept);await Flush(view);Assert.Single(content.Children.OfType<StackPanel>(),x=>x.IsVisible);Assert.Equal($"section-{section}",view.FocusedQuickKey);var keys=new List<string>{view.FocusedQuickKey};while(true){var before=view.FocusedQuickKey;view.Navigate(ControlCenterNavigation.Down);await Flush(view);if(view.FocusedQuickKey==before||view.FocusedQuickKey.StartsWith("section-"))break;keys.Add(view.FocusedQuickKey);var row=Descendants<Border>(view).Single(x=>Equals(x.Tag,view.FocusedQuickKey));var rect=row.TransformToAncestor(scroll).TransformBounds(new Rect(row.RenderSize));Assert.True(rect.Top>=-1&&rect.Bottom<=scroll.ViewportHeight+1);if(before=="vram"){var beforeCount=commands.Count;view.Navigate(ControlCenterNavigation.Accept);view.Navigate(ControlCenterNavigation.Down);Assert.Equal(beforeCount,commands.Count);view.Navigate(ControlCenterNavigation.Accept);await Flush(view);Assert.Equal("osd-position",commands[^1].Key);}}
        Assert.Equal(keys.Count,keys.Distinct().Count());Seek(view,$"section-{section}");view.Navigate(ControlCenterNavigation.Accept);await Flush(view);Assert.DoesNotContain(content.Children.OfType<StackPanel>(),x=>x.IsVisible);Assert.Equal(4,view.QuickControlCount);}
        view.BeginNavigation();Assert.Equal("section-0",view.FocusedQuickKey);Assert.Equal(4,view.QuickControlCount);}}
        finally{host.Close();}
    });
    [Fact]public void TemperatureUsesSameSessionFreshSnapshotAndSharedPreference()=>WpfTestHost.Run(async()=>
    {
        var settings=new Store();var shell=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await shell.InitializeAsync();var session=new GameSession{Id=Guid.NewGuid(),GameId=Guid.NewGuid(),Status=GameSessionStatus.Running};OsdTelemetrySnapshot? sample=new(DateTimeOffset.UtcNow,GpuTemperatureCelsius:57,CpuTemperatureCelsius:null,SessionId:session.Id);var coordinator=new ControlCenterQuickCoordinator(shell,()=>session,()=>"game",()=>sample);Assert.Equal(57,coordinator.Capture().GpuTemperature);Assert.Null(coordinator.Capture().CpuTemperature);await coordinator.ApplyAsync(new("gpu-temperature","True"));Assert.True(shell.Preferences.Osd.ShowGpuTemperature);var reloaded=await new ConsolePreferencesService(settings).LoadAsync();Assert.True(reloaded.Osd.ShowGpuTemperature);sample=sample with{Timestamp=DateTimeOffset.UtcNow.AddSeconds(-5)};Assert.Null(coordinator.Capture().GpuTemperature);sample=sample with{Timestamp=DateTimeOffset.UtcNow,SessionId=Guid.NewGuid()};Assert.Equal(57,coordinator.Capture().GpuTemperature);Assert.Null(coordinator.Capture().FramesPerSecond);
        var osd=new OsdOverlayViewModel{Settings=shell.Preferences.Osd,Snapshot=new(DateTimeOffset.UtcNow,GpuTemperatureCelsius:57)};Assert.Equal("57 °C",osd.GpuTemperature);Assert.Equal("No disponible",osd.CpuTemperature);Assert.True(osd.ShowGpuTemperature);
    });
    [Fact]public async Task RealTemperatureProbeWhenRequested()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_TEST_LIVE_TEMPERATURE")!="1")return;
        using var sampler=new WindowsOsdHardwareSampler();sampler.ReadGpu();await Task.Delay(1500);var gpu=sampler.ReadGpu();var cpu=sampler.ReadCpuTemperatureCelsius();var folder=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../artifacts/control-center-accordion"));Directory.CreateDirectory(folder);File.WriteAllText(Path.Combine(folder,"temperatures.json"),JsonSerializer.Serialize(new{Timestamp=DateTimeOffset.UtcNow,Gpu=gpu,Cpu=cpu}));Assert.NotNull(gpu.AdapterId);Assert.NotNull(gpu.TemperatureCelsius);
    }
    private static void Seek(ControlCenterView view,string key){for(int i=0;i<30;i++)view.Navigate(ControlCenterNavigation.Up);for(int i=0;i<30&&view.FocusedQuickKey!=key;i++)view.Navigate(ControlCenterNavigation.Down);Assert.Equal(key,view.FocusedQuickKey);}
    private static async Task Flush(ControlCenterView view){await view.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);view.UpdateLayout();}
    private static IEnumerable<T> Descendants<T>(DependencyObject root)where T:DependencyObject{for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var child=VisualTreeHelper.GetChild(root,i);if(child is T value)yield return value;foreach(var item in Descendants<T>(child))yield return item;}}
    private sealed class Store:ISettingsRepository{private readonly Dictionary<string,string> values=[];public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));public Task SetAsync(string key,string value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}}
}
