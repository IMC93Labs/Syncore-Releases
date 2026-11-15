using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class StartupExperienceV1012Tests
{
    [Fact]
    public async Task XboxStartupPatternUsesExactPulsesPauseAndAlwaysStops()
    {
        var states=new List<(uint Slot,ushort Left,ushort Right)>();var waits=new List<TimeSpan>();
        var pattern=new XInputStartupVibrationPattern((slot,left,right)=>{states.Add((slot,left,right));return 0;},(duration,_)=>{waits.Add(duration);return false;});

        await pattern.PlayAsync(2,CancellationToken.None);

        Assert.Equal([XInputStartupVibrationPattern.FirstPulse,XInputStartupVibrationPattern.Pause,XInputStartupVibrationPattern.SecondPulse],waits);
        Assert.Equal(TimeSpan.FromMilliseconds(400),XInputStartupVibrationPattern.FirstPulse);Assert.Equal(TimeSpan.FromMilliseconds(60),XInputStartupVibrationPattern.Pause);Assert.Equal(TimeSpan.FromMilliseconds(850),XInputStartupVibrationPattern.SecondPulse);
        Assert.Equal([(2u,XInputStartupVibrationPattern.FirstLeft,XInputStartupVibrationPattern.FirstRight),(2u,(ushort)0,(ushort)0),(2u,XInputStartupVibrationPattern.SecondLeft,XInputStartupVibrationPattern.SecondRight),(2u,(ushort)0,(ushort)0)],states);
        Assert.Equal((ushort)36044,XInputStartupVibrationPattern.FirstLeft);Assert.Equal((ushort)13107,XInputStartupVibrationPattern.FirstRight);
        Assert.Equal((ushort)45875,XInputStartupVibrationPattern.SecondLeft);Assert.Equal((ushort)19661,XInputStartupVibrationPattern.SecondRight);
    }

    [Fact]
    public async Task CancellationDuringVibrationStopsTheSameController()
    {
        var states=new List<(uint Slot,ushort Left,ushort Right)>();using var cancellation=new CancellationTokenSource();
        var pattern=new XInputStartupVibrationPattern((slot,left,right)=>{states.Add((slot,left,right));return 0;},(_,_)=>{cancellation.Cancel();return true;});

        await pattern.PlayAsync(3,cancellation.Token);

        Assert.Equal((3u,(ushort)0,(ushort)0),states[^1]);Assert.All(states,value=>Assert.Equal(3u,value.Slot));
    }

    [Fact]
    public async Task TransientXInputReadinessDoesNotShortenTheRequestedPulse()
    {
        var results=new Queue<uint>([1167,1167,0,0,0,0]);var states=new List<(ushort Left,ushort Right)>();var waits=new List<TimeSpan>();
        var pattern=new XInputStartupVibrationPattern((_,left,right)=>{states.Add((left,right));return results.Dequeue();},(duration,_)=>{waits.Add(duration);return false;});

        await pattern.PlayAsync(0,CancellationToken.None);

        Assert.Equal([XInputStartupVibrationPattern.CommandRetry,XInputStartupVibrationPattern.CommandRetry,XInputStartupVibrationPattern.FirstPulse,XInputStartupVibrationPattern.Pause,XInputStartupVibrationPattern.SecondPulse],waits);
        Assert.Equal(3,states.Count(value=>value==(XInputStartupVibrationPattern.FirstLeft,XInputStartupVibrationPattern.FirstRight)));
        Assert.Equal((ushort)0,states[^1].Left);Assert.Equal((ushort)0,states[^1].Right);
    }

    [Fact]
    public async Task VibrationTimingRunsOnOneDedicatedWorkerInsteadOfTheBusyUiOrThreadPool()
    {
        var caller=Environment.CurrentManagedThreadId;var workers=new List<int>();
        var pattern=new XInputStartupVibrationPattern((_,_,_)=>{workers.Add(Environment.CurrentManagedThreadId);return 0;},(_,_)=>false);

        await pattern.PlayAsync(0,CancellationToken.None);

        Assert.NotEmpty(workers);Assert.All(workers,value=>Assert.NotEqual(caller,value));Assert.Single(workers.Distinct());
    }

    [Fact]
    public async Task StartupUpdateCheckRunsOnceAndUsesExistingUpdater()
    {
        var updater=new FakeUpdater{Result=UpdateCheckResult.None("Actual")};var coordinator=new StartupUpdateCheckCoordinator(updater);

        var first=await coordinator.CheckOnceAsync();var second=await coordinator.CheckOnceAsync();

        Assert.NotNull(first);Assert.Same(first,second);Assert.Equal(1,updater.CheckCalls);Assert.False(updater.LastManual);
    }

    [Fact]
    public async Task LegacyDisabledPreferenceDoesNotDisableTheRequiredStartupCheck()
    {
        var updater=new FakeUpdater();var coordinator=new StartupUpdateCheckCoordinator(updater);

        Assert.NotNull(await coordinator.CheckOnceAsync());Assert.Equal(1,updater.CheckCalls);
    }

    [Fact]
    public void UpdatePromptWaitsForVisibleDesktopLibraryAndIsHandledOnlyOnce()
    {
        var manifest=new UpdateManifest(1,"1.0.14","stable","GameSyncHub.exe",new string('A',64),DateTimeOffset.UtcNow,"1.0.0",NotesEn:"News",NotesEs:"Novedades");var update=UpdateCheckResult.Available(manifest,new("https://example.test/GameSyncHub.exe"),new("https://example.test/v1.0.14"),"Novedades");var coordinator=new StartupUpdatePromptCoordinator();coordinator.Queue(update);
        Assert.False(coordinator.TryTake(false,true,false,out _));Assert.False(coordinator.TryTake(true,false,false,out _));Assert.False(coordinator.TryTake(true,true,true,out _));
        Assert.True(coordinator.TryTake(true,true,false,out var ready));Assert.Same(update,ready);Assert.False(coordinator.TryTake(true,true,false,out _));
    }

    [Fact]
    public void MoreLaterIsPerExecutionAndNextExecutionCanPromptAgain()
    {
        var manifest=new UpdateManifest(1,"1.0.14","stable","GameSyncHub.exe",new string('A',64),DateTimeOffset.UtcNow,"1.0.0");var update=UpdateCheckResult.Available(manifest,new("https://example.test/GameSyncHub.exe"),new("https://example.test/v1.0.14"),null);
        var firstRun=new StartupUpdatePromptCoordinator();firstRun.Queue(update);Assert.True(firstRun.TryTake(true,true,false,out _));firstRun.Queue(update);Assert.False(firstRun.TryTake(true,true,false,out _));
        var nextRun=new StartupUpdatePromptCoordinator();nextRun.Queue(update);Assert.True(nextRun.TryTake(true,true,false,out _));
    }

    [Fact]
    public async Task InitialLibraryRefreshIsSharedByAllStartupCallers()
    {
        var coordinator=new StartupRefreshCoordinator();var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var calls=0;
        async Task Refresh(){Interlocked.Increment(ref calls);entered.TrySetResult();await release.Task;}

        var constructor=coordinator.RunOnceAsync(Refresh);await entered.Task;var app=coordinator.RunOnceAsync(Refresh);var loaded=coordinator.RunOnceAsync(Refresh);release.TrySetResult();await Task.WhenAll(constructor,app,loaded);

        Assert.Equal(1,calls);Assert.Same(constructor,app);Assert.Same(app,loaded);
    }

    [Fact]
    public void RepeatingCurrentPageDoesNotInvalidateTheWholeLayout()
    {
        var viewModel=new SynCore.App.MainViewModel(true);var changes=0;viewModel.PropertyChanged+=(_,_)=>changes++;
        viewModel.CurrentPage="Library";Assert.Equal(0,changes);
        viewModel.CurrentPage="Settings";Assert.True(changes>0);var afterChange=changes;
        viewModel.CurrentPage="Settings";Assert.Equal(afterChange,changes);
    }

    [Fact]
    public void StartupVibrationIsSequencedAfterNativeVideoAcceptsPlayback()
    {
        var root=FindCodigo();var main=File.ReadAllText(Path.Combine(root,"src","SynCore.App","MainWindow.xaml.cs"));var intro=File.ReadAllText(Path.Combine(root,"src","SynCore.App","ConsoleStartupIntroWindow.xaml.cs"));
        Assert.Contains("StartVibrationWithIntroAsync(cover)",main);Assert.DoesNotContain("ControllerConfirmed\");StartConsoleStartupVibration()",main);
        Assert.Contains("WaitUntilPlaybackStartedAsync",intro);Assert.Contains("playbackStarted.TrySetResult(accepted)",intro);Assert.Contains("Task.WhenAny(warm,ended.Task",intro);
    }

    [Fact]
    public void SingleFileKeepsManagedAndNativeLibVlcInTheSameExtractedTree()
    {
        var project=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App","SynCore.App.csproj"));
        Assert.Contains("<PublishSingleFile>true</PublishSingleFile>",project);
        Assert.Contains("<IncludeNativeLibrariesForSelfExtract>true</IncludeNativeLibrariesForSelfExtract>",project);
        Assert.Contains("<IncludeAllContentForSelfExtract>true</IncludeAllContentForSelfExtract>",project);
    }

    [Fact]
    public void WinMmReadsPositionOnlyAfterCapabilitiesProveAUsableController()
    {
        Assert.False(WindowsGamepadInputProvider.ShouldPollWinMmPosition(1,"Fantasma",12,4,0,65535,0,65535));
        Assert.False(WindowsGamepadInputProvider.ShouldPollWinMmPosition(0,"Controla. Microsoft PC-joystick",0,0,0,0,0,0));
        Assert.False(WindowsGamepadInputProvider.ShouldPollWinMmPosition(0,"Bluetooth Radio Adapter",12,4,0,65535,0,65535));
        Assert.True(WindowsGamepadInputProvider.ShouldPollWinMmPosition(0,"Mando HID válido",12,4,0,65535,0,65535));
    }

    [Fact]
    public void ControllerDisconnectPlaysEmbeddedExitVideoBeforeReturningToTray()
    {
        var root=FindCodigo();var main=File.ReadAllText(Path.Combine(root,"src","SynCore.App","MainWindow.xaml.cs"));var shell=File.ReadAllText(Path.Combine(root,"src","SynCore.App","ConsoleShellWindow.xaml.cs"));var intro=File.ReadAllText(Path.Combine(root,"src","SynCore.App","ConsoleStartupIntroWindow.xaml.cs"));var asset=Path.Combine(root,"Assets","Console","Startup","GameSyncHub_console_exit_simple_v2.mp4");
        Assert.True(File.Exists(asset));Assert.Equal(9735,new FileInfo(asset).Length);Assert.Contains("ConsoleStartupIntroWindow.CreateExit(paths!,consoleWindow.TargetMonitorBounds)",main);Assert.Contains("await exitCover.PlayAsync();if(consoleWindow is {IsLoaded:true}){consoleWindow.Opacity=0;await consoleWindow.ReturnToTrayAsync();}",main);Assert.Contains("action=hide-to-tray-before-audio-cleanup\");Hide();minimizeToTray()",shell);Assert.Contains("GameSyncHub_console_exit_simple_v2.mp4",intro);Assert.Contains("null,0,700,TimeSpan.FromMilliseconds(1700)",intro);
    }

    private sealed class FakeUpdater:IPublicReleaseUpdater
    {
        public int CheckCalls{get;private set;}public bool LastManual{get;private set;}public UpdateCheckResult Result{get;set;}=UpdateCheckResult.None("Sin actualización");
        public Task<UpdateCheckResult> CheckAsync(bool manual,CancellationToken ct=default){CheckCalls++;LastManual=manual;return Task.FromResult(Result);}
        public Task<UpdateDownloadResult> DownloadAsync(UpdateCheckResult update,IProgress<double?>? progress=null,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<UpdateInstallResult> PrepareInstallAsync(UpdateDownloadResult download,Func<bool> isSafeToClose,CancellationToken ct=default)=>throw new NotSupportedException();
    }
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
