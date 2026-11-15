using SynCore.App;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleTransitionLatencyV109Tests
{
    [Fact] public void StartupTransitionIsBriefAndNeverBlocksOnAmbientAudio()
    {
        Assert.InRange(ConsoleShellViewModel.StartupTransitionDuration,TimeSpan.Zero,TimeSpan.FromMilliseconds(500));
        var root=FindCodigo();var viewModel=File.ReadAllText(Path.Combine(root,"src","SynCore.App","ConsoleShellViewModel.cs"));
        Assert.Contains("_ = StartAmbientOnceAsync()",viewModel);Assert.Contains("transitionShown",viewModel);Assert.Contains("transitionHidden",viewModel);Assert.DoesNotContain("Task.Delay(1350)",viewModel);
    }

    [Fact] public void ConsoleLifecycleReportsLoadedRenderedAndUsableExactlyAsHighLevelTransitions()
    {
        var window=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App","ConsoleShellWindow.xaml.cs"));
        foreach(var marker in new[]{"ConsoleShellWindowLoaded","ConsoleShellWindowContentRendered","ConsoleShellUsable"})Assert.Contains(marker,window);
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}
}
