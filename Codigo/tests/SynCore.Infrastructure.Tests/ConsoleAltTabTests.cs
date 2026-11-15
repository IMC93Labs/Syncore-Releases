using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using SynCore.App;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleAltTabTests
{
    [Fact]
    public void NewConsoleEntryStartsTopmost()=>WithWindow((window,handle,bounds)=>
    {
        ConsoleShellWindow.ConfigureTopmostForConsoleEntry(window);
        Assert.True(window.Topmost);
    });

    [Fact]
    public void DeactivationReleasesTopmost()=>WithWindow((window,handle,bounds)=>
    {
        ConsoleShellWindow.ConfigureTopmostForConsoleEntry(window);
        ConsoleShellWindow.ReleaseTopmostForDeactivation(window);
        Assert.False(window.Topmost);
    });

    [Fact]
    public void LaterActivationDoesNotRestoreTopmost()=>WithWindow((window,handle,bounds)=>
    {
        ConsoleShellWindow.ReleaseTopmostForDeactivation(window);
        window.Activate();window.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
        Assert.False(window.Topmost);
    });

    [Fact]
    public void ReturnReusesSameConsoleWindow()=>WithWindow((window,handle,bounds)=>
    {
        var content=window.Content;
        ConsoleShellWindow.ReleaseTopmostForDeactivation(window);window.Activate();
        Assert.Same(content,window.Content);Assert.Equal(handle,new WindowInteropHelper(window).Handle);
    });

    [Fact]
    public void ReturnKeepsFullscreenAndNavigationSurface()=>WithWindow((window,handle,bounds)=>
    {
        var navigationSurface=window.Content;
        ConsoleShellWindow.ReleaseTopmostForDeactivation(window);window.Activate();
        Assert.True(GetWindowRect(handle,out var rect));Assert.True(GetClientRect(handle,out var client));
        Assert.Equal(bounds.Left,rect.Left);Assert.Equal(bounds.Top,rect.Top);
        Assert.Equal(bounds.Right,rect.Right);Assert.Equal(bounds.Bottom,rect.Bottom);
        Assert.Equal(bounds.Width,client.Right);Assert.Equal(bounds.Height,client.Bottom);
        Assert.Equal(WindowStyle.None,window.WindowStyle);Assert.Equal(ResizeMode.NoResize,window.ResizeMode);
        Assert.Same(navigationSurface,window.Content);
    });

    [Fact]
    public void ClosingAndEnteringAgainConfiguresNewWindowTopmost()
    {
        WithWindow((first,firstHandle,bounds)=>
        {
            ConsoleShellWindow.ReleaseTopmostForDeactivation(first);Assert.False(first.Topmost);
        });
        WithWindow((second,secondHandle,bounds)=>
        {
            ConsoleShellWindow.ConfigureTopmostForConsoleEntry(second);Assert.True(second.Topmost);
        });
    }

    private static void WithWindow(Action<Window,IntPtr,ConsoleMonitorBounds> check)
    {
        WpfTestHost.Run(() =>
        {
            Window? window=null;
            try
            {
                window=new Window{WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,ShowActivated=false,Content=new System.Windows.Controls.Grid()};
                var handle=new WindowInteropHelper(window).EnsureHandle();
                var bounds=ConsoleFullscreenWindow.GetMonitorBounds(handle);
                ConsoleFullscreenWindow.Apply(window,bounds);window.Show();
                window.Dispatcher.Invoke(()=>{},DispatcherPriority.ApplicationIdle);
                check(window,handle,bounds);
            }
            finally{window?.Close();}
        });
    }
    [StructLayout(LayoutKind.Sequential)]private struct Rect{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetWindowRect(IntPtr hwnd,out Rect rect);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetClientRect(IntPtr hwnd,out Rect rect);
}
