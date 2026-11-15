using System.Windows;
using System.Windows.Interop;

namespace SynCore.App;

// WPF chooses the first hardware HWND target for BitmapCache intermediates,
// including hidden windows. A lost desktop device must not back console caches.
internal sealed class ConsoleDesktopRenderTargetLease : IDisposable
{
    private HwndSource? source;
    private Window? console;
    private readonly RenderMode previousMode;

    internal ConsoleDesktopRenderTargetLease(Window desktop,Window console)
    {
        var handle=new WindowInteropHelper(desktop).EnsureHandle();
        source=HwndSource.FromHwnd(handle)!;
        var target=source.CompositionTarget!;
        previousMode=target.RenderMode;
        target.RenderMode=RenderMode.SoftwareOnly;
        this.console=console;
        console.Closed+=ConsoleClosed;
    }

    private void ConsoleClosed(object? sender,EventArgs e)=>Dispose();

    public void Dispose()
    {
        if(console is not null){console.Closed-=ConsoleClosed;console=null;}
        var previousSource=source;source=null;
        if(previousSource is not null&&!previousSource.IsDisposed&&previousSource.CompositionTarget is { } target)target.RenderMode=previousMode;
    }
}
