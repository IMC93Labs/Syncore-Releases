using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;
namespace SynCore.Infrastructure.Tests;

public sealed class ControlCenterGuideGestureTests
{
    private static long Stamp(double seconds)=>(long)(seconds*Stopwatch.Frequency);
    [Theory][InlineData(0,0,6)][InlineData(.1,.1,5.9)][InlineData(.9,.9,5.1)][InlineData(1,1,5)][InlineData(2,2,4)][InlineData(3,3,3)][InlineData(4,4,2)][InlineData(5,5,1)][InlineData(6,6,0)][InlineData(8,6,0)]
    public void VisualProgressAndCountdownShareTheRecordedPressTime(double elapsed,double progress,double remaining)
    {
        var gesture=new GuidePressGesture();gesture.Observe(new(true,"physical-a",Stamp(1)));
        Assert.Equal(progress,gesture.FeedbackProgress(Stamp(1+elapsed)),5);Assert.Equal(remaining,gesture.RemainingSeconds(Stamp(1+elapsed)),5);
        gesture.Observe(new(true,"physical-a",Stamp(1+elapsed)));Assert.Equal(progress,gesture.FeedbackProgress(Stamp(1+elapsed)),5);
    }
    [Fact] public void ShortPressIsAcceptedOnlyOnReleaseAndDuplicatesDoNothing()
    {
        var gesture=new GuidePressGesture();Assert.False(gesture.Observe(new(true,"physical-a",Stamp(1))));
        Assert.False(gesture.Observe(new(true,"physical-a",Stamp(1.1))));Assert.False(gesture.Observe(new(false,"physical-b",Stamp(1.2))));
        Assert.True(gesture.Observe(new(false,"physical-a",Stamp(1.25))));Assert.False(gesture.IsDown);
        Assert.False(gesture.Observe(new(false,"physical-a",Stamp(1.3))));
    }
    [Theory][InlineData(.6)][InlineData(1)][InlineData(10)]
    public void HoldAndCancellationNeverTriggerShortPress(double duration)
    {
        var gesture=new GuidePressGesture();gesture.Observe(new(true,"physical-a",0));gesture.Tick(Stamp(duration));Assert.True(gesture.IsHeld(Stamp(duration)));
        Assert.False(gesture.Observe(new(false,"physical-a",Stamp(duration))));Assert.False(gesture.IsDown);
        gesture.Observe(new(true,"physical-a",0));gesture.Cancel();Assert.False(gesture.Observe(new(false,"physical-a",Stamp(10))));
        gesture.Observe(new(true,"physical-a",Stamp(11)));Assert.True(gesture.Observe(new(false,"physical-a",Stamp(11.1))));
    }
    [Fact] public void DispatcherLagDoesNotConvertRecordedShortPressToHold()
    {
        var gesture=new GuidePressGesture();gesture.Observe(new(true,"physical-a",Stamp(1)));gesture.Tick(Stamp(3));
        Assert.True(gesture.Observe(new(false,"physical-a",Stamp(1.15))));
    }
    [Fact] public void RealHoldFeedbackClosesOnCancellationAndDoesNotReceiveFocus()=>WpfTestHost.Run(async()=>
    {
        var button=new Button{Content="Juego de prueba"};var host=new Window{Content=button,Left=-10000,ShowActivated=false,ShowInTaskbar=false};host.Show();button.Focus();var previous=System.Windows.Input.Keyboard.FocusedElement;
        try{int accepted=0;using var presenter=new GuidePressPresenter(_=>accepted++,()=>"Predeterminado");
        presenter.Observe(new(true,"physical-a",Stopwatch.GetTimestamp()));await Task.Delay(750);
        Assert.True(presenter.IsFeedbackVisible);Assert.Equal(0,accepted);Assert.Same(previous,System.Windows.Input.Keyboard.FocusedElement);
        presenter.Observe(new(false,"physical-a",Stopwatch.GetTimestamp()));Assert.False(presenter.IsFeedbackVisible);Assert.Equal(0,accepted);
        var now=Stopwatch.GetTimestamp();presenter.Observe(new(true,"physical-a",now));presenter.Observe(new(false,"physical-a",now+Stamp(.1)));Assert.Equal(1,accepted);
        presenter.Observe(new(true,"physical-a",Stopwatch.GetTimestamp()));presenter.Cancel();Assert.False(presenter.IsFeedbackVisible);}finally{host.Close();}
    });
    [Theory][InlineData(0,false)][InlineData(.299,false)][InlineData(.3,true)][InlineData(.301,true)][InlineData(6,true)]
    public void FeedbackDelayDoesNotChangeTheOriginalSixSecondClock(double elapsed,bool visible)
    {
        var gesture=new GuidePressGesture();gesture.Observe(new(true,"physical-a",0));
        Assert.Equal(visible,gesture.ShouldShowFeedback(Stamp(elapsed)));
        Assert.Equal(Math.Min(elapsed,6),gesture.FeedbackProgress(Stamp(elapsed)),5);
        gesture.Cancel();Assert.False(gesture.ShouldShowFeedback(Stamp(10)));
    }
    [Fact] public void QuickTapNeverShowsFeedbackOrLeavesAPendingDisplay()=>WpfTestHost.Run(async()=>
    {
        int accepted=0;using var presenter=new GuidePressPresenter(_=>accepted++,()=>"Predeterminado");
        var now=Stopwatch.GetTimestamp();presenter.Observe(new(true,"physical-a",now));
        Assert.False(presenter.IsFeedbackVisible);Assert.Null(presenter.CountdownText);
        presenter.Observe(new(false,"physical-a",now+Stamp(.1)));
        Assert.Equal(1,accepted);await Task.Delay(300);
        Assert.False(presenter.IsFeedbackVisible);Assert.Null(presenter.CountdownText);
    });
    [Fact] public void VisualCountdownIncludesHiddenTimeAndPhysicalDisconnectCancelsIt()=>WpfTestHost.Run(()=>
    {
        int accepted=0;using var presenter=new GuidePressPresenter(_=>accepted++,()=>"Predeterminado");
        presenter.Observe(new(true,"physical-a",Stopwatch.GetTimestamp()));
        Assert.False(presenter.IsFeedbackVisible);Assert.Null(presenter.CountdownText);
        presenter.Cancel();
        presenter.Observe(new(true,"physical-a",Stopwatch.GetTimestamp()-Stamp(2)));
        Assert.True(presenter.IsFeedbackVisible);Assert.InRange(presenter.FeedbackValue,2,2.1);Assert.Equal("4,0",presenter.CountdownText);
        presenter.Cancel();Assert.False(presenter.IsFeedbackVisible);Assert.Null(presenter.CountdownText);Assert.Equal(0,accepted);
        presenter.Observe(new(false,"physical-a",Stopwatch.GetTimestamp()));Assert.Equal(0,accepted);
    });
    [Fact] public void HeaderWrapsAndKeepsTheGuideOpenerAt1080And4K()=>WpfTestHost.Run(async()=>
    {
        var view=new ControlCenterView();view.SetQuickSnapshot(new(false,true,true,true,true,true,true,true,null,null,"", "60 Hz",Theme:"Azul"));
        var host=new Window{Content=view,ShowActivated=false,ShowInTaskbar=false,Left=-10000};
        try
        {
            foreach(var scale in new[]{1d,2d})foreach(int count in new[]{1,2,3,4})
            {
                host.Width=1920*scale;host.Height=1080*scale;view.LayoutTransform=new ScaleTransform(scale,scale);
                var items=Enumerable.Range(1,count).Select(i=>new ControllerControlCenterItem($"Mando {i}",$"physical-{i}",i%2==0?"Xbox Wireless":"Bluetooth",i==3?"No disponible":"Alta",i==3?"":"▰▰▰▰")).ToArray();
                view.SetItems(items);view.SetOpeningController("physical-1");host.Show();await view.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);view.UpdateLayout();
                var rows=(ItemsControl)view.FindName("ControllerRows");var cards=Descendants<Border>(rows).Where(x=>x.Tag is string).ToArray();Assert.Equal(count,cards.Length);
                Assert.All(cards,card=>{var bounds=card.TransformToAncestor(rows).TransformBounds(new Rect(card.RenderSize));Assert.InRange(bounds.Left,0,rows.ActualWidth);Assert.True(bounds.Right<=rows.ActualWidth+1);});
                Assert.True(((ControllerControlCenterItem)cards[0].DataContext).IsGuideOpener);Assert.All(cards.Skip(1),card=>Assert.False(((ControllerControlCenterItem)card.DataContext).IsGuideOpener));
                var expected=(Color)ColorConverter.ConvertFromString("#BBFA18");Assert.Equal(expected,Assert.IsType<SolidColorBrush>(cards[0].BorderBrush).Color);
                if(count==2)Assert.Equal(cards[0].TranslatePoint(new Point(),rows).Y,cards[1].TranslatePoint(new Point(),rows).Y);
                if(count==4)Assert.True(cards[3].TranslatePoint(new Point(),rows).Y>cards[0].TranslatePoint(new Point(),rows).Y);
                view.BeginNavigation();view.Navigate(ControlCenterNavigation.Down);Assert.Equal("physical-1",view.OpeningControllerIdentity);
                view.SetItems(items.Select(item=>item with{Battery=item.BatteryGlyph.Length==0?"No disponible":"Media",BatteryGlyph=item.BatteryGlyph.Length==0?"":"▰▰▰▱"}).ToArray());await view.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);view.UpdateLayout();Assert.Equal("physical-1",view.OpeningControllerIdentity);
                Capture(host,$"header-{(int)(1080*scale)}-{count}.png");
            }
        }finally{host.Close();}
    });
    [Fact] public void OsdSizeAndPositionReconfigureTheRealExistingWindow()=>WpfTestHost.Run(async()=>
    {
        var settings=new MemorySettings();var shell=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await shell.InitializeAsync();var coordinator=new ControlCenterQuickCoordinator(shell,()=>null,()=>"");
        var source=new MainViewModel(true,validationConsoleShell:shell);using var model=new ConsoleShellViewModel(source,shell,new ConsoleNavigationService(),new SimulatedGamepadInputProvider(),new AppPaths(true,explicitDataRoot:Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString())));
        model.Open(ConsoleView.Settings);model.SelectedSettingsCategory=model.SettingsCategories.Single(c=>c.Key=="Osd");var row=model.CurrentSettings.Single(r=>r.Label=="Tamaño del OSD");
        var window=new OsdOverlayWindow();
        try
        {
            foreach(int size in new[]{75,150})foreach(var position in Enum.GetValues<OsdPosition>())
            {
                await coordinator.ApplyAsync(new("osd-size",size.ToString()));await coordinator.ApplyAsync(new("osd-position",((int)position).ToString()));
                Assert.Equal(size,source.OsdSizePercent);Assert.Equal(size,row.NumberValue);Assert.Same(row,model.CurrentSettings.Single(r=>r.Label=="Tamaño del OSD"));
                window.Configure(shell.Preferences.Osd);window.Show();window.UpdateLayout();Assert.Equal(128*size/100d,window.MinWidth);Assert.InRange(window.ActualWidth,window.MinWidth-0.75,160*size/100d+0.75);
                foreach(var resolution in new[]{new Size(1920,1080),new Size(3840,2160)}){window.Place(new Rect(resolution),position);Assert.True(window.Left>=0&&window.Top>=0&&window.Left+window.ActualWidth<=resolution.Width&&window.Top+window.ActualHeight<=resolution.Height);}
                var reloaded=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await reloaded.InitializeAsync();Assert.Equal(size,reloaded.Preferences.Osd.SizePercent);Assert.Equal(position,reloaded.Preferences.Osd.Position);
            }
        }finally{window.Close();}
    });
    private static IEnumerable<T> Descendants<T>(DependencyObject parent)where T:DependencyObject{for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){var child=VisualTreeHelper.GetChild(parent,i);if(child is T value)yield return value;foreach(var nested in Descendants<T>(child))yield return nested;}}
    private static void Capture(Window host,string name){var folder=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../artifacts/control-center-guide-gestures"));Directory.CreateDirectory(folder);var image=new RenderTargetBitmap((int)host.ActualWidth,(int)host.ActualHeight,96,96,PixelFormats.Pbgra32);image.Render(host);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var file=File.Create(Path.Combine(folder,name));encoder.Save(file);}
    private sealed class MemorySettings:ISettingsRepository{private readonly Dictionary<string,string> values=[];public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));public Task SetAsync(string key,string value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}}
}
