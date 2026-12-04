using System.Text.Json;
using SynCore.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace SynCore.Infrastructure;

public sealed class LibraryService(
    IGameRepository games,
    IGameInstallationRepository installations,
    ICategoryRepository categories,
    ISaveProfileRepository profiles,
    IPathSafetyService pathSafety,
    IAuditTrailService audit,
    SqliteDatabase database,
    AppPaths paths,
    ILogger<LibraryService>? logger=null) : ILibraryService
{
    private readonly SemaphoreSlim saveAssociationGate=new(1,1);
    public Guid CurrentDeviceId => paths.CurrentDeviceId;

    public async Task<Game> SaveAsync(Game game, GameInstallation? installation, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(game.Name);
        var resolvedTarget=installation?.ResolvedExecutablePath;
        var previous = await games.GetAsync(game.Id, ct);
        if(previous?.RemoteContentDeletedUtc is not null&&!game.IsRemovedFromLibrary){game.Id=Guid.NewGuid();previous=null;}
        if(previous is null)
        {
            previous=await FindRestorableAsync(game,ct);
            if(previous is not null){game.Id=previous.Id;RestoreHistory(game,previous);PreserveSharedPaths(game,previous);game.IsRemovedFromLibrary=false;game.IsArchived=false;game.ArchivedUtc=null;game.LibraryStateUpdatedUtc=DateTimeOffset.UtcNow;game.LibraryStateSyncPending=true;}
            else if(!string.IsNullOrWhiteSpace(game.MetadataProviderId)&&!string.IsNullOrWhiteSpace(game.MetadataExternalId))
            {
                var recovered=await FindByExternalIdentityAsync(game.MetadataProviderId,game.MetadataExternalId,ct);
                var localInstall=recovered is null?null:await installations.GetAsync(recovered.Id,CurrentDeviceId,ct);
                if(recovered is not null&&!recovered.IsRemovedFromLibrary&&localInstall?.IsInstalled!=true){game.Id=recovered.Id;previous=recovered;RestoreHistory(game,recovered);}
            }
        }
        else if(previous.IsRemovedFromLibrary&&!game.IsRemovedFromLibrary){RestoreHistory(game,previous);PreserveSharedPaths(game,previous);game.IsArchived=false;game.ArchivedUtc=null;game.LibraryStateUpdatedUtc=DateTimeOffset.UtcNow;game.LibraryStateSyncPending=true;}
        var previousCategories = previous?.Categories.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        if (string.IsNullOrWhiteSpace(game.SortName)) game.SortName = game.Name;
        if(installation is not null)
        {
            if(!ValidExecutable(installation.ResolvedExecutablePath))installation.ResolvedExecutablePath=null;
            if(!ValidExecutable(installation.ExecutablePath))installation.ExecutablePath=null;
            if(previous is null&&!string.IsNullOrWhiteSpace(game.ExecutablePath)&&(!Path.GetExtension(game.ExecutablePath).Equals(".exe",StringComparison.OrdinalIgnoreCase)||!File.Exists(game.ExecutablePath)))game.ExecutablePath=null;
        }
        game.ModifiedUtc = DateTimeOffset.UtcNow;
        await games.UpsertAsync(game, ct);
        foreach (var category in game.Categories.Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase)) await categories.CreateAsync(category, ct);
        if (installation is not null)
        {
            installation.GameId = game.Id; installation.DeviceId = CurrentDeviceId; installation.LastVerifiedUtc = DateTimeOffset.UtcNow;
            if(!ValidExecutable(installation.ResolvedExecutablePath))installation.ResolvedExecutablePath=null;
            if(!ValidExecutable(installation.ExecutablePath))installation.ExecutablePath=null;
            installation.LaunchPath ??= installation.ShortcutPath ?? installation.ExecutablePath;
            installation.DeletedProgramPath=await DeletedProgramAsync(installation,resolvedTarget,ct);
            installation.ResolvedExecutablePath ??= ValidExecutable(installation.ExecutablePath)?installation.ExecutablePath:ValidExecutable(installation.LaunchPath)?installation.LaunchPath:null;
            installation.ExecutablePath ??= installation.ResolvedExecutablePath;
            installation.ExecutableExists = !string.IsNullOrWhiteSpace(installation.ResolvedExecutablePath) && File.Exists(installation.ResolvedExecutablePath);
            installation.ShortcutExists = !string.IsNullOrWhiteSpace(installation.ShortcutPath) && File.Exists(installation.ShortcutPath);
            await installations.UpsertAsync(installation, ct);
        }
        await audit.AppendAsync(new AuditEntry { EventType = previous is null ? "GameAdded" : "GameEdited", GameId = game.Id, DeviceId = CurrentDeviceId, Operation = "SaveLibraryRecord", Result = "Completed", Message = "Registro de biblioteca guardado; no se ejecutaron ni modificaron archivos externos." }, ct);
        if (installation is not null) await AuditAsync("InstallationLocated", game.Id, "SaveDeviceInstallation", installation.IsInstalled ? "Installed" : "NotInstalled", ct);
        if (!previousCategories.SetEquals(game.Categories)) await audit.AppendAsync(new AuditEntry { EventType = "CategoryChanged", GameId = game.Id, Operation = "AssignCategories", Result = "Completed", Message = "Categorías actualizadas en el registro local." }, ct);
        return game;
    }
    // A deleted program is never stored as resolved; it is noted apart so a leftover shortcut does not look installed.
    private async Task<string?> DeletedProgramAsync(GameInstallation installation,string? requested,CancellationToken ct)
    {
        if(!GameInstallationRepository.IsIndirectLauncher(installation.LaunchPath)||installation.ResolvedExecutablePath is not null)return null;
        var stored=await installations.GetAsync(installation.GameId,installation.DeviceId,ct);
        if(stored is null||!string.Equals(stored.LaunchPath,installation.LaunchPath,StringComparison.OrdinalIgnoreCase))return null;
        var known=stored.ResolvedExecutablePath??stored.DeletedProgramPath;
        // Only a program that was really stored before counts, not a guess that never existed.
        if(known is null||requested is not null&&!string.Equals(requested,known,StringComparison.OrdinalIgnoreCase))return null;
        return File.Exists(known)?null:known;
    }
    private static bool ValidExecutable(string? path)=>!string.IsNullOrWhiteSpace(path)&&Path.IsPathFullyQualified(path)&&Path.GetExtension(path).Equals(".exe",StringComparison.OrdinalIgnoreCase)&&File.Exists(path);

    public async Task SetFavoriteAsync(Guid gameId, bool value, CancellationToken ct = default)
    {
        var game = await RequireGameAsync(gameId, ct); game.IsFavorite = value; await games.UpsertAsync(game, ct);
        await AuditAsync("FavoriteChanged", gameId, "SetFavorite", value ? "Favorite" : "NotFavorite", ct);
    }

    public async Task RemoveFromLibraryAsync(Guid gameId, CancellationToken ct = default)
    {
        var game=await RequireGameAsync(gameId,ct);game.IsRemovedFromLibrary=true;game.IsArchived=false;game.ArchivedUtc=null;game.LibraryStateUpdatedUtc=DateTimeOffset.UtcNow;game.LibraryStateSyncPending=true;await games.UpsertAsync(game,ct);
        await AuditAsync("GameRemovedFromLibrary",gameId,"RemoveFromLibrary","Removed",ct);
    }

    public async Task MarkRemoteContentDeletedAsync(Guid gameId,CancellationToken ct=default){var game=await RequireGameAsync(gameId,ct);game.IsRemovedFromLibrary=true;game.RemoteContentDeletedUtc=DateTimeOffset.UtcNow;game.RemoteDeletePending=false;game.RemoteDeleteError=null;game.LibraryStateUpdatedUtc=game.RemoteContentDeletedUtc;game.LibraryStateSyncPending=false;await games.UpsertAsync(game,ct);await AuditAsync("RemoteGameContentDeleted",gameId,"DeleteRemoteGameContent","Deleted",ct);}
    public async Task<Game?> FindRestorableAsync(Game identity,CancellationToken ct=default)
    {
        var removed=(await games.GetAllAsync(ct)).Where(value=>value.IsRemovedFromLibrary&&value.RemoteContentDeletedUtc is null);if(!string.IsNullOrWhiteSpace(identity.MetadataProviderId)&&!string.IsNullOrWhiteSpace(identity.MetadataExternalId))return removed.FirstOrDefault(value=>SameExternalIdentity(value,identity.MetadataProviderId,identity.MetadataExternalId));return removed.FirstOrDefault(value=>value.Name.Equals(identity.Name,StringComparison.OrdinalIgnoreCase));
    }
    public async Task<Game?> FindByExternalIdentityAsync(string providerId,string externalId,CancellationToken ct=default)=>(await games.GetAllAsync(ct)).Where(value=>value.RemoteContentDeletedUtc is null).FirstOrDefault(value=>SameExternalIdentity(value,providerId,externalId));

    public async Task RenameCategoryAsync(Guid categoryId, string name, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name); var allCategories = await categories.GetAllAsync(ct); var category = allCategories.FirstOrDefault(value => value.Id == categoryId) ?? throw new KeyNotFoundException("Categoría no encontrada."); var oldName = category.Name; var newName = name.Trim();
        await using var connection = database.CreateConnection(); await connection.OpenAsync(ct); await using var transaction = await connection.BeginTransactionAsync(ct);
        try
        {
            category.Name = newName; var categoryCommand = connection.CreateCommand(); categoryCommand.Transaction = (SqliteTransaction)transaction; categoryCommand.CommandText = "UPDATE Categories SET Name=$name,Json=$json WHERE Id=$id"; categoryCommand.Parameters.AddWithValue("$id", categoryId.ToString()); categoryCommand.Parameters.AddWithValue("$name", newName); categoryCommand.Parameters.AddWithValue("$json", JsonSerializer.Serialize(category)); await categoryCommand.ExecuteNonQueryAsync(ct);
            foreach (var game in (await games.GetAllAsync(ct)).Where(value => value.Categories.Contains(oldName, StringComparer.OrdinalIgnoreCase)))
            {
                game.Categories = game.Categories.Select(value => value.Equals(oldName, StringComparison.OrdinalIgnoreCase) ? newName : value).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); game.ModifiedUtc = DateTimeOffset.UtcNow;
                var command = connection.CreateCommand(); command.Transaction = (SqliteTransaction)transaction; command.CommandText = "UPDATE Games SET Name=$name,Json=$json,ModifiedUtc=$modified WHERE Id=$id"; command.Parameters.AddWithValue("$id", game.Id.ToString()); command.Parameters.AddWithValue("$name", game.Name); command.Parameters.AddWithValue("$json", JsonSerializer.Serialize(game)); command.Parameters.AddWithValue("$modified", game.ModifiedUtc.ToString("O")); await command.ExecuteNonQueryAsync(ct);
            }
            await transaction.CommitAsync(ct);
        }
        catch { await transaction.RollbackAsync(CancellationToken.None); throw; }
        await audit.AppendAsync(new AuditEntry { EventType = "CategoryChanged", Operation = "RenameCategory", PreviousState = oldName, ResultingState = newName, Result = "Completed", Message = "Categoría renombrada en la biblioteca local." }, ct);
    }

    public PathSafetyResult EvaluateSavePath(string path)
    {
        try{return pathSafety.Evaluate(path);}catch(Exception ex)when(ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException or System.Security.SecurityException){logger?.LogWarning(ex,"La ruta candidata no pudo validarse de forma controlada.");return new(PathSafetyLevel.Blocked,null,[$"No se pudo validar la ruta: {ex.Message}"]);}
    }
    public string GetPortableSavePath(string path){var safety=EvaluateSavePath(path);return safety.NormalizedPath is null?"No disponible":pathSafety.ToPortableTemplate(safety.NormalizedPath);}

    public async Task<SaveProfileAssociationResult> AssociateSavePathAsync(Guid gameId,string path,bool confirmSuspicious,CancellationToken ct=default)
    {
        var safety=EvaluateSavePath(path);
        if(safety.Level==PathSafetyLevel.Blocked)return new(SaveProfileAssociationStatus.Blocked,safety,null,"Ruta bloqueada: "+string.Join(" ",safety.Reasons));
        if(safety.Level==PathSafetyLevel.Suspicious&&!confirmSuspicious)return new(SaveProfileAssociationStatus.ConfirmationRequired,safety,null,"La ruta sospechosa requiere confirmación explícita.");
        if(string.IsNullOrWhiteSpace(safety.NormalizedPath))return new(SaveProfileAssociationStatus.Invalid,safety,null,"No se pudo normalizar la ruta.");
        if(!await saveAssociationGate.WaitAsync(0,ct))return new(SaveProfileAssociationStatus.Busy,safety,null,"Ya hay una asociación de partidas en curso.");
        try
        {
            _=await RequireGameAsync(gameId,ct);var normalized=safety.NormalizedPath;
            var existing=await profiles.FindEquivalentAsync(gameId,CurrentDeviceId,normalized,ct);
            if(existing is not null){await AuditDuplicateAsync(gameId,existing.OriginalPathTemplate,ct);return new(SaveProfileAssociationStatus.Duplicate,safety,existing,"Esta carpeta ya está asociada a este juego en este equipo.");}
            SaveProfile? overlap=null;foreach(var candidate in (await profiles.GetAllAsync(ct)).Where(value=>value.GameId!=gameId&&value.DeviceId==CurrentDeviceId&&!string.IsNullOrWhiteSpace(value.NormalizedPath)&&PathsOverlap(normalized,value.NormalizedPath)))if(!await SameHistoricalGameAsync(gameId,candidate.GameId,ct)){overlap=candidate;break;}
            if(overlap is not null&&!confirmSuspicious)return new(SaveProfileAssociationStatus.ConfirmationRequired,safety,overlap,"La ruta de partidas se solapa con otra carpeta protegida. Usa una carpeta específica del juego o confirma manualmente si es intencionado.");
            string portable;
            try{portable=pathSafety.ToPortableTemplate(normalized);}catch(Exception ex)when(ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException){logger?.LogWarning(ex,"No se pudo convertir la ruta validada a plantilla portable.");return new(SaveProfileAssociationStatus.Invalid,safety,null,"La ruta no pudo convertirse en una plantilla portable segura.");}
            var profile=new SaveProfile{GameId=gameId,OriginalPathTemplate=portable,ExpandedOriginalPath=normalized,NormalizedPath=normalized,DetectionSource="Manual Phase 2.5",Confidence=safety.Level==PathSafetyLevel.Allowed?1:0.5,UserConfirmed=true,DeviceId=CurrentDeviceId,SafetyLevel=safety.Level,SafetyReason=safety.Reasons.Count==0?"Ruta específica sin indicadores críticos.":string.Join(" ",safety.Reasons),JunctionStatus="Disabled",SnapshotStatus="Disabled"};
            if(!await profiles.TryAddAsync(profile,ct)){existing=await profiles.FindEquivalentAsync(gameId,CurrentDeviceId,normalized,ct);await AuditDuplicateAsync(gameId,portable,ct);return new(SaveProfileAssociationStatus.Duplicate,safety,existing,"Esta carpeta ya está asociada a este juego en este equipo.");}
            await audit.AppendAsync(new AuditEntry{EventType="SaveProfileAssociated",GameId=gameId,DeviceId=CurrentDeviceId,Operation="AssociateOnly",PortablePath=profile.OriginalPathTemplate,Result=safety.Level.ToString(),Message="Ruta asociada sin copiar saves, crear junctions ni snapshots."},ct);
            return new(SaveProfileAssociationStatus.Associated,safety,profile,"Perfil asociado. Solo se guardó la referencia a la ruta.");
        }
        finally{saveAssociationGate.Release();}
    }

    private async Task AuditDuplicateAsync(Guid gameId,string portablePath,CancellationToken ct)=>await audit.AppendAsync(new AuditEntry{EventType="SaveProfileAssociationSkippedDuplicate",GameId=gameId,DeviceId=CurrentDeviceId,Operation="AssociateOnly",PortablePath=portablePath,Result="Skipped",Message="La asociación se omitió porque ya existía el mismo juego, dispositivo y ruta normalizada."},ct);
    private async Task<bool> SameHistoricalGameAsync(Guid gameId,Guid? historicalGameId,CancellationToken ct)
    {
        if(!historicalGameId.HasValue)return false;if(historicalGameId.Value==gameId)return true;var current=await games.GetAsync(gameId,ct);var historical=await games.GetAsync(historicalGameId.Value,ct);return !string.IsNullOrWhiteSpace(current?.MetadataProviderId)&&!string.IsNullOrWhiteSpace(current?.MetadataExternalId)&&current.MetadataProviderId.Equals(historical?.MetadataProviderId,StringComparison.OrdinalIgnoreCase)&&current.MetadataExternalId.Equals(historical?.MetadataExternalId,StringComparison.OrdinalIgnoreCase);
    }
    private static bool PathsOverlap(string left,string right)
    {
        var a=TrimPath(left);var b=TrimPath(right);return a.Equals(b,StringComparison.OrdinalIgnoreCase)||a.StartsWith(b+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||b.StartsWith(a+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    }
    private static string TrimPath(string value)=>Path.GetFullPath(value).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);

    public async Task<LibraryImportSummary> ImportCandidatesAsync(IEnumerable<GameCandidate> candidates, CancellationToken ct = default)
    {
        var created = 0; var installationCount = 0; var duplicates = 0; var ignored = 0; var warningCount = 0; var errors = new List<string>(); var processed = new List<Guid>();
        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (!candidate.IsSelected || candidate.IsIgnored || candidate.Confidence == CandidateConfidence.Ignored || candidate.DuplicateResolution == DuplicateResolution.Ignore) { ignored++; processed.Add(candidate.Id); await audit.AppendAsync(new AuditEntry { EventType = "CandidateIgnored", Operation = "ImportReviewedCandidate", Result = "Ignored", Message = $"Candidato ignorado desde {candidate.DetectionSource}." }, ct); continue; }
            if ((candidate.DuplicateGameId.HasValue || candidate.IsAlreadyRegistered) && candidate.DuplicateResolution == DuplicateResolution.Review) { duplicates++; continue; }
            if (candidate.DuplicateGameId.HasValue && candidate.DuplicateResolution == DuplicateResolution.UseExisting)
            {
                var existing=await games.GetAsync(candidate.DuplicateGameId.Value,ct);if(existing?.IsRemovedFromLibrary==true&&existing.RemoteContentDeletedUtc is null){existing.IsRemovedFromLibrary=false;existing.IsArchived=false;existing.ArchivedUtc=null;existing.LibraryStateUpdatedUtc=DateTimeOffset.UtcNow;existing.LibraryStateSyncPending=true;await games.UpsertAsync(existing,ct);}
                var installation = CandidateToInstallation(candidate, candidate.DuplicateGameId.Value, CurrentDeviceId);
                await installations.UpsertAsync(installation, ct); installationCount++; processed.Add(candidate.Id);
                await audit.AppendAsync(new AuditEntry { EventType = "InstallationLocated", GameId = candidate.DuplicateGameId, DeviceId = CurrentDeviceId, Operation = "UseExistingRecord", Result = "Completed", Message = "El candidato revisado se asoció a un registro existente sin ejecutar el destino." }, ct);
                continue;
            }
            warningCount += candidate.Warnings.Count;
            await using var connection = database.CreateConnection(); await connection.OpenAsync(ct); await using var transaction = await connection.BeginTransactionAsync(ct);
            try
            {
                var game = CandidateToGame(candidate); var installation = CandidateToInstallation(candidate, game.Id, CurrentDeviceId);
                var gameCommand = connection.CreateCommand(); gameCommand.Transaction = (SqliteTransaction)transaction; gameCommand.CommandText = "INSERT INTO Games(Id,Name,Json,ModifiedUtc) VALUES($id,$name,$json,$modified)"; gameCommand.Parameters.AddWithValue("$id", game.Id.ToString()); gameCommand.Parameters.AddWithValue("$name", game.Name); gameCommand.Parameters.AddWithValue("$json", JsonSerializer.Serialize(game)); gameCommand.Parameters.AddWithValue("$modified", game.ModifiedUtc.ToString("O")); await gameCommand.ExecuteNonQueryAsync(ct);
                var installCommand = connection.CreateCommand(); installCommand.Transaction = (SqliteTransaction)transaction; installCommand.CommandText = "INSERT INTO GameInstallations(Id,GameId,DeviceId,IsInstalled,Json,ModifiedUtc) VALUES($id,$game,$device,1,$json,$modified)"; installCommand.Parameters.AddWithValue("$id", installation.Id.ToString()); installCommand.Parameters.AddWithValue("$game", game.Id.ToString()); installCommand.Parameters.AddWithValue("$device", CurrentDeviceId.ToString()); installCommand.Parameters.AddWithValue("$json", JsonSerializer.Serialize(installation)); installCommand.Parameters.AddWithValue("$modified", DateTimeOffset.UtcNow.ToString("O")); await installCommand.ExecuteNonQueryAsync(ct);
                await transaction.CommitAsync(ct); created++; installationCount++; processed.Add(candidate.Id);
                await audit.AppendAsync(new AuditEntry { EventType = "GameAdded", GameId = game.Id, DeviceId = CurrentDeviceId, Operation = "ImportReviewedCandidate", Result = "Completed", Message = $"Candidato revisado importado desde {candidate.DetectionSource}; no se ejecutó el destino." }, ct);
            }
            catch (Exception ex) { try { await transaction.RollbackAsync(CancellationToken.None); } catch { } errors.Add($"{candidate.SuggestedName}: {ex.Message}"); }
        }
        await audit.AppendAsync(new AuditEntry { EventType = "CandidateImport", Operation = "ImportSelected", Result = errors.Count == 0 ? "Completed" : "Partial", Message = $"Juegos={created}; instalaciones={installationCount}; duplicados={duplicates}; ignorados={ignored}; errores={errors.Count}." }, ct);
        return new(created, installationCount, duplicates, ignored, warningCount, errors, processed);
    }

    public async Task<Guid?> ImportLegacyAsync(LegacyImportItem item,CancellationToken ct=default)
    {
        if(item.Safety.Level==PathSafetyLevel.Blocked)return null;var existing=item.DuplicateGameId.HasValue?await games.GetAsync(item.DuplicateGameId.Value,ct):(await games.GetAllAsync(ct)).FirstOrDefault(value=>value.Name.Equals(item.Name,StringComparison.OrdinalIgnoreCase));var game=existing??new Game{Name=item.Name,SortName=item.Name,IconPath=item.IconPath};
        var installation=new GameInstallation{GameId=game.Id,DeviceId=CurrentDeviceId,IsInstalled=(!string.IsNullOrWhiteSpace(item.ExecutablePath)&&File.Exists(item.ExecutablePath))||(!string.IsNullOrWhiteSpace(item.ShortcutPath)&&File.Exists(item.ShortcutPath)),ExecutablePath=item.ExecutablePath,ShortcutPath=item.ShortcutPath,WorkingDirectory=!string.IsNullOrWhiteSpace(item.ExecutablePath)?Path.GetDirectoryName(item.ExecutablePath):null,MainProcessName=!string.IsNullOrWhiteSpace(item.ExecutablePath)?Path.GetFileNameWithoutExtension(item.ExecutablePath):null,DetectedSource="SaveSyncGUI 2.6.52",LastVerifiedUtc=DateTimeOffset.UtcNow,ExecutableExists=!string.IsNullOrWhiteSpace(item.ExecutablePath)&&File.Exists(item.ExecutablePath),ShortcutExists=!string.IsNullOrWhiteSpace(item.ShortcutPath)&&File.Exists(item.ShortcutPath)};
        var normalizedProfilePath=pathSafety.Evaluate(item.PortablePath).NormalizedPath;var profile=new SaveProfile{GameId=game.Id,OriginalPathTemplate=item.PortablePath,NormalizedPath=normalizedProfilePath,ExpandedOriginalPath=normalizedProfilePath,DetectionSource="SaveSyncGUI 2.6.52",Confidence=item.Safety.Level==PathSafetyLevel.Allowed?0.8:0.4,UserConfirmed=true,DeviceId=CurrentDeviceId,SafetyLevel=item.Safety.Level,SafetyReason=item.Safety.Reasons.Count==0?"Ruta específica sin indicadores críticos.":string.Join(" ",item.Safety.Reasons)};
        await using var connection=database.CreateConnection();await connection.OpenAsync(ct);await using var transaction=await connection.BeginTransactionAsync(ct);try{var gameCommand=connection.CreateCommand();gameCommand.Transaction=(SqliteTransaction)transaction;gameCommand.CommandText="INSERT INTO Games(Id,Name,Json,ModifiedUtc) VALUES($id,$name,$json,$modified) ON CONFLICT(Id) DO UPDATE SET Name=$name,Json=$json,ModifiedUtc=$modified";gameCommand.Parameters.AddWithValue("$id",game.Id.ToString());gameCommand.Parameters.AddWithValue("$name",game.Name);gameCommand.Parameters.AddWithValue("$json",JsonSerializer.Serialize(game));gameCommand.Parameters.AddWithValue("$modified",DateTimeOffset.UtcNow.ToString("O"));await gameCommand.ExecuteNonQueryAsync(ct);var installCommand=connection.CreateCommand();installCommand.Transaction=(SqliteTransaction)transaction;installCommand.CommandText="INSERT INTO GameInstallations(Id,GameId,DeviceId,IsInstalled,Json,ModifiedUtc) VALUES($id,$game,$device,$installed,$json,$modified) ON CONFLICT(GameId,DeviceId) DO UPDATE SET IsInstalled=$installed,Json=$json,ModifiedUtc=$modified";installCommand.Parameters.AddWithValue("$id",installation.Id.ToString());installCommand.Parameters.AddWithValue("$game",game.Id.ToString());installCommand.Parameters.AddWithValue("$device",CurrentDeviceId.ToString());installCommand.Parameters.AddWithValue("$installed",installation.IsInstalled?1:0);installCommand.Parameters.AddWithValue("$json",JsonSerializer.Serialize(installation));installCommand.Parameters.AddWithValue("$modified",DateTimeOffset.UtcNow.ToString("O"));await installCommand.ExecuteNonQueryAsync(ct);var profileCommand=connection.CreateCommand();profileCommand.Transaction=(SqliteTransaction)transaction;profileCommand.CommandText="INSERT INTO SaveProfiles(Id,GameId,DeviceId,NormalizedPath,CreatedUtc,ModifiedUtc,Json) VALUES($id,$game,$device,$path,$created,$modified,$json)";profileCommand.Parameters.AddWithValue("$id",profile.Id.ToString());profileCommand.Parameters.AddWithValue("$game",game.Id.ToString());profileCommand.Parameters.AddWithValue("$device",CurrentDeviceId.ToString());profileCommand.Parameters.AddWithValue("$path",(object?)profile.NormalizedPath??DBNull.Value);profileCommand.Parameters.AddWithValue("$created",profile.CreatedUtc.ToString("O"));profileCommand.Parameters.AddWithValue("$modified",profile.ModifiedUtc.ToString("O"));profileCommand.Parameters.AddWithValue("$json",JsonSerializer.Serialize(profile));await profileCommand.ExecuteNonQueryAsync(ct);await transaction.CommitAsync(ct);}catch{await transaction.RollbackAsync(CancellationToken.None);throw;}
        await audit.AppendAsync(new AuditEntry{EventType="LegacyImport",GameId=game.Id,DeviceId=CurrentDeviceId,Operation="ImportReviewedLegacy",Result="Completed",Message="Juego, instalación y perfil importados; Legacy permaneció en solo lectura y no se crearon junctions."},ct);return game.Id;
    }

    private async Task<Game> RequireGameAsync(Guid id, CancellationToken ct) => await games.GetAsync(id, ct) ?? throw new KeyNotFoundException("Juego no encontrado.");
    private Task AuditAsync(string eventType, Guid gameId, string operation, string state, CancellationToken ct) => audit.AppendAsync(new AuditEntry { EventType = eventType, GameId = gameId, DeviceId = CurrentDeviceId, Operation = operation, Result = "Completed", ResultingState = state, Message = "Operación limitada al registro local; no se modificaron archivos externos." }, ct);
    private static void RestoreHistory(Game target,Game previous){target.CreatedUtc=previous.CreatedUtc;target.TrackedPlayTime=previous.TrackedPlayTime;target.ImportedPlayTime=previous.ImportedPlayTime;target.TotalSessionCount=previous.TotalSessionCount;target.LastPlayedUtc=previous.LastPlayedUtc;target.IsFavorite|=previous.IsFavorite;target.Categories=target.Categories.Count>0?target.Categories:[..previous.Categories];target.Genres=target.Genres.Count>0?target.Genres:[..previous.Genres];target.Platforms=target.Platforms.Count>0?target.Platforms:[..previous.Platforms];target.AlternativeNames=target.AlternativeNames.Count>0?target.AlternativeNames:[..previous.AlternativeNames];target.KnownExecutables=target.KnownExecutables.Count>0?target.KnownExecutables:[..previous.KnownExecutables];target.Description??=previous.Description;target.ShortDescription??=previous.ShortDescription;target.Developer??=previous.Developer;target.Publisher??=previous.Publisher;target.ReleaseDate??=previous.ReleaseDate;target.MetadataProviderId??=previous.MetadataProviderId;target.MetadataExternalId??=previous.MetadataExternalId;target.MetadataUpdatedUtc??=previous.MetadataUpdatedUtc;target.CoverPath??=previous.CoverPath;target.BackgroundPath??=previous.BackgroundPath;target.FullscreenBackgroundPath??=previous.FullscreenBackgroundPath;target.LogoPath??=previous.LogoPath;target.IconPath??=previous.IconPath;target.UserEditedMetadataFields.UnionWith(previous.UserEditedMetadataFields);}
    private static void PreserveSharedPaths(Game target,Game previous){target.ExecutablePath=previous.ExecutablePath;target.ShortcutPath=previous.ShortcutPath;target.LaunchUri=previous.LaunchUri;target.WorkingDirectory=previous.WorkingDirectory;}
    private static bool SameExternalIdentity(Game value,string providerId,string externalId)=>value.MetadataProviderId?.Equals(providerId,StringComparison.OrdinalIgnoreCase)==true&&value.MetadataExternalId?.Equals(externalId,StringComparison.OrdinalIgnoreCase)==true;
    private static Game CandidateToGame(GameCandidate value) => new() { Name = value.SuggestedName, SortName = value.SuggestedName, ExecutablePath = value.Kind == LaunchTargetKind.Executable ? value.ResolvedTarget : null, ShortcutPath = value.Kind == LaunchTargetKind.Shortcut ? value.SourcePath : null, LaunchUri = value.Kind == LaunchTargetKind.Uri ? value.ResolvedTarget ?? value.SourcePath : null, Arguments = value.Arguments, WorkingDirectory = value.WorkingDirectory, MainProcessName = value.MainProcessName, IconPath = value.IconPath, IsInstalled = true };
    private static GameInstallation CandidateToInstallation(GameCandidate value, Guid gameId, Guid deviceId){var proposed=value.ResolvedExecutablePath??(value.ResolvedTarget?.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)==true?value.ResolvedTarget:null);var resolved=!string.IsNullOrWhiteSpace(proposed)&&Path.GetExtension(proposed).Equals(".exe",StringComparison.OrdinalIgnoreCase)&&File.Exists(proposed)?Path.GetFullPath(proposed):null;return new(){GameId=gameId,DeviceId=deviceId,IsInstalled=true,LaunchPath=value.LaunchPath??(value.Kind==LaunchTargetKind.Uri?null:value.SourcePath),ResolvedExecutablePath=resolved,ExecutablePath=resolved,ShortcutPath=value.Kind==LaunchTargetKind.Shortcut?value.SourcePath:null,LaunchUri=value.Kind==LaunchTargetKind.Uri?value.ResolvedTarget??value.SourcePath:null,Arguments=value.Arguments,WorkingDirectory=value.WorkingDirectory,MainProcessName=resolved is null?null:value.MainProcessName,DetectedSource=value.DetectionSource,LastVerifiedUtc=DateTimeOffset.UtcNow,ExecutableExists=resolved is not null,ShortcutExists=value.Kind==LaunchTargetKind.Shortcut&&File.Exists(value.SourcePath)};}
}

public sealed class LibraryAssetService(AppPaths paths) : ILibraryAssetService
{
    private static readonly HashSet<string> Kinds = new(["icon", "cover", "background", "logo"], StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Extensions = new([".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".ico"], StringComparer.OrdinalIgnoreCase);
    public async Task<string> CopyAsync(Guid gameId, string sourcePath, string kind, CancellationToken ct = default)
    {
        if (!Kinds.Contains(kind)) throw new ArgumentException("Tipo de asset no permitido.", nameof(kind)); var source = Path.GetFullPath(sourcePath); if (!File.Exists(source)) throw new FileNotFoundException("Asset no encontrado.", source); var extension = Path.GetExtension(source); if (!Extensions.Contains(extension)) throw new InvalidOperationException("Formato de imagen no permitido.");
        var directory = Path.Combine(paths.LibraryAssetsDirectory, gameId.ToString("N")); Directory.CreateDirectory(directory); var destination = Path.Combine(directory, kind.ToLowerInvariant() + extension.ToLowerInvariant());
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read); await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None); await input.CopyToAsync(output, ct); return destination;
    }
}
