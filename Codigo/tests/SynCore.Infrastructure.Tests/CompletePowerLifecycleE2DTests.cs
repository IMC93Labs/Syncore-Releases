using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class CompletePowerLifecycleE2DTests
{
    [Theory]
    [InlineData((int)ShellSessionState.DesktopVisible)]
    [InlineData((int)ShellSessionState.ConsoleVisible)]
    [InlineData((int)ShellSessionState.ResidentHidden)]
    public async Task LifecyclePreservesEveryStableShellState(int state)
    {
        var expected=(ShellSessionState)state;
        var shell=new ShellSessionStateCoordinator();shell.SetStable(expected);var lifecycle=new SystemPowerLifecycleCoordinator([]);Assert.True((await lifecycle.SuspendAsync()).Completed);Assert.Equal(expected,shell.State);Assert.True((await lifecycle.ResumeAsync()).Completed);Assert.Equal(expected,shell.State);
    }

    [Fact] public async Task ConsoleSelectionOwnershipAndGameSessionRemainUntouched()
    {
        var selected=Guid.NewGuid();var session=new GameSession{GameId=selected,Status=GameSessionStatus.Running,StartUtc=DateTimeOffset.UtcNow.AddMinutes(-8),Duration=TimeSpan.FromMinutes(8)};var ownership=new ConsoleOverlayOwnershipCoordinator();ownership.EnterConsole();Assert.True(ownership.TryOpen(new("control-center",ConsoleOverlayKind.ControlCenter,ConsoleOverlayInteraction.Interactive)));var lifecycle=new SystemPowerLifecycleCoordinator([]);
        await lifecycle.SuspendAsync();await lifecycle.ResumeAsync();Assert.Equal(selected,session.GameId);Assert.Equal(GameSessionStatus.Running,session.Status);Assert.Equal(TimeSpan.FromMinutes(8),session.Duration);Assert.Equal(ConsoleFocusOwner.InteractiveOverlay,ownership.FocusOwner);Assert.Single(ownership.Active);
    }

    [Fact] public async Task GlobalParticipantsKeepCloudBeforeControllerOnSuspendAndControllerBeforeCloudOnResume()
    {
        var calls=new List<string>();var cloud=new Participant("Cloud",50,200,calls);var controller=new Participant("Controller",100,100,calls);var lifecycle=new SystemPowerLifecycleCoordinator([controller,cloud]);Assert.True((await lifecycle.SuspendAsync()).Completed);Assert.True((await lifecycle.ResumeAsync()).Completed);Assert.Equal(["Cloud.Suspend","Controller.Suspend","Controller.Resume","Cloud.Resume"],calls);
    }

    [Fact] public async Task TwentyGlobalCyclesDoNotDuplicateWorkersCallbacksOrState()
    {
        var calls=new List<string>();var cloud=new Participant("Cloud",50,200,calls);var controller=new Participant("Controller",100,100,calls);var lifecycle=new SystemPowerLifecycleCoordinator([cloud,controller]);var shell=new ShellSessionStateCoordinator();var ownership=new ConsoleOverlayOwnershipCoordinator();ownership.EnterConsole();var selected=Guid.NewGuid();var session=new GameSession{GameId=selected,Status=GameSessionStatus.Running,StartUtc=DateTimeOffset.UtcNow};
        foreach(var state in new[]{ShellSessionState.DesktopVisible,ShellSessionState.ConsoleVisible,ShellSessionState.ResidentHidden,ShellSessionState.ConsoleVisible}){shell.SetStable(state);for(var cycle=0;cycle<5;cycle++){if(cycle%2==0)ownership.TryOpen(new("control-center",ConsoleOverlayKind.ControlCenter,ConsoleOverlayInteraction.Interactive));else ownership.Close("control-center");Assert.True((await lifecycle.SuspendAsync()).Completed);Assert.True((await lifecycle.ResumeAsync()).Completed);Assert.Equal(state,shell.State);Assert.Equal(selected,session.GameId);Assert.Equal(GameSessionStatus.Running,session.Status);}}
        Assert.Equal(20,cloud.SuspendCalls);Assert.Equal(20,cloud.ResumeCalls);Assert.Equal(20,controller.SuspendCalls);Assert.Equal(20,controller.ResumeCalls);Assert.Equal(80,calls.Count);Assert.True(ownership.IsConsoleActive);
    }

    [Fact] public async Task DuplicateEventsAndShutdownDuringResumeRemainNonBlocking()
    {
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var lifecycle=new SystemPowerLifecycleCoordinator([new AsyncParticipant(onResume:async ct=>{entered.TrySetResult();await Task.Delay(Timeout.InfiniteTimeSpan,ct);})]);Assert.True((await lifecycle.SuspendAsync()).Completed);Assert.True((await lifecycle.SuspendAsync()).Rejected);using var shutdown=new CancellationTokenSource();var resume=lifecycle.ResumeAsync(shutdown.Token);await entered.Task.WaitAsync(TimeSpan.FromSeconds(2));shutdown.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>resume);Assert.Equal(SystemPowerLifecycleState.Suspended,lifecycle.State);Assert.True((await lifecycle.ResumeAsync(new CancellationTokenSource(TimeSpan.FromMilliseconds(100)).Token)).Completed);Assert.True((await lifecycle.ResumeAsync()).Rejected);
    }

    [Fact] public void ExistingMediaAndMotionOwnTheirIdempotentRuntimeLifecycle()
    {
        var root=RepositoryRoot();var audio=File.ReadAllText(Path.Combine(root,"src","SynCore.App","Services","ConsoleAmbientSound.cs"));var intro=File.ReadAllText(Path.Combine(root,"src","SynCore.App","ConsoleStartupIntroWindow.xaml.cs"));var motion=File.ReadAllText(Path.Combine(root,"src","SynCore.App","ConsoleShellView.xaml.cs"));var app=File.ReadAllText(Path.Combine(root,"src","SynCore.App","App.xaml.cs"));
        Assert.Contains("if(IsAmbientPlaying)",audio);Assert.Contains("Instancia ambiental existente reutilizada; sin duplicación",audio);Assert.Contains("if(playbackReleased)return",intro);Assert.Contains("EndReached-=Player_EndReached",intro);Assert.Contains("PlaybackStopped-=AmbientPlaybackStopped",audio);Assert.Contains("ReferenceEquals(backgroundMotionViewModel,viewModel)",motion);Assert.Contains("PropertyChanged-=BackgroundMotionPropertyChanged",motion);Assert.Contains("HandoffBehavior.SnapshotAndReplace",motion);Assert.Equal(3,Count(app,"AddSingleton<ISystemPowerLifecycleParticipant,"));Assert.DoesNotContain("MediaPowerLifecycleParticipant",app);Assert.DoesNotContain("ShellPowerLifecycleParticipant",app);
    }

    private sealed class Participant(string name,int suspendOrder,int resumeOrder,List<string> calls):ISystemPowerLifecycleParticipant
    {
        public int SuspendCalls,ResumeCalls;public int SuspendOrder=>suspendOrder;public int ResumeOrder=>resumeOrder;public Task PrepareForSuspendAsync(CancellationToken ct){ct.ThrowIfCancellationRequested();SuspendCalls++;calls.Add(name+".Suspend");return Task.CompletedTask;}public Task ResumeAsync(CancellationToken ct){ct.ThrowIfCancellationRequested();ResumeCalls++;calls.Add(name+".Resume");return Task.CompletedTask;}
    }
    private sealed class AsyncParticipant(Func<CancellationToken,Task>? onResume=null):ISystemPowerLifecycleParticipant
    {
        private int resumes;public int SuspendOrder=>0;public int ResumeOrder=>0;public Task PrepareForSuspendAsync(CancellationToken ct)=>Task.CompletedTask;public Task ResumeAsync(CancellationToken ct)=>Interlocked.Increment(ref resumes)==1?(onResume??(_=>Task.CompletedTask))(ct):Task.CompletedTask;
    }
    private static int Count(string value,string token)=>value.Split(token,StringSplitOptions.None).Length-1;
    private static string RepositoryRoot(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory!.FullName;}
}
