using System.Text.Json;
using SynCore.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace SynCore.Infrastructure;

public sealed class SqliteDatabase(AppPaths paths,ILogger<SqliteDatabase>? logger=null,IDatabaseBackupService? backupService=null)
{
    private const int CurrentSchemaVersion=10;
    private readonly SemaphoreSlim initializeGate=new(1,1);
    private readonly IDatabaseBackupService backups=backupService??new DatabaseBackupService();
    private readonly List<SaveProfileConsolidation> consolidations=[];
    public string ConnectionString=>new SqliteConnectionStringBuilder{DataSource=paths.DatabasePath,Mode=SqliteOpenMode.ReadWriteCreate,Cache=SqliteCacheMode.Shared,Pooling=false,ForeignKeys=true}.ToString();
    public string? LastPreMigrationBackupPath{get;private set;}
    public IReadOnlyList<SaveProfileConsolidation> LastSaveProfileConsolidations=>consolidations;

    public async Task InitializeAsync(CancellationToken ct=default)
    {
        await initializeGate.WaitAsync(ct);
        try
        {
            paths.EnsureDirectories();consolidations.Clear();LastPreMigrationBackupPath=null;
            var existing=File.Exists(paths.DatabasePath);
            var version=existing?await ReadSchemaVersionAsync(ct):0;
            if(existing&&version<CurrentSchemaVersion)
            {
                try
                {
                    LastPreMigrationBackupPath=backups.CreateVerifiedCopy(paths.DatabasePath,paths.PreMigrationBackupDirectory);
                    logger?.LogInformation("Copia preventiva previa a migración verificada: {BackupName} ({Mode}).",Path.GetFileName(LastPreMigrationBackupPath),paths.IsDemo?"DEMO":"NORMAL");
                }
                catch(Exception ex)
                {
                    logger?.LogError(ex,"La copia preventiva falló; la migración no se inició ({Mode}).",paths.IsDemo?"DEMO":"NORMAL");
                    throw new InvalidOperationException("No se pudo crear y verificar la copia preventiva de la base. La migración no se ha aplicado.",ex);
                }
            }

            await using var connection=new SqliteConnection(ConnectionString);await connection.OpenAsync(ct);
            await using var transaction=await connection.BeginTransactionAsync(ct);
            try
            {
                var command=connection.CreateCommand();command.Transaction=(SqliteTransaction)transaction;
                command.CommandText="""
                    PRAGMA foreign_keys = ON;
                    CREATE TABLE IF NOT EXISTS SchemaMigrations (Version INTEGER PRIMARY KEY, AppliedUtc TEXT NOT NULL);
                    CREATE TABLE IF NOT EXISTS Games (Id TEXT PRIMARY KEY, Name TEXT NOT NULL, Json TEXT NOT NULL, ModifiedUtc TEXT NOT NULL);
                    CREATE TABLE IF NOT EXISTS SaveProfiles (Id TEXT PRIMARY KEY, GameId TEXT NULL, Json TEXT NOT NULL);
                    CREATE TABLE IF NOT EXISTS Devices (Id TEXT PRIMARY KEY, Json TEXT NOT NULL);
                    CREATE TABLE IF NOT EXISTS GameSessions (Id TEXT PRIMARY KEY, GameId TEXT NOT NULL, Json TEXT NOT NULL);
                    CREATE TABLE IF NOT EXISTS Snapshots (Id TEXT PRIMARY KEY, GameId TEXT NOT NULL, Json TEXT NOT NULL);
                    CREATE TABLE IF NOT EXISTS Settings (Key TEXT PRIMARY KEY, Value TEXT NOT NULL);
                    CREATE TABLE IF NOT EXISTS FirstRunState (Id INTEGER PRIMARY KEY CHECK (Id = 1), Json TEXT NOT NULL);
                    CREATE TABLE IF NOT EXISTS SavePathDefinitions (Id TEXT PRIMARY KEY, Json TEXT NOT NULL);
                    CREATE TABLE IF NOT EXISTS AuditEntries (Sequence INTEGER PRIMARY KEY, TimestampUtc TEXT NOT NULL, EventType TEXT NOT NULL, CurrentHash TEXT NOT NULL, Json TEXT NOT NULL);
                    INSERT OR IGNORE INTO SchemaMigrations(Version, AppliedUtc) VALUES (1, strftime('%Y-%m-%dT%H:%M:%fZ','now'));
                    CREATE TABLE IF NOT EXISTS GameInstallations (Id TEXT PRIMARY KEY,GameId TEXT NOT NULL,DeviceId TEXT NOT NULL,IsInstalled INTEGER NOT NULL,Json TEXT NOT NULL,ModifiedUtc TEXT NOT NULL,UNIQUE(GameId, DeviceId),FOREIGN KEY(GameId) REFERENCES Games(Id) ON DELETE CASCADE);
                    CREATE INDEX IF NOT EXISTS IX_GameInstallations_Device ON GameInstallations(DeviceId, IsInstalled);
                    CREATE TABLE IF NOT EXISTS Categories (Id TEXT PRIMARY KEY, Name TEXT NOT NULL COLLATE NOCASE UNIQUE, Json TEXT NOT NULL);
                    INSERT OR IGNORE INTO SchemaMigrations(Version, AppliedUtc) VALUES (2, strftime('%Y-%m-%dT%H:%M:%fZ','now'));
                    """;
                await command.ExecuteNonQueryAsync(ct);
                if(version<3)await ApplySaveProfileMigrationAsync(connection,(SqliteTransaction)transaction,ct);
                if(version<4)await ApplyGameSessionMigrationAsync(connection,(SqliteTransaction)transaction,ct);
                if(version<5)await ApplyJunctionMigrationAsync(connection,(SqliteTransaction)transaction,ct);
                if(version<6)await ApplySaveSyncMigrationAsync(connection,(SqliteTransaction)transaction,ct);
                if(version<7)await ApplyGoogleDriveMigrationAsync(connection,(SqliteTransaction)transaction,ct);
                if(version<8)await ApplyCloudEngineMigrationAsync(connection,(SqliteTransaction)transaction,ct);
                if(version<9)await ApplyActivationMigrationAsync(connection,(SqliteTransaction)transaction,ct);
                if(version<10)await ApplySaveSetRevisionMigrationAsync(connection,(SqliteTransaction)transaction,ct);
                await transaction.CommitAsync(ct);
            }
            catch{await transaction.RollbackAsync(CancellationToken.None);throw;}
        }
        finally{initializeGate.Release();}
    }

    public SqliteConnection CreateConnection()=>new(ConnectionString);

    private async Task<int> ReadSchemaVersionAsync(CancellationToken ct)
    {
        var connectionString=new SqliteConnectionStringBuilder{DataSource=paths.DatabasePath,Mode=SqliteOpenMode.ReadOnly,Pooling=false}.ToString();
        await using var connection=new SqliteConnection(connectionString);await connection.OpenAsync(ct);
        var exists=connection.CreateCommand();exists.CommandText="SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='SchemaMigrations'";
        if(Convert.ToInt32(await exists.ExecuteScalarAsync(ct))==0)return 0;
        var command=connection.CreateCommand();command.CommandText="SELECT COALESCE(MAX(Version),0) FROM SchemaMigrations";return Convert.ToInt32(await command.ExecuteScalarAsync(ct));
    }

    private async Task ApplySaveProfileMigrationAsync(SqliteConnection connection,SqliteTransaction transaction,CancellationToken ct)
    {
        var alter=connection.CreateCommand();alter.Transaction=transaction;alter.CommandText="""
            ALTER TABLE SaveProfiles ADD COLUMN DeviceId TEXT NULL;
            ALTER TABLE SaveProfiles ADD COLUMN NormalizedPath TEXT COLLATE NOCASE NULL;
            ALTER TABLE SaveProfiles ADD COLUMN CreatedUtc TEXT NULL;
            ALTER TABLE SaveProfiles ADD COLUMN ModifiedUtc TEXT NULL;
            """;await alter.ExecuteNonQueryAsync(ct);

        var rows=new List<ProfileRow>();var select=connection.CreateCommand();select.Transaction=transaction;select.CommandText="SELECT rowid,Id,GameId,Json FROM SaveProfiles ORDER BY rowid";
        await using(var reader=await select.ExecuteReaderAsync(ct))while(await reader.ReadAsync(ct))rows.Add(new(reader.GetInt64(0),reader.GetString(1),reader.IsDBNull(2)?null:reader.GetString(2),reader.GetString(3)));
        var migratedAt=DateTimeOffset.UtcNow;var safetyService=new PathSafetyService();
        foreach(var row in rows)
        {
            row.Profile=JsonSerializer.Deserialize<SaveProfile>(row.Json)??throw new InvalidDataException("SaveProfile JSON inválido durante la migración 3.");
            if(row.Profile.GameId is null&&Guid.TryParse(row.GameId,out var gameId))row.Profile.GameId=gameId;
            var safety=safetyService.Evaluate(row.Profile.OriginalPathTemplate);
            row.Profile.NormalizedPath=safety.NormalizedPath;
            row.Profile.SafetyLevel=safety.Level;
            row.Profile.SafetyReason=safety.Reasons.Count==0?"Ruta específica sin indicadores críticos.":string.Join(" ",safety.Reasons);
            if(!row.Json.Contains("\"CreatedUtc\"",StringComparison.Ordinal))row.Profile.CreatedUtc=migratedAt;
            if(!row.Json.Contains("\"ModifiedUtc\"",StringComparison.Ordinal))row.Profile.ModifiedUtc=migratedAt;
        }

        var duplicates=rows.Where(value=>value.Profile?.GameId is not null&&value.Profile.DeviceId is not null&&!string.IsNullOrWhiteSpace(value.Profile.NormalizedPath))
            .GroupBy(value=>$"{value.Profile!.GameId:N}|{value.Profile.DeviceId:N}|{value.Profile.NormalizedPath}",StringComparer.OrdinalIgnoreCase)
            .Where(group=>group.Count()>1).ToArray();
        foreach(var group in duplicates)
        {
            var ordered=group.OrderByDescending(value=>InformationScore(value.Profile!)).ThenBy(value=>value.RowId).ToArray();var keeper=ordered[0];
            foreach(var duplicate in ordered.Skip(1))MergeProfile(keeper.Profile!,duplicate.Profile!);
            keeper.Profile!.CreatedUtc=ordered.Min(value=>value.Profile!.CreatedUtc);keeper.Profile.ModifiedUtc=ordered.Max(value=>value.Profile!.ModifiedUtc);
            foreach(var duplicate in ordered.Skip(1)){var delete=connection.CreateCommand();delete.Transaction=transaction;delete.CommandText="DELETE FROM SaveProfiles WHERE Id=$id";delete.Parameters.AddWithValue("$id",duplicate.Id);await delete.ExecuteNonQueryAsync(ct);rows.Remove(duplicate);}
            consolidations.Add(new(keeper.Profile.GameId,keeper.Profile.DeviceId,keeper.Profile.OriginalPathTemplate,ordered.Length-1,Guid.NewGuid()));
        }

        foreach(var row in rows)
        {
            var profile=row.Profile!;var update=connection.CreateCommand();update.Transaction=transaction;
            update.CommandText="UPDATE SaveProfiles SET GameId=$game,DeviceId=$device,NormalizedPath=$path,CreatedUtc=$created,ModifiedUtc=$modified,Json=$json WHERE Id=$id";
            update.Parameters.AddWithValue("$id",row.Id);update.Parameters.AddWithValue("$game",(object?)profile.GameId?.ToString()??DBNull.Value);update.Parameters.AddWithValue("$device",(object?)profile.DeviceId?.ToString()??DBNull.Value);update.Parameters.AddWithValue("$path",(object?)profile.NormalizedPath??DBNull.Value);update.Parameters.AddWithValue("$created",profile.CreatedUtc.ToString("O"));update.Parameters.AddWithValue("$modified",profile.ModifiedUtc.ToString("O"));update.Parameters.AddWithValue("$json",JsonSerializer.Serialize(profile));await update.ExecuteNonQueryAsync(ct);
        }
        var index=connection.CreateCommand();index.Transaction=transaction;index.CommandText="""
            CREATE UNIQUE INDEX UX_SaveProfiles_GameDevicePath ON SaveProfiles(GameId,DeviceId,NormalizedPath COLLATE NOCASE) WHERE GameId IS NOT NULL AND DeviceId IS NOT NULL AND NormalizedPath IS NOT NULL;
            INSERT OR IGNORE INTO SchemaMigrations(Version,AppliedUtc) VALUES(3,strftime('%Y-%m-%dT%H:%M:%fZ','now'));
            """;await index.ExecuteNonQueryAsync(ct);
    }

    private static async Task ApplyGameSessionMigrationAsync(SqliteConnection connection,SqliteTransaction transaction,CancellationToken ct)
    {
        var alter=connection.CreateCommand();alter.Transaction=transaction;alter.CommandText="""
            ALTER TABLE GameSessions ADD COLUMN InstallationId TEXT NULL;
            ALTER TABLE GameSessions ADD COLUMN DeviceId TEXT NULL;
            ALTER TABLE GameSessions ADD COLUMN Status TEXT NULL;
            ALTER TABLE GameSessions ADD COLUMN StartUtc TEXT NULL;
            ALTER TABLE GameSessions ADD COLUMN EndUtc TEXT NULL;
            ALTER TABLE GameSessions ADD COLUMN LastHeartbeatUtc TEXT NULL;
            ALTER TABLE GameSessions ADD COLUMN TrackedProcessId INTEGER NULL;
            ALTER TABLE GameSessions ADD COLUMN TrackedProcessStartUtc TEXT NULL;
            """;await alter.ExecuteNonQueryAsync(ct);
        var sessions=new List<GameSession>();var select=connection.CreateCommand();select.Transaction=transaction;select.CommandText="SELECT Json FROM GameSessions";await using(var reader=await select.ExecuteReaderAsync(ct))while(await reader.ReadAsync(ct)){var value=JsonSerializer.Deserialize<GameSession>(reader.GetString(0));if(value is not null)sessions.Add(value);}
        foreach(var session in sessions){var update=connection.CreateCommand();update.Transaction=transaction;update.CommandText="UPDATE GameSessions SET InstallationId=$installation,DeviceId=$device,Status=$status,StartUtc=$start,EndUtc=$end,LastHeartbeatUtc=$heartbeat,TrackedProcessId=$pid,TrackedProcessStartUtc=$processStart,Json=$json WHERE Id=$id";AddSessionParameters(update,session);await update.ExecuteNonQueryAsync(ct);}
        var index=connection.CreateCommand();index.Transaction=transaction;index.CommandText="""
            CREATE INDEX IX_GameSessions_DeviceStart ON GameSessions(DeviceId,StartUtc DESC);
            CREATE INDEX IX_GameSessions_StatusHeartbeat ON GameSessions(Status,LastHeartbeatUtc);
            CREATE UNIQUE INDEX UX_GameSessions_ActiveGameDevice ON GameSessions(GameId,DeviceId) WHERE Status IN ('Starting','Running','Recovered','Interrupted') AND EndUtc IS NULL;
            INSERT OR IGNORE INTO SchemaMigrations(Version,AppliedUtc) VALUES(4,strftime('%Y-%m-%dT%H:%M:%fZ','now'));
            """;await index.ExecuteNonQueryAsync(ct);
    }

    private static async Task ApplyJunctionMigrationAsync(SqliteConnection connection,SqliteTransaction transaction,CancellationToken ct)
    {
        var command=connection.CreateCommand();command.Transaction=transaction;command.CommandText="""
            CREATE TABLE IF NOT EXISTS JunctionOperations(
                OperationId TEXT PRIMARY KEY,GameId TEXT NOT NULL,SaveProfileId TEXT NOT NULL,DeviceId TEXT NOT NULL,
                SourcePath TEXT NOT NULL COLLATE NOCASE,TargetPath TEXT NOT NULL COLLATE NOCASE,BackupPath TEXT NOT NULL,SnapshotPath TEXT NOT NULL,
                State TEXT NOT NULL,StartedUtc TEXT NOT NULL,UpdatedUtc TEXT NOT NULL,CompletedUtc TEXT NULL,ManifestHash TEXT NULL,
                JunctionTarget TEXT NULL,ReparseTag INTEGER NULL,LastVerificationUtc TEXT NULL,FailureReason TEXT NULL,Json TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS IX_JunctionOperations_ProfileState ON JunctionOperations(SaveProfileId,State);
            CREATE INDEX IF NOT EXISTS IX_JunctionOperations_SourceState ON JunctionOperations(SourcePath,State);
            INSERT OR IGNORE INTO SchemaMigrations(Version,AppliedUtc) VALUES(5,strftime('%Y-%m-%dT%H:%M:%fZ','now'));
            """;await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task ApplySaveSyncMigrationAsync(SqliteConnection connection,SqliteTransaction transaction,CancellationToken ct)
    {
        var command=connection.CreateCommand();command.Transaction=transaction;command.CommandText="""
            CREATE TABLE IF NOT EXISTS SyncProfiles(
                SaveProfileId TEXT PRIMARY KEY,GameId TEXT NOT NULL,DeviceId TEXT NOT NULL,ProviderId TEXT NOT NULL,RemoteRoot TEXT NOT NULL,
                State TEXT NOT NULL,BaseManifestHash TEXT NULL,BaseContentHash TEXT NULL,LastSuccessfulSyncUtc TEXT NULL,UpdatedUtc TEXT NOT NULL,Json TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS SyncOperations(
                OperationId TEXT PRIMARY KEY,SaveProfileId TEXT NOT NULL,GameId TEXT NOT NULL,DeviceId TEXT NOT NULL,Kind TEXT NOT NULL,State TEXT NOT NULL,
                StartedUtc TEXT NOT NULL,UpdatedUtc TEXT NOT NULL,CompletedUtc TEXT NULL,ExpectedManifestHash TEXT NULL,ResultManifestHash TEXT NULL,Error TEXT NULL,Json TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS SyncConflicts(
                ConflictId TEXT PRIMARY KEY,SaveProfileId TEXT NOT NULL,GameId TEXT NOT NULL,DeviceId TEXT NOT NULL,CreatedUtc TEXT NOT NULL,ResolvedUtc TEXT NULL,Resolution TEXT NULL,Json TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS IX_SyncProfiles_State ON SyncProfiles(State);
            CREATE INDEX IF NOT EXISTS IX_SyncOperations_ProfileState ON SyncOperations(SaveProfileId,State);
            CREATE INDEX IF NOT EXISTS IX_SyncConflicts_ProfileResolved ON SyncConflicts(SaveProfileId,ResolvedUtc);
            INSERT OR IGNORE INTO SchemaMigrations(Version,AppliedUtc) VALUES(6,strftime('%Y-%m-%dT%H:%M:%fZ','now'));
            """;await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task ApplyGoogleDriveMigrationAsync(SqliteConnection connection,SqliteTransaction transaction,CancellationToken ct)
    {
        var command=connection.CreateCommand();command.Transaction=transaction;command.CommandText="""
            ALTER TABLE SyncProfiles ADD COLUMN AccountId TEXT NULL;
            ALTER TABLE SyncProfiles ADD COLUMN RootFolderId TEXT NULL;
            ALTER TABLE SyncProfiles ADD COLUMN ProfileFolderId TEXT NULL;
            ALTER TABLE SyncProfiles ADD COLUMN RemoteGenerationId TEXT NULL;
            ALTER TABLE SyncProfiles ADD COLUMN HeadFileId TEXT NULL;
            ALTER TABLE SyncProfiles ADD COLUMN RemoteVersion TEXT NULL;
            ALTER TABLE SyncProfiles ADD COLUMN LastRemoteVerificationUtc TEXT NULL;
            CREATE TABLE IF NOT EXISTS GoogleDriveTransfers(
                OperationId TEXT NOT NULL,FileKey TEXT NOT NULL,RemoteFileId TEXT NULL,BytesSent INTEGER NOT NULL,TotalBytes INTEGER NOT NULL,
                LocalSha256 TEXT NOT NULL,Attempts INTEGER NOT NULL,State TEXT NOT NULL,CreatedUtc TEXT NOT NULL,UpdatedUtc TEXT NOT NULL,Json TEXT NOT NULL,
                PRIMARY KEY(OperationId,FileKey));
            CREATE TABLE IF NOT EXISTS GoogleDriveFileMappings(
                SaveProfileId TEXT NOT NULL,Generation INTEGER NOT NULL,PathHash TEXT NOT NULL,RemoteFileId TEXT NOT NULL,Size INTEGER NOT NULL,Sha256 TEXT NOT NULL,Json TEXT NOT NULL,
                PRIMARY KEY(SaveProfileId,Generation,PathHash));
            CREATE INDEX IF NOT EXISTS IX_GoogleDriveTransfers_State ON GoogleDriveTransfers(State,UpdatedUtc);
            INSERT OR IGNORE INTO SchemaMigrations(Version,AppliedUtc) VALUES(7,strftime('%Y-%m-%dT%H:%M:%fZ','now'));
            """;await command.ExecuteNonQueryAsync(ct);
    }

    private async Task ApplyCloudEngineMigrationAsync(SqliteConnection connection,SqliteTransaction transaction,CancellationToken ct)
    {
        var command=connection.CreateCommand();command.Transaction=transaction;command.CommandText="""
            CREATE TABLE IF NOT EXISTS GameSaveSets(Id TEXT PRIMARY KEY,GameId TEXT NOT NULL,DeviceId TEXT NOT NULL,State TEXT NOT NULL,MigrationState TEXT NOT NULL,UpdatedUtc TEXT NOT NULL,Json TEXT NOT NULL,UNIQUE(GameId,DeviceId));
            CREATE TABLE IF NOT EXISTS GameSaveSources(Id TEXT PRIMARY KEY,SaveSetId TEXT NOT NULL,LegacySaveProfileId TEXT NULL,OriginalPath TEXT NOT NULL,ActivePath TEXT NOT NULL,Json TEXT NOT NULL,FOREIGN KEY(SaveSetId) REFERENCES GameSaveSets(Id) ON DELETE CASCADE);
            CREATE TABLE IF NOT EXISTS CloudSessionJournals(SessionId TEXT PRIMARY KEY,GameId TEXT NOT NULL,SaveSetId TEXT NOT NULL,State TEXT NOT NULL,Sequence INTEGER NOT NULL,UpdatedUtc TEXT NOT NULL,Checksum TEXT NOT NULL,Json TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS CloudSyncOperations(OperationId TEXT PRIMARY KEY,GameId TEXT NOT NULL,SaveSetId TEXT NOT NULL,Kind TEXT NOT NULL,Stage TEXT NOT NULL,Sequence INTEGER NOT NULL,UpdatedUtc TEXT NOT NULL,Json TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS LocalSnapshotsV2(Id TEXT PRIMARY KEY,GameId TEXT NOT NULL,SaveSetId TEXT NOT NULL,ManifestHash TEXT NOT NULL,Verified INTEGER NOT NULL,CreatedUtc TEXT NOT NULL,Json TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS SavePackages(PackageId TEXT PRIMARY KEY,GameId TEXT NOT NULL,SaveSetId TEXT NOT NULL,PackageHash TEXT NOT NULL,ManifestHash TEXT NOT NULL,Verified INTEGER NOT NULL,CreatedUtc TEXT NOT NULL,Json TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS RemoteCommits(CommitId TEXT PRIMARY KEY,GameId TEXT NOT NULL,SaveSetId TEXT NOT NULL,ParentCommitId TEXT NULL,PackageId TEXT NOT NULL,OperationId TEXT NOT NULL,CreatedUtc TEXT NOT NULL,Json TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS CloudConflicts(ConflictId TEXT PRIMARY KEY,GameId TEXT NOT NULL,SaveSetId TEXT NOT NULL,BaseCommitId TEXT NOT NULL,CreatedUtc TEXT NOT NULL,ResolvedUtc TEXT NULL,Json TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS DeviceStates(DeviceId TEXT NOT NULL,GameId TEXT NOT NULL,UpdatedUtc TEXT NOT NULL,Json TEXT NOT NULL,PRIMARY KEY(DeviceId,GameId));
            CREATE TABLE IF NOT EXISTS SessionLeases(SessionId TEXT PRIMARY KEY,GameId TEXT NOT NULL,SaveSetId TEXT NOT NULL,DeviceId TEXT NOT NULL,ExpiresUtc TEXT NOT NULL,State TEXT NOT NULL,Json TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS PerformanceMetrics(Id TEXT PRIMARY KEY,GameId TEXT NULL,Stage TEXT NOT NULL,ElapsedMs INTEGER NOT NULL,Bytes INTEGER NOT NULL,RemoteCalls INTEGER NOT NULL,CreatedUtc TEXT NOT NULL,Json TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS IX_GameSaveSets_State ON GameSaveSets(State,MigrationState);
            CREATE INDEX IF NOT EXISTS IX_CloudOperations_Stage ON CloudSyncOperations(Stage,UpdatedUtc);
            CREATE INDEX IF NOT EXISTS IX_CloudSessions_State ON CloudSessionJournals(State,UpdatedUtc);
            CREATE INDEX IF NOT EXISTS IX_RemoteCommits_GameParent ON RemoteCommits(GameId,ParentCommitId);
            INSERT OR IGNORE INTO SchemaMigrations(Version,AppliedUtc) VALUES(8,strftime('%Y-%m-%dT%H:%M:%fZ','now'));
            """;await command.ExecuteNonQueryAsync(ct);

        var profiles=new List<SaveProfile>();var select=connection.CreateCommand();select.Transaction=transaction;select.CommandText="SELECT Json FROM SaveProfiles WHERE GameId IS NOT NULL ORDER BY GameId,Id";
        await using(var reader=await select.ExecuteReaderAsync(ct))while(await reader.ReadAsync(ct)){var profile=JsonSerializer.Deserialize<SaveProfile>(reader.GetString(0));if(profile?.GameId is not null)profiles.Add(profile);}
        foreach(var group in profiles.GroupBy(value=>value.GameId!.Value))
        {
            var saveSet=new GameSaveSet{Id=CloudIdentity.SaveSetId(group.Key),GameId=group.Key,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,MigrationState=group.Count()==1?SaveSetMigrationState.Migrated:SaveSetMigrationState.NeedsAttention,HasValidLocalCopy=group.Any(value=>!string.IsNullOrWhiteSpace(value.LocalCachePath)&&Directory.Exists(value.LocalCachePath))};
            foreach(var profile in group)saveSet.Sources.Add(new SaveSource{SaveSetId=saveSet.Id,LegacySaveProfileId=profile.Id,OriginalPath=profile.OriginalPathTemplate,ActivePath=profile.LocalCachePath??profile.NormalizedPath??profile.OriginalPathTemplate,JunctionRequired=true,LogicalName="Partida",Verified=profile.JunctionStatus=="Active"});
            var insert=connection.CreateCommand();insert.Transaction=transaction;insert.CommandText="INSERT OR IGNORE INTO GameSaveSets(Id,GameId,DeviceId,State,MigrationState,UpdatedUtc,Json) VALUES($id,$game,$device,$state,$migration,$updated,$json)";insert.Parameters.AddWithValue("$id",saveSet.Id.ToString());insert.Parameters.AddWithValue("$game",saveSet.GameId.ToString());insert.Parameters.AddWithValue("$device",saveSet.DeviceId.ToString());insert.Parameters.AddWithValue("$state",saveSet.State.ToString());insert.Parameters.AddWithValue("$migration",saveSet.MigrationState.ToString());insert.Parameters.AddWithValue("$updated",saveSet.UpdatedUtc.ToString("O"));insert.Parameters.AddWithValue("$json",JsonSerializer.Serialize(saveSet));var added=await insert.ExecuteNonQueryAsync(ct);if(added==0)continue;
            foreach(var source in saveSet.Sources){var sourceInsert=connection.CreateCommand();sourceInsert.Transaction=transaction;sourceInsert.CommandText="INSERT INTO GameSaveSources(Id,SaveSetId,LegacySaveProfileId,OriginalPath,ActivePath,Json) VALUES($id,$set,$legacy,$original,$active,$json)";sourceInsert.Parameters.AddWithValue("$id",source.Id.ToString());sourceInsert.Parameters.AddWithValue("$set",saveSet.Id.ToString());sourceInsert.Parameters.AddWithValue("$legacy",(object?)source.LegacySaveProfileId?.ToString()??DBNull.Value);sourceInsert.Parameters.AddWithValue("$original",source.OriginalPath);sourceInsert.Parameters.AddWithValue("$active",source.ActivePath);sourceInsert.Parameters.AddWithValue("$json",JsonSerializer.Serialize(source));await sourceInsert.ExecuteNonQueryAsync(ct);}
        }
    }

    private static async Task ApplyActivationMigrationAsync(SqliteConnection connection,SqliteTransaction transaction,CancellationToken ct)
    {
        var command=connection.CreateCommand();command.Transaction=transaction;command.CommandText="""
            ALTER TABLE GameSaveSets ADD COLUMN RemoteProtocolVersion TEXT NOT NULL DEFAULT 'Unknown';
            ALTER TABLE GameSaveSets ADD COLUMN LegacyMigrationState TEXT NOT NULL DEFAULT 'LegacyUnknown';
            ALTER TABLE GameSaveSets ADD COLUMN ResilientActivationVerified INTEGER NOT NULL DEFAULT 0;
            CREATE TABLE IF NOT EXISTS GameBindingOperations(
                OperationId TEXT PRIMARY KEY,TargetGameId TEXT NOT NULL,SourceGameId TEXT NULL,State TEXT NOT NULL,
                CreatedUtc TEXT NOT NULL,UpdatedUtc TEXT NOT NULL,Json TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS LegacyMigrationOperations(
                OperationId TEXT PRIMARY KEY,GameId TEXT NOT NULL,SaveSetId TEXT NOT NULL,State TEXT NOT NULL,
                CreatedUtc TEXT NOT NULL,UpdatedUtc TEXT NOT NULL,Json TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS IX_GameBindingOperations_Target ON GameBindingOperations(TargetGameId,UpdatedUtc);
            CREATE INDEX IF NOT EXISTS IX_LegacyMigrationOperations_Game ON LegacyMigrationOperations(GameId,UpdatedUtc);
            INSERT OR IGNORE INTO SchemaMigrations(Version,AppliedUtc) VALUES(9,strftime('%Y-%m-%dT%H:%M:%fZ','now'));
            """;await command.ExecuteNonQueryAsync(ct);

        var rows=new List<(string Id,string Json)>();var select=connection.CreateCommand();select.Transaction=transaction;select.CommandText="SELECT Id,Json FROM GameSaveSets";
        await using(var reader=await select.ExecuteReaderAsync(ct))while(await reader.ReadAsync(ct))rows.Add((reader.GetString(0),reader.GetString(1)));
        foreach(var row in rows)
        {
            var saveSet=JsonSerializer.Deserialize<GameSaveSet>(row.Json)??throw new InvalidDataException("GameSaveSet JSON inválido durante la migración 9.");
            var legacy=saveSet.Sources.Any(value=>value.LegacySaveProfileId.HasValue);
            saveSet.RemoteProtocolVersion=legacy?RemoteProtocolVersion.LegacyGenerationV1:RemoteProtocolVersion.Unknown;
            saveSet.LegacyMigrationState=legacy?LegacyMigrationState.LegacyDetected:LegacyMigrationState.LegacyUnknown;
            saveSet.ResilientActivationVerified=false;
            if(legacy&&saveSet.State==CloudEngineState.Synced)saveSet.State=CloudEngineState.LocalReady;
            var update=connection.CreateCommand();update.Transaction=transaction;update.CommandText="UPDATE GameSaveSets SET State=$state,RemoteProtocolVersion=$protocol,LegacyMigrationState=$legacy,ResilientActivationVerified=0,Json=$json WHERE Id=$id";
            update.Parameters.AddWithValue("$id",row.Id);update.Parameters.AddWithValue("$state",saveSet.State.ToString());update.Parameters.AddWithValue("$protocol",saveSet.RemoteProtocolVersion.ToString());update.Parameters.AddWithValue("$legacy",saveSet.LegacyMigrationState.ToString());update.Parameters.AddWithValue("$json",JsonSerializer.Serialize(saveSet));await update.ExecuteNonQueryAsync(ct);
        }
    }

    private static async Task ApplySaveSetRevisionMigrationAsync(SqliteConnection connection,SqliteTransaction transaction,CancellationToken ct)
    {
        var command=connection.CreateCommand();command.Transaction=transaction;command.CommandText="""
            ALTER TABLE GameSaveSets ADD COLUMN Revision INTEGER NOT NULL DEFAULT 1;
            INSERT OR IGNORE INTO SchemaMigrations(Version,AppliedUtc) VALUES(10,strftime('%Y-%m-%dT%H:%M:%fZ','now'));
            """;await command.ExecuteNonQueryAsync(ct);

        var rows=new List<(string Id,long Revision,string Json)>();var select=connection.CreateCommand();select.Transaction=transaction;select.CommandText="SELECT Id,Revision,Json FROM GameSaveSets";
        await using(var reader=await select.ExecuteReaderAsync(ct))while(await reader.ReadAsync(ct))rows.Add((reader.GetString(0),reader.GetInt64(1),reader.GetString(2)));
        foreach(var row in rows)
        {
            var saveSet=JsonSerializer.Deserialize<GameSaveSet>(row.Json)??throw new InvalidDataException("GameSaveSet JSON inválido durante la migración 10.");saveSet.Revision=row.Revision;
            var update=connection.CreateCommand();update.Transaction=transaction;update.CommandText="UPDATE GameSaveSets SET Json=$json WHERE Id=$id";update.Parameters.AddWithValue("$id",row.Id);update.Parameters.AddWithValue("$json",JsonSerializer.Serialize(saveSet));await update.ExecuteNonQueryAsync(ct);
        }
    }

    private static void AddSessionParameters(SqliteCommand command,GameSession session)
    {
        command.Parameters.AddWithValue("$id",session.Id.ToString());command.Parameters.AddWithValue("$installation",session.GameInstallationId==Guid.Empty?DBNull.Value:session.GameInstallationId.ToString());command.Parameters.AddWithValue("$device",session.DeviceId==Guid.Empty?DBNull.Value:session.DeviceId.ToString());command.Parameters.AddWithValue("$status",session.Status.ToString());command.Parameters.AddWithValue("$start",session.StartUtc==default?DBNull.Value:session.StartUtc.ToString("O"));command.Parameters.AddWithValue("$end",(object?)session.EndUtc?.ToString("O")??DBNull.Value);command.Parameters.AddWithValue("$heartbeat",(object?)session.LastHeartbeatUtc?.ToString("O")??DBNull.Value);command.Parameters.AddWithValue("$pid",(object?)session.TrackedProcessId??DBNull.Value);command.Parameters.AddWithValue("$processStart",(object?)session.TrackedProcessStartUtc?.ToString("O")??DBNull.Value);command.Parameters.AddWithValue("$json",JsonSerializer.Serialize(session));
    }

    private static int InformationScore(SaveProfile profile)=>new[]{profile.OriginalPathTemplate,profile.LocalCachePath,profile.RepositoryPath,profile.DetectionSource,profile.SafetyReason}.Count(value=>!string.IsNullOrWhiteSpace(value))+(profile.UserConfirmed?1:0)+(profile.LastSnapshotId.HasValue?1:0);
    private static void MergeProfile(SaveProfile target,SaveProfile source)
    {
        if(string.IsNullOrWhiteSpace(target.OriginalPathTemplate))target.OriginalPathTemplate=source.OriginalPathTemplate;
        target.LocalCachePath??=source.LocalCachePath;target.RepositoryPath??=source.RepositoryPath;target.LastSnapshotId??=source.LastSnapshotId;target.LastSnapshotUtc=target.LastSnapshotUtc>=source.LastSnapshotUtc?target.LastSnapshotUtc:source.LastSnapshotUtc;
        if(string.IsNullOrWhiteSpace(target.DetectionSource))target.DetectionSource=source.DetectionSource;target.Confidence=Math.Max(target.Confidence,source.Confidence);target.UserConfirmed|=source.UserConfirmed;
    }

    private sealed class ProfileRow(long rowId,string id,string? gameId,string json){public long RowId{get;}=rowId;public string Id{get;}=id;public string? GameId{get;}=gameId;public string Json{get;}=json;public SaveProfile? Profile{get;set;}}
}
