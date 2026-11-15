using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleStartupIntroV1011Tests
{
    [Fact] public void IntroUsesSeparatedProductionAssetsAndKeepsTheShellCovered()
    {
        var root=FindCodigo();var app=Path.Combine(root,"src","SynCore.App");var project=File.ReadAllText(Path.Combine(app,"SynCore.App.csproj"));var intro=File.ReadAllText(Path.Combine(app,"ConsoleStartupIntroWindow.xaml.cs"));var xaml=File.ReadAllText(Path.Combine(app,"ConsoleStartupIntroWindow.xaml"));var host=File.ReadAllText(Path.Combine(app,"ConsoleIntroVideoHost.cs"));
        Assert.True(File.Exists(Path.Combine(root,"Assets","Console","Startup","SynCore_startup_visual.mp4")));
        Assert.True(File.Exists(Path.Combine(root,"Assets","Console","Startup","GameSyncHub_digital_assembly_sfx.wav")));
        Assert.Contains("Startup\\*.mp4",project);Assert.Contains("Startup\\*.wav",project);
        Assert.Contains("SynCore_startup_visual.mp4",intro);Assert.Contains("GameSyncHub_digital_assembly_sfx.wav",intro);Assert.DoesNotContain("GameSyncHub_digital_assembly_visual.mp4",intro);Assert.DoesNotContain("GameSyncHub_startup_transition_final_visual.mp4",intro);
        Assert.Contains("ConsoleIntroVideoHost",xaml);Assert.DoesNotContain("Poster",xaml);Assert.DoesNotContain("BlackFrame",xaml);Assert.DoesNotContain("VideoView",xaml);Assert.DoesNotContain("BlackFrame.Visibility",intro);Assert.Contains("EndReached",intro);Assert.Contains("HwndHost",host);Assert.Contains("STATIC",host);Assert.Contains("ShowVideo",host);Assert.Contains("HideVideo",host);
        Assert.Contains("DispatcherPriority.Render",intro);Assert.Contains("diagnosticPrefix}VideoSource",intro);Assert.Contains("diagnosticPrefix}NativeEngineReady",intro);Assert.Contains("FallbackDuration,\"startupIntro\"",intro);Assert.Contains("Core.Initialize",intro);Assert.Contains("--no-snapshot-preview",intro);Assert.Contains("new LibVLC",intro);
    }

    [Fact] public void AutoControllerEntryPreparesTheShellBehindOneIntroAndRevealsOnlyAfterBothFinish()
    {
        var root=FindCodigo();var main=File.ReadAllText(Path.Combine(root,"src","SynCore.App","MainWindow.xaml.cs"));var shell=File.ReadAllText(Path.Combine(root,"src","SynCore.App","ConsoleShellWindow.xaml.cs"));var model=File.ReadAllText(Path.Combine(root,"src","SynCore.App","ConsoleShellViewModel.cs"));
        Assert.Contains("startupIntroRequested=true;Dispatcher.BeginInvoke(OpenConsoleShell,DispatcherPriority.Loaded)",string.Concat(main.Where(c=>!char.IsWhiteSpace(c))));Assert.DoesNotContain("startupIntroRequested=true;ViewModel.CurrentPage=\"Console\"",main);Assert.Contains("cover.Show()",main);Assert.DoesNotContain("cover.Show();cover.ClaimForeground()",main);Assert.Contains("consoleWindow.ShowBehindStartupIntro()",main);Assert.Contains("var ambient=consoleWindow.StartAmbientForStartupAsync()",main);Assert.Contains("_ = ObserveAmbientStartupAsync(ambient);var introPresented=await cover.WaitUntilPresentedAsync()",main);Assert.Contains("if(introPresented)Hide();consoleWindow.ShowBehindStartupIntro()",main);Assert.Contains("RevealAfterStartupIntro",main);Assert.Contains("startupIntroRunning",main);Assert.Contains("CancelStartupIntroOrExit",main);Assert.DoesNotContain("new ConsoleStartupIntroWindow(paths!){Owner=this}",main);
        Assert.Contains("Task WaitUntilUsableAsync()=>ready.Task",shell);Assert.Contains("ShowBehindStartupIntro",shell);Assert.Contains("CompleteStartupIntroHandoffAsync",shell);
        Assert.Contains("StartAmbientForStartupAsync",shell);Assert.Contains("StartAmbientOnceAsync",model);Assert.Contains("StartAmbientOnceAsync",model);Assert.Contains("if(source.IsLibraryLoading)await source.WaitForInitialLocalLibraryAsync()",model);
    }

    [Fact] public void IntroAlwaysCompletesAndCanBeCancelledWithoutBlockingTheHandoff()
    {
        var root=FindCodigo();var app=Path.Combine(root,"src","SynCore.App");var intro=File.ReadAllText(Path.Combine(app,"ConsoleStartupIntroWindow.xaml.cs"));var shell=File.ReadAllText(Path.Combine(app,"ConsoleShellWindow.xaml.cs"));var main=File.ReadAllText(Path.Combine(app,"MainWindow.xaml.cs"));var startup=File.ReadAllText(Path.Combine(app,"App.xaml.cs"));
        Assert.Contains("StandardVisual,StandardSfx,120,2200",intro);Assert.Contains("FallbackDuration",intro);Assert.Contains("Task.Delay(fallbackDuration)",intro);Assert.Contains("diagnosticPrefix}FallbackElapsed",intro);Assert.Contains("Dispatcher.BeginInvoke(FinishCompleted",intro);Assert.Contains("public void Cancel()",intro);Assert.Contains("WasCancelled=true",intro);Assert.Contains("rewindToFirstUsefulFrame=True",intro);Assert.Contains("FirstVideoFrameVerified",intro);Assert.Contains("_=WatchDisplayedFrameAsync()",intro);Assert.Contains("ConfigureAwait(false)",intro);Assert.Contains("Statistics.DisplayedPictures",intro);Assert.DoesNotContain("TakeSnapshot",intro);Assert.DoesNotContain("SnapshotTaken",intro);Assert.DoesNotContain("frame-ready",intro);Assert.DoesNotContain("prerollPaused",intro);Assert.Contains("WaitUntilPresentedAsync",intro);Assert.Contains("PrepareOffscreenSurface",intro);Assert.Contains("AttachThreadInput",intro);Assert.Contains("RevealBufferedVideo",intro);Assert.Contains("BringWindowToTop(handle)",intro);Assert.Contains("SetForegroundWindow(handle)",intro);Assert.Contains("VideoHwndVisible",intro);Assert.Contains("VideoHwndHidden",intro);
        Assert.Contains("ConsoleStartupMediaEngine.WarmAsync(paths)",startup);Assert.Contains("var warm=ConsoleStartupMediaEngine.WarmAsync(paths)",intro);Assert.Contains("Task.WhenAny(warm,ended.Task",intro);Assert.Contains("ContextIdle",shell);Assert.Contains("RevealAfterStartupIntroAsync",shell);Assert.Contains("CompleteStartupIntroHandoffAsync",shell);Assert.Contains("BringToForeground",shell);Assert.Contains("SetForegroundWindow",shell);Assert.Contains("await cover.ReleasePlaybackAsync();cover.Close()",main);Assert.Contains("ReleasePlaybackAsync",intro);Assert.Contains("playbackDetachedBeforeWindowClose=True",intro);Assert.Contains("player.Hwnd=Visual.VideoHandle",intro);Assert.Contains("currentPlayer.Hwnd=IntPtr.Zero",intro);Assert.Contains("static LibVLC? engine",intro);
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}
}
