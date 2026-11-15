using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;
using SynCore.App;
using SynCore.App.Services;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class ConsolePhaseOneTests
{
 [Fact] public void CompactPanelOpensCollapsedAndAllSectionsCanBeNavigated()=>WpfTestHost.Run(()=>
 {
  var v=new ControlCenterView();v.SetItems([new("Xbox 1","physical-a","Bluetooth","Media","▰▰▱▱"),new("Sony 2","physical-b","USB","No disponible","")]);v.SetOpeningController("physical-b");
  var host=new Window{Content=v,Width=760,Height=1000,ShowInTaskbar=false,ShowActivated=false,Left=-10000};
  try{host.Show();v.BeginNavigation();v.UpdateLayout();Assert.Equal(700,v.ActualWidth);Assert.Equal(4,v.QuickControlCount);Assert.Equal("section-0",v.FocusedQuickKey);Assert.Equal("physical-b",v.OpeningControllerIdentity);
   for(int section=0;section<4;section++){v.BeginNavigation();for(int i=0;i<section;i++)v.Navigate(ControlCenterNavigation.Down);Assert.Equal($"section-{section}",v.FocusedQuickKey);v.Navigate(ControlCenterNavigation.Accept);Assert.True(v.QuickControlCount>4);v.UpdateLayout();foreach(var control in Walk<Control>(v).Where(x=>x.IsVisible)){Assert.True(control.ActualWidth<=v.ActualWidth,$"{control.GetType().Name}: {control.ActualWidth}");}Capture(host,$"section-{section}");v.BeginNavigation();Assert.Equal(4,v.QuickControlCount);}
   Assert.DoesNotContain(Walk<TextBlock>(v),x=>x.Text=="Accesos rápidos · SYNCORE");Assert.DoesNotContain(Walk<TextBlock>(v),x=>x.Text=="Media");
   var dir=Path.GetFullPath("artifacts/console-phase1-20261017/visual");Directory.CreateDirectory(dir);var image=new RenderTargetBitmap(760,1000,96,96,PixelFormats.Pbgra32);image.Render(host);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var file=File.Create(Path.Combine(dir,"control-center.png"));encoder.Save(file);
  }finally{host.Close();}
 });
 [Fact] public void CompactHeaderAndUnavailableOptionsStayInsideTheirControls()=>WpfTestHost.Run(()=>
 {
  var v=new ControlCenterView();v.SetItems([new("Xbox 1","a","Bluetooth","Alta","▰▰▰▰"),new("Xbox 2","b","USB","Alta","▰▰▰▰")]);
  v.SetQuickSnapshot(new(false,true,true,true,true,true,true,true,null,null,"","60 Hz"));
  var host=new Window{Content=v,Width=760,Height=900,Left=-10000,ShowActivated=false,ShowInTaskbar=false};
  try{host.Show();v.UpdateLayout();var cards=Walk<Border>((ItemsControl)v.FindName("ControllerRows")).Where(b=>b.Tag is string).ToArray();Assert.Equal(2,cards.Length);Assert.All(cards,b=>Assert.InRange(b.ActualHeight,25,42));Assert.Equal(cards[0].TranslatePoint(new Point(),v).Y,cards[1].TranslatePoint(new Point(),v).Y);
   v.BeginNavigation();v.Navigate(ControlCenterNavigation.Down);v.Navigate(ControlCenterNavigation.Down);v.Navigate(ControlCenterNavigation.Accept);v.UpdateLayout();
   var row=Walk<Border>(v).Single(b=>Equals(b.Tag,"system-profile"));var choice=Walk<ComboBox>(row).Single();var box=Assert.IsType<Grid>(choice.Parent);Assert.Equal(210,box.ActualWidth);Assert.Contains(Walk<TextBlock>(box),t=>t.IsVisible&&t.Text=="Sin lectura disponible");var left=Assert.IsType<StackPanel>(Assert.IsType<Grid>(row.Child).Children[0]);Assert.Equal(2,left.Children.Count);Assert.All(left.Children.OfType<TextBlock>(),t=>Assert.Equal(TextWrapping.NoWrap,t.TextWrapping));Capture(host,"compact-unavailable");
  }finally{host.Close();}
 });
 private static void Capture(Window host,string name){var dir=Path.GetFullPath("artifacts/console-options-20261017/visual");Directory.CreateDirectory(dir);var image=new RenderTargetBitmap(760,1000,96,96,PixelFormats.Pbgra32);image.Render(host);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var file=File.Create(Path.Combine(dir,name+".png"));encoder.Save(file);}
 private static IEnumerable<T> Walk<T>(DependencyObject p)where T:DependencyObject{for(int i=0;i<VisualTreeHelper.GetChildrenCount(p);i++){var c=VisualTreeHelper.GetChild(p,i);if(c is T t)yield return t;foreach(var n in Walk<T>(c))yield return n;}}
}
