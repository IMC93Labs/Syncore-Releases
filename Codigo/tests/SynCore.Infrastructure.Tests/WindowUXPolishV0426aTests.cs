using System.Windows;
using SynCore.App;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class WindowUXPolishV0426aTests
{
    private static readonly string Codigo=FindCodigo();
    private static readonly string AppRoot=Path.Combine(Codigo,"src","SynCore.App");

    [Fact]
    public void FirstRunUsesACenteredMediumNormalWindow()
    {
        var area=new Rect(100,50,1600,900);var value=WindowPlacementService.CreateDefault(area,760,460);Assert.Equal(area.Width*.82,value.Width,1);Assert.Equal(area.Height*.82,value.Height,1);Assert.Equal(area.Left+(area.Width-value.Width)/2,value.Left,1);Assert.Equal(area.Top+(area.Height-value.Height)/2,value.Top,1);Assert.False(value.Maximized);
        var xaml=File.ReadAllText(Path.Combine(AppRoot,"MainWindow.xaml"));Assert.Contains("WindowState=\"Normal\"",xaml);Assert.Contains("WindowStartupLocation=\"CenterScreen\"",xaml);
    }

    [Fact]
    public void SavedNormalBoundsAreRestoredAndInvalidBoundsAreRecovered()
    {
        var area=new Rect(0,0,1600,900);var saved=new SavedWindowPlacement(120,80,1100,700,true,"DISPLAY1",1.5);var restored=WindowPlacementService.Normalize(saved,[area],760,460);Assert.Equal(1100,restored.Width);Assert.Equal(700,restored.Height);Assert.True(restored.Maximized);
        var oversized=WindowPlacementService.Normalize(saved with{Left=9000,Top=-8000,Width=2400,Height=1400},[area],760,460);Assert.True(area.Contains(new Rect(oversized.Left,oversized.Top,oversized.Width,oversized.Height)));
        var changedMonitor=new Rect(1920,0,1280,720);var relocated=WindowPlacementService.Normalize(saved,[changedMonitor],760,460);Assert.True(changedMonitor.Contains(new Rect(relocated.Left,relocated.Top,relocated.Width,relocated.Height)));
        var invalid=WindowPlacementService.Normalize(saved with{Width=100,Height=100},[area],760,460);Assert.Equal(area.Width*.82,invalid.Width,1);Assert.Equal(area.Height*.82,invalid.Height,1);
    }

    [Fact]
    public void MaximizedAndMinimizedWindowsPersistTheirRestoreBoundsOnly()
    {
        var normal=new Rect(50,60,1000,700);var restore=new Rect(140,110,980,640);Assert.Equal(normal,WindowPlacementService.SelectNormalBounds(WindowState.Normal,normal,restore));Assert.Equal(restore,WindowPlacementService.SelectNormalBounds(WindowState.Maximized,normal,restore));Assert.Equal(restore,WindowPlacementService.SelectNormalBounds(WindowState.Minimized,normal,restore));
        var service=File.ReadAllText(Path.Combine(AppRoot,"WindowPlacementService.cs"));var coordinator=File.ReadAllText(Path.Combine(AppRoot,"MainWindowCoordinator.cs"));Assert.Contains("window.main.placement",service);Assert.Contains("placement.RestoreAsync(window)",coordinator);Assert.Contains("await placement.SaveAsync(window,restoreState)",coordinator);Assert.Contains("WindowState.Normal",service);Assert.DoesNotContain("window.WindowState=WindowState.Maximized",service);
    }

    [Fact]
    public void SettingsUsesTheGlobalSynCoreScrollbarWithoutMovingTheShell()
    {
        var main=File.ReadAllText(Path.Combine(AppRoot,"MainWindow.xaml"));var controls=File.ReadAllText(Path.Combine(AppRoot,"Themes","SynCore.Controls.xaml"));Assert.Contains("x:Name=\"SettingsContentScroll\"",main);Assert.Contains("VerticalScrollBarVisibility=\"Auto\"",main);Assert.Contains("BasedOn=\"{StaticResource SynCore.ScrollBar}\"",main);Assert.Contains("x:Key=\"SynCore.ScrollBar\"",controls);Assert.Contains("SynCore.ScrollBar.HorizontalTemplate",controls);Assert.Contains("SynCore.ScrollBar.VerticalTemplate",controls);Assert.Contains("IsDragging",controls);Assert.DoesNotContain("Background=\"White\"",controls,StringComparison.OrdinalIgnoreCase);
        var header=main.IndexOf("x:Name=\"GlobalHeader\"",StringComparison.Ordinal);var sidebar=main.IndexOf("x:Name=\"SidebarPanel\"",StringComparison.Ordinal);var settings=main.IndexOf("x:Name=\"SettingsContentScroll\"",StringComparison.Ordinal);var footer=main.IndexOf("x:Name=\"StatusFooter\"",StringComparison.Ordinal);Assert.True(header>=0&&sidebar>header&&settings>sidebar&&footer>settings);
    }

    [Fact]
    public void ConsoleWindowRemainsIndependentAndFullscreen()
    {
        var console=File.ReadAllText(Path.Combine(AppRoot,"ConsoleShellWindow.xaml"));var fullscreen=File.ReadAllText(Path.Combine(AppRoot,"ConsoleFullscreenWindow.cs"));Assert.DoesNotContain("WindowState=\"Maximized\"",console);Assert.Contains("WindowStyle=\"None\"",console);Assert.Contains("GetMonitorInfo",fullscreen);Assert.Contains("info.Monitor",fullscreen);Assert.DoesNotContain("WindowPlacement",console);
    }

    private static string FindCodigo(){var current=new DirectoryInfo(AppContext.BaseDirectory);while(current is not null){if(File.Exists(Path.Combine(current.FullName,"SynCore.sln")))return current.FullName;current=current.Parent;}throw new DirectoryNotFoundException();}
}
