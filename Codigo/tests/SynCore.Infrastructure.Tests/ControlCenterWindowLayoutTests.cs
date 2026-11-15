using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using SynCore.App;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ControlCenterWindowLayoutTests
{
    [Theory][InlineData(1920,1080,1)][InlineData(1920,1080,1.25)][InlineData(1920,1080,1.5)][InlineData(2560,1440,1.5)][InlineData(3840,2160,1.5)]
    public void ExpandedGamePanelRemainsCenteredInsideMonitorWithoutOpaqueFrame(int width,int height,double dpi)=>WpfTestHost.Run(async()=>
    {
        var area=new Rect(-10000,0,width/dpi,height/dpi-48);
        var panel=new ControlCenterView();
        var window=new Window{Content=panel,WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=Brushes.Transparent,ShowInTaskbar=false,ShowActivated=false,Left=area.Left};
        window.SizeChanged+=(_,_)=>ControlCenterWindowLayout.Center(window,area);
        ControlCenterWindowLayout.Prepare(window,panel,area);
        try
        {
            window.Show();window.UpdateLayout();ControlCenterWindowLayout.Prepare(window,panel,area);window.UpdateLayout();ControlCenterWindowLayout.Center(window,area);panel.BeginNavigation();await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            var collapsedHeight=window.ActualHeight;
            panel.Navigate(ControlCenterNavigation.Accept);await Dispatcher.Yield(DispatcherPriority.ContextIdle);window.UpdateLayout();
            Assert.Equal(collapsedHeight,window.ActualHeight);Assert.Equal(SizeToContent.Manual,window.SizeToContent);
            Assert.InRange(window.Left,area.Left,area.Right-window.ActualWidth+.1);
            Assert.InRange(window.Top,area.Top,area.Bottom-window.ActualHeight+.1);
            Assert.InRange(Math.Abs(window.Top+window.ActualHeight/2-(area.Top+area.Height/2)),0,1);
            Assert.InRange(panel.RenderSize.Width*((ScaleTransform)panel.LayoutTransform).ScaleX,window.ActualWidth-1,window.ActualWidth+1);
            var scroll=(System.Windows.Controls.ScrollViewer)panel.FindName("MainScroll");Assert.True(scroll.ViewportHeight>0);
            for(var i=0;i<14;i++){panel.Navigate(ControlCenterNavigation.Down);await Dispatcher.Yield(DispatcherPriority.ContextIdle);}
            Assert.True(window.Top+window.ActualHeight<=area.Bottom+1);Assert.Equal(Brushes.Transparent,window.Background);
        }
        finally{window.Close();}
    });
}
