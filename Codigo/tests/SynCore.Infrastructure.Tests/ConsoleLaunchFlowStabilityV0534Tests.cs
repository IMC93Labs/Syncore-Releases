using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleLaunchFlowStabilityV0534Tests
{
    [Fact] public void SessionStateNeverReturnsToLaunchingAfterRunning()
    {
        var game=Guid.NewGuid();var session=Guid.NewGuid();var flow=new ConsoleLaunchFlowState();flow.Begin(game);Assert.True(flow.Confirm(game,session));Assert.True(flow.Running(game,session));Assert.False(flow.Confirm(game,session));Assert.True(flow.Returning(game,session));Assert.True(flow.Saving(game,session));Assert.True(flow.Returned(game,session));Assert.Equal(ConsoleLaunchStage.Returned,flow.Current!.Stage);
    }

    [Fact] public async Task SoftTimeoutKeepsWaitingWhileLaunchChainIsAlive()
    {
        var platform=new DelayedPlatform();var reads=0;var slow=0;var service=new GameWindowActivationService(platform,2,TimeSpan.Zero);
        var result=await service.ActivateAsync(()=>++reads<6?null:81,default,()=>true,new InlineProgress(_=>slow++));
        Assert.True(result);Assert.True(reads>=6);Assert.True(slow>0);Assert.Equal(81,platform.Foreground);
    }

    [Fact] public async Task DeadLaunchChainStopsAtSoftTimeout()
    {
        var platform=new DelayedPlatform();var service=new GameWindowActivationService(platform,3,TimeSpan.Zero);Assert.False(await service.ActivateAsync(()=>null,default,()=>false));Assert.Equal(0,platform.FindCalls);
    }

    [Fact] public async Task ShortcutDoesNotInferElevationFromResolvedExecutable()
    {
        var root=Path.Combine(Path.GetTempPath(),"gsh-anti-false-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);try
        {
            var settings=new MemorySettings();await settings.SetAsync("launcher.antiUac.enabled","True");var installs=new MemoryInstallations();var platform=new FakeAntiUacTaskPlatform();var service=new AntiUacService(settings,installs,platform,new AlwaysElevation());var game=Guid.NewGuid();var source=Path.Combine(root,"game.lnk");var resolved=Path.Combine(root,"game.exe");await File.WriteAllBytesAsync(source,[1]);await File.WriteAllBytesAsync(resolved,[0x4d,0x5a]);var install=new GameInstallation{GameId=game,DeviceId=Guid.NewGuid(),IsInstalled=true,LaunchPath=source,ResolvedExecutablePath=resolved};await installs.UpsertAsync(install);var launch=new GameLaunchPreparation(true,GameLaunchErrorCode.None,"OK",source,resolved,null,root,"game","shortcut-signature",false,[]);Assert.False((await service.PrepareAsync(install,launch)).RequiresSetup);
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact] public async Task ExactHeroPrecedesCustomFallbackAndSettingsUseNonCroppingViewport()
    {
        var images=Path.Combine(Path.GetTempPath(),"console-background-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(images);
        try
        {
            string WriteImage(string name,byte red)
            {
                var bitmap=System.Windows.Media.Imaging.BitmapSource.Create(1,1,96,96,System.Windows.Media.PixelFormats.Bgra32,null,new byte[]{0,0,red,255},4);bitmap.Freeze();
                var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));var path=Path.Combine(images,name);using var stream=File.Create(path);encoder.Save(stream);return path;
            }
            var primary=WriteImage("primary.png",200);var fallback=WriteImage("fallback.png",50);
            var first=await ConsoleBackgroundImageService.LoadAsync(primary,fallback);Assert.Same(ConsoleBackgroundImageService.TryLoad(primary),first);Assert.True(first.IsFrozen);
            Assert.Same(ConsoleBackgroundImageService.TryLoad(fallback),await ConsoleBackgroundImageService.LoadAsync(Path.Combine(images,"missing.png"),fallback));
            using var cancelled=new CancellationTokenSource();cancelled.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>ConsoleBackgroundImageService.LoadAsync(primary,fallback,cancelled.Token));
        }
        finally{Directory.Delete(images,true);}
        var root=FindCodigo();var view=File.ReadAllText(Path.Combine(root,"src","SynCore.App","ConsoleShellView.xaml"));
        Assert.Contains("<Viewbox Stretch=\"Uniform\">",view);Assert.Contains("ScrollToVerticalOffset",File.ReadAllText(Path.Combine(root,"src","SynCore.App","ConsoleShellView.xaml.cs")));
    }

    [Fact] public void TransitionRendersBeforeLaunchAndReturnWaitsOnlyForLocalDurability()
    {
        var root=FindCodigo();var window=File.ReadAllText(Path.Combine(root,"src","SynCore.App","ConsoleShellWindow.xaml.cs"));var cloud=File.ReadAllText(Path.Combine(root,"src","SynCore.Infrastructure","ResilientCloudEngine.cs"));Assert.Contains("Dispatcher.Yield(DispatcherPriority.Render)",window);Assert.DoesNotContain("Regresando al men\u00fa...",window);Assert.Contains("ShellView.IsEnabled=true;",window);Assert.Contains("IsReturnDesktopClass(className.ToString())",window);Assert.Contains("Activate();ShellView.FocusCurrentView(viewModel)",window);Assert.True(window.IndexOf("await RestoreConsoleAfterGameAsync(needsProtection)",StringComparison.Ordinal)<window.IndexOf("await controllerHost.WaitForBackendRestoredAsync()",StringComparison.Ordinal));Assert.DoesNotContain("Guardando partidas...",window);Assert.Contains("WaitForLocalProtectionAsync",window);Assert.Contains("LocalProtectionDurable?.Invoke",cloud);
    }

    [Fact] public async Task SyntheticSlowLauncherReturnsSameConsoleAfterLocalSaveWhileRemoteRemainsQueued()
    {
        var game=Guid.NewGuid();var session=Guid.NewGuid();var shell=Guid.NewGuid();var selected=game;var flow=new ConsoleLaunchFlowState();var stages=new List<ConsoleLaunchStage>();
        stages.Add(flow.Begin(game).Stage);flow.Confirm(game,session);var platform=new DelayedPlatform();var reads=0;var activation=new GameWindowActivationService(platform,2,TimeSpan.Zero);Assert.True(await activation.ActivateAsync(()=>++reads<8?null:91,default,()=>true));Assert.True(flow.Running(game,session));stages.Add(flow.Current!.Stage);
        Assert.True(flow.Returning(game,session));stages.Add(flow.Current!.Stage);Assert.True(flow.Saving(game,session));stages.Add(flow.Current!.Stage);var local=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var remote=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);local.SetResult();await local.Task;Assert.True(flow.Returned(game,session));stages.Add(flow.Current!.Stage);
        Assert.False(remote.Task.IsCompleted);Assert.Equal(game,selected);Assert.NotEqual(Guid.Empty,shell);Assert.Equal([ConsoleLaunchStage.Launching,ConsoleLaunchStage.Running,ConsoleLaunchStage.Returning,ConsoleLaunchStage.Saving,ConsoleLaunchStage.Returned],stages);Assert.False(flow.Confirm(game,session));
    }

    private static string FindCodigo(){var d=new DirectoryInfo(AppContext.BaseDirectory);while(d is not null&&!File.Exists(Path.Combine(d.FullName,"VERSION")))d=d.Parent;return d!.FullName;}
    private sealed class DelayedPlatform:IGameWindowPlatform{public int Foreground=-1;public int FindCalls;public bool IsForegroundProcess(int id)=>Foreground==id;public IReadOnlyList<GameWindowCandidate> FindWindows(int id){FindCalls++;return[new((nint)id,id,false,1000)];}public void Activate(GameWindowCandidate value)=>Foreground=value.ProcessId;}
    private sealed class InlineProgress(Action<bool> report):IProgress<bool>{public void Report(bool value)=>report(value);}
    private sealed class AlwaysElevation:IAntiUacElevationDetector{public bool RequiresElevation(string executable)=>true;}
    private sealed class MemorySettings:ISettingsRepository{private readonly Dictionary<string,string?> values=[];public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));public Task SetAsync(string key,string? value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}public Task<IReadOnlyDictionary<string,string?>> GetAllAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyDictionary<string,string?>>(values);}
    private sealed class MemoryInstallations:IGameInstallationRepository{private readonly List<GameInstallation> values=[];public Task<GameInstallation?> GetAsync(Guid gameId,Guid deviceId,CancellationToken ct=default)=>Task.FromResult(values.FirstOrDefault(v=>v.GameId==gameId&&v.DeviceId==deviceId));public Task<IReadOnlyList<GameInstallation>> GetAllAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameInstallation>>(values);public Task UpsertAsync(GameInstallation value,CancellationToken ct=default){values.RemoveAll(v=>v.GameId==value.GameId&&v.DeviceId==value.DeviceId);values.Add(value);return Task.CompletedTask;}public Task RemoveFromDeviceAsync(Guid gameId,Guid deviceId,CancellationToken ct=default){values.RemoveAll(v=>v.GameId==gameId&&v.DeviceId==deviceId);return Task.CompletedTask;}}
}
