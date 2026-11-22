using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SessionLeaseRenewalTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-lease-renewal-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();try{Directory.Delete(root,true);}catch{}}

    private async Task<(ResilientCloudEngine Engine,FileImmutableCloudStore Store,CloudStateRepository Repository,AppPaths Paths,Guid Game)> CreateAsync()
    {
        var game=Guid.NewGuid();var paths=new AppPaths(false,Path.Combine(root,"local"),deviceIdOverride:Guid.NewGuid());var db=new SqliteDatabase(paths);await db.InitializeAsync();var repo=new CloudStateRepository(db);
        var active=Directory.CreateDirectory(Path.Combine(root,"active")).FullName;await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"A");
        await repo.UpsertSaveSetAsync(new GameSaveSet{Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new SaveSource{SaveSetId=CloudIdentity.SaveSetId(game),ActivePath=active,OriginalPath=active,Verified=true}]});
        var store=new FileImmutableCloudStore(Path.Combine(root,"remote"),new SavePackageCodec());
        var engine=new ResilientCloudEngine(repo,new DurableCloudJournalStore(paths),new StableSnapshotService(),new SavePackageCodec(),store,paths,new AuditTrailService(paths,db));
        Assert.True((await engine.ProtectInitialAsync(game)).Success);return(engine,store,repo,paths,game);
    }

    [Fact]
    public async Task Renewal_extends_only_the_own_playing_lease()
    {
        var f=await CreateAsync();Assert.True((await f.Engine.PrepareForPlayAsync(f.Game)).Success);
        var session=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;
        var before=(await f.Store.ReadLeaseAsync(f.Game))!;Assert.Equal("Playing",before.State);
        await Task.Delay(80);Assert.True(await f.Engine.RenewSessionLeaseAsync(f.Game,session));
        var after=(await f.Store.ReadLeaseAsync(f.Game))!;
        Assert.True(after.ExpiresUtc>before.ExpiresUtc);Assert.Equal(before.SessionId,after.SessionId);Assert.Equal(before.DeviceId,after.DeviceId);Assert.Equal(before.StartedUtc,after.StartedUtc);Assert.Equal("Playing",after.State);
    }

    [Fact]
    public async Task Renewal_never_touches_a_foreign_lease_or_a_different_session()
    {
        var f=await CreateAsync();Assert.True((await f.Engine.PrepareForPlayAsync(f.Game)).Success);
        var session=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;
        Assert.False(await f.Engine.RenewSessionLeaseAsync(f.Game,Guid.NewGuid()));
        var foreign=new SessionLease{GameId=f.Game,SaveSetId=CloudIdentity.SaveSetId(f.Game),DeviceId=Guid.NewGuid(),SessionId=Guid.NewGuid(),BaseCommitId="foreign",StartedUtc=DateTimeOffset.UtcNow,ExpiresUtc=DateTimeOffset.UtcNow.AddMinutes(1),State="Playing"};
        await f.Store.WriteLeaseAsync(foreign);
        Assert.False(await f.Engine.RenewSessionLeaseAsync(f.Game,session));
        var observed=(await f.Store.ReadLeaseAsync(f.Game))!;Assert.Equal(foreign.SessionId,observed.SessionId);Assert.Equal(foreign.DeviceId,observed.DeviceId);Assert.Equal(foreign.ExpiresUtc,observed.ExpiresUtc);
    }

    [Fact]
    public async Task Renewal_does_not_create_a_lease_for_local_only_sessions()
    {
        var f=await CreateAsync();Assert.True((await f.Engine.PrepareForPlayLocalAsync(f.Game)).Success);
        var session=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;
        var existing=await f.Store.ReadLeaseAsync(f.Game);
        Assert.False(await f.Engine.RenewSessionLeaseAsync(f.Game,session));
        Assert.Equal(existing?.ExpiresUtc,(await f.Store.ReadLeaseAsync(f.Game))?.ExpiresUtc);
    }
}
