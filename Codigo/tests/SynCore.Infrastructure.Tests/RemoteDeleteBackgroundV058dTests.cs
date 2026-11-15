using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class RemoteDeleteBackgroundV058dTests
{
    [Fact]
    public void ConfirmedDeleteHidesCardBeforeDriveAndPersistsPending()
    {
        var vm=AppFile("MainViewModel.cs");var flow=Slice(vm,"internal async Task RemoveFromLibraryWithOptionsAsync","private async Task ExecuteRemoteDeleteInBackgroundAsync");AssertOrder(flow,"library.RemoveFromLibraryAsync(item.Game.Id)","pending.RemoteDeletePending=true","RefreshLocalLibraryStateAsync()","_ = ExecuteRemoteDeleteInBackgroundAsync(item.Game.Id)");Assert.Contains("Eliminando datos de Google Drive…",flow);Assert.DoesNotContain("await remoteGameDeletion.DeleteAsync",flow);
    }

    [Fact]
    public void CompletionAndFailureAreTruthfulAndRetryIsManual()
    {
        var vm=AppFile("MainViewModel.cs");var execute=Slice(vm,"private async Task ExecuteRemoteDeleteInBackgroundAsync","private async Task RetryRemoteDeleteAsync");Assert.Contains("if(deletion.Success)",execute);Assert.Contains("MarkRemoteContentDeletedAsync(gameId)",execute);Assert.Contains("Datos eliminados de Google Drive",execute);Assert.Contains("game.RemoteDeletePending=true",execute);Assert.Contains("No se pudo completar el borrado de Google Drive · Reintentar",execute);var retry=Slice(vm,"private async Task RetryRemoteDeleteAsync","private async Task RemoveNormallyAsync");Assert.Contains("FirstOrDefault(value=>value.RemoteDeletePending)",retry);Assert.Contains("ExecuteRemoteDeleteInBackgroundAsync(pending.Id)",retry);
    }

    [Fact]
    public void StartupOnlyLoadsPendingAndNeverResumesDestructiveOperation()
    {
        var vm=AppFile("MainViewModel.cs");Assert.Contains("_=LoadRemoteDeletePendingAsync();",vm);Assert.Contains("initialPresentationReady=InitializeAfterFirstFrameAsync();",vm);Assert.Contains("EnsureInitialRefreshAsync",vm);var load=Slice(vm,"private async Task LoadRemoteDeletePendingAsync","private async Task SynchronizeLibraryStateInBackgroundAsync");Assert.DoesNotContain("remoteGameDeletion",load);Assert.DoesNotContain("ExecuteRemoteDeleteInBackgroundAsync",load);var xaml=AppFile("MainWindow.xaml");Assert.Contains("HasRemoteDeletePending",xaml);Assert.Contains("RetryRemoteDeleteCommand",xaml);Assert.Contains("RemoteDeletePendingText",vm);
    }

    [Fact]
    public void PendingTombstoneCannotBeRecoveredByRemoteReviewAndDeletionUsesExactGameId()
    {
        var remote=AppFile("..\\SynCore.Infrastructure\\RemoteLibraryServices.cs");Assert.Contains("if(current.RemoteContentDeletedUtc is not null)continue",remote);Assert.Contains("ApplyLifecycle(current,entry",remote);Assert.Contains("if(game.LibraryStateSyncPending)return",remote);var deletion=AppFile("..\\SynCore.Infrastructure\\RemoteGameDeletionService.cs");Assert.Contains("gameId.ToString(\"N\")",deletion);Assert.Contains("childGame.Equals(gameId.ToString(\"N\")",deletion);Assert.DoesNotContain("DeleteAsync(games.Id",deletion);
    }

    private static void AssertOrder(string text,params string[] values){var previous=-1;foreach(var value in values){var index=text.IndexOf(value,StringComparison.Ordinal);Assert.True(index>previous,$"'{value}' debe aparecer en orden.");previous=index;}}
    private static string Slice(string text,string start,string end)=>text[text.IndexOf(start,StringComparison.Ordinal)..text.IndexOf(end,text.IndexOf(start,StringComparison.Ordinal)+start.Length,StringComparison.Ordinal)];
    private static string AppFile(string relative){var app=Path.Combine(FindCodigo(),"src","SynCore.App");return File.ReadAllText(Path.GetFullPath(Path.Combine(app,relative)));}
    private static string FindCodigo(){var current=new DirectoryInfo(AppContext.BaseDirectory);while(current is not null&&!File.Exists(Path.Combine(current.FullName,"SynCore.sln")))current=current.Parent;return current?.FullName??throw new DirectoryNotFoundException();}
}
