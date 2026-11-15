using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class AppPathsDataRootMigrationTests : IDisposable
{
    private readonly string local=Path.Combine(Path.GetTempPath(),"syncore-data-root-test-"+Guid.NewGuid().ToString("N"));

    [Fact] public void Clean_install_uses_SynCore_without_creating_legacy_data()
    {
        var paths=new AppPaths(false,local);
        Assert.Equal(Path.Combine(local,"SynCore"),paths.Root);
        Assert.Equal(Path.Combine(paths.Root,"Credentials"),paths.GoogleCredentialsDirectory);
        Assert.StartsWith(paths.Root,paths.DatabasePath,StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(paths.Root,paths.CloudGamesDirectory,StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(paths.Root,paths.CloudJournalDirectory,StringComparison.OrdinalIgnoreCase);
        paths.MigrateLegacyDataRoot();paths.EnsureDirectories();
        Assert.False(Directory.Exists(Path.Combine(local,"GameSyncHub")));
    }

    [Fact] public void Legacy_copy_preserves_identity_journals_cache_credentials_and_logs_across_restart()
    {
        var old=Path.Combine(local,"GameSyncHub");var paths=new AppPaths(false,local);
        Write(old,"Data/gamesynchub.db","library-and-identity");Write(old,"Credentials/account.json","oauth-ciphertext");Write(old,"CloudJournals/pending.json","pending-operation");Write(old,"CloudGames/game/Devices/device/ActiveSave/save.dat","protected-save");Write(old,"Logs/old.log","old-log");
        paths.MigrateLegacyDataRoot();paths.EnsureDirectories();
        Assert.Equal("library-and-identity",Read(paths.Root,"Data/gamesynchub.db"));
        Assert.Equal("oauth-ciphertext",Read(paths.Root,"Credentials/account.json"));
        Assert.Equal("pending-operation",Read(paths.Root,"CloudJournals/pending.json"));
        Assert.Equal("protected-save",Read(paths.Root,"CloudGames/game/Devices/device/ActiveSave/save.dat"));
        Assert.Equal("old-log",Read(paths.Root,"LegacyLogs/old.log"));
        Assert.Equal("protected-save",Read(old,"CloudGames/game/Devices/device/ActiveSave/save.dat"));
        var restarted=new AppPaths(false,local);Assert.Equal(paths.CurrentDeviceId,restarted.CurrentDeviceId);
        restarted.MigrateLegacyDataRoot();Assert.Equal("pending-operation",Read(restarted.Root,"CloudJournals/pending.json"));
    }

    [Fact] public void Interrupted_copy_resumes_and_never_overwrites_distinct_existing_data()
    {
        var old=Path.Combine(local,"GameSyncHub");var paths=new AppPaths(false,local);
        Write(old,"Data/gamesynchub.db","old-library");Write(old,"CloudJournals/pending.json","old-journal");
        Write(paths.Root,".legacy-data-copying","pending");Write(paths.Root,"Data/gamesynchub.db","old-library");
        paths.MigrateLegacyDataRoot();Assert.Equal("old-journal",Read(paths.Root,"CloudJournals/pending.json"));
        var other=Path.Combine(local,"other");var otherPaths=new AppPaths(false,other);Write(Path.Combine(other,"GameSyncHub"),"CloudJournals/pending.json","legacy");Write(otherPaths.Root,"CloudJournals/pending.json","new");
        Assert.Throws<InvalidDataException>(()=>otherPaths.MigrateLegacyDataRoot());Assert.Equal("new",Read(otherPaths.Root,"CloudJournals/pending.json"));
    }

    [Fact] public void Established_new_profile_does_not_merge_a_separate_legacy_library()
    {
        var paths=new AppPaths(false,local);Write(paths.Root,"Data/gamesynchub.db","new-library");Write(Path.Combine(local,"GameSyncHub"),"Data/gamesynchub.db","old-library");
        paths.MigrateLegacyDataRoot();Assert.Equal("new-library",Read(paths.Root,"Data/gamesynchub.db"));
        Assert.Equal("old-library",Read(Path.Combine(local,"GameSyncHub"),"Data/gamesynchub.db"));
    }

    [Fact] public void Demo_migrates_only_its_own_legacy_profile()
    {
        var demo=new AppPaths(true,local);Write(Path.Combine(local,"GameSyncHub","Demo"),"Data/gamesynchub.db","old-demo");Write(Path.Combine(local,"GameSyncHub"),"Data/gamesynchub.db","old-normal");
        demo.MigrateLegacyDataRoot();Assert.Equal(Path.Combine(local,"SynCore","Demo"),demo.Root);
        Assert.Equal("old-demo",Read(demo.Root,"Data/gamesynchub.db"));Assert.False(File.Exists(Path.Combine(local,"SynCore","Data","gamesynchub.db")));
        Assert.Equal("old-normal",Read(Path.Combine(local,"GameSyncHub"),"Data/gamesynchub.db"));
    }

    [Fact] public void Previous_protection_recognizes_managed_caches_in_both_data_roots()
    {
        var game=Guid.NewGuid();var method=typeof(ConfigureThisDeviceService).GetMethod("PreviousProtectionBelongsToGame",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!;
        foreach(var name in new[]{"SynCore","GameSyncHub"})
        {
            var target=Path.Combine(local,name,"CloudGames",game.ToString("N"),"Devices","device","ActiveSave");Write(target,"slot.sav","save");
            Assert.True((bool)method.Invoke(null,[game,target])!);
        }
        var other=Path.Combine(local,"Other","CloudGames",game.ToString("N"),"ActiveSave");Write(other,"slot.sav","save");Assert.False((bool)method.Invoke(null,[game,other])!);
    }

    private static void Write(string root,string relative,string content){var path=Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar));Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllText(path,content);}
    private static string Read(string root,string relative)=>File.ReadAllText(Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar)));
    public void Dispose(){if(Directory.Exists(local))Directory.Delete(local,true);}
}
