using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleSessionStateFixV0535Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v0535-"+Guid.NewGuid().ToString("N"));

    [Fact] public void LateLaunchingCallbacksCannotMutateRunningOrLaterStages()
    {
        var game=Guid.NewGuid();var session=Guid.NewGuid();var flow=new ConsoleLaunchFlowState();var generation=flow.Begin(game).Generation;Assert.True(flow.Confirm(game,session));Assert.True(flow.Running(game,session,generation));
        Assert.False(flow.Failed(game,session,generation));Assert.False(flow.Confirm(game,session));Assert.True(flow.Returning(game,session,generation));Assert.False(flow.Running(game,session,generation));Assert.True(flow.Saving(game,session,generation));Assert.True(flow.Returned(game,session,generation));Assert.False(flow.Failed(game,session,generation));
    }

    [Fact] public void OldSessionAndOldGenerationCannotAffectNewLaunch()
    {
        var game=Guid.NewGuid();var oldSession=Guid.NewGuid();var currentSession=Guid.NewGuid();var flow=new ConsoleLaunchFlowState();var oldGeneration=flow.Begin(game).Generation;Assert.True(flow.Confirm(game,oldSession));var currentGeneration=flow.Begin(game).Generation;Assert.False(flow.Returning(game,oldSession,oldGeneration));Assert.True(flow.Confirm(game,currentSession));Assert.False(flow.Running(game,oldSession,currentGeneration));Assert.True(flow.Running(game,currentSession,currentGeneration));
    }

    [Fact] public void CompletionBeforeSessionConfirmationIsIgnored()
    {
        var game=Guid.NewGuid();var tracker=new ConsoleGameReturnTracker();tracker.Begin(game);Assert.False(tracker.TryComplete(new GameSession{GameId=game,Id=Guid.NewGuid(),EndUtc=DateTimeOffset.UtcNow}));Assert.True(tracker.IsPending);
    }

    [Fact] public async Task ObsoleteShortcutRuleIsRemovedAndNormalLnkLaunchIsPreserved()
    {
        Directory.CreateDirectory(root);var source=Path.Combine(root,"game.lnk");var resolved=Path.Combine(root,"launcher.exe");await File.WriteAllBytesAsync(source,[1]);await File.WriteAllBytesAsync(resolved,[0x4d,0x5a]);var settings=new MemorySettings();await settings.SetAsync("launcher.antiUac.enabled","True");var installs=new MemoryInstallations();var platform=new FakeAntiUacTaskPlatform();var service=new AntiUacService(settings,installs,platform,new AlwaysElevation());var installation=new GameInstallation{GameId=Guid.NewGuid(),DeviceId=Guid.NewGuid(),IsInstalled=true,LaunchPath=source,ResolvedExecutablePath=resolved,ForceAntiUac=true};await installs.UpsertAsync(installation);var launch=new GameLaunchPreparation(true,GameLaunchErrorCode.None,"OK",source,resolved,null,root,"launcher","lnk-signature",false,[]);Assert.True((await service.ConfigureAsync(installation,launch)).Success);Assert.Single(platform.Tasks);installation.ForceAntiUac=false;var result=await service.PrepareAsync(installation,launch);Assert.False(result.UseRule);Assert.False(result.RequiresSetup);Assert.Empty(platform.Tasks);var stored=Assert.Single(await installs.GetAllAsync());Assert.Null(stored.AntiUacRuleSignature);
    }

    [Fact] public void CompactTransferViewAggregatesGamesAndNeverExposesFiles()
    {
        var center=new TransferCenterService();for(var gameIndex=0;gameIndex<10;gameIndex++){var game=Guid.NewGuid();for(var fileIndex=0;fileIndex<30;fileIndex++)center.StartOrUpdate(Guid.NewGuid(),game,$"Juego {gameIndex}","Current",TransferStage.Uploading,fileIndex+1,30,$"save-{fileIndex}.dat");}var state=center.Current;Assert.Equal(10,state.PendingGameCount);Assert.Equal("10 juegos",state.PrimaryGameName);Assert.Equal("Subiendo datos...",state.CompactStatus);Assert.NotNull(state.GlobalPercentage);Assert.DoesNotContain("save-",state.CompactStatus);
    }

    [Fact] public void ReturnAndSavingCanSuppressTransferVisualsWithoutStoppingRealWork()
    {
        var center=new TransferCenterService();var operation=Guid.NewGuid();center.StartOrUpdate(operation,Guid.NewGuid(),"Juego","Current",TransferStage.Uploading,1,10,"save.bin");Assert.True(center.Current.IsVisible);center.SetVisualSuppressed(true);Assert.False(center.Current.IsVisible);Assert.True(center.Current.HasBlockingWork);center.SetVisualSuppressed(false);Assert.True(center.Current.IsVisible);Assert.True(center.Current.HasBlockingWork);
    }

    [Fact] public void ConsoleSourceGuardsEveryLateCallbackAndUsesIndependentReturnTransition()
    {
        var codigo=FindCodigo();var source=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","ConsoleShellWindow.xaml.cs"));var xaml=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","ConsoleShellWindow.xaml"));Assert.Contains("launchFlow.IsCurrent(gameId,sessionId,generation,ConsoleLaunchStage.Launching)",source);Assert.Contains("launchFlow.Failed(gameId,sessionId,generation)",source);Assert.DoesNotContain("Regresando al menú...",source);Assert.Contains("RestoreAfterGameAsync",source);Assert.DoesNotContain("if(item is not null)ShowLaunchTransition(item)",source);Assert.Contains("x:Name=\"LaunchTransitionBackground\" Stretch=\"Uniform\"",xaml);
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory!.FullName;}
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
    private sealed class AlwaysElevation:IAntiUacElevationDetector{public bool RequiresElevation(string executable)=>true;}
    private sealed class MemorySettings:ISettingsRepository{private readonly Dictionary<string,string?> values=[];public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));public Task SetAsync(string key,string? value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}public Task<IReadOnlyDictionary<string,string?>> GetAllAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyDictionary<string,string?>>(values);}
    private sealed class MemoryInstallations:IGameInstallationRepository{private readonly List<GameInstallation> values=[];public Task<GameInstallation?> GetAsync(Guid gameId,Guid deviceId,CancellationToken ct=default)=>Task.FromResult(values.FirstOrDefault(value=>value.GameId==gameId&&value.DeviceId==deviceId));public Task<IReadOnlyList<GameInstallation>> GetAllAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameInstallation>>(values);public Task UpsertAsync(GameInstallation value,CancellationToken ct=default){values.RemoveAll(item=>item.GameId==value.GameId&&item.DeviceId==value.DeviceId);values.Add(value);return Task.CompletedTask;}public Task RemoveFromDeviceAsync(Guid gameId,Guid deviceId,CancellationToken ct=default){values.RemoveAll(value=>value.GameId==gameId&&value.DeviceId==deviceId);return Task.CompletedTask;}}
}
