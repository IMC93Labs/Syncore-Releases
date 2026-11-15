using System.Windows;
using System.Windows.Threading;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class StartupRestoreUpdaterRc6Tests
{
    [Fact]
    public void SecondaryActivationExitsBeforeStartingNativeMediaWarmup()
    {
        var directory=new DirectoryInfo(AppContext.BaseDirectory);
        while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;
        var source=File.ReadAllText(Path.Combine(directory!.FullName,"src","SynCore.App","App.xaml.cs"));
        var activationExit=source.IndexOf("Shutdown(delivered?0:2);return;",StringComparison.Ordinal);
        Assert.True(activationExit>=0);
        Assert.True(source.IndexOf("ConsoleStartupMediaEngine.WarmAsync(paths)",StringComparison.Ordinal)>activationExit);
        var firstFrame=source.IndexOf("await provider.GetRequiredService<MainViewModel>().WaitForFirstFrameAsync()",StringComparison.Ordinal);
        Assert.True(firstFrame>0);
        Assert.True(source.IndexOf("new AgentUiHost(",StringComparison.Ordinal)>firstFrame);
        Assert.True(source.IndexOf("agentTask=agent.RunAsync(",StringComparison.Ordinal)>firstFrame);
    }

    [Fact]
    public async Task BackgroundResultIsSharedWhilePendingAndAfterCompletion()
    {
        var updater=new GatedUpdater();var coordinator=new StartupUpdateCheckCoordinator(updater);
        var first=coordinator.CheckOnceAsync();await updater.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second=coordinator.CheckOnceAsync();Assert.Same(first,second);Assert.False(first.IsCompleted);
        var result=UpdateCheckResult.None("Ya tienes la última versión disponible.");updater.Result.SetResult(result);
        Assert.Same(result,await first);Assert.Same(result,await coordinator.CheckOnceAsync());Assert.Equal(1,updater.Calls);
    }

    [Fact]
    public async Task AvailableResultWaitsForLibraryAndIsPresentedOnce()
    {
        var updater=new GatedUpdater();var coordinator=new StartupUpdateCheckCoordinator(updater);var prompt=new StartupUpdatePromptCoordinator();
        var check=coordinator.CheckOnceAsync();var result=Available();updater.Result.SetResult(result);prompt.Queue(await check);
        Assert.False(prompt.TryTake(false,true,false,out _));Assert.False(prompt.TryTake(true,false,false,out _));
        Assert.True(prompt.TryTake(true,true,false,out var shown));Assert.Same(result,shown);
        prompt.Queue(await coordinator.CheckOnceAsync());Assert.False(prompt.TryTake(true,true,false,out _));
        Assert.False(prompt.TryTakeForConsole(true,false,out _));Assert.Equal(1,updater.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AboutConsumesBackgroundStateAndNavigationDoesNotSearch(bool available)
    {
        var updater=new GatedUpdater();var viewModel=new MainViewModel(true,validationUpdater:updater);
        var check=viewModel.CheckForUpdatesAtStartupAsync();await updater.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        viewModel.CurrentPage="About";Assert.True(viewModel.IsUpdateBusy);Assert.False(check.IsCompleted);
        var result=available?Available():UpdateCheckResult.None("Ya tienes la última versión disponible.");updater.Result.SetResult(result);
        Assert.Same(result,await check);Assert.False(viewModel.IsUpdateBusy);Assert.Equal(available,viewModel.UpdateAvailable);
        Assert.Contains(available?"1.2.0":"última versión disponible",viewModel.UpdateStatus);
        viewModel.CurrentPage="Library";viewModel.CurrentPage="About";
        Assert.Same(check,viewModel.CheckForUpdatesAtStartupAsync());Assert.Equal(1,updater.Calls);
        Assert.Equal(available?result:null,viewModel.PreparedUpdateForConsole);
        Assert.Same(result,await viewModel.CheckUpdatesFromConsoleAsync());Assert.Equal(2,updater.Calls);
        if(!available){var prompt=new StartupUpdatePromptCoordinator();prompt.Queue(result);Assert.False(prompt.TryTake(true,true,false,out _));}
    }

    // Runs inside the suite's existing WPF Application: WPF allows only one per test process.
    internal static async Task VerifyWindowLifecycleAsync()
    {
        var pending=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var viewModel=new MainViewModel(true,validationInitialization:pending.Task);
        var settings=new MemorySettings();var paths=new AppPaths(true,Path.Combine(Path.GetTempPath(),"GSH-RC6-"+Guid.NewGuid().ToString("N")));
        using var instances=new ApplicationInstanceCoordinator(paths);
        var background=new BackgroundPreferencesService(settings,new FakeAutoStartManager(paths));
        var factory=new WindowFactory(()=>new MainWindow(viewModel,true));
        var coordinator=new MainWindowCoordinator(factory,instances,background,new WindowPlacementService(settings),new ShellSessionStateCoordinator());
        var original=Application.Current.MainWindow;
        try
        {
            await coordinator.ShowOrActivateAsync().WaitAsync(TimeSpan.FromSeconds(5));
            var main=coordinator.Current!;await viewModel.WaitForFirstFrameAsync().WaitAsync(TimeSpan.FromSeconds(5));
            await main.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Input);
            Assert.True(main.IsVisible&&main.IsEnabled);Assert.False(pending.Task.IsCompleted);Assert.Equal(1,factory.Calls);
            await coordinator.HideAsync();Assert.False(main.IsVisible);
            await coordinator.HandleTrayLeftClickAsync();Assert.Same(main,coordinator.Current);Assert.True(main.IsVisible);
            // Queue minimize-to-tray, then restore before the idle callback gets its turn.
            await coordinator.MinimizeAsync();await coordinator.HandleTrayLeftClickAsync();
            await main.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            Assert.True(main.IsVisible);Assert.NotEqual(WindowState.Minimized,main.WindowState);
            await Task.WhenAll(coordinator.ShowOrActivateAsync(),coordinator.ShowOrActivateAsync());
            Assert.Same(main,coordinator.Current);Assert.Equal(1,factory.Calls);
        }
        finally
        {
            pending.TrySetResult();await coordinator.CloseUiAsync();Application.Current.MainWindow=original;
            if(Directory.Exists(paths.Root))Directory.Delete(paths.Root,true);
        }
    }

    private static UpdateCheckResult Available()=>UpdateCheckResult.Available(new(1,"1.2.0","stable","GameSyncHub.exe",new string('A',64),DateTimeOffset.UtcNow,"1.0.0"),new("https://example.test/GameSyncHub.exe"),new("https://example.test/release"),"Notas");
    private sealed class GatedUpdater:IPublicReleaseUpdater
    {
        public int Calls;public TaskCompletionSource Entered{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<UpdateCheckResult> Result{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<UpdateCheckResult> CheckAsync(bool manual,CancellationToken ct=default){Interlocked.Increment(ref Calls);Entered.TrySetResult();return Result.Task;}
        public Task<UpdateDownloadResult> DownloadAsync(UpdateCheckResult update,IProgress<double?>? progress=null,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<UpdateInstallResult> PrepareInstallAsync(UpdateDownloadResult download,Func<bool> isSafeToClose,CancellationToken ct=default)=>throw new NotSupportedException();
    }
    private sealed class MemorySettings:ISettingsRepository
    {
        private readonly Dictionary<string,string> values=[];
        public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));
        public Task SetAsync(string key,string value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}
    }
    private sealed class WindowFactory(Func<MainWindow> create):IServiceProvider
    {
        public int Calls{get;private set;}
        public object? GetService(Type type){if(type!=typeof(MainWindow))return null;Calls++;return create();}
    }
}
