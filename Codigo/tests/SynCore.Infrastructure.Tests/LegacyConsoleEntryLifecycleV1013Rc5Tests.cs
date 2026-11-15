using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class LegacyConsoleEntryLifecycleV1013Rc5Tests
{
    [Fact]
    public void ModernConsoleRequestRestoresTheDesktopPageBeforeBindingsCanRenderLegacyConsole()
    {
        var source=Read("MainWindow.xaml.cs");
        var handler=Slice(source,"private void ViewModel_PropertyChanged","private async void OpenConsoleShell");
        var console=handler.IndexOf("ViewModel.CurrentPage==\"Console\"",StringComparison.Ordinal);
        var restore=handler.IndexOf("ViewModel.CurrentPage=lastDesktopPage",console,StringComparison.Ordinal);
        var open=handler.IndexOf("Dispatcher.BeginInvoke(OpenConsoleShell",restore,StringComparison.Ordinal);
        Assert.True(console>=0&&restore>console&&open>restore);
        Assert.Contains("return;",handler[open..]);
    }

    [Fact]
    public void AutomaticControllerEntryNeverNavigatesMainWindowToTheLegacyConsolePage()
    {
        var source=Read("MainWindow.xaml.cs");
        var constructor=Slice(source,"internal void RequestControllerConsoleEntry()", "internal void ControllerDisconnected");
        Assert.Contains("startupIntroRequested=true;Dispatcher.BeginInvoke(OpenConsoleShell",string.Concat(constructor.Where(c=>!char.IsWhiteSpace(c))));
        Assert.DoesNotContain("ViewModel.CurrentPage=\"Console\"",constructor);
    }

    [Fact]
    public void IntroIsPresentedBeforeTheModernConsoleCanBecomeVisible()
    {
        var source=Read("MainWindow.xaml.cs");
        var open=Slice(source,"private async void OpenConsoleShell()","private void StartConsoleStartupVibration()");
        Assert.True(open.IndexOf("cover.Show()",StringComparison.Ordinal)<open.IndexOf("await cover.WaitUntilPresentedAsync()",StringComparison.Ordinal));
        Assert.True(open.IndexOf("await cover.WaitUntilPresentedAsync()",StringComparison.Ordinal)<open.IndexOf("consoleWindow.ShowBehindStartupIntro()",StringComparison.Ordinal));
        var complete=open.IndexOf("CompleteStartupIntroHandoffAsync",StringComparison.Ordinal);var close=open.IndexOf("cover.Close();cover=null",complete,StringComparison.Ordinal);Assert.True(complete>=0&&close>complete);
    }

    [Fact]
    public void LegacyConsoleRemainsAvailableOnlyAsFallbackWithoutModernShellServices()
    {
        var source=Read("MainWindow.xaml.cs");
        var handler=Slice(source,"private void ViewModel_PropertyChanged","private async void OpenConsoleShell");
        Assert.Contains("ViewModel.CurrentPage==\"Console\"&&consoleShell is not null&&consoleNavigation is not null&&gamepad is not null",handler);
        var xaml=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App","MainWindow.xaml"));
        Assert.Contains("Visibility=\"{Binding IsConsole,Converter={StaticResource Visible}}\"",xaml);
    }

    [Fact]
    public void ExitAndFirstRestoreKeepTheRc4LifecycleContract()
    {
        var main=Read("MainWindow.xaml.cs");
        Assert.Contains("await consoleWindow.ReturnToTrayAsync()",main);
        var minimize=Slice(main,"private void MinimizeConsoleToTray()","internal void EnterConsoleMode");
        Assert.Contains("ShowInTaskbar=false;Hide()",minimize);
        Assert.DoesNotContain("WindowState=WindowState.Minimized",minimize);
        var coordinator=Read("MainWindowCoordinator.cs");
        var show=Slice(coordinator,"private async Task ShowCoreAsync(bool showDesktop=true)","private async Task HideCoreAsync()");
        Assert.True(show.IndexOf("window.ShowInTaskbar=true",StringComparison.Ordinal)<show.LastIndexOf("window.Show()",StringComparison.Ordinal));
        Assert.True(show.LastIndexOf("window.Show()",StringComparison.Ordinal)<show.IndexOf("window.Activate()",StringComparison.Ordinal));
    }

    private static string Read(string file)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",file));
    private static string Slice(string source,string start,string end){var first=source.IndexOf(start,StringComparison.Ordinal);var last=source.IndexOf(end,first,StringComparison.Ordinal);Assert.True(first>=0&&last>first);return source[first..last];}
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory!.FullName;}
}
