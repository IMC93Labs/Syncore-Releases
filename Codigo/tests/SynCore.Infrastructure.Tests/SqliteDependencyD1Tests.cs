using System.Security.Cryptography;
using System.Text;
using SynCore.Core;
using SynCore.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SqliteDependencyD1Tests
{
    private static readonly Guid GameId=Guid.Parse("d1000000-0000-0000-0000-000000000001");
    private static readonly Guid SessionId=Guid.Parse("d1000000-0000-0000-0000-000000000002");
    private static readonly Guid DeviceId=Guid.Parse("d1000000-0000-0000-0000-000000000003");

    [Fact]
    public async Task ExistingDatabasePreservesSchemaCrudTransactionsAndTwentyReopenCycles()
    {
        var externalRoot=Environment.GetEnvironmentVariable("GSH_D1_DATABASE_ROOT");
        var root=externalRoot??Path.Combine(Path.GetTempPath(),"gsh-d1-self-test-"+Guid.NewGuid().ToString("N"));
        var before=Environment.GetEnvironmentVariable("GSH_D1_PHASE")=="before";
        if(before&&Directory.Exists(root))Directory.Delete(root,true);
        var paths=new AppPaths(false,root,deviceIdOverride:DeviceId);paths.EnsureDirectories();
        var database=new SqliteDatabase(paths);

        if(!File.Exists(paths.DatabasePath))
        {
            await database.InitializeAsync();
            await SeedAsync(database);
            await File.WriteAllTextAsync(Path.Combine(root,"d1-schema.sha256"),await SchemaHashAsync(database));
        }

        await database.InitializeAsync();
        Assert.Equal((await File.ReadAllTextAsync(Path.Combine(root,"d1-schema.sha256"))).Trim(),await SchemaHashAsync(database));
        Assert.Equal("D1 baseline",(await new GameRepository(database).GetAsync(GameId))?.Name);
        Assert.Equal("enabled",await new SettingsRepository(database).GetAsync("d1.setting"));
        Assert.Equal(SessionId,(await new GameSessionRepository(database).GetAsync(SessionId))?.Id);
        Assert.Equal(CloudEngineState.LocalReady,(await new CloudStateRepository(database).GetSaveSetAsync(GameId,DeviceId))?.State);
        if(before)return;

        var games=new GameRepository(database);var temporary=new Game{Name="D1 CRUD"};await games.UpsertAsync(temporary);Assert.NotNull(await games.GetAsync(temporary.Id));temporary.Name="D1 CRUD updated";await games.UpsertAsync(temporary);Assert.Equal("D1 CRUD updated",(await games.GetAsync(temporary.Id))?.Name);await games.DeleteRecordAsync(temporary.Id);Assert.Null(await games.GetAsync(temporary.Id));
        await using(var connection=database.CreateConnection())
        {
            await connection.OpenAsync();await using var transaction=await connection.BeginTransactionAsync();var command=connection.CreateCommand();command.Transaction=(SqliteTransaction)transaction;command.CommandText="INSERT INTO Settings(Key,Value) VALUES('d1.rollback','must-not-persist')";await command.ExecuteNonQueryAsync();await transaction.RollbackAsync();
        }
        Assert.Null(await new SettingsRepository(database).GetAsync("d1.rollback"));

        for(var cycle=0;cycle<20;cycle++)
        {
            await using(var connection=database.CreateConnection())
            {
                await connection.OpenAsync();await using var transaction=await connection.BeginTransactionAsync();var command=connection.CreateCommand();command.Transaction=(SqliteTransaction)transaction;command.CommandText="INSERT INTO Settings(Key,Value) VALUES('d1.cycle',$value) ON CONFLICT(Key) DO UPDATE SET Value=$value";command.Parameters.AddWithValue("$value",cycle.ToString());await command.ExecuteNonQueryAsync();await transaction.CommitAsync();
            }
            await using var reopened=database.CreateConnection();await reopened.OpenAsync();var read=reopened.CreateCommand();read.CommandText="SELECT Value FROM Settings WHERE Key='d1.cycle'";Assert.Equal(cycle.ToString(),await read.ExecuteScalarAsync());
        }
        Assert.Equal((await File.ReadAllTextAsync(Path.Combine(root,"d1-schema.sha256"))).Trim(),await SchemaHashAsync(database));

        if(externalRoot is null)Directory.Delete(root,true);
    }

    private static async Task SeedAsync(SqliteDatabase database)
    {
        await new GameRepository(database).UpsertAsync(new(){Id=GameId,Name="D1 baseline"});
        await new SettingsRepository(database).SetAsync("d1.setting","enabled");
        await new GameSessionRepository(database).UpsertAsync(new(){Id=SessionId,GameId=GameId,DeviceId=DeviceId,StartUtc=DateTimeOffset.Parse("2026-01-01T00:00:00Z"),EndUtc=DateTimeOffset.Parse("2026-01-01T00:05:00Z"),Duration=TimeSpan.FromMinutes(5),Status=GameSessionStatus.Completed,CompletedNormally=true});
        await new CloudStateRepository(database).UpsertSaveSetAsync(new(){Id=CloudIdentity.SaveSetId(GameId),GameId=GameId,DeviceId=DeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true});
    }

    private static async Task<string> SchemaHashAsync(SqliteDatabase database)
    {
        await using var connection=database.CreateConnection();await connection.OpenAsync();var command=connection.CreateCommand();command.CommandText="SELECT type||'|'||name||'|'||tbl_name||'|'||COALESCE(sql,'') FROM sqlite_master WHERE name NOT LIKE 'sqlite_%' ORDER BY type,name";var schema=new StringBuilder();await using var reader=await command.ExecuteReaderAsync();while(await reader.ReadAsync())schema.AppendLine(reader.GetString(0));return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(schema.ToString())));
    }
}
