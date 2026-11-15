using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleLaunchTransitionV0532Tests
{
    [Fact]
    public void TransitionUsesThemeRealArtworkAndIndeterminateAnimation()
    {
        var xaml=Read("src","SynCore.App","ConsoleShellWindow.xaml");
        var transition=xaml[xaml.IndexOf("LaunchTransitionOverlay",StringComparison.Ordinal)..xaml.IndexOf("ConsoleUpdateOverlay",StringComparison.Ordinal)];
        Assert.Contains("ConsoleVisualBackgroundBrush",transition);Assert.Contains("LaunchTransitionBackground",transition);Assert.Contains("LaunchExperienceView",transition);
        var presentation=Read("src","SynCore.App","LaunchExperienceView.xaml");
        Assert.Contains("x:Name=\"Artwork\" Stretch=\"Uniform\"",presentation);Assert.Contains("x:Name=\"Spinner\"",presentation);
        var progress=System.Xml.Linq.XDocument.Parse(presentation).Descendants().Single(node=>node.Name.LocalName=="ProgressBar");Assert.Equal("True",progress.Attribute("IsIndeterminate")?.Value);Assert.Null(progress.Attribute("Value"));
        var source=Read("src","SynCore.App","ConsoleShellWindow.xaml.cs");Assert.Contains("ResumeLaunchTransitionAnimation",source);Assert.Contains("RepeatBehavior.Forever",Read("src","SynCore.App","LaunchExperienceView.xaml.cs"));
    }

    [Fact]
    public void ConsoleRemainsVisibleBehindRealWindowWithoutForcingFocus()
    {
        var console=Read("src","SynCore.App","ConsoleShellWindow.xaml.cs");var main=Read("src","SynCore.App","MainWindow.xaml.cs");
        Assert.Contains("ShowLaunchTransition(item)",console);Assert.Contains("Dispatcher.Yield(DispatcherPriority.Render)",console);Assert.Contains("play(item)",console);Assert.Contains("if(await gameWindowActivation.ActivateAsync",console);
        Assert.Contains("HideLaunchTransition(retainPresentation:true);Topmost=false;",console);Assert.Contains("activateWindow:false",console);Assert.DoesNotContain("else Hide();",console);Assert.DoesNotContain("ShowReturnTransitionAsync",console);Assert.DoesNotContain("}consoleOwner?.Hide();var result=",main);
    }

    [Fact]
    public async Task ImmediateAndDelayedWindowsEndOnlyAfterRealActivation()
    {
        var platform=new FakePlatform();platform.Windows[8]=[new((nint)80,8,false,1920L*1080)];
        var immediate=new GameWindowActivationService(platform,2,TimeSpan.Zero);Assert.True(await immediate.ActivateAsync(()=>8));
        platform.Foreground=-1;var reads=0;var delayed=new GameWindowActivationService(platform,8,TimeSpan.Zero);
        Assert.True(await delayed.ActivateAsync(()=>++reads<4?null:8));Assert.True(reads>=4);Assert.Equal(8,platform.Foreground);
    }

    [Fact]
    public async Task MissingWindowUsesBoundedTimeoutWithoutStoppingAProcess()
    {
        var platform=new FakePlatform();var service=new GameWindowActivationService(platform,5,TimeSpan.Zero);
        Assert.False(await service.ActivateAsync(()=>42));Assert.Equal(5,platform.FindCalls);Assert.Empty(platform.Activated);
        var source=Read("src","SynCore.App","ConsoleShellWindow.xaml.cs");Assert.Contains("HandleWindowActivationTimeoutAsync",source);Assert.Contains("El proceso de lanzamiento terminó sin crear una ventana válida",source);
    }

    [Fact]
    public void FailureAndReturnPathsAlwaysRemoveTransition()
    {
        var source=Read("src","SynCore.App","ConsoleShellWindow.xaml.cs");
        Assert.Contains("RestoreFailedConsoleLaunchAsync",source);Assert.Contains("HideLaunchTransition();HideExitOverlay()",source);
        Assert.Contains("gameReturn.TryComplete",source);Assert.Contains("RestoreConsoleAfterGameAsync",source);Assert.Contains("viewModel.RestoreAfterGameAsync",source);
    }

    [Fact]
    public void TransitionIsResolutionIndependentAndDoesNotUseWindowsHacks()
    {
        var xaml=Read("src","SynCore.App","ConsoleShellWindow.xaml");var fullscreen=Read("src","SynCore.App","ConsoleFullscreenWindow.cs");var focus=Read("src","SynCore.App","Services","GameWindowActivationService.cs");
        Assert.DoesNotContain("WindowState=\"Maximized\"",xaml);Assert.Contains("GetMonitorInfo",fullscreen);Assert.Contains("info.Monitor",fullscreen);Assert.DoesNotContain("1920",xaml[xaml.IndexOf("LaunchTransitionOverlay",StringComparison.Ordinal)..xaml.IndexOf("ExitConsoleOverlay",StringComparison.Ordinal)]);
        Assert.Contains("SetWindowPos(window,renderer,0,0,0,0,0x0001|0x0002|0x0010)",focus);
        foreach(var forbidden in new[]{"explorer.exe","SHAppBarMessage","ChangeDisplaySettings"})Assert.DoesNotContain(forbidden,focus,StringComparison.OrdinalIgnoreCase);
    }

    private static string Read(params string[] parts)=>File.ReadAllText(Path.Combine([FindCodigo(),..parts]));
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory!.FullName;}
    private sealed class FakePlatform:IGameWindowPlatform
    {
        public int Foreground { get; set; }=-1;public int FindCalls { get; private set; }public Dictionary<int,IReadOnlyList<GameWindowCandidate>> Windows { get; }=[];public List<GameWindowCandidate> Activated { get; }=[];
        public bool IsForegroundProcess(int processId)=>Foreground==processId;
        public IReadOnlyList<GameWindowCandidate> FindWindows(int processId){FindCalls++;return Windows.GetValueOrDefault(processId,[]);}
        public void Activate(GameWindowCandidate window){Activated.Add(window);Foreground=window.ProcessId;}
    }
}
