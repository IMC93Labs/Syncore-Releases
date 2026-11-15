using System.Security.Cryptography;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SaveProfileHotfixTests:IDisposable
{
    private readonly string temp=Path.Combine(Path.GetTempPath(),"GameSyncHubSaveHotfixTests",Guid.NewGuid().ToString("N"));
    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        for(var attempt=0;attempt<3&&Directory.Exists(temp);attempt++)
        {
            try { Directory.Delete(temp,true); }
            catch(IOException) when(attempt<2) { Thread.Sleep(50); }
        }
    }

    [Fact] public async Task DuplicateAssociationRejectsTrailingSlashCaseAndConcurrentExecution()
    {
        var context=await CreateAsync();var game=new Game{Name="Duplicados"};await context.Library.SaveAsync(game,null);var folder=Path.Combine(temp,"Game","Saves");Directory.CreateDirectory(folder);var marker=Path.Combine(folder,"slot.sav");await File.WriteAllTextAsync(marker,"intacto");var before=Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(marker)));
        var first=await context.Library.AssociateSavePathAsync(game.Id,folder,false);Assert.Equal(SaveProfileAssociationStatus.Associated,first.Status);
        var trailing=await context.Library.AssociateSavePathAsync(game.Id,folder+Path.DirectorySeparatorChar,false);Assert.Equal(SaveProfileAssociationStatus.Duplicate,trailing.Status);
        var casing=await context.Library.AssociateSavePathAsync(game.Id,folder.ToUpperInvariant(),false);Assert.Equal(SaveProfileAssociationStatus.Duplicate,casing.Status);
        var parallel=await Task.WhenAll(context.Library.AssociateSavePathAsync(game.Id,folder,false),context.Library.AssociateSavePathAsync(game.Id,folder,false));Assert.DoesNotContain(parallel,value=>value.Status==SaveProfileAssociationStatus.Associated);
        Assert.Single(await context.Profiles.GetByGameAsync(game.Id));Assert.Equal(before,Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(marker))));Assert.False(Directory.Exists(Path.Combine(folder,"junction")));Assert.False(Directory.Exists(Path.Combine(folder,"snapshots")));
        var events=await context.Audit.ReadAsync();Assert.Single(events,value=>value.EventType=="SaveProfileAssociated");Assert.Contains(events,value=>value.EventType=="SaveProfileAssociationSkippedDuplicate");
    }

    [Fact] public async Task BlockedAndUnexpectedPathValidationReturnControlledResults()
    {
        var context=await CreateAsync();var game=new Game{Name="Seguridad"};await context.Library.SaveAsync(game,null);var root=Path.GetPathRoot(Environment.SystemDirectory)!;
        Assert.Equal(SaveProfileAssociationStatus.Blocked,(await context.Library.AssociateSavePathAsync(game.Id,root,true)).Status);Assert.Empty(await context.Profiles.GetByGameAsync(game.Id));
        var throwing=new LibraryService(context.Games,context.Installations,context.Categories,context.Profiles,new ThrowingPathSafetyService(),context.Audit,context.Database,context.Paths);
        var result=throwing.EvaluateSavePath("C:\\sin-acceso");Assert.Equal(PathSafetyLevel.Blocked,result.Level);Assert.Contains("No se pudo validar",result.Reasons[0]);
    }

    [Fact] public async Task MigrationCreatesVerifiedBackupConsolidatesDuplicatesAndKeepsAuditValid()
    {
        var paths=new AppPaths(false,Path.Combine(temp,"Migration"));var game=Guid.NewGuid();var device=paths.CurrentDeviceId;var folder=Path.Combine(temp,"Existing","Saves");var first=Guid.NewGuid();await SeedVersionTwoAsync(paths,game,device,folder,first);
        var database=new SqliteDatabase(paths);await database.InitializeAsync();Assert.NotNull(database.LastPreMigrationBackupPath);Assert.True(File.Exists(database.LastPreMigrationBackupPath));Assert.Single(database.LastSaveProfileConsolidations);
        var profiles=new SaveProfileRepository(database);var profile=Assert.Single(await profiles.GetByGameAsync(game));Assert.Equal("Con datos",profile.DetectionSource);Assert.Equal("repo",profile.RepositoryPath);Assert.Equal(10,await SchemaVersionAsync(database));
        await using(var connection=database.CreateConnection()){await connection.OpenAsync();var command=connection.CreateCommand();command.CommandText="SELECT COUNT(*) FROM sqlite_master WHERE type='index' AND name='UX_SaveProfiles_GameDevicePath'";Assert.Equal(1,Convert.ToInt32(await command.ExecuteScalarAsync()));}
        var audit=new AuditTrailService(paths,database);foreach(var item in database.LastSaveProfileConsolidations)await audit.AppendAsync(new AuditEntry{EventType="DuplicateSaveProfilesConsolidated",GameId=item.GameId,DeviceId=item.DeviceId,PortablePath=item.PortablePath,Operation="Migration3ConsolidateExactDuplicates",Result="Completed",Message="Consolidación de prueba",CorrelationId=item.CorrelationId});Assert.True((await audit.VerifyAsync()).IsValid);
        await database.InitializeAsync();Assert.Single(await profiles.GetByGameAsync(game));Assert.Empty(database.LastSaveProfileConsolidations);
    }

    [Fact] public async Task BackupFailurePreventsMigrationAndLeavesSchemaUntouched()
    {
        var paths=new AppPaths(false,Path.Combine(temp,"BackupFailure"));await SeedVersionTwoAsync(paths,Guid.NewGuid(),paths.CurrentDeviceId,Path.Combine(temp,"Safe","Saves"),Guid.NewGuid(),false);var database=new SqliteDatabase(paths,backupService:new FailingBackupService());
        await Assert.ThrowsAsync<InvalidOperationException>(()=>database.InitializeAsync());Assert.Equal(2,await SchemaVersionAsync(database));
        await using var connection=database.CreateConnection();await connection.OpenAsync();var command=connection.CreateCommand();command.CommandText="SELECT COUNT(*) FROM pragma_table_info('SaveProfiles') WHERE name='NormalizedPath'";Assert.Equal(0,Convert.ToInt32(await command.ExecuteScalarAsync()));
    }

    [Fact] public async Task DatabaseUniqueIndexComplementsApplicationDuplicateCheck()
    {
        var context=await CreateAsync();var game=new Game{Name="Índice"};await context.Library.SaveAsync(game,null);var folder=Path.Combine(temp,"Unique","Saves");var safety=context.Library.EvaluateSavePath(folder);var one=new SaveProfile{GameId=game.Id,DeviceId=context.Paths.CurrentDeviceId,OriginalPathTemplate=folder,NormalizedPath=safety.NormalizedPath};var two=new SaveProfile{GameId=game.Id,DeviceId=context.Paths.CurrentDeviceId,OriginalPathTemplate=folder+Path.DirectorySeparatorChar,NormalizedPath=safety.NormalizedPath?.ToUpperInvariant()};Assert.True(await context.Profiles.TryAddAsync(one));Assert.False(await context.Profiles.TryAddAsync(two));Assert.Single(await context.Profiles.GetByGameAsync(game.Id));
    }

    [Fact] public async Task OverlappingSavePathsRequireExplicitConfirmation()
    {
        var context=await CreateAsync();var first=new Game{Name="Editor Root"};var second=new Game{Name="Specific Game"};await context.Library.SaveAsync(first,null);await context.Library.SaveAsync(second,null);
        var rootFolder=Path.Combine(temp,"BANDAI NAMCO Entertainment");var specific=Path.Combine(rootFolder,"ACE COMBAT 7");Directory.CreateDirectory(specific);
        Assert.Equal(SaveProfileAssociationStatus.Associated,(await context.Library.AssociateSavePathAsync(first.Id,rootFolder,false)).Status);
        var warning=await context.Library.AssociateSavePathAsync(second.Id,specific,false);Assert.Equal(SaveProfileAssociationStatus.ConfirmationRequired,warning.Status);Assert.Contains("solapa",warning.Message);
        var confirmed=await context.Library.AssociateSavePathAsync(second.Id,specific,true);Assert.Equal(SaveProfileAssociationStatus.Associated,confirmed.Status);
    }

    [Fact] public async Task HistoricalProfileWithSameProviderIdentityDoesNotCauseFalseOverlap()
    {
        var context=await CreateAsync();var historical=new Game{Name="Red Dead Redemption 2",MetadataProviderId="steam-public",MetadataExternalId="1174180"};var current=new Game{Name="Red Dead Redemption 2",MetadataProviderId="steam-public",MetadataExternalId="1174180"};await context.Games.UpsertAsync(historical);await context.Games.UpsertAsync(current);
        var parent=Path.Combine(temp,".1911");var child=Path.Combine(parent,"Red Dead Redemption 2");Directory.CreateDirectory(child);var safety=context.Library.EvaluateSavePath(parent);Assert.True(await context.Profiles.TryAddAsync(new SaveProfile{GameId=historical.Id,DeviceId=context.Paths.CurrentDeviceId,OriginalPathTemplate="%APPDATA%\\.1911",NormalizedPath=safety.NormalizedPath}));
        var result=await context.Library.AssociateSavePathAsync(current.Id,child,false);Assert.Equal(SaveProfileAssociationStatus.Associated,result.Status);Assert.Equal(current.Id,result.Profile!.GameId);
    }

    [Fact] public async Task MigrationBackupsRemainSeparatedBetweenNormalAndDemo()
    {
        var normalPaths=new AppPaths(false,Path.Combine(temp,"Modes"));var demoPaths=new AppPaths(true,Path.Combine(temp,"Modes"));await SeedVersionTwoAsync(normalPaths,Guid.NewGuid(),normalPaths.CurrentDeviceId,Path.Combine(temp,"N","Saves"),Guid.NewGuid(),false);await SeedVersionTwoAsync(demoPaths,Guid.NewGuid(),demoPaths.CurrentDeviceId,Path.Combine(temp,"D","Saves"),Guid.NewGuid(),false);var normal=new SqliteDatabase(normalPaths);var demo=new SqliteDatabase(demoPaths);await normal.InitializeAsync();await demo.InitializeAsync();Assert.StartsWith(normalPaths.PreMigrationBackupDirectory,normal.LastPreMigrationBackupPath!,StringComparison.OrdinalIgnoreCase);Assert.StartsWith(demoPaths.PreMigrationBackupDirectory,demo.LastPreMigrationBackupPath!,StringComparison.OrdinalIgnoreCase);Assert.NotEqual(normal.LastPreMigrationBackupPath,demo.LastPreMigrationBackupPath);
    }

    [Fact] public void IsolatedTestRootRequiresExplicitModeAbsoluteAuthorizedPathAndSeparatesModes()
    {
        static Func<string,string?> Reader(IReadOnlyDictionary<string,string?> values)=>name=>values.GetValueOrDefault(name);
        var disabled=new AppPaths(false,environmentReader:Reader(new Dictionary<string,string?>{{"GAMESYNCHUB_DATA_ROOT",@"C:\GameSyncHub_Test\RuntimeData"}}));Assert.False(disabled.IsIsolatedTestMode);
        Assert.Throws<InvalidOperationException>(()=>new AppPaths(false,environmentReader:Reader(new Dictionary<string,string?>{{"GAMESYNCHUB_TEST_MODE","1"},{"GAMESYNCHUB_DATA_ROOT","relative"}})));
        Assert.Throws<InvalidOperationException>(()=>new AppPaths(false,environmentReader:Reader(new Dictionary<string,string?>{{"GAMESYNCHUB_TEST_MODE","1"},{"GAMESYNCHUB_DATA_ROOT",@"C:\Fuera"}})));
        var values=Reader(new Dictionary<string,string?>{{"GAMESYNCHUB_TEST_MODE","1"},{"GAMESYNCHUB_DATA_ROOT",@"C:\GameSyncHub_Test\RuntimeData"}});var normal=new AppPaths(false,environmentReader:values);var demo=new AppPaths(true,environmentReader:values);
        Assert.True(normal.IsIsolatedTestMode);Assert.Equal(@"C:\GameSyncHub_Test\RuntimeData\Normal",normal.Root);Assert.Equal(@"C:\GameSyncHub_Test\RuntimeData\Demo",demo.Root);Assert.NotEqual(normal.DatabasePath,demo.DatabasePath);
    }

    private async Task<Context> CreateAsync(){var paths=new AppPaths(false,Path.Combine(temp,Guid.NewGuid().ToString("N")));var database=new SqliteDatabase(paths);await database.InitializeAsync();var games=new GameRepository(database);var installations=new GameInstallationRepository(database);var categories=new CategoryRepository(database);var profiles=new SaveProfileRepository(database);var audit=new AuditTrailService(paths,database);var library=new LibraryService(games,installations,categories,profiles,new PathSafetyService(),audit,database,paths);return new(paths,database,games,installations,categories,profiles,audit,library);}
    private static async Task SeedVersionTwoAsync(AppPaths paths,Guid gameId,Guid deviceId,string folder,Guid firstId,bool duplicates=true)
    {
        paths.EnsureDirectories();var database=new SqliteDatabase(paths);await using var connection=database.CreateConnection();await connection.OpenAsync();var game=new Game{Id=gameId,Name="Migración",SortName="Migración"};var first=new SaveProfile{Id=firstId,GameId=gameId,DeviceId=deviceId,OriginalPathTemplate=folder,DetectionSource="",UserConfirmed=true};var second=new SaveProfile{GameId=gameId,DeviceId=deviceId,OriginalPathTemplate=folder+Path.DirectorySeparatorChar,DetectionSource="Con datos",RepositoryPath="repo",Confidence=0.8,UserConfirmed=true};var command=connection.CreateCommand();command.CommandText="CREATE TABLE SchemaMigrations(Version INTEGER PRIMARY KEY,AppliedUtc TEXT NOT NULL);CREATE TABLE Games(Id TEXT PRIMARY KEY,Name TEXT NOT NULL,Json TEXT NOT NULL,ModifiedUtc TEXT NOT NULL);CREATE TABLE SaveProfiles(Id TEXT PRIMARY KEY,GameId TEXT NULL,Json TEXT NOT NULL);INSERT INTO SchemaMigrations VALUES(1,'2026-01-01');INSERT INTO SchemaMigrations VALUES(2,'2026-01-01');INSERT INTO Games VALUES($game,$name,$gameJson,$date);INSERT INTO SaveProfiles VALUES($first,$game,$firstJson);"+(duplicates?"INSERT INTO SaveProfiles VALUES($second,$game,$secondJson);":"");command.Parameters.AddWithValue("$game",gameId.ToString());command.Parameters.AddWithValue("$name",game.Name);command.Parameters.AddWithValue("$gameJson",JsonSerializer.Serialize(game));command.Parameters.AddWithValue("$date",game.ModifiedUtc.ToString("O"));command.Parameters.AddWithValue("$first",first.Id.ToString());command.Parameters.AddWithValue("$firstJson",JsonSerializer.Serialize(first));command.Parameters.AddWithValue("$second",second.Id.ToString());command.Parameters.AddWithValue("$secondJson",JsonSerializer.Serialize(second));await command.ExecuteNonQueryAsync();
    }
    private static async Task<int> SchemaVersionAsync(SqliteDatabase database){await using var connection=database.CreateConnection();await connection.OpenAsync();var command=connection.CreateCommand();command.CommandText="SELECT MAX(Version) FROM SchemaMigrations";return Convert.ToInt32(await command.ExecuteScalarAsync());}
    private sealed class FailingBackupService:IDatabaseBackupService{public string CreateVerifiedCopy(string sourcePath,string destinationDirectory)=>throw new IOException("Fallo simulado");}
    private sealed class ThrowingPathSafetyService:IPathSafetyService{public PathSafetyResult Evaluate(string path,bool communityOnly=false)=>throw new UnauthorizedAccessException("Acceso denegado simulado");public string ToPortableTemplate(string path)=>path;}
    private sealed record Context(AppPaths Paths,SqliteDatabase Database,GameRepository Games,GameInstallationRepository Installations,CategoryRepository Categories,SaveProfileRepository Profiles,AuditTrailService Audit,LibraryService Library);
}
