using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using SynCore.App;
using SynCore.Core;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class PcCompactCardsTests
{
    [Theory] [InlineData(760)] [InlineData(1180)] [InlineData(1920)]
    public void CompactListExposesAllGridActionsAtEverySize(int width)=>WpfTestHost.Run(()=>
    {
        var model=new MainViewModel(true);model.CurrentPage="Library";
        for(var i=0;i<20;i++)model.LibraryGames.Add(new(new Game{Name="Juego ficticio "+i,LastPlayedUtc=DateTimeOffset.UtcNow,TrackedPlayTime=TimeSpan.FromHours(125),IsFavorite=i%2==0},new GameInstallation{IsInstalled=true,LaunchPath=@"C:\Fiction\Game.exe"},hasSavePath:true,isDriveConnected:true));
        var window=new MainWindow(model,true){Width=width,Height=760,Left=-10000,ShowActivated=false};window.Show();window.UpdateLayout();((Button)window.FindName("LibraryViewToggleButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var list=(ListBox)window.FindName("LibraryGameList");var minus=(Button)window.FindName("LibrarySizeDownButton");var plus=(Button)window.FindName("LibrarySizeUpButton");for(var i=0;i<10;i++)minus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for(var size=0;size<=9;size++)
        {
            window.UpdateLayout();var row=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(0);var actions=Descendants<StackPanel>(row).Single(p=>p.Name=="PcListActions");var buttons=Descendants<Button>(actions).ToArray();Assert.Equal(3,buttons.Length);
            Assert.Single(buttons,b=>b.ToolTip?.ToString()=="Más acciones");AssertMenuOffersEveryAction(Descendants<Grid>(row).Single(g=>g.Name=="PcListRow"));
            foreach(var button in buttons){var point=button.TranslatePoint(new Point(),row);Assert.True(point.X>=0&&point.X+button.ActualWidth<=row.ActualWidth+1);Assert.True(point.Y>=0&&point.Y+button.ActualHeight<=row.ActualHeight+1);Assert.NotNull(button.ToolTip);}
            Assert.InRange(row.ActualHeight,74,102);if(size==0)Snapshot(window,$"list-{width}");
            if(size<9)plus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        window.Close();
    });
    [Fact] public void ListAndGridKeepTheSameActionHandlers()
    {
        var document=XDocument.Load(Path.Combine(Codigo(),"src/SynCore.App/MainWindow.xaml"));XNamespace ns="http://schemas.microsoft.com/winfx/2006/xaml/presentation",x="http://schemas.microsoft.com/winfx/2006/xaml";
        string[] Actions(string name)=>document.Descendants(ns+"ListBox").Single(e=>(string?)e.Attribute(x+"Name")==name).Descendants(ns+"Button").Select(e=>(string?)e.Attribute("Click")).Where(e=>e is not null).Cast<string>().Order().ToArray();
        Assert.All(Actions("LibraryGridView"),action=>Assert.Contains(action,Actions("LibraryGameList")));
        Assert.Contains("RepairSynchronization_Click",Actions("LibraryGameList"));Assert.Contains("RetryOldSaveImport_Click",Actions("LibraryGameList"));
    }
    [Fact] public void MetadataHasOnlyASmallGapBeforePlayAtAllGridSizes()=>WpfTestHost.Run(()=>
    {
        var model=new MainViewModel(true);model.CurrentPage="Library";model.LibraryGames.Add(new(new Game{Name="Ficción",LastPlayedUtc=DateTimeOffset.UtcNow,TrackedPlayTime=TimeSpan.FromHours(125)},new GameInstallation{IsInstalled=true}));var window=new MainWindow(model,true){ShowActivated=false,Left=-10000};window.Show();var minus=(Button)window.FindName("LibrarySizeDownButton");var plus=(Button)window.FindName("LibrarySizeUpButton");for(var i=0;i<6;i++)minus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for(var size=-3;size<=9;size++)
        {
            window.UpdateLayout();var card=(ListBoxItem)((ListBox)window.FindName("LibraryGridView")).ItemContainerGenerator.ContainerFromIndex(0);var time=Descendants<Viewbox>(card).Single(v=>v.Name=="PcPlayTimeLine");var play=Descendants<Button>(card).Single(b=>b.Name=="PcGridPlay");var gap=play.TranslatePoint(new Point(),card).Y-time.TranslatePoint(new Point(0,time.ActualHeight),card).Y;Assert.InRange(gap,3,12);if(size<9)plus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        var add=(Button)window.FindName("LibraryAddGameButton");var icon=Descendants<TextBlock>(add).Single(t=>t.Name=="PcAddController");var point=icon.TranslatePoint(new Point(icon.ActualWidth/2,icon.ActualHeight/2),add);Assert.InRange(point.X,add.ActualWidth/2-1,add.ActualWidth/2+1);Assert.InRange(point.Y,add.ActualHeight/2-1,add.ActualHeight/2+1);window.Close();
    });
    [Fact] public void OverlayActionsPreservePortraitAndAllHandlersAtEverySize()=>WpfTestHost.Run(()=>
    {
        var output=Path.Combine(Codigo(),"artifacts/pc-cover-actions-20261017/visual");Directory.CreateDirectory(output);var cover=Path.Combine(output,"portrait.png");var drawing=new DrawingVisual();using(var dc=drawing.RenderOpen()){dc.DrawRectangle(Brushes.DarkSlateBlue,new Pen(Brushes.Lime,12),new Rect(6,6,288,438));dc.DrawRectangle(Brushes.Cyan,null,new Rect(12,12,60,60));dc.DrawRectangle(Brushes.Orange,null,new Rect(228,378,60,60));}var bitmap=new RenderTargetBitmap(300,450,96,96,PixelFormats.Pbgra32);bitmap.Render(drawing);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));using(var stream=File.Create(cover))png.Save(stream);
        var model=new MainViewModel(true);model.CurrentPage="Library";model.LibraryGames.Add(new(new Game{Name="Portada completa · Juego ficticio",CoverPath=cover,LastPlayedUtc=DateTimeOffset.UtcNow,TrackedPlayTime=TimeSpan.FromHours(12345),IsFavorite=true},new GameInstallation{IsInstalled=true,LaunchPath=@"C:\Fiction\Game.exe"}));var window=new MainWindow(model,true){Width=1180,Height=760,Left=-10000,ShowActivated=false,ShowInTaskbar=false};
        try{window.Show();var minus=(Button)window.FindName("LibrarySizeDownButton");var plus=(Button)window.FindName("LibrarySizeUpButton");for(var i=0;i<10;i++)minus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));var metrics=new List<object>();
        for(int size=-3;size<=9;size++){window.UpdateLayout();var card=(ListBoxItem)((ListBox)window.FindName("LibraryGridView")).ItemContainerGenerator.ContainerFromIndex(0);var oldWidth=156+9*size;var oldHeight=(oldWidth-20)*1.5+(size<0?207:157);Assert.InRange(card.ActualWidth,oldWidth-1,oldWidth+1);Assert.True(card.ActualHeight<oldHeight-20);Assert.Equal(Math.Max(188,(oldWidth-20)*1.5),window.LibraryGridArtworkHeight,1);Assert.Equal(new Thickness(9,4,9,4),card.Padding);Assert.Equal(3,Descendants<Button>(card).Count());AssertMenuOffersEveryAction(Descendants<Grid>(card).First(g=>g.ContextMenu is not null));var artwork=Descendants<Grid>(card).Single(g=>g.Name=="PcArtwork");var side=Descendants<StackPanel>(card).Single(g=>g.Name=="PcCoverActions");var right=artwork.TranslatePoint(new Point(artwork.ActualWidth,0),card).X;var sideButtons=Descendants<Button>(side).ToArray();Assert.Equal(2,sideButtons.Length);Assert.Equal("PcMoreActions",sideButtons[1].Name);Assert.Equal("PcFavoriteBadge",sideButtons[0].Name);double previousBottom=-1;foreach(var action in sideButtons){var point=action.TranslatePoint(new Point(),card);Assert.InRange(point.X,right-29,right-24);Assert.Equal(24,action.ActualWidth,0);Assert.Equal(24,action.ActualHeight,0);Assert.True(point.Y>=previousBottom);previousBottom=point.Y+action.ActualHeight;Assert.True(previousBottom<=artwork.TranslatePoint(new Point(0,artwork.ActualHeight),card).Y+1);Assert.NotNull(action.ToolTip);}var image=Descendants<Image>(card).Single(i=>i.Name=="PcArtworkFull");Assert.Equal(Stretch.Uniform,image.Stretch);Assert.Null(image.Clip);Assert.Equal(300,((BitmapSource)image.Source).PixelWidth);Assert.Equal(450,((BitmapSource)image.Source).PixelHeight);metrics.Add(new{Size=size,BeforeWidth=oldWidth,BeforeHeight=oldHeight,AfterWidth=card.ActualWidth,AfterHeight=card.ActualHeight});
         if(size is -3 or 3 or 9){var surface=(FrameworkElement)window.Content;var render=new RenderTargetBitmap((int)surface.ActualWidth,(int)surface.ActualHeight,96,96,PixelFormats.Pbgra32);render.Render(surface);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(render));using var file=File.Create(Path.Combine(output,$"portrait-size-{size}.png"));encoder.Save(file);}if(size<9)plus.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
        File.WriteAllText(Path.Combine(output,"dimensions.json"),System.Text.Json.JsonSerializer.Serialize(metrics,new System.Text.Json.JsonSerializerOptions{WriteIndented=true}));}finally{window.Close();}
    });
    // Only favourite and "more" stay on the cover; every other action must remain reachable from the card menu.
    private static void AssertMenuOffersEveryAction(FrameworkElement owner)
    {
        var headers=owner.ContextMenu!.Items.OfType<MenuItem>().Select(item=>item.Header?.ToString()).ToArray();
        foreach(var title in new[]{"Ver detalles e historial","Editar juego","Localizar instalación","Ver copias y protección","Crear acceso directo protegido","Quitar de la biblioteca"})Assert.Single(headers,header=>header==title);
        Assert.IsType<Separator>(owner.ContextMenu.Items[owner.ContextMenu.Items.Count-2]);
    }
    [Fact] public void MoreButtonOpensTheCardMenuAndOnlyPlayIsHighlighted()=>WpfTestHost.Run(()=>
    {
        var model=new MainViewModel(true);model.CurrentPage="Library";
        model.LibraryGames.Add(new(new Game{Name="Instalado ficticio"},new GameInstallation{IsInstalled=true,LaunchPath=@"C:\Fiction\Game.exe"},hasSavePath:true,isDriveConnected:true));
        model.LibraryGames.Add(new(new Game{Name="Sin instalar ficticio"},null));
        var window=new MainWindow(model,true){Width=1180,Height=760,Left=-10000,ShowActivated=false,ShowInTaskbar=false};
        try
        {
            window.Show();window.UpdateLayout();var list=(ListBox)window.FindName("LibraryGridView");
            ListBoxItem Card(int index)=>(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(index);
            Button Play(int index)=>Descendants<Button>(Card(index)).Single(b=>b.Name=="PcGridPlay");
            var neon=((SolidColorBrush)window.FindResource("Pc.Neon")).Color;
            Assert.Equal("Jugar",((LibraryGameItem)Card(0).DataContext).PrimaryActionText);
            Assert.Equal(neon,((SolidColorBrush)Play(0).Background).Color);Assert.NotEqual(neon,((SolidColorBrush)Play(1).Background).Color);
            var more=Descendants<Button>(Card(0)).Single(b=>b.Name=="PcMoreActions");var owner=Descendants<Grid>(Card(0)).First(g=>g.ContextMenu is not null);
            more.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));window.UpdateLayout();
            Assert.True(owner.ContextMenu!.IsOpen);Assert.Same(owner,owner.ContextMenu.PlacementTarget);Assert.Same(Card(0).DataContext,owner.ContextMenu.DataContext);
            owner.ContextMenu.IsOpen=false;
        }
        finally{window.Close();}
    });
    [Fact] public void InstalledGamesComeFirstAndKeepTheChosenOrder()
    {
        static LibraryGameItem Item(string name,bool installed)=>new(new Game{Name=name},installed?new GameInstallation{IsInstalled=true}:null);
        var sorted=MainViewModel.InstalledFirst(new[]{Item("A sin instalar",false),Item("B instalado",true),Item("C sin instalar",false),Item("D instalado",true)});
        Assert.Equal(new[]{"B instalado","D instalado","A sin instalar","C sin instalar"},sorted.Select(item=>item.Game.Name));
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject{for(var n=0;n<VisualTreeHelper.GetChildrenCount(root);n++){var c=VisualTreeHelper.GetChild(root,n);if(c is T found)yield return found;foreach(var item in Descendants<T>(c))yield return item;}}
    private static string Codigo(){var root=new DirectoryInfo(AppContext.BaseDirectory);while(root is not null&&!File.Exists(Path.Combine(root.FullName,"SynCore.sln")))root=root.Parent;return root!.FullName;}
    private static void Snapshot(Window window,string name){var dir=Path.Combine(Codigo(),"artifacts/pc-compact-complete-20261015/visual");Directory.CreateDirectory(dir);var surface=(FrameworkElement)window.Content;var image=new RenderTargetBitmap((int)surface.ActualWidth,(int)surface.ActualHeight,96,96,PixelFormats.Pbgra32);image.Render(surface);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));using var file=File.Create(Path.Combine(dir,name+".png"));png.Save(file);}
}
