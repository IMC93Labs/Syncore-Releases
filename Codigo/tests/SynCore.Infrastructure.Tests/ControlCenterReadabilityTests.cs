using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SynCore.App;
using SynCore.App.Services;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class ControlCenterReadabilityTests
{
    private static readonly string Output=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../artifacts/control-center-readable-20261017/visual"));
    private static ControlCenterQuickSnapshot Sample(double? gpu=49,double? cpu=null)=>new(true,true,true,true,true,true,true,true,123,DateTimeOffset.UtcNow,"Ficticio","240 Hz",GpuTemperature:gpu,CpuTemperature:cpu);
    [Fact] public void TemperaturePreferencesRemainAvailableWithoutSensorOrGame()=>WpfTestHost.Run(()=>
    {
        var view=new ControlCenterView();var commands=new List<ControlCenterQuickCommand>();view.Configure(c=>{commands.Add(c);return Task.CompletedTask;});view.SetQuickSnapshot(Sample());view.BeginNavigation();view.Navigate(ControlCenterNavigation.Accept);
        var rows=(StackPanel)view.FindName("QuickRows");var content=rows.Children.OfType<StackPanel>().First();
        var gpu=content.Children.OfType<Border>().Single(b=>Equals(b.Tag,"gpu-temperature"));var cpu=content.Children.OfType<Border>().Single(b=>Equals(b.Tag,"cpu-temperature"));
        Assert.Contains(Walk<TextBlock>(gpu),t=>t.Text=="49 °C");Assert.True(Walk<CheckBox>(gpu).Single().IsEnabled);Assert.True(Walk<CheckBox>(cpu).Single().IsEnabled);Assert.Contains(Walk<TextBlock>(cpu),t=>t.Text=="—");Assert.Empty(commands);
        foreach(var invalid in new double?[]{null,double.NaN,double.PositiveInfinity,-1,151}){view.SetQuickSnapshot(Sample(invalid));Assert.True(Walk<CheckBox>(gpu).Single().IsEnabled);Assert.Contains(Walk<TextBlock>(gpu),t=>t.Text=="—");}
        view.SetQuickSnapshot(Sample() with{GameProcessId=null,GpuTemperature=null,OsdEnabled=false});Assert.True(Walk<CheckBox>(gpu).Single().IsEnabled);Assert.Contains(Walk<TextBlock>(gpu),t=>t.Text=="—");Walk<CheckBox>(gpu).Single().IsChecked=true;var sent=Assert.Single(commands);Assert.Equal("gpu-temperature",sent.Key);Assert.Equal("True",sent.Value);
        view.SetQuickSnapshot(Sample(cpu:65));Assert.Contains(Walk<TextBlock>(cpu),t=>t.Text=="65 °C");
    });
    [Fact] public void LargerTextAndSectionSpacingPreserveLayoutAndCircularNavigation()=>WpfTestHost.Run(()=>
    {
        var view=new ControlCenterView();view.SetItems([new("Xbox 1","fixture","Bluetooth","Alta","▰▰▰▰")]);view.SetQuickSnapshot(Sample());
        var host=new Window{Content=view,Width=740,Height=1000,Left=-10000,ShowActivated=false,ShowInTaskbar=false};
        try{host.Show();foreach(var scale in new[]{.75,1d,1.25}){view.LayoutTransform=new ScaleTransform(scale,scale);view.BeginNavigation();view.UpdateLayout();var rows=(StackPanel)view.FindName("QuickRows");var headers=rows.Children.OfType<Border>().ToArray();Assert.Equal(4,headers.Length);Assert.Equal(22,((TextBlock)headers[0].Child).FontSize);Assert.All(headers.Skip(1),h=>Assert.True(h.Margin.Top>=16));view.Navigate(ControlCenterNavigation.Up);Assert.Equal("section-3",view.FocusedQuickKey);view.Navigate(ControlCenterNavigation.Down);Assert.Equal("section-0",view.FocusedQuickKey);view.Navigate(ControlCenterNavigation.Accept);view.UpdateLayout();Assert.Single(rows.Children.OfType<StackPanel>(),s=>s.Visibility==Visibility.Visible);var first=rows.Children.OfType<StackPanel>().First().Children.OfType<Border>().First();Assert.Equal(20,Walk<TextBlock>(first).First(t=>t.Text=="Overlay de rendimiento").FontSize);Assert.Equal(15,Walk<TextBlock>(first).First(t=>t.Text.StartsWith("Preferencias compartidas")).FontSize);Capture(host,$"osd-{scale:0.00}");view.Navigate(ControlCenterNavigation.Accept);view.UpdateLayout();Assert.Equal(4,view.QuickControlCount);Capture(host,$"collapsed-{scale:0.00}");}}finally{host.Close();}
    });
    private static IEnumerable<T> Walk<T>(DependencyObject root)where T:DependencyObject{for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var child=VisualTreeHelper.GetChild(root,i);if(child is T value)yield return value;foreach(var nested in Walk<T>(child))yield return nested;}}
    private static void Capture(Window window,string name){Directory.CreateDirectory(Output);window.UpdateLayout();var image=new RenderTargetBitmap((int)window.ActualWidth,(int)window.ActualHeight,96,96,PixelFormats.Pbgra32);image.Render(window);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var stream=File.Create(Path.Combine(Output,name+".png"));encoder.Save(stream);}
}
