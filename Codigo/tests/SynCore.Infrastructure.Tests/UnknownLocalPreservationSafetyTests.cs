using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class UnknownLocalPreservationSafetyTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-unknown-local-safety-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreviousOrInterruptedSnapshotNeverSubstitutesForCurrentLocalBytes(bool partial)
    {
        var f=await Fixture.Create(root);var game=Guid.NewGuid();
        var active=Directory.CreateDirectory(Path.Combine(root,"active")).FullName;
        await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"current progress");await File.WriteAllTextAsync(Path.Combine(active,"profile.dat"),"current profile");
        var gameRoot=Path.Combine(f.Paths.RecoveryDirectory,game.ToString("N"),"unknown-local");
        var interrupted=Directory.CreateDirectory(Path.Combine(gameRoot,Guid.NewGuid().ToString("N"))).FullName;
        await File.WriteAllTextAsync(Path.Combine(interrupted,"slot.sav"),partial?"current progress":"earlier progress");
        if(!partial)await File.WriteAllTextAsync(Path.Combine(interrupted,"profile.dat"),"earlier profile");

        Assert.True((await f.Service.PreserveUnknownLocalAsync(Health(game,active))).Success);
        var snapshots=Directory.GetDirectories(gameRoot);Assert.Equal(2,snapshots.Length);
        var complete=Assert.Single(snapshots,path=>path!=interrupted);
        Assert.Equal("current progress",await File.ReadAllTextAsync(Path.Combine(complete,"slot.sav")));Assert.Equal("current profile",await File.ReadAllTextAsync(Path.Combine(complete,"profile.dat")));
        Assert.Equal(partial?"current progress":"earlier progress",await File.ReadAllTextAsync(Path.Combine(interrupted,"slot.sav")));
        Assert.Equal(!partial,File.Exists(Path.Combine(interrupted,"profile.dat")));
        var conflict=Assert.Single(await f.Cloud.GetOpenConflictsAsync(game));Assert.Equal("local-preserved-"+Path.GetFileName(complete),conflict.LocalCommitId);
        Assert.Equal("current progress",await File.ReadAllTextAsync(Path.Combine(active,"slot.sav")));
    }

    [Fact]
    public async Task UnchangedRetryReusesVerifiedSnapshotAndChangedSaveGetsAnotherCopy()
    {
        var f=await Fixture.Create(root);var game=Guid.NewGuid();var active=Directory.CreateDirectory(Path.Combine(root,"active")).FullName;
        var file=Path.Combine(active,"slot.sav");await File.WriteAllTextAsync(file,"A");var health=Health(game,active);
        Assert.True((await f.Service.PreserveUnknownLocalAsync(health)).Success);
        var gameRoot=Path.Combine(f.Paths.RecoveryDirectory,game.ToString("N"),"unknown-local");var first=Assert.Single(Directory.GetDirectories(gameRoot));
        var restarted=new SafeRemoteSaveRecoveryService(f.Remote,f.Cloud,new StableSnapshotService(),f.Paths);
        Assert.True((await restarted.PreserveUnknownLocalAsync(health)).Success);Assert.Single(Directory.GetDirectories(gameRoot));
        await File.WriteAllTextAsync(file,"B");Assert.True((await restarted.PreserveUnknownLocalAsync(health)).Success);
        Assert.Equal(2,Directory.GetDirectories(gameRoot).Length);Assert.Equal("A",await File.ReadAllTextAsync(Path.Combine(first,"slot.sav")));
        var second=Assert.Single(Directory.GetDirectories(gameRoot),path=>path!=first);Assert.Equal("B",await File.ReadAllTextAsync(Path.Combine(second,"slot.sav")));Assert.Equal("B",await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task LockedEarlierSnapshotIsKeptAndFreshVerifiedCopyIsCreated()
    {
        var f=await Fixture.Create(root);var game=Guid.NewGuid();var active=Directory.CreateDirectory(Path.Combine(root,"active")).FullName;
        await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"current progress");
        var gameRoot=Path.Combine(f.Paths.RecoveryDirectory,game.ToString("N"),"unknown-local");var earlier=Directory.CreateDirectory(Path.Combine(gameRoot,Guid.NewGuid().ToString("N"))).FullName;
        var lockedFile=Path.Combine(earlier,"slot.sav");await File.WriteAllTextAsync(lockedFile,"earlier progress");
        using(var lease=new FileStream(lockedFile,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
        {
            Assert.True((await f.Service.PreserveUnknownLocalAsync(Health(game,active))).Success);
            var complete=Assert.Single(Directory.GetDirectories(gameRoot),path=>path!=earlier);Assert.Equal("current progress",await File.ReadAllTextAsync(Path.Combine(complete,"slot.sav")));
        }
        Assert.Equal("earlier progress",await File.ReadAllTextAsync(lockedFile));
    }

    private SaveHealthResult Health(Guid game,string active)=>new(game,SaveHealthState.RequiresAttention,"Unknown local",active,Path.Combine(root,"missing-cache"),null,false,"Current",SaveHealthRepairKind.UnknownLocalConflict,"remote-current","remote-package");
    private sealed record Fixture(AppPaths Paths,CloudStateRepository Cloud,FileImmutableCloudStore Remote,SafeRemoteSaveRecoveryService Service)
    {
        public static async Task<Fixture> Create(string root)
        {
            var paths=new AppPaths(false,Path.Combine(root,"data"),deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var cloud=new CloudStateRepository(db);var remote=new FileImmutableCloudStore(Path.Combine(root,"fake-drive"),new SavePackageCodec());
            return new(paths,cloud,remote,new SafeRemoteSaveRecoveryService(remote,cloud,new StableSnapshotService(),paths));
        }
    }
}
