using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DataRootFixV0419Tests : IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"GameSyncHub-v0419-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public void MissingArgumentUsesNormalProfile()
    {
        var paths=AppPaths.FromArguments(false,[],_=>null);
        Assert.False(paths.IsExplicitDataRoot);
        Assert.EndsWith(Path.Combine("SynCore"),paths.Root,StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ValidArgumentUsesExactNormalizedRoot()
    {
        var expected=Path.Combine(root,"Alternate");
        var paths=Explicit(expected);
        Assert.True(paths.IsExplicitDataRoot);
        Assert.Equal(Path.GetFullPath(expected),paths.Root,StringComparer.OrdinalIgnoreCase);
        Assert.Equal("Perfil de validación aislado",paths.ProfileType);
    }

    [Fact]
    public void PathWithSpacesIsSupported()
    {
        var paths=Explicit(Path.Combine(root,"Perfil limpio con espacios"));
        Assert.True(Directory.Exists(paths.Root));
        Assert.Contains("con espacios",paths.Root);
    }

    [Fact]
    public void MissingDirectoryIsCreatedAndProbedWithoutResidue()
    {
        var target=Path.Combine(root,"Created");
        Assert.False(Directory.Exists(target));
        var paths=Explicit(target);
        Assert.True(Directory.Exists(paths.Root));
        Assert.Empty(Directory.GetFiles(paths.Root,".gamesynchub-profile-probe-*"));
    }

    [Fact]
    public void NonWritableRootBlocksStartupWithoutFallback()
    {
        var normal=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"GameSyncHub");
        var error=Assert.Throws<InvalidOperationException>(()=>AppPaths.FromArguments(false,["--data-root",Path.Combine(root,"Denied")],_=>null,_=>throw new UnauthorizedAccessException("denegado")));
        Assert.Contains("no continuará para evitar mezclar configuraciones",error.Message,StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(normal,error.Message,StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RelativeAndMissingValuesAreRejected()
    {
        Assert.Throws<InvalidOperationException>(()=>AppPaths.FromArguments(false,["--data-root","relative"],_=>null));
        Assert.Throws<InvalidOperationException>(()=>AppPaths.FromArguments(false,["--data-root"],_=>null));
        Assert.Throws<InvalidOperationException>(()=>AppPaths.FromArguments(false,["--data-root","--agent"],_=>null));
    }

    [Fact]
    public void DuplicateArgumentAndFileTargetAreRejected()
    {
        Assert.Throws<InvalidOperationException>(()=>AppPaths.FromArguments(false,["--data-root",Path.Combine(root,"A"),"--data-root",Path.Combine(root,"B")],_=>null));
        Directory.CreateDirectory(root);var file=Path.Combine(root,"profile.bin");File.WriteAllText(file,"x");
        Assert.Throws<InvalidOperationException>(()=>AppPaths.FromArguments(false,["--data-root",file],_=>null));
    }

    [Fact]
    public void AllEffectiveStateDirectoriesRemainInsideExplicitRoot()
    {
        var paths=Explicit(Path.Combine(root,"Paths"));paths.EnsureDirectories();
        foreach(var path in StatePaths(paths))
        {
            Assert.StartsWith(paths.Root+Path.DirectorySeparatorChar,path,StringComparison.OrdinalIgnoreCase);
            Assert.True(Directory.Exists(path),path);
        }
    }

    [Fact]
    public async Task SqliteOnboardingGamesAndSessionsAreIsolated()
    {
        var normal=Explicit(Path.Combine(root,"Normal"));var alternate=Explicit(Path.Combine(root,"Alternate"));
        var normalDb=new SqliteDatabase(normal);await normalDb.InitializeAsync();
        await new GameRepository(normalDb).UpsertAsync(new Game{Name="SENTINEL_DEFAULT_PROFILE"});
        await new FirstRunService(normalDb).SaveAsync(new FirstRunState{IsCompleted=true});
        await new GameSessionRepository(normalDb).UpsertAsync(new GameSession{GameId=Guid.NewGuid(),DeviceId=normal.CurrentDeviceId,StartUtc=DateTimeOffset.UtcNow,Status=GameSessionStatus.Completed});

        var alternateDb=new SqliteDatabase(alternate);await alternateDb.InitializeAsync();
        Assert.Empty(await new GameRepository(alternateDb).GetAllAsync());
        Assert.False((await new FirstRunService(alternateDb).GetAsync()).IsCompleted);
        Assert.Empty(await new GameSessionRepository(alternateDb).GetAllAsync());
        Assert.NotEqual(normal.DatabasePath,alternate.DatabasePath);
    }

    [Fact]
    public async Task RestartKeepsOnlyItsOwnData()
    {
        var profile=Path.Combine(root,"Persistent");var first=Explicit(profile);var database=new SqliteDatabase(first);await database.InitializeAsync();
        await new GameRepository(database).UpsertAsync(new Game{Name="ALTERNATE_ONLY"});
        var restarted=Explicit(profile);var reopened=new SqliteDatabase(restarted);await reopened.InitializeAsync();
        Assert.Equal("ALTERNATE_ONLY",Assert.Single(await new GameRepository(reopened).GetAllAsync()).Name);
        Assert.Equal(first.CurrentDeviceId,restarted.CurrentDeviceId);
    }

    [Fact]
    public void MachineIdAndSingleInstanceAreScopedByNormalizedRoot()
    {
        var a=Explicit(Path.Combine(root,"A"));var same=Explicit(Path.Combine(root,"A","."));var sameDifferentCase=Explicit(Path.Combine(root.ToUpperInvariant(),"A"));var b=Explicit(Path.Combine(root,"B"));
        Assert.Equal(a.CurrentDeviceId,same.CurrentDeviceId);Assert.NotEqual(a.CurrentDeviceId,b.CurrentDeviceId);
        Assert.Equal(a.CurrentDeviceId,sameDifferentCase.CurrentDeviceId);
        using var first=new ApplicationInstanceCoordinator(a,"test-user",42);using var restarted=new ApplicationInstanceCoordinator(same,"test-user",42);using var recased=new ApplicationInstanceCoordinator(sameDifferentCase,"test-user",42);using var other=new ApplicationInstanceCoordinator(b,"test-user",42);
        Assert.Equal(first.Identity,restarted.Identity);Assert.Equal(first.Identity,recased.Identity);Assert.NotEqual(first.Identity,other.Identity);
    }

    [Fact]
    public async Task AlternateInitializationDoesNotModifySyntheticNormalProfile()
    {
        var normal=Explicit(Path.Combine(root,"Normal"));var database=new SqliteDatabase(normal);await database.InitializeAsync();
        await new GameRepository(database).UpsertAsync(new Game{Name="SENTINEL_DEFAULT_PROFILE"});
        var before=File.GetLastWriteTimeUtc(normal.DatabasePath);
        await Task.Delay(20);
        var alternate=Explicit(Path.Combine(root,"Alternate"));await new SqliteDatabase(alternate).InitializeAsync();
        Assert.Equal(before,File.GetLastWriteTimeUtc(normal.DatabasePath));
        Assert.Equal("SENTINEL_DEFAULT_PROFILE",Assert.Single(await new GameRepository(database).GetAllAsync()).Name);
    }

    [Fact]
    public void OAuthLogsOperationsMediaCacheConfigAndTempAreProfileLocal()
    {
        var paths=Explicit(Path.Combine(root,"LocalState"));
        Assert.All(new[]{paths.GoogleCredentialsDirectory,paths.LogsDirectory,paths.OperationsDirectory,paths.MediaDirectory,paths.CacheDirectory,paths.ConfigDirectory,paths.TempDirectory},
            path=>Assert.StartsWith(paths.Root+Path.DirectorySeparatorChar,path,StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ExplicitArgumentOverridesLegacyTestEnvironmentRoot()
    {
        var legacy=Path.Combine(root,"Legacy");var explicitRoot=Path.Combine(root,"Explicit");
        var paths=AppPaths.FromArguments(false,["--data-root",explicitRoot],name=>name=="GAMESYNCHUB_TEST_MODE"?"1":name=="GAMESYNCHUB_DATA_ROOT"?legacy:null);
        Assert.Equal(Path.GetFullPath(explicitRoot),paths.Root,StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(legacy,paths.Root,StringComparison.OrdinalIgnoreCase);
    }

    private AppPaths Explicit(string path)=>AppPaths.FromArguments(false,["--data-root",path],_=>null);
    private static IEnumerable<string> StatePaths(AppPaths paths)=>new[]{paths.ConfigDirectory,paths.DataDirectory,paths.CacheDirectory,paths.LogsDirectory,paths.GoogleCredentialsDirectory,paths.OperationsDirectory,paths.TempDirectory,paths.MediaDirectory,paths.AuditDirectory,paths.LibraryAssetsDirectory,paths.JunctionJournalDirectory,paths.SnapshotDirectory,paths.JunctionLockDirectory,paths.SaveCacheDirectory,paths.SyncMetadataDirectory,paths.SyncJournalDirectory,paths.SyncLockDirectory,paths.CloudGamesDirectory,paths.CloudJournalDirectory,paths.CloudPackageDirectory,paths.CloudLockDirectory,paths.RemoteLibraryDirectory,paths.RecoveryDirectory};
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
}
