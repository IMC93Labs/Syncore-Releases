using System.Reflection;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class LegacyProtectionMonitoringV1013Tests
{
    [Fact]
    public void RemovedLegacyProfilesAreExcludedWithoutAffectingActiveProtection()
    {
        var deviceId=Guid.NewGuid();var activeId=Guid.NewGuid();var removedId=Guid.NewGuid();var deletedId=Guid.NewGuid();
        var profiles=new[]
        {
            Profile(activeId,deviceId,@"C:\Saves\RDR2"),
            Profile(removedId,deviceId,@"C:\Users\Test\AppData\Roaming\.1911"),
            Profile(deletedId,deviceId,@"C:\Users\Test\AppData\Roaming\.1911")
        };
        var games=new[]
        {
            new Game{Id=activeId,Name="Red Dead Redemption 2"},
            new Game{Id=removedId,Name="RDR2 legacy",IsRemovedFromLibrary=true},
            new Game{Id=deletedId,Name="RDR2 legacy eliminado",IsRemovedFromLibrary=true,RemoteContentDeletedUtc=DateTimeOffset.UtcNow}
        };

        var selected=Select(profiles,games,deviceId);

        Assert.Equal([activeId],selected);Assert.DoesNotContain(removedId,selected);Assert.DoesNotContain(deletedId,selected);
        Assert.True(IsObsolete(profiles[2],games[2],deviceId,false));
        Assert.False(IsObsolete(profiles[2],games[2],deviceId,true));
        Assert.False(IsObsolete(profiles[1],games[1],deviceId,false));
    }

    [Fact]
    public void InactiveOrForeignDeviceProfilesRemainOutsidePeriodicMonitoring()
    {
        var deviceId=Guid.NewGuid();var gameId=Guid.NewGuid();var game=new Game{Id=gameId,Name="Activo"};
        var disabled=Profile(gameId,deviceId,@"C:\Saves\Disabled");disabled.JunctionStatus="Disabled";
        Assert.Empty(Select([disabled,Profile(gameId,Guid.NewGuid(),@"C:\Saves\OtherPc")],[game],deviceId));
    }

    private static SaveProfile Profile(Guid gameId,Guid deviceId,string path)=>new(){GameId=gameId,DeviceId=deviceId,NormalizedPath=path,OriginalPathTemplate=path,JunctionStatus="Active",LocalCachePath=path+"-cache"};
    private static Guid[] Select(IEnumerable<SaveProfile> profiles,IEnumerable<Game> games,Guid deviceId)
    {
        var method=typeof(CloudAgentHost).GetMethod("SelectMonitoredGameIds",BindingFlags.Static|BindingFlags.NonPublic)??throw new MissingMethodException();
        return (Guid[])(method.Invoke(null,[profiles,games,deviceId])??throw new InvalidOperationException());
    }
    private static bool IsObsolete(SaveProfile profile,Game game,Guid deviceId,bool reparse)
    {
        var method=typeof(CloudAgentHost).GetMethod("IsDefinitivelyObsoleteProfile",BindingFlags.Static|BindingFlags.NonPublic)??throw new MissingMethodException();
        return (bool)(method.Invoke(null,[profile,game,deviceId,reparse])??false);
    }
}
