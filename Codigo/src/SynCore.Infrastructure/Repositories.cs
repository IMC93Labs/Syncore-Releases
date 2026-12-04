using System.Text.Json;
using SynCore.Core;
using Microsoft.Data.Sqlite;

namespace SynCore.Infrastructure;

public sealed class SaveSyncRepository(SqliteDatabase database):ISaveSyncRepository
{
    public async Task<SaveSyncConfiguration?> GetConfigurationAsync(Guid profileId,CancellationToken ct=default)=>await ScalarAsync<SaveSyncConfiguration>("SELECT Json FROM SyncProfiles WHERE SaveProfileId=$id",profileId,ct);
    public async Task<IReadOnlyList<SaveSyncConfiguration>> GetConfigurationsAsync(CancellationToken ct=default)=>await ListAsync<SaveSyncConfiguration>("SELECT Json FROM SyncProfiles ORDER BY UpdatedUtc",null,ct);
    public async Task UpsertConfigurationAsync(SaveSyncConfiguration value,CancellationToken ct=default){await database.InitializeAsync(ct);value.UpdatedUtc=DateTimeOffset.UtcNow;await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="""
        INSERT INTO SyncProfiles(SaveProfileId,GameId,DeviceId,ProviderId,RemoteRoot,State,BaseManifestHash,BaseContentHash,LastSuccessfulSyncUtc,UpdatedUtc,AccountId,RootFolderId,ProfileFolderId,RemoteGenerationId,HeadFileId,RemoteVersion,LastRemoteVerificationUtc,Json)
        VALUES($id,$game,$device,$provider,$remote,$state,$base,$content,$last,$updated,$account,$root,$profileFolder,$remoteGeneration,$head,$remoteVersion,$lastRemote,$json)
        ON CONFLICT(SaveProfileId) DO UPDATE SET ProviderId=$provider,RemoteRoot=$remote,State=$state,BaseManifestHash=$base,BaseContentHash=$content,LastSuccessfulSyncUtc=$last,UpdatedUtc=$updated,AccountId=$account,RootFolderId=$root,ProfileFolderId=$profileFolder,RemoteGenerationId=$remoteGeneration,HeadFileId=$head,RemoteVersion=$remoteVersion,LastRemoteVerificationUtc=$lastRemote,Json=$json
        """;command.Parameters.AddWithValue("$id",value.SaveProfileId.ToString());command.Parameters.AddWithValue("$game",value.GameId.ToString());command.Parameters.AddWithValue("$device",value.DeviceId.ToString());command.Parameters.AddWithValue("$provider",value.ProviderId);command.Parameters.AddWithValue("$remote",value.RemoteRoot);command.Parameters.AddWithValue("$state",value.State.ToString());command.Parameters.AddWithValue("$base",(object?)value.BaseManifestHash??DBNull.Value);command.Parameters.AddWithValue("$content",(object?)value.BaseContentHash??DBNull.Value);command.Parameters.AddWithValue("$last",(object?)value.LastSuccessfulSyncUtc?.ToString("O")??DBNull.Value);command.Parameters.AddWithValue("$updated",value.UpdatedUtc.ToString("O"));command.Parameters.AddWithValue("$account",(object?)value.AccountId??DBNull.Value);command.Parameters.AddWithValue("$root",(object?)value.RootFolderId??DBNull.Value);command.Parameters.AddWithValue("$profileFolder",(object?)value.ProfileFolderId??DBNull.Value);command.Parameters.AddWithValue("$remoteGeneration",(object?)value.RemoteGenerationId??DBNull.Value);command.Parameters.AddWithValue("$head",(object?)value.HeadFileId??DBNull.Value);command.Parameters.AddWithValue("$remoteVersion",(object?)value.RemoteVersion??DBNull.Value);command.Parameters.AddWithValue("$lastRemote",(object?)value.LastRemoteVerificationUtc?.ToString("O")??DBNull.Value);command.Parameters.AddWithValue("$json",JsonSerializer.Serialize(value));await command.ExecuteNonQueryAsync(ct);}
    public async Task RemoveConfigurationAsync(Guid profileId,CancellationToken ct=default){await database.InitializeAsync(ct);await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="DELETE FROM SyncProfiles WHERE SaveProfileId=$id";command.Parameters.AddWithValue("$id",profileId.ToString());await command.ExecuteNonQueryAsync(ct);}
    public async Task<SaveSyncOperation?> GetOperationAsync(Guid operationId,CancellationToken ct=default)=>await ScalarAsync<SaveSyncOperation>("SELECT Json FROM SyncOperations WHERE OperationId=$id",operationId,ct);
    public async Task<IReadOnlyList<SaveSyncOperation>> GetIncompleteOperationsAsync(CancellationToken ct=default)=>await ListAsync<SaveSyncOperation>("SELECT Json FROM SyncOperations WHERE State NOT IN ('Completed','FailedBlocked','Recoverable') ORDER BY StartedUtc",null,ct);
    public async Task UpsertOperationAsync(SaveSyncOperation value,CancellationToken ct=default){await database.InitializeAsync(ct);value.UpdatedUtc=DateTimeOffset.UtcNow;await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="""
        INSERT INTO SyncOperations(OperationId,SaveProfileId,GameId,DeviceId,Kind,State,StartedUtc,UpdatedUtc,CompletedUtc,ExpectedManifestHash,ResultManifestHash,Error,Json)
        VALUES($id,$profile,$game,$device,$kind,$state,$started,$updated,$completed,$expected,$result,$error,$json)
        ON CONFLICT(OperationId) DO UPDATE SET State=$state,UpdatedUtc=$updated,CompletedUtc=$completed,ExpectedManifestHash=$expected,ResultManifestHash=$result,Error=$error,Json=$json
        """;command.Parameters.AddWithValue("$id",value.OperationId.ToString());command.Parameters.AddWithValue("$profile",value.SaveProfileId.ToString());command.Parameters.AddWithValue("$game",value.GameId.ToString());command.Parameters.AddWithValue("$device",value.DeviceId.ToString());command.Parameters.AddWithValue("$kind",value.Kind);command.Parameters.AddWithValue("$state",value.State.ToString());command.Parameters.AddWithValue("$started",value.StartedUtc.ToString("O"));command.Parameters.AddWithValue("$updated",value.UpdatedUtc.ToString("O"));command.Parameters.AddWithValue("$completed",(object?)value.CompletedUtc?.ToString("O")??DBNull.Value);command.Parameters.AddWithValue("$expected",(object?)value.ExpectedManifestHash??DBNull.Value);command.Parameters.AddWithValue("$result",(object?)value.ResultManifestHash??DBNull.Value);command.Parameters.AddWithValue("$error",(object?)value.Error??DBNull.Value);command.Parameters.AddWithValue("$json",JsonSerializer.Serialize(value));await command.ExecuteNonQueryAsync(ct);}
    public async Task<SaveSyncConflict?> GetConflictAsync(Guid conflictId,CancellationToken ct=default)=>await ScalarAsync<SaveSyncConflict>("SELECT Json FROM SyncConflicts WHERE ConflictId=$id",conflictId,ct);
    public async Task<IReadOnlyList<SaveSyncConflict>> GetOpenConflictsAsync(Guid? profileId=null,CancellationToken ct=default)=>await ListAsync<SaveSyncConflict>(profileId.HasValue?"SELECT Json FROM SyncConflicts WHERE ResolvedUtc IS NULL AND SaveProfileId=$id ORDER BY CreatedUtc":"SELECT Json FROM SyncConflicts WHERE ResolvedUtc IS NULL ORDER BY CreatedUtc",profileId,ct);
    public async Task UpsertConflictAsync(SaveSyncConflict value,CancellationToken ct=default){await database.InitializeAsync(ct);await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="""
        INSERT INTO SyncConflicts(ConflictId,SaveProfileId,GameId,DeviceId,CreatedUtc,ResolvedUtc,Resolution,Json) VALUES($id,$profile,$game,$device,$created,$resolved,$resolution,$json)
        ON CONFLICT(ConflictId) DO UPDATE SET ResolvedUtc=$resolved,Resolution=$resolution,Json=$json
        """;command.Parameters.AddWithValue("$id",value.ConflictId.ToString());command.Parameters.AddWithValue("$profile",value.SaveProfileId.ToString());command.Parameters.AddWithValue("$game",value.GameId.ToString());command.Parameters.AddWithValue("$device",value.DeviceId.ToString());command.Parameters.AddWithValue("$created",value.CreatedUtc.ToString("O"));command.Parameters.AddWithValue("$resolved",(object?)value.ResolvedUtc?.ToString("O")??DBNull.Value);command.Parameters.AddWithValue("$resolution",(object?)value.Resolution?.ToString()??DBNull.Value);command.Parameters.AddWithValue("$json",JsonSerializer.Serialize(value));await command.ExecuteNonQueryAsync(ct);}
    public async Task UpsertSnapshotAsync(Snapshot value,CancellationToken ct=default){await database.InitializeAsync(ct);await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="INSERT INTO Snapshots(Id,GameId,Json) VALUES($id,$game,$json) ON CONFLICT(Id) DO UPDATE SET Json=$json";command.Parameters.AddWithValue("$id",value.Id.ToString());command.Parameters.AddWithValue("$game",value.GameId.ToString());command.Parameters.AddWithValue("$json",JsonSerializer.Serialize(value));await command.ExecuteNonQueryAsync(ct);}
    private async Task<T?> ScalarAsync<T>(string sql,Guid id,CancellationToken ct){await database.InitializeAsync(ct);await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText=sql;command.Parameters.AddWithValue("$id",id.ToString());var json=(string?)await command.ExecuteScalarAsync(ct);return json is null?default:JsonSerializer.Deserialize<T>(json);}
    private async Task<IReadOnlyList<T>> ListAsync<T>(string sql,Guid? id,CancellationToken ct){await database.InitializeAsync(ct);var result=new List<T>();await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText=sql;if(id.HasValue)command.Parameters.AddWithValue("$id",id.Value.ToString());await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct)){var value=JsonSerializer.Deserialize<T>(reader.GetString(0));if(value is not null)result.Add(value);}return result;}
}

public sealed class JunctionOperationRepository(SqliteDatabase database):IJunctionOperationRepository
{
    public async Task<JunctionOperation?> GetAsync(Guid operationId,CancellationToken ct=default){await database.InitializeAsync(ct);await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="SELECT Json FROM JunctionOperations WHERE OperationId=$id";command.Parameters.AddWithValue("$id",operationId.ToString());var json=(string?)await command.ExecuteScalarAsync(ct);return json is null?null:JsonSerializer.Deserialize<JunctionOperation>(json);}
    public async Task<JunctionOperation?> GetActiveByProfileAsync(Guid profileId,CancellationToken ct=default){await database.InitializeAsync(ct);await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="SELECT Json FROM JunctionOperations WHERE SaveProfileId=$profile AND State NOT IN ('Completed','FailedRecoverable','FailedBlocked') ORDER BY StartedUtc DESC LIMIT 1";command.Parameters.AddWithValue("$profile",profileId.ToString());var json=(string?)await command.ExecuteScalarAsync(ct);return json is null?null:JsonSerializer.Deserialize<JunctionOperation>(json);}
    public async Task<IReadOnlyList<JunctionOperation>> GetIncompleteAsync(CancellationToken ct=default)=>await QueryAsync("WHERE State NOT IN ('Active','Completed','FailedRecoverable','FailedBlocked')",ct);
    public async Task<IReadOnlyList<JunctionOperation>> GetAllAsync(CancellationToken ct=default)=>await QueryAsync("",ct);
    public async Task UpsertAsync(JunctionOperation value,CancellationToken ct=default){await database.InitializeAsync(ct);value.UpdatedUtc=DateTimeOffset.UtcNow;await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="""
        INSERT INTO JunctionOperations(OperationId,GameId,SaveProfileId,DeviceId,SourcePath,TargetPath,BackupPath,SnapshotPath,State,StartedUtc,UpdatedUtc,CompletedUtc,ManifestHash,JunctionTarget,ReparseTag,LastVerificationUtc,FailureReason,Json)
        VALUES($id,$game,$profile,$device,$source,$target,$backup,$snapshot,$state,$started,$updated,$completed,$manifest,$junctionTarget,$tag,$verified,$failure,$json)
        ON CONFLICT(OperationId) DO UPDATE SET State=$state,UpdatedUtc=$updated,CompletedUtc=$completed,ManifestHash=$manifest,JunctionTarget=$junctionTarget,ReparseTag=$tag,LastVerificationUtc=$verified,FailureReason=$failure,BackupPath=$backup,SnapshotPath=$snapshot,Json=$json
        """;command.Parameters.AddWithValue("$id",value.OperationId.ToString());command.Parameters.AddWithValue("$game",value.GameId.ToString());command.Parameters.AddWithValue("$profile",value.SaveProfileId.ToString());command.Parameters.AddWithValue("$device",value.DeviceId.ToString());command.Parameters.AddWithValue("$source",value.SourcePath);command.Parameters.AddWithValue("$target",value.TargetPath);command.Parameters.AddWithValue("$backup",value.BackupPath);command.Parameters.AddWithValue("$snapshot",value.SnapshotPath);command.Parameters.AddWithValue("$state",value.State.ToString());command.Parameters.AddWithValue("$started",value.StartedUtc.ToString("O"));command.Parameters.AddWithValue("$updated",value.UpdatedUtc.ToString("O"));command.Parameters.AddWithValue("$completed",(object?)value.CompletedUtc?.ToString("O")??DBNull.Value);command.Parameters.AddWithValue("$manifest",(object?)value.ManifestHash??DBNull.Value);command.Parameters.AddWithValue("$junctionTarget",(object?)value.JunctionTarget??DBNull.Value);command.Parameters.AddWithValue("$tag",(object?)value.ReparseTag??DBNull.Value);command.Parameters.AddWithValue("$verified",(object?)value.LastVerificationUtc?.ToString("O")??DBNull.Value);command.Parameters.AddWithValue("$failure",(object?)value.FailureReason??DBNull.Value);command.Parameters.AddWithValue("$json",JsonSerializer.Serialize(value));await command.ExecuteNonQueryAsync(ct);}
    private async Task<IReadOnlyList<JunctionOperation>> QueryAsync(string where,CancellationToken ct){await database.InitializeAsync(ct);var result=new List<JunctionOperation>();await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText=$"SELECT Json FROM JunctionOperations {where} ORDER BY StartedUtc";await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct)){var value=JsonSerializer.Deserialize<JunctionOperation>(reader.GetString(0));if(value is not null)result.Add(value);}return result;}
}

public sealed class GameRepository(SqliteDatabase database) : IGameRepository
{
    public async Task<IReadOnlyList<Game>> GetAllAsync(CancellationToken ct = default)
    {
        var values = new List<Game>(); await using var connection = database.CreateConnection(); await connection.OpenAsync(ct);
        var command = connection.CreateCommand(); command.CommandText = "SELECT Json FROM Games ORDER BY Name";
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)) values.Add(NormalizeLifecycle(JsonSerializer.Deserialize<Game>(reader.GetString(0)) ?? throw new InvalidDataException("Game JSON inválido.")));
        return values;
    }
    public async Task UpsertAsync(Game value, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value.Name); value.ModifiedUtc = DateTimeOffset.UtcNow;
        await using var connection = database.CreateConnection(); await connection.OpenAsync(ct); var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO Games(Id,Name,Json,ModifiedUtc) VALUES($id,$name,$json,$modified)
            ON CONFLICT(Id) DO UPDATE SET Name=$name,Json=$json,ModifiedUtc=$modified
            WHERE json_extract(Games.Json,'$.RemoteContentDeletedUtc') IS NULL
               OR json_extract(excluded.Json,'$.RemoteContentDeletedUtc') IS NOT NULL
            """;
        command.Parameters.AddWithValue("$id", value.Id.ToString()); command.Parameters.AddWithValue("$name", value.Name);
        command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(value)); command.Parameters.AddWithValue("$modified", value.ModifiedUtc.ToString("O")); await command.ExecuteNonQueryAsync(ct);
    }
    public async Task<Game?> GetAsync(Guid id, CancellationToken ct = default)
    {
        await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="SELECT Json FROM Games WHERE Id=$id";command.Parameters.AddWithValue("$id",id.ToString());var json=(string?)await command.ExecuteScalarAsync(ct);return json is null?null:NormalizeLifecycle(JsonSerializer.Deserialize<Game>(json)??throw new InvalidDataException("Game JSON inválido."));
    }
    public async Task<IReadOnlyList<Game>> QueryAsync(GameQuery query, CancellationToken ct = default)
    {
        IEnumerable<Game> values=await GetAllAsync(ct);
        values=values.Where(value=>!value.IsRemovedFromLibrary);
        if(!string.IsNullOrWhiteSpace(query.Search)){var search=query.Search.Trim();values=values.Where(value=>value.Name.Contains(search,StringComparison.OrdinalIgnoreCase)||value.AlternativeNames.Any(name=>name.Contains(search,StringComparison.OrdinalIgnoreCase)));}
        if(!string.IsNullOrWhiteSpace(query.Category))values=values.Where(value=>value.Categories.Contains(query.Category,StringComparer.OrdinalIgnoreCase));
        if(query.Favorites.HasValue)values=values.Where(value=>value.IsFavorite==query.Favorites.Value);
        if(query.Installed.HasValue&&query.DeviceId.HasValue){await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="SELECT Json FROM GameInstallations WHERE DeviceId=$device";command.Parameters.AddWithValue("$device",query.DeviceId.Value.ToString());var installed=new HashSet<Guid>();await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct)){var item=JsonSerializer.Deserialize<GameInstallation>(reader.GetString(0));if(item is not null&&((!string.IsNullOrWhiteSpace(item.ExecutablePath)&&File.Exists(item.ExecutablePath))||(!string.IsNullOrWhiteSpace(item.ShortcutPath)&&File.Exists(item.ShortcutPath))||!string.IsNullOrWhiteSpace(item.LaunchUri)))installed.Add(item.GameId);}values=values.Where(value=>installed.Contains(value.Id)==query.Installed.Value);}
        values=query.SortBy.Equals("Modified",StringComparison.OrdinalIgnoreCase)?values.OrderByDescending(value=>value.LastPlayedUtc.HasValue).ThenByDescending(value=>value.LastPlayedUtc):query.SortBy.Equals("Created",StringComparison.OrdinalIgnoreCase)?values.OrderByDescending(value=>value.CreatedUtc):values.OrderBy(value=>string.IsNullOrWhiteSpace(value.SortName)?value.Name:value.SortName,StringComparer.OrdinalIgnoreCase);
        return values.ToArray();
    }
    public async Task DeleteRecordAsync(Guid id, CancellationToken ct = default){await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="DELETE FROM Games WHERE Id=$id";command.Parameters.AddWithValue("$id",id.ToString());await command.ExecuteNonQueryAsync(ct);}
    public Task<int> CountAsync(CancellationToken ct = default) => RepositoryHelpers.CountAsync(database, "Games", ct);
    private static Game NormalizeLifecycle(Game value){if(value.IsArchived&&!value.IsRemovedFromLibrary){value.IsRemovedFromLibrary=true;value.LibraryStateUpdatedUtc=value.ArchivedUtc??value.ModifiedUtc;value.LibraryStateSyncPending=true;}return value;}
}

public sealed class GameInstallationRepository(SqliteDatabase database) : IGameInstallationRepository
{
    public async Task<IReadOnlyList<GameInstallation>> GetAllAsync(CancellationToken ct=default){var values=new List<GameInstallation>();await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="SELECT Json FROM GameInstallations";await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct))values.Add(RefreshAvailability(JsonSerializer.Deserialize<GameInstallation>(reader.GetString(0))??throw new InvalidDataException("GameInstallation JSON inválido.")));return values;}
    public async Task<GameInstallation?> GetAsync(Guid gameId,Guid deviceId,CancellationToken ct=default){await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="SELECT Json FROM GameInstallations WHERE GameId=$game AND DeviceId=$device";command.Parameters.AddWithValue("$game",gameId.ToString());command.Parameters.AddWithValue("$device",deviceId.ToString());var json=(string?)await command.ExecuteScalarAsync(ct);return json is null?null:RefreshAvailability(JsonSerializer.Deserialize<GameInstallation>(json)??throw new InvalidDataException("GameInstallation JSON inválido."));}
    public async Task UpsertAsync(GameInstallation value,CancellationToken ct=default){if(value.GameId==Guid.Empty||value.DeviceId==Guid.Empty)throw new ArgumentException("GameId y DeviceId son obligatorios.");NormalizeCompatibility(value);await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="INSERT INTO GameInstallations(Id,GameId,DeviceId,IsInstalled,Json,ModifiedUtc) VALUES($id,$game,$device,$installed,$json,$modified) ON CONFLICT(GameId,DeviceId) DO UPDATE SET IsInstalled=$installed,Json=$json,ModifiedUtc=$modified";command.Parameters.AddWithValue("$id",value.Id.ToString());command.Parameters.AddWithValue("$game",value.GameId.ToString());command.Parameters.AddWithValue("$device",value.DeviceId.ToString());command.Parameters.AddWithValue("$installed",value.IsInstalled?1:0);command.Parameters.AddWithValue("$json",JsonSerializer.Serialize(value));command.Parameters.AddWithValue("$modified",DateTimeOffset.UtcNow.ToString("O"));await command.ExecuteNonQueryAsync(ct);}
    public async Task RemoveFromDeviceAsync(Guid gameId,Guid deviceId,CancellationToken ct=default){var value=await GetAsync(gameId,deviceId,ct);if(value is null)return;value.IsInstalled=false;value.ExecutableExists=false;value.ShortcutExists=false;value.LastVerifiedUtc=DateTimeOffset.UtcNow;await UpsertAsync(value,ct);}
    private static GameInstallation RefreshAvailability(GameInstallation value){NormalizeCompatibility(value);value.ExecutableExists=!string.IsNullOrWhiteSpace(value.ResolvedExecutablePath)&&File.Exists(value.ResolvedExecutablePath);value.ShortcutExists=!string.IsNullOrWhiteSpace(value.ShortcutPath)&&File.Exists(value.ShortcutPath);value.IsInstalled=(!string.IsNullOrWhiteSpace(value.LaunchPath)&&File.Exists(value.LaunchPath)&&!PointsToDeletedGame(value))||!string.IsNullOrWhiteSpace(value.LaunchUri);return value;}
    // A shortcut or script can outlive the game it starts; the program it was resolved to decides then.
    private static bool PointsToDeletedGame(GameInstallation value)
    {
        if(!IsIndirectLauncher(value.LaunchPath))return false;
        var program=value.ResolvedExecutablePath??value.DeletedProgramPath;
        return !string.IsNullOrWhiteSpace(program)&&Path.IsPathFullyQualified(program)&&!File.Exists(program);
    }
    internal static bool IsIndirectLauncher(string? path)=>Path.GetExtension(path??"").ToLowerInvariant() is ".lnk" or ".bat" or ".cmd";
    private static void NormalizeCompatibility(GameInstallation value){value.LaunchPath??=value.ShortcutPath??value.ExecutablePath;value.ResolvedExecutablePath??=value.ExecutablePath??(value.LaunchPath?.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)==true?value.LaunchPath:null);value.ExecutablePath??=value.ResolvedExecutablePath;}
}

public sealed class CategoryRepository(SqliteDatabase database) : ICategoryRepository
{
    public async Task<IReadOnlyList<GameCategory>> GetAllAsync(CancellationToken ct=default){var values=new List<GameCategory>();await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="SELECT Json FROM Categories ORDER BY Name";await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct))values.Add(JsonSerializer.Deserialize<GameCategory>(reader.GetString(0))??throw new InvalidDataException("Category JSON inválido."));return values;}
    public async Task<GameCategory> CreateAsync(string name,CancellationToken ct=default){ArgumentException.ThrowIfNullOrWhiteSpace(name);var existing=(await GetAllAsync(ct)).FirstOrDefault(value=>value.Name.Equals(name.Trim(),StringComparison.OrdinalIgnoreCase));if(existing is not null)return existing;var value=new GameCategory{Name=name.Trim()};await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="INSERT INTO Categories(Id,Name,Json) VALUES($id,$name,$json)";command.Parameters.AddWithValue("$id",value.Id.ToString());command.Parameters.AddWithValue("$name",value.Name);command.Parameters.AddWithValue("$json",JsonSerializer.Serialize(value));await command.ExecuteNonQueryAsync(ct);return value;}
    public async Task RenameAsync(Guid id,string name,CancellationToken ct=default){ArgumentException.ThrowIfNullOrWhiteSpace(name);var values=await GetAllAsync(ct);var value=values.FirstOrDefault(item=>item.Id==id)??throw new KeyNotFoundException("Categoría no encontrada.");value.Name=name.Trim();await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="UPDATE Categories SET Name=$name,Json=$json WHERE Id=$id";command.Parameters.AddWithValue("$id",id.ToString());command.Parameters.AddWithValue("$name",value.Name);command.Parameters.AddWithValue("$json",JsonSerializer.Serialize(value));await command.ExecuteNonQueryAsync(ct);}
    public async Task DeleteAsync(Guid id,CancellationToken ct=default){await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="DELETE FROM Categories WHERE Id=$id";command.Parameters.AddWithValue("$id",id.ToString());await command.ExecuteNonQueryAsync(ct);}
}

public sealed class SaveProfileRepository(SqliteDatabase database) : ISaveProfileRepository
{
    public async Task<IReadOnlyList<SaveProfile>> GetAllAsync(CancellationToken ct = default)
    {
        var values = new List<SaveProfile>(); await using var connection = database.CreateConnection(); await connection.OpenAsync(ct);
        var command = connection.CreateCommand(); command.CommandText = "SELECT Json FROM SaveProfiles"; await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct)){var value=JsonSerializer.Deserialize<SaveProfile>(reader.GetString(0))??throw new InvalidDataException("SaveProfile JSON inválido.");value.ExpandedOriginalPath=value.NormalizedPath;values.Add(value);}return values;
    }
    public async Task<IReadOnlyList<SaveProfile>> GetByGameAsync(Guid gameId,CancellationToken ct=default)=>(await GetAllAsync(ct)).Where(value=>value.GameId==gameId).ToArray();
    public async Task<SaveProfile?> FindEquivalentAsync(Guid gameId,Guid deviceId,string normalizedPath,CancellationToken ct=default)
    {
        await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="SELECT Json FROM SaveProfiles WHERE GameId=$game AND DeviceId=$device AND NormalizedPath=$path COLLATE NOCASE LIMIT 1";command.Parameters.AddWithValue("$game",gameId.ToString());command.Parameters.AddWithValue("$device",deviceId.ToString());command.Parameters.AddWithValue("$path",normalizedPath);var json=(string?)await command.ExecuteScalarAsync(ct);if(json is null)return null;var value=JsonSerializer.Deserialize<SaveProfile>(json)??throw new InvalidDataException("SaveProfile JSON inválido.");value.ExpandedOriginalPath=value.NormalizedPath;return value;
    }
    public async Task<bool> TryAddAsync(SaveProfile value,CancellationToken ct=default)
    {
        Prepare(value);await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="INSERT OR IGNORE INTO SaveProfiles(Id,GameId,DeviceId,NormalizedPath,CreatedUtc,ModifiedUtc,Json) VALUES($id,$game,$device,$path,$created,$modified,$json)";AddParameters(command,value);return await command.ExecuteNonQueryAsync(ct)==1;
    }
    public async Task UpsertAsync(SaveProfile value, CancellationToken ct = default)
    {
        Prepare(value);await using var connection = database.CreateConnection(); await connection.OpenAsync(ct); var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO SaveProfiles(Id,GameId,DeviceId,NormalizedPath,CreatedUtc,ModifiedUtc,Json) VALUES($id,$game,$device,$path,$created,$modified,$json) ON CONFLICT(Id) DO UPDATE SET GameId=$game,DeviceId=$device,NormalizedPath=$path,ModifiedUtc=$modified,Json=$json";AddParameters(command,value);await command.ExecuteNonQueryAsync(ct);
    }
    public async Task DeleteAsync(Guid id,CancellationToken ct=default)
    {
        await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="DELETE FROM SaveProfiles WHERE Id=$id";command.Parameters.AddWithValue("$id",id.ToString());await command.ExecuteNonQueryAsync(ct);
    }
    public Task<int> CountAsync(CancellationToken ct = default) => RepositoryHelpers.CountAsync(database, "SaveProfiles", ct);
    private static void Prepare(SaveProfile value){if(string.IsNullOrWhiteSpace(value.NormalizedPath)&&!string.IsNullOrWhiteSpace(value.OriginalPathTemplate)){var safety=new PathSafetyService().Evaluate(value.OriginalPathTemplate);value.NormalizedPath=safety.NormalizedPath;value.ExpandedOriginalPath=safety.NormalizedPath;value.SafetyLevel=safety.Level;value.SafetyReason=safety.Reasons.Count==0?"Ruta específica sin indicadores críticos.":string.Join(" ",safety.Reasons);}value.ModifiedUtc=DateTimeOffset.UtcNow;}
    private static void AddParameters(SqliteCommand command,SaveProfile value){command.Parameters.AddWithValue("$id",value.Id.ToString());command.Parameters.AddWithValue("$game",(object?)value.GameId?.ToString()??DBNull.Value);command.Parameters.AddWithValue("$device",(object?)value.DeviceId?.ToString()??DBNull.Value);command.Parameters.AddWithValue("$path",(object?)value.NormalizedPath??DBNull.Value);command.Parameters.AddWithValue("$created",value.CreatedUtc.ToString("O"));command.Parameters.AddWithValue("$modified",value.ModifiedUtc.ToString("O"));command.Parameters.AddWithValue("$json",JsonSerializer.Serialize(value));}
}

public sealed class SettingsRepository(SqliteDatabase database) : ISettingsRepository
{
    public async Task<string?> GetAsync(string key, CancellationToken ct = default) { await using var c=database.CreateConnection(); await c.OpenAsync(ct); var cmd=c.CreateCommand(); cmd.CommandText="SELECT Value FROM Settings WHERE Key=$key"; cmd.Parameters.AddWithValue("$key",key); return (string?)await cmd.ExecuteScalarAsync(ct); }
    public async Task SetAsync(string key, string value, CancellationToken ct = default) { await using var c=database.CreateConnection(); await c.OpenAsync(ct); var cmd=c.CreateCommand(); cmd.CommandText="INSERT INTO Settings(Key,Value) VALUES($key,$value) ON CONFLICT(Key) DO UPDATE SET Value=$value"; cmd.Parameters.AddWithValue("$key",key); cmd.Parameters.AddWithValue("$value",value); await cmd.ExecuteNonQueryAsync(ct); }
    public async Task RemoveAsync(string key,CancellationToken ct=default){await using var c=database.CreateConnection();await c.OpenAsync(ct);var cmd=c.CreateCommand();cmd.CommandText="DELETE FROM Settings WHERE Key=$key";cmd.Parameters.AddWithValue("$key",key);await cmd.ExecuteNonQueryAsync(ct);}
}

public sealed class GameSessionRepository(SqliteDatabase database):IGameSessionRepository
{
    public async Task<IReadOnlyList<GameSession>> GetAllAsync(CancellationToken ct=default){var values=new List<GameSession>();await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="SELECT Json FROM GameSessions ORDER BY StartUtc DESC";await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct))values.Add(JsonSerializer.Deserialize<GameSession>(reader.GetString(0))??throw new InvalidDataException("GameSession JSON inválido."));return values;}
    public async Task<IReadOnlyList<GameSession>> GetOpenAsync(Guid deviceId,CancellationToken ct=default){var values=new List<GameSession>();await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="SELECT Json FROM GameSessions WHERE DeviceId=$device AND EndUtc IS NULL AND Status IN ('Starting','Running','Recovered','Interrupted') ORDER BY StartUtc";command.Parameters.AddWithValue("$device",deviceId.ToString());await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct))values.Add(JsonSerializer.Deserialize<GameSession>(reader.GetString(0))??throw new InvalidDataException("GameSession JSON inválido."));return values;}
    public async Task<GameSession?> GetActiveAsync(Guid gameId,Guid deviceId,CancellationToken ct=default){await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="SELECT Json FROM GameSessions WHERE GameId=$game AND DeviceId=$device AND EndUtc IS NULL AND Status IN ('Starting','Running','Recovered','Interrupted') LIMIT 1";command.Parameters.AddWithValue("$game",gameId.ToString());command.Parameters.AddWithValue("$device",deviceId.ToString());var json=(string?)await command.ExecuteScalarAsync(ct);return json is null?null:JsonSerializer.Deserialize<GameSession>(json);}
    public async Task<GameSession?> GetAsync(Guid id,CancellationToken ct=default){await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="SELECT Json FROM GameSessions WHERE Id=$id";command.Parameters.AddWithValue("$id",id.ToString());var json=(string?)await command.ExecuteScalarAsync(ct);return json is null?null:JsonSerializer.Deserialize<GameSession>(json);}
    public async Task UpsertAsync(GameSession value,CancellationToken ct=default){await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText="""
        INSERT INTO GameSessions(Id,GameId,InstallationId,DeviceId,Status,StartUtc,EndUtc,LastHeartbeatUtc,TrackedProcessId,TrackedProcessStartUtc,Json)
        VALUES($id,$game,$installation,$device,$status,$start,$end,$heartbeat,$pid,$processStart,$json)
        ON CONFLICT(Id) DO UPDATE SET InstallationId=$installation,DeviceId=$device,Status=$status,StartUtc=$start,EndUtc=$end,LastHeartbeatUtc=$heartbeat,TrackedProcessId=$pid,TrackedProcessStartUtc=$processStart,Json=$json
        """;command.Parameters.AddWithValue("$id",value.Id.ToString());command.Parameters.AddWithValue("$game",value.GameId.ToString());command.Parameters.AddWithValue("$installation",value.GameInstallationId==Guid.Empty?DBNull.Value:value.GameInstallationId.ToString());command.Parameters.AddWithValue("$device",value.DeviceId.ToString());command.Parameters.AddWithValue("$status",value.Status.ToString());command.Parameters.AddWithValue("$start",value.StartUtc.ToString("O"));command.Parameters.AddWithValue("$end",(object?)value.EndUtc?.ToString("O")??DBNull.Value);command.Parameters.AddWithValue("$heartbeat",(object?)value.LastHeartbeatUtc?.ToString("O")??DBNull.Value);command.Parameters.AddWithValue("$pid",(object?)value.TrackedProcessId??DBNull.Value);command.Parameters.AddWithValue("$processStart",(object?)value.TrackedProcessStartUtc?.ToString("O")??DBNull.Value);command.Parameters.AddWithValue("$json",JsonSerializer.Serialize(value));await command.ExecuteNonQueryAsync(ct);}
    public async Task CompleteAndApplyAsync(GameSession session,Game game,CancellationToken ct=default)
    {
        if(session.GameId!=game.Id)throw new ArgumentException("La sesión no pertenece al juego.",nameof(game));
        await using var connection=database.CreateConnection();await connection.OpenAsync(ct);
        await using var transaction=await connection.BeginTransactionAsync(ct);
        try
        {
            var read=connection.CreateCommand();read.Transaction=(SqliteTransaction)transaction;
            read.CommandText="SELECT Json FROM GameSessions WHERE Id=$id AND GameId=$game";
            read.Parameters.AddWithValue("$id",session.Id.ToString());read.Parameters.AddWithValue("$game",session.GameId.ToString());
            var previousJson=(string?)await read.ExecuteScalarAsync(ct);
            var previous=previousJson is null?null:JsonSerializer.Deserialize<GameSession>(previousJson);
            if(previous is null||previous.PlayTimeApplied){await transaction.CommitAsync(ct);return;}
            read.CommandText="SELECT Json FROM Games WHERE Id=$game";
            var currentJson=(string?)await read.ExecuteScalarAsync(ct);
            var current=currentJson is null?null:JsonSerializer.Deserialize<Game>(currentJson);
            if(current is not null)
            {
                // Only session statistics are merged; the launch-time Game is never persisted.
                current.TrackedPlayTime+=session.Duration;current.TotalSessionCount++;
                if(session.EndUtc.HasValue&&(!current.LastPlayedUtc.HasValue||session.EndUtc>current.LastPlayedUtc))current.LastPlayedUtc=session.EndUtc;
                current.ModifiedUtc=DateTimeOffset.UtcNow;
                var update=connection.CreateCommand();update.Transaction=(SqliteTransaction)transaction;
                update.CommandText="UPDATE Games SET Json=$json,ModifiedUtc=$modified WHERE Id=$id";
                update.Parameters.AddWithValue("$id",session.GameId.ToString());update.Parameters.AddWithValue("$json",JsonSerializer.Serialize(current));
                update.Parameters.AddWithValue("$modified",current.ModifiedUtc.ToString("O"));await update.ExecuteNonQueryAsync(ct);
            }
            session.PlayTimeApplied=true;
            var complete=connection.CreateCommand();complete.Transaction=(SqliteTransaction)transaction;
            complete.CommandText="UPDATE GameSessions SET Status=$status,EndUtc=$end,LastHeartbeatUtc=$heartbeat,Json=$json WHERE Id=$id";
            complete.Parameters.AddWithValue("$id",session.Id.ToString());complete.Parameters.AddWithValue("$status",session.Status.ToString());
            complete.Parameters.AddWithValue("$end",(object?)session.EndUtc?.ToString("O")??DBNull.Value);
            complete.Parameters.AddWithValue("$heartbeat",(object?)session.LastHeartbeatUtc?.ToString("O")??DBNull.Value);
            complete.Parameters.AddWithValue("$json",JsonSerializer.Serialize(session));await complete.ExecuteNonQueryAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch{await transaction.RollbackAsync(CancellationToken.None);throw;}
    }

}

public sealed class FirstRunService(SqliteDatabase database) : IFirstRunService
{
    public async Task<FirstRunState> GetAsync(CancellationToken ct = default) { await using var c=database.CreateConnection(); await c.OpenAsync(ct); var cmd=c.CreateCommand(); cmd.CommandText="SELECT Json FROM FirstRunState WHERE Id=1"; var json=(string?)await cmd.ExecuteScalarAsync(ct); return json is null ? new FirstRunState() : JsonSerializer.Deserialize<FirstRunState>(json) ?? new FirstRunState(); }
    public async Task SaveAsync(FirstRunState state, CancellationToken ct = default) { await using var c=database.CreateConnection(); await c.OpenAsync(ct); var cmd=c.CreateCommand(); cmd.CommandText="INSERT INTO FirstRunState(Id,Json) VALUES(1,$json) ON CONFLICT(Id) DO UPDATE SET Json=$json"; cmd.Parameters.AddWithValue("$json",JsonSerializer.Serialize(state)); await cmd.ExecuteNonQueryAsync(ct); }
}

internal static class RepositoryHelpers
{
    public static async Task<int> CountAsync(SqliteDatabase database, string table, CancellationToken ct) { await using var c=database.CreateConnection(); await c.OpenAsync(ct); var cmd=c.CreateCommand(); cmd.CommandText=$"SELECT COUNT(*) FROM {table}"; return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct)); }
}
