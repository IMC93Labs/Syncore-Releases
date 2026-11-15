using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class AutoHealthRefreshV058fTests
{
    private static string Codigo{get;}=FindCodigo();

    [Fact] public void NewlySavedGameIsShownAndCheckedBeforeRemoteSynchronization()
    {
        var code=File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App","MainViewModel.cs"));
        var saved=code.IndexOf("var saved=await library.SaveAsync",StringComparison.Ordinal);var health=code.IndexOf("await RefreshGameHealthAsync(saved.Id)",saved,StringComparison.Ordinal);var remote=code.IndexOf("SynchronizeLibraryStateInBackgroundAsync(saved.Id",health,StringComparison.Ordinal);
        Assert.True(saved>=0&&health>saved&&remote>health);Assert.Contains("await RefreshLibraryAsync(refreshGeneration:generation,healthGameId:gameId)",code);Assert.Contains("saveHealth.CheckAsync(new(gameId,library.CurrentDeviceId,profile,saveSet,false))",code);
    }

    [Fact] public void LocalChangesRefreshOnlyAffectedGameWhileManualButtonChecksAll()
    {
        var code=File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App","MainViewModel.cs"));
        Assert.Contains("RefreshGameHealthAsync(request.GameId)",code);Assert.Contains("RefreshGameHealthAsync(profile.GameId.Value)",code);Assert.Contains("foreach(var game in activeGames)",code);
    }

        private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}
}
