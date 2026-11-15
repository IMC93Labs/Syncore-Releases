using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleStartupIntroV1015Rc31Tests
{
    [Fact] public void CompletedLogoCrossfadesOnlyAfterTheShellHasAPresentedFrame()
    {
        var main=Read("MainWindow.xaml.cs");var intro=Read("ConsoleStartupIntroWindow.xaml.cs");
        var frame=main.IndexOf("await consoleWindow.WaitForPresentedFrameAsync()",StringComparison.Ordinal);var fade=main.IndexOf("await cover.CrossfadeToShellAsync()",StringComparison.Ordinal);var release=main.IndexOf("await cover.ReleasePlaybackAsync()",fade,StringComparison.Ordinal);
        Assert.True(frame>=0&&fade>frame&&release>fade);Assert.Contains("TimeSpan.FromMilliseconds(180)",intro);Assert.Contains("EasingMode.EaseOut",intro);Assert.Contains("FillBehavior=FillBehavior.HoldEnd",intro);
    }

    [Fact] public void IntroAndNativeVideoSurfaceHideTheWindowsCursorWithoutGlobalState()
    {
        var xaml=Read("ConsoleStartupIntroWindow.xaml");var host=Read("ConsoleIntroVideoHost.cs");
        Assert.Contains("Cursor=\"None\"",xaml);Assert.Contains("WmSetCursor=0x0020",host);Assert.Contains("SetCursor(IntPtr.Zero)",host);Assert.DoesNotContain("ShowCursor",host);
    }

    [Fact] public void ReducedIntroRemainsStaticAndUsesTheSameFinalHandoff()
    {
        var intro=Read("ConsoleStartupIntroWindow.xaml.cs");
        Assert.Contains("ReducedVisual,ReducedSfx,40,700",intro);Assert.Contains("preferences.ReduceAnimations",intro);Assert.Equal(1,intro.Split("CrossfadeToShellAsync()",StringSplitOptions.None).Length-1);
    }

    private static string Read(string name)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",name));
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}
}
