using SynCore.ControllerVirtualization.Shared;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ControllerVirtualizationRc2Tests
{
    [Fact]public void ProductionVirtualizationIsEnabledWithoutFlag(){Assert.True(ControllerVirtualizationFeature.IsEnabled([]));Assert.True(ControllerVirtualizationFeature.IsEnabled(["--controller-virtualization-test"]));Assert.False(ControllerVirtualizationFeature.IsEnabled(["--disable-controller-virtualization"]));}

    [Fact]public void SingleFileCompanionUsesPublishedExecutableDirectory()
    {
        string root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")),extracted=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);Directory.CreateDirectory(extracted);string main=Path.Combine(root,"SynCore.exe"),helper=Path.Combine(root,"SynCore.ControllerVirtualization.exe");File.WriteAllText(main,"");File.WriteAllText(helper,"");try{Assert.Equal(helper,ControllerVirtualizationFeature.CompanionPath(Path.GetFileName(helper),main,extracted));}finally{Directory.Delete(root,true);Directory.Delete(extracted,true);}
    }

    [Fact]public void SyntheticPostCallbackGuideOpensClosesOnceWithoutVirtualSource()
    {
        var registration=new GameInputGuideRegistration(0,42,"PHYSICAL:TEST","VIRTUAL:TEST");Assert.True(registration.IsValid);var state=new GuideOverlayToggleState();Assert.True(state.TryAcceptPress(1000,1000));Assert.True(state.IsOpen);Assert.False(state.TryAcceptPress(1100,1000));Assert.True(state.IsOpen);Assert.True(state.TryAcceptPress(1300,1000));Assert.False(state.IsOpen);Assert.False((registration with{PhysicalControllerId="VIRTUAL:TEST"}).IsValid);
    }

    [Fact]public void StateMachineCoversRequiredLifecycle()
    {
        var state=new ControllerVirtualizationStateMachine();Assert.Equal(ControllerVirtualizationState.Idle,state.State);
        Assert.True(state.TryTransition(ControllerVirtualizationState.Idle,ControllerVirtualizationState.Preparing));
        Assert.True(state.TryTransition(ControllerVirtualizationState.Preparing,ControllerVirtualizationState.Forwarding));
        Assert.True(state.TryTransition(ControllerVirtualizationState.Forwarding,ControllerVirtualizationState.Neutralized));
        Assert.True(state.TryTransition(ControllerVirtualizationState.Neutralized,ControllerVirtualizationState.Forwarding));
        Assert.True(state.TryTransition(ControllerVirtualizationState.Forwarding,ControllerVirtualizationState.Restoring));
        Assert.True(state.TryTransition(ControllerVirtualizationState.Restoring,ControllerVirtualizationState.Idle));
        Assert.True(state.TryTransition(ControllerVirtualizationState.Idle,ControllerVirtualizationState.Preparing));
        Assert.True(state.TryTransition(ControllerVirtualizationState.Preparing,ControllerVirtualizationState.Failed));
    }

    [Fact]public void InvalidStateTransitionIsRejected(){var state=new ControllerVirtualizationStateMachine();Assert.False(state.TryTransition(ControllerVirtualizationState.Idle,ControllerVirtualizationState.Forwarding));Assert.Equal(ControllerVirtualizationState.Idle,state.State);}

    [Fact]public async Task SuccessfulLaunchKeepsVirtualSessionUntilGameEnds()
    {
        var virtualized=new FakeVirtualization();var launcher=new FakeLauncher(true);var sut=new ControllerVirtualizingGameLauncherService(launcher,virtualized);
        var result=await sut.LaunchAsync(new Game(),new GameInstallation());Assert.True(result.Success);Assert.Equal(1,virtualized.Prepares);Assert.Equal(0,virtualized.Stops);
        launcher.End(GameSessionStatus.Completed);Assert.True(SpinWait.SpinUntil(()=>virtualized.Stops==1,1000));
    }

    [Fact]public async Task LaunchFailureRollsBack(){var virtualized=new FakeVirtualization();var sut=new ControllerVirtualizingGameLauncherService(new FakeLauncher(false),virtualized);Assert.False((await sut.LaunchAsync(new Game(),new GameInstallation())).Success);Assert.Equal("LaunchFailed",virtualized.LastReason);}
    [Fact]public async Task FailureBeforeOrAfterHideFallsBackAndRequestsRollback(){var virtualized=new FakeVirtualization{ThrowOnPrepare=true};var launcher=new FakeLauncher(true);var sut=new ControllerVirtualizingGameLauncherService(launcher,virtualized);Assert.True((await sut.LaunchAsync(new Game(),new GameInstallation())).Success);Assert.Equal("PreflightException",virtualized.LastReason);}
    [Fact]public async Task MissingDependencyDoesNotBlockNormalLaunch(){var virtualized=new FakeVirtualization{Available=false};var launcher=new FakeLauncher(true);var sut=new ControllerVirtualizingGameLauncherService(launcher,virtualized);Assert.True((await sut.LaunchAsync(new Game(),new GameInstallation())).Success);Assert.Equal(1,launcher.Launches);Assert.Equal(0,virtualized.Stops);}
    [Fact]public async Task GshShutdownStopsSession(){var virtualized=new FakeVirtualization();var launcher=new FakeLauncher(true);var sut=new ControllerVirtualizingGameLauncherService(launcher,virtualized);await sut.LaunchAsync(new Game(),new GameInstallation());await sut.PrepareForShutdownAsync();Assert.Equal("GshShutdown",virtualized.LastReason);}

    [Fact]public async Task PrematureCompletedEventCannotStopVirtualizationWhileRealGameStillRuns()
    {
        var virtualized=new FakeVirtualization();var launcher=new FakeLauncher(true);var runtime=new FakeProcessRuntime();var timing=new ControllerVirtualizationExitTiming(TimeSpan.FromMilliseconds(30),TimeSpan.FromMilliseconds(20),TimeSpan.FromMilliseconds(5));var sut=new ControllerVirtualizingGameLauncherService(launcher,virtualized,null,runtime,timing);var game=new Game{MainProcessName="RDR2",KnownExecutables=["RDR2.exe"]};
        Assert.True((await sut.LaunchAsync(game,new GameInstallation())).Success);runtime.Candidates=[new ProcessSnapshot(99,"RDR2",DateTimeOffset.UtcNow,"C:\\Games\\RDR2.exe")];launcher.End(GameSessionStatus.Completed);await Task.Delay(60);Assert.Equal(0,virtualized.Stops);
        runtime.Candidates=[];Assert.True(SpinWait.SpinUntil(()=>virtualized.Stops==1,1000));Assert.Equal("GameEndedConfirmed:Completed",virtualized.LastReason);
    }

    [Theory]
    [InlineData(false,true,true,1,"HidHide")]
    [InlineData(true,false,true,1,"GameInput")]
    [InlineData(true,true,false,1,"HIDMaestro")]
    [InlineData(true,true,true,0,"No hay mando")]
    [InlineData(true,true,true,2,"multi-controller")]
    public void PreflightFailsSafe(bool hidHide,bool gameInput,bool hidMaestro,int controllers,string expected){var result=ControllerVirtualizationPreflight.Evaluate(hidHide,gameInput,hidMaestro,controllers);Assert.False(result.Available);Assert.Contains(expected,result.Message,StringComparison.OrdinalIgnoreCase);}

    [Fact]public void PreflightAcceptsSingleMappedController(){Assert.True(ControllerVirtualizationPreflight.Evaluate(true,true,true,1).Available);Assert.False(ControllerVirtualizationPreflight.Evaluate(true,true,true,1,false).Available);}

    [Fact]public void OverlayUsesExactNeutralAndPlayingForwardsOneToOne()
    {
        var physical=new ControllerProxyState(0xFFFF,.5f,.75f,-1,.25f,.8f,-.4f);Assert.Equal(physical,ControllerVirtualizationInputPolicy.ForGame(physical,false));Assert.Equal(ControllerProxyState.Neutral,ControllerVirtualizationInputPolicy.ForGame(physical,true));
        Assert.Equal(32768.5f/65535f,ControllerVirtualizationInputPolicy.HidMaestroExactXCenter);Assert.Equal(.5f,ControllerVirtualizationInputPolicy.HidMaestroExactYCenter);
    }

    [Fact]public void GuideIsNeverForwarded(){const uint gamepad=0x2FFF,guide=1;Assert.Equal(gamepad,ControllerVirtualizationInputPolicy.ForwardGameplayButtons(gamepad,guide));}

    [Fact]public void PriorHidHideConfigurationIsPreserved()
    {
        var prior=new HidHideSnapshot(true,true,false,true,"main.exe","helper.exe","HID\\physical");var plan=HidHideMutationPlan.From(prior);
        Assert.False(plan.EnableCloak);Assert.False(plan.HidePhysical);Assert.Equal(["helper.exe"],plan.ApplicationsToAdd);
    }

    [Fact]public void CleanHelperNeedsNoRollbackButCrashDoes()
    {
        var crash=new RollbackJournal("s","HID\\physical",["HIDMaestro\\virtual"],false,["main.exe"],true,false);Assert.True(crash.RequiresRollback);Assert.False((crash with{Completed=true}).RequiresRollback);
    }

    private sealed class FakeVirtualization:IControllerVirtualizationSession
    {
        public bool Available{get;set;}=true;public bool ThrowOnPrepare{get;set;}public int Prepares;public int Stops;public string? LastReason;public ControllerVirtualizationState State=>ControllerVirtualizationState.Idle;
        public Task<ControllerVirtualizationPreparation> PrepareAsync(Guid gameId,CancellationToken ct=default){Prepares++;if(ThrowOnPrepare)throw new InvalidOperationException("after hide");return Task.FromResult(new ControllerVirtualizationPreparation(Available,Available?"ready":"dependency missing"));}
        public Task StopAsync(string reason,CancellationToken ct=default){Interlocked.Increment(ref Stops);LastReason=reason;return Task.CompletedTask;}
    }
    private sealed class FakeLauncher(bool succeeds):IGameLauncherService
    {
        public event EventHandler<GameSession>? SessionChanged;public GameSession? ActiveSession{get;private set;}public int Launches;
        public Task<GameLaunchPreparation> PrepareAsync(Game game,GameInstallation installation,CancellationToken ct=default)=>Task.FromResult(new GameLaunchPreparation(true,GameLaunchErrorCode.None,"ready","source","exe",null,".","game","trust",false,[]));
        public Task ConfirmAsync(GameInstallation installation,GameLaunchPreparation preparation,CancellationToken ct=default)=>Task.CompletedTask;public Task CancelAsync(Game game,CancellationToken ct=default)=>Task.CompletedTask;
        public Task<GameLaunchResult> LaunchAsync(Game game,GameInstallation installation,CancellationToken ct=default){Launches++;if(succeeds){ActiveSession=new(){GameId=game.Id,Status=GameSessionStatus.Running};SessionChanged?.Invoke(this,ActiveSession);}return Task.FromResult(new GameLaunchResult(succeeds,succeeds?GameLaunchErrorCode.None:GameLaunchErrorCode.StartFailed,succeeds?"ok":"fail",1,"game.exe",DateTimeOffset.UtcNow,Guid.NewGuid(),[]));}
        public Task<IReadOnlyList<GameSession>> RecoverAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameSession>>([]);
        public Task PrepareForShutdownAsync(CancellationToken ct=default){ActiveSession=null;return Task.CompletedTask;}
        public void End(GameSessionStatus status){var session=ActiveSession??new GameSession();session.Status=status;session.EndUtc=DateTimeOffset.UtcNow;ActiveSession=null;SessionChanged?.Invoke(this,session);}
    }
    private sealed class FakeProcessRuntime:IProcessRuntime
    {
        public IReadOnlyList<ProcessSnapshot> Candidates{get;set;}=[];public ProcessSnapshot Start(string executable,string? arguments,string workingDirectory)=>throw new NotSupportedException();public ProcessSnapshot? TryGet(int processId)=>Candidates.FirstOrDefault(value=>value.ProcessId==processId);public IReadOnlyList<ProcessSnapshot> FindCandidates(ProcessDetectionQuery query)=>Candidates;
    }
}
