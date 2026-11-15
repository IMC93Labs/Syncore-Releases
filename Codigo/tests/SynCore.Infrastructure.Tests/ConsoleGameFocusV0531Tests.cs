using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleGameFocusV0531Tests
{
    [Fact] public async Task DelayedRealWindowAndLauncherHandoffAreFollowed(){var platform=new FakePlatform();var reads=0;platform.Windows[20]=[new((nint)200,20,false,1920L*1080)];var service=new GameWindowActivationService(platform,8,TimeSpan.Zero);var result=await service.ActivateAsync(()=>++reads<3?10:20);Assert.True(result);Assert.Equal(20,platform.ForegroundProcess);Assert.Contains(platform.Activated,value=>value.ProcessId==20);Assert.DoesNotContain(platform.Activated,value=>value.ProcessId==10);}
    [Fact] public async Task MinimizedWindowIsSelectedWithoutChangingItsGeometry(){var platform=new FakePlatform();platform.Windows[30]=[new((nint)300,30,true,1280L*720)];var service=new GameWindowActivationService(platform,3,TimeSpan.Zero);Assert.True(await service.ActivateAsync(()=>30));var activated=Assert.Single(platform.Activated);Assert.True(activated.IsMinimized);Assert.Equal(1280L*720,activated.Area);}
    [Fact] public async Task AlreadyForegroundStopsWithoutRepeatedActivation(){var platform=new FakePlatform{ForegroundProcess=40};var service=new GameWindowActivationService(platform,20,TimeSpan.Zero);Assert.True(await service.ActivateAsync(()=>40));Assert.Empty(platform.Activated);Assert.Equal(0,platform.FindCalls);}
    [Fact] public async Task MissingWindowStopsAfterBoundedRetries(){var platform=new FakePlatform();var service=new GameWindowActivationService(platform,4,TimeSpan.Zero);Assert.False(await service.ActivateAsync(()=>50));Assert.Equal(4,platform.FindCalls);Assert.Empty(platform.Activated);}
    [Fact] public void ProcessSelectorFollowsEveryValidatedLauncherHandoff(){var game=Guid.NewGuid();var sessionId=Guid.NewGuid();var session=new SynCore.Core.GameSession{Id=sessionId,GameId=game,TrackedProcessId=10,DetectedProcess="launcher",Status=SynCore.Core.GameSessionStatus.Running};Assert.Equal(10,GameWindowProcessSelector.Select(session,game,sessionId,"launcher"));session.TrackedProcessId=20;session.DetectedProcess="realgame";Assert.Equal(20,GameWindowProcessSelector.Select(session,game,sessionId,"launcher"));}

    [Fact] public void TransitionSpinnerIsRestartedAfterAntiUacAndWhenSessionIsConfirmed(){var root=FindCodigo();var console=File.ReadAllText(Path.Combine(root,"src","SynCore.App","ConsoleShellWindow.xaml.cs"));var main=File.ReadAllText(Path.Combine(root,"src","SynCore.App","MainWindow.xaml.cs"));Assert.Contains("ResumeLaunchTransitionAnimation",console);Assert.Contains("consoleOwner?.ResumeLaunchTransitionAnimation()",main);}
    [Fact] public void WindowsActivationDoesNotChangeGameDisplayMode(){var root=FindCodigo();var service=File.ReadAllText(Path.Combine(root,"src","SynCore.App","Services","GameWindowActivationService.cs"));var console=File.ReadAllText(Path.Combine(root,"src","SynCore.App","ConsoleShellWindow.xaml.cs"));var main=File.ReadAllText(Path.Combine(root,"src","SynCore.App","MainWindow.xaml.cs"));foreach(var forbidden in new[]{"explorer.exe","SHAppBarMessage","ChangeDisplaySettings","SetWindowLong","AttachThreadInput"})Assert.DoesNotContain(forbidden,service,StringComparison.OrdinalIgnoreCase);Assert.Contains("TrackedProcessId",service);foreach(var required in new[]{"ConfirmConsoleLaunch","gameWindowActivation.ActivateAsync","gameWindowActivationCancellation"})Assert.Contains(required,console);Assert.Contains("consoleOwner?.ConfirmConsoleLaunch",main);Assert.Contains("FollowStartupWindowsAsync",main);}
    [Fact] public async Task DesktopTracksSplashThenFinalWindowAndStopsAfterUserSwitch(){var platform=new FakePlatform();platform.Windows[55]=[new((nint)1,55,false,1280L*720)];platform.OnFind=()=>{if(platform.FindCalls==3)platform.Windows[55]=[new((nint)2,55,false,1920L*1080),new((nint)1,55,false,1280L*720)];};var service=new GameWindowActivationService(platform,6,TimeSpan.Zero);await service.FollowStartupWindowsAsync(()=>55,()=>true);Assert.Equal([1,2],platform.Activated.Select(value=>(int)value.Handle).ToArray());platform.ForegroundProcess=-1;await service.FollowStartupWindowsAsync(()=>55,()=>false);Assert.Equal(2,platform.Activated.Count);}
    [Fact] public async Task DesktopActivationRunsOnceAndStopsAfterUserSwitchesWindow(){var platform=new FakePlatform();platform.Windows[55]=[new((nint)55,55,false,1280L*720)];var service=new GameWindowActivationService(platform,8,TimeSpan.Zero);Assert.True(await service.ActivateOnceWhenReadyAsync(()=>55,()=>true));Assert.Single(platform.Activated);Assert.Equal(55,platform.ForegroundProcess);platform.ForegroundProcess=-1;Assert.False(await service.ActivateOnceWhenReadyAsync(()=>55,()=>false));Assert.Single(platform.Activated);}
    [Fact] public async Task DesktopActivationFollowsLauncherHandoffWithoutRepeatedFocus(){var platform=new FakePlatform();platform.Windows[77]=[new((nint)77,77,false,1920L*1080)];var reads=0;var service=new GameWindowActivationService(platform,8,TimeSpan.Zero);Assert.True(await service.ActivateOnceWhenReadyAsync(()=>++reads<3?66:77,()=>true));Assert.Single(platform.Activated);Assert.Equal(77,platform.ForegroundProcess);}
    [Fact] public void ConsoleReturnContractRemainsAfterFocusActivation(){var root=FindCodigo();var console=File.ReadAllText(Path.Combine(root,"src","SynCore.App","ConsoleShellWindow.xaml.cs"));foreach(var token in new[]{"gameReturn.TryComplete","RestoreConsoleAfterGameAsync","ShowFullscreenAndFocus","viewModel.RestoreAfterGameAsync","ShellView.FocusCurrentView(viewModel)"})Assert.Contains(token,console);}
    [Fact] public async Task PassiveConsoleHandoffWaitsForRendererWithoutStealingExternalFocus()
    {
        var platform=new FakePlatform{ForegroundProcess=900};var reads=0;
        platform.Windows[20]=[new((nint)200,20,false,1920L*1080)];
        var service=new GameWindowActivationService(platform,8,TimeSpan.Zero);
        for(var cycle=0;cycle<3;cycle++)
        {
            reads=0;Assert.True(await service.ActivateAsync(()=>++reads<3?10:20,activateWindow:false));
            Assert.Empty(platform.Activated);Assert.Equal(900,platform.ForegroundProcess);
        }
    }
    [Fact] public async Task PassiveConsoleHandoffHandlesMissingWindowAndCancellation()
    {
        var platform=new FakePlatform();var service=new GameWindowActivationService(platform,2,TimeSpan.Zero);
        Assert.False(await service.ActivateAsync(()=>10,activateWindow:false));Assert.Empty(platform.Activated);
        using var cancellation=new CancellationTokenSource();cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>service.ActivateAsync(()=>10,cancellation.Token,activateWindow:false));
    }
    private static string FindCodigo(){var d=new DirectoryInfo(AppContext.BaseDirectory);while(d is not null&&!File.Exists(Path.Combine(d.FullName,"VERSION")))d=d.Parent;return d!.FullName;}
    private sealed class FakePlatform:IGameWindowPlatform
    {
        public int ForegroundProcess { get; set; }=-1;public nint ForegroundHandle { get; set; }public int FindCalls { get; private set; }public Action? OnFind { get; set; }public Dictionary<int,IReadOnlyList<GameWindowCandidate>> Windows { get; }=[];public List<GameWindowCandidate> Activated { get; }=[];
        public bool IsForegroundProcess(int processId)=>ForegroundProcess==processId;
        public bool IsForegroundWindow(nint handle)=>ForegroundHandle==handle;
        public IReadOnlyList<GameWindowCandidate> FindWindows(int processId){FindCalls++;OnFind?.Invoke();return Windows.GetValueOrDefault(processId,[]);}
        public void Activate(GameWindowCandidate window){Activated.Add(window);ForegroundProcess=window.ProcessId;ForegroundHandle=window.Handle;}
    }
}
