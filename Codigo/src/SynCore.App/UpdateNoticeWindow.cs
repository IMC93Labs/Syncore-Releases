using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace SynCore.App;

internal sealed class UpdateNoticeWindow:Window,IDisposable
{
    private readonly Func<bool> gameActive;
    private readonly Func<IntPtr> ownerHandle;
    private readonly Func<Task> openAbout;
    private readonly Func<bool,Task> record;
    private readonly Func<int> shellState;
    private readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(2)};
    private bool shown,finished;
    internal static bool MayShow(int state,bool game)=>state==5&&!game;
    internal UpdateNoticeWindow(string version,Func<bool> gameActive,Func<IntPtr> ownerHandle,Func<Task> openAbout,Func<bool,Task> record,Func<int>? shellState=null)
    {
        this.gameActive=gameActive;this.ownerHandle=ownerHandle;this.openAbout=openAbout;this.record=record;this.shellState=shellState??ReadShellState;
        Title="SYNCORE · Actualización disponible";Width=405;Height=174;
        WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;ShowInTaskbar=false;ShowActivated=false;Topmost=true;AllowsTransparency=true;Background=Brushes.Transparent;
        var accent=new SolidColorBrush(Color.FromRgb(183,245,42));
        var text=new SolidColorBrush(Color.FromRgb(243,245,242));
        var secondary=new SolidColorBrush(Color.FromRgb(174,182,177));
        var actions=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,14,0,0)};
        // Keep text contrast independent of the application's implicit accent-button template.
        var actionStyle=(Style)System.Windows.Markup.XamlReader.Parse("""
            <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" TargetType="Button">
              <Setter Property="Template"><Setter.Value><ControlTemplate TargetType="Button">
                <Border x:Name="Chrome" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="5">
                  <ContentPresenter Margin="{TemplateBinding Padding}" HorizontalAlignment="Center" VerticalAlignment="Center" TextElement.Foreground="{TemplateBinding Foreground}"/>
                </Border>
                <ControlTemplate.Triggers>
                  <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Chrome" Property="Background" Value="#20271F"/></Trigger>
                  <Trigger Property="IsPressed" Value="True"><Setter TargetName="Chrome" Property="Background" Value="#283122"/></Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate></Setter.Value></Setter>
            </Style>
            """);
        var open=new Button{Content="Ver actualización",Style=actionStyle,Padding=new Thickness(12,5,12,5),Background=new SolidColorBrush(Color.FromRgb(19,22,23)),Foreground=text,BorderBrush=accent,BorderThickness=new Thickness(1),Focusable=false,Cursor=System.Windows.Input.Cursors.Hand};
        var later=new Button{Content="Más tarde",Padding=new Thickness(12,5,12,5),Margin=new Thickness(10,0,0,0),Background=Brushes.Transparent,Foreground=text,BorderBrush=secondary,Focusable=false,Cursor=System.Windows.Input.Cursors.Hand};
        open.Click+=async(_,_)=>{Finish();try{await openAbout();}catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex);}};
        later.Click+=async(_,_)=>{Finish();await RecordAsync(true);};actions.Children.Add(open);actions.Children.Add(later);
        Content=new Border{Padding=new Thickness(16,13,16,14),CornerRadius=new CornerRadius(14),BorderThickness=new Thickness(1),BorderBrush=new SolidColorBrush(Color.FromArgb(120,86,96,91)),Background=new SolidColorBrush(Color.FromArgb(238,24,31,32)),Child=new StackPanel{Children={
            new TextBlock{Text="SYNCORE · Actualización disponible",Foreground=accent,FontSize=12,FontWeight=FontWeights.Bold},
            new TextBlock{Text="Nueva versión · v"+version.TrimStart('v','V'),Foreground=text,FontSize=14,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,8,0,0)},
            new TextBlock{Text="Consulta las novedades en Acerca de.",Foreground=secondary,FontSize=12,Margin=new Thickness(0,5,0,0)},actions}}};
        SourceInitialized+=(_,_)=>{var h=new WindowInteropHelper(this).Handle;SetWindowLongPtr(h,-20,new IntPtr(GetWindowLongPtr(h,-20).ToInt64()|0x08000000L|0x00000080L));};
        timer.Tick+=Tick;timer.Start();Tick(null,EventArgs.Empty);
    }
    private void Tick(object? sender,EventArgs e)
    {
        if(finished)return;
        if(!MayShow(shellState(),gameActive())){if(shown){Hide();shown=false;}return;}
        if(shown)return;
        Opacity=0;Show();Position();Opacity=1;shown=true;_=RecordAsync(false);
    }
    private async Task RecordAsync(bool later){try{await record(later);}catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex);}}
    private void Position()
    {
        var h=new WindowInteropHelper(this).Handle;var owner=ownerHandle();
        var screen=owner==IntPtr.Zero?System.Windows.Forms.Screen.PrimaryScreen!:System.Windows.Forms.Screen.FromHandle(owner);
        if(!GetWindowRect(h,out var r))return;
        var p=AgentUiHost.CalculatePhysicalPosition(screen.WorkingArea,new System.Drawing.Size(r.Right-r.Left,r.Bottom-r.Top));
        SetWindowPos(h,new IntPtr(-1),p.X,p.Y,0,0,0x0001|0x0010);
    }
    private static int ReadShellState()=>SHQueryUserNotificationState(out var state)==0?state:0;
    private void Finish(){if(finished)return;finished=true;timer.Stop();Hide();}
    public void Dispose(){Finish();timer.Tick-=Tick;Close();}
    [StructLayout(LayoutKind.Sequential)]private struct Rect{public int Left,Top,Right,Bottom;}
    [DllImport("shell32.dll")]private static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]private static extern IntPtr GetWindowLongPtr(IntPtr window,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")]private static extern IntPtr SetWindowLongPtr(IntPtr window,int index,IntPtr value);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetWindowRect(IntPtr window,out Rect rect);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool SetWindowPos(IntPtr window,IntPtr after,int x,int y,int width,int height,uint flags);
}
