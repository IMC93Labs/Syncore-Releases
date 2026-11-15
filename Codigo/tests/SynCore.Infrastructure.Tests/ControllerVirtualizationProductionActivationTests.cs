using SynCore.App.Services;
using SynCore.ControllerVirtualization.Shared;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ControllerVirtualizationProductionActivationTests
{
    [Fact]public void NormalExecutionEnablesVirtualization()=>Assert.True(ControllerVirtualizationFeature.IsEnabled([]));
    [Fact]public void NormalExecutionWithoutLaunchDoesNotPrepareHelper(){var session=new Session();_ = new ControllerVirtualizingGameLauncherService(new Launcher(),session);Assert.Equal(0,session.Prepares);}
    [Fact]public async Task NormalLaunchAcquiresLease(){var session=new Session();var sut=new ControllerVirtualizingGameLauncherService(new Launcher(),session);await sut.LaunchAsync(new(),new());Assert.Equal(1,session.Prepares);}
    [Fact]public async Task GameEndReleasesLease(){var session=new Session();var launcher=new Launcher();var sut=new ControllerVirtualizingGameLauncherService(launcher,session);await sut.LaunchAsync(new(),new());launcher.End();Assert.Equal(1,session.Stops);}
    [Fact]public async Task GuideControlCenterPathIsPreparedDuringProductionLaunch(){var session=new Session();var sut=new ControllerVirtualizingGameLauncherService(new Launcher(),session);await sut.LaunchAsync(new(),new());Assert.Equal(ControllerVirtualizationState.Forwarding,session.State);}
    [Fact]public void NormalHelperStartDoesNotRequestElevation(){var start=ControllerVirtualizationPrivilegePolicy.RuntimeStart("SynCore.ControllerVirtualization.exe",@"C:\GSH");Assert.False(start.UseShellExecute);Assert.Empty(start.Verb);}
    [Fact]public void LegacyTestFlagDoesNotChangeProductionSemantics()=>Assert.Equal(ControllerVirtualizationFeature.IsEnabled([]),ControllerVirtualizationFeature.IsEnabled([ControllerVirtualizationFeature.EnableArgument]));

    private sealed class Session:IControllerVirtualizationSession
    { public ControllerVirtualizationState State{get;private set;}public int Prepares,Stops;public Task<ControllerVirtualizationPreparation> PrepareAsync(Guid id,CancellationToken ct=default){Prepares++;State=ControllerVirtualizationState.Forwarding;return Task.FromResult(new ControllerVirtualizationPreparation(true,"ready"));}public Task StopAsync(string reason,CancellationToken ct=default){Stops++;State=ControllerVirtualizationState.Idle;return Task.CompletedTask;} }
    private sealed class Launcher:IGameLauncherService
    { public event EventHandler<GameSession>? SessionChanged;public GameSession? ActiveSession{get;private set;}public Task<GameLaunchPreparation> PrepareAsync(Game g,GameInstallation i,CancellationToken ct=default)=>Task.FromResult(new GameLaunchPreparation(true,GameLaunchErrorCode.None,"ready",null,null,null,null,null,"test",false,[]));public Task ConfirmAsync(GameInstallation i,GameLaunchPreparation p,CancellationToken ct=default)=>Task.CompletedTask;public Task CancelAsync(Game g,CancellationToken ct=default)=>Task.CompletedTask;public Task<GameLaunchResult> LaunchAsync(Game g,GameInstallation i,CancellationToken ct=default){ActiveSession=new(){GameId=g.Id,Status=GameSessionStatus.Running};SessionChanged?.Invoke(this,ActiveSession);return Task.FromResult(new GameLaunchResult(true,GameLaunchErrorCode.None,"ok",1,"game.exe",DateTimeOffset.UtcNow,ActiveSession.Id,[]));}public Task<IReadOnlyList<GameSession>> RecoverAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameSession>>([]);public Task PrepareForShutdownAsync(CancellationToken ct=default)=>Task.CompletedTask;public void End(){if(ActiveSession is null)return;ActiveSession.EndUtc=DateTimeOffset.UtcNow;ActiveSession.Status=GameSessionStatus.Completed;SessionChanged?.Invoke(this,ActiveSession);} }
}
