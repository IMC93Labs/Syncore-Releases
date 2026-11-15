using System.Text.Json;
using SynCore.Core;
using Microsoft.Data.Sqlite;

namespace SynCore.Infrastructure;

public sealed class CloudStateRepository(SqliteDatabase database):ICloudStateRepository
{
    private const string OperationUpsert="""
        INSERT INTO CloudSyncOperations(OperationId,GameId,SaveSetId,Kind,Stage,Sequence,UpdatedUtc,Json)
        VALUES($id,$game,$set,$kind,$stage,$sequence,$updated,$json)
        ON CONFLICT(OperationId) DO UPDATE SET Stage=$stage,Sequence=$sequence,UpdatedUtc=$updated,Json=$json
        WHERE excluded.Sequence>=CloudSyncOperations.Sequence
          AND NOT(CloudSyncOperations.Stage IN ('Completed','Blocked','Superseded') AND excluded.Stage NOT IN ('Completed','Blocked','Superseded'))
        """;
    private const string SessionUpsert="""
        INSERT INTO CloudSessionJournals(SessionId,GameId,SaveSetId,State,Sequence,UpdatedUtc,Checksum,Json)
        VALUES($id,$game,$set,$state,$sequence,$updated,$checksum,$json)
        ON CONFLICT(SessionId) DO UPDATE SET State=$state,Sequence=$sequence,UpdatedUtc=$updated,Checksum=$checksum,Json=$json
        WHERE excluded.Sequence>=CloudSessionJournals.Sequence
          AND NOT(CloudSessionJournals.State IN ('Synced','ReadyToPlay','Conflict') AND excluded.State IN ('Playing','InterruptedSession','Downloading','ApplyingDownload','Uploading'))
        """;

    public Task<GameSaveSet?> GetSaveSetAsync(Guid gameId,Guid deviceId,CancellationToken ct=default)=>ReadSaveSetAsync("SELECT Json,Revision FROM GameSaveSets WHERE GameId=$game AND DeviceId=$device",[("$game",gameId.ToString()),("$device",deviceId.ToString())],ct);
    public Task<IReadOnlyList<GameSaveSet>> GetSaveSetsAsync(CancellationToken ct=default)=>ReadSaveSetsAsync("SELECT Json,Revision FROM GameSaveSets ORDER BY UpdatedUtc",[],ct);

    public async Task UpsertSaveSetAsync(GameSaveSet value,CancellationToken ct=default)
    {
        var expected=value.Revision;if(!await TryUpsertSaveSetAsync(value,ct))throw new CloudStateConcurrencyException(value.GameId,expected);
    }

    public async Task<bool> TryUpsertSaveSetAsync(GameSaveSet value,CancellationToken ct=default)
    {
        await database.InitializeAsync(ct);await using var connection=database.CreateConnection();await connection.OpenAsync(ct);await using var transaction=await connection.BeginTransactionAsync(ct);
        try{var changed=await TryWriteSaveSetAsync(connection,(SqliteTransaction)transaction,value,true,true,ct);await transaction.CommitAsync(ct);return changed;}
        catch{await transaction.RollbackAsync(CancellationToken.None);throw;}
    }

    public async Task<bool> TryUpdateSaveSetAuxiliaryAsync(Guid gameId,Guid deviceId,long expectedRevision,SaveSetAuxiliaryUpdate update,CancellationToken ct=default)
    {
        await database.InitializeAsync(ct);await using var connection=database.CreateConnection();await connection.OpenAsync(ct);await using var transaction=await connection.BeginTransactionAsync(ct);
        try
        {
            var read=connection.CreateCommand();read.Transaction=(SqliteTransaction)transaction;read.CommandText="SELECT Json,Revision FROM GameSaveSets WHERE GameId=$game AND DeviceId=$device";read.Parameters.AddWithValue("$game",gameId.ToString());read.Parameters.AddWithValue("$device",deviceId.ToString());
            GameSaveSet? value=null;await using(var reader=await read.ExecuteReaderAsync(ct))if(await reader.ReadAsync(ct)){var revision=reader.GetInt64(1);if(revision==expectedRevision){value=JsonSerializer.Deserialize<GameSaveSet>(reader.GetString(0));if(value is not null)value.Revision=revision;}}
            if(value is null){await transaction.CommitAsync(ct);return false;}
            if(update.RemoteRepairPending.HasValue)value.RemoteRepairPending=update.RemoteRepairPending.Value;if(update.RemoteRepairMessage is not null||update.RemoteRepairPending==false)value.RemoteRepairMessage=update.RemoteRepairMessage;
            if(update.ManualRecoveryPending.HasValue)value.ManualRecoveryPending=update.ManualRecoveryPending.Value;if(update.ManualRecoveryMessage is not null||update.ManualRecoveryPending==false)value.ManualRecoveryMessage=update.ManualRecoveryMessage;
            var changed=await TryWriteSaveSetAsync(connection,(SqliteTransaction)transaction,value,false,false,ct);await transaction.CommitAsync(ct);return changed;
        }
        catch{await transaction.RollbackAsync(CancellationToken.None);throw;}
    }

    public Task<IReadOnlyList<CloudSyncOperation>> GetIncompleteOperationsAsync(CancellationToken ct=default)=>ListAsync<CloudSyncOperation>("SELECT Json FROM CloudSyncOperations WHERE Stage NOT IN ('Completed','Blocked','Superseded') ORDER BY UpdatedUtc",[],ct);
    public Task<IReadOnlyList<CloudSyncOperation>> GetOperationsForGameAsync(Guid gameId,CancellationToken ct=default)=>ListAsync<CloudSyncOperation>("SELECT Json FROM CloudSyncOperations WHERE GameId=$game ORDER BY UpdatedUtc",[("$game",gameId.ToString())],ct);
    public Task<CloudSyncOperation?> GetOperationAsync(Guid operationId,CancellationToken ct=default)=>ScalarAsync<CloudSyncOperation>("SELECT Json FROM CloudSyncOperations WHERE OperationId=$id",[("$id",operationId.ToString())],ct);
    public Task UpsertOperationAsync(CloudSyncOperation value,CancellationToken ct=default)=>ExecuteAsync(OperationUpsert,OperationParameters(value),ct);

    public async Task<IReadOnlyList<CloudSessionJournal>> GetInterruptedSessionsAsync(CancellationToken ct=default)
    {
        var sessions=await ListAsync<CloudSessionJournal>("SELECT Json FROM CloudSessionJournals WHERE State IN ('Playing','InterruptedSession') ORDER BY UpdatedUtc",[],ct);
        var pending=(await GetIncompleteOperationsAsync(ct)).Select(value=>value.OperationId).ToHashSet();
        var supersedable=(await ListAsync<CloudSyncOperation>("SELECT Json FROM CloudSyncOperations WHERE Stage='Blocked' ORDER BY UpdatedUtc",[],ct)).Where(IsLegacyLocalAdvanceBlock).Select(value=>value.OperationId).ToHashSet();
        return sessions.Where(value=>value.WasInterrupted||!value.EndedUtc.HasValue||value.OperationId is Guid operationId&&(pending.Contains(operationId)||supersedable.Contains(operationId))).ToArray();
    }
    private static bool IsLegacyLocalAdvanceBlock(CloudSyncOperation operation)=>!string.IsNullOrWhiteSpace(operation.PackageId)&&operation.Error?.Contains("partida local cambi",StringComparison.OrdinalIgnoreCase)==true&&operation.Error.Contains("paquete anterior",StringComparison.OrdinalIgnoreCase);
    public Task UpsertSessionAsync(CloudSessionJournal value,CancellationToken ct=default)=>ExecuteAsync(SessionUpsert,SessionParameters(value),ct);
    public Task<CloudSessionJournal?> GetSessionAsync(Guid sessionId,CancellationToken ct=default)=>ScalarAsync<CloudSessionJournal>("SELECT Json FROM CloudSessionJournals WHERE SessionId=$id",[("$id",sessionId.ToString())],ct);
    public Task<CloudSessionJournal?> GetSessionByOperationAsync(Guid operationId,CancellationToken ct=default)=>ScalarAsync<CloudSessionJournal>("SELECT Json FROM CloudSessionJournals WHERE json_extract(Json,'$.OperationId')=$id ORDER BY UpdatedUtc DESC LIMIT 1",[("$id",operationId.ToString())],ct);

    public async Task ApplyReconciliationAsync(IReadOnlyList<CloudSyncOperation> operations,IReadOnlyList<CloudSessionJournal> sessions,IReadOnlyList<GameSaveSet> saveSets,CancellationToken ct=default)
    {
        if(operations.Count==0&&sessions.Count==0&&saveSets.Count==0)return;await database.InitializeAsync(ct);await using var connection=database.CreateConnection();await connection.OpenAsync(ct);await using var transaction=await connection.BeginTransactionAsync(ct);
        try
        {
            foreach(var value in operations)await ExecuteAsync(connection,(SqliteTransaction)transaction,OperationUpsert,OperationParameters(value),ct);
            foreach(var value in sessions)await ExecuteAsync(connection,(SqliteTransaction)transaction,SessionUpsert,SessionParameters(value),ct);
            foreach(var value in saveSets)await TryWriteSaveSetAsync(connection,(SqliteTransaction)transaction,value,false,false,ct);
            await transaction.CommitAsync(ct);
        }
        catch{await transaction.RollbackAsync(CancellationToken.None);throw;}
    }

    public Task UpsertPackageAsync(SavePackageRecord value,CancellationToken ct=default)=>ExecuteAsync("INSERT INTO SavePackages(PackageId,GameId,SaveSetId,PackageHash,ManifestHash,Verified,CreatedUtc,Json) VALUES($id,$game,$set,$hash,$manifest,$verified,$created,$json) ON CONFLICT(PackageId) DO UPDATE SET Verified=$verified,Json=$json",[("$id",value.PackageId),("$game",value.GameId.ToString()),("$set",value.SaveSetId.ToString()),("$hash",value.PackageHash),("$manifest",value.ManifestHash),("$verified",value.Verified?1:0),("$created",value.CreatedUtc.ToString("O")),("$json",JsonSerializer.Serialize(value))],ct);
    public Task<SavePackageRecord?> GetPackageAsync(string packageId,CancellationToken ct=default)=>ScalarAsync<SavePackageRecord>("SELECT Json FROM SavePackages WHERE PackageId=$id",[("$id",packageId)],ct);
    public Task UpsertCommitAsync(RemoteCommit value,CancellationToken ct=default)=>ExecuteAsync("INSERT INTO RemoteCommits(CommitId,GameId,SaveSetId,ParentCommitId,PackageId,OperationId,CreatedUtc,Json) VALUES($id,$game,$set,$parent,$package,$operation,$created,$json) ON CONFLICT(CommitId) DO UPDATE SET Json=$json",[("$id",value.CommitId),("$game",value.GameId.ToString()),("$set",value.SaveSetId.ToString()),("$parent",(object?)value.ParentCommitId??DBNull.Value),("$package",value.PackageId),("$operation",value.OperationId.ToString()),("$created",value.CreatedUtc.ToString("O")),("$json",JsonSerializer.Serialize(value))],ct);
    public Task<RemoteCommit?> GetCommitAsync(string commitId,CancellationToken ct=default)=>ScalarAsync<RemoteCommit>("SELECT Json FROM RemoteCommits WHERE CommitId=$id",[("$id",commitId)],ct);
    public Task UpsertConflictAsync(CloudConflict value,CancellationToken ct=default)=>ExecuteAsync("""
        INSERT INTO CloudConflicts(ConflictId,GameId,SaveSetId,BaseCommitId,CreatedUtc,ResolvedUtc,Json)
        SELECT $id,$game,$set,$base,$created,$resolved,$json
        WHERE $resolved IS NOT NULL OR $local='' OR $remote='' OR NOT EXISTS (
            SELECT 1 FROM CloudConflicts
            WHERE GameId=$game AND SaveSetId=$set AND BaseCommitId=$base AND ConflictId<>$id
              AND json_extract(Json,'$.LocalCommitId')=$local
              AND json_extract(Json,'$.RemoteCommitId')=$remote
              AND (ResolvedUtc IS NULL OR (
                  json_extract(Json,'$.RecoveryRetainedUtc') IS NOT NULL
                  AND json_extract(Json,'$.DiscardedCommitId') IN ($local,$remote)
              ))
        )
        ON CONFLICT(ConflictId) DO UPDATE SET ResolvedUtc=$resolved,Json=$json
        WHERE CloudConflicts.ResolvedUtc IS NULL OR $resolved IS NOT NULL
        """,[("$id",value.ConflictId.ToString()),("$game",value.GameId.ToString()),("$set",value.SaveSetId.ToString()),("$base",value.BaseCommitId),("$created",value.CreatedUtc.ToString("O")),("$resolved",(object?)value.ResolvedUtc?.ToString("O")??DBNull.Value),("$json",JsonSerializer.Serialize(value)),("$local",value.LocalCommitId),("$remote",value.RemoteCommitId)],ct);
    public Task<CloudConflict?> GetConflictAsync(Guid conflictId,CancellationToken ct=default)=>ScalarAsync<CloudConflict>("SELECT Json FROM CloudConflicts WHERE ConflictId=$id",[("$id",conflictId.ToString())],ct);
    public Task<IReadOnlyList<CloudConflict>> GetOpenConflictsAsync(Guid gameId,CancellationToken ct=default)=>ListAsync<CloudConflict>("""
        SELECT pending.Json FROM CloudConflicts AS pending
        WHERE pending.GameId=$game AND pending.ResolvedUtc IS NULL
          AND NOT EXISTS (
            SELECT 1 FROM CloudConflicts AS resolved
            WHERE resolved.GameId=pending.GameId AND resolved.SaveSetId=pending.SaveSetId
              AND resolved.BaseCommitId=pending.BaseCommitId AND resolved.ResolvedUtc IS NOT NULL
              AND json_extract(resolved.Json,'$.RecoveryRetainedUtc') IS NOT NULL
              AND json_extract(resolved.Json,'$.DiscardedCommitId') IN (
                  json_extract(resolved.Json,'$.LocalCommitId'),json_extract(resolved.Json,'$.RemoteCommitId'))
              AND json_extract(resolved.Json,'$.LocalCommitId')=json_extract(pending.Json,'$.LocalCommitId')
              AND json_extract(resolved.Json,'$.RemoteCommitId')=json_extract(pending.Json,'$.RemoteCommitId')
          )
        ORDER BY pending.CreatedUtc
        """,[("$game",gameId.ToString())],ct);

    private static async Task<bool> TryWriteSaveSetAsync(SqliteConnection connection,SqliteTransaction transaction,GameSaveSet value,bool allowInsert,bool writeSources,CancellationToken ct)
    {
        var expected=value.Revision;var next=expected+1;var updated=DateTimeOffset.UtcNow;var previousUpdated=value.UpdatedUtc;value.Revision=next;value.UpdatedUtc=updated;var json=JsonSerializer.Serialize(value);value.Revision=expected;value.UpdatedUtc=previousUpdated;
        var command=connection.CreateCommand();command.Transaction=transaction;
        if(expected==0&&allowInsert)command.CommandText="INSERT INTO GameSaveSets(Id,GameId,DeviceId,State,MigrationState,RemoteProtocolVersion,LegacyMigrationState,ResilientActivationVerified,Revision,UpdatedUtc,Json) VALUES($id,$game,$device,$state,$migration,$protocol,$legacy,$verified,$revision,$updated,$json) ON CONFLICT(GameId,DeviceId) DO NOTHING";
        else{command.CommandText="UPDATE GameSaveSets SET State=$state,MigrationState=$migration,RemoteProtocolVersion=$protocol,LegacyMigrationState=$legacy,ResilientActivationVerified=$verified,Revision=$revision,UpdatedUtc=$updated,Json=$json WHERE GameId=$game AND DeviceId=$device AND Revision=$expected";command.Parameters.AddWithValue("$expected",expected);}
        AddSaveSetParameters(command,value,next,updated,json);var changed=await command.ExecuteNonQueryAsync(ct);if(changed==0)return false;
        if(writeSources)foreach(var source in value.Sources){source.SaveSetId=value.Id;var item=connection.CreateCommand();item.Transaction=transaction;item.CommandText="INSERT INTO GameSaveSources(Id,SaveSetId,LegacySaveProfileId,OriginalPath,ActivePath,Json) VALUES($id,$set,$legacy,$original,$active,$json) ON CONFLICT(Id) DO UPDATE SET OriginalPath=$original,ActivePath=$active,Json=$json";item.Parameters.AddWithValue("$id",source.Id.ToString());item.Parameters.AddWithValue("$set",value.Id.ToString());item.Parameters.AddWithValue("$legacy",(object?)source.LegacySaveProfileId?.ToString()??DBNull.Value);item.Parameters.AddWithValue("$original",source.OriginalPath);item.Parameters.AddWithValue("$active",source.ActivePath);item.Parameters.AddWithValue("$json",JsonSerializer.Serialize(source));await item.ExecuteNonQueryAsync(ct);}
        value.Revision=next;value.UpdatedUtc=updated;return true;
    }

    private static void AddSaveSetParameters(SqliteCommand command,GameSaveSet value,long revision,DateTimeOffset updated,string json)
    {
        command.Parameters.AddWithValue("$id",value.Id.ToString());command.Parameters.AddWithValue("$game",value.GameId.ToString());command.Parameters.AddWithValue("$device",value.DeviceId.ToString());command.Parameters.AddWithValue("$state",value.State.ToString());command.Parameters.AddWithValue("$migration",value.MigrationState.ToString());command.Parameters.AddWithValue("$protocol",value.RemoteProtocolVersion.ToString());command.Parameters.AddWithValue("$legacy",value.LegacyMigrationState.ToString());command.Parameters.AddWithValue("$verified",value.ResilientActivationVerified?1:0);command.Parameters.AddWithValue("$revision",revision);command.Parameters.AddWithValue("$updated",updated.ToString("O"));command.Parameters.AddWithValue("$json",json);
    }
    private static (string Name,object Value)[] OperationParameters(CloudSyncOperation value)=>[("$id",value.OperationId.ToString()),("$game",value.GameId.ToString()),("$set",value.SaveSetId.ToString()),("$kind",value.Kind.ToString()),("$stage",value.Stage.ToString()),("$sequence",value.Sequence),("$updated",value.UpdatedUtc.ToString("O")),("$json",JsonSerializer.Serialize(value))];
    private static (string Name,object Value)[] SessionParameters(CloudSessionJournal value)=>[("$id",value.SessionId.ToString()),("$game",value.GameId.ToString()),("$set",value.SaveSetId.ToString()),("$state",value.State.ToString()),("$sequence",value.Sequence),("$updated",value.UpdatedUtc.ToString("O")),("$checksum",value.Checksum),("$json",JsonSerializer.Serialize(value))];

    private async Task ExecuteAsync(string sql,(string Name,object Value)[] parameters,CancellationToken ct){await database.InitializeAsync(ct);await using var connection=database.CreateConnection();await connection.OpenAsync(ct);await ExecuteAsync(connection,null,sql,parameters,ct);}
    private static async Task ExecuteAsync(SqliteConnection connection,SqliteTransaction? transaction,string sql,(string Name,object Value)[] parameters,CancellationToken ct){var command=connection.CreateCommand();command.Transaction=transaction;command.CommandText=sql;foreach(var item in parameters)command.Parameters.AddWithValue(item.Name,item.Value);await command.ExecuteNonQueryAsync(ct);}
    private async Task<T?> ScalarAsync<T>(string sql,(string Name,object Value)[] parameters,CancellationToken ct){await database.InitializeAsync(ct);await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText=sql;foreach(var item in parameters)command.Parameters.AddWithValue(item.Name,item.Value);var json=(string?)await command.ExecuteScalarAsync(ct);return json is null?default:JsonSerializer.Deserialize<T>(json);}
    private async Task<IReadOnlyList<T>> ListAsync<T>(string sql,(string Name,object Value)[] parameters,CancellationToken ct){await database.InitializeAsync(ct);var values=new List<T>();await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText=sql;foreach(var item in parameters)command.Parameters.AddWithValue(item.Name,item.Value);await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct)){var value=JsonSerializer.Deserialize<T>(reader.GetString(0));if(value is not null)values.Add(value);}return values;}
    private async Task<GameSaveSet?> ReadSaveSetAsync(string sql,(string Name,object Value)[] parameters,CancellationToken ct){var values=await ReadSaveSetsAsync(sql,parameters,ct);return values.FirstOrDefault();}
    private async Task<IReadOnlyList<GameSaveSet>> ReadSaveSetsAsync(string sql,(string Name,object Value)[] parameters,CancellationToken ct){await database.InitializeAsync(ct);var values=new List<GameSaveSet>();await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var command=connection.CreateCommand();command.CommandText=sql;foreach(var item in parameters)command.Parameters.AddWithValue(item.Name,item.Value);await using var reader=await command.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct)){var value=JsonSerializer.Deserialize<GameSaveSet>(reader.GetString(0));if(value is not null){value.Revision=reader.GetInt64(1);values.Add(value);}}return values;}
}
