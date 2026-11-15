using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace SynCore.App;

public readonly record struct ConsoleMonitorBounds(int Left,int Top,int Right,int Bottom)
{
    internal int Width=>Math.Max(1,Right-Left);
    internal int Height=>Math.Max(1,Bottom-Top);
}

internal static class ConsoleFullscreenWindow
{
    internal static readonly IntPtr HwndTopmost=new(-1);
    private const uint MonitorDefaultToNearest=2,SwpNoSize=0x0001,SwpNoMove=0x0002,SwpNoZOrder=0x0004,SwpNoActivate=0x0010,SwpFrameChanged=0x0020,SwpShowWindow=0x0040;
    private const int GwlStyle=-16,WsCaption=0x00C00000,WsThickFrame=0x00040000;

    internal static ConsoleMonitorBounds GetMonitorBounds(IntPtr window)
    {
        var monitor=MonitorFromWindow(window,MonitorDefaultToNearest);var info=new MonitorInfo{Size=(uint)Marshal.SizeOf<MonitorInfo>()};
        if(monitor!=IntPtr.Zero&&GetMonitorInfo(monitor,ref info))return SelectFullBounds(From(info.Monitor),From(info.Work));
        var screen=System.Windows.Forms.Screen.FromHandle(window).Bounds;return new(screen.Left,screen.Top,screen.Right,screen.Bottom);
    }

    internal static ConsoleMonitorBounds SelectFullBounds(ConsoleMonitorBounds monitor,ConsoleMonitorBounds work)=>monitor;

    internal static void Apply(Window window,ConsoleMonitorBounds bounds)
    {
        var handle=new WindowInteropHelper(window).EnsureHandle();PrepareBorderless(handle);window.WindowState=WindowState.Normal;var transform=PresentationSource.FromVisual(window)?.CompositionTarget?.TransformFromDevice??System.Windows.Media.Matrix.Identity;var topLeft=transform.Transform(new Point(bounds.Left,bounds.Top));var bottomRight=transform.Transform(new Point(bounds.Right,bounds.Bottom));window.Left=topLeft.X;window.Top=topLeft.Y;window.Width=Math.Max(1,bottomRight.X-topLeft.X);window.Height=Math.Max(1,bottomRight.Y-topLeft.Y);SetWindowPos(handle,IntPtr.Zero,bounds.Left,bounds.Top,bounds.Width,bounds.Height,SwpNoZOrder|SwpNoActivate|SwpFrameChanged);
    }

    internal static void PrepareBorderless(IntPtr window)
    {
        var style=GetWindowStyle(window);var borderless=new IntPtr(style.ToInt64()&~(WsCaption|WsThickFrame));if(borderless!=style)SetWindowStyle(window,borderless);SetWindowPos(window,IntPtr.Zero,0,0,0,0,SwpNoMove|SwpNoSize|SwpNoZOrder|SwpNoActivate|SwpFrameChanged);
    }

    internal static void PositionOffscreen(IntPtr window,ConsoleMonitorBounds bounds)=>SetWindowPos(window,IntPtr.Zero,bounds.Right+64,bounds.Top,bounds.Width,bounds.Height,SwpNoZOrder|SwpNoActivate);
    internal static void PositionTopmost(IntPtr window,ConsoleMonitorBounds bounds,bool activate)=>SetWindowPos(window,HwndTopmost,bounds.Left,bounds.Top,bounds.Width,bounds.Height,SwpShowWindow|SwpFrameChanged|(activate?0:SwpNoActivate));

    private static ConsoleMonitorBounds From(NativeRect value)=>new(value.Left,value.Top,value.Right,value.Bottom);
    private static IntPtr GetWindowStyle(IntPtr window)=>IntPtr.Size==8?GetWindowLongPtr(window,GwlStyle):new IntPtr(GetWindowLong(window,GwlStyle));
    private static void SetWindowStyle(IntPtr window,IntPtr style){if(IntPtr.Size==8)SetWindowLongPtr(window,GwlStyle,style);else SetWindowLong(window,GwlStyle,style.ToInt32());}

    [StructLayout(LayoutKind.Sequential)]private struct NativeRect{public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential)]private struct MonitorInfo{public uint Size;public NativeRect Monitor,Work;public uint Flags;}
    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window,uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    [return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetMonitorInfo(IntPtr monitor,ref MonitorInfo info);
    [DllImport("user32.dll",SetLastError=true)]private static extern int GetWindowLong(IntPtr window,int index);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW",SetLastError=true)]private static extern IntPtr GetWindowLongPtr(IntPtr window,int index);
    [DllImport("user32.dll",SetLastError=true)]private static extern int SetWindowLong(IntPtr window,int index,int value);
    [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW",SetLastError=true)]private static extern IntPtr SetWindowLongPtr(IntPtr window,int index,IntPtr value);
    [DllImport("user32.dll",SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]private static extern bool SetWindowPos(IntPtr window,IntPtr insertAfter,int x,int y,int width,int height,uint flags);
}
