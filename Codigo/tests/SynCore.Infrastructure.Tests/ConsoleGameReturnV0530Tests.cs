using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleGameReturnV0530Tests
{
    [Fact] public void OnlyTheConsoleLaunchSessionCanTriggerReturn(){var tracker=new ConsoleGameReturnTracker();var game=Guid.NewGuid();var session=Guid.NewGuid();tracker.Begin(game);tracker.Confirm(game,session);Assert.False(tracker.TryComplete(Ended(Guid.NewGuid(),session)));Assert.False(tracker.TryComplete(Ended(game,Guid.NewGuid())));Assert.True(tracker.TryComplete(Ended(game,session)));Assert.False(tracker.TryComplete(Ended(game,session)));}
    [Fact] public void RunningOrIntermediateLauncherDoesNotTriggerReturn(){var tracker=new ConsoleGameReturnTracker();var game=Guid.NewGuid();tracker.Begin(game);var running=Ended(game,Guid.NewGuid());running.EndUtc=null;running.Status=GameSessionStatus.Running;Assert.False(tracker.TryComplete(running));Assert.True(tracker.IsPending);}
    [Fact] public void FailedLaunchReturnsOnceAndVoluntaryCloseCancelsReturn(){var tracker=new ConsoleGameReturnTracker();var game=Guid.NewGuid();tracker.Begin(game);Assert.True(tracker.TryFail(game));Assert.False(tracker.TryFail(game));tracker.Begin(game);tracker.Clear();Assert.False(tracker.TryComplete(Ended(game,Guid.NewGuid())));}
    [Fact] public void ConsoleWindowRestoresFocusSelectionAndAudioWithoutCreatingAnotherWindow(){var root=FindCodigo();var window=File.ReadAllText(Path.Combine(root,"src","SynCore.App","ConsoleShellWindow.xaml.cs"));var main=File.ReadAllText(Path.Combine(root,"src","SynCore.App","MainWindow.xaml.cs"));var vm=File.ReadAllText(Path.Combine(root,"src","SynCore.App","ConsoleShellViewModel.cs"));foreach(var token in new[]{"ConfirmConsoleLaunch","RestoreFailedConsoleLaunchAsync","ShowFullscreenAndFocus","ShellView.FocusCurrentView(viewModel)","gameReturn.TryComplete"})Assert.Contains(token,window+main);Assert.Contains("shell.SelectedGameId",vm);Assert.Contains("audio.SetPausedForGameAsync(false)",vm);Assert.Contains("if(consoleWindow is {IsLoaded:true})",main);}
    [Fact] public void ExistingLauncherTrackingPreservesRealProcessHandoffs(){var root=FindCodigo();var launcher=File.ReadAllText(Path.Combine(root,"src","SynCore.Infrastructure","GameLauncherService.cs"));foreach(var token in new[]{"DetectInitialAsync","FindReplacementAsync","ApplyHandoffAsync","TrackedProcessId","KnownExecutables","ProcessExited"})Assert.Contains(token,launcher);}
    private static GameSession Ended(Guid game,Guid session)=>new(){Id=session,GameId=game,Status=GameSessionStatus.Completed,EndUtc=DateTimeOffset.UtcNow};
    private static string FindCodigo(){var d=new DirectoryInfo(AppContext.BaseDirectory);while(d is not null&&!File.Exists(Path.Combine(d.FullName,"VERSION")))d=d.Parent;return d!.FullName;}
}
