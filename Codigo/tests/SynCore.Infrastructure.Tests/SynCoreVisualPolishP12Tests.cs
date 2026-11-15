using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SynCore.App;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SynCoreVisualPolishP12Tests
{
    private static readonly string Codigo=FindCodigo();
    private static readonly string AppRoot=Path.Combine(Codigo,"src","SynCore.App");

    [Fact] public void InstallerUsesOnlyVisibleSynCoreIdentityAndMigratesKnownLegacyShortcuts()
    {
        var installer=File.ReadAllText(Path.Combine(Codigo,"installer","SynCore.iss"));
        foreach(var contract in new[]{"AppId={#GshAppId}","DefaultDirName={autopf}\\SYNCORE","AppName=SYNCORE","DefaultGroupName=SYNCORE","UninstallDisplayName=SYNCORE",@"Name: ""{autoprograms}\SYNCORE""",@"Name: ""{autodesktop}\SYNCORE""",@"SetupIconFile=..\Assets\Branding\SynCore\syncore-app.ico",@"WizardImageFile=..\Assets\Branding\SynCore\syncore-installer-wizard.png",@"WizardSmallImageFile=..\Assets\Branding\SynCore\syncore-installer-wizard-small.png"})Assert.Contains(contract,installer);
        Assert.Equal(2,installer.Split("Type: files; Name:").Length-1);
        Assert.Contains(@"{autoprograms}\Game Sync Hub.lnk",installer);Assert.Contains(@"{autodesktop}\Game Sync Hub.lnk",installer);
        Assert.DoesNotContain("Name: \"{autoprograms}\\Game Sync Hub\"",installer);Assert.DoesNotContain("Name: \"{autodesktop}\\Game Sync Hub\"",installer);
    }

    [Fact] public void ChromeContrastTypographyCardsToolbarAndNotificationsKeepP12Contracts()
    {
        var main=File.ReadAllText(Path.Combine(AppRoot,"MainWindow.xaml"));var code=File.ReadAllText(Path.Combine(AppRoot,"MainWindow.xaml.cs"));var tokens=File.ReadAllText(Path.Combine(AppRoot,"Themes","SynCore.Tokens.xaml"));var controls=File.ReadAllText(Path.Combine(AppRoot,"Themes","SynCore.Controls.xaml"));var agent=File.ReadAllText(Path.Combine(AppRoot,"AgentUiHost.cs"));
        foreach(var contract in new[]{"Background=\"{DynamicResource SynCore.Brush.BorderStrong}\"","CornerRadius\" Value=\"16\"","Width\" Value=\"46","Height\" Value=\"38","ResizeBorderThickness=\"7\"","Value=\"Maximized\"","CornerRadius\" Value=\"0\"","BorderThickness\" Value=\"2\"","TextTrimming=\"CharacterEllipsis\"","ToolTip=\"{Binding Game.Name}\"","Margin=\"{DynamicResource SynCore.ButtonGap.Left}\""})Assert.Contains(contract,main);
        Assert.Contains("chrome.CornerRadius=maximized?new CornerRadius(0):new CornerRadius(16)",code);Assert.Contains("#FFAEB6B1",tokens);Assert.Contains("GlobalLayoutFrame_SizeChanged",main+code);
        Assert.Contains("SynCore.Brush.AccentForeground",controls);Assert.Contains("FontWeight\" Value=\"Bold",controls);Assert.Contains("BasedOn=\"{StaticResource SynCore.Card.Elevated}\"",controls);Assert.Contains("SynCore.Brush.BorderStrong",controls);
        foreach(var contract in new[]{"new CornerRadius(14)","Color.FromRgb(174,182,177)","Color.FromRgb(183,245,42)","Color.FromArgb(120,86,96,91)"})Assert.Contains(contract,agent);
    }

    [Fact] public void VisibleWindowIconsAndInstallerResourcesResolveToSynCore()
    {
        foreach(var xaml in Directory.EnumerateFiles(AppRoot,"*.xaml")){var text=File.ReadAllText(xaml);Assert.DoesNotContain("Assets/Generated/SynCore.ico",text);}
        foreach(var asset in new[]{"syncore-app.ico","syncore-installer-wizard.png","syncore-installer-wizard-small.png"})Assert.True(new FileInfo(Path.Combine(Codigo,"Assets","Branding","SynCore",asset)).Length>10_000,asset);
    }

    [Fact] public void IntroRemainsNativeFullHdHighQualityAndUsesExistingRuntimeContract()
    {
        var generator=File.ReadAllText(Path.Combine(Codigo,"scripts","generate_syncore_intro.py"));var runtime=File.ReadAllText(Path.Combine(AppRoot,"ConsoleStartupIntroWindow.xaml.cs"));
        foreach(var contract in new[]{"WIDTH, HEIGHT, FPS = 1920, 1080, 60","ImageFont.truetype","Image.Resampling.LANCZOS","\"-crf\", \"10\"","\"-pix_fmt\", \"yuv420p\""})Assert.Contains(contract,generator);
        foreach(var contract in new[]{"StandardVisual,StandardSfx,120,2200","ReducedVisual,ReducedSfx,40,700","LibVLC","Width=1920;Height=1080","bounds=rcMonitor"})Assert.Contains(contract,runtime);
        foreach(var asset in new[]{"SynCore_startup_visual.mp4","SynCore_startup_reduced_visual.mp4"})Assert.True(new FileInfo(Path.Combine(Codigo,"Assets","Console","Startup",asset)).Length>200_000,asset);
    }

    [Fact] public void MainWindowRendersRestoredAndMaximizedLayoutsAtTargetResolutions()=>OnSta(() =>
    {
        var app=WpfTestHost.Application;var model=new MainViewModel(true);model.LibraryGames.Add(new LibraryGameItem(new Game{Id=Guid.NewGuid(),Name="The Incredibly Long Synthetic Game Title: Definitive Complete Anniversary Edition With Extra Content"},null));var window=new MainWindow(model,true);window.Show();model.NavigateCommand.Execute("Library");
        foreach(var size in new[]{new Size(1920,1080),new Size(2560,1440),new Size(3840,2160)}){window.WindowState=WindowState.Normal;window.Measure(size);window.Arrange(new Rect(size));window.UpdateLayout();Render(window,size);var frame=Assert.IsType<Border>(window.FindName("GlobalLayoutFrame"));Assert.Equal(new CornerRadius(16),frame.CornerRadius);Assert.Equal(new Thickness(2),frame.BorderThickness);var toolbar=Assert.IsType<Border>(((FrameworkElement)window.FindName("LibrarySearchBox")).Parent is Panel panel?VisualParent<Border>(panel):null);Assert.True(toolbar.ActualHeight>=44);window.WindowState=WindowState.Maximized;window.UpdateLayout();Assert.Equal(new CornerRadius(0),System.Windows.Shell.WindowChrome.GetWindowChrome(window)!.CornerRadius);Assert.Equal(new CornerRadius(0),frame.CornerRadius);Assert.Equal(new Thickness(0),frame.BorderThickness);}
        window.WindowState=WindowState.Normal;window.Width=760;window.Height=460;model.NavigateCommand.Execute("About");window.UpdateLayout();var about=Assert.IsType<ScrollViewer>(window.FindName("AboutPage"));Assert.True(about.ScrollableHeight>0);about.ScrollToEnd();window.UpdateLayout();Assert.True(about.VerticalOffset>0);Render(window,new Size(760,460));
        window.Close();
    });

    private static T? VisualParent<T>(DependencyObject? value) where T:DependencyObject{while(value is not null){if(value is T found)return found;value=VisualTreeHelper.GetParent(value);}return null;}
    private static void Render(UIElement element,Size size){var width=Math.Min((int)size.Width,3840);var height=Math.Min((int)size.Height,2160);var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bitmap.Render(element);Assert.True(bitmap.PixelWidth==width&&bitmap.PixelHeight==height);}
    private static void OnSta(Action action)=>WpfTestHost.Run(action);
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}
}
