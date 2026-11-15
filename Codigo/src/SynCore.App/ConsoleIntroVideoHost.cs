using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace SynCore.App;

internal sealed class ConsoleIntroVideoHost : HwndHost
{
    private const int WsChild=0x40000000;private const int SsBlackRect=0x00000004;private const int WmSetCursor=0x0020;private IntPtr handle;
    internal IntPtr VideoHandle=>handle;
    internal event Action? SkipRequested;
    internal void ShowVideo(){if(handle!=IntPtr.Zero)ShowWindow(handle,5);}
    internal void HideVideo(){if(handle!=IntPtr.Zero)ShowWindow(handle,0);}
    protected override HandleRef BuildWindowCore(HandleRef parent){handle=CreateWindowEx(0,"STATIC",null,WsChild|SsBlackRect,0,0,1,1,parent.Handle,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero);if(handle==IntPtr.Zero)throw new InvalidOperationException("No se pudo crear la superficie de vídeo.");return new HandleRef(this,handle);}
    protected override IntPtr WndProc(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled){if(message==0x0100&&wParam.ToInt32() is 0x0D or 0x20 or 0x1B&&SkipRequested is not null){SkipRequested.Invoke();handled=true;return IntPtr.Zero;}if(message==WmSetCursor){SetCursor(IntPtr.Zero);handled=true;return IntPtr.Zero;}return base.WndProc(hwnd,message,wParam,lParam,ref handled);}
    protected override void DestroyWindowCore(HandleRef hwnd){if(hwnd.Handle!=IntPtr.Zero)DestroyWindow(hwnd.Handle);handle=IntPtr.Zero;}
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern IntPtr CreateWindowEx(int exStyle,string className,string? windowName,int style,int x,int y,int width,int height,IntPtr parent,IntPtr menu,IntPtr instance,IntPtr parameter);
    [DllImport("user32.dll",SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool ShowWindow(IntPtr hwnd,int command);
    [DllImport("user32.dll")]private static extern IntPtr SetCursor(IntPtr cursor);
}
