using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using SynCore.Core;

namespace SynCore.App;

public sealed record SavedWindowPlacement(double Left,double Top,double Width,double Height,bool Maximized,string? Monitor,double DpiScale);

public sealed class WindowPlacementService(ISettingsRepository settings)
{
    private const string Key="window.main.placement";

    public async Task RestoreAsync(Window window,CancellationToken ct=default)
    {
        var workAreas=GetWorkAreas();var fallback=CreateDefault(workAreas[0],window.MinWidth,window.MinHeight);SavedWindowPlacement? saved=null;var json=await settings.GetAsync(Key,ct);
        if(!string.IsNullOrWhiteSpace(json))try{saved=JsonSerializer.Deserialize<SavedWindowPlacement>(json);}catch(JsonException){}
        var placement=saved is not null&&IsValid(saved,window.MinWidth,window.MinHeight)?Normalize(saved,OrderForSavedMonitor(workAreas,saved.Monitor),window.MinWidth,window.MinHeight):fallback;
        window.WindowStartupLocation=WindowStartupLocation.Manual;window.WindowState=WindowState.Normal;window.Left=placement.Left;window.Top=placement.Top;window.Width=placement.Width;window.Height=placement.Height;window.WindowState=placement.Maximized?WindowState.Maximized:WindowState.Normal;
    }

    public async Task SaveAsync(Window window,WindowState? restoreState=null,CancellationToken ct=default)
    {
        if(!window.IsLoaded)return;var bounds=SelectNormalBounds(window.WindowState,new Rect(window.Left,window.Top,window.Width,window.Height),window.RestoreBounds);if(!IsValid(bounds,window.MinWidth,window.MinHeight))return;
        var handle=new WindowInteropHelper(window).Handle;var monitor=handle==IntPtr.Zero?null:System.Windows.Forms.Screen.FromHandle(handle).DeviceName;var dpi=VisualTreeHelper.GetDpi(window).DpiScaleX;var raw=new SavedWindowPlacement(bounds.Left,bounds.Top,bounds.Width,bounds.Height,(restoreState??window.WindowState)==WindowState.Maximized,monitor,dpi);var value=Normalize(raw,OrderForSavedMonitor(GetWorkAreas(),monitor),window.MinWidth,window.MinHeight);await settings.SetAsync(Key,JsonSerializer.Serialize(value),ct);
    }

    public static SavedWindowPlacement EnsureVisible(SavedWindowPlacement value)=>Normalize(value,GetWorkAreas(),760,460);
    internal static Rect SelectNormalBounds(WindowState state,Rect normalBounds,Rect restoreBounds)=>state==WindowState.Normal?normalBounds:restoreBounds;
    internal static SavedWindowPlacement CreateDefault(Rect area,double minimumWidth,double minimumHeight)
    {
        var width=Math.Min(area.Width,Math.Max(Math.Min(minimumWidth,area.Width),area.Width*.82));var height=Math.Min(area.Height,Math.Max(Math.Min(minimumHeight,area.Height),area.Height*.82));return new(area.Left+(area.Width-width)/2,area.Top+(area.Height-height)/2,width,height,false,null,1);
    }
    internal static SavedWindowPlacement Normalize(SavedWindowPlacement value,IReadOnlyList<Rect> workAreas,double minimumWidth,double minimumHeight)
    {
        var areas=workAreas.Where(area=>area.Width>0&&area.Height>0).ToArray();if(areas.Length==0)areas=[SystemParameters.WorkArea];if(!IsValid(value,minimumWidth,minimumHeight))return CreateDefault(areas[0],minimumWidth,minimumHeight);
        var candidate=new Rect(value.Left,value.Top,value.Width,value.Height);var area=areas.OrderByDescending(item=>IntersectionArea(item,candidate)).First();if(IntersectionArea(area,candidate)<=0)area=areas[0];var width=Math.Min(candidate.Width,area.Width);var height=Math.Min(candidate.Height,area.Height);var left=Math.Clamp(candidate.Left,area.Left,area.Right-width);var top=Math.Clamp(candidate.Top,area.Top,area.Bottom-height);return value with{Left=left,Top=top,Width=width,Height=height};
    }
    internal static bool IsValid(SavedWindowPlacement value,double minimumWidth,double minimumHeight)=>IsFinite(value.Left)&&IsFinite(value.Top)&&IsFinite(value.Width)&&IsFinite(value.Height)&&value.Width>=minimumWidth&&value.Height>=minimumHeight;
    private static bool IsValid(Rect value,double minimumWidth,double minimumHeight)=>!value.IsEmpty&&IsFinite(value.Left)&&IsFinite(value.Top)&&IsFinite(value.Width)&&IsFinite(value.Height)&&value.Width>=minimumWidth&&value.Height>=minimumHeight;
    private static bool IsFinite(double value)=>!double.IsNaN(value)&&!double.IsInfinity(value);
    private static double IntersectionArea(Rect first,Rect second){var value=Rect.Intersect(first,second);return value.IsEmpty?0:value.Width*value.Height;}
    private static IReadOnlyList<Rect> OrderForSavedMonitor(IReadOnlyList<Rect> workAreas,string? monitor)=>workAreas;
    private static IReadOnlyList<Rect> GetWorkAreas()
    {
        var primary=System.Windows.Forms.Screen.PrimaryScreen;var scaleX=primary is null||primary.Bounds.Width==0?1:SystemParameters.PrimaryScreenWidth/primary.Bounds.Width;var scaleY=primary is null||primary.Bounds.Height==0?1:SystemParameters.PrimaryScreenHeight/primary.Bounds.Height;var pointer=System.Windows.Forms.Cursor.Position;var active=System.Windows.Forms.Screen.FromPoint(pointer);
        var values=System.Windows.Forms.Screen.AllScreens.OrderByDescending(screen=>screen.DeviceName==active.DeviceName).Select(screen=>new Rect(screen.WorkingArea.Left*scaleX,screen.WorkingArea.Top*scaleY,screen.WorkingArea.Width*scaleX,screen.WorkingArea.Height*scaleY)).ToArray();return values.Length>0?values:[SystemParameters.WorkArea];
    }
}
