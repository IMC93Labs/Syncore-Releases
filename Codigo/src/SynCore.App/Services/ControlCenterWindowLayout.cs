using System.Windows;
using System.Windows.Media;

namespace SynCore.App.Services;

// The game overlay owns its HWND; the embedded console panel keeps its existing layout.
internal static class ControlCenterWindowLayout
{
    internal static void Configure(Window window,ControlCenterView panel,Rect workArea)
    {
        var scale=Math.Min(Math.Clamp(workArea.Width/1920d,.7,2),Math.Max(.1,(workArea.Width-48)/700));
        panel.LayoutTransform=new ScaleTransform(scale,scale);
        window.Width=700*scale;window.MinHeight=0;
        window.MaxHeight=Math.Max(1,workArea.Height-32);
        panel.MaxHeight=window.MaxHeight/scale;
        // A fixed native host gives the transformed panel a finite viewport on its first measure.
        // SizeToContent grows the HWND during section expansion and can leave its content clipped.
        window.SizeToContent=SizeToContent.Manual;window.Height=window.MaxHeight;
    }
    internal static void Center(Window window,Rect workArea)
    {
        if(!window.IsLoaded)return;
        window.Left=workArea.Left+Math.Max(0,(workArea.Width-window.ActualWidth)/2);
        window.Top=workArea.Top+Math.Max(0,(workArea.Height-window.ActualHeight)/2);
    }
    internal static void Prepare(Window window,ControlCenterView panel,Rect workArea)
    {
        Configure(window,panel,workArea);
        window.Measure(new Size(window.Width,window.MaxHeight));
        var height=Math.Min(window.MaxHeight,window.DesiredSize.Height);
        window.Left=workArea.Left+Math.Max(0,(workArea.Width-window.Width)/2);
        window.Top=workArea.Top+Math.Max(0,(workArea.Height-height)/2);
    }
}
