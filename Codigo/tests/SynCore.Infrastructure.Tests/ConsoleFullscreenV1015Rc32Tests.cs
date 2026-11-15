using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleFullscreenV1015Rc32Tests
{
    [Theory]
    [InlineData(0,0,1920,1080,0,0,1920,1040)]
    [InlineData(0,0,1920,1080,0,40,1920,1080)]
    [InlineData(-2560,0,0,1440,-2520,0,0,1440)]
    [InlineData(1920,-2160,5760,0,1920,-2160,5720,0)]
    public void PhysicalMonitorBoundsAlwaysWinOverTaskbarWorkArea(int left,int top,int right,int bottom,int workLeft,int workTop,int workRight,int workBottom)
    {
        var monitor=new SynCore.App.ConsoleMonitorBounds(left,top,right,bottom);
        var work=new SynCore.App.ConsoleMonitorBounds(workLeft,workTop,workRight,workBottom);
        Assert.Equal(monitor,SynCore.App.ConsoleFullscreenWindow.SelectFullBounds(monitor,work));
    }

    [Fact]
    public void IntroShellAndExitShareOnePhysicalTargetMonitor()
    {
        var main=Read("MainWindow.xaml.cs");var intro=Read("ConsoleStartupIntroWindow.xaml.cs");var shell=Read("ConsoleShellWindow.xaml.cs");
        Assert.Contains("var targetMonitorBounds=ConsoleFullscreenWindow.GetMonitorBounds(new WindowInteropHelper(this).EnsureHandle())",main);
        Assert.Contains("RequestConsoleExitTransition,targetMonitorBounds",main);
        Assert.Contains("consoleShell.Preferences,targetMonitorBounds",main);
        Assert.Contains("CreateExit(paths!,consoleWindow.TargetMonitorBounds)",main);
        Assert.Contains("ConsoleFullscreenWindow.PositionTopmost(handle,targetBounds",intro);
        Assert.Contains("ConsoleFullscreenWindow.PositionTopmost(handle,targetMonitorBounds,true)",shell);
        Assert.DoesNotContain("Screen.FromHandle",intro);
        Assert.DoesNotContain("Screen.FromHandle",shell);
    }

    [Fact]
    public void HandoffKeepsFullscreenTopmostUntilConsoleExit()
    {
        var main=Read("MainWindow.xaml.cs");var intro=Read("ConsoleStartupIntroWindow.xaml.cs");var shell=Read("ConsoleShellWindow.xaml.cs");var xaml=Read("ConsoleShellWindow.xaml");
        Assert.DoesNotContain("ReleaseStartupTopmost",main+shell);
        Assert.Contains("cover=topmost; bounds=rcMonitor",intro);
        Assert.Contains("ConfigureTopmostForConsoleEntry(this);BringToForeground()",shell);
        Assert.Contains("ConfigureTopmostForConsoleEntry(Window window)=>window.Topmost=true",shell);
        Assert.Contains("Window_Deactivated(object? sender,EventArgs e){ReleaseTopmostForDeactivation(this)",shell);
        Assert.DoesNotContain("Activated+=(_,_)=>ApplyActivationTopmost",shell);
        Assert.Contains("HideLaunchTransition(retainPresentation:true);Topmost=false;",shell);
        Assert.Contains("gameWindowActivation.PlaceConsoleBehindGame",shell);
        Assert.DoesNotContain("ParkWhileGameRunning",shell);
        Assert.Contains("closingForDesktop=true;Topmost=false",shell);
        Assert.DoesNotContain("WindowState=\"Maximized\"",xaml);
        Assert.DoesNotContain("ABM_SETSTATE",main+intro+shell);
    }

    private static string Read(string name)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",name));
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}
}
