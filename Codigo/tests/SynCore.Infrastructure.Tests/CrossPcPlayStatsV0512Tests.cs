using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class CrossPcPlayStatsV0512Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-stats-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Pc1Pc2OfflineReconnectAndNewPcAccumulateSessionsExactlyOnce()
    {
        var remote=Path.Combine(root,"drive");var gameId=Guid.NewGuid();var otherId=Guid.NewGuid();var pc1=await Context.CreateAsync(Path.Combine(root,"pc1"),remote);await pc1.AddGameAsync(gameId,"Juego A",TimeSpan.FromMinutes(30));await pc1.AddGameAsync(otherId,"Juego B",TimeSpan.Zero);
        await pc1.AddSessionAsync(gameId,"2026-08-01T10:00:00Z",TimeSpan.FromHours(1));await pc1.AddSessionAsync(gameId,"2026-08-02T10:00:00Z",TimeSpan.FromHours(2));await pc1.AddSessionAsync(otherId,"2026-08-03T10:00:00Z",TimeSpan.FromMinutes(20));await pc1.Service.SynchronizeAsync();

        var pc2=await Context.CreateAsync(Path.Combine(root,"pc2"),remote);var recovered=await pc2.Service.SynchronizeAsync();Assert.Equal(2,recovered.Imported);var game=await pc2.RequireAsync(gameId);Assert.Equal(TimeSpan.FromHours(3),game.TrackedPlayTime);Assert.Equal(TimeSpan.FromMinutes(30),game.ImportedPlayTime);Assert.Equal(2,game.TotalSessionCount);Assert.Equal(DateTimeOffset.Parse("2026-08-02T12:00:00Z"),game.LastPlayedUtc);Assert.Equal(3,(await pc2.Sessions.GetAllAsync()).Count);

        await pc2.AddSessionAsync(gameId,"2026-08-04T10:00:00Z",TimeSpan.FromHours(4));await pc2.Service.SynchronizeAsync();game=await pc2.RequireAsync(gameId);Assert.Equal(TimeSpan.FromHours(7.5),game.TrackedPlayTime+game.ImportedPlayTime);Assert.Equal(3,game.TotalSessionCount);
        await pc1.Service.SynchronizeAsync();var onPc1=await pc1.RequireAsync(gameId);Assert.Equal(TimeSpan.FromHours(7.5),onPc1.TrackedPlayTime+onPc1.ImportedPlayTime);Assert.Equal(3,onPc1.TotalSessionCount);await pc1.Service.SynchronizeAsync();Assert.Equal(TimeSpan.FromHours(7.5),(await pc1.RequireAsync(gameId)).TrackedPlayTime+(await pc1.RequireAsync(gameId)).ImportedPlayTime);

        await pc2.AddSessionAsync(gameId,"2026-08-05T10:00:00Z",TimeSpan.FromMinutes(45));var reopened=await Context.OpenAsync(pc2.Paths,remote);Assert.Equal(TimeSpan.FromHours(8.25),(await reopened.RequireAsync(gameId)).TrackedPlayTime+(await reopened.RequireAsync(gameId)).ImportedPlayTime);await reopened.Service.SynchronizeAsync();await pc1.Service.SynchronizeAsync();Assert.Equal(TimeSpan.FromHours(8.25),(await pc1.RequireAsync(gameId)).TrackedPlayTime+(await pc1.RequireAsync(gameId)).ImportedPlayTime);Assert.Equal(4,(await pc1.RequireAsync(gameId)).TotalSessionCount);

        var pc3=await Context.CreateAsync(Path.Combine(root,"pc3"),remote);await pc3.Service.SynchronizeAsync();var final=await pc3.RequireAsync(gameId);Assert.Equal(TimeSpan.FromHours(8.25),final.TrackedPlayTime+final.ImportedPlayTime);Assert.Equal(4,final.TotalSessionCount);Assert.Equal(DateTimeOffset.Parse("2026-08-05T10:45:00Z"),final.LastPlayedUtc);var other=await pc3.RequireAsync(otherId);Assert.Equal(TimeSpan.FromMinutes(20),other.TrackedPlayTime);Assert.Equal(1,other.TotalSessionCount);Assert.Equal(2,(await pc3.Games.GetAllAsync()).Count);
    }

    [Fact]
    public async Task CatalogContainsOnlyPortableDeduplicatedUsageData()
    {
        var remote=Path.Combine(root,"portable");var id=Guid.NewGuid();var pc=await Context.CreateAsync(Path.Combine(root,"source"),remote);await pc.AddGameAsync(id,"Portable",TimeSpan.Zero);var session=await pc.AddSessionAsync(id,"2026-08-06T10:00:00Z",TimeSpan.FromMinutes(90));await pc.Service.SynchronizeAsync();await pc.Service.SynchronizeAsync();var catalog=await new FileRemoteLibraryCatalogStore(remote).ReadAsync();var entry=Assert.Single(catalog!.Games);var usage=Assert.Single(entry.PlaySessions);Assert.Equal(session.Id,usage.SessionId);Assert.Equal(1,entry.TotalSessionCount);Assert.Null(entry.LastKnownExecutablePathHint);Assert.Null(entry.LastKnownSavePathHint);var json=System.Text.Json.JsonSerializer.Serialize(catalog);Assert.DoesNotContain(pc.Paths.Root,json,StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}

    private sealed record Context(AppPaths Paths,GameRepository Games,GameSessionRepository Sessions,RemoteLibraryService Service)
    {
        public static async Task<Context> CreateAsync(string path,string remote){var paths=new AppPaths(false,path,deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();return await OpenAsync(paths,remote);}
        public static async Task<Context> OpenAsync(AppPaths paths,string remote){var db=new SqliteDatabase(paths);await db.InitializeAsync();var games=new GameRepository(db);var sessions=new GameSessionRepository(db);var service=new RemoteLibraryService(new FileRemoteLibraryCatalogStore(remote),games,new GameInstallationRepository(db),new CloudStateRepository(db),paths,sessions:sessions);return new(paths,games,sessions,service);}
        public async Task AddGameAsync(Guid id,string name,TimeSpan imported){await Games.UpsertAsync(new Game{Id=id,Name=name,SortName=name,ImportedPlayTime=imported});}
        public async Task<GameSession> AddSessionAsync(Guid gameId,string start,TimeSpan duration){var game=await RequireAsync(gameId);var began=DateTimeOffset.Parse(start);var session=new GameSession{GameId=gameId,DeviceId=Paths.CurrentDeviceId,StartUtc=began,EndUtc=began+duration,LastHeartbeatUtc=began+duration,Duration=duration,Status=GameSessionStatus.Completed,CompletedNormally=true,PlayTimeApplied=true};await Sessions.UpsertAsync(session);game.TrackedPlayTime+=duration;game.TotalSessionCount++;game.LastPlayedUtc=session.EndUtc;await Games.UpsertAsync(game);return session;}
        public async Task<Game> RequireAsync(Guid id)=>await Games.GetAsync(id)??throw new InvalidOperationException("Juego ausente");
    }
}
