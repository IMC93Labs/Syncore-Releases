using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class OsdCompactMetricsTests
{
    [Theory][InlineData(75,true)][InlineData(100,true)][InlineData(125,true)][InlineData(150,true)][InlineData(100,false)]
    public void MetricValuesStayAlignedNearLabelsAndFitAtEveryOverlaySize(int size,bool longValues)=>WpfTestHost.Run(() =>
    {
        var window=new OsdOverlayWindow();
        try
        {
            window.Configure(new OsdSettings{Mode=OsdMode.Own,SizePercent=size});
            Assert.Equal(128*size/100d,window.MinWidth);Assert.True(double.IsNaN(window.Width));
            var content=(FrameworkElement)window.Content;window.Content=null;
            content.DataContext=new
            {
                ShowFps=true,ShowFrameTime=true,ShowGpu=true,ShowVram=true,ShowCpu=true,ShowRam=true,
                ShowGpuTemperature=true,ShowCpuTemperature=true,ShowDlss=true,ShowDiagnosticConfiguration=false,
                Fps="240",FrameTime=longValues?"999.9 ms":"5.7 ms",Gpu="100 %",Vram="24.0 GB",Cpu="100 %",Ram="128.0 GB",
                GpuTemperature=longValues?"No disponible":"65 °C",CpuTemperature="100 °C",Dlss="ON",DlssDetail="",DiagnosticConfiguration=""
            };
            // Render detached content: no visible test window, focus change,
            // production startup, sensor provider or user profile is involved.
            var stage=new Grid{MinWidth=window.MinWidth};stage.Children.Add(content);
            stage.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            stage.Arrange(new Rect(new Point(),stage.DesiredSize));stage.UpdateLayout();
            if(!longValues)Assert.InRange(stage.ActualWidth,128*size/100d,128*size/100d+0.75);
            Assert.DoesNotContain(Descendants<TextBlock>(content),t=>t.Text=="PERFORMANCE");
            var rows=Descendants<Grid>(content).Where(g=>g.Visibility==Visibility.Visible&&g.Children.OfType<TextBlock>().FirstOrDefault()?.Text!="SYNCORE").ToArray();
            Assert.Equal(9,rows.Length);
            double? firstValueX=null;
            foreach(var row in rows)
            {
                var texts=row.Children.OfType<TextBlock>().ToArray();Assert.Equal(2,texts.Length);
                var label=texts[0];var value=texts[1];var valueX=value.TranslatePoint(new Point(),row).X;
                firstValueX??=valueX;Assert.Equal(firstValueX.Value,valueX,2);
                Assert.InRange(valueX-label.DesiredSize.Width,8,60);
                Assert.True(value.DesiredSize.Width<=value.ActualWidth+0.5,$"Clipped {label.Text}: {value.Text}");
                Assert.True(valueX+value.ActualWidth<=row.ActualWidth+0.5);
                Assert.Equal(TextAlignment.Left,value.TextAlignment);
            }
            foreach(var dpi in new[]{96d,120d,144d})
            {
                var image=new RenderTargetBitmap((int)Math.Ceiling(stage.ActualWidth*dpi/96),(int)Math.Ceiling(stage.ActualHeight*dpi/96),dpi,dpi,PixelFormats.Pbgra32);
                image.Render(stage);
                Assert.True(image.PixelWidth>0&&image.PixelHeight>0);
                if(dpi==96)
                {
                    var folder=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../artifacts/controller-battery-warning-20261102/layout"));Directory.CreateDirectory(folder);
                    var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
                    using var output=File.Create(Path.Combine(folder,$"osd-{size}-{(longValues?"long":"compact")}.png"));encoder.Save(output);
                }
            }
        }
        finally{window.Close();}
    });

    private static IEnumerable<T> Descendants<T>(DependencyObject parent)where T:DependencyObject
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {
            var child=VisualTreeHelper.GetChild(parent,i);if(child is T value)yield return value;
            foreach(var nested in Descendants<T>(child))yield return nested;
        }
    }
}
