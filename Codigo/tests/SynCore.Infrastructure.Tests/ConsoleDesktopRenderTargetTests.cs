using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using SynCore.App;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleDesktopRenderTargetTests
{
    [Theory]
    [InlineData(RenderMode.Default)]
    [InlineData(RenderMode.SoftwareOnly)]
    public void HiddenDesktopCannotSupplyHardwareCachesWhileConsoleKeepsItsOwnTarget(RenderMode original)=>WpfTestHost.Run(async()=>
    {
        var desktop=CreateWindow(new TextBox{Text="Desktop selection"});
        desktop.Show();desktop.Hide();
        var desktopSource=HwndSource.FromHwnd(new WindowInteropHelper(desktop).Handle)!;
        desktopSource.CompositionTarget!.RenderMode=original;
        var desktopRoot=desktopSource.RootVisual;
        var desktopPosition=new Point(desktop.Left,desktop.Top);
        for(var i=0;i<3;i++)
        {
            var cachedBackground=new Border{Background=Brushes.DarkGreen,CacheMode=new BitmapCache(),Effect=new BlurEffect{Radius=2}};
            var console=CreateWindow(cachedBackground);
            using var lease=new ConsoleDesktopRenderTargetLease(desktop,console);
            console.Show();
            var consoleSource=HwndSource.FromHwnd(new WindowInteropHelper(console).Handle)!;
            await console.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ContextIdle);
            Assert.Equal(RenderMode.SoftwareOnly,desktopSource.CompositionTarget.RenderMode);
            Assert.Equal(RenderMode.Default,consoleSource.CompositionTarget!.RenderMode);
            Assert.False(desktop.IsVisible);
            Assert.Equal(desktopPosition,new Point(desktop.Left,desktop.Top));
            Assert.Same(desktopRoot,desktopSource.RootVisual);
            console.Hide();console.Show();
            await console.Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ContextIdle);
            Assert.Same(consoleSource,HwndSource.FromHwnd(new WindowInteropHelper(console).Handle));
            Assert.Same(cachedBackground,console.Content);
            Assert.Equal(RenderMode.SoftwareOnly,desktopSource.CompositionTarget.RenderMode);
            console.Close();
            Assert.Equal(original,desktopSource.CompositionTarget.RenderMode);
        }
        desktop.Close();
    });

    [Fact]
    public void DesktopDisposalBeforeConsoleCloseIsSafeAndLeaseIsIdempotent()=>WpfTestHost.Run(()=>
    {
        var desktop=CreateWindow(new Border());desktop.Show();desktop.Hide();
        var console=CreateWindow(new Border());
        var lease=new ConsoleDesktopRenderTargetLease(desktop,console);
        console.Show();desktop.Close();console.Close();
        lease.Dispose();lease.Dispose();
    });

    [Fact]
    public void EarlyReleaseRestoresDesktopWithoutShowingIt()=>WpfTestHost.Run(()=>
    {
        var desktop=CreateWindow(new Border());desktop.Show();desktop.Hide();
        var target=HwndSource.FromHwnd(new WindowInteropHelper(desktop).Handle)!.CompositionTarget!;
        var console=CreateWindow(new Border());
        var lease=new ConsoleDesktopRenderTargetLease(desktop,console);
        lease.Dispose();
        Assert.Equal(RenderMode.Default,target.RenderMode);
        Assert.False(desktop.IsVisible);
        console.Show();console.Close();desktop.Close();
    });

    private static Window CreateWindow(UIElement content)=>new(){Content=content,Width=400,Height=240,Left=-8000,Top=0,ShowActivated=false,ShowInTaskbar=false};
}
