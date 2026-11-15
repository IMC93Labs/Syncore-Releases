using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class GameActiveControllerNotificationTests
{
    [Fact] public void DisconnectShowsOneNoticeWhilePhysicalPresenceIsAlreadyGone(){var f=new Fixture();f.Physical=false;f.Notice.ConnectionChanged(false);Assert.Equal(new[]{"Mando desconectado"},f.Messages);}
    [Fact] public void ReconnectShowsConnected(){var f=new Fixture();f.Notice.ConnectionChanged(false);f.Notice.ConnectionChanged(true);Assert.Equal("Mando conectado",f.Visible);Assert.Equal(2,f.Messages.Count);}
    [Fact] public void DuplicateCallbacksDoNotRepeat(){var f=new Fixture();for(var i=0;i<10;i++)f.Notice.ConnectionChanged(false);Assert.Single(f.Messages);f.Time=3000;f.Notice.Tick();Assert.Null(f.Visible);f.Notice.ConnectionChanged(false);Assert.Single(f.Messages);}
    [Fact] public void LatestNoticeReplacesAndOwnsExpiry(){var f=new Fixture();f.Notice.ConnectionChanged(false);f.Time=2500;f.Notice.ConnectionChanged(true);f.Time=3000;f.Notice.Tick();Assert.Equal("Mando conectado",f.Visible);f.Time=5500;f.Notice.Tick();Assert.Null(f.Visible);}
    [Fact] public void PresentationDoesNotMutateSessionAndIdleIsSilent(){var f=new Fixture();var session=f.Session;f.Notice.ConnectionChanged(false);f.Notice.ConnectionChanged(true);Assert.Same(session,f.Session);Assert.True(f.Active);f.Active=false;f.Notice.Tick();Assert.Null(f.Visible);f.Notice.ConnectionChanged(false);Assert.Equal(2,f.Messages.Count);}
    private sealed class Fixture
    {
        internal readonly object Session=new();
        internal bool Active=true;
        internal bool Physical=true;
        internal long Time;
        internal string? Visible;
        internal readonly List<string> Messages=[];
        internal readonly GameControllerNotice Notice;
        internal Fixture()=>Notice=new(true,()=>Active,s=>{Visible=s;if(s is not null)Messages.Add(s);},()=>Time);
    }
}
