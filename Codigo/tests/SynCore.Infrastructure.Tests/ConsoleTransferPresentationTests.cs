using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleTransferPresentationTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void TransferTitleHelpAndMenuIconFitWithoutTakingFocus(int scale)=>WpfTestHost.Run(()=>
    {
        var root=FindRoot();XNamespace ns="http://schemas.microsoft.com/winfx/2006/xaml/presentation",x="http://schemas.microsoft.com/winfx/2006/xaml";
        var document=XDocument.Load(Path.Combine(root,"src/SynCore.App/ConsoleShellWindow.xaml"));
        var node=new XElement(document.Descendants(ns+"Border").Single(n=>(string?)n.Attribute(x+"Name")=="TransferCenterSurface"));
        node.SetAttributeValue(XNamespace.Xmlns+"x",x.NamespaceName);node.SetAttributeValue("Visibility","Visible");node.Element(ns+"StackPanel")!.Attribute("DataContext")!.Remove();
        var panel=(Border)XamlReader.Parse(node.ToString());panel.DataContext=new {TransferCenterGame="Juego ficticio",TransferCenterStatus="Subiendo copia verificada · 50 %",TransferCenterPending="1 juego pendiente",TransferProgress=50d,IsTransferProgressIndeterminate=false,IsTransferProgressVisible=true};
        var canvas=new Grid{Width=1920,Height=1080,Background=new SolidColorBrush(Color.FromRgb(12,19,24))};canvas.Children.Add(panel);
        canvas.Measure(new Size(1920,1080));canvas.Arrange(new Rect(0,0,1920,1080));canvas.UpdateLayout();
        var title=(TextBlock)panel.FindName("TransferCenterTitle");var help=(TextBlock)panel.FindName("TransferCenterHelp");var icon=(Viewbox)panel.FindName("TransferCenterMenuIcon");
        Assert.Equal("SYNCORE · Transferencias",title.Text);Assert.Equal(TextTrimming.None,title.TextTrimming);
        var text=new FormattedText(title.Text,System.Globalization.CultureInfo.CurrentCulture,FlowDirection.LeftToRight,new Typeface(title.FontFamily,title.FontStyle,title.FontWeight,title.FontStretch),title.FontSize,Brushes.White,1);
        Assert.True(text.WidthIncludingTrailingWhitespace<=title.ActualWidth);Assert.True(icon.ActualWidth>0);Assert.True(icon.ActualHeight>0);
        Assert.Contains("para ocultar",string.Concat(help.Inlines.OfType<Run>().Select(r=>r.Text)));Assert.Contains("durante esta sesión",string.Concat(help.Inlines.OfType<Run>().Select(r=>r.Text)));
        Assert.Empty(node.Descendants(ns+"Button"));Assert.False(panel.Focusable);
        Assert.True(help.TranslatePoint(new Point(0,help.ActualHeight),panel).Y<=panel.ActualHeight);
        var drawing=new DrawingVisual();using(var dc=drawing.RenderOpen()){dc.PushTransform(new ScaleTransform(scale,scale));dc.DrawRectangle(new VisualBrush(canvas),null,new Rect(0,0,1920,1080));}
        var bitmap=new RenderTargetBitmap(1920*scale,1080*scale,96,96,PixelFormats.Pbgra32);bitmap.Render(drawing);
        var output=Path.Combine(root,"artifacts/console-transfer-polish-20261012");Directory.CreateDirectory(output);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(Path.Combine(output,$"transfer-{1920*scale}.png"));encoder.Save(file);
    });
    private static string FindRoot(){var path=new DirectoryInfo(AppContext.BaseDirectory);while(path is not null&&!File.Exists(Path.Combine(path.FullName,"SynCore.sln")))path=path.Parent;return path!.FullName;}
}
