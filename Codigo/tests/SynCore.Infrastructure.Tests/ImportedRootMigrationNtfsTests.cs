using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ImportedRootMigrationNtfsTests
{
    [Fact]
    [Trait("Category","ExternalJunction")]
    public async Task Verified_saved_child_is_materialized_before_the_exclusive_game_root_is_relinked()
    {
        if(!OperatingSystem.IsWindows()||Environment.GetEnvironmentVariable("GAMESYNCHUB_TEST_MODE")!="1")return;
        var root=Path.Combine(@"C:\GameSyncHub_Test\Junctions","ImportedRootMigration-"+Guid.NewGuid().ToString("N"));
        try
        {
            var paths=new AppPaths(false,deviceIdOverride:Guid.NewGuid(),explicitDataRoot:@"C:\GameSyncHub_Test");paths.EnsureDirectories();
            var database=new SqliteDatabase(paths);await database.InitializeAsync();var operations=new JunctionOperationRepository(database);var service=new WindowsJunctionService(paths,operations,new AuditTrailService(paths,database));
            var manufacturer=Path.Combine(root,"Local","Manufacturer");var game=Path.Combine(manufacturer,"MGSDelta");var other=Path.Combine(manufacturer,"OtherGame");var saved=Path.Combine(game,"Saved");var oldCache=Path.Combine(root,"Cache","legacy-saved");var rootCache=Path.Combine(root,"Cache","root-migration");
            CreateMgsTree(saved);Directory.CreateDirectory(Path.Combine(game,"ShaderCache"));await File.WriteAllTextAsync(Path.Combine(game,"ShaderCache","keep.bin"),"sibling");Directory.CreateDirectory(other);await File.WriteAllTextAsync(Path.Combine(other,"other.sav"),"other");Directory.CreateDirectory(oldCache);var originalGameHash=HashTree(game);var originalGameManifest=TreeManifest(game);var originalSavedHash=HashTree(saved);var otherHash=HashTree(other);
            var gameId=Guid.NewGuid();var child=await service.PrepareAsync(new(gameId,Guid.NewGuid(),paths.CurrentDeviceId,saved,oldCache,true));Assert.True(child.Success,child.Message);Assert.True(IsReparse(saved));Assert.Equal(originalSavedHash,HashTree(saved));

            var materialized=await service.UnlinkKeepingProgressAsync(child.OperationId);Assert.True(materialized.Success,materialized.Message);Assert.False(IsReparse(saved));Assert.Equal(originalSavedHash,HashTree(saved));Assert.Equal(HashTree(saved),HashTree(oldCache));Assert.Equal("sibling",await File.ReadAllTextAsync(Path.Combine(game,"ShaderCache","keep.bin")));var legacy=Assert.IsType<JunctionOperation>(await operations.GetAsync(child.OperationId));var preservedBackup=Path.Combine(root,"Recovery","legacy-child-backup");Directory.CreateDirectory(Path.GetDirectoryName(preservedBackup)!);Directory.Move(legacy.BackupPath,preservedBackup);legacy.BackupPath=preservedBackup;await operations.UpsertAsync(legacy);Assert.Equal(originalSavedHash,HashTree(preservedBackup));
            Directory.CreateDirectory(rootCache);var rootLink=await service.PrepareAsync(new(gameId,Guid.NewGuid(),paths.CurrentDeviceId,game,rootCache,true));Assert.True(rootLink.Success,rootLink.Message);Assert.True(IsReparse(game));Assert.False(IsReparse(Path.Combine(game,"Saved")));Assert.Equal(originalGameManifest,TreeManifest(game));Assert.Equal(otherHash,HashTree(other));Assert.False(Directory.Exists(Path.Combine(game,"MGSDelta")));Assert.False(Directory.Exists(Path.Combine(game,"Saved","Saved")));
            Assert.True((await service.VerifyAsync(rootLink.OperationId)).Success);var duplicateTarget=Path.Combine(root,"Cache","duplicate");var duplicate=await service.PrepareAsync(new(gameId,Guid.NewGuid(),paths.CurrentDeviceId,game,duplicateTarget,true));Assert.False(duplicate.Success);Assert.False(Directory.Exists(duplicateTarget));Assert.True((await service.VerifyAsync(rootLink.OperationId)).Success);Assert.True(Directory.Exists(oldCache));Assert.Equal(HashTree(saved),HashTree(oldCache));

            Assert.True((await service.UnlinkKeepingProgressAsync(rootLink.OperationId)).Success);Assert.False(IsReparse(game));Assert.Equal(originalGameHash,HashTree(game));Assert.Equal(otherHash,HashTree(other));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}
        }
    }

    [Fact]
    [Trait("Category","ExternalJunction")]
    public async Task Interrupted_root_promotion_restores_the_original_tree_without_touching_a_sibling_game()
    {
        if(!OperatingSystem.IsWindows()||Environment.GetEnvironmentVariable("GAMESYNCHUB_TEST_MODE")!="1")return;
        var root=Path.Combine(@"C:\GameSyncHub_Test\Junctions","ImportedRootInterruption-"+Guid.NewGuid().ToString("N"));
        try
        {
            var paths=new AppPaths(false,deviceIdOverride:Guid.NewGuid(),explicitDataRoot:@"C:\GameSyncHub_Test");paths.EnsureDirectories();var database=new SqliteDatabase(paths);await database.InitializeAsync();var service=new WindowsJunctionService(paths,new JunctionOperationRepository(database),new AuditTrailService(paths,database));
            var manufacturer=Path.Combine(root,"Local","Manufacturer");var game=Path.Combine(manufacturer,"MGSDelta");var sibling=Path.Combine(manufacturer,"OtherGame");CreateMgsTree(Path.Combine(game,"Saved"));Directory.CreateDirectory(sibling);await File.WriteAllTextAsync(Path.Combine(sibling,"other.sav"),"untouched");var gameHash=HashTree(game);var siblingHash=HashTree(sibling);Directory.CreateDirectory(Path.Combine(root,"Cache","interrupted"));
            Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT","TargetPromoted");var failed=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,game,Path.Combine(root,"Cache","interrupted"),true));Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT",null);
            Assert.False(failed.Success);Assert.False(IsReparse(game));Assert.Equal(gameHash,HashTree(game));Assert.Equal(siblingHash,HashTree(sibling));Assert.Empty(await service.RecoverIncompleteAsync());
        }
        finally
        {
            Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT",null);SqliteConnection.ClearAllPools();try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}
        }
    }

    private static void CreateMgsTree(string saved)
    {
        Directory.CreateDirectory(Path.Combine(saved,"Config"));Directory.CreateDirectory(Path.Combine(saved,"Logs"));Directory.CreateDirectory(Path.Combine(saved,"SaveGames"));
        File.WriteAllText(Path.Combine(saved,"Config","settings.ini"),"settings");File.WriteAllText(Path.Combine(saved,"Logs","run.log"),"log");File.WriteAllText(Path.Combine(saved,"SaveGames","slot.sav"),"progress");
    }
    private static bool IsReparse(string path)=>(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0;
    private static string HashTree(string root)
    {
        return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(TreeManifest(root))));
    }
    private static string TreeManifest(string root)=>string.Join("\n",Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase).Select(path=>$"{Path.GetRelativePath(root,path).Replace('\\','/')}|{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))}"));
}
