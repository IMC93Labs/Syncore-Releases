using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SynCore.App.Services;

namespace SynCore.App;

internal sealed class GameControllerNoticeWindow:Window,IDisposable
{
    private readonly IGamepadInputProvider gamepad;
    private readonly GameControllerNotice notice;
    private readonly ControllerBatteryTelemetry? batteries;
    private readonly Func<bool> gameActive;
    private readonly TextBlock label=new(){Foreground=Brushes.White,FontSize=16};
    private readonly DispatcherTimer timer;
    private bool disposed;
    internal GameControllerNoticeWindow(IGamepadInputProvider gamepad,Func<bool> gameActive,ControllerBatteryTelemetry? batteries=null)
    {
        this.gamepad=gamepad;this.batteries=batteries;this.gameActive=gameActive;
        Width=280;Height=56;WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;
        ShowActivated=false;ShowInTaskbar=false;Focusable=false;IsHitTestVisible=false;Topmost=true;
        AllowsTransparency=true;Background=Brushes.Transparent;
        Content=new Border{Background=new SolidColorBrush(Color.FromArgb(230,20,27,38)),CornerRadius=new CornerRadius(12),Padding=new Thickness(18),Child=label};
        SourceInitialized+=(_,_)=>{var h=new WindowInteropHelper(this).Handle;SetWindowLongPtr(h,-20,new IntPtr(GetWindowLongPtr(h,-20).ToInt64()|0x08000000L|0x80L|0x20L));};
        notice=new(gamepad.IsConnected,gameActive,Present,()=>Environment.TickCount64);
        timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};timer.Tick+=Tick;
        gamepad.ConnectionChanged+=ConnectionChanged;
        if(batteries is not null)batteries.Changed+=BatteryChanged;
        timer.Start();
    }
    private void ConnectionChanged(object? sender,bool connected)=>Dispatcher.BeginInvoke(()=>{if(!disposed)notice.ConnectionChanged(connected);});
    private long nextBatteryCheck;
    private bool refreshingBattery;
    private string? lastBatteryTrace;
    private void ApplyBatterySnapshot()
    {
        if(disposed||batteries is null)return;
        var snapshot=batteries.Current;
        var trace=$"gameActive={gameActive()}; physicalLevels={string.Join(',',snapshot.Select(state=>$"{state.Level}/charging={state.IsCharging}"))}";
        if(trace!=lastBatteryTrace){lastBatteryTrace=trace;ControllerRuntimeDiagnostics.Write("BatteryNotice",trace);}
        notice.BatteryInventoryChanged(snapshot);
    }
    private void BatteryChanged(object? sender,EventArgs e)=>Dispatcher.BeginInvoke(ApplyBatterySnapshot);
    private async Task ReadBatteryAsync()
    {
        if(disposed||refreshingBattery||batteries is null)return;
        refreshingBattery=true;
        try{await Task.Run(()=>batteries.Refresh());ApplyBatterySnapshot();}
        finally{refreshingBattery=false;}
    }
    private void Tick(object? sender,EventArgs e){if(Environment.TickCount64>=nextBatteryCheck){nextBatteryCheck=Environment.TickCount64+2000;_=ReadBatteryAsync();}notice.Tick();}
    private void Present(string? message)
    {
        if(message is null){Hide();return;}
        label.Text=message;
        if(message.StartsWith("Batería",StringComparison.Ordinal))ControllerRuntimeDiagnostics.Write("BatteryNotice",$"shown; message={message}; passive=True; durationMs=3000");
        var screen=System.Windows.Forms.Screen.FromHandle(GetForegroundWindow());
        var h=new WindowInteropHelper(this).EnsureHandle();
        if(!IsVisible)Show();
        if(GetWindowRect(h,out var rect))SetWindowPos(h,new IntPtr(-1),screen.Bounds.Right-(rect.Right-rect.Left)-24,screen.Bounds.Top+24,0,0,0x1|0x10|0x40);
        timer.Start();
    }
    public void Dispose(){if(disposed)return;disposed=true;gamepad.ConnectionChanged-=ConnectionChanged;if(batteries is not null)batteries.Changed-=BatteryChanged;timer.Stop();timer.Tick-=Tick;Close();}
    [StructLayout(LayoutKind.Sequential)]private struct Rect{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")]private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]private static extern IntPtr GetWindowLongPtr(IntPtr h,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")]private static extern IntPtr SetWindowLongPtr(IntPtr h,int index,IntPtr value);
    [DllImport("user32.dll")]private static extern bool GetWindowRect(IntPtr h,out Rect rect);
    [DllImport("user32.dll")]private static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,uint flags);
}
