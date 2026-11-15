using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SynCore.App;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ControlCenterFinalRegressionTests
{
    [Fact] public void HeldDirectionRepeatsWithoutNewPhysicalSamplesAndNeverCatchesUp()
    {
        var repeat=new ControlCenterDirectionRepeat();Assert.Equal(0x80u,repeat.Poll(0x80,0,1000));
        Assert.Equal(0u,repeat.Poll(0x80,239,1000));Assert.Equal(0x80u,repeat.Poll(0x80,240,1000));
        Assert.Equal(0u,repeat.Poll(0x80,300,1000));Assert.Equal(0x80u,repeat.Poll(0x80,315,1000));
        Assert.Equal(0x80u,repeat.Poll(0x80,3000,1000));Assert.Equal(0u,repeat.Poll(0x80,3001,1000));
        Assert.Equal(0u,repeat.Poll(0,3010,1000));Assert.Equal(0x40u,repeat.Poll(0x40,3011,1000));
    }
    [Theory][InlineData(1280,720)][InlineData(1706,960)][InlineData(2560,1440)]
    public void FirstOpeningIsPositionedBeforeItBecomesVisible(int width,int height)=>WpfTestHost.Run(()=>
    {
        var panel=new ControlCenterView();var window=new Window{Content=panel,WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=Brushes.Transparent,ShowInTaskbar=false,ShowActivated=false};
        var area=new Rect(-10000,0,width,height);
        ControlCenterWindowLayout.Prepare(window,panel,area);
        Assert.False(window.IsVisible);Assert.InRange(window.Left,area.Left,area.Right-window.Width);Assert.True(window.Top>=area.Top);
        try{window.Show();window.UpdateLayout();ControlCenterWindowLayout.Center(window,area);Assert.True(window.Top+window.ActualHeight<=area.Bottom);}
        finally{window.Close();}
    });
    [Fact] public void PendingCommandIgnoresStaleSelectionUntilItsOwnAcknowledgment()=>WpfTestHost.Run(async()=>
    {
        var view=new ControlCenterView();var state=new ControlCenterQuickSnapshot(true,true,true,true,true,true,true,true,123,DateTimeOffset.UtcNow,"Fixture","240 Hz",SystemProfile:0);
        var completion=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);ControlCenterQuickCommand? sent=null;
        view.Configure(value=>{sent=value;return completion.Task;});view.SetQuickSnapshot(state);
        var window=new Window{Content=view,Width=740,Height=1000,Left=-10000,ShowInTaskbar=false,ShowActivated=false};
        try
        {
            window.Show();view.BeginNavigation();view.Navigate(ControlCenterNavigation.Down);view.Navigate(ControlCenterNavigation.Down);view.Navigate(ControlCenterNavigation.Accept);
            while(view.FocusedQuickKey!="system-profile")view.Navigate(ControlCenterNavigation.Down);
            view.Navigate(ControlCenterNavigation.Accept);view.Navigate(ControlCenterNavigation.Down);view.Navigate(ControlCenterNavigation.Accept);
            var rows=(StackPanel)view.FindName("QuickRows");var row=rows.Children.OfType<StackPanel>().SelectMany(x=>x.Children.OfType<Border>()).Single(x=>Equals(x.Tag,"system-profile"));
            var selector=Walk<ComboBox>(row).Single();Assert.Equal(1,selector.SelectedIndex);Assert.NotNull(sent);
            view.SetQuickSnapshot(state);Assert.Equal(1,selector.SelectedIndex);
            view.SetQuickSnapshot(state with{SystemProfile=1,CompletedCommandId=sent!.RequestId});Assert.Equal(1,selector.SelectedIndex);
            completion.SetResult();await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            view.SetQuickSnapshot(state with{SystemProfile=0});Assert.Equal(0,selector.SelectedIndex);
        }
        finally{completion.TrySetResult();window.Close();}
    });
    [Fact] public void QueuedOverlayCannotResurrectAfterHideOrDispose()=>WpfTestHost.Run(async()=>
    {
        var host=new OsdOverlayWindowHost(new ConsoleOverlayOwnershipCoordinator());var sample=new SynCore.Core.OsdTelemetrySnapshot(DateTimeOffset.UtcNow,60,16.7,20,60,30,50,1,1);
        await Task.Run(()=>{host.Show(sample);host.Hide();});await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);Assert.False(host.IsVisible);
        await Task.Run(()=>{host.Show(sample);host.Dispose();});await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);Assert.False(host.IsVisible);
    });
    [Fact] public void HandoffStopsSimulationButRetainsCoverUntilReturn()=>WpfTestHost.Run(async()=>
    {
        var state=new MiniArcadeState(Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".json"));await state.Ready;
        var view=new LaunchExperienceView();var artwork=new DrawingImage();var window=new Window{Content=view,ShowInTaskbar=false,ShowActivated=false,Left=-10000};
        try{window.Show();view.Begin("Fixture",artwork,state,null);view.FreezeForHandoff();Assert.False(view.IsRunning);Assert.Null(view.Engine);Assert.Same(artwork,((Image)view.FindName("Artwork")).Source);Assert.Null(((MiniArcadeSurface)view.FindName("Arena")).Engine);Assert.Equal(Visibility.Collapsed,((FrameworkElement)view.FindName("ArcadePanel")).Visibility);view.Stop();Assert.Null(((Image)view.FindName("Backdrop")).Source);}
        finally{window.Close();}
    });
    private static IEnumerable<T> Walk<T>(DependencyObject root)where T:DependencyObject{for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var child=VisualTreeHelper.GetChild(root,i);if(child is T value)yield return value;foreach(var next in Walk<T>(child))yield return next;}}
}
