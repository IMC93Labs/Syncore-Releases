using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class FastPreLaunchSaveGuardV058jTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-prelaunch-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task HealthyGamePassesWithoutRepair()
    {
        var fixture=await CreateAsync(SaveHealthState.ProtectionCorrect);
        var result=await fixture.Guard.CheckAndRepairAsync(fixture.GameId);
        Assert.True(result.Success);Assert.False(result.Repaired);Assert.Equal(0,fixture.Repair.Calls);
    }

    [Theory]
    [InlineData(SaveHealthRepairKind.MissingJunction)]
    [InlineData(SaveHealthRepairKind.BrokenJunction)]
    public async Task MissingOrBrokenJunctionIsRepairedAndThenPasses(SaveHealthRepairKind kind)
    {
        var fixture=await CreateAsync(SaveHealthState.Repairable,kind);var before=await File.ReadAllBytesAsync(fixture.CacheFile);
        var result=await fixture.Guard.CheckAndRepairAsync(fixture.GameId);
        Assert.True(result.Success);Assert.True(result.Repaired);Assert.Equal(1,fixture.Repair.Calls);Assert.Equal(before,await File.ReadAllBytesAsync(fixture.CacheFile));
    }

    [Theory]
    [InlineData("Hay una carpeta real inesperada donde debería existir el junction.")]
    [InlineData("No se encuentra el SaveCache local.")]
    [InlineData("Existe una partida local sin base reconocida.")]
    public async Task AmbiguousLocalStatesBlockWithoutRepair(string message)
    {
        var fixture=await CreateAsync(SaveHealthState.RequiresAttention,SaveHealthRepairKind.None,message);
        var result=await fixture.Guard.CheckAndRepairAsync(fixture.GameId);
        Assert.False(result.Success);Assert.Equal(message,result.Message);Assert.Equal(0,fixture.Repair.Calls);
    }

    [Fact]
    public async Task KnownDivergenceBlocksBeforeAnyRepair()
    {
        var fixture=await CreateAsync(SaveHealthState.ProtectionCorrect,saveSetState:CloudEngineState.Conflict);
        var result=await fixture.Guard.CheckAndRepairAsync(fixture.GameId);
        Assert.False(result.Success);Assert.Contains("conflicto",result.Message,StringComparison.OrdinalIgnoreCase);Assert.Equal(0,fixture.Health.Calls);Assert.Equal(0,fixture.Repair.Calls);
    }

    [Fact]
    public async Task SimultaneousMissingJunctionChecksPerformOnlyOneRepairPerGame()
    {
        var fixture=await CreateAsync(SaveHealthState.Repairable,SaveHealthRepairKind.MissingJunction);fixture.Repair.Delay=TimeSpan.FromMilliseconds(80);
        var results=await Task.WhenAll(fixture.Guard.CheckAndRepairAsync(fixture.GameId),fixture.Guard.CheckAndRepairAsync(fixture.GameId));
        Assert.All(results,result=>Assert.True(result.Success));Assert.Equal(1,fixture.Repair.Calls);
    }

    [Fact]
    public void LaunchPathChecksRemoteVersionsAndKeepsLocalOnlyRecoveryAvailable()
    {
        var codigo=FindCodigo();var coordinator=File.ReadAllText(Path.Combine(codigo,"src","SynCore.Infrastructure","ProtectedGameLaunchCoordinator.cs"));
        Assert.Contains("PrepareForPlayAsync(gameId",coordinator);Assert.DoesNotContain("PrepareForPlayLocalAsync",coordinator);
        var engine=File.ReadAllText(Path.Combine(codigo,"src","SynCore.Infrastructure","ResilientCloudEngine.cs"));var start=engine.IndexOf("Task<CloudEngineResult> PrepareForPlayLocalAsync(",StringComparison.Ordinal);var end=engine.IndexOf("Task<CloudEngineResult> CompleteSessionAsync(",start,StringComparison.Ordinal);var local=engine[start..end];Assert.DoesNotContain("remote.",local);
    }

    [Fact]
    public async Task HealthyLocalPreflightDoesNotCallDrive()
    {
        var paths=new AppPaths(false,Path.Combine(root,"local-engine"));var db=new SqliteDatabase(paths);await db.InitializeAsync();var game=Guid.NewGuid();var active=Directory.CreateDirectory(Path.Combine(paths.Root,"cache")).FullName;await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"sano");var state=new CloudStateRepository(db);await state.UpsertSaveSetAsync(new GameSaveSet{GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.Synced,HasValidLocalCopy=true,Sources=[new SaveSource{ActivePath=active,OriginalPath=active,Verified=true}]});
        var engine=new ResilientCloudEngine(state,new DurableCloudJournalStore(paths),new StableSnapshotService(),new SavePackageCodec(),new ForbiddenRemote(),paths,new AuditTrailService(paths,db));var result=await engine.PrepareForPlayLocalAsync(game);
        Assert.True(result.Success);Assert.True(result.CanPlay);
    }

    private async Task<Fixture> CreateAsync(SaveHealthState state,SaveHealthRepairKind kind=SaveHealthRepairKind.None,string message="Correcto",CloudEngineState saveSetState=CloudEngineState.Synced)
    {
        var paths=new AppPaths(false,Path.Combine(root,Guid.NewGuid().ToString("N")));var db=new SqliteDatabase(paths);await db.InitializeAsync();var profiles=new SaveProfileRepository(db);var cloud=new CloudStateRepository(db);var game=Guid.NewGuid();var cache=Directory.CreateDirectory(Path.Combine(paths.Root,"cache")).FullName;var cacheFile=Path.Combine(cache,"slot.sav");await File.WriteAllTextAsync(cacheFile,"contenido protegido");
        await profiles.UpsertAsync(new SaveProfile{GameId=game,DeviceId=paths.CurrentDeviceId,NormalizedPath=Path.Combine(paths.Root,"save"),LocalCachePath=cache,JunctionTarget=cache,ModifiedUtc=DateTimeOffset.UtcNow});
        await cloud.UpsertSaveSetAsync(new GameSaveSet{GameId=game,DeviceId=paths.CurrentDeviceId,State=saveSetState,Sources=[new SaveSource{ActivePath=cache,OriginalPath=cache,Verified=true}]});
        var health=new FakeHealth(state,kind,message,game,paths,cache);var repair=new FakeRepair(health);return new(game,new FastPreLaunchSaveGuard(profiles,cloud,health,repair,paths),health,repair,cacheFile);
    }

    private sealed record Fixture(Guid GameId,FastPreLaunchSaveGuard Guard,FakeHealth Health,FakeRepair Repair,string CacheFile);
    private sealed class FakeHealth(SaveHealthState state,SaveHealthRepairKind kind,string message,Guid game,AppPaths paths,string cache):ISaveHealthCheckService
    {
        public int Calls{get;private set;}public bool Repaired{get;set;}
        public Task<SaveHealthResult> CheckAsync(SaveHealthCheckRequest request,CancellationToken ct=default){Calls++;var actual=Repaired?SaveHealthState.ProtectionCorrect:state;var repair=Repaired?SaveHealthRepairKind.None:kind;return Task.FromResult(new SaveHealthResult(game,actual,Repaired?"Correcto":message,Path.Combine(paths.Root,"save"),cache,cache,false,"No disponible",repair));}
    }
    private sealed class FakeRepair(FakeHealth health):ISafeSaveRepairService
    {
        private int calls;public int Calls=>calls;public TimeSpan Delay{get;set;}public async Task<SafeSaveRepairResult> RepairAsync(SaveHealthResult value,CancellationToken ct=default){Interlocked.Increment(ref calls);if(Delay>TimeSpan.Zero)await Task.Delay(Delay,ct);health.Repaired=true;return new SafeSaveRepairResult(true,"Reparado");}
        public Task<IReadOnlyDictionary<Guid,SafeSaveRepairResult>> RepairAllAsync(IEnumerable<SaveHealthResult> values,CancellationToken ct=default)=>throw new NotSupportedException();
    }
    private sealed class ForbiddenRemote:IImmutableCloudStore
    {
        private static Task<T> Fail<T>()=>Task.FromException<T>(new InvalidOperationException("Drive no debe consultarse durante el lanzamiento"));
        public Task<RemoteCloudState?> ReadStateAsync(Guid gameId,CancellationToken ct=default)=>Fail<RemoteCloudState?>();public Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid gameId,CancellationToken ct=default)=>Fail<IReadOnlyList<RemoteCommit>>();public Task PutPackageAsync(SavePackageRecord package,CancellationToken ct=default)=>Fail<bool>();public Task<Stream> OpenPackageAsync(Guid gameId,string packageId,CancellationToken ct=default)=>Fail<Stream>();public Task PutCommitAsync(RemoteCommit commit,CancellationToken ct=default)=>Fail<bool>();public Task WriteStateAsync(RemoteCloudState state,CancellationToken ct=default)=>Fail<bool>();public Task<SessionLease?> ReadLeaseAsync(Guid gameId,CancellationToken ct=default)=>Fail<SessionLease?>();public Task WriteLeaseAsync(SessionLease lease,CancellationToken ct=default)=>Fail<bool>();public Task<IReadOnlyList<string>> CollectGarbageAsync(Guid gameId,IReadOnlySet<string> retainedPackageIds,DateTimeOffset olderThan,CancellationToken ct=default)=>Fail<IReadOnlyList<string>>();
    }
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}
    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}
}
