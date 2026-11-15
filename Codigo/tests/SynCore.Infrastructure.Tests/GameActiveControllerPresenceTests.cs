using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class GameActiveControllerPresenceTests
{
    [Fact] public async Task GameActiveDisconnectDoesNotRequestExit()
    {using var f=await Fixture.Create();f.Change(false);Assert.Equal(0,f.Exits);Assert.Equal(0,f.Delays);}

    [Fact] public async Task GameActiveDisconnectKeepsSessionActive()
    {using var f=await Fixture.Create();var session=f.Session;f.Change(false);Assert.Same(session,f.Session);Assert.Null(f.Session.EndUtc);Assert.Equal(GameSessionStatus.Running,f.Session.Status);}

    [Fact] public async Task GameActiveDisconnectKeepsLeaseAcquired()
    {using var f=await Fixture.Create();f.Change(false);Assert.Equal(0,f.Virtual.Stops);Assert.Equal(ControllerVirtualizationState.Forwarding,f.Virtual.State);await f.Leases.ReleaseAsync(f.Lease,"GameEnded");Assert.Equal(1,f.Virtual.Stops);}

    [Fact] public async Task ReconnectKeepsSameSessionAndConsumer()
    {using var f=await Fixture.Create();var session=f.Session;var lease=f.Lease;for(var i=0;i<10;i++){f.Change(false);f.Change(true);}Assert.Same(session,f.Session);Assert.Same(lease,f.Lease);Assert.Equal(1,f.Virtual.Prepares);Assert.Equal(0,f.Virtual.Stops);}

    [Fact] public async Task ReconnectDoesNotRequestNewLaunchOrIntro()
    {using var f=await Fixture.Create();f.ConsoleOpen=false;f.Change(false);f.Change(true);f.Change(true);Assert.Equal(0,f.Entries);Assert.Equal(0,f.Exits);Assert.Equal(1,f.Virtual.Prepares);}

    [Fact] public async Task ConsoleIdleDisconnectStillExits()
    {using var f=await Fixture.Create();f.Session.EndUtc=DateTimeOffset.UtcNow;f.Change(false);Assert.Equal(1,f.Exits);Assert.Equal(1,f.Delays);Assert.False(f.ConsoleOpen);}

    private sealed class Fixture:IDisposable
    {
        internal readonly GameSession Session=new(){Status=GameSessionStatus.Running};
        internal readonly FakeVirtualSession Virtual=new();
        internal readonly ControllerVirtualizationLeases Leases;
        internal ControllerVirtualizationLease? Lease;
        internal readonly ControllerAutoModeCoordinator Auto;
        internal bool ConsoleOpen=true;
        internal int Entries,Exits,Delays;
        private Fixture()
        {
            Leases=new(Virtual);
            Auto=new(()=>true,()=>ConsoleOpen,()=>Entries++,()=>{Exits++;ConsoleOpen=false;},
                (_,_)=>{Delays++;return Task.CompletedTask;},()=>Session.EndUtc is null);
        }
        internal static async Task<Fixture> Create(){var f=new Fixture();f.Lease=await f.Leases.AcquireAsync(f.Session.GameId);return f;}
        internal void Change(bool connected)=>Auto.HandleConnectionChanged(connected);
        public void Dispose()=>Auto.Dispose();
    }

    private sealed class FakeVirtualSession:IControllerVirtualizationSession
    {
        internal int Prepares,Stops;
        public ControllerVirtualizationState State{get;private set;}
        public Task<ControllerVirtualizationPreparation> PrepareAsync(Guid gameId,CancellationToken ct=default)
        {Prepares++;State=ControllerVirtualizationState.Forwarding;return Task.FromResult(new ControllerVirtualizationPreparation(true,"Fake"));}
        public Task StopAsync(string reason,CancellationToken ct=default)
        {Stops++;State=ControllerVirtualizationState.Idle;return Task.CompletedTask;}
    }
}
