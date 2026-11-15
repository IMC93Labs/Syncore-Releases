using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Interop;
using System.Runtime.InteropServices;
using SynCore.Core;
using SynCore.App.Services;
using SynCore.Infrastructure;

namespace SynCore.App;

public sealed class AgentUiHost:IDisposable
{
    private readonly CancellationTokenSource shutdown=new();private readonly System.Windows.Forms.NotifyIcon tray;private readonly System.Windows.Forms.ToolStripMenuItem statusMenu;private readonly Window panel;private readonly TextBlock gameText;private readonly TextBlock operationText;private readonly TextBlock pendingText;private readonly ProgressBar progressBar;private readonly IMainWindowCoordinator windows;private readonly Func<Task> exitCompletely;private readonly SemaphoreSlim actionGate=new(1,1);private readonly InstanceDiagnostics diagnostics;private readonly TransferCenterService transfers;private readonly IGameLauncherService launcher;private readonly ConsoleOverlayOwnershipCoordinator overlayOwnership;private long lastToggleTick;private bool disposed;
    public AgentUiHost(string executable,IMainWindowCoordinator windows,Func<Task> exitCompletely,InstanceDiagnostics diagnostics,TransferCenterService transfers,IGameLauncherService launcher,ConsoleOverlayOwnershipCoordinator overlayOwnership)
    {
        this.windows=windows;this.exitCompletely=exitCompletely;this.diagnostics=diagnostics;this.transfers=transfers;this.launcher=launcher;this.overlayOwnership=overlayOwnership;
        gameText=new(){Foreground=new SolidColorBrush(Color.FromRgb(243,245,242)),FontSize=14,FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis};operationText=new(){Foreground=new SolidColorBrush(Color.FromRgb(174,182,177)),FontSize=12,Margin=new Thickness(0,5,0,0),TextWrapping=TextWrapping.Wrap};pendingText=new(){Foreground=new SolidColorBrush(Color.FromRgb(152,163,156)),FontSize=11,Margin=new Thickness(0,5,0,0)};progressBar=new(){Height=5,Margin=new Thickness(0,9,0,0),Minimum=0,Maximum=100,Foreground=new SolidColorBrush(Color.FromRgb(183,245,42)),Background=new SolidColorBrush(Color.FromRgb(32,39,40))};
        var header=new Grid();header.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});header.ColumnDefinitions.Add(new(){Width=GridLength.Auto});header.Children.Add(new TextBlock{Text=ProductIdentity.DisplayName+" · Transferencias",Foreground=new SolidColorBrush(Color.FromRgb(183,245,42)),FontSize=12,FontWeight=FontWeights.Bold,VerticalAlignment=VerticalAlignment.Center});var close=new Button{Content="×",Width=24,Height=22,Padding=new Thickness(0),Margin=new Thickness(8,-4,-5,0),Foreground=new SolidColorBrush(Color.FromRgb(243,245,242)),Background=Brushes.Transparent,BorderThickness=new Thickness(0),FontSize=16,ToolTip="No volver a mostrar automáticamente durante esta sesión",Focusable=false,Cursor=System.Windows.Input.Cursors.Hand};Grid.SetColumn(close,1);close.Click+=(_,_)=>transfers.HideManually();header.Children.Add(close);
        panel=new(){Title=ProductIdentity.DisplayName+" · Transferencias",Width=405,Height=190,WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,ShowActivated=false,Topmost=true,AllowsTransparency=true,Background=Brushes.Transparent,Content=new Border{Padding=new Thickness(16,13,16,14),CornerRadius=new CornerRadius(14),BorderThickness=new Thickness(1),BorderBrush=new SolidColorBrush(Color.FromArgb(120,86,96,91)),Background=new SolidColorBrush(Color.FromArgb(238,24,31,32)),Child=new StackPanel{Children={header,gameText,operationText,pendingText,progressBar}}}};
        var menu=new System.Windows.Forms.ContextMenuStrip();menu.Items.Add("Abrir "+ProductIdentity.DisplayName,null,async(_,_)=>await RunOnceAsync(windows.ShowOrActivateAsync));menu.Items.Add("Ocultar "+ProductIdentity.DisplayName,null,async(_,_)=>await RunOnceAsync(windows.HideAsync));statusMenu=(System.Windows.Forms.ToolStripMenuItem)menu.Items.Add("Estado: Todo sincronizado");statusMenu.Enabled=false;menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());menu.Items.Add("Salir completamente",null,async(_,_)=>await RunOnceAsync(exitCompletely));tray=new(){Text=ProductIdentity.DisplayName+" · Todo sincronizado",Icon=LoadTrayIcon(executable),ContextMenuStrip=menu,Visible=true};tray.MouseClick+=TrayMouseClick;windows.FirstHiddenToTray+=WindowsFirstHiddenToTray;transfers.Changed+=TransfersChanged;overlayOwnership.ConsoleActiveChanged+=ConsoleActiveChanged;diagnostics.TrayChanged(1);ShowSnapshot(transfers.Current);
    }
    public CancellationToken Token=>shutdown.Token;public void RequestShutdown()=>shutdown.Cancel();
    private UpdateNoticeWindow? updateNotice;
    public void NotifyUpdate(string version,Func<bool,Task> record)
    {
        updateNotice?.Dispose();
        updateNotice=new(version,()=>launcher.ActiveSession is not null||panel.IsVisible,()=>windows.Current is {} main?new WindowInteropHelper(main).Handle:IntPtr.Zero,
            async()=>{await windows.ShowOrActivateAsync();if(windows.Current is {} current)await current.OpenUpdateAboutAndStartAsync();},record);
    }
    private async void TrayMouseClick(object? sender,System.Windows.Forms.MouseEventArgs e){if(e.Button!=System.Windows.Forms.MouseButtons.Left)return;var now=Environment.TickCount64;var previous=Interlocked.Read(ref lastToggleTick);if(!TrayClickBehavior.ShouldProcess(now,previous,System.Windows.Forms.SystemInformation.DoubleClickTime))return;Interlocked.Exchange(ref lastToggleTick,now);await RunOnceAsync(windows.HandleTrayLeftClickAsync);}
    private async Task RunOnceAsync(Func<Task> action){if(!await actionGate.WaitAsync(0))return;try{await action();}catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex);}finally{actionGate.Release();}}
    private void WindowsFirstHiddenToTray(object? sender,EventArgs e){tray.ShowBalloonTip(3500,ProductIdentity.DisplayName+" sigue activo",ProductIdentity.DisplayName+" seguirá funcionando en segundo plano para proteger tus partidas.",System.Windows.Forms.ToolTipIcon.Info);}
    private void TransfersChanged(object? sender,TransferCenterSnapshot value)=>panel.Dispatcher.BeginInvoke(()=>ShowSnapshot(value));
    private void ConsoleActiveChanged(object? sender,EventArgs e){if(panel.Dispatcher.CheckAccess())ShowSnapshot(transfers.Current);else panel.Dispatcher.BeginInvoke(()=>{if(!disposed)ShowSnapshot(transfers.Current);});}
    private void ShowSnapshot(TransferCenterSnapshot value)
    {
        statusMenu.Text="Estado: "+value.GlobalStatus;tray.Text=TrimTray(ProductIdentity.DisplayName+" · "+value.GlobalStatus);if(!value.IsVisible||overlayOwnership.IsConsoleActive||launcher.ActiveSession is not null){panel.Hide();return;}var error=value.Operations.FirstOrDefault(item=>item.IsError)?.Error;gameText.Text=value.JustCompleted?"✓ Todo sincronizado":value.PrimaryGameName;operationText.Text=value.JustCompleted?"Todas las operaciones han sido confirmadas y verificadas.":value.CompactStatus+(value.GlobalPercentage is double percentage?$" · {percentage:0} %":"")+(string.IsNullOrWhiteSpace(error)?"":" · "+error);pendingText.Text=value.PendingGameCount==1?"1 juego pendiente":$"{value.PendingGameCount} juegos pendientes";if(value.JustCompleted)pendingText.Text="Ya puedes cerrar o apagar el equipo";progressBar.Visibility=value.JustCompleted||!value.HasBlockingWork?Visibility.Collapsed:Visibility.Visible;progressBar.IsIndeterminate=value.GlobalPercentage is null;if(value.GlobalPercentage is double valuePercentage)progressBar.Value=valuePercentage;if(!panel.IsVisible){panel.Opacity=0;panel.Show();ConfigureNoActivate();PositionAboveTaskbar();panel.Opacity=1;}else PositionAboveTaskbar();
    }
    private static string TrimTray(string value)=>value.Length<=63?value:value[..63];
    private static System.Drawing.Icon LoadTrayIcon(string executable){var resource=Application.GetResourceStream(new Uri("/SynCore;component/Assets/Branding/SynCore/syncore-app.ico",UriKind.Relative));if(resource is null)return System.Drawing.Icon.ExtractAssociatedIcon(executable)??System.Drawing.SystemIcons.Application;using var stream=resource.Stream;using var icon=new System.Drawing.Icon(stream);return (System.Drawing.Icon)icon.Clone();}
    private void ConfigureNoActivate(){var handle=new WindowInteropHelper(panel).EnsureHandle();var style=GetWindowLongPtr(handle,-20).ToInt64();SetWindowLongPtr(handle,-20,new IntPtr(style|0x08000000L|0x00000080L));}
    private void PositionAboveTaskbar(){var handle=new WindowInteropHelper(panel).EnsureHandle();var owner=windows.Current is{} main?new WindowInteropHelper(main).Handle:IntPtr.Zero;var screen=owner!=IntPtr.Zero?System.Windows.Forms.Screen.FromHandle(owner):System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position);if(!GetWindowRect(handle,out var bounds))return;var position=CalculatePhysicalPosition(screen.WorkingArea,new System.Drawing.Size(bounds.Right-bounds.Left,bounds.Bottom-bounds.Top));SetWindowPos(handle,new IntPtr(-1),position.X,position.Y,0,0,0x0001|0x0010|0x0040);}
    internal static System.Drawing.Point CalculatePhysicalPosition(System.Drawing.Rectangle workingArea,System.Drawing.Size windowSize,int margin=16)=>new(workingArea.Right-windowSize.Width-margin,workingArea.Bottom-windowSize.Height-margin);
    [StructLayout(LayoutKind.Sequential)]private struct Rect{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]private static extern IntPtr GetWindowLongPtr(IntPtr window,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")]private static extern IntPtr SetWindowLongPtr(IntPtr window,int index,IntPtr value);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetWindowRect(IntPtr window,out Rect rect);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool SetWindowPos(IntPtr window,IntPtr insertAfter,int x,int y,int width,int height,uint flags);
    public void Dispose(){if(disposed)return;disposed=true;updateNotice?.Dispose();windows.FirstHiddenToTray-=WindowsFirstHiddenToTray;transfers.Changed-=TransfersChanged;overlayOwnership.ConsoleActiveChanged-=ConsoleActiveChanged;tray.MouseClick-=TrayMouseClick;tray.Visible=false;tray.Dispose();diagnostics.TrayChanged(0);panel.Close();actionGate.Dispose();shutdown.Dispose();}
}

public static class TrayClickBehavior
{
    public static bool ShouldProcess(long now,long previous,int doubleClickTime)=>previous<=0||now-previous>doubleClickTime;
}
