using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class StoreTitleMatchTests
{
    private static GameCandidate Result(string name,string id)=>new(){SuggestedName=name,ExternalId=id};

    [Fact] public void DecorationsAddedByTheStoreDoNotHideTheGame()
    {
        var results=new[]{Result("Tavern Keeper \U0001F37B","436780"),Result("Tavern Keeper \U0001F37B Demo","2833530"),Result("Tavern Keeper \U0001F37B - Supporter Pack \U0001F49A","3902330")};
        Assert.Equal("436780",GameMultimediaRefreshService.FindSameTitle(results,"Tavern Keeper")!.ExternalId);
        Assert.Equal("1",GameMultimediaRefreshService.FindSameTitle([Result("ACE COMBAT\u2122 7: SKIES UNKNOWN","1")],"Ace Combat 7 Skies Unknown")!.ExternalId);
    }
    [Fact] public void DifferentOrAmbiguousTitlesAreNotAccepted()
    {
        Assert.Null(GameMultimediaRefreshService.FindSameTitle([Result("Tavern Keeper Demo","2")],"Tavern Keeper"));
        Assert.Null(GameMultimediaRefreshService.FindSameTitle([Result("Project CARS 2","2")],"Project CARS 3"));
        Assert.Null(GameMultimediaRefreshService.FindSameTitle([Result("Juego\u2122","1"),Result("Juego\u00ae","2")],"Juego"));
        Assert.Equal("2",GameMultimediaRefreshService.FindSameTitle([Result("Juego\u2122","1"),Result("Juego","2")],"Juego")!.ExternalId);
        Assert.Null(GameMultimediaRefreshService.FindSameTitle([Result("\U0001F37B","1")],"\U0001F49A"));
    }
}
