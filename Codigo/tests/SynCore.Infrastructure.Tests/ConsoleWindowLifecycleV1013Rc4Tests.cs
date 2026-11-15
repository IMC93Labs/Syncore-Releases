using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleWindowLifecycleV1013Rc4Tests
{
    [Fact]
    public void TransitionIsPresentedBeforeTheConsoleWindowCanBeShown()
    {
        var main=Read("MainWindow.xaml.cs");var presented=main.IndexOf("await cover.WaitUntilPresentedAsync()",StringComparison.Ordinal);var showBehind=main.IndexOf("consoleWindow.ShowBehindStartupIntro()",presented,StringComparison.Ordinal);Assert.True(presented>=0&&showBehind>presented);
        var shell=Read("ConsoleShellWindow.xaml.cs");var method=Slice(shell,"internal void ShowBehindStartupIntro()","internal Task RevealAfterStartupIntroAsync()");Assert.True(method.IndexOf("Show()",StringComparison.Ordinal)<method.IndexOf("PositionOffscreenForStartup()",StringComparison.Ordinal));Assert.Contains("Opacity=1",method);Assert.Contains("ShowActivated=false",method);Assert.Contains("ShowInTaskbar=false",method);Assert.DoesNotContain("Activate()",method);Assert.DoesNotContain("BringToForeground",method);
    }

    [Fact]
    public void ConsoleIsActivatedBehindTheCoverBeforeTheCoverCloses()
    {
        var main=Read("MainWindow.xaml.cs");var reveal=main.IndexOf("await consoleWindow.RevealAfterStartupIntroAsync()",StringComparison.Ordinal);var activate=main.IndexOf("await consoleWindow.CompleteStartupIntroHandoffAsync()",reveal,StringComparison.Ordinal);var presented=main.IndexOf("await consoleWindow.WaitForPresentedFrameAsync()",activate,StringComparison.Ordinal);var crossfade=main.IndexOf("await cover.CrossfadeToShellAsync()",presented,StringComparison.Ordinal);var release=main.IndexOf("await cover.ReleasePlaybackAsync()",crossfade,StringComparison.Ordinal);var close=main.IndexOf("cover.Close();cover=null",release,StringComparison.Ordinal);Assert.True(reveal>=0&&activate>reveal&&presented>activate&&crossfade>presented&&release>crossfade&&close>release);Assert.DoesNotContain("ReleaseStartupTopmost",main);
        var shell=Read("ConsoleShellWindow.xaml.cs");var revealMethod=Slice(shell,"internal Task RevealAfterStartupIntroAsync()","internal Task CompleteStartupIntroHandoffAsync()");Assert.Contains("preRenderedOffscreen=True",revealMethod);Assert.Contains("Task.CompletedTask",revealMethod);Assert.DoesNotContain("Dispatcher.InvokeAsync",revealMethod);Assert.DoesNotContain("Topmost=true",revealMethod);Assert.DoesNotContain("BringToForeground",revealMethod);Assert.Contains("ConsoleShellComposedOnscreen",shell);Assert.Contains("CompositionTarget.Rendering+=handler",shell);Assert.Contains("Task.WhenAny(presented.Task,Task.Delay(100))",shell);
        var intro=Read("ConsoleStartupIntroWindow.xaml.cs");Assert.Contains("DwmFlush();",intro);
    }

        [Fact]
    public void ConsoleExitDoesNotQueueASecondMinimizeToTrayAndFirstRestoreIsComplete()
    {
        var main=Read("MainWindow.xaml.cs");var minimize=Slice(main,"private void MinimizeConsoleToTray()","internal void EnterConsoleMode");Assert.Contains("ShowInTaskbar=false;Hide()",minimize);Assert.DoesNotContain("WindowState=WindowState.Minimized",minimize);
        var coordinator=Read("MainWindowCoordinator.cs");var show=Slice(coordinator,"private async Task ShowCoreAsync(bool showDesktop=true)","private async Task HideCoreAsync()");Assert.True(show.IndexOf("window.ShowInTaskbar=true",StringComparison.Ordinal)<show.LastIndexOf("window.Show()",StringComparison.Ordinal));Assert.True(show.IndexOf("window.WindowState=",StringComparison.Ordinal)<show.LastIndexOf("window.Show()",StringComparison.Ordinal));Assert.True(show.LastIndexOf("window.Show()",StringComparison.Ordinal)<show.IndexOf("window.Activate()",StringComparison.Ordinal));
    }

    [Fact]
    public void ConsecutiveCyclesReleaseEveryTransitionAndConsoleReference()
    {
        var main=Read("MainWindow.xaml.cs");Assert.Contains("consoleWindow.Closed+=(_,_)=>consoleWindow=null",main);Assert.Contains("finally{startupIntroWindow=null;activeStartupIntroRequiresController=false;startupIntroRunning=false;",main);Assert.Contains("shellState.Complete(ShellSessionState.ResidentHidden)",main);Assert.DoesNotContain("new ConsoleStartupIntroWindow(paths!){Owner=this}",main);
    }

    private static string Read(string file)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",file));
    private static string Slice(string source,string start,string end){var first=source.IndexOf(start,StringComparison.Ordinal);var last=source.IndexOf(end,first,StringComparison.Ordinal);Assert.True(first>=0&&last>first);return source[first..last];}
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory!.FullName;}
}
