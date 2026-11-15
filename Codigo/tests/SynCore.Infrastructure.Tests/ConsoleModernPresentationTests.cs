using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Net.NetworkInformation;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleModernPresentationTests
{
    [Fact] public void HeaderKeepsOneRealBatteryIndicatorAndLargerClock()
    {
        var app=Path.Combine(FindCodigo(),"src","SynCore.App");
        var header=File.ReadAllText(Path.Combine(app,"ConsoleTopBar.xaml"));
        var shell=File.ReadAllText(Path.Combine(app,"ConsoleShellView.xaml"));
        Assert.Contains("x:Name=\"BatteryIndicator\"",header);
        Assert.Contains("x:Name=\"NetworkIndicator\"",header);
        Assert.DoesNotContain("<Border Background=\"{DynamicResource ConsoleVisualSurfaceStrongBrush}\" CornerRadius=\"12\" Padding=\"12,0\"",header);
        Assert.DoesNotContain("x:Name=\"BatteryIndicator\"",shell);
        Assert.Contains("ScaleX=\"1.3\" ScaleY=\"1.3\"",header);
        Assert.DoesNotContain("Text=\"INICIO\"",header);
        Assert.DoesNotContain("Text=\"BUSCAR\"",header);
        Assert.DoesNotContain("Text=\"ACTIVIDAD\"",header);
        Assert.DoesNotContain("Text=\"AJUSTES\"",header);
    }
    [Fact] public void NetworkStatusUsesActivePcAdapters()
    {
        Assert.Equal("Sin conexión",ConsoleNetworkStatus.Classify([]));
        Assert.Equal("Wi-Fi",ConsoleNetworkStatus.Classify([new(NetworkInterfaceType.Wireless80211,true),new(NetworkInterfaceType.Ethernet,false)]));
        Assert.Equal("Ethernet",ConsoleNetworkStatus.Classify([new(NetworkInterfaceType.Wireless80211,true),new(NetworkInterfaceType.Ethernet,true)]));
    }
    [Fact] public void SkipCompletesStartupWithoutCancellingAndCannotSkipExit()=>WpfTestHost.Run(()=>
    {
        var paths=new AppPaths(true,explicitDataRoot:Path.Combine(FindCodigo(),"artifacts","console-modern-validation","isolated-profile"));
        var intro=new ConsoleStartupIntroWindow(paths,new ConsolePreferences(),new ConsoleMonitorBounds(0,0,1920,1080));intro.Skip();
        Assert.True(intro.WaitUntilPresentedAsync().IsCompleted);Assert.False(intro.WasCancelled);intro.Close();
        var exit=ConsoleStartupIntroWindow.CreateExit(paths,new ConsoleMonitorBounds(0,0,1920,1080));exit.Skip();Assert.False(exit.WaitUntilPresentedAsync().IsCompleted);exit.Close();
    });
    [Fact] public void SettingsFollowTheirVisibleColumnsAndAlwaysHaveAReturnPath()
    {
        var navigation=new ConsoleFullNavigation();navigation.Reset(ConsoleView.Settings,1);
        Assert.True(navigation.Move(ConsoleAction.Down,7,5));Assert.Equal(2,navigation.Index);
        Assert.True(navigation.Move(ConsoleAction.Right,7,5));Assert.Equal(ConsoleNavigationSurface.SettingsOptions,navigation.Surface);
        Assert.True(navigation.Move(ConsoleAction.Down,7,5));Assert.Equal(1,navigation.Index);
        Assert.True(navigation.Move(ConsoleAction.Left,7,5));Assert.Equal(ConsoleNavigationSurface.SettingsTabs,navigation.Surface);
        navigation.Move(ConsoleAction.Right,7,5);navigation.Move(ConsoleAction.Right,7,5,tertiaryCount:2);
        Assert.Equal(ConsoleNavigationSurface.SettingsActions,navigation.Surface);
        navigation.Move(ConsoleAction.Left,7,5,tertiaryCount:2);Assert.Equal(ConsoleNavigationSurface.SettingsOptions,navigation.Surface);
    }

    [Fact] public void LongTitlesMissingArtFastNavigationAndSettingsRenderAtTvSizes()=>WpfTestHost.Run(async()=>
    {
        var root=FindCodigo();var output=Path.Combine(root,"artifacts","console-modern-validation");Directory.CreateDirectory(output);
        var settings=new MemorySettings();var service=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await service.InitializeAsync();
        service.Preferences.AmbientMusic=false;service.Preferences.InterfaceSounds=false;service.Preferences.InterfaceVibration=false;
        using var model=new ConsoleShellViewModel(new MainViewModel(true),service,new ConsoleNavigationService(),new SimulatedGamepadInputProvider(),new AppPaths(true,explicitDataRoot:Path.Combine(output,"isolated-profile")));
        var view=new ConsoleShellView{DataContext=model};var host=new Window{Content=view,Width=1920,Height=1080,Left=-10000,Top=-10000,ShowActivated=false,ShowInTaskbar=false};host.Show();
        var games=new[]{new Game{Name="Prueba de título largo: una aventura cuyo nombre ocupa más de una línea y debe seguir siendo legible",Description=string.Concat(Enumerable.Repeat("Descripción completa para comprobar el desplazamiento suave. ",12))},new Game{Name="Prueba de fondo",BackgroundPath=Path.Combine(root,"assets","Console","Backgrounds","console-default.png")}};
        foreach(var game in games)model.CarouselItems.Add(new ConsoleCarouselItem(new LibraryGameItem(game,null),false,false));
        model.SelectedItem=model.CarouselItems[0];await Task.Delay(300);
        model.Tick();model.SetPowerPresentationForValidation(true,40);await Task.Delay(120);
        foreach(var size in new[]{new Size(1280,720),new Size(1920,1080),new Size(3840,2160)})
        {
            Render(view,size,Path.Combine(output,$"library-{size.Width}.png"));
            var details=(ConsoleGameDetails)view.FindName("GameDetailsPanel");Assert.True(details.ActualHeight>=340);
            var title=(TextBlock)details.FindName("GameInformationTitle");Assert.True(title.ActualHeight<=112);Assert.True(title.ActualWidth>600);
            var description=(TextBlock)details.FindName("DescriptionText");var viewport=(Border)details.FindName("DescriptionViewport");
            description.Measure(new Size(viewport.ActualWidth,double.PositiveInfinity));Assert.True(description.ActualHeight>viewport.ActualHeight);Assert.Equal(720,viewport.ActualWidth);
            var actions=(FrameworkElement)details.FindName("ActionButtons");Assert.True(viewport.TranslatePoint(new Point(0,viewport.ActualHeight),details).Y<=actions.TranslatePoint(new Point(),details).Y);
            var top=(ConsoleTopBar)view.FindName("TopBar");var controller=(FrameworkElement)top.FindName("TopControllersButton");var battery=(FrameworkElement)top.FindName("BatteryIndicator");var clock=(FrameworkElement)top.FindName("ClockText");var network=(FrameworkElement)top.FindName("NetworkIndicator");
            Assert.True(model.ShowClock);Assert.False(string.IsNullOrEmpty(model.Clock));Assert.Equal(Visibility.Visible,clock.Visibility);Assert.True(clock.ActualWidth>0);Assert.True(clock.ActualHeight>0);
            Assert.True(controller.TranslatePoint(new Point(controller.ActualWidth,0),top).X<=clock.TranslatePoint(new Point(),top).X);
            Assert.True(battery.TranslatePoint(new Point(battery.ActualWidth,0),top).X<clock.TranslatePoint(new Point(),top).X);
            Assert.True(battery.TranslatePoint(new Point(0,battery.ActualHeight),top).Y<=network.TranslatePoint(new Point(),top).Y);
            Assert.Equal(64,((FrameworkElement)top.FindName("ConnectionIndicators")).ActualHeight);
            var surface=(FrameworkElement)view.FindName("DesignSurface");var clockRight=clock.TranslatePoint(new Point(clock.ActualWidth,0),surface).X;
            Assert.True(clockRight<=surface.ActualWidth,$"Clock right {clockRight:0} > surface {surface.ActualWidth:0}");
            var connection=(FrameworkElement)top.FindName("ConnectionIndicators");var clockSpace=(FrameworkElement)top.FindName("ClockSpace");
            Assert.InRange(surface.ActualWidth-clockSpace.TranslatePoint(new Point(clockSpace.ActualWidth,0),surface).X,20,24);
            Assert.True(connection.TranslatePoint(new Point(connection.ActualWidth,0),top).X<clockSpace.TranslatePoint(new Point(),top).X);
            var cloud=(FrameworkElement)top.FindName("TopCloudButton");var settingsButton=(FrameworkElement)top.FindName("TopSettingsButton");
            Assert.Equal(54,cloud.ActualHeight);Assert.Equal(54,controller.ActualHeight);Assert.Equal(54,settingsButton.ActualHeight);
            Assert.Equal(cloud.TranslatePoint(new Point(),top).Y,controller.TranslatePoint(new Point(),top).Y,1);
            Assert.Equal(cloud.TranslatePoint(new Point(),top).Y,settingsButton.TranslatePoint(new Point(),top).Y,1);
            Assert.NotNull(((Image)view.FindName("FullscreenCoverArtwork")).Source);
        }
        foreach(var focusedSize in new[]{100,120})
        {
            model.Open(ConsoleView.Settings);model.SelectedSettingsCategory=model.SettingsCategories.Single(value=>value.Key=="LibraryMultimedia");
            var setting=model.CurrentSettings.Single(value=>value.Label=="Tamaño de carátula en foco");
            Assert.Equal(5,setting.Step);setting.NumberValue=focusedSize;
            Assert.Equal(focusedSize,service.Preferences.FocusedCoverSize);
            model.Open(ConsoleView.Library);await Task.Delay(200);view.UpdateLayout();
            var carousel=(ListBox)view.FindName("GameCarousel");
            var selected=(ListBoxItem)carousel.ItemContainerGenerator.ContainerFromItem(model.SelectedItem)!;
            if(focusedSize==120){setting.NumberValue=100;await Task.Delay(180);setting.NumberValue=120;await Task.Delay(70);var during=((TransformGroup)selected.RenderTransform).Children.OfType<ScaleTransform>().Single().ScaleX;Assert.InRange(during,1.001,1.199);await Task.Delay(120);view.UpdateLayout();}
            Assert.Equal(focusedSize/100d,((TransformGroup)selected.RenderTransform).Children.OfType<ScaleTransform>().Single().ScaleX,2);
            var outline=(Border)selected.Template.FindName("FocusOutline",selected);
            var card=FindVisualChild<ConsoleGameCard>(selected)!;
            var clip=(RectangleGeometry)((Grid)card.FindName("ArtworkClip")).Clip;
            Assert.Equal(10,clip.RadiusX);Assert.Equal(10,clip.RadiusY);
            Assert.Equal(10,outline.CornerRadius.TopLeft);
            Assert.Equal(card.ActualWidth,outline.ActualWidth,1);Assert.Equal(card.ActualHeight,outline.ActualHeight,1);
            var adjacent=(ListBoxItem)carousel.ItemContainerGenerator.ContainerFromItem(model.CarouselItems[1])!;
            Assert.True(selected.TranslatePoint(new Point(selected.ActualWidth,0),carousel).X<=adjacent.TranslatePoint(new Point(),carousel).X);
            foreach(var size in new[]{new Size(1280,720),new Size(3840,2160)})Render(view,size,Path.Combine(output,$"focus-{focusedSize}-{size.Width}.png"));
        }
        await service.SavePreferencesAsync();
        Assert.Equal(120,(await new ConsolePreferencesService(settings).LoadAsync()).FocusedCoverSize);
        await Task.Delay(3400);
        Assert.True(((TranslateTransform)((ConsoleGameDetails)view.FindName("GameDetailsPanel")).FindName("DescriptionOffset")).Y<0);
        games[0].Description=string.Concat(Enumerable.Repeat("Texto de prueba con desplazamiento completo. ",4))+"ÚLTIMA LÍNEA VISIBLE";
        model.SelectedItem=model.CarouselItems[1];model.SelectedItem=model.CarouselItems[0];
        var scrollingDetails=(ConsoleGameDetails)view.FindName("GameDetailsPanel");var scrollingText=(TextBlock)scrollingDetails.FindName("DescriptionText");var scrollingViewport=(Border)scrollingDetails.FindName("DescriptionViewport");var scrollingOffset=(TranslateTransform)scrollingDetails.FindName("DescriptionOffset");
        Assert.Equal(0,scrollingOffset.Y);await Task.Delay(120);view.UpdateLayout();
        var fullOverflow=scrollingText.ActualHeight-scrollingViewport.ActualHeight+2;
        Assert.True(fullOverflow>0);await Task.Delay(TimeSpan.FromSeconds(3+fullOverflow/12+.25));
        Assert.True(scrollingOffset.Y<=-fullOverflow+2,$"Última línea sin alcanzar: {scrollingOffset.Y:0.0} de {-fullOverflow:0.0}");
        for(var index=0;index<12;index++){model.SelectedItem=model.CarouselItems[index%2];Assert.Same(model.SelectedItem,model.DisplayedItem);Assert.Equal(model.SelectedItem?.Game?.Game.Name,model.DisplayedTitle);Assert.Equal(model.SelectedItem?.Game?.Game.Description??"Sin descripción disponible.",model.DisplayedDescription);await Task.Delay(35);}
        for(var index=0;index<80;index++){model.SelectedItem=model.CarouselItems[index%2];Assert.Same(model.SelectedItem,model.DisplayedItem);Assert.Equal(model.SelectedItem?.Game?.Game.Name,model.DisplayedTitle);await Task.Delay(10);}
        for(var attempt=0;attempt<50;attempt++){await Task.Delay(100);if(ReferenceEquals(model.DisplayedItem,model.SelectedItem)&&((Image)view.FindName("OutgoingBackground")).Source is null)break;}
        Assert.Same(model.SelectedItem,model.DisplayedItem);Assert.Same(model.BackgroundPath,((Image)view.FindName("FullscreenCoverArtwork")).Source);Assert.Null(((Image)view.FindName("OutgoingBackground")).Source);
        model.Open(ConsoleView.Settings);
        foreach(var category in model.SettingsCategories)
        {
            model.SelectedSettingsCategory=category;Render(view,new Size(1920,1080),Path.Combine(output,$"settings-{category.Key}.png"));
            Assert.Equal(model.CurrentSettings.Count,((ListBox)view.FindName("SettingsOptionsList")).Items.Count);
        }
        model.Open(ConsoleView.Library);service.Preferences.ReduceAnimations=true;await service.SavePreferencesAsync();
        model.SelectedItem=model.CarouselItems[0];await Task.Delay(100);Assert.Null(((Image)view.FindName("OutgoingBackground")).Source);host.Close();
    });

    private static void Render(FrameworkElement view,Size size,string path)
    {
        view.Measure(size);view.Arrange(new Rect(size));view.UpdateLayout();
        var design=((ConsoleShellView)view).FindName("DesignSurface") as Visual;var drawing=new DrawingVisual();using(var context=drawing.RenderOpen())context.DrawRectangle(new VisualBrush(design){Stretch=Stretch.Uniform},null,new Rect(size));
        var bitmap=new RenderTargetBitmap((int)size.Width,(int)size.Height,96,96,PixelFormats.Pbgra32);bitmap.Render(drawing);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(path);encoder.Save(file);
    }
    private static T? FindVisualChild<T>(DependencyObject root) where T:DependencyObject
    {
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var child=VisualTreeHelper.GetChild(root,i);if(child is T match)return match;var nested=FindVisualChild<T>(child);if(nested is not null)return nested;}return null;
    }
    private static string FindCodigo(){var dir=new DirectoryInfo(AppContext.BaseDirectory);while(dir is not null&&!File.Exists(Path.Combine(dir.FullName,"SynCore.sln")))dir=dir.Parent;return dir!.FullName;}
    private sealed class MemorySettings:ISettingsRepository
    {
        private readonly Dictionary<string,string> values=[];
        public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));
        public Task SetAsync(string key,string value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}
    }
}
