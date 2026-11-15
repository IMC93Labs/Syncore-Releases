using System.Security.Cryptography;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ExternalHotfixValidationTests
{
    private static readonly Guid MigrationGameId=Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid AssociationGameId=Guid.Parse("22222222-2222-4222-8222-222222222222");
    private static readonly Guid ConcurrentGameId=Guid.Parse("33333333-3333-4333-8333-333333333333");
    private static bool Enabled=>Environment.GetEnvironmentVariable("GAMESYNCHUB_EXTERNAL_VALIDATION")=="1";
    private static string ControlledRoot=>@"C:\GameSyncHub_Test";
    private static string SavesPath=>Path.Combine(ControlledRoot,"SavesDummy");

    [Fact]
    public async Task ExternalValidationSeedCreatesVersionTwoDuplicateDatabase()
    {
        if(!Enabled)return;
        Assert.True(Directory.Exists(SavesPath));var paths=new AppPaths(false);Assert.True(paths.IsIsolatedTestMode);Assert.StartsWith(Path.Combine(ControlledRoot,"RuntimeData"),paths.Root,StringComparison.OrdinalIgnoreCase);
        paths.EnsureDirectories();var game=new Game{Id=MigrationGameId,Name="Migración duplicada",SortName="Migración duplicada"};var device=paths.CurrentDeviceId;
        var first=new SaveProfile{Id=Guid.Parse("aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa"),GameId=game.Id,DeviceId=device,OriginalPathTemplate=SavesPath+Path.DirectorySeparatorChar,DetectionSource="",UserConfirmed=true};
        var second=new SaveProfile{Id=Guid.Parse("bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb"),GameId=game.Id,DeviceId=device,OriginalPathTemplate=SavesPath.ToUpperInvariant(),DetectionSource="Campo conservado",RepositoryPath="referencia-conservada",Confidence=0.8,UserConfirmed=true};
        var connectionString=new SqliteConnectionStringBuilder{DataSource=paths.DatabasePath,Mode=SqliteOpenMode.ReadWriteCreate,Pooling=false}.ToString();await using var connection=new SqliteConnection(connectionString);await connection.OpenAsync();var command=connection.CreateCommand();command.CommandText="""
            CREATE TABLE SchemaMigrations(Version INTEGER PRIMARY KEY,AppliedUtc TEXT NOT NULL);
            CREATE TABLE Games(Id TEXT PRIMARY KEY,Name TEXT NOT NULL,Json TEXT NOT NULL,ModifiedUtc TEXT NOT NULL);
            CREATE TABLE SaveProfiles(Id TEXT PRIMARY KEY,GameId TEXT NULL,Json TEXT NOT NULL);
            CREATE TABLE FirstRunState(Id INTEGER PRIMARY KEY CHECK(Id=1),Json TEXT NOT NULL);
            INSERT INTO SchemaMigrations VALUES(1,'2026-01-01');INSERT INTO SchemaMigrations VALUES(2,'2026-01-01');
            INSERT INTO Games VALUES($game,$name,$gameJson,$date);
            INSERT INTO SaveProfiles VALUES($first,$game,$firstJson);INSERT INTO SaveProfiles VALUES($second,$game,$secondJson);
            INSERT INTO FirstRunState VALUES(1,$firstRun);
            """;command.Parameters.AddWithValue("$game",game.Id.ToString());command.Parameters.AddWithValue("$name",game.Name);command.Parameters.AddWithValue("$gameJson",JsonSerializer.Serialize(game));command.Parameters.AddWithValue("$date",game.ModifiedUtc.ToString("O"));command.Parameters.AddWithValue("$first",first.Id.ToString());command.Parameters.AddWithValue("$firstJson",JsonSerializer.Serialize(first));command.Parameters.AddWithValue("$second",second.Id.ToString());command.Parameters.AddWithValue("$secondJson",JsonSerializer.Serialize(second));command.Parameters.AddWithValue("$firstRun",JsonSerializer.Serialize(new FirstRunState{IsCompleted=true,CurrentStep=4}));await command.ExecuteNonQueryAsync();
        Assert.Equal(2,await ScalarAsync(connection,"SELECT COUNT(*) FROM SaveProfiles"));Assert.Equal(2,await ScalarAsync(connection,"SELECT MAX(Version) FROM SchemaMigrations"));
    }

    [Fact]
    public async Task ExternalValidationVerifiesMigrationSafetyAssociationsAuditAndIsolation()
    {
        if(!Enabled)return;
        var paths=new AppPaths(false);var database=new SqliteDatabase(paths);await database.InitializeAsync();var profiles=new SaveProfileRepository(database);var migrated=Assert.Single(await profiles.GetByGameAsync(MigrationGameId));Assert.Equal("Campo conservado",migrated.DetectionSource);Assert.Equal("referencia-conservada",migrated.RepositoryPath);
        var backups=Directory.GetFiles(paths.PreMigrationBackupDirectory,"gamesynchub_pre_v0.3.0_*.db");var backup=Assert.Single(backups);await using(var backupConnection=new SqliteConnection(new SqliteConnectionStringBuilder{DataSource=backup,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString())){await backupConnection.OpenAsync();Assert.Equal(2,await ScalarAsync(backupConnection,"SELECT COUNT(*) FROM SaveProfiles"));Assert.Equal(2,await ScalarAsync(backupConnection,"SELECT MAX(Version) FROM SchemaMigrations"));}
        await using(var connection=database.CreateConnection()){await connection.OpenAsync();Assert.Equal(7,await ScalarAsync(connection,"SELECT MAX(Version) FROM SchemaMigrations"));Assert.Equal(1,await ScalarAsync(connection,"SELECT COUNT(*) FROM sqlite_master WHERE type='index' AND name='UX_SaveProfiles_GameDevicePath'"));}
        await database.InitializeAsync();Assert.Empty(database.LastSaveProfileConsolidations);Assert.Single(Directory.GetFiles(paths.PreMigrationBackupDirectory,"gamesynchub_pre_v0.3.0_*.db"));

        var context=CreateContext(paths,database);await context.Library.SaveAsync(new Game{Id=AssociationGameId,Name="Asociación permitida"},null);await context.Library.SaveAsync(new Game{Id=ConcurrentGameId,Name="Doble ejecución"},null);
        var allowed=context.Library.EvaluateSavePath(SavesPath);Assert.Equal(PathSafetyLevel.Allowed,allowed.Level);var first=await context.Library.AssociateSavePathAsync(AssociationGameId,SavesPath,false);Assert.Equal(SaveProfileAssociationStatus.Associated,first.Status);
        var trailing=await context.Library.AssociateSavePathAsync(AssociationGameId,SavesPath+Path.DirectorySeparatorChar,false);var casing=await context.Library.AssociateSavePathAsync(AssociationGameId,SavesPath.ToUpperInvariant(),false);Assert.Equal(SaveProfileAssociationStatus.Duplicate,trailing.Status);Assert.Equal(SaveProfileAssociationStatus.Duplicate,casing.Status);Assert.Contains("ya está asociada",trailing.Message,StringComparison.OrdinalIgnoreCase);Assert.Single(await profiles.GetByGameAsync(AssociationGameId));
        var concurrent=await Task.WhenAll(context.Library.AssociateSavePathAsync(ConcurrentGameId,SavesPath,false),context.Library.AssociateSavePathAsync(ConcurrentGameId,SavesPath+Path.DirectorySeparatorChar,false));Assert.Single(concurrent,value=>value.Status==SaveProfileAssociationStatus.Associated);Assert.All(concurrent.Where(value=>value.Status!=SaveProfileAssociationStatus.Associated),value=>Assert.Contains(value.Status,new[]{SaveProfileAssociationStatus.Busy,SaveProfileAssociationStatus.Duplicate}));Assert.Single(await profiles.GetByGameAsync(ConcurrentGameId));

        var user=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);var blocked=new Dictionary<string,string>{["C:\\"]=Path.GetPathRoot(Environment.SystemDirectory)!,["Perfil"]=user,["Documents"]=Path.Combine(user,"Documents"),["AppData"]=Path.Combine(user,"AppData"),["AppDataRoaming"]=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),["AppDataLocal"]=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),["Desktop"]=Path.Combine(user,"Desktop"),["Downloads"]=Path.Combine(user,"Downloads"),["Windows"]=Environment.GetFolderPath(Environment.SpecialFolder.Windows),["ProgramFiles"]=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),["ProgramData"]=Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)};
        foreach(var item in DriveInfo.GetDrives().Where(value=>!string.Equals(value.RootDirectory.FullName,blocked["C:\\"],StringComparison.OrdinalIgnoreCase)))blocked.TryAdd("OtraUnidad_"+item.Name.TrimEnd('\\'),item.RootDirectory.FullName);
        var beforeBlocked=await profiles.CountAsync();foreach(var item in blocked){var evaluation=context.Library.EvaluateSavePath(item.Value);Assert.Equal(PathSafetyLevel.Blocked,evaluation.Level);var result=await context.Library.AssociateSavePathAsync(AssociationGameId,item.Value,true);Assert.Equal(SaveProfileAssociationStatus.Blocked,result.Status);}Assert.Equal(beforeBlocked,await profiles.CountAsync());
        var myGames=Path.Combine(user,"Documents","My Games");Assert.Equal(PathSafetyLevel.Suspicious,context.Library.EvaluateSavePath(myGames).Level);var cancelled=await context.Library.AssociateSavePathAsync(AssociationGameId,myGames,false);Assert.Equal(SaveProfileAssociationStatus.ConfirmationRequired,cancelled.Status);Assert.Equal(beforeBlocked,await profiles.CountAsync());

        var audit=context.Audit;var entries=await audit.ReadAsync();var verification=await audit.VerifyAsync();Assert.True(verification.IsValid,verification.Message);Assert.Single(entries,value=>value.EventType=="DuplicateSaveProfilesConsolidated");Assert.Single(entries,value=>value.EventType=="SaveProfileAssociated"&&value.GameId==AssociationGameId);Assert.Single(entries,value=>value.EventType=="SaveProfileAssociated"&&value.GameId==ConcurrentGameId);Assert.True(entries.Count(value=>value.EventType=="SaveProfileAssociationSkippedDuplicate")>=2);Assert.DoesNotContain(entries,value=>value.EventType=="SaveProfileAssociated"&&blocked.Values.Contains(value.PortablePath,StringComparer.OrdinalIgnoreCase));
        var reopenedProfiles=new SaveProfileRepository(new SqliteDatabase(new AppPaths(false)));Assert.Single(await reopenedProfiles.GetByGameAsync(AssociationGameId));

        var normalHash=Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(paths.DatabasePath)));var demoPaths=new AppPaths(true);Assert.NotEqual(paths.DatabasePath,demoPaths.DatabasePath);var demoDatabase=new SqliteDatabase(demoPaths);await demoDatabase.InitializeAsync();var demoProfiles=new SaveProfileRepository(demoDatabase);Assert.DoesNotContain(await demoProfiles.GetAllAsync(),value=>value.GameId==AssociationGameId);demoPaths.ResetDemoData();Assert.Equal(normalHash,Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(paths.DatabasePath))));

        var resultPath=Path.Combine(ControlledRoot,"TestReports",".v025-services.txt");Directory.CreateDirectory(Path.GetDirectoryName(resultPath)!);await File.WriteAllLinesAsync(resultPath,[
            "Migración: esquema 3; dos duplicados consolidados en uno; campos válidos conservados; idempotente.",
            $"Backup previo: {backup}",
            "Índice único: UX_SaveProfiles_GameDevicePath presente.",
            "Asociación repetida: barra final y capitalización rechazadas con mensaje controlado.",
            "Doble ejecución: un único perfil final.",
            "Bloqueadas: "+string.Join(", ",blocked.Keys)+"; sin escritura.",
            "My Games: Suspicious; cancelación sin escritura.",
            $"Audit trail: válido, {verification.Entries} entradas; consolidación, éxitos únicos y duplicados omitidos registrados.",
            "Normal/Demo: bases separadas; reset Demo no modificó Normal."
        ]);
    }

    private static (LibraryService Library,AuditTrailService Audit) CreateContext(AppPaths paths,SqliteDatabase database)
    {
        var games=new GameRepository(database);var installations=new GameInstallationRepository(database);var categories=new CategoryRepository(database);var profiles=new SaveProfileRepository(database);var audit=new AuditTrailService(paths,database);return(new LibraryService(games,installations,categories,profiles,new PathSafetyService(),audit,database,paths),audit);
    }
    private static async Task<int> ScalarAsync(SqliteConnection connection,string sql){var command=connection.CreateCommand();command.CommandText=sql;return Convert.ToInt32(await command.ExecuteScalarAsync());}
}
