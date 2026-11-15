using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ManualConsoleTransitionV1013Rc6Tests
{
    [Fact]
    public void ManualConsoleNavigationUsesTheSameIntroWithoutRenderingLegacyConsole()
    {
        var main=Read("MainWindow.xaml.cs");
        var handler=Slice(main,"private void ViewModel_PropertyChanged","private async void OpenConsoleShell");
        var request=handler.IndexOf("startupIntroRequiresController=false;startupIntroRequested=true",StringComparison.Ordinal);
        var restore=handler.IndexOf("ViewModel.CurrentPage=lastDesktopPage",request,StringComparison.Ordinal);
        var open=handler.IndexOf("Dispatcher.BeginInvoke(OpenConsoleShell",restore,StringComparison.Ordinal);
        Assert.True(request>=0&&restore>request&&open>restore);
    }

    [Fact]
    public void ControllerAndManualIntrosOnlyDifferInDisconnectCancellationPolicy()
    {
        var main=Read("MainWindow.xaml.cs");
        Assert.Contains("startupIntroRequiresController=true;startupIntroRequested=true;Dispatcher.BeginInvoke(OpenConsoleShell",string.Concat(main.Where(c=>!char.IsWhiteSpace(c))));
        Assert.Contains("var intro=startupIntroRequested;var requiresController=startupIntroRequiresController",main);
        Assert.Contains("cover.WasCancelled||(requiresController&&gamepad.IsConnected==false)",main);
        Assert.Contains("activeStartupIntroRequiresController=requiresController",main);
    }

    [Fact]
    public void ManualExitRequestsTheProductionExitVideoInsteadOfClosingTheShellDirectly()
    {
        var shell=Read("ConsoleShellWindow.xaml.cs");
        var accept=Slice(shell,"private async void ExitOverlayAccept_Click","private void ExitOverlayCancel_Click");
        Assert.Contains("requestExitTransition()",accept);
        Assert.DoesNotContain("ExitConsoleToTrayAsync",accept);
        var main=Read("MainWindow.xaml.cs");
        Assert.Contains("RequestConsoleExitTransition",main);
        Assert.Contains("ConsoleStartupIntroWindow.CreateExit(paths!,consoleWindow.TargetMonitorBounds)",main);
        Assert.Contains("await exitCover.PlayAsync()",main);
    }

    [Fact]
    public void ManualIntroIsNotCancelledMerelyBecauseNoControllerIsConnected()
    {
        var main=Read("MainWindow.xaml.cs");
        var exit=Slice(main,"private async Task RunConsoleExitTransitionAsync","private void LaunchFromConsole");
        Assert.Contains("if(!controllerTriggered||activeStartupIntroRequiresController)startupIntroWindow.Cancel()",exit);
        Assert.Contains("RequestConsoleExitTransition()=>await RunConsoleExitTransitionAsync(false)",main);
        Assert.Contains("CancelStartupIntroOrExit()=>await RunConsoleExitTransitionAsync(true)",main);
    }

    [Fact]
    public void Rc4CoverAndFirstRestoreOrderingRemainIntact()
    {
        var main=Read("MainWindow.xaml.cs");
        var open=Slice(main,"private async void OpenConsoleShell()","private void StartConsoleStartupVibration()");
        Assert.True(open.IndexOf("await cover.WaitUntilPresentedAsync()",StringComparison.Ordinal)<open.IndexOf("consoleWindow.ShowBehindStartupIntro()",StringComparison.Ordinal));
        var complete=open.IndexOf("CompleteStartupIntroHandoffAsync",StringComparison.Ordinal);var close=open.IndexOf("cover.Close();cover=null",complete,StringComparison.Ordinal);Assert.True(complete>=0&&close>complete);
        var coordinator=Read("MainWindowCoordinator.cs");
        var show=Slice(coordinator,"private async Task ShowCoreAsync(bool showDesktop=true)","private async Task HideCoreAsync()");
        Assert.True(show.IndexOf("window.ShowInTaskbar=true",StringComparison.Ordinal)<show.LastIndexOf("window.Show()",StringComparison.Ordinal));
        Assert.True(show.LastIndexOf("window.Show()",StringComparison.Ordinal)<show.IndexOf("window.Activate()",StringComparison.Ordinal));
    }

    private static string Read(string file)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",file));
    private static string Slice(string source,string start,string end){var first=source.IndexOf(start,StringComparison.Ordinal);var last=source.IndexOf(end,first,StringComparison.Ordinal);Assert.True(first>=0&&last>first);return source[first..last];}
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory!.FullName;}
}
