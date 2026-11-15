using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shell;
using SynCore.App;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class PcModeFinalPolishR6Tests
{
    private static readonly string Root=FindRoot();
    private static string App(string file)=>File.ReadAllText(Path.Combine(Root,"Codigo","src","SynCore.App",file));
    private static string FindRoot(){var value=new DirectoryInfo(AppContext.BaseDirectory);while(value is not null&&!Directory.Exists(Path.Combine(value.FullName,"Codigo","src","SynCore.App")))value=value.Parent;return value?.FullName??throw new DirectoryNotFoundException();}

    [Fact] public void ShellUsesOneAntialiasedRoundedClipAndContinuousStroke(){var x=App("MainWindow.xaml");var c=App("MainWindow.xaml.cs");Assert.Contains("SizeChanged=\"GlobalLayoutFrame_SizeChanged\" ClipToBounds=\"True\"",x);Assert.Contains("Property=\"BorderThickness\" Value=\"2\"",x);Assert.Contains("Property=\"CornerRadius\" Value=\"16\"",x);Assert.Contains("new RectangleGeometry(new Rect(0,0,GlobalLayoutFrame.ActualWidth,GlobalLayoutFrame.ActualHeight),radius,radius)",c);Assert.Contains("DwmSetWindowAttribute(handle,33,ref cornerPreference,sizeof(int))",c);Assert.Contains("cornerPreference=2",c);}

    [Fact] public void RoundedClipCoversAllCornersAndIsSquareWhenMaximized(){WpfTestHost.Run(()=>{var model=new MainViewModel(true);var window=new MainWindow(model,true);window.Show();window.UpdateLayout();var frame=Assert.IsType<Border>(window.FindName("GlobalLayoutFrame"));var restored=Assert.IsType<RectangleGeometry>(frame.Clip);Assert.Equal(16,restored.RadiusX);Assert.Equal(16,restored.RadiusY);Assert.Equal(frame.ActualWidth,restored.Rect.Width);Assert.Equal(frame.ActualHeight,restored.Rect.Height);window.WindowState=WindowState.Maximized;window.UpdateLayout();var maximized=Assert.IsType<RectangleGeometry>(frame.Clip);Assert.Equal(0,maximized.RadiusX);Assert.Equal(new CornerRadius(0),frame.CornerRadius);window.Close();});}

    [Fact] public void NaturalTopCaptionIsDraggableWithoutCapturingContent(){var x=App("MainWindow.xaml");Assert.Contains("WindowChrome CaptionHeight=\"44\"",x);Assert.Contains("shell:WindowChrome.IsHitTestVisibleInChrome=\"True\"><Button x:Name=\"MinimizeWindowButton\"",x);Assert.DoesNotContain("MainDesktopSurface\" Grid.Column=\"1\" Grid.Row=\"0\" Grid.RowSpan=\"2\" Background=\"{DynamicResource SynCore.Brush.Background}\" shell:WindowChrome.IsHitTestVisibleInChrome",x);}

    [Fact] public void WindowButtonsRemainInteractive(){WpfTestHost.Run(()=>{var model=new MainViewModel(true){MinimizeToTray=false};var window=new MainWindow(model,true);window.Show();window.UpdateLayout();var minimize=Assert.IsType<Button>(window.FindName("MinimizeWindowButton"));var maximize=Assert.IsType<Button>(window.FindName("MaximizeRestoreWindowButton"));var close=Assert.IsType<Button>(window.FindName("CloseWindowButton"));foreach(var button in new[]{minimize,maximize,close}){Assert.True(button.IsEnabled);Assert.True(button.IsHitTestVisible);}Invoke(maximize);Assert.Equal(WindowState.Maximized,window.WindowState);Invoke(maximize);Assert.Equal(WindowState.Normal,window.WindowState);Invoke(minimize);Assert.Equal(WindowState.Minimized,window.WindowState);window.WindowState=WindowState.Normal;Invoke(close);Assert.False(window.IsVisible);});}

    [Fact] public void AboutSelectionAndFocusFitInsideFullNavigationItem(){WpfTestHost.Run(()=>{var model=new MainViewModel(true);var window=new MainWindow(model,true);window.Show();model.NavigateCommand.Execute("About");window.UpdateLayout();Assert.Null(window.FindName("AboutFooter"));var sidebar=(Border)window.FindName("SidebarPanel");var button=FindAbout(sidebar);Assert.True(button.IsChecked);Assert.True(button.IsVisible);Assert.True(button.Focus());window.Close();});}
    private static System.Windows.Controls.Primitives.ToggleButton FindAbout(DependencyObject node){for(var i=0;i<VisualTreeHelper.GetChildrenCount(node);i++){var child=VisualTreeHelper.GetChild(node,i);if(child is System.Windows.Controls.Primitives.ToggleButton button&&button.CommandParameter?.ToString()=="About")return button;try{return FindAbout(child);}catch(InvalidOperationException){}}throw new InvalidOperationException();}


    [Fact] public void UpdatesCardKeepsOnlyUpdateAndGithubActions(){var x=App("MainWindow.xaml");Assert.Contains("x:Name=\"AboutActions\"",x);Assert.Contains("Content=\"GitHub\"",x);Assert.DoesNotContain("Content=\"Issues\"",x);Assert.DoesNotContain("Content=\"Comunidad\"",x);Assert.Contains("MaxWidth=\"320\" HorizontalAlignment=\"Right\"",x);}

    private static void Invoke(Button button){var peer=new ButtonAutomationPeer(button);((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)!).Invoke();button.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.Background);}
}
