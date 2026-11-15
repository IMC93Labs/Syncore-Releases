using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleStartupIntroV1015Rc30Tests
{
    [Fact] public void SynCoreIntroUsesDedicatedNormalAndReducedAssets()
    {
        var root=FindCodigo();var startup=Path.Combine(root,"Assets","Console","Startup");var intro=Read("ConsoleStartupIntroWindow.xaml.cs");
        foreach(var name in new[]{"SynCore_startup_visual.mp4","GameSyncHub_digital_assembly_sfx.wav","SynCore_startup_reduced_visual.mp4","GameSyncHub_digital_assembly_reduced_sfx.wav"})
        {
            var path=Path.Combine(startup,name);Assert.True(File.Exists(path),name);Assert.True(new FileInfo(path).Length>8_000,name);
        }
        Assert.Contains("StandardVisual,StandardSfx,120,2200",intro);Assert.Contains("ReducedVisual,ReducedSfx,40,700",intro);Assert.Contains("preferences.ReduceAnimations",intro);
        Assert.DoesNotContain("GameSyncHub_digital_assembly_visual.mp4",intro);Assert.DoesNotContain("GameSyncHub_digital_assembly_reduced_visual.mp4",intro);
    }

    [Fact] public void IntroSoundUsesTheExistingInterfacePreferences()
    {
        var intro=Read("ConsoleStartupIntroWindow.xaml.cs");var main=Read("MainWindow.xaml.cs");
        Assert.Contains("preferences.InterfaceSounds?Math.Clamp(preferences.InterfaceVolume,0,100)/100f:0",intro);
        Assert.Contains("sfxVolume<=0?null:ConsoleStartupMedia.Extract",intro);Assert.Contains("StartSfx();RevealBufferedVideo()",intro);Assert.Contains("Volume=sfxVolume",intro);Assert.DoesNotContain("Volume=.82f",intro);
        Assert.Contains("new ConsoleStartupIntroWindow(paths!,consoleShell.Preferences,targetMonitorBounds)",main);
    }

    [Fact] public void ExistingCoveredHandoffAndSinglePlaybackLifecycleRemainIntact()
    {
        var intro=Read("ConsoleStartupIntroWindow.xaml.cs");var main=Read("MainWindow.xaml.cs");
        Assert.Contains("if(started){await ended.Task;return;}",intro);Assert.Contains("Task.WhenAny(ended.Task,Task.Delay(fallbackDuration))",intro);
        Assert.Contains("consoleWindow.ShowBehindStartupIntro()",main);Assert.Contains("await consoleWindow.WaitForPresentedFrameAsync();await cover.CrossfadeToShellAsync();await cover.ReleasePlaybackAsync();cover.Close()",main);
        Assert.Contains("if(startupIntroRunning)return",main);Assert.Contains("finally{startupIntroWindow=null;activeStartupIntroRequiresController=false;startupIntroRunning=false",main);
    }

    private static string Read(string name)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",name));
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}
}
