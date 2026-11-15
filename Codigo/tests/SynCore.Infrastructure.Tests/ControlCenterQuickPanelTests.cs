using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NAudio.Wave;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class ControlCenterQuickPanelTests
{
    [Fact] public void QuickPanelTraversesEveryRowAndKeepsFocusVisibleAt1080And4K()=>WpfTestHost.Run(async()=>
    {
        var settings=new MemorySettings();var shell=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await shell.InitializeAsync();var coordinator=new ControlCenterQuickCoordinator(shell,()=>null,()=>"");var audio=new FakeAudio();var view=new ControlCenterView();view.Configure(coordinator.ApplyAsync,audio);view.SetQuickSnapshot(coordinator.Capture());view.SetItems([new("Mando Bluetooth","physical-a","Bluetooth","Alta","▰▰▰▱"),new("Mando Xbox","physical-b","Xbox Wireless","Media","▰▰▱▱")]);
        var host=new Window{Content=view,ShowInTaskbar=false,ShowActivated=false,Left=-10000};
        try
        {
            foreach(var scale in new[]{1d,2d})
            {
                host.Width=1920*scale;host.Height=1080*scale;view.LayoutTransform=new ScaleTransform(scale,scale);view.MaxHeight=960;host.Show();view.UpdateLayout();view.BeginNavigation();await view.RefreshAudioAsync();await Flush(view);Assert.Equal(4,view.QuickControlCount);var keys=new List<string>{view.FocusedQuickKey};
                for(int i=1;i<view.QuickControlCount;i++){view.Navigate(ControlCenterNavigation.Down);await Flush(view);keys.Add(view.FocusedQuickKey);AssertFullyVisible(view);}
                Assert.Equal(keys.Count,keys.Distinct().Count());Assert.Equal("section-3",keys[^1]);Assert.Equal(2,view.ItemCount);
                for(int i=view.QuickControlCount-2;i>=0;i--){view.Navigate(ControlCenterNavigation.Up);await Flush(view);Assert.Equal(keys[i],view.FocusedQuickKey);AssertFullyVisible(view);}
                Assert.Single(Descendants<ScrollViewer>(view));Capture(host,$"quick-panel-{(int)(1080*scale)}.png");
                Seek(view,"dlss-enable");var before=coordinator.Capture();view.Navigate(ControlCenterNavigation.Accept);await Flush(view);Assert.Equal(before,coordinator.Capture());Assert.All(Descendants<ComboBox>(view).Where(c=>c.Items.Count!=4),c=>Assert.False(c.IsEnabled));
                Seek(view,"osd-position");view.Navigate(ControlCenterNavigation.Accept);view.Navigate(ControlCenterNavigation.Down);view.Navigate(ControlCenterNavigation.Accept);await Flush(view);Assert.Equal(OsdPosition.BottomLeft,shell.Preferences.Osd.Position);Seek(view,"osd-size");view.Navigate(ControlCenterNavigation.Right);await Flush(view);Assert.Equal(105,shell.Preferences.Osd.SizePercent);
                Seek(view,"osd");view.Navigate(ControlCenterNavigation.Accept);await Flush(view);Assert.NotEqual(OsdMode.Disabled,shell.Preferences.Osd.Mode);foreach(var key in new[]{"fps","frametime","gpu","cpu","ram","vram"}){Seek(view,key);view.Navigate(ControlCenterNavigation.Left);await Flush(view);}
                var restored=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await restored.InitializeAsync();Assert.False(restored.Preferences.Osd.ShowFps||restored.Preferences.Osd.ShowFrameTime||restored.Preferences.Osd.ShowCpu||restored.Preferences.Osd.ShowGpu||restored.Preferences.Osd.ShowRam||restored.Preferences.Osd.ShowVram);
                Seek(view,"windows-volume");view.Navigate(ControlCenterNavigation.Left);await Task.Delay(80);Assert.Equal(60,audio.Volume);Seek(view,"windows-mute");view.Navigate(ControlCenterNavigation.Accept);await Task.Delay(80);Assert.True(audio.Mute);
                Seek(view,"osd");view.Navigate(ControlCenterNavigation.Left);await Flush(view);Assert.Equal(OsdMode.Disabled,shell.Preferences.Osd.Mode);shell.Preferences.Osd.Position=OsdPosition.TopRight;shell.Preferences.Osd.SizePercent=100;audio.Volume=65;audio.Mute=false;await view.RefreshAudioAsync();view.SetQuickSnapshot(coordinator.Capture());
            }
        }finally{host.Close();}
    });
    [Fact] public async Task QuickOsdIgnoresUnknownCommandsAndSharesTheExistingPreferenceEvent()
    {
        var settings=new MemorySettings();var shell=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await shell.InitializeAsync();var coordinator=new ControlCenterQuickCoordinator(shell,()=>null,()=>"");int changed=0;shell.PreferencesChanged+=(_,_)=>changed++;
        await coordinator.ApplyAsync(new("dlss-enable","True"));await Assert.ThrowsAsync<InvalidOperationException>(()=>coordinator.ApplyAsync(new("game-priority","True")));Assert.Equal(0,changed);await coordinator.ApplyAsync(new("osd","True"));await coordinator.ApplyAsync(new("fps","False"));Assert.Equal(2,changed);Assert.Equal(OsdMode.Own,shell.Preferences.Osd.Mode);Assert.False(shell.Preferences.Osd.ShowFps);
    }
    [Fact] public void RealWindowsAudioHotChangesAndProcessSessionRestoreWhenRequested()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_TEST_LIVE_AUDIO")!="1")return;
        var audio=new WindowsControlCenterAudio();var original=audio.Read(null,null);Assert.NotNull(original.WindowsVolume);Assert.NotNull(original.WindowsMuted);
        try
        {
            int next=original.WindowsVolume==100?99:original.WindowsVolume!.Value+1;audio.Set("windows-volume",next.ToString(CultureInfo.InvariantCulture),null,null);Assert.Equal(next,audio.Read(null,null).WindowsVolume);audio.Set("windows-mute",(!original.WindowsMuted!.Value).ToString(),null,null);Assert.Equal(!original.WindowsMuted.Value,audio.Read(null,null).WindowsMuted);
            using var output=new WasapiOut();output.Init(new SilenceProvider(WaveFormat.CreateIeeeFloatWaveFormat(48000,2)));output.Play();Thread.Sleep(200);using var process=Process.GetCurrentProcess();var start=new DateTimeOffset(process.StartTime.ToUniversalTime());var session=audio.Read(process.Id,start);Assert.NotNull(session.GameVolume);Assert.NotNull(session.GameMuted);
            try{audio.Set("game-volume","35",process.Id,start);Assert.Equal(35,audio.Read(process.Id,start).GameVolume);audio.Set("game-mute","True",process.Id,start);Assert.True(audio.Read(process.Id,start).GameMuted);audio.Set("game-mute","False",process.Id,start);Assert.False(audio.Read(process.Id,start).GameMuted);}
            finally{audio.Set("game-volume",session.GameVolume!.Value.ToString(CultureInfo.InvariantCulture),process.Id,start);audio.Set("game-mute",session.GameMuted!.Value.ToString(),process.Id,start);output.Stop();}
            Assert.Null(audio.Read(process.Id,start.AddHours(1)).GameVolume);
        }
        finally{audio.Set("windows-volume",original.WindowsVolume!.Value.ToString(CultureInfo.InvariantCulture),null,null);audio.Set("windows-mute",original.WindowsMuted!.Value.ToString(),null,null);}
    }
    private static void Seek(ControlCenterView view,string key){var section=key.StartsWith("windows-")?1:key.StartsWith("dlss-")?3:key is "fps-limit" or "system-profile" or "game-priority" or "frequency"?2:0;view.BeginNavigation();for(int i=0;i<30&&view.FocusedQuickKey!=$"section-{section}";i++)view.Navigate(ControlCenterNavigation.Down);var row=Descendants<Border>(view).First(x=>Equals(x.Tag,key));if(!row.IsVisible)view.Navigate(ControlCenterNavigation.Accept);for(int i=0;i<30&&view.FocusedQuickKey!=key;i++)view.Navigate(ControlCenterNavigation.Down);Assert.Equal(key,view.FocusedQuickKey);}
    private static async Task Flush(ControlCenterView view){await view.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);view.UpdateLayout();}
    private static void AssertFullyVisible(ControlCenterView view){var row=Assert.IsAssignableFrom<FrameworkElement>(KeyboardFocus());var scroll=(ScrollViewer)view.FindName("MainScroll");var bounds=row.TransformToAncestor(scroll).TransformBounds(new Rect(row.RenderSize));Assert.True(bounds.Top>=-1&&bounds.Bottom<=scroll.ActualHeight+1,$"{view.FocusedQuickKey}: {bounds}; viewport={scroll.ActualHeight}");}
    private static System.Windows.IInputElement? KeyboardFocus()=>System.Windows.Input.Keyboard.FocusedElement;
    private static IEnumerable<T> Descendants<T>(DependencyObject parent)where T:DependencyObject{for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){var child=VisualTreeHelper.GetChild(parent,i);if(child is T found)yield return found;foreach(var nested in Descendants<T>(child))yield return nested;}}
    private static void Capture(Window host,string name){var path=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../artifacts/control-center-quick-panel"));Directory.CreateDirectory(path);var image=new RenderTargetBitmap((int)host.ActualWidth,(int)host.ActualHeight,96,96,PixelFormats.Pbgra32);image.Render(host);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var file=File.Create(Path.Combine(path,name));encoder.Save(file);}
    private sealed class FakeAudio:IControlCenterAudio{public int Volume=65;public bool Mute;public ControlCenterAudioSnapshot Read(int? pid,DateTimeOffset? started)=>new(Volume,Mute,null,null);public void Set(string key,string value,int? pid,DateTimeOffset? started){if(key=="windows-volume")Volume=int.Parse(value);if(key=="windows-mute")Mute=bool.Parse(value);}}
    private sealed class MemorySettings:ISettingsRepository{private readonly Dictionary<string,string> values=[];public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));public Task SetAsync(string key,string value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}}
}