using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ControllerOwnershipRc9Tests
{
    [Theory]
    [InlineData(GameLaunchErrorCode.StartFailed)]
    [InlineData(GameLaunchErrorCode.AntiUacSetupRequired)]
    [InlineData(GameLaunchErrorCode.Cancelled)]
    public async Task FailedBDoesNotStopA(GameLaunchErrorCode failure)
    {
        var helper=new Helper();var inner=new Launcher();var sut=new ControllerVirtualizingGameLauncherService(inner,helper);var a=new Game();var b=new Game();
        await sut.LaunchAsync(a,new());inner.Failure=failure;Assert.False((await sut.LaunchAsync(b,new())).Success);
        Assert.Equal(0,helper.Stops);Assert.Equal(ControllerVirtualizationState.Forwarding,helper.State);Assert.Equal(1,helper.Prepares);
        inner.End(a.Id);Assert.Equal(1,helper.Stops);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EitherConsumerCanEndWithoutStoppingOther(bool aFirst)
    {
        var helper=new Helper();var inner=new Launcher();var sut=new ControllerVirtualizingGameLauncherService(inner,helper);var a=new Game();var b=new Game();
        await sut.LaunchAsync(a,new());await sut.LaunchAsync(b,new());inner.End(aFirst?a.Id:b.Id);Assert.Equal(0,helper.Stops);
        inner.End(aFirst?b.Id:a.Id);Assert.Equal(1,helper.Stops);inner.End(a.Id);inner.End(b.Id);Assert.Equal(1,helper.Stops);
    }

    [Fact]
    public async Task CancellationBeforeAcquisitionDoesNotAlterA()
    {
        var helper=new Helper();var inner=new Launcher();var sut=new ControllerVirtualizingGameLauncherService(inner,helper);var a=new Game();await sut.LaunchAsync(a,new());
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>sut.LaunchAsync(new(),new(),cancelled.Token));
        Assert.Equal(0,helper.Stops);inner.End(a.Id);Assert.Equal(1,helper.Stops);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SingleCreatorFailureRollsBackExactlyOnce(bool exception)
    {
        var helper=new Helper();var inner=new Launcher{Failure=GameLaunchErrorCode.StartFailed,Throw=exception};var sut=new ControllerVirtualizingGameLauncherService(inner,helper);
        if(exception)await Assert.ThrowsAsync<InvalidOperationException>(()=>sut.LaunchAsync(new(),new()));else Assert.False((await sut.LaunchAsync(new(),new())).Success);
        Assert.Equal(1,helper.Stops);Assert.Equal(ControllerVirtualizationState.Idle,helper.State);
    }

    [Fact]
    public async Task PreflightExceptionRollsBackOnlyItsUnsharedPreparation()
    {
        var helper=new Helper{FailPrepare=true};var inner=new Launcher{Failure=GameLaunchErrorCode.StartFailed};var sut=new ControllerVirtualizingGameLauncherService(inner,helper);
        Assert.False((await sut.LaunchAsync(new(),new())).Success);Assert.Equal(1,helper.Stops);Assert.Equal("PreflightException",helper.LastReason);
    }

    [Fact]
    public async Task DuplicateOldCallbackCannotReleaseNewSessionOfSameGame()
    {
        var helper=new Helper();var inner=new Launcher();var sut=new ControllerVirtualizingGameLauncherService(inner,helper);var a=new Game();
        await sut.LaunchAsync(a,new());var old=inner.Sessions[a.Id];inner.End(a.Id);await sut.LaunchAsync(a,new());
        inner.Emit(old);Assert.Equal(1,helper.Stops);Assert.Equal(ControllerVirtualizationState.Forwarding,helper.State);inner.End(a.Id);Assert.Equal(2,helper.Stops);
    }

    [Fact]
    public async Task CallbackBeforeFailedLaunchReturnsAndRollbackDoNotReleaseTwice()
    {
        var helper=new Helper();var inner=new Launcher();var sut=new ControllerVirtualizingGameLauncherService(inner,helper);var a=new Game();await sut.LaunchAsync(a,new());
        inner.Failure=GameLaunchErrorCode.ExitedImmediately;inner.EndBeforeReturn=true;Assert.False((await sut.LaunchAsync(new(),new())).Success);Assert.Equal(0,helper.Stops);
        inner.End(a.Id);Assert.Equal(1,helper.Stops);
    }

    [Fact]
    public async Task InFlightBHasItsOwnLeaseWhenAEnds()
    {
        var helper=new Helper();var inner=new Launcher();var sut=new ControllerVirtualizingGameLauncherService(inner,helper);var a=new Game();await sut.LaunchAsync(a,new());
        inner.Gate=new(TaskCreationOptions.RunContinuationsAsynchronously);var b=new Game();var pending=sut.LaunchAsync(b,new());await inner.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        inner.End(a.Id);Assert.Equal(0,helper.Stops);inner.Gate.SetResult();await pending;inner.End(b.Id);Assert.Equal(1,helper.Stops);
    }

    [Fact]
    public async Task RestartRecoveryRebuildsConsumersWithoutDuplicatingThem()
    {
        var helper=new Helper();var inner=new Launcher();var first=new ControllerVirtualizingGameLauncherService(inner,helper);var a=new Game();var b=new Game();await first.LaunchAsync(a,new());await first.LaunchAsync(b,new());await first.PrepareForShutdownAsync();
        var restarted=new ControllerVirtualizingGameLauncherService(inner,helper);await restarted.RecoverAsync();await restarted.RecoverAsync();Assert.Equal(2,helper.Prepares);
        inner.End(a.Id);Assert.Equal(1,helper.Stops);inner.End(b.Id);Assert.Equal(2,helper.Stops);await first.PrepareForShutdownAsync();Assert.Equal(2,helper.Stops);
    }

    [Fact]
    public async Task HelperCrashRecreationKeepsExistingConsumerOwnership()
    {
        var helper=new Helper();var leases=new ControllerVirtualizationLeases(helper);var a=await leases.AcquireAsync(Guid.NewGuid());helper.State=ControllerVirtualizationState.Failed;
        var b=await leases.AcquireAsync(Guid.NewGuid());Assert.Equal(2,helper.Prepares);Assert.Equal(1,helper.Stops);
        await leases.ReleaseAsync(b,"B ended");Assert.Equal(1,helper.Stops);await leases.ReleaseAsync(a,"A ended");Assert.Equal(2,helper.Stops);
    }

    [Fact]
    public async Task StaleLeaseAfterShutdownCannotStopSubsequentSession()
    {
        var helper=new Helper();var old=new ControllerVirtualizationLeases(helper);var a=await old.AcquireAsync(Guid.NewGuid());await old.CloseAsync();
        var current=new ControllerVirtualizationLeases(helper);var b=await current.AcquireAsync(Guid.NewGuid());await old.ReleaseAsync(a,"late callback");await old.CloseAsync();
        Assert.Null(await old.AcquireAsync(Guid.NewGuid()));Assert.Equal(1,helper.Stops);await current.ReleaseAsync(b,"last ended");Assert.Equal(2,helper.Stops);
    }

    private sealed class Helper:IControllerVirtualizationSession
    {
        public ControllerVirtualizationState State{get;set;}public int Prepares,Stops;public bool FailPrepare;public string? LastReason;
        public Task<ControllerVirtualizationPreparation> PrepareAsync(Guid gameId,CancellationToken ct=default){Prepares++;if(FailPrepare)throw new InvalidOperationException("Synthetic preparation failure");State=ControllerVirtualizationState.Forwarding;return Task.FromResult(new ControllerVirtualizationPreparation(true,"Synthetic ready"));}
        public Task StopAsync(string reason,CancellationToken ct=default){Stops++;LastReason=reason;State=ControllerVirtualizationState.Idle;return Task.CompletedTask;}
    }
    private sealed class Launcher:IGameLauncherService
    {
        public event EventHandler<GameSession>? SessionChanged;public Dictionary<Guid,GameSession> Sessions{get;}=[];public GameSession? ActiveSession=>Sessions.Values.FirstOrDefault(value=>value.EndUtc is null);
        public GameLaunchErrorCode Failure;public bool Throw,EndBeforeReturn;public TaskCompletionSource? Gate;public TaskCompletionSource Entered{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<GameLaunchResult> LaunchAsync(Game game,GameInstallation installation,CancellationToken ct=default)
        {
            if(Throw)throw new InvalidOperationException("Synthetic launch exception");if(Gate is not null){Entered.TrySetResult();await Gate.Task;}
            var session=new GameSession{GameId=game.Id,Status=GameSessionStatus.Running};Sessions[game.Id]=session;
            if(EndBeforeReturn){session.EndUtc=DateTimeOffset.UtcNow;session.Status=GameSessionStatus.LaunchFailed;Emit(session);}else if(Failure==GameLaunchErrorCode.None)Emit(session);
            return new(Failure==GameLaunchErrorCode.None,Failure,"Synthetic launch",1,"Synthetic.exe",DateTimeOffset.UtcNow,session.Id,[]);
        }
        public void End(Guid gameId){var session=Sessions[gameId];session.EndUtc=DateTimeOffset.UtcNow;session.Status=GameSessionStatus.Completed;Emit(session);}
        public void Emit(GameSession session)=>SessionChanged?.Invoke(this,session);
        public Task<GameLaunchPreparation> PrepareAsync(Game game,GameInstallation installation,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task ConfirmAsync(GameInstallation installation,GameLaunchPreparation preparation,CancellationToken ct=default)=>Task.CompletedTask;
        public Task CancelAsync(Game game,CancellationToken ct=default)=>Task.CompletedTask;
        public Task<IReadOnlyList<GameSession>> RecoverAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameSession>>(Sessions.Values.Where(value=>value.EndUtc is null).ToArray());
        public Task PrepareForShutdownAsync(CancellationToken ct=default)=>Task.CompletedTask;
    }
}
