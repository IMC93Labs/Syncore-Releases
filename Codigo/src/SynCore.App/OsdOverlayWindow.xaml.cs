using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using SynCore.App.Services;
using SynCore.Core;

namespace SynCore.App;

internal enum OsdOverlayPlacement { TopLeft,TopRight,BottomLeft,BottomRight }
public partial class OsdOverlayWindow:Window
{
    private const int GwlExStyle=-20,WsExTransparent=0x20,WsExToolWindow=0x80,WsExNoActivate=0x08000000;
    private Rect? placementArea;
    private OsdPosition placementPosition;
    public OsdOverlayWindow(){InitializeComponent();DataContext=new OsdOverlayViewModel();SourceInitialized+=(_,_)=>ApplyPassiveStyles();SizeChanged+=(_,_)=>{if(placementArea is {} area)Place(area,placementPosition);};}
    internal void Present(OsdTelemetrySnapshot snapshot,OsdSettings? settings=null){settings??=new(){Mode=OsdMode.Own};var model=(OsdOverlayViewModel)DataContext;model.Settings=settings;ApplySize(settings);model.Snapshot=snapshot;UpdateLayout();Place(SystemParameters.WorkArea,settings.Position);if(!IsVisible)Show();}
    internal void Refresh(OsdTelemetrySnapshot snapshot)=>((OsdOverlayViewModel)DataContext).Snapshot=snapshot;
    internal void Configure(OsdSettings settings){((OsdOverlayViewModel)DataContext).Settings=settings;ApplySize(settings);UpdateLayout();Place(SystemParameters.WorkArea,settings.Position);}
    private void ApplySize(OsdSettings settings){double scale=Math.Clamp(settings.SizePercent,75,150)/100d;((FrameworkElement)Content).LayoutTransform=new System.Windows.Media.ScaleTransform(scale,scale);MinWidth=128*scale;MinHeight=84*scale;}
    internal void Place(Rect workArea,OsdOverlayPlacement placement)=>Place(workArea,(OsdPosition)placement);
    internal void Place(Rect workArea,OsdPosition placement)
    {
        placementArea=workArea;placementPosition=placement;
        const double inset=20;var width=ActualWidth>0?ActualWidth:MinWidth;var height=ActualHeight>0?ActualHeight:MinHeight;Left=placement is OsdPosition.TopLeft or OsdPosition.BottomLeft?workArea.Left+inset:workArea.Right-width-inset;Top=placement is OsdPosition.TopLeft or OsdPosition.TopRight?workArea.Top+inset:workArea.Bottom-height-inset;
    }
    private void ApplyPassiveStyles(){var handle=new WindowInteropHelper(this).Handle;var styles=GetWindowLongPtr(handle,GwlExStyle).ToInt64();SetWindowLongPtr(handle,GwlExStyle,new IntPtr(styles|WsExTransparent|WsExToolWindow|WsExNoActivate));}
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]private static extern IntPtr GetWindowLongPtr(IntPtr window,int index);
    [DllImport("user32.dll",EntryPoint="SetWindowLongPtrW")]private static extern IntPtr SetWindowLongPtr(IntPtr window,int index,IntPtr value);
}

internal sealed class OsdOverlayViewModel:INotifyPropertyChanged
{
    internal static bool VerifiedDlss(Dlss5Status status)=>status is {Phase:Dlss5Phase.Active,Active:true};
    private OsdTelemetrySnapshot? snapshot;private OsdSettings settings=new();public event PropertyChangedEventHandler? PropertyChanged;
    public OsdTelemetrySnapshot? Snapshot{get=>snapshot;set{snapshot=value;NotifyAll();}}
    public OsdSettings Settings{get=>settings;set{settings=value;NotifyAll();}}
    public bool ShowFps=>Settings.ShowFps;public bool ShowFrameTime=>Settings.ShowFrameTime;public bool ShowCpu=>Settings.ShowCpu;public bool ShowGpu=>Settings.ShowGpu;public bool ShowRam=>Settings.ShowRam;public bool ShowVram=>Settings.ShowVram;
    public bool ShowGpuTemperature=>Settings.ShowGpuTemperature;public bool ShowCpuTemperature=>Settings.ShowCpuTemperature;public string GpuTemperature=>Temperature(Snapshot?.GpuTemperatureCelsius);public string CpuTemperature=>Temperature(Snapshot?.CpuTemperatureCelsius);
    private Dlss5Status Neural{get{var session=(Application.Current as App)?.CurrentGameSession;return session is not null&&session.Id==Snapshot?.SessionId?Dlss5Service.Shared.Capture(session.TrackedProcessId,session.TrackedProcessStartUtc):new(Dlss5Phase.Unavailable,"No disponible");}}
#if SYNCORE_NR_DIAGNOSTIC
    private static readonly string? DiagnosticPath=DiagnosticArgument();
    private DiagnosticOsdState? diagnostic;private DateTimeOffset diagnosticReadAt;
    private static string? DiagnosticArgument(){var args=Environment.GetCommandLineArgs();var index=Array.IndexOf(args,"--native-visual-state");return index>=0&&index+1<args.Length?args[index+1]:null;}
    private DiagnosticOsdState? Diagnostic{get{var now=DateTimeOffset.UtcNow;if(now-diagnosticReadAt>TimeSpan.FromMilliseconds(250)){diagnosticReadAt=now;diagnostic=DiagnosticPath is not null?DiagnosticOsdState.Read(DiagnosticPath,(Application.Current as App)?.CurrentGameSession?.TrackedProcessId,now):null;}return diagnostic;}}
    public bool ShowDlss=>VerifiedDlss(Neural);
    public string Dlss=>DiagnosticPath is not null?Diagnostic?.State??"ERROR":Neural.Active?"ON":"OFF";
    public string? DiagnosticConfiguration=>Diagnostic?.Configuration;
#else
    public bool ShowDlss=>VerifiedDlss(Neural);
    public string Dlss=>Neural.Phase switch{Dlss5Phase.Active=>"ON",Dlss5Phase.Available=>"OFF",Dlss5Phase.Analyzing or Dlss5Phase.Preparing or Dlss5Phase.Activating or Dlss5Phase.Deactivating=>"Pendiente",Dlss5Phase.Error=>"Error",_=>"N/D"};
    public string? DiagnosticConfiguration=>null;
#endif
    public bool ShowDiagnosticConfiguration=>DiagnosticConfiguration is not null;
    public string DlssDetail{get{var session=(Application.Current as App)?.CurrentGameSession;return Dlss5Service.Shared.Describe(session?.TrackedProcessId,session?.TrackedProcessStartUtc);}}
    private static string Temperature(double? value)=>value is {} v&&double.IsFinite(v)&&v is >=0 and <=150?$"{v:0} °C":"No disponible";
    public string Fps=>Snapshot?.FramesPerSecond is double value&&double.IsFinite(value)?$"{value:0}":DiagnosticFps;
    public string FrameTime=>Snapshot?.FrameTimeMilliseconds is double value&&double.IsFinite(value)?value.ToString("0.0",CultureInfo.InvariantCulture)+" ms":DiagnosticFrameTime;
#if SYNCORE_NR_DIAGNOSTIC
    private string DiagnosticFps=>Diagnostic?.Fps is {} value?$"{value:0} (30 s)":"—";
    private string DiagnosticFrameTime=>Diagnostic?.FrameMs is {} value?$"{value:0.0} ms (30 s)":"—";
#else
    private string DiagnosticFps=>"—";private string DiagnosticFrameTime=>"—";
#endif
    public string Cpu=>Percent(Snapshot?.CpuUsagePercent);public string Gpu=>Percent(Snapshot?.GpuUsagePercent);public string Ram=>Bytes(Snapshot?.RamUsageBytes);public string Vram=>Bytes(Snapshot?.GpuVramUsageBytes);public string GpuCpu=>$"{CompactPercent(Snapshot?.GpuUsagePercent)}  ·  {CompactPercent(Snapshot?.CpuUsagePercent)}";public string Memory=>$"{Ram}  ·  {Vram}";
    private static string Percent(double? value)=>value is double available&&double.IsFinite(available)?$"{available:0} %":"—";
    private static string CompactPercent(double? value)=>value is double available&&double.IsFinite(available)?$"{available:0}%":"—";
    private static string Bytes(ulong? value)=>value is ulong available?(available/(1024d*1024*1024)).ToString("0.0",CultureInfo.InvariantCulture)+" GB":"—";
    private void NotifyAll(){foreach(var name in new[]{nameof(Fps),nameof(FrameTime),nameof(Cpu),nameof(Gpu),nameof(Ram),nameof(Vram),nameof(GpuCpu),nameof(Memory),nameof(ShowFps),nameof(ShowFrameTime),nameof(ShowCpu),nameof(ShowGpu),nameof(ShowRam),nameof(ShowVram),nameof(ShowGpuTemperature),nameof(ShowCpuTemperature),nameof(GpuTemperature),nameof(CpuTemperature),nameof(ShowDlss),nameof(Dlss),nameof(DiagnosticConfiguration),nameof(ShowDiagnosticConfiguration)})OnChanged(name);}
    private void OnChanged([CallerMemberName]string? name=null)=>PropertyChanged?.Invoke(this,new(name));
}

internal interface IConfigurableOsdOverlay { void Configure(OsdSettings settings); }
internal sealed class OsdOverlayWindowHost(ConsoleOverlayOwnershipCoordinator ownership):IOsdOverlay,IConfigurableOsdOverlay
{
    private OsdOverlayWindow? window;private OsdSettings settings=new();private long generation;private volatile bool disposed,visible;private Dispatcher Dispatcher=>Application.Current?.Dispatcher??Dispatcher.CurrentDispatcher;
    public bool IsVisible=>visible;
    public void Configure(OsdSettings value){settings=value;Invoke(()=>window?.Configure(value));}
    public void Show(OsdTelemetrySnapshot snapshot){var expected=Interlocked.Read(ref generation);Invoke(()=>{if(disposed||expected!=Interlocked.Read(ref generation))return;window??=new();window.Present(snapshot,settings);if(disposed||expected!=Interlocked.Read(ref generation)){window.Hide();visible=false;}else visible=true;});}
    public void Update(OsdTelemetrySnapshot snapshot){var expected=Interlocked.Read(ref generation);Invoke(()=>{if(!disposed&&expected==Interlocked.Read(ref generation))window?.Refresh(snapshot);});}
    public void Hide(){Interlocked.Increment(ref generation);visible=false;Invoke(()=>{window?.Hide();visible=false;});}
    public void Dispose(){disposed=true;visible=false;Interlocked.Increment(ref generation);Invoke(()=>{window?.Close();window=null;ownership.Close("syncore-osd");});}
    private void Invoke(Action action){if(Dispatcher.CheckAccess())action();else Dispatcher.BeginInvoke(action,DispatcherPriority.Background);}
}
