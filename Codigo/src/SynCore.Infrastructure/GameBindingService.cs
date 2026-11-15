using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using SynCore.Core;
using Microsoft.Data.Sqlite;

namespace SynCore.Infrastructure;

public sealed class GameBindingService(
    SqliteDatabase database,IGameRepository games,IGameInstallationRepository installations,ICloudStateRepository cloud,
    IExecutableInspectionService executables,IShortcutInspectionService shortcuts,IAuditTrailService audit,AppPaths paths,ILaunchTargetResolver? launchTargets=null)
{
    public async Task<GameBindingPlan> PrepareAsync(Guid targetGameId,string selectedPath,CancellationToken ct=default)
    {
        var target=await games.GetAsync(targetGameId,ct)??throw new InvalidOperationException("El juego sincronizado ya no existe.");
        selectedPath=Path.GetFullPath(selectedPath);if(!File.Exists(selectedPath))throw new FileNotFoundException("La instalación seleccionada no existe.",selectedPath);
        var resolver=launchTargets??new LaunchTargetResolver(shortcuts);var resolved=await resolver.ResolveAsync(selectedPath,ct);
        if(!resolved.Success||string.IsNullOrWhiteSpace(resolved.ResolvedExecutablePath))throw new InvalidDataException("El launcher no resuelve a un EXE válido.");
        var executablePath=Path.GetFullPath(resolved.ResolvedExecutablePath);var shortcutPath=Path.GetExtension(selectedPath).Equals(".lnk",StringComparison.OrdinalIgnoreCase)?selectedPath:null;var arguments=resolved.Arguments;var workingDirectory=resolved.WorkingDirectory;var iconPath=resolved.IconLocation;
        if(!Path.GetExtension(executablePath).Equals(".exe",StringComparison.OrdinalIgnoreCase)||!File.Exists(executablePath))throw new InvalidDataException("Selecciona un EXE, LNK, BAT o CMD que resuelva a un EXE existente.");
        if(IsProductExecutable(executablePath)||(Environment.ProcessPath is { } own&&Path.GetFullPath(own).Equals(executablePath,StringComparison.OrdinalIgnoreCase)))throw new InvalidDataException("SynCore.exe no puede vincularse como juego.");
        var inspected=await executables.InspectAsync(executablePath,targetGameId,ct);if(!inspected.Success||inspected.IsBlocked)throw new InvalidDataException("El ejecutable no superó la inspección de seguridad.");
        workingDirectory=string.IsNullOrWhiteSpace(workingDirectory)?inspected.WorkingDirectory??Path.GetDirectoryName(executablePath)!:Path.GetFullPath(workingDirectory);
        iconPath=string.IsNullOrWhiteSpace(iconPath)?inspected.IconPath:iconPath;

        var allInstallations=(await installations.GetAllAsync(ct)).Where(value=>value.DeviceId==paths.CurrentDeviceId&&value.GameId!=targetGameId).ToArray();
        GameInstallation? source=null;var signals=new HashSet<GameBindingSignal>();
        foreach(var candidate in allInstallations)
        {
            var candidateExe=Resolved(candidate);if(candidateExe is null||!File.Exists(candidateExe))continue;
            if(Path.GetFullPath(candidateExe).Equals(executablePath,StringComparison.OrdinalIgnoreCase)){source=candidate;signals.Add(GameBindingSignal.SameResolvedExecutable);break;}
        }
        if(source is null)
        {
            var selectedHash=await HashAsync(executablePath,ct);
            foreach(var candidate in allInstallations)
            {
                var candidateExe=Resolved(candidate);if(candidateExe is null||!File.Exists(candidateExe))continue;
                if((await HashAsync(candidateExe,ct)).Equals(selectedHash,StringComparison.OrdinalIgnoreCase)){source=candidate;signals.Add(GameBindingSignal.SameExecutableHash);break;}
            }
        }
        if(source is not null)
        {
            var sourceGame=await games.GetAsync(source.GameId,ct);
            if(SameDirectory(Resolved(source),executablePath))signals.Add(GameBindingSignal.SameInstallDirectory);
            if(sourceGame is not null&&NormalizeName(sourceGame.Name)==NormalizeName(target.Name))signals.Add(GameBindingSignal.NormalizedName);
            if(sourceGame?.AlternativeNames.Any(value=>NormalizeName(value)==NormalizeName(target.Name))==true||target.AlternativeNames.Any(value=>sourceGame is not null&&NormalizeName(value)==NormalizeName(sourceGame.Name)))signals.Add(GameBindingSignal.HistoricalRelationship);
            arguments??=source.Arguments;workingDirectory=source.WorkingDirectory??workingDirectory;iconPath??=sourceGame?.IconPath;
        }
        if(await cloud.GetSaveSetAsync(targetGameId,paths.CurrentDeviceId,ct) is not null)signals.Add(GameBindingSignal.HasSaveSet);
        var summary=source is null?$"Vincular {Path.GetFileName(executablePath)} a {target.Name}. No se fusionará ningún registro por nombre.":$"Usar la instalación local del registro {source.GameId} para {target.Name}. El GameId con la partida se conserva.";
        return new(Guid.NewGuid(),targetGameId,source?.GameId,selectedPath,executablePath,shortcutPath,arguments,workingDirectory!,iconPath,signals.ToArray(),true,summary);
    }

    public async Task<GameBindingResult> ConfirmAsync(GameBindingPlan plan,bool removeDuplicate,CancellationToken ct=default)
    {
        var target=await games.GetAsync(plan.TargetGameId,ct)??throw new InvalidOperationException("El juego de destino ya no existe.");
        var source=plan.SourceGameId.HasValue?await games.GetAsync(plan.SourceGameId.Value,ct):null;
        var previousTargetInstallation=await installations.GetAsync(plan.TargetGameId,paths.CurrentDeviceId,ct);
        var sourceInstallation=plan.SourceGameId.HasValue?await installations.GetAsync(plan.SourceGameId.Value,paths.CurrentDeviceId,ct):null;
        if(!File.Exists(plan.ResolvedExecutable)||IsProductExecutable(plan.ResolvedExecutable))return new(false,"El ejecutable dejó de ser válido; no se cambió nada.",plan.TargetGameId);
        var targetBefore=JsonSerializer.Serialize(target);var installationBefore=previousTargetInstallation is null?null:JsonSerializer.Serialize(previousTargetInstallation);var sourceBefore=source is null?null:JsonSerializer.Serialize(source);
        var linked=sourceInstallation is null?new GameInstallation{Id=previousTargetInstallation?.Id??Guid.NewGuid(),GameId=target.Id,DeviceId=paths.CurrentDeviceId}:Clone(sourceInstallation);
        linked.Id=previousTargetInstallation?.Id??Guid.NewGuid();linked.GameId=target.Id;linked.DeviceId=paths.CurrentDeviceId;linked.IsInstalled=true;linked.LaunchPath=plan.SelectedPath;linked.ResolvedExecutablePath=plan.ResolvedExecutable;linked.ExecutablePath=plan.ResolvedExecutable;linked.ShortcutPath=plan.ShortcutPath;linked.Arguments=plan.Arguments;linked.WorkingDirectory=plan.WorkingDirectory;linked.MainProcessName=Path.GetFileNameWithoutExtension(plan.ResolvedExecutable);linked.KnownExecutables=sourceInstallation?.KnownExecutables.Count>0?[..sourceInstallation.KnownExecutables]:[plan.ResolvedExecutable];linked.ExecutableExists=true;linked.ShortcutExists=plan.ShortcutPath is not null&&File.Exists(plan.ShortcutPath);linked.DetectedSource="Vinculación canónica v0.3.13";linked.LastVerifiedUtc=DateTimeOffset.UtcNow;
        target.ExecutablePath=linked.ExecutablePath;target.ShortcutPath=linked.ShortcutPath;target.Arguments=linked.Arguments;target.WorkingDirectory=linked.WorkingDirectory;target.MainProcessName=linked.MainProcessName;target.IsInstalled=true;target.IsStorageOnly=false;target.IconPath??=plan.IconPath??source?.IconPath;
        if(source is not null){foreach(var category in source.Categories)if(!target.Categories.Contains(category,StringComparer.OrdinalIgnoreCase))target.Categories.Add(category);target.IsFavorite|=source.IsFavorite;if(!target.AlternativeNames.Contains(source.Name,StringComparer.OrdinalIgnoreCase))target.AlternativeNames.Add(source.Name);if(removeDuplicate){source.IsRemovedFromLibrary=true;source.IsArchived=false;source.ArchivedUtc=null;source.LibraryStateUpdatedUtc=DateTimeOffset.UtcNow;source.LibraryStateSyncPending=true;}}
        var operation=new BindingJournal(plan.OperationId,plan,targetBefore,installationBefore,sourceBefore,"Completed",DateTimeOffset.UtcNow,false);
        await database.InitializeAsync(ct);await using var connection=database.CreateConnection();await connection.OpenAsync(ct);await using var transaction=await connection.BeginTransactionAsync(ct);
        try
        {
            await UpsertGameAsync(connection,(SqliteTransaction)transaction,target,ct);await UpsertInstallationAsync(connection,(SqliteTransaction)transaction,linked,ct);if(source is not null)await UpsertGameAsync(connection,(SqliteTransaction)transaction,source,ct);
            var command=connection.CreateCommand();command.Transaction=(SqliteTransaction)transaction;command.CommandText="INSERT INTO GameBindingOperations(OperationId,TargetGameId,SourceGameId,State,CreatedUtc,UpdatedUtc,Json) VALUES($id,$target,$source,'Completed',$utc,$utc,$json)";command.Parameters.AddWithValue("$id",plan.OperationId.ToString());command.Parameters.AddWithValue("$target",plan.TargetGameId.ToString());command.Parameters.AddWithValue("$source",(object?)plan.SourceGameId?.ToString()??DBNull.Value);command.Parameters.AddWithValue("$utc",operation.CreatedUtc.ToString("O"));command.Parameters.AddWithValue("$json",JsonSerializer.Serialize(operation));await command.ExecuteNonQueryAsync(ct);await transaction.CommitAsync(ct);
        }
        catch{await transaction.RollbackAsync(CancellationToken.None);throw;}
        await audit.AppendAsync(new AuditEntry{EventType="CanonicalGameInstallationBound",GameId=target.Id,DeviceId=paths.CurrentDeviceId,Operation="BindInstallation",Result="Completed",Message=source is null?"Instalación local vinculada sin fusionar registros.":"Instalación transferida al GameId con SaveSet; el duplicado quedó fuera de la biblioteca y es reversible.",CorrelationId=plan.OperationId},ct);
        return new(true,"Instalación vinculada al juego que conserva la partida. No se tocaron saves ni Google Drive.",target.Id,removeDuplicate?source?.Id:null,plan.OperationId,true);
    }

    private static bool IsProductExecutable(string path)=>Path.GetFileName(path) is var name&&
        (name.Equals(ProductIdentity.ExecutableFileName,StringComparison.OrdinalIgnoreCase)||
         name.Equals(LegacyGameSyncHubCompatibility.LegacyExecutableFileName,StringComparison.OrdinalIgnoreCase));

    public async Task<GameBindingResult> UndoAsync(Guid operationId,CancellationToken ct=default)
    {
        await database.InitializeAsync(ct);await using var connection=database.CreateConnection();await connection.OpenAsync(ct);var read=connection.CreateCommand();read.CommandText="SELECT Json FROM GameBindingOperations WHERE OperationId=$id";read.Parameters.AddWithValue("$id",operationId.ToString());var json=(string?)await read.ExecuteScalarAsync(ct);var journal=json is null?null:JsonSerializer.Deserialize<BindingJournal>(json);if(journal is null||journal.Undone)return new(false,"La vinculación no existe o ya fue deshecha.",Guid.Empty);
        var target=JsonSerializer.Deserialize<Game>(journal.TargetGameBefore)!;var installation=journal.TargetInstallationBefore is null?null:JsonSerializer.Deserialize<GameInstallation>(journal.TargetInstallationBefore);var source=journal.SourceGameBefore is null?null:JsonSerializer.Deserialize<Game>(journal.SourceGameBefore);
        await using var transaction=await connection.BeginTransactionAsync(ct);try{await UpsertGameAsync(connection,(SqliteTransaction)transaction,target,ct);if(installation is null){var remove=connection.CreateCommand();remove.Transaction=(SqliteTransaction)transaction;remove.CommandText="DELETE FROM GameInstallations WHERE GameId=$game AND DeviceId=$device";remove.Parameters.AddWithValue("$game",target.Id.ToString());remove.Parameters.AddWithValue("$device",paths.CurrentDeviceId.ToString());await remove.ExecuteNonQueryAsync(ct);}else await UpsertInstallationAsync(connection,(SqliteTransaction)transaction,installation,ct);if(source is not null)await UpsertGameAsync(connection,(SqliteTransaction)transaction,source,ct);journal=journal with{State="Undone",Undone=true};var update=connection.CreateCommand();update.Transaction=(SqliteTransaction)transaction;update.CommandText="UPDATE GameBindingOperations SET State='Undone',UpdatedUtc=$utc,Json=$json WHERE OperationId=$id";update.Parameters.AddWithValue("$utc",DateTimeOffset.UtcNow.ToString("O"));update.Parameters.AddWithValue("$json",JsonSerializer.Serialize(journal));update.Parameters.AddWithValue("$id",operationId.ToString());await update.ExecuteNonQueryAsync(ct);await transaction.CommitAsync(ct);}catch{await transaction.RollbackAsync(CancellationToken.None);throw;}
        return new(true,"Vinculación deshecha; los registros previos fueron restaurados.",target.Id,source?.Id,operationId,false);
    }

    private static string? Resolved(GameInstallation value){var path=value.ResolvedExecutablePath??value.ExecutablePath;return !string.IsNullOrWhiteSpace(path)?Path.GetFullPath(path):null;}
    private static bool SameDirectory(string? left,string right)=>left is not null&&string.Equals(Path.GetDirectoryName(Path.GetFullPath(left)),Path.GetDirectoryName(Path.GetFullPath(right)),StringComparison.OrdinalIgnoreCase);
    private static string NormalizeName(string value)=>Regex.Replace(value.Normalize().ToUpperInvariant(),"[^A-Z0-9]","");
    private static async Task<string> HashAsync(string path,CancellationToken ct){await using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous|FileOptions.SequentialScan);return Convert.ToHexString(await SHA256.HashDataAsync(stream,ct));}
    private static T Clone<T>(T value)=>JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))!;
    private static async Task UpsertGameAsync(SqliteConnection connection,SqliteTransaction transaction,Game value,CancellationToken ct){value.ModifiedUtc=DateTimeOffset.UtcNow;var command=connection.CreateCommand();command.Transaction=transaction;command.CommandText="INSERT INTO Games(Id,Name,Json,ModifiedUtc) VALUES($id,$name,$json,$modified) ON CONFLICT(Id) DO UPDATE SET Name=$name,Json=$json,ModifiedUtc=$modified";command.Parameters.AddWithValue("$id",value.Id.ToString());command.Parameters.AddWithValue("$name",value.Name);command.Parameters.AddWithValue("$json",JsonSerializer.Serialize(value));command.Parameters.AddWithValue("$modified",value.ModifiedUtc.ToString("O"));await command.ExecuteNonQueryAsync(ct);}
    private static async Task UpsertInstallationAsync(SqliteConnection connection,SqliteTransaction transaction,GameInstallation value,CancellationToken ct){var command=connection.CreateCommand();command.Transaction=transaction;command.CommandText="INSERT INTO GameInstallations(Id,GameId,DeviceId,IsInstalled,Json,ModifiedUtc) VALUES($id,$game,$device,$installed,$json,$modified) ON CONFLICT(GameId,DeviceId) DO UPDATE SET IsInstalled=$installed,Json=$json,ModifiedUtc=$modified";command.Parameters.AddWithValue("$id",value.Id.ToString());command.Parameters.AddWithValue("$game",value.GameId.ToString());command.Parameters.AddWithValue("$device",value.DeviceId.ToString());command.Parameters.AddWithValue("$installed",value.IsInstalled?1:0);command.Parameters.AddWithValue("$json",JsonSerializer.Serialize(value));command.Parameters.AddWithValue("$modified",DateTimeOffset.UtcNow.ToString("O"));await command.ExecuteNonQueryAsync(ct);}
    private sealed record BindingJournal(Guid OperationId,GameBindingPlan Plan,string TargetGameBefore,string? TargetInstallationBefore,string? SourceGameBefore,string State,DateTimeOffset CreatedUtc,bool Undone);
}
