using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleStartupHandoffV1013Rc7Tests
{
    [Fact]
    public void ShellEntryInitializationIsSingleFlightForAudioAndWindowLoaded()
    {
        var model=Read("ConsoleShellViewModel.cs");
        Assert.Contains("private Task? entryInitialization,ambientStartup",model);
        Assert.Contains("private Task InitializeForEntryAsync()=>entryInitialization??=InitializeEntryCoreAsync()",model);
        Assert.DoesNotContain("startupGate",model);
    }

    [Fact]
    public void AmbientPrestartAndWindowEntryAwaitTheSameInitialization()
    {
        var model=Read("ConsoleShellViewModel.cs");
        var enter=Slice(model,"public async Task EnterAsync()","internal async Task StartAmbientForStartupAsync()");
        var ambient=Slice(model,"internal async Task StartAmbientForStartupAsync()","private Task StartAmbientOnceAsync()");
        Assert.Contains("await InitializeForEntryAsync()",enter);
        Assert.Contains("await InitializeForEntryAsync()",ambient);
        Assert.Equal(1,Count(model,"await shell.EnterAsync()"));
    }

    [Fact]
    public void OptionalAmbientStartupNeverBlocksTheVisualHandoff()
    {
        var main=Read("MainWindow.xaml.cs");
        var open=Slice(main,"private async void OpenConsoleShell()","private static async Task ObserveAmbientStartupAsync");
        var ready=open.IndexOf("await shellReady",StringComparison.Ordinal);
        var reveal=open.IndexOf("RevealAfterStartupIntroAsync",ready,StringComparison.Ordinal);
        var complete=open.IndexOf("CompleteStartupIntroHandoffAsync",reveal,StringComparison.Ordinal);
        var presented=open.IndexOf("WaitForPresentedFrameAsync",complete,StringComparison.Ordinal);
        var crossfade=open.IndexOf("await cover.CrossfadeToShellAsync()",presented,StringComparison.Ordinal);
        var release=open.IndexOf("await cover.ReleasePlaybackAsync()",crossfade,StringComparison.Ordinal);
        var close=open.IndexOf("cover.Close();cover=null",release,StringComparison.Ordinal);
        Assert.True(ready>=0&&reveal>ready&&complete>reveal&&presented>complete&&crossfade>presented&&release>crossfade&&close>release);
        Assert.DoesNotContain("ReleaseStartupTopmost",open);
        Assert.DoesNotContain("await ambient",open);
        Assert.Contains("ObserveAmbientStartupAsync(ambient)",open);
    }

    [Fact]
    public void ManualAndControllerEntryStillUseTheSameCoveredShellPath()
    {
        var main=Read("MainWindow.xaml.cs");
        Assert.Contains("startupIntroRequiresController=false;startupIntroRequested=true",main);
        Assert.Contains("startupIntroRequiresController=true;startupIntroRequested=true",main);
        Assert.Contains("consoleWindow.ShowBehindStartupIntro()",main);
        Assert.Contains("requestExitTransition()",Read("ConsoleShellWindow.xaml.cs"));
    }

    [Fact]
    public void NativePlayerShutdownCannotBlockTheUiHandoff()
    {
        var intro=Read("ConsoleStartupIntroWindow.xaml.cs");
        var release=Slice(intro,"internal Task ReleasePlaybackAsync()","private void Window_Closed");
        Assert.Contains("Dispatcher.CheckAccess()",release);
        Assert.True(release.IndexOf("currentPlayer.Hwnd=IntPtr.Zero",StringComparison.Ordinal)<release.IndexOf("DisposePlaybackAsync(currentPlayer,currentMedia)",StringComparison.Ordinal));
        Assert.DoesNotContain("currentPlayer.Stop()",release[..release.IndexOf("private static Task DisposePlaybackAsync",StringComparison.Ordinal)]);
        Assert.Contains("Task.Run(()=>{try{currentPlayer?.Stop();}",release);
    }

    private static int Count(string source,string value)=>(source.Length-source.Replace(value,"",StringComparison.Ordinal).Length)/value.Length;
    private static string Read(string file)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",file));
    private static string Slice(string source,string start,string end){var first=source.IndexOf(start,StringComparison.Ordinal);var last=source.IndexOf(end,first,StringComparison.Ordinal);Assert.True(first>=0&&last>first);return source[first..last];}
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory!.FullName;}
}
