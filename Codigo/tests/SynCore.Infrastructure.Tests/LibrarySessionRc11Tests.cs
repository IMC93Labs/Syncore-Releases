using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed partial class LauncherPhase3Tests
{
    [Theory]
    [InlineData("favorite")]
    [InlineData("name")]
    [InlineData("metadata")]
    public async Task Rc11SessionCompletionPreservesEditsMadeWhileGameIsRunning(string edit)
    {
        var context=await CreateAsync();var pair=await AddGameAsync(context,"Original");await TrustAsync(context,pair);
        var completed=new TaskCompletionSource<GameSession>(TaskCreationOptions.RunContinuationsAsynchronously);
        context.Launcher.SessionChanged+=(_,session)=>{if(session.EndUtc.HasValue)completed.TrySetResult(session);};
        Assert.True((await context.Launcher.LaunchAsync(pair.Game,pair.Installation)).Success);
        var latest=(await context.Games.GetAsync(pair.Game.Id))!;
        switch(edit)
        {
            case "favorite":latest.IsFavorite=true;break;
            case "name":latest.Name="Nuevo nombre";latest.SortName="Orden nuevo";break;
            default:latest.Description="Metadata nueva";latest.CoverPath="nuevo-cover.png";latest.Genres=["Puzzle"];latest.UserEditedMetadataFields.Add(nameof(Game.Description));break;
        }
        await context.Games.UpsertAsync(latest);
        context.Runtime.End(context.Launcher.ActiveSession!.TrackedProcessId!.Value);
        var ended=await completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var stored=(await context.Games.GetAsync(pair.Game.Id))!;
        Assert.Equal(latest.IsFavorite,stored.IsFavorite);Assert.Equal(latest.Name,stored.Name);Assert.Equal(latest.SortName,stored.SortName);
        Assert.Equal(latest.Description,stored.Description);Assert.Equal(latest.CoverPath,stored.CoverPath);Assert.Equal(latest.Genres,stored.Genres);
        Assert.Equal(latest.UserEditedMetadataFields,stored.UserEditedMetadataFields);
        Assert.Equal(1,stored.TotalSessionCount);Assert.Equal(ended.Duration,stored.TrackedPlayTime);Assert.Equal(ended.EndUtc,stored.LastPlayedUtc);
        Assert.True(ended.PlayTimeApplied);
    }

    [Fact]
    public async Task Rc11NearbyCompletionsMergeDeltasIntoLatestEditAndNeverRegressLastPlayed()
    {
        var context=await CreateAsync();var pair=await AddGameAsync(context,"Original");
        var start=DateTimeOffset.UtcNow.AddHours(-2);
        var a=new GameSession{GameId=pair.Game.Id,DeviceId=context.Paths.CurrentDeviceId,StartUtc=start,Duration=TimeSpan.FromMinutes(4)};
        var b=new GameSession{GameId=pair.Game.Id,DeviceId=context.Paths.CurrentDeviceId,StartUtc=start.AddHours(1),Duration=TimeSpan.FromMinutes(7)};
        a.EndUtc=start.AddMinutes(4);await context.Sessions.UpsertAsync(a);await context.Sessions.UpsertAsync(b);
        b.EndUtc=start.AddMinutes(67);b.Status=GameSessionStatus.Completed;
        await context.Sessions.CompleteAndApplyAsync(b,pair.Game);
        var latest=(await context.Games.GetAsync(pair.Game.Id))!;latest.Name="Edición más reciente";latest.IsFavorite=true;latest.ImportedPlayTime=TimeSpan.FromHours(5);
        await context.Games.UpsertAsync(latest);
        a.EndUtc=start.AddMinutes(4);a.Status=GameSessionStatus.Completed;
        await context.Sessions.CompleteAndApplyAsync(a,pair.Game);
        var stored=(await context.Games.GetAsync(pair.Game.Id))!;
        Assert.Equal("Edición más reciente",stored.Name);Assert.True(stored.IsFavorite);Assert.Equal(2,stored.TotalSessionCount);
        Assert.Equal(TimeSpan.FromMinutes(11),stored.TrackedPlayTime);Assert.Equal(TimeSpan.FromHours(5),stored.ImportedPlayTime);Assert.Equal(b.EndUtc,stored.LastPlayedUtc);
    }

    [Fact]
    public async Task Rc11DuplicateCompletionDoesNotApplyTimeTwiceOrRevertLaterEdit()
    {
        var context=await CreateAsync();var pair=await AddGameAsync(context,"Original");
        var session=new GameSession{GameId=pair.Game.Id,DeviceId=context.Paths.CurrentDeviceId,Duration=TimeSpan.FromMinutes(3)};
        await context.Sessions.UpsertAsync(session);session.EndUtc=DateTimeOffset.UtcNow;session.Status=GameSessionStatus.Completed;
        await context.Sessions.CompleteAndApplyAsync(session,pair.Game);
        var latest=(await context.Games.GetAsync(pair.Game.Id))!;latest.Name="Después del cierre";await context.Games.UpsertAsync(latest);
        session.PlayTimeApplied=false;session.Duration=TimeSpan.FromHours(99);
        await context.Sessions.CompleteAndApplyAsync(session,pair.Game);
        var stored=(await context.Games.GetAsync(pair.Game.Id))!;
        Assert.Equal("Después del cierre",stored.Name);Assert.Equal(1,stored.TotalSessionCount);Assert.Equal(TimeSpan.FromMinutes(3),stored.TrackedPlayTime);
        Assert.Equal(TimeSpan.FromMinutes(3),(await context.Sessions.GetAsync(session.Id))!.Duration);
    }
}
