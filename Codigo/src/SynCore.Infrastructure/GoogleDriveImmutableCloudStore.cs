using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SynCore.Core;
using Microsoft.Extensions.Logging;

namespace SynCore.Infrastructure;

public sealed partial class GoogleDriveImmutableCloudStore(
    IGoogleDriveApi api,
    IGoogleCredentialStore credentials,
    SavePackageCodec codec,
    AppPaths paths,
    ILogger<GoogleDriveImmutableCloudStore>? logger=null,
    Func<DateTimeOffset>? retentionClock=null,
    IGameRepository? gameRepository=null,
    GoogleAccessTokenProvider? accessTokens=null) : IImmutableCloudStore,ICloudPackageRepairStore,ICloudPackageRevisionStore,IHistoricalCommitRepairStore,IRetentionGcStore,ICloudRepairAuthorizationEpoch,IConditionalSessionLeaseStore
{
    public async Task<string> GetRepairAuthorizationEpochAsync(CancellationToken ct=default)
    {
        var value=await credentials.LoadCredentialAsync(ct);
        return value is null||accessTokens is not null&&!accessTokens.CanUseCredential?"disconnected":Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{value.AccountId}|{value.RootFolderId}|{value.AuthorizedUtc:O}")));
    }
    private DateTimeOffset RetentionNow=>retentionClock?.Invoke()??DateTimeOffset.UtcNow;
    private const string FolderMime = "application/vnd.google-apps.folder";
    private const string JsonMime = "application/json";
    private const string PackageMime = "application/octet-stream";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> ManualRecoveryGates = [];
    private static readonly SemaphoreSlim ManualRecoveryMetricsGate = new(1, 1);
    private const int ManualRecoveryFileParallelism = 4;
    private readonly SemaphoreSlim structureGate = new(1, 1);
    private readonly ConcurrentDictionary<Guid, Structure> cache = [];

    public async Task<RemoteCloudState?> ReadStateAsync(Guid gameId, CancellationToken ct = default)
    {
        var structure = await ResolveStructureAfterNotFoundAsync(gameId, false, ct);if(structure is null)return null;
        var item = await SingleAsync(structure.StateId, Props("cloud-state", gameId), false, ct);
        return item is null ? null : (await ReadStateRevisionAsync(item.Id,gameId,structure.StateId,ct)).State;
    }

    public async Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid gameId, CancellationToken ct = default)
    {
        var structure = await ResolveStructureAfterNotFoundAsync(gameId, false, ct);if(structure is null)return [];
        var items = await api.ListAsync(structure.CommitsId, new Dictionary<string,string>(), ct);
        var commits = new RemoteCommit[items.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, items.Count), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct }, async (index, token) =>
        {
            var item = items[index];
            using var scope=(api as IGoogleDriveInternalReadScopeApi)?.EnterInternalReadScope();
            var bytes=await ReadPublicationBytesAsync(item.Id,structure.CommitsId,JsonMime,item.AppProperties,token);
            var commit=JsonSerializer.Deserialize<RemoteCommit>(bytes,JsonOptions)??throw new InvalidDataException("JSON remoto vacío.");
            if (commit.GameId != gameId || item.AppProperties.GetValueOrDefault("gshType") != "commit" || item.AppProperties.GetValueOrDefault("gshGame") != gameId.ToString("N") || item.AppProperties.GetValueOrDefault("gshCommit") != commit.CommitId || item.AppProperties.GetValueOrDefault("gshSaveSet") != commit.SaveSetId.ToString("N") || item.AppProperties.GetValueOrDefault("gshParent") != (commit.ParentCommitId ?? "initial") || item.AppProperties.GetValueOrDefault("gshPackage") != commit.PackageId) throw new InvalidDataException("Commit remoto con identidad inconsistente.");
            commits[index] = commit;
        });
        return commits;
    }

    public async Task PutPackageAsync(SavePackageRecord package, CancellationToken ct = default)
    {
        var structure = await ResolveStructureAfterNotFoundAsync(package.GameId, true, ct) ?? throw new IOException("No se pudo resolver la estructura remota.");
        var properties = Props("package", package.GameId, package.SaveSetId);
        properties["gshPackage"] = package.PackageId;
        properties["gshOperation"] = package.OperationId.ToString("N");
        properties["gshTransferOperation"] = package.OperationId.ToString("D");
        properties["gshSha256"] = package.PackageHash;
        properties["gshUploadedUtc"] = RetentionNow.ToString("O");
        var existing = await SingleAsync(structure.DataId, new Dictionary<string, string> { ["gshType"] = "package", ["gshPackage"] = package.PackageId }, false, ct);
        if (existing is not null)
        {
            await VerifyPackageItemAsync(existing, package, structure.DataId, ct);
            return;
        }
        var uploaded = await api.UploadAsync(new GoogleDriveUploadRequest(package.OperationId, structure.DataId, package.PackageId + ".gshpack", package.LocalPath, PackageMime, properties), ct);
        await VerifyPackageItemAsync(uploaded, package, structure.DataId, ct);
    }

    public async Task<Stream> OpenPackageAsync(Guid gameId, string packageId, CancellationToken ct = default)
    {
        var structure = await ResolveStructureAfterNotFoundAsync(gameId, false, ct)??throw new FileNotFoundException("El juego remoto no existe.");
        var lookup = new Dictionary<string, string> { ["gshType"] = "package", ["gshPackage"] = packageId };
        var item = await SingleAsync(structure.DataId, lookup, false, ct);
        // Current/Previous may be deliberately retained in Recuperación after garbage collection.
        // It remains immutable, verified by the package manifest and must be readable for recovery.
        item ??= await SingleAsync(structure.RecoveryId, new Dictionary<string, string> { ["gshType"] = "orphan-package", ["gshPackage"] = packageId }, false, ct);
        if (item is null) throw new FileNotFoundException($"Recurso gestionado ausente en Google Drive: paquete {packageId}.");
        return new MemoryStream(await api.DownloadAsync(item.Id, ct), false);
    }

    public async Task<CloudPackageRevision?> ReadPackageRevisionAsync(Guid gameId,string packageId,CancellationToken ct=default)
    {
        var structure=await ResolveStructureAfterNotFoundAsync(gameId,false,ct);if(structure is null)return null;
        var discovered=await SingleAsync(structure.DataId,new Dictionary<string,string>{{"gshType","package"},{"gshPackage",packageId}},false,ct);
        discovered??=await SingleAsync(structure.RecoveryId,new Dictionary<string,string>{{"gshType","orphan-package"},{"gshPackage",packageId}},false,ct);
        if(discovered is null)return null;if(api is not IGoogleDriveCasApi cas)throw new InvalidDataException("El proveedor no ofrece una revisión fuerte del package.");
        for(var attempt=0;attempt<3;attempt++)
        {
            var before=await cas.ReadETagAsync(discovered.Id,ct);
            var item=await api.GetAsync(discovered.Id,ct);if(item is null||item.Trashed)return null;
            var after=await cas.ReadETagAsync(discovered.Id,ct);
            if(before!=after)continue;
            if(string.IsNullOrWhiteSpace(after)||after.StartsWith("W/",StringComparison.Ordinal)||item.Id!=discovered.Id||!PackageItemLocationMatches(item,structure)||item.AppProperties.GetValueOrDefault("gshGame")!=gameId.ToString("N")||item.AppProperties.GetValueOrDefault("gshPackage")!=packageId)throw new InvalidDataException("La identidad o revisión fuerte del package cambió.");
            return new(item.Id,after,item.AppProperties);
        }
        throw new IOException("El package cambió repetidamente durante la lectura de su revisión.");
    }

    public async Task<CloudPackageObservation?> InspectPackageAsync(Guid gameId,string packageId,CancellationToken ct=default)
    {
        var structure=await ResolveStructureAfterNotFoundAsync(gameId,false,ct);if(structure is null)return null;var discovered=await SingleAsync(structure.DataId,new Dictionary<string,string>{{"gshType","package"},{"gshPackage",packageId}},false,ct);discovered??=await SingleAsync(structure.RecoveryId,new Dictionary<string,string>{{"gshType","orphan-package"},{"gshPackage",packageId}},false,ct);if(discovered is null)return null;if(api is not IGoogleDriveCasApi cas)throw new InvalidDataException("El proveedor no ofrece una revisión fuerte para reparar el package de forma condicional.");
        for(var attempt=0;attempt<3;attempt++)
        {
            var before=await cas.ReadETagAsync(discovered.Id,ct);if(string.IsNullOrWhiteSpace(before)||before.StartsWith("W/",StringComparison.Ordinal))throw new InvalidDataException("El proveedor no devolvió una revisión fuerte para el package.");
            var item=await api.GetAsync(discovered.Id,ct);if(item is null||item.Trashed)return null;
            var bytes=await api.DownloadAsync(item.Id,ct);var after=await cas.ReadETagAsync(item.Id,ct);if(before!=after)continue;
            if(item.Id!=discovered.Id||!PackageItemLocationMatches(item,structure)||item.AppProperties.GetValueOrDefault("gshPackage")!=packageId||item.AppProperties.GetValueOrDefault("gshGame")!=gameId.ToString("N"))throw new InvalidDataException("El package descubierto cambió de identidad durante la inspección fuerte.");
            return new(item.Id,before,bytes.LongLength,Convert.ToHexString(SHA256.HashData(bytes)),item.AppProperties);
        }
        throw new IOException("El package cambió repetidamente durante la inspección fuerte.");
    }

    private static bool PackageItemLocationMatches(GoogleDriveItem item,Structure structure)=>item.Parents.Count==1&&(item.AppProperties.GetValueOrDefault("gshType") switch
    {
        "package"=>item.Parents[0]==structure.DataId,
        "orphan-package"=>item.Parents[0]==structure.RecoveryId,
        _=>false
    });

    public async Task<CloudPackageRepairResult> RepairCorruptPackageAsync(CloudPackageRepairTarget target,SavePackageRecord replacement,CancellationToken ct=default)
    {
        if(replacement.GameId!=target.GameId||replacement.SaveSetId!=target.SaveSetId||replacement.PackageId!=target.PackageId||!replacement.Verified||!File.Exists(replacement.LocalPath))throw new InvalidDataException("La fuente de reparación no representa exactamente el package solicitado.");
        var validation=await codec.ValidateAsync(replacement.LocalPath,target.GameId,target.SaveSetId,ct);if(validation.Manifest.PackageId!=target.PackageId||validation.PackageHash!=target.ExpectedSha256||new FileInfo(replacement.LocalPath).Length!=target.ExpectedSize)throw new InvalidDataException("La fuente de reparación no supera identidad, tamaño y SHA-256.");
        var before=await InspectPackageAsync(target.GameId,target.PackageId,ct);if(before is null)return new(CloudPackageRepairStatus.Missing);if(before.FileId!=target.FileId)return new(CloudPackageRepairStatus.StaleTarget,before);var type=before.Metadata.GetValueOrDefault("gshType");if(type is not ("package" or "orphan-package"))throw new InvalidDataException("El tipo de package remoto no permite reparación automática.");var expected=Props(type,replacement.GameId,replacement.SaveSetId);expected["gshPackage"]=replacement.PackageId;expected["gshOperation"]=replacement.OperationId.ToString("N");expected["gshTransferOperation"]=replacement.OperationId.ToString("D");expected["gshSha256"]=replacement.PackageHash;if(before.Metadata.TryGetValue("gshUploadedUtc",out var uploaded))expected["gshUploadedUtc"]=uploaded;if(type=="orphan-package"&&before.Metadata.TryGetValue("gshArchivedUtc",out var archived))expected["gshArchivedUtc"]=archived;
        bool MetadataMatches(CloudPackageObservation value)=>expected.All(pair=>value.Metadata.GetValueOrDefault(pair.Key)==pair.Value);
        if(before.Sha256==target.ExpectedSha256&&before.Size==target.ExpectedSize&&MetadataMatches(before))return new(CloudPackageRepairStatus.AlreadyHealthy,before);if(before.Sha256!=target.ObservedCorruptSha256||before.ETag!=target.ObservedETag)return new(CloudPackageRepairStatus.StaleTarget,before);
        if(string.IsNullOrWhiteSpace(before.ETag)||api is not IGoogleDriveCasApi cas)throw new InvalidDataException("No existe una revisión fuerte para reparar el package sin riesgo de overwrite.");var bytes=await File.ReadAllBytesAsync(replacement.LocalPath,ct);
        if(bytes.LongLength!=target.ExpectedSize||!Convert.ToHexString(SHA256.HashData(bytes)).Equals(target.ExpectedSha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("La fuente local cambió después de su validación; no se sobrescribió el package remoto.");
        try{await cas.WriteConditionalAsync(before.FileId,bytes,expected,before.ETag,ct);}
        catch(GoogleDriveApiException ex)when(ex.StatusCode==System.Net.HttpStatusCode.PreconditionFailed){var winner=await InspectPackageAsync(target.GameId,target.PackageId,ct);return winner is not null&&winner.FileId==before.FileId&&winner.Size==target.ExpectedSize&&winner.Sha256==target.ExpectedSha256&&MetadataMatches(winner)?new(CloudPackageRepairStatus.AlreadyHealthy,winner):new(CloudPackageRepairStatus.StaleTarget,winner);}
        var after=await InspectPackageAsync(target.GameId,target.PackageId,ct)??throw new IOException("Drive no devolvió el package reparado.");if(after.FileId!=before.FileId||after.Size!=target.ExpectedSize||after.Sha256!=target.ExpectedSha256||!MetadataMatches(after))throw new InvalidDataException("El read-back del package reparado no coincide.");return new(CloudPackageRepairStatus.Repaired,after);
    }

    public async Task RepairReferencesAsync(Guid gameId, CancellationToken ct = default)
    {
        // Folder IDs are only a cache. Re-resolve all logical folders through the canonical layout.
        cache.TryRemove(gameId, out _);
        _ = await GetStructureAsync(gameId, ct);
    }

    public async Task PutCommitAsync(RemoteCommit commit, CancellationToken ct = default)
    {
        var structure = await ResolveStructureAfterNotFoundAsync(commit.GameId, true, ct) ?? throw new IOException("No se pudo resolver la estructura remota.");
        var lookup = new Dictionary<string, string> { ["gshType"] = "commit", ["gshCommit"] = commit.CommitId };
        var properties=new Dictionary<string,string>(lookup)
        {
            ["gshGame"]=commit.GameId.ToString("N"),["gshSchema"]="12",["gshSaveSet"]=commit.SaveSetId.ToString("N"),
            ["gshParent"]=commit.ParentCommitId??"initial",["gshPackage"]=commit.PackageId
        };
        var existing = await SingleAsync(structure.CommitsId, lookup, false, ct);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(commit, JsonOptions);
        if (existing is not null)
        {
            var localHash = SHA256.HashData(bytes);
            var remoteBytes = await ReadPublicationBytesAsync(existing.Id,structure.CommitsId,JsonMime,properties,ct);
            var remoteHash = SHA256.HashData(remoteBytes);
            if (!CryptographicOperations.FixedTimeEquals(localHash, remoteHash)) throw new InvalidDataException("CommitId remoto reutilizado con contenido diferente.");
            return;
        }
        await UploadBytesAsync(structure.CommitsId, commit.OperationId, commit.CommitId + ".json", bytes, JsonMime, properties, ct);
        var confirmed=await WaitForSingleAsync(structure.CommitsId, lookup, ct);
        if(!(await ReadPublicationBytesAsync(confirmed.Id,structure.CommitsId,JsonMime,properties,ct)).AsSpan().SequenceEqual(bytes))throw new InvalidDataException("El commit publicado no supera el read-back.");
    }

    public async Task<bool> RepairHistoricalCommitsAsync(Guid gameId,ICloudStateRepository repository,CancellationToken ct=default)
    {
        if(api is not IGoogleDriveCasApi cas)return false;
        var structure=await ResolveStructureAfterNotFoundAsync(gameId,false,ct);if(structure is null)return false;
        var items=await api.ListAsync(structure.CommitsId,new Dictionary<string,string>(),ct);var repaired=false;
        foreach(var item in items)
        {
            var commitId=item.AppProperties.GetValueOrDefault("gshCommit");if(string.IsNullOrWhiteSpace(commitId))continue;
            var source=await repository.GetCommitAsync(commitId,ct);if(source is null||source.GameId!=gameId||source.CommitId!=commitId||source.SaveSetId==Guid.Empty||source.PackageId.Length==0)continue;
            var package=await repository.GetPackageAsync(source.PackageId,ct);if(package is not{Verified:true}||!File.Exists(package.LocalPath)||package.GameId!=gameId||package.SaveSetId!=source.SaveSetId||!package.PackageHash.Equals(source.PackageHash,StringComparison.OrdinalIgnoreCase))continue;
            var valid=await codec.ValidateAsync(package.LocalPath,gameId,source.SaveSetId,ct);if(valid.PackageHash!=source.PackageHash||valid.Manifest.CommitId!=(source.ContentCommitId??commitId)||valid.Manifest.PackageId!=source.PackageId||valid.Manifest.ManifestHash!=source.ManifestHash)continue;
            var expected=JsonSerializer.SerializeToUtf8Bytes(source,JsonOptions);var metadata=new Dictionary<string,string>(Props("commit",gameId,source.SaveSetId)){{"gshCommit",commitId},{"gshParent",source.ParentCommitId??"initial"},{"gshPackage",source.PackageId}};
            var etag=await cas.ReadETagAsync(item.Id,ct);if(string.IsNullOrWhiteSpace(etag)||etag.StartsWith("W/",StringComparison.Ordinal))continue;
            var live=await api.GetAsync(item.Id,ct);if(live is null||live.Trashed||!live.Parents.Contains(structure.CommitsId)||live.AppProperties.GetValueOrDefault("gshCommit")!=commitId)continue;
            var bytes=await api.DownloadAsync(item.Id,ct);if(etag!=await cas.ReadETagAsync(item.Id,ct))continue;
            if(bytes.AsSpan().SequenceEqual(expected)&&metadata.All(pair=>live.AppProperties.GetValueOrDefault(pair.Key)==pair.Value))continue;
            try{await cas.WriteConditionalAsync(item.Id,expected,metadata,etag,ct);}
            catch(Exception ex)when(ex is IOException or HttpRequestException or GoogleDriveApiException)
            {
                var after=await api.GetAsync(item.Id,ct);if(after is null||!metadata.All(pair=>after.AppProperties.GetValueOrDefault(pair.Key)==pair.Value)||!(await api.DownloadAsync(item.Id,ct)).AsSpan().SequenceEqual(expected))throw;
            }
            var confirmed=await api.GetAsync(item.Id,ct);if(confirmed is null||!metadata.All(pair=>confirmed.AppProperties.GetValueOrDefault(pair.Key)==pair.Value)||!(await api.DownloadAsync(item.Id,ct)).AsSpan().SequenceEqual(expected))throw new InvalidDataException("El commit histórico reparado no superó read-back.");repaired=true;
        }
        return repaired;
    }

    public async Task WriteStateAsync(RemoteCloudState state, CancellationToken ct = default)
    {
        var structure = await ResolveStructureAfterNotFoundAsync(state.GameId, true, ct) ?? throw new IOException("No se pudo resolver la estructura remota.");
        var properties = Props("cloud-state", state.GameId, state.SaveSetId);
        properties["gshOperation"] = state.OperationId.ToString("N");
        properties["gshCurrent"] = state.CurrentCommitId ?? "";
        var current = await SingleAsync(structure.StateId, Props("cloud-state", state.GameId), false, ct);
        if(current is null&&api is IGoogleDriveCasApi slotApi)
            current=await slotApi.EnsureStateSlotAsync(structure.StateId,Props("cloud-state",state.GameId,state.SaveSetId),ct);
        if (current is null)
        {
            if(state.Revision is not null)throw CasConflict();
            if(state.GcRetiredPackageIds.Contains(state.CurrentPackageId??"",StringComparer.Ordinal)||state.GcRetiredPackageIds.Contains(state.PreviousPackageId??"",StringComparer.Ordinal))throw new InvalidDataException("Una publicación referencia un package retirado por GC.");
            var bytes=JsonSerializer.SerializeToUtf8Bytes(state,JsonOptions);properties["gshSha256"]=Convert.ToHexString(SHA256.HashData(bytes));
            await UploadBytesAsync(structure.StateId, state.OperationId, "Estado de la partida.json", bytes, JsonMime, properties, ct);
            _ = await SingleAsync(structure.StateId, Props("cloud-state", state.GameId), true, ct);
        }
        else
        {
            var actual=await ReadStateRevisionAsync(current.Id,state.GameId,structure.StateId,ct,state.SaveSetId);
            if(actual.State is not null)
            {
                state.GcRetiredPackageIds=actual.State.GcRetiredPackageIds.Concat(state.GcRetiredPackageIds).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
                if(state.GcRetiredPackageIds.Contains(state.CurrentPackageId??"",StringComparer.Ordinal)||state.GcRetiredPackageIds.Contains(state.PreviousPackageId??"",StringComparer.Ordinal))throw new InvalidDataException("Una publicación referencia un package retirado por GC.");
            }
            var bytes=JsonSerializer.SerializeToUtf8Bytes(state,JsonOptions);properties["gshSha256"]=Convert.ToHexString(SHA256.HashData(bytes));
            if(actual.State is not null&&SameState(actual.State,state))return;
            if(actual.State is not null&&(state.Revision is null||state.Revision!=actual.Revision)||actual.State is null&&state.Revision is not null)throw CasConflict();
            try
            {
                if(api is IGoogleDriveCasApi cas)await cas.WriteConditionalAsync(current.Id,bytes,properties,actual.Revision.ETag,ct);
                else await api.UpdateContentAsync(current.Id,bytes,JsonMime,actual.Revision.ETag,ct);
            }
            catch(Exception ex)when(ex is HttpRequestException or GoogleDriveApiException)
            {
                var observed=await ReadStateRevisionAsync(current.Id,state.GameId,structure.StateId,ct,state.SaveSetId);
                if(observed.State is not null&&SameState(observed.State,state))return;
                throw;
            }
            var confirmed=await ReadStateRevisionAsync(current.Id,state.GameId,structure.StateId,ct,state.SaveSetId);
            if(confirmed.State is null||!SameState(confirmed.State,state))throw CasConflict();
        }
    }

    private static GoogleDriveApiException CasConflict()=>new(SaveSyncErrorCode.GenerationMismatch,"El estado remoto cambió desde la lectura original; no se sobrescribirá.",System.Net.HttpStatusCode.PreconditionFailed);
    private static bool SameState(RemoteCloudState left,RemoteCloudState right)=>JsonSerializer.Serialize(left,JsonOptions)==JsonSerializer.Serialize(right,JsonOptions);
    private async Task<(RemoteCloudState? State,RemoteStateRevision Revision)> ReadStateRevisionAsync(string id,Guid game,string parent,CancellationToken ct,Guid? expectedSaveSet=null)
    {
        async Task<string> ETag()
        {
            var tag=api is IGoogleDriveCasApi cas?await cas.ReadETagAsync(id,ct):(await api.GetAsync(id,ct))?.ETag;
            if(string.IsNullOrWhiteSpace(tag)||tag.StartsWith("W/",StringComparison.Ordinal))throw new InvalidDataException("Sin revisión fuerte verificable no se publicará el estado.");return tag;
        }
        for(var attempt=0;attempt<3;attempt++)
        {
            var before=await ETag();var item=await api.GetAsync(id,ct);byte[] content;using((api as IGoogleDriveInternalReadScopeApi)?.EnterInternalReadScope())content=await api.DownloadAsync(id,ct);var after=await ETag();if(before!=after)continue;
            if(item is null||item.Trashed||item.Id!=id||item.Parents.Count!=1||item.Parents[0]!=parent||item.MimeType!=JsonMime||item.AppProperties.GetValueOrDefault("gshType")!="cloud-state"||item.AppProperties.GetValueOrDefault("gshGame")!=game.ToString("N"))throw new InvalidDataException("La identidad o ubicación del estado remoto cambió.");
            var state=JsonSerializer.Deserialize<RemoteCloudState>(content,JsonOptions);var revision=new RemoteStateRevision(id,after);
            if(state is not null){if(state.GameId!=game||item.AppProperties.GetValueOrDefault("gshSaveSet")!=state.SaveSetId.ToString("N"))throw new InvalidDataException("Estado remoto de otra identidad.");state.Revision=revision;}
            if(expectedSaveSet.HasValue&&item.AppProperties.GetValueOrDefault("gshSaveSet")!=expectedSaveSet.Value.ToString("N"))throw new InvalidDataException("La publicación pertenece a otro conjunto de partidas.");
            return(state,revision);
        }
        throw CasConflict();
    }

    public async Task<SessionLease?> ReadLeaseAsync(Guid gameId, CancellationToken ct = default)
    {
        var structure = await ResolveStructureAfterNotFoundAsync(gameId, false, ct);if(structure is null)return null;
        var item = await SingleAsync(structure.StateId, Props("session-lease", gameId), false, ct);
        return item is null ? null : await DownloadJsonAsync<SessionLease>(item.Id, ct);
    }

    public async Task WriteLeaseAsync(SessionLease lease, CancellationToken ct = default)
    {
        using var background=(api as IGoogleDriveBackgroundWorkScopeApi)?.EnterBackgroundWorkScope();
        var structure = await ResolveStructureAfterNotFoundAsync(lease.GameId, true, ct) ?? throw new IOException("No se pudo resolver la estructura remota.");
        var properties = Props("session-lease", lease.GameId, lease.SaveSetId);
        properties["gshDevice"] = lease.DeviceId.ToString("N");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(lease, JsonOptions);
        properties["gshSha256"] = Convert.ToHexString(SHA256.HashData(bytes));
        var current = await SingleAsync(structure.StateId, Props("session-lease", lease.GameId), false, ct);
        if (current is null) await UploadBytesAsync(structure.StateId, lease.SessionId, "Sesión activa.json", bytes, JsonMime, properties, ct);
        else
        {
            await UpdateManagedFileInPlaceAsync(current, bytes, JsonMime, properties, ct);
        }
    }

    public async Task<bool> TryCompleteLeaseAsync(SessionLease expected,string completedCommitId,CancellationToken ct=default)
    {
        if(api is not IGoogleDriveCasApi cas)return false;
        var structure=await ResolveStructureAfterNotFoundAsync(expected.GameId,false,ct);if(structure is null)return false;
        var item=await SingleAsync(structure.StateId,Props("session-lease",expected.GameId),false,ct);if(item is null)return false;
        var etag=await cas.ReadETagAsync(item.Id,ct);
        if(string.IsNullOrWhiteSpace(etag)||etag.StartsWith("W/",StringComparison.Ordinal))return false;
        var fresh=await api.GetAsync(item.Id,ct);
        if(fresh is null||fresh.Trashed||fresh.Id!=item.Id||fresh.Parents.Count!=1||fresh.Parents[0]!=structure.StateId||fresh.MimeType!=JsonMime||!Props("session-lease",expected.GameId,expected.SaveSetId).All(pair=>fresh.AppProperties.GetValueOrDefault(pair.Key)==pair.Value))return false;
        var observed=await DownloadJsonAsync<SessionLease>(fresh.Id,ct);
        if(JsonSerializer.Serialize(observed,JsonOptions)!=JsonSerializer.Serialize(expected,JsonOptions))return false;
        var completed=new SessionLease{SessionId=expected.SessionId,GameId=expected.GameId,SaveSetId=expected.SaveSetId,DeviceId=expected.DeviceId,BaseCommitId=completedCommitId,StartedUtc=expected.StartedUtc,ExpiresUtc=DateTimeOffset.UtcNow,State="Completed"};
        var bytes=JsonSerializer.SerializeToUtf8Bytes(completed,JsonOptions);
        var properties=new Dictionary<string,string>(fresh.AppProperties){["gshDevice"]=expected.DeviceId.ToString("N"),["gshSha256"]=Convert.ToHexString(SHA256.HashData(bytes))};
        try{await cas.WriteConditionalAsync(fresh.Id,bytes,properties,etag,ct);return true;}
        catch(Exception error)when(error is GoogleDriveApiException or HttpRequestException)
        {
            var current=await api.GetAsync(fresh.Id,ct);
            if(current is not null&&!current.Trashed&&current.Id==fresh.Id&&current.Parents.Count==1&&current.Parents[0]==structure.StateId&&Props("session-lease",expected.GameId,expected.SaveSetId).All(pair=>current.AppProperties.GetValueOrDefault(pair.Key)==pair.Value)&&JsonSerializer.Serialize(await DownloadJsonAsync<SessionLease>(current.Id,ct),JsonOptions)==JsonSerializer.Serialize(completed,JsonOptions))return true;
            if(error is GoogleDriveApiException{StatusCode:System.Net.HttpStatusCode.PreconditionFailed})return false;
            throw;
        }
    }

    // Managed mutable files retain their Drive identity.  This prevents Drive for desktop
    // from materialising a second local file while the content is refreshed.
    private async Task<GoogleDriveItem> UpdateManagedFileInPlaceAsync(GoogleDriveItem current,byte[] bytes,string mimeType,IReadOnlyDictionary<string,string> properties,CancellationToken ct)
    {
        var hash=properties.GetValueOrDefault("gshSha256")??Convert.ToHexString(SHA256.HashData(bytes));
        var knownHash=current.AppProperties.GetValueOrDefault("gshSha256");
        var contentChanged=!string.Equals(knownHash,hash,StringComparison.OrdinalIgnoreCase);
        if(contentChanged&&string.IsNullOrWhiteSpace(knownHash))
        {
            var remote=await api.DownloadAsync(current.Id,ct);
            contentChanged=!CryptographicOperations.FixedTimeEquals(SHA256.HashData(remote),SHA256.HashData(bytes));
        }
        var updated=contentChanged?await api.UpdateContentAsync(current.Id,bytes,mimeType,current.ETag,ct):current;
        return SameProperties(updated.AppProperties,properties)?updated:await api.UpdateMetadataAsync(updated.Id,properties,ct);
    }

    private static bool SameProperties(IReadOnlyDictionary<string,string> left,IReadOnlyDictionary<string,string> right)
        =>left.Count==right.Count&&left.All(pair=>right.TryGetValue(pair.Key,out var value)&&value==pair.Value);

    public async Task<IReadOnlyList<string>> CollectGarbageAsync(Guid gameId, IReadOnlySet<string> retainedPackageIds, DateTimeOffset olderThan, CancellationToken ct = default)
    {
        var structure = await ResolveStructureAfterNotFoundAsync(gameId, false, ct);if(structure is null)return [];
        var packages = await api.ListAsync(structure.DataId, Props("package", gameId), ct);
        var archived = new List<string>();
        foreach (var item in packages)
        {
            var packageId = item.AppProperties.GetValueOrDefault("gshPackage");
            if (string.IsNullOrWhiteSpace(packageId) || retainedPackageIds.Contains(packageId) || !DateTimeOffset.TryParse(item.AppProperties.GetValueOrDefault("gshUploadedUtc"),out var uploaded) || uploaded>=olderThan) continue;
            var etag=api is IGoogleDriveCasApi cas?await cas.ReadETagAsync(item.Id,ct):null;
            var observed=await api.GetAsync(item.Id,ct);
            if(api is IGoogleDriveCasApi currentCas&&(string.IsNullOrWhiteSpace(etag)||etag.StartsWith("W/",StringComparison.Ordinal)||etag!=await currentCas.ReadETagAsync(item.Id,ct)))continue;
            if(observed is null||observed.Trashed||observed.Id!=item.Id||!IsPackageMime(observed.MimeType)||observed.Parents.Count!=1||observed.Parents[0]!=structure.DataId||observed.Name!=item.Name||observed.Size!=item.Size||observed.Md5Checksum!=item.Md5Checksum||observed.Version!=item.Version||item.ETag is not null&&observed.ETag!=item.ETag||!SameProperties(observed.AppProperties,item.AppProperties))continue;
            var properties = new Dictionary<string, string>(observed.AppProperties) { ["gshType"] = "orphan-package", ["gshArchivedUtc"] = RetentionNow.ToString("O") };
            if(api is IGoogleDriveConditionalMoveApi movement)
                await movement.MoveConditionalAsync(item.Id,structure.DataId,structure.RecoveryId,observed.Name+".recuperación",properties,etag??throw new InvalidDataException("GC necesita una revisión fuerte para archivar."),ct);
            else await api.MoveAsync(item.Id, structure.RecoveryId, observed.Name + ".recuperación", properties, ct);
            archived.Add(packageId);
        }
        return archived;
    }

    public async Task<IReadOnlyList<ArchivedPackageCandidate>> ListArchivedPackagesAsync(Guid gameId,CancellationToken ct=default)
    {
        var structure=await ResolveStructureAfterNotFoundAsync(gameId,false,ct);if(structure is null)return [];
        var items=await api.ListAsync(structure.RecoveryId,new Dictionary<string,string>{{"gshType","orphan-package"},{"gshGame",gameId.ToString("N")}},ct);
        var result=new List<ArchivedPackageCandidate>();
        foreach(var discovered in items)
        {
            if(api is not IGoogleDriveCasApi cas)throw new InvalidDataException("GC necesita ETag fuerte.");
            for(var attempt=0;attempt<3;attempt++)
            {
                var before=await cas.ReadETagAsync(discovered.Id,ct);
                if(string.IsNullOrWhiteSpace(before)||before.StartsWith("W/",StringComparison.Ordinal))throw new InvalidDataException("GC necesita ETag fuerte.");
                var item=await api.GetAsync(discovered.Id,ct);if(item is null)break;
                var after=await cas.ReadETagAsync(discovered.Id,ct);
                if(before!=after){if(attempt==2)throw new IOException("El archivo histórico cambió repetidamente durante el inventario GC.");continue;}
                if(item.Id!=discovered.Id||item.Trashed||!IsPackageMime(item.MimeType)||item.Parents.Count!=1||item.Parents[0]!=structure.RecoveryId||item.AppProperties.GetValueOrDefault("gshType")!="orphan-package"||item.AppProperties.GetValueOrDefault("gshGame")!=gameId.ToString("N"))break;
                if(!DateTimeOffset.TryParse(item.AppProperties.GetValueOrDefault("gshArchivedUtc"),out var archived)||string.IsNullOrWhiteSpace(item.AppProperties.GetValueOrDefault("gshPackage")))break;
                result.Add(new(item.Id,item.AppProperties["gshPackage"],item.Parents[0],after,archived));break;
            }
        }
        return result;
    }

    public async Task<bool> DeleteArchivedPackageAsync(Guid gameId,ArchivedPackageCandidate candidate,CancellationToken ct=default)
    {
        if(api is not IGoogleDriveCasApi cas||api is not IGoogleDriveConditionalDeleteApi deletion)throw new InvalidDataException("GC necesita DELETE condicional.");
        if(string.IsNullOrWhiteSpace(candidate.ETag)||candidate.ETag.StartsWith("W/",StringComparison.Ordinal))throw new InvalidDataException("GC necesita ETag fuerte.");
        var structure=await ResolveStructureAfterNotFoundAsync(gameId,false,ct);if(structure is null)throw new InvalidDataException("GC perdió la estructura remota.");
        var state=await ReadStateAsync(gameId,ct)??throw new InvalidDataException("GC perdió Current.");
        if(!state.GcRetiredPackageIds.Contains(candidate.PackageId,StringComparer.Ordinal)||!RetentionGcService.Eligible(state,await ListCommitsAsync(gameId,ct),candidate))throw new InvalidDataException("GC no tiene prueba remota de elegibilidad.");
        var item=await api.GetAsync(candidate.FileId,ct);if(item is null)return true;
        if(item.Id!=candidate.FileId||item.Trashed||!IsPackageMime(item.MimeType)||item.Parents.Count!=1||item.Parents[0]!=structure.RecoveryId||item.Parents[0]!=candidate.ParentId||item.AppProperties.GetValueOrDefault("gshType")!="orphan-package"||item.AppProperties.GetValueOrDefault("gshGame")!=gameId.ToString("N")||item.AppProperties.GetValueOrDefault("gshSaveSet")!=state.SaveSetId.ToString("N")||item.AppProperties.GetValueOrDefault("gshPackage")!=candidate.PackageId||!DateTimeOffset.TryParse(item.AppProperties.GetValueOrDefault("gshArchivedUtc"),out var archived)||archived!=candidate.ArchivedUtc||archived>RetentionNow.AddDays(-30))throw new InvalidDataException("GC rechazó metadata/parent/edad cambiados.");
        if(await cas.ReadETagAsync(item.Id,ct)!=candidate.ETag)throw new IOException("GC detectó una revisión de objeto cambiada.");
        try{await deletion.DeleteConditionalAsync(item.Id,candidate.ETag,ct);}
        catch(Exception ex)when(ex is HttpRequestException or GoogleDriveApiException){if(await api.GetAsync(item.Id,ct) is not null)throw;}
        if(await api.GetAsync(item.Id,ct) is not null)throw new IOException("DELETE no confirmado por read-back.");
        return true;
    }

    public async Task PublishManualRecoveryAsync(ManualRecoverySnapshot snapshot,CancellationToken ct=default)
    {
        if(await HasPendingManualRebuildAsync(snapshot.GameId,ct)){await RebuildProtectedManualRecoveryAsync(snapshot,null,ct);return;}
        try
        {
            var preparation=await PrepareManualRecoveryAsync(snapshot,ct);
            if(preparation is not null)await PromoteManualRecoveryAsync(snapshot,preparation,ct);
        }
        catch(InvalidDataException ex)when(ex.Data[ProtectedManualCollision.RootKey] is string rootId){await RebuildProtectedManualRecoveryAsync(snapshot,rootId,ct);}
    }

    // Phase one never changes the visible recovery root.  It only creates a revision-bound
    // staging tree whose hashes have already been verified by the normal incremental uploader.
    public Task<ManualRecoveryPreparation?> PrepareManualRecoveryAsync(ManualRecoverySnapshot snapshot,CancellationToken ct=default)=>PrepareManualRecoveryCoreAsync(snapshot,false,ct);
    private async Task<ManualRecoveryPreparation?> PrepareManualRecoveryCoreAsync(ManualRecoverySnapshot snapshot,bool rebuilding,CancellationToken ct)
    {
        var gate=ManualRecoveryGates.GetOrAdd(snapshot.GameId,_=>new SemaphoreSlim(1,1));await gate.WaitAsync(ct);
        var timing=Stopwatch.StartNew();var previousCheckpoint=TimeSpan.Zero;
        void ReportTiming(string stage,int currentItems=0,int stagingItems=0)
        {
            var elapsed=timing.Elapsed;logger?.LogInformation("Manual recovery preparation timing. Game={GameId}; Operation={OperationId}; Stage={Stage}; StageMs={StageMs:F0}; TotalMs={TotalMs:F0}; CurrentItems={CurrentItems}; StagingItems={StagingItems}",snapshot.GameId,ManualTransferOperationId(snapshot),stage,(elapsed-previousCheckpoint).TotalMilliseconds,elapsed.TotalMilliseconds,currentItems,stagingItems);previousCheckpoint=elapsed;
        }
        try
        {
            using var transferScope=(api as IGoogleDriveTransferScopeApi)?.EnterTransferScope(ManualTransferOperationId(snapshot),snapshot.GameId,"Recuperación manual");
            var structure=await ResolveStructureAfterNotFoundAsync(snapshot.GameId,true,ct)??throw new IOException("No se pudo resolver la estructura remota.");var local=Path.Combine(paths.TempDirectory,"manual-recovery-"+Guid.NewGuid().ToString("N"));GoogleDriveItem? staging=null;GoogleDriveItem? previous=null;
            ReportTiming("RemoteStructureResolved");
            try
            {
                previous=await SingleAsync(structure.SavesId,Props("manual-recovery",snapshot.GameId),false,ct);
                if(rebuilding)previous=null; // A separately verified archive retains the entire old tree.
                var operationItems=await api.ListAsync(null,new Dictionary<string,string>{{"gshGame",snapshot.GameId.ToString("N")}},ct);
                var currentInventory=previous is null?ManualRemoteInventory.Empty:CanUseFlatManualInventory(previous)?BuildRemoteManualInventory(previous.Id,operationItems):await ReadRemoteManualInventoryAsync(previous.Id,ct);
                ReportTiming("OperationInventoryReady",currentInventory.ItemCount);
                await ManualRecoveryMaterializer.CreateAsync(snapshot,local,ct);
                if(previous is not null)currentInventory=await RepairManualMetadataAsync(previous,snapshot,local,currentInventory,ct);
                var resumed=await ReconcileManualRecoveryStagingAsync(structure,snapshot,previous,currentInventory,operationItems,ct);
                ReportTiming("StagingReconciled",currentInventory.ItemCount,resumed.Inventory.ItemCount);
                var layout=MergeHistoricalManualLayout(await BuildLocalManualLayoutAsync(local,ct),currentInventory,ManualRecoveryMaterializer.RecoveryRelativePath(snapshot.PortableParent,snapshot.SaveFolderName).Replace('\\','/'));
                ReportTiming("LocalTreeReady",currentInventory.ItemCount,resumed.Inventory.ItemCount);
                var routeManifestVerified=previous is null||!ManualRecoveryRouteManifest.IsReference(previous.AppProperties.GetValueOrDefault("gshRecoveryPath"))||await ReadManualRecoveryPathAsync(previous,ct) is not null;
                if(IsCurrent(previous,snapshot,layout,currentInventory)&&routeManifestVerified){await CleanupManualRecoveryStagingAsync(structure,snapshot,previous!,ct);return new(null,layout.Fingerprint,true);}
                staging=resumed.Stage??await EnsureFolderByIdentityAsync(structure.SavesId,".Recuperación manual preparando",ManualStagingIdentity(snapshot),ManualRecoveryProperties("manual-recovery-staging",snapshot,"Preparing"),ct);
                await UploadTreeAsync(local,staging.Id,snapshot,previous,currentInventory,resumed.Inventory,ct,!routeManifestVerified);
                ReportTiming("IncrementalTreeUploaded",currentInventory.ItemCount,resumed.Inventory.ItemCount);
                var prepared=ManualRecoveryProperties("manual-recovery-staging",snapshot,"Prepared");prepared["gshRecoveryLayoutFingerprint"]=layout.Fingerprint;staging=await api.UpdateMetadataAsync(staging.Id,prepared,ct);
                ReportTiming("Prepared",currentInventory.ItemCount,resumed.Inventory.ItemCount);
                return new(staging.Id,layout.Fingerprint);
            }
            catch when(staging is not null)
            {
                try{var live=await api.GetAsync(staging.Id,CancellationToken.None);if(live is not null&&live.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-staging")await api.UpdateMetadataAsync(staging.Id,ManualRecoveryProperties("manual-recovery-staging",snapshot,"Failed"),CancellationToken.None);}catch{}
                throw;
            }
            finally{try{if(Directory.Exists(local))Directory.Delete(local,true);}catch{}}
        }
        finally{gate.Release();}
    }

    // Phase two is deliberately short: use the already verified staging tree, preserve every
    // canonical file/folder id in place, then remove only that exact staging revision.
    public async Task PromoteManualRecoveryAsync(ManualRecoverySnapshot snapshot,ManualRecoveryPreparation preparation,CancellationToken ct=default)
    {
        if(preparation.AlreadyCurrent)return;
        if(string.IsNullOrWhiteSpace(preparation.StagingId))throw new InvalidDataException("Falta el staging verificado de recuperación manual.");
        var gate=ManualRecoveryGates.GetOrAdd(snapshot.GameId,_=>new SemaphoreSlim(1,1));await gate.WaitAsync(ct);
        try
        {
            using var transferScope=(api as IGoogleDriveTransferScopeApi)?.EnterTransferScope(ManualTransferOperationId(snapshot),snapshot.GameId,"Recuperación manual");
            var structure=await ResolveStructureAfterNotFoundAsync(snapshot.GameId,true,ct)??throw new IOException("No se pudo resolver la estructura remota.");
            var staging=await api.GetAsync(preparation.StagingId,ct);
            // A concurrent caller may have promoted this exact revision between its Prepare and
            // Promote calls.  The canonical root then proves completion; do not turn that safe
            // idempotent result into an artificial error.
            if(staging is null&&await IsManualRecoveryCurrentAsync(snapshot.GameId,snapshot.CurrentPackageId??"",snapshot.PreviousPackageId,snapshot.PortablePath,ct))return;
            if(staging is null)throw new FileNotFoundException("Falta el staging verificado de recuperación manual.");
            if(!IsManagedManualStaging(staging)||StageRevision(staging)!=ManualStagingRevision(snapshot)||staging.AppProperties.GetValueOrDefault("gshStageState")!="Prepared")
            {
                if(await IsManualRecoveryCurrentAsync(snapshot.GameId,snapshot.CurrentPackageId??"",snapshot.PreviousPackageId,snapshot.PortablePath,ct))return;
                throw new InvalidDataException("El staging de recuperación manual no pertenece a esta operación durable.");
            }
            var local=Path.Combine(paths.TempDirectory,"manual-recovery-promote-"+Guid.NewGuid().ToString("N"));
            try
            {
                var current=await SingleAsync(structure.SavesId,Props("manual-recovery",snapshot.GameId),false,ct);
                await ManualRecoveryMaterializer.CreateAsync(snapshot,local,ct);
                var inventory=current is null?ManualRemoteInventory.Empty:await ReadRemoteManualInventoryAsync(current.Id,ct);
                var localLayout=await BuildLocalManualLayoutAsync(local,ct);
                var activeBase=ManualRecoveryMaterializer.RecoveryRelativePath(snapshot.PortableParent,snapshot.SaveFolderName).Replace('\\','/');
                var layout=MergeHistoricalManualLayout(localLayout,inventory,activeBase);
                if(layout.Fingerprint!=preparation.LayoutFingerprint)throw new InvalidDataException("El árbol local o histórico cambió después de preparar la recuperación manual.");
                var currentProps=ManualRecoveryProperties("manual-recovery",snapshot,"Completed");currentProps["gshCurrentPackage"]=snapshot.CurrentPackageId??"";currentProps["gshPreviousPackage"]=snapshot.PreviousPackageId??"";currentProps["gshRecoveryLayout"]="3";currentProps["gshRecoveryLayoutFingerprint"]=layout.Fingerprint;currentProps["gshCleanLayoutFingerprint"]=layout.Fingerprint;currentProps["gshCleanLayoutVersion"]="2";
                if(current is null)await api.MoveAsync(staging.Id,structure.SavesId,"Recuperación manual",currentProps,ct);
                else
                {
                    await VerifyHistoricalManualContentAsync(inventory,localLayout,activeBase,ct);
                    await PromoteManualRecoveryInPlaceAsync(current,staging,currentProps,layout,local,!string.IsNullOrWhiteSpace(snapshot.PreviousPackageId),ct);
                    await CleanupManualRecoveryStagingAsync(structure,snapshot,current,ct);
                }
            }
            finally{try{if(Directory.Exists(local))Directory.Delete(local,true);}catch{}}
        }
        finally{gate.Release();}
    }

    public async Task AbortManualRecoveryPreparationAsync(ManualRecoverySnapshot snapshot,ManualRecoveryPreparation preparation,CancellationToken ct=default)
    {
        if(string.IsNullOrWhiteSpace(preparation.StagingId)||preparation.AlreadyCurrent)return;
        var gate=ManualRecoveryGates.GetOrAdd(snapshot.GameId,_=>new SemaphoreSlim(1,1));await gate.WaitAsync(ct);
        try
        {
            var stage=await api.GetAsync(preparation.StagingId,ct);if(stage is null)return;
            if(!IsManagedManualStaging(stage)||StageRevision(stage)!=ManualStagingRevision(snapshot))throw new InvalidDataException("El staging pendiente no pertenece a esta operación; se conserva.");
            await DeleteTreeAsync(stage.Id,ct);
        }
        finally{gate.Release();}
    }

    public async Task<bool> IsManualRecoveryCurrentAsync(Guid gameId,string currentPackageId,string? previousPackageId,string? portablePath=null,CancellationToken ct=default)
    {
        var structure=await ResolveStructureAfterNotFoundAsync(gameId,false,ct);if(structure is null){logger?.LogInformation("T3DIAG current probe. Game={Game}; Result=no-remote-structure",gameId);return false;}
        var current=await SingleAsync(structure.SavesId,Props("manual-recovery",gameId),false,ct);
        if(current is null)logger?.LogInformation("T3DIAG current probe. Game={Game}; Result=no-canonical-root",gameId);
        if(current is null||current.AppProperties.GetValueOrDefault("gshStageState") is not (null or "Completed")
           ||current.AppProperties.GetValueOrDefault("gshCurrentPackage")!=currentPackageId
           ||current.AppProperties.GetValueOrDefault("gshPreviousPackage")!=(previousPackageId??"")
           ||current.AppProperties.GetValueOrDefault("gshRecoveryPath")!=ManualRecoveryRouteManifest.Reference(portablePath)
           ||current.AppProperties.GetValueOrDefault("gshRecoveryLayout")!="3")
        {
            if(current is not null)logger?.LogInformation("T3DIAG current probe. Game={Game}; Result=metadata-mismatch; Root={Root}; Stage={Stage}; CurrentMatch={CurrentMatch}; PreviousMatch={PreviousMatch}; PathMatch={PathMatch}; StoredPath={StoredPath}; DesiredPath={DesiredPath}; Layout={Layout}",gameId,current.Id,current.AppProperties.GetValueOrDefault("gshStageState"),current.AppProperties.GetValueOrDefault("gshCurrentPackage")==currentPackageId,current.AppProperties.GetValueOrDefault("gshPreviousPackage")== (previousPackageId??""),current.AppProperties.GetValueOrDefault("gshRecoveryPath")==ManualRecoveryRouteManifest.Reference(portablePath),current.AppProperties.GetValueOrDefault("gshRecoveryPath"),portablePath,current.AppProperties.GetValueOrDefault("gshRecoveryLayout"));
            return false;
        }
        if(ManualRecoveryRouteManifest.IsReference(current.AppProperties.GetValueOrDefault("gshRecoveryPath"))&&await ReadManualRecoveryPathAsync(current,ct)!=portablePath)return false;
        var fingerprint=current.AppProperties.GetValueOrDefault("gshRecoveryLayoutFingerprint");
        if(string.IsNullOrWhiteSpace(fingerprint)||current.AppProperties.ContainsKey("gshPendingObsoleteCleanup")){logger?.LogInformation("T3DIAG current probe. Game={Game}; Result=missing-fingerprint-or-pending-cleanup; Root={Root}; PendingCleanup={PendingCleanup}",gameId,current.Id,current.AppProperties.GetValueOrDefault("gshPendingObsoleteCleanup"));return false;}
        if(current.AppProperties.GetValueOrDefault("gshCleanLayoutFingerprint")!=fingerprint||current.AppProperties.GetValueOrDefault("gshCleanLayoutVersion")!="2")
        {
            var inventory=await ReadRemoteManualInventoryAsync(current.Id,ct);
            logger?.LogInformation("T3DIAG current layout. Game={Game}; Root={Root}; Expected={Expected}; Actual={Actual}; Items={Items}; Files={Files}; Folders={Folders}; CleanVersion={CleanVersion}",gameId,current.Id,fingerprint,inventory.Layout?.Fingerprint,inventory.ItemCount,inventory.Files.Count,inventory.Folders.Count,current.AppProperties.GetValueOrDefault("gshCleanLayoutVersion"));
            if(inventory.Layout?.Fingerprint!=fingerprint||inventory.ItemCount!=inventory.Files.Count+inventory.Folders.Count)return false;
            var attested=new Dictionary<string,string>(current.AppProperties){["gshCleanLayoutFingerprint"]=fingerprint,["gshCleanLayoutVersion"]="2"};
            await api.UpdateMetadataAsync(current.Id,attested,ct);
        }
        var stages=(await api.ListAsync(structure.SavesId,ManualStagingQuery(gameId),ct)).Where(IsManagedManualStaging).ToArray();
        logger?.LogInformation("T3DIAG current probe. Game={Game}; Result={Result}; Root={Root}; Stages={Stages}",gameId,stages.Length==0?"current":"staging-remains",current.Id,string.Join(",",stages.Select(stage=>$"{stage.Id}:{StageRevision(stage)}:{stage.AppProperties.GetValueOrDefault("gshStageState")}")));
        return stages.Length==0;
    }
    public async Task<string?> ReadManualRecoveryPortablePathAsync(Guid gameId,Guid saveSetId,string currentPackageId,CancellationToken ct=default)
    {
        var structure=await ResolveStructureAfterNotFoundAsync(gameId,false,ct);if(structure is null)return null;
        var current=await SingleAsync(structure.SavesId,Props("manual-recovery",gameId),false,ct);
        if(current is null||!IsManagedManualRecovery(current)||current.AppProperties.GetValueOrDefault("gshSaveSet")!=saveSetId.ToString("N")
           ||current.AppProperties.GetValueOrDefault("gshStageState")!="Completed"
           ||current.AppProperties.GetValueOrDefault("gshCurrentPackage")!=currentPackageId
           ||current.AppProperties.GetValueOrDefault("gshRecoveryLayout")!="3"
           ||string.IsNullOrWhiteSpace(current.AppProperties.GetValueOrDefault("gshRecoveryLayoutFingerprint")))return null;
        var value=await ReadManualRecoveryPathAsync(current,ct);
        return PortableSavePath.IsSafe(value)?value:null;
    }
    private async Task<string?> ReadManualRecoveryPathAsync(GoogleDriveItem root,CancellationToken ct)
    {
        var reference=root.AppProperties.GetValueOrDefault("gshRecoveryPath");
        if(!ManualRecoveryRouteManifest.IsReference(reference))return reference;
        var documents=(await api.ListAsync(root.Id,new Dictionary<string,string>(),ct))
            .Where(item=>item.Name.Equals(ManualRecoveryRouteManifest.FileName,StringComparison.OrdinalIgnoreCase)).ToArray();
        if(documents.Length!=1)return null;
        var document=documents[0];var hash=document.AppProperties.GetValueOrDefault("gshSha256");
        if(document.Trashed||document.MimeType==FolderMime||document.Size is null or >1048576
            ||document.AppProperties.GetValueOrDefault("gshType")!="manual-recovery-file"
            ||document.AppProperties.GetValueOrDefault("gshGame")!=root.AppProperties.GetValueOrDefault("gshGame")
            ||!ManualRelativeMatches(document,ManualRecoveryRouteManifest.FileName)||!IsSha256(hash))return null;
        var bytes=await api.DownloadAsync(document.Id,ct);
        if(bytes.LongLength!=document.Size||!Convert.ToHexString(SHA256.HashData(bytes)).Equals(hash,StringComparison.OrdinalIgnoreCase))return null;
        return ManualRecoveryRouteManifest.Read(bytes,root);
    }
    // Route-only T3: reuse the verified manual payload through Drive server copies.
    // No immutable package is opened, and the canonical root changes only after staging.
    public async Task<bool> TryRepathManualRecoveryAsync(ManualRecoveryRoute route,CancellationToken ct=default)
    {
        if(api is not IGoogleDriveContentCopyApi copier){logger?.LogInformation("T3DIAG route skip. Game={Game}; Reason=copy-api-unavailable",route.GameId);return false;}
        var gate=ManualRecoveryGates.GetOrAdd(route.GameId,_=>new SemaphoreSlim(1,1));await gate.WaitAsync(ct);
        try
        {
            var structure=await ResolveStructureAfterNotFoundAsync(route.GameId,false,ct);if(structure is null){logger?.LogInformation("T3DIAG route skip. Game={Game}; Reason=no-remote-structure",route.GameId);return false;}
            var current=await SingleAsync(structure.SavesId,Props("manual-recovery",route.GameId),false,ct);
            if(current is null||!IsManagedManualRecovery(current)||current.AppProperties.GetValueOrDefault("gshStageState") is not (null or "Completed" or "Promoting")
               ||current.AppProperties.GetValueOrDefault("gshCurrentPackage")!=route.CurrentPackageId
               ||current.AppProperties.GetValueOrDefault("gshPreviousPackage")!=(route.PreviousPackageId??"")){logger?.LogInformation("T3DIAG route skip. Game={Game}; Reason=root-or-package-mismatch; Root={Root}; Stage={Stage}; StoredCurrent={StoredCurrent}; DesiredCurrent={DesiredCurrent}; StoredPrevious={StoredPrevious}; DesiredPrevious={DesiredPrevious}",route.GameId,current?.Id,current?.AppProperties.GetValueOrDefault("gshStageState"),current?.AppProperties.GetValueOrDefault("gshCurrentPackage"),route.CurrentPackageId,current?.AppProperties.GetValueOrDefault("gshPreviousPackage"),route.PreviousPackageId);return false;}
            var resuming=current.AppProperties.GetValueOrDefault("gshStageState")=="Promoting";
            logger?.LogInformation("T3DIAG route begin. Game={Game}; Root={Root}; Resuming={Resuming}; StoredPath={StoredPath}; DesiredPath={DesiredPath}; Layout={Layout}; CleanVersion={CleanVersion}",route.GameId,current.Id,resuming,current.AppProperties.GetValueOrDefault("gshRecoveryPath"),route.PortablePath,current.AppProperties.GetValueOrDefault("gshRecoveryLayout"),current.AppProperties.GetValueOrDefault("gshCleanLayoutVersion"));
            if(!resuming&&current.AppProperties.GetValueOrDefault("gshRecoveryPath")==ManualRecoveryRouteManifest.Reference(route.PortablePath)&&await ReadManualRecoveryPathAsync(current,ct)==route.PortablePath&&current.AppProperties.GetValueOrDefault("gshRecoveryLayout")=="3")
            {
                var clean=current.AppProperties.GetValueOrDefault("gshCleanLayoutFingerprint")==current.AppProperties.GetValueOrDefault("gshRecoveryLayoutFingerprint")
                    &&current.AppProperties.GetValueOrDefault("gshCleanLayoutVersion")=="2"
                    &&!current.AppProperties.ContainsKey("gshPendingObsoleteCleanup");
                if(!clean){logger?.LogInformation("T3DIAG route completed-root audit. Game={Game}; Root={Root}",route.GameId,current.Id);await ReconcileCompletedManualRecoveryAsync(current,route,ct);}
                var stages=await api.ListAsync(structure.SavesId,ManualStagingQuery(route.GameId),ct);
                logger?.LogInformation("T3DIAG route completed-root. Game={Game}; Root={Root}; CleanBefore={Clean}; StageCount={StageCount}",route.GameId,current.Id,clean,stages.Count);
                if(stages.Count==0)return !clean;
                var cleanupSnapshot=new ManualRecoverySnapshot(route.GameId,route.SaveSetId,route.GameName,"",null,route.SaveFolderName,route.PortableParent,route.ResolvedParent,route.Readme,route.CurrentPackageId,route.PreviousPackageId,PortablePath:route.PortablePath);
                await CleanupManualRecoveryStagingAsync(structure,cleanupSnapshot,current,ct);return true;
            }
            var oldPath=await ReadManualRecoveryPathAsync(current,ct);
            if(string.IsNullOrWhiteSpace(oldPath)||oldPath.LastIndexOf('\\')<1){logger?.LogInformation("T3DIAG route skip. Game={Game}; Reason=invalid-stored-path; Path={Path}",route.GameId,oldPath);return false;}
            var oldFolder=oldPath[(oldPath.LastIndexOf('\\')+1)..];var oldParent=oldPath[..oldPath.LastIndexOf('\\')];
            var oldBase=ManualRecoveryMaterializer.RecoveryRelativePath(oldParent,oldFolder).Replace('\\','/');
            var newBase=ManualRecoveryMaterializer.RecoveryRelativePath(route.PortableParent,route.SaveFolderName).Replace('\\','/');
            var inventory=await ReadRemoteManualInventoryAsync(current.Id,ct);
            logger?.LogInformation("T3DIAG route inventory. Game={Game}; OldBase={OldBase}; NewBase={NewBase}; Items={Items}; Files={Files}; Folders={Folders}; StoredFingerprint={StoredFingerprint}; ActualFingerprint={ActualFingerprint}",route.GameId,oldBase,newBase,inventory.ItemCount,inventory.Files.Count,inventory.Folders.Count,current.AppProperties.GetValueOrDefault("gshRecoveryLayoutFingerprint"),inventory.Layout?.Fingerprint);
            if(inventory.Layout is null||!resuming&&inventory.Layout.Fingerprint!=current.AppProperties.GetValueOrDefault("gshRecoveryLayoutFingerprint")){logger?.LogInformation("T3DIAG route skip. Game={Game}; Reason=invalid-or-diverged-old-layout",route.GameId);return false;}
            if(!resuming&&(!inventory.Folders.ContainsKey(oldBase)
               ||route.PreviousPackageId is not null&&!inventory.Folders.ContainsKey("Anterior/"+oldBase))){logger?.LogInformation("T3DIAG route skip. Game={Game}; Reason=old-or-previous-base-missing; OldBasePresent={OldBasePresent}; PreviousBasePresent={PreviousBasePresent}",route.GameId,inventory.Folders.ContainsKey(oldBase),inventory.Folders.ContainsKey("Anterior/"+oldBase));return false;}
            static bool IsDocument(string relative)=>relative is "LEEME - Recuperación manual.txt" or "Abrir ubicación de restauración.lnk" or ManualRecoveryRouteManifest.FileName;
            static string? Remap(string relative,string oldBase,string newBase,bool resuming)
            {
                var previous=relative.StartsWith("Anterior/",StringComparison.OrdinalIgnoreCase);
                var content=previous?relative["Anterior/".Length..]:relative;
                if(resuming&&(content.Equals(newBase,StringComparison.OrdinalIgnoreCase)||content.StartsWith(newBase+"/",StringComparison.OrdinalIgnoreCase)))return relative;
                if(!content.Equals(oldBase,StringComparison.OrdinalIgnoreCase)&&!content.StartsWith(oldBase+"/",StringComparison.OrdinalIgnoreCase))return null;
                return (previous?"Anterior/":"")+newBase+content[oldBase.Length..];
            }
            var mapped=new List<(string Source,string Destination,GoogleDriveItem Item,string Hash)>();
            var folders=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddFolder(string relative)
            {
                for(var part=relative;!string.IsNullOrEmpty(part);part=Path.GetDirectoryName(part)?.Replace('\\','/'))folders.Add(part);
            }
            foreach(var (relative,item) in inventory.Files)
            {
                if(IsDocument(relative))continue;
                var destination=Remap(relative,oldBase,newBase,resuming);var hash=item.AppProperties.GetValueOrDefault("gshSha256");
                if(destination is null||!IsSha256(hash)||item.Size is null||string.IsNullOrWhiteSpace(item.Md5Checksum))return false;
                mapped.Add((relative,destination,item,hash!));AddFolder(Path.GetDirectoryName(destination)?.Replace('\\','/')??"");
            }
            foreach(var relative in inventory.Folders.Keys)
            {
                var destination=Remap(relative,oldBase,newBase,resuming);
                if(destination is not null)AddFolder(destination);
                else if(!oldBase.StartsWith(relative+"/",StringComparison.OrdinalIgnoreCase)
                    &&!("Anterior/"+oldBase).StartsWith(relative+"/",StringComparison.OrdinalIgnoreCase)
                    &&(!resuming||!newBase.StartsWith(relative+"/",StringComparison.OrdinalIgnoreCase)
                        &&!("Anterior/"+newBase).StartsWith(relative+"/",StringComparison.OrdinalIgnoreCase))
                    &&relative!="Anterior")return false;
            }
            AddFolder(newBase);if(route.PreviousPackageId is not null)AddFolder("Anterior/"+newBase);
            var documents=Path.Combine(paths.TempDirectory,"manual-route-docs-"+Guid.NewGuid().ToString("N"));
            var snapshot=new ManualRecoverySnapshot(route.GameId,route.SaveSetId,route.GameName,"",null,route.SaveFolderName,route.PortableParent,route.ResolvedParent,route.Readme,route.CurrentPackageId,route.PreviousPackageId,PortablePath:route.PortablePath);
            try
            {
                await ManualRecoveryMaterializer.CreateDocumentsAsync(documents,route.Readme,route.PortableParent,ct);
                await ManualRecoveryRouteManifest.WriteAsync(snapshot,documents,ct);
                var expectedEntries=new List<string>(folders.Select(value=>"D|"+value));
                expectedEntries.AddRange(mapped.Select(value=>ManualLayoutFileEntry(value.Destination,value.Hash)));
                var documentFiles=Directory.EnumerateFiles(documents).ToArray();
                var documentHashes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                foreach(var file in documentFiles){var hash=Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(file,ct)));var name=Path.GetFileName(file);documentHashes[name]=hash;expectedEntries.Add(ManualLayoutFileEntry(name,hash));}
                var expected=ManualRecoveryLayout.Create(expectedEntries);
                var operationItems=await api.ListAsync(null,new Dictionary<string,string>{{"gshGame",route.GameId.ToString("N")}},ct);
                var resumed=await ReconcileManualRecoveryStagingAsync(structure,snapshot,current,inventory,operationItems,ct);
                if(resuming&&resumed.Stage is null)return false;
                var staging=resumed.Stage??await EnsureFolderByIdentityAsync(structure.SavesId,".Recuperación manual preparando",ManualStagingIdentity(snapshot),ManualRecoveryProperties("manual-recovery-staging",snapshot,"Preparing"),ct);
                var stageInventory=resumed.Stage is null?ManualRemoteInventory.Empty:resumed.Inventory;
                var stageFolders=new Dictionary<string,GoogleDriveItem>(StringComparer.OrdinalIgnoreCase);
                foreach(var relative in folders.OrderBy(value=>value.Count(character=>character=='/')).ThenBy(value=>value,StringComparer.OrdinalIgnoreCase))
                {
                    if(stageInventory.Folders.TryGetValue(relative,out var existing)){stageFolders[relative]=existing;continue;}
                    var parentRelative=Path.GetDirectoryName(relative)?.Replace('\\','/');var parent=string.IsNullOrEmpty(parentRelative)?staging.Id:stageFolders[parentRelative].Id;
                    stageFolders[relative]=await GetOrCreateManualFolderAsync(parent,Path.GetFileName(relative),relative,snapshot,ct);
                }
                foreach(var (source,destination,item,hash) in mapped.Where(value=>!value.Source.Equals(value.Destination,StringComparison.OrdinalIgnoreCase)))
                {
                    if(stageInventory.Files.TryGetValue(destination,out var existing))
                    {
                        if(existing.AppProperties.GetValueOrDefault("gshSha256")!=hash||existing.Size!=item.Size||!string.Equals(existing.Md5Checksum,item.Md5Checksum,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("El staging de ruta no coincide con el archivo anterior verificado.");
                        continue;
                    }
                    var parent=stageFolders[Path.GetDirectoryName(destination)!.Replace('\\','/')].Id;
                    var properties=new Dictionary<string,string>(item.AppProperties){["gshRelative"]=ManualRelativeProperty(destination),["gshContentIdentity"]=ManualContentIdentity(snapshot,destination,hash)};
                    var copied=await copier.CopyAsync(item.Id,parent,Path.GetFileName(destination),properties,ct);
                    if(copied.Size!=item.Size||!string.Equals(copied.Md5Checksum,item.Md5Checksum,StringComparison.OrdinalIgnoreCase)||copied.AppProperties.GetValueOrDefault("gshSha256")!=hash)
                        throw new InvalidDataException("Drive no confirmó la copia de servidor de la partida anterior.");
                }
                foreach(var file in documentFiles)
                {
                    var name=Path.GetFileName(file);var hash=documentHashes[name];
                    if(inventory.Files.TryGetValue(name,out var existingCurrent)&&existingCurrent.AppProperties.GetValueOrDefault("gshSha256")==hash)continue;
                    if(stageInventory.Files.TryGetValue(name,out var existingStage))
                    {
                        if(existingStage.AppProperties.GetValueOrDefault("gshSha256")!=hash)
                        {
                            await api.UpdateContentAsync(existingStage.Id,await File.ReadAllBytesAsync(file,ct),"application/octet-stream",existingStage.ETag,ct);
                            var revised=new Dictionary<string,string>(existingStage.AppProperties){["gshSha256"]=hash,["gshContentIdentity"]=ManualContentIdentity(snapshot,name,hash)};
                            await api.UpdateMetadataAsync(existingStage.Id,revised,ct);
                        }
                        continue;
                    }
                    var properties=new Dictionary<string,string>{{"gshType","manual-recovery-file"},{"gshGame",route.GameId.ToString("N")},{"gshRelative",ManualRelativeProperty(name)},{"gshSha256",hash},{"gshContentIdentity",ManualContentIdentity(snapshot,name,hash)}};
                    await api.UploadAsync(new(ManualFileOperationId(snapshot,name,hash),staging.Id,name,file,"application/octet-stream",properties),ct);
                }
                var prepared=ManualRecoveryProperties("manual-recovery-staging",snapshot,"Prepared");prepared["gshRecoveryLayoutFingerprint"]=expected.Fingerprint;
                await api.UpdateMetadataAsync(staging.Id,prepared,ct);
                var currentProps=ManualRecoveryProperties("manual-recovery",snapshot,"Completed");currentProps["gshCurrentPackage"]=route.CurrentPackageId;currentProps["gshPreviousPackage"]=route.PreviousPackageId??"";currentProps["gshRecoveryLayout"]="3";currentProps["gshRecoveryLayoutFingerprint"]=expected.Fingerprint;currentProps["gshCleanLayoutFingerprint"]=expected.Fingerprint;currentProps["gshCleanLayoutVersion"]="2";
                await PromoteManualRecoveryInPlaceAsync(current,staging,currentProps,expected,documents,false,ct,true);
                return true;
            }
            finally{try{if(Directory.Exists(documents))Directory.Delete(documents,true);}catch{}}
        }
        finally{gate.Release();}
    }

    private async Task DeleteTreeAsync(string id,CancellationToken ct){foreach(var child in await api.ListAsync(id,new Dictionary<string,string>(),ct))if(child.MimeType==FolderMime)await DeleteTreeAsync(child.Id,ct);else await api.DeleteAsync(child.Id,ct);await api.DeleteAsync(id,ct);}

    private async Task<ManualStagingResolution> ReconcileManualRecoveryStagingAsync(Structure structure,ManualRecoverySnapshot snapshot,GoogleDriveItem? current,ManualRemoteInventory currentInventory,IReadOnlyList<GoogleDriveItem> operationItems,CancellationToken ct)
    {
        var stages=operationItems.Where(value=>value.Parents.Contains(structure.SavesId)&&IsManagedManualStaging(value)).ToArray();var revision=ManualStagingRevision(snapshot);var matching=stages.Where(value=>StageRevision(value)==revision).ToArray();
        var inventories=(await Task.WhenAll(stages.Select(async stage=>(stage.Id,Inventory:CanUseFlatManualInventory(stage)?BuildRemoteManualInventory(stage.Id,operationItems):await ReadRemoteManualInventoryAsync(stage.Id,ct))))).ToDictionary(value=>value.Id,value=>value.Inventory,StringComparer.Ordinal);
        foreach(var stage in stages.Where(value=>StageRevision(value)!=revision))
        {
            if(IsActiveForeignStage(stage,snapshot))throw new InvalidDataException("Otra recuperación manual está activa para este juego; no se crearán staging competidores.");
            if(!await IsSafeManualRecoveryResidueAsync(structure,stage,inventories[stage.Id],current,currentInventory,snapshot,ct))throw new InvalidDataException("Existe una recuperación manual pendiente con contenido no demostrablemente redundante; requiere atención.");
            await VerifyManualStagingContentAsync(stage,inventories[stage.Id],snapshot.GameId,ct);
            await DeleteInventoryTreeAsync(stage.Id,inventories[stage.Id],ct);
        }
        return await ResolveMatchingManualStagingAsync(matching,inventories,ct);
    }

    private async Task CleanupManualRecoveryStagingAsync(Structure structure,ManualRecoverySnapshot snapshot,GoogleDriveItem current,CancellationToken ct)
    {
        var stages=(await api.ListAsync(structure.SavesId,ManualStagingQuery(snapshot.GameId),ct)).Where(IsManagedManualStaging).ToArray();
        logger?.LogInformation("T3DIAG stage cleanup probe. Game={Game}; CurrentRoot={CurrentRoot}; StageCount={StageCount}; ExpectedRevision={ExpectedRevision}",snapshot.GameId,current.Id,stages.Length,ManualStagingRevision(snapshot));
        if(stages.Length==0)return;
        var currentInventory=await ReadRemoteManualInventoryAsync(current.Id,ct);
        foreach(var stage in stages)
        {
            logger?.LogInformation("T3DIAG stage identity. Game={Game}; StageId={StageId}; Revision={Revision}; Operation={Operation}; State={State}; Device={Device}; CandidatePackage={CandidatePackage}; BaseCommit={BaseCommit}",snapshot.GameId,stage.Id,StageRevision(stage),stage.AppProperties.GetValueOrDefault("gshOperation"),stage.AppProperties.GetValueOrDefault("gshStageState"),stage.AppProperties.GetValueOrDefault("gshDevice"),stage.AppProperties.GetValueOrDefault("gshCandidatePackage"),stage.AppProperties.GetValueOrDefault("gshBaseCommit"));
            if(IsActiveForeignStage(stage,snapshot))throw new InvalidDataException("Otra recuperación manual sigue activa; no se declarará la sincronización terminada.");
            var stagedInventory=await ReadRemoteManualInventoryAsync(stage.Id,ct);
            var safe=await IsSafeManualRecoveryResidueAsync(structure,stage,stagedInventory,current,currentInventory,snapshot,ct);
            logger?.LogInformation("T3DIAG stage coverage. Game={Game}; StageId={StageId}; Safe={Safe}; Items={Items}; Files={Files}; Folders={Folders}; LayoutValid={LayoutValid}",snapshot.GameId,stage.Id,safe,stagedInventory.ItemCount,stagedInventory.Files.Count,stagedInventory.Folders.Count,stagedInventory.Layout is not null);
            if(!safe)throw new InvalidDataException("Quedó un staging de recuperación manual con contenido no demostrablemente redundante; requiere atención.");
            await VerifyManualStagingContentAsync(stage,stagedInventory,snapshot.GameId,ct);
            await DeleteInventoryTreeAsync(stage.Id,stagedInventory,ct);
            logger?.LogInformation("T3DIAG stage cleanup completed. Game={Game}; StageId={StageId}",snapshot.GameId,stage.Id);
        }
    }

    private async Task DeleteInventoryTreeAsync(string root,ManualRemoteInventory inventory,CancellationToken ct)
    {
        if(inventory.ItemCount!=inventory.Files.Count+inventory.Folders.Count)throw new InvalidDataException("El staging contiene elementos que no pertenecen al inventario verificado.");
        async Task DeleteVerifiedAsync(GoogleDriveItem item,CancellationToken token)
        {
            var live=await api.GetAsync(item.Id,token);
            if(live is null)return;
            if(live.ETag!=item.ETag||live.Name!=item.Name||live.AppProperties.GetValueOrDefault("gshRelative")!=item.AppProperties.GetValueOrDefault("gshRelative"))
                throw new InvalidDataException("El staging cambió durante la limpieza; se conserva.");
            if(item.MimeType==FolderMime&&(await api.ListAsync(item.Id,new Dictionary<string,string>(),token)).Count!=0)
                throw new InvalidDataException("La carpeta de staging recibió contenido nuevo; se conserva.");
            await api.DeleteAsync(item.Id,token);
        }
        await Parallel.ForEachAsync(inventory.Files.Values.DistinctBy(value=>value.Id),new ParallelOptions{CancellationToken=ct,MaxDegreeOfParallelism=api is GoogleDriveApiClient?ManualRecoveryFileParallelism:1},async(item,token)=>await DeleteVerifiedAsync(item,token));
        foreach(var group in inventory.Folders.GroupBy(value=>value.Key.Count(character=>character=='/')).OrderByDescending(value=>value.Key))
            await Parallel.ForEachAsync(group.Select(value=>value.Value).DistinctBy(value=>value.Id),new ParallelOptions{CancellationToken=ct,MaxDegreeOfParallelism=api is GoogleDriveApiClient?ManualRecoveryFileParallelism:1},async(item,token)=>await DeleteVerifiedAsync(item,token));
        if((await api.ListAsync(root,new Dictionary<string,string>(),ct)).Count!=0)throw new InvalidDataException("El staging contiene elementos nuevos; se conserva.");
        await api.DeleteAsync(root,ct);
    }

    private async Task VerifyManualStagingContentAsync(GoogleDriveItem stage,ManualRemoteInventory inventory,Guid gameId,CancellationToken ct)
    {
        if(inventory.ItemCount!=inventory.Files.Count+inventory.Folders.Count||stage.AppProperties.GetValueOrDefault("gshGame")!=gameId.ToString("N")
           ||inventory.Files.Values.Concat(inventory.Folders.Values).Any(item=>item.AppProperties.GetValueOrDefault("gshGame")!=gameId.ToString("N")))
            throw new InvalidDataException("El staging contiene elementos ajenos o ambiguos; se conserva.");
        foreach(var item in inventory.Files.Values)
        {
            var hash=item.AppProperties.GetValueOrDefault("gshSha256");
            if(!IsSha256(hash)||!Convert.ToHexString(SHA256.HashData(await api.DownloadAsync(item.Id,ct))).Equals(hash,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Un archivo de staging no coincide con su contenido verificado; se conserva.");
        }
    }

    private async Task<ManualStagingResolution> ResolveMatchingManualStagingAsync(IReadOnlyList<GoogleDriveItem> stages,IReadOnlyDictionary<string,ManualRemoteInventory> inventories,CancellationToken ct)
    {
        if(stages.Count==0)return new(null,ManualRemoteInventory.Empty);
        if(stages.Count==1)return new(stages[0],inventories[stages[0].Id]);
        var inspected=stages.Select(stage=>(Item:stage,Children:inventories[stage.Id].ItemCount)).ToArray();var nonEmpty=inspected.Where(value=>value.Children>0).ToArray();
        if(nonEmpty.Length>1)throw new InvalidDataException("Hay varios staging de la misma recuperación con contenido; no se elegirá por nombre ni fecha.");
        var canonical=(nonEmpty.Length==1?nonEmpty[0]:inspected.OrderBy(value=>value.Item.Id,StringComparer.Ordinal).First()).Item;
        foreach(var duplicate in inspected.Where(value=>value.Item.Id!=canonical.Id&&value.Children==0))await api.DeleteAsync(duplicate.Item.Id,ct);
        if(inspected.Any(value=>value.Item.Id!=canonical.Id&&value.Children>0))throw new InvalidDataException("Hay staging duplicados con contenido; requiere atención.");
        return new(canonical,inventories[canonical.Id]);
    }

    private async Task<bool> IsSafeManualRecoveryResidueAsync(Structure structure,GoogleDriveItem stage,ManualRemoteInventory stagedInventory,GoogleDriveItem? current,ManualRemoteInventory currentInventory,ManualRecoverySnapshot snapshot,CancellationToken ct)
    {
        var completedSameRevision=StageRevision(stage)==ManualStagingRevision(snapshot)&&IsCurrent(current,snapshot);var staged=stagedInventory.Files;
        // ReconcileManualRecoveryStagingAsync has already rejected an active stage owned by
        // another device. An empty Preparing stage from this device contains no recovery data;
        // after a crash it is only an abandoned intent and must not block every later revision.
        if(staged.Count==0){var emptySafe=!IsActiveForeignStage(stage,snapshot)||completedSameRevision;logger?.LogInformation("T3DIAG stage coverage route. Game={Game}; StageId={StageId}; Route=empty-stage; Safe={Safe}",snapshot.GameId,stage.Id,emptySafe);return emptySafe;}
        if(current is null||!IsManagedManualRecovery(current)||string.IsNullOrWhiteSpace(current.AppProperties.GetValueOrDefault("gshCurrentPackage"))){logger?.LogInformation("T3DIAG stage coverage route. Game={Game}; StageId={StageId}; Route=no-verified-current",snapshot.GameId,stage.Id);return false;}
        var final=currentInventory.Files;
        var legacyPaths=staged.ToDictionary(entry=>entry.Value.AppProperties.GetValueOrDefault("gshRelative") is string declared&&!declared.StartsWith("sha256:",StringComparison.OrdinalIgnoreCase)?declared:entry.Key,entry=>entry.Value,StringComparer.OrdinalIgnoreCase);
        if(ContentsCoveredBy(legacyPaths,final)){var directSafe=!IsActiveMarkedStage(stage)||completedSameRevision;logger?.LogInformation("T3DIAG stage coverage route. Game={Game}; StageId={StageId}; Route=current-tree; Safe={Safe}",snapshot.GameId,stage.Id,directSafe);return directSafe;}
        if(IsActiveMarkedStage(stage)){logger?.LogInformation("T3DIAG stage coverage route. Game={Game}; StageId={StageId}; Route=active-preparing-not-covered",snapshot.GameId,stage.Id);return false;}
        logger?.LogInformation("T3DIAG stage coverage route. Game={Game}; StageId={StageId}; Route=verified-packages; StagedFiles={StagedFiles}",snapshot.GameId,stage.Id,staged.Count);
        var packages=await VerifiedPackageEntriesAsync(structure,snapshot.GameId,ct);var packageCovered=staged.All(entry=>
        {
            // Older interrupted staging could be flat while its declared path described the
            // verified package hierarchy. It is never accepted as a valid layout; only exact
            // package evidence permits removing that obsolete residue.
            var declared=entry.Value.AppProperties.GetValueOrDefault("gshRelative");
            var relative=declared is not null&&!declared.StartsWith("sha256:",StringComparison.OrdinalIgnoreCase)?declared:entry.Key;
            var hash=entry.Value.AppProperties.GetValueOrDefault("gshSha256")??"";
            return packages.Contains((relative,hash))||packages.Any(value=>value.Hash.Equals(hash,StringComparison.OrdinalIgnoreCase)&&RelativeEndsWith(relative,value.Relative));
        });
        logger?.LogInformation("T3DIAG stage coverage route. Game={Game}; StageId={StageId}; Route=verified-packages-result; Safe={Safe}; PackageEntries={PackageEntries}",snapshot.GameId,stage.Id,packageCovered,packages.Count);
        return packageCovered;
    }

    private static bool ContentsCoveredBy(IReadOnlyDictionary<string,GoogleDriveItem> staged,IReadOnlyDictionary<string,GoogleDriveItem> final)=>staged.All(pair=>final.Any(candidate=>candidate.Value.AppProperties.GetValueOrDefault("gshSha256")==pair.Value.AppProperties.GetValueOrDefault("gshSha256")&&(candidate.Key.Equals(pair.Key,StringComparison.OrdinalIgnoreCase)||candidate.Key.Equals("Anterior/"+pair.Key,StringComparison.OrdinalIgnoreCase)||pair.Key.Equals("Anterior/"+candidate.Key,StringComparison.OrdinalIgnoreCase))));
    private static bool RelativeEndsWith(string stageRelative,string packageRelative)=>stageRelative.EndsWith("/"+packageRelative,StringComparison.OrdinalIgnoreCase)||stageRelative.Equals(packageRelative,StringComparison.OrdinalIgnoreCase)||stageRelative.EndsWith("/Anterior/"+packageRelative,StringComparison.OrdinalIgnoreCase);

    private async Task<HashSet<(string Relative,string Hash)>> VerifiedPackageEntriesAsync(Structure structure,Guid gameId,CancellationToken ct)
    {
        var result=new HashSet<(string Relative,string Hash)>();var files=(await api.ListAsync(structure.DataId,new Dictionary<string,string>(),ct)).Concat(await api.ListAsync(structure.RecoveryId,new Dictionary<string,string>(),ct)).Where(value=>value.AppProperties.GetValueOrDefault("gshGame")==gameId.ToString("N")&&value.AppProperties.GetValueOrDefault("gshType") is "package" or "orphan-package").ToArray();
        foreach(var item in files)
        {
            var temp=Path.Combine(paths.TempDirectory,"manual-stage-verify-"+item.Id+".gshpack");try{Directory.CreateDirectory(paths.TempDirectory);await File.WriteAllBytesAsync(temp,await api.DownloadAsync(item.Id,ct),ct);var validation=await codec.ValidateAsync(temp,gameId,null,ct);foreach(var entry in validation.Manifest.Entries.Where(value=>!value.IsDirectory))result.Add((entry.RelativePath.Replace('\\','/'),entry.Sha256));}finally{try{File.Delete(temp);}catch{}}
        }
        return result;
    }

    private async Task PromoteManualRecoveryInPlaceAsync(GoogleDriveItem current,GoogleDriveItem staging,IReadOnlyDictionary<string,string> completedProperties,ManualRecoveryLayout expected,string verifiedLocalTree,bool verifyPrevious,CancellationToken ct,bool preserveIdentityDuringPromotion=false)
    {
        if((await api.ListAsync(current.Id,new Dictionary<string,string>(),ct)).Any(value=>value.AppProperties.GetValueOrDefault("gshType") is not ("manual-recovery-file" or "manual-recovery-folder")))throw new InvalidDataException("La recuperación manual actual contiene contenido no gestionado; se conserva y requiere revisión.");
        var promoting=new Dictionary<string,string>(preserveIdentityDuringPromotion?current.AppProperties:completedProperties){["gshStageState"]="Promoting"};await api.UpdateMetadataAsync(current.Id,promoting,ct);
        await ReconcileManualDirectoryAsync(current.Id,staging.Id,verifiedLocalTree,ct);
        var beforeCleanup=await ReadRemoteManualLayoutAsync(current.Id,ct,"promotion-before-cleanup");if(beforeCleanup is null||!expected.Entries.All(beforeCleanup.Entries.Contains))throw new InvalidDataException("La recuperación manual no contiene todavía todo el árbol verificado; se conserva el estado anterior.");
        // A normal incremental refresh already has the exact verified layout. Its first
        // authenticated walk is therefore also the final verification: avoid two more
        // recursive Drive listings and a no-op cleanup pass. Any extra or missing entry
        // still takes the full cleanup plus final exact-layout verification path.
        if(beforeCleanup.Fingerprint!=expected.Fingerprint)
        {
            if(verifyPrevious)await VerifyObsoleteManualContentAsync(current.Id,expected,ct);
            await DeleteObsoleteManualEntriesAsync(current.Id,expected,ct,preserveIdentityDuringPromotion);
            var actual=await ReadRemoteManualLayoutAsync(current.Id,ct,"promotion-after-cleanup");if(actual is null||actual.Fingerprint!=expected.Fingerprint)throw new InvalidDataException("La recuperación manual reconciliada no coincide exactamente con el árbol verificado.");
        }
        await api.UpdateMetadataAsync(current.Id,completedProperties,ct);await DeleteTreeAsync(staging.Id,ct);
    }

    private async Task ReconcileManualDirectoryAsync(string currentParent,string stagingParent,string verifiedLocalTree,CancellationToken ct)
    {
        var current=(await api.ListAsync(currentParent,new Dictionary<string,string>(),ct)).ToList();var staged=(await api.ListAsync(stagingParent,new Dictionary<string,string>(),ct)).ToArray();
        if(current.Any(item=>item.AppProperties.GetValueOrDefault("gshType") is not ("manual-recovery-file" or "manual-recovery-folder"))||staged.Any(item=>item.AppProperties.GetValueOrDefault("gshType") is not ("manual-recovery-file" or "manual-recovery-folder")))throw new InvalidDataException("La recuperación manual contiene contenido no gestionado; no se reemplazará.");
        foreach(var source in staged.Where(item=>item.MimeType==FolderMime))
        {
            var target=await ResolveCanonicalManualFolderAsync(current,source,ct);
            if(target is null){await api.MoveAsync(source.Id,currentParent,source.Name,source.AppProperties,ct);current.Add(source);continue;}
            if(target.Name!=source.Name||!target.AppProperties.OrderBy(pair=>pair.Key).SequenceEqual(source.AppProperties.OrderBy(pair=>pair.Key)))target=await api.MoveAsync(target.Id,currentParent,source.Name,source.AppProperties,ct);
            await ReconcileManualDirectoryAsync(target.Id,source.Id,verifiedLocalTree,ct);await DeleteTreeAsync(source.Id,ct);
        }
        async Task ReconcileFileAsync(GoogleDriveItem source,CancellationToken token)
        {
            var target=await ResolveCanonicalManualFileAsync(current,source,token);
            if(target is not null&&ManualFilesMatch(target,source)&&target.Name==source.Name&&source.AppProperties.GetValueOrDefault("gshRelative")!=ManualRecoveryRouteManifest.FileName){await api.DeleteAsync(source.Id,token);return;}
            // Keep the canonical file identity. Moving the staged replacement and deleting
            // the old file makes Drive for desktop create a local "(1)" sibling.
            if(target is not null)
            {
                var content=await ReadVerifiedPromotionContentAsync(source,verifiedLocalTree,token);
                target=await api.UpdateContentAsync(target.Id,content,source.MimeType,target.ETag,token);
                if(target.Name!=source.Name||!target.AppProperties.OrderBy(pair=>pair.Key).SequenceEqual(source.AppProperties.OrderBy(pair=>pair.Key)))await api.MoveAsync(target.Id,currentParent,source.Name,source.AppProperties,token);
                await api.DeleteAsync(source.Id,token);
                return;
            }
            await api.MoveAsync(source.Id,currentParent,source.Name,source.AppProperties,token);
        }
        await Parallel.ForEachAsync(staged.Where(item=>item.MimeType!=FolderMime).ToArray(),new ParallelOptions{CancellationToken=ct,MaxDegreeOfParallelism=api is GoogleDriveApiClient?ManualRecoveryFileParallelism:1},async(source,token)=>await ReconcileFileAsync(source,token));
    }

    private async Task<byte[]> ReadVerifiedPromotionContentAsync(GoogleDriveItem source,string verifiedLocalTree,CancellationToken ct)
    {
        var relative=source.AppProperties.GetValueOrDefault("gshRelative")??"";
        // Both Current and Anterior are materialized from verified local packages before this
        // promotion.  Reuse either only after checking the staged SHA-256: preserving the
        // target fileId then needs no Drive download at all.
        if(TryResolveVerifiedLocalFile(verifiedLocalTree,relative,out var localFile))
        {
            var content=await File.ReadAllBytesAsync(localFile,ct);var expected=source.AppProperties.GetValueOrDefault("gshSha256");
            if(!string.IsNullOrWhiteSpace(expected)&&CryptographicOperations.FixedTimeEquals(SHA256.HashData(content),Convert.FromHexString(expected)))return content;
        }
        var remote=await api.DownloadAsync(source.Id,ct);var expectedRemote=source.AppProperties.GetValueOrDefault("gshSha256");
        if(!string.IsNullOrWhiteSpace(expectedRemote)&&!CryptographicOperations.FixedTimeEquals(SHA256.HashData(remote),Convert.FromHexString(expectedRemote)))throw new InvalidDataException("El staging de recuperación manual no coincide con su SHA-256 verificado.");
        return remote;
    }

    private static bool TryResolveVerifiedLocalFile(string root,string relative,out string file)
    {
        file="";if(string.IsNullOrWhiteSpace(relative)||Path.IsPathRooted(relative)||relative.Split('/').Any(part=>part is "." or ".."))return false;
        file=Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar));return File.Exists(file);
    }

    private async Task DeleteObsoleteManualEntriesAsync(string parent,ManualRecoveryLayout expected,CancellationToken ct,bool relocatingHistory=false,string prefix="")
    {
        foreach(var item in await api.ListAsync(parent,new Dictionary<string,string>(),ct))
        {
            var relative=prefix.Length==0?item.Name:prefix+"/"+item.Name;if(!ManualRelativeMatches(item,relative))throw new InvalidDataException("La ruta declarada de recuperación manual no coincide con su árbol remoto.");var entry=item.MimeType==FolderMime?"D|"+relative:"F|"+relative;
            var retained=item.MimeType==FolderMime?expected.Entries.Contains(entry):expected.Entries.Any(value=>value.Equals(entry,StringComparison.OrdinalIgnoreCase)||value.StartsWith(entry+"|",StringComparison.OrdinalIgnoreCase));
            if(!retained&&!relocatingHistory&&(relative.Equals("Anterior",StringComparison.OrdinalIgnoreCase)||relative.StartsWith("Anterior/",StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("La limpieza no retirará una versión histórica no incluida en el árbol verificado.");
            if(!retained){await DeleteTreeAsync(item.Id,ct);continue;}if(item.MimeType==FolderMime)await DeleteObsoleteManualEntriesAsync(item.Id,expected,ct,relocatingHistory,relative);
        }
    }

    // Older completed T3 operations can have the new layout plus an old active branch.
    // The stored fingerprint identifies exactly what may remain after removing that branch.
    private async Task<bool> ReconcileCompletedManualRecoveryAsync(GoogleDriveItem current,ManualRecoveryRoute route,CancellationToken ct)
    {
        var expected=current.AppProperties.GetValueOrDefault("gshRecoveryLayoutFingerprint");
        if(!IsSha256(expected))throw new InvalidDataException("La recuperación manual no tiene una huella de estructura válida.");
        var inventory=await ReadRemoteManualInventoryAsync(current.Id,ct);
        logger?.LogInformation("T3DIAG residue inventory. Game={Game}; Root={Root}; Expected={Expected}; Actual={Actual}; Items={Items}; Files={Files}; Folders={Folders}; PendingFolder={PendingFolder}",route.GameId,current.Id,expected,inventory.Layout?.Fingerprint,inventory.ItemCount,inventory.Files.Count,inventory.Folders.Count,current.AppProperties.GetValueOrDefault("gshPendingObsoleteCleanup"));
        if(inventory.Layout is null||inventory.ItemCount!=inventory.Files.Count+inventory.Folders.Count
           ||inventory.Files.Values.Concat(inventory.Folders.Values).Any(item=>item.AppProperties.GetValueOrDefault("gshGame")!=route.GameId.ToString("N")))
            throw new InvalidDataException("La recuperación manual contiene elementos ajenos o ambiguos; se conserva.");
        if(inventory.Layout.Fingerprint==expected)
        {
            var clean=new Dictionary<string,string>(current.AppProperties){["gshCleanLayoutFingerprint"]=expected,["gshCleanLayoutVersion"]="2"};
            clean.Remove("gshPendingObsoleteCleanup");await api.UpdateMetadataAsync(current.Id,clean,ct);return true;
        }
        var candidates=inventory.Folders.Where(pair=>
        {
            var prefix=pair.Key+"/";
            var retained=inventory.Layout.Entries.Where(entry=>!entry[2..].Equals(pair.Key,StringComparison.OrdinalIgnoreCase)
                &&!entry[2..].StartsWith(prefix,StringComparison.OrdinalIgnoreCase));
            return ManualRecoveryLayout.Create(retained).Fingerprint==expected;
        }).OrderBy(pair=>pair.Key.Count(character=>character=='/')).ToArray();
        logger?.LogInformation("T3DIAG residue candidates. Game={Game}; Count={Count}; Candidates={Candidates}",route.GameId,candidates.Length,string.Join(",",candidates.Select(value=>$"{value.Key}:{value.Value.Id}")));
        if(candidates.Length==0||candidates.Skip(1).Any(pair=>!pair.Key.StartsWith(candidates[0].Key+"/",StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("No se puede aislar un único árbol antiguo sin alterar la recuperación vigente.");
        var (obsolete,folder)=candidates[0];
        var pending=current.AppProperties.GetValueOrDefault("gshPendingObsoleteCleanup");
        if(pending is not null&&pending!=folder.Id)throw new InvalidDataException("La limpieza pendiente corresponde a otra carpeta; se conserva.");
        var oldFiles=inventory.Files.Where(pair=>pair.Key.StartsWith(obsolete+"/",StringComparison.OrdinalIgnoreCase)).ToArray();
        var newBase=ManualRecoveryMaterializer.RecoveryRelativePath(route.PortableParent,route.SaveFolderName).Replace('\\','/');
        var recoverable=(route.PreviousPackageId is null?"":"Anterior/")+newBase;
        if(!inventory.Folders.ContainsKey(recoverable))throw new InvalidDataException("Falta la versión recuperable; se conserva el árbol anterior.");
        var saved=inventory.Files.Where(pair=>pair.Key.StartsWith(recoverable+"/",StringComparison.OrdinalIgnoreCase))
            .ToDictionary(pair=>pair.Key[(recoverable.Length+1)..],pair=>pair.Value,StringComparer.OrdinalIgnoreCase);
        logger?.LogInformation("T3DIAG residue coverage. Game={Game}; Obsolete={Obsolete}; OldFiles={OldFiles}; Recoverable={Recoverable}; SavedFiles={SavedFiles}; PreviousPackage={PreviousPackage}",route.GameId,obsolete,oldFiles.Length,recoverable,saved.Count,route.PreviousPackageId);
        if(oldFiles.Length==0)
        {
            if(pending is null)throw new InvalidDataException("Una carpeta antigua vacía sin limpieza pendiente requiere revisión.");
        }
        else
        {
            var prefixes=inventory.Folders.Keys.Where(path=>path.Equals(obsolete,StringComparison.OrdinalIgnoreCase)||path.StartsWith(obsolete+"/",StringComparison.OrdinalIgnoreCase))
                .Where(path=>oldFiles.All(file=>file.Key.StartsWith(path+"/",StringComparison.OrdinalIgnoreCase)))
                .Where(path=>oldFiles.All(file=>saved.ContainsKey(file.Key[(path.Length+1)..])))
                .Where(path=>pending is not null||oldFiles.Length==saved.Count)
                .ToArray();
            logger?.LogInformation("T3DIAG residue mapping. Game={Game}; MatchingPrefixes={Count}; Prefixes={Prefixes}; Resume={Resume}",route.GameId,prefixes.Length,string.Join(",",prefixes),pending is not null);
            if(prefixes.Length!=1)throw new InvalidDataException("Los archivos antiguos no coinciden íntegramente con una versión recuperable.");
            var prefix=prefixes[0];
            var oldDirectories=inventory.Folders.Keys.Where(path=>path.StartsWith(prefix+"/",StringComparison.OrdinalIgnoreCase))
                .Select(path=>path[(prefix.Length+1)..]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var savedDirectories=inventory.Folders.Keys.Where(path=>path.StartsWith(recoverable+"/",StringComparison.OrdinalIgnoreCase))
                .Select(path=>path[(recoverable.Length+1)..]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if(!oldDirectories.IsSubsetOf(savedDirectories)||pending is null&&!oldDirectories.SetEquals(savedDirectories))
                throw new InvalidDataException("La estructura de carpetas antigua no está íntegramente conservada.");
            foreach(var (relative,old) in oldFiles)
            {
                var version=saved[relative[(prefix.Length+1)..]];
                var oldHash=old.AppProperties.GetValueOrDefault("gshSha256");
                if(!IsSha256(oldHash)||oldHash!=version.AppProperties.GetValueOrDefault("gshSha256")||old.Size!=version.Size
                   ||string.IsNullOrWhiteSpace(old.Md5Checksum)||!string.Equals(old.Md5Checksum,version.Md5Checksum,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("La versión recuperable no coincide con el archivo antiguo; se conserva.");
                foreach(var item in new[]{old,version})
                    if(!Convert.ToHexString(SHA256.HashData(await api.DownloadAsync(item.Id,ct))).Equals(oldHash,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("El contenido remoto no coincide con su SHA-256; se conserva.");
            }
        }
        if(pending is null)
        {
            var marked=new Dictionary<string,string>(current.AppProperties){["gshPendingObsoleteCleanup"]=folder.Id};
            marked.Remove("gshCleanLayoutFingerprint");await api.UpdateMetadataAsync(current.Id,marked,ct);
        }
        var verified=inventory.Files.Where(pair=>pair.Key.StartsWith(obsolete+"/",StringComparison.OrdinalIgnoreCase)).Select(pair=>pair.Value)
            .Concat(inventory.Folders.Where(pair=>pair.Key.Equals(obsolete,StringComparison.OrdinalIgnoreCase)||pair.Key.StartsWith(obsolete+"/",StringComparison.OrdinalIgnoreCase)).Select(pair=>pair.Value))
            .ToDictionary(item=>item.Id,StringComparer.Ordinal);
        async Task DeleteVerifiedAsync(string id)
        {
            var item=await api.GetAsync(id,ct);
            if(item is null)return;
            if(!verified.TryGetValue(id,out var original)||item.ETag!=original.ETag||item.Name!=original.Name
               ||item.AppProperties.GetValueOrDefault("gshGame")!=route.GameId.ToString("N"))
                throw new InvalidDataException("El árbol antiguo cambió durante la limpieza; se conserva.");
            if(item.MimeType==FolderMime)
            {
                foreach(var child in await api.ListAsync(id,new Dictionary<string,string>(),ct))
                {
                    if(!verified.ContainsKey(child.Id))throw new InvalidDataException("Apareció contenido nuevo en el árbol antiguo; se conserva.");
                    await DeleteVerifiedAsync(child.Id);
                }
            }
            await api.DeleteAsync(id,ct);
        }
        await DeleteVerifiedAsync(folder.Id);
        var final=await ReadRemoteManualInventoryAsync(current.Id,ct);
        if(final.Layout?.Fingerprint!=expected||final.ItemCount!=final.Files.Count+final.Folders.Count)
            throw new InvalidDataException("La estructura restante no coincide con la recuperación vigente.");
        var completed=new Dictionary<string,string>(current.AppProperties){["gshCleanLayoutFingerprint"]=expected!,["gshCleanLayoutVersion"]="2"};
        completed.Remove("gshPendingObsoleteCleanup");await api.UpdateMetadataAsync(current.Id,completed,ct);return true;
    }

    private async Task VerifyObsoleteManualContentAsync(string root,ManualRecoveryLayout expected,CancellationToken ct)
    {
        var covered=expected.Entries.Where(value=>value.StartsWith("F|",StringComparison.Ordinal)&&value.LastIndexOf('|')>2)
            .Select(value=>value[(value.LastIndexOf('|')+1)..]).Where(IsSha256).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var inventory=await ReadRemoteManualInventoryAsync(root,ct);
        foreach(var (relative,item) in inventory.Files)
        {
            if(relative.Equals("LEEME - Recuperación manual.txt",StringComparison.OrdinalIgnoreCase)
               ||relative.Equals("Abrir ubicación de restauración.lnk",StringComparison.OrdinalIgnoreCase)
               ||relative.Equals(ManualRecoveryRouteManifest.FileName,StringComparison.Ordinal))continue;
            var declared=item.AppProperties.GetValueOrDefault("gshSha256");
            if(relative.StartsWith("Anterior/",StringComparison.OrdinalIgnoreCase))
            {
                if(!IsSha256(declared)||!expected.Entries.Contains(ManualLayoutFileEntry(relative,declared!)))
                    throw new InvalidDataException("Una versión histórica no está incluida en el árbol verificado; se conserva.");
                continue;
            }
            if(declared is not null&&expected.Entries.Contains(ManualLayoutFileEntry(relative,declared)))continue;
            if(declared is null||!IsSha256(declared)||!covered.Contains(declared))
            {
                logger?.LogWarning("T3DIAG obsolete content blocked. Relative={Relative}; FileId={FileId}; DeclaredSha256={DeclaredSha256}; ShaValid={ShaValid}; HashCovered={HashCovered}; ExpectedFiles={ExpectedFiles}",relative,item.Id,declared,IsSha256(declared),declared is not null&&covered.Contains(declared),covered.Count);
                throw new InvalidDataException("La recuperación manual antigua contiene datos no cubiertos por Current o Anterior; se conserva.");
            }
            var actual=Convert.ToHexString(SHA256.HashData(await api.DownloadAsync(item.Id,ct)));
            if(!actual.Equals(declared,StringComparison.OrdinalIgnoreCase))
            {
                logger?.LogWarning("T3DIAG obsolete content blocked. Relative={Relative}; FileId={FileId}; Reason=sha256-content-mismatch; DeclaredSha256={DeclaredSha256}; ActualSha256={ActualSha256}",relative,item.Id,declared,actual);
                throw new InvalidDataException("Un archivo de la recuperación manual antigua cambió; se conserva para revisión.");
            }
        }
    }

    private static ManualRecoveryLayout MergeHistoricalManualLayout(ManualRecoveryLayout local,ManualRemoteInventory current,string activeBase)
    {
        if(current.ItemCount==0)return local;
        var historicalFiles=current.Files.Where(pair=>pair.Key.StartsWith("Anterior/",StringComparison.OrdinalIgnoreCase)).ToArray();
        var historicalFolders=current.Folders.Keys.Where(path=>path.Equals("Anterior",StringComparison.OrdinalIgnoreCase)||path.StartsWith("Anterior/",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(historicalFiles.Length==0&&historicalFolders.Length==0)return local;
        if(current.Layout is null||current.ItemCount!=current.Files.Count+current.Folders.Count)
            throw new InvalidDataException("La recuperación manual existente contiene elementos no verificables; se conserva.");
        var entries=new HashSet<string>(local.Entries,StringComparer.OrdinalIgnoreCase);
        foreach(var (relative,item) in historicalFiles)
        {
            var hash=item.AppProperties.GetValueOrDefault("gshSha256");
            if(!IsSha256(hash))throw new InvalidDataException("Una versión histórica carece de SHA-256 válido; se conserva.");
            var historical=ManualLayoutFileEntry(relative,hash!);
            var prefix="F|"+relative;
            if(entries.Contains("D|"+relative))throw new InvalidDataException("Una versión histórica coincide con una carpeta nueva; se conserva.");
            if(entries.Any(value=>value.Equals(prefix,StringComparison.OrdinalIgnoreCase)||value.StartsWith(prefix+"|",StringComparison.OrdinalIgnoreCase))&&!entries.Contains(historical))
            {
                // The new verified Previous rotates the old Previous at this exact active path.
                // Other historical branches are independent and may not be replaced.
                if(relative.StartsWith("Anterior/"+activeBase+"/",StringComparison.OrdinalIgnoreCase))continue;
                throw new InvalidDataException("Una versión histórica difiere del archivo nuevo en la misma ruta; se conserva.");
            }
            entries.Add(historical);
        }
        foreach(var relative in historicalFolders)
        {
            var prefix="F|"+relative;
            if(entries.Any(value=>value.Equals(prefix,StringComparison.OrdinalIgnoreCase)||value.StartsWith(prefix+"|",StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Una carpeta histórica coincide con un archivo nuevo; se conserva.");
            entries.Add("D|"+relative);
        }
        return ManualRecoveryLayout.Create(entries);
    }

    private async Task VerifyHistoricalManualContentAsync(ManualRemoteInventory inventory,ManualRecoveryLayout localLayout,string activeBase,CancellationToken ct)
    {
        foreach(var (relative,item) in inventory.Files.Where(pair=>pair.Key.StartsWith("Anterior/",StringComparison.OrdinalIgnoreCase)))
        {
            var hash=item.AppProperties.GetValueOrDefault("gshSha256");
            // The freshly verified Previous already covers this file. A changed file at the
            // same active path is replaced by the normal Previous rotation.
            if(IsSha256(hash)&&(localLayout.Entries.Contains(ManualLayoutFileEntry(relative,hash!))||relative.StartsWith("Anterior/"+activeBase+"/",StringComparison.OrdinalIgnoreCase)))continue;
            if(!IsSha256(hash)||!Convert.ToHexString(SHA256.HashData(await api.DownloadAsync(item.Id,ct))).Equals(hash,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("El contenido de una versión histórica cambió; se conserva.");
            logger?.LogInformation("T3DIAG historical file retained. Relative={Relative}; FileId={FileId}",relative,item.Id);
        }
    }

    private async Task<GoogleDriveItem?> ResolveCanonicalManualFolderAsync(IReadOnlyList<GoogleDriveItem> candidates,GoogleDriveItem expected,CancellationToken ct)
    {
        var matches=candidates.Where(item=>item.MimeType==FolderMime&&ManualLogicalKey(item)==ManualLogicalKey(expected)).ToArray();if(matches.Length<=1)return matches.SingleOrDefault();var inspected=new List<(GoogleDriveItem Item,bool HasContent)>();foreach(var item in matches)inspected.Add((item,(await api.ListAsync(item.Id,new Dictionary<string,string>(),ct)).Count>0));var nonEmpty=inspected.Where(value=>value.HasContent).ToArray();if(nonEmpty.Length>1)throw new InvalidDataException("Hay dos carpetas equivalentes de recuperación manual con contenido distinto; requiere revisión.");var canonical=(nonEmpty.Length==1?nonEmpty[0].Item:inspected.OrderBy(value=>value.Item.Id,StringComparer.Ordinal).First().Item);foreach(var duplicate in inspected.Where(value=>value.Item.Id!=canonical.Id&&!value.HasContent))await api.DeleteAsync(duplicate.Item.Id,ct);return canonical;
    }

    private async Task<GoogleDriveItem?> ResolveCanonicalManualFileAsync(IReadOnlyList<GoogleDriveItem> candidates,GoogleDriveItem expected,CancellationToken ct)
    {
        var matches=candidates.Where(item=>item.MimeType!=FolderMime&&ManualLogicalKey(item)==ManualLogicalKey(expected)).ToArray();if(matches.Length<=1)return matches.SingleOrDefault();if(matches.Select(item=>item.AppProperties.GetValueOrDefault("gshSha256")).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=1)throw new InvalidDataException("Hay dos archivos equivalentes de recuperación manual con contenido distinto; requiere revisión.");var canonical=matches.OrderBy(item=>item.Id,StringComparer.Ordinal).First();foreach(var duplicate in matches.Where(item=>item.Id!=canonical.Id))await api.DeleteAsync(duplicate.Id,ct);return canonical;
    }

    private static string ManualLogicalKey(GoogleDriveItem item)=>item.AppProperties.GetValueOrDefault("gshType")+"|"+item.AppProperties.GetValueOrDefault("gshRelative");

    // Drive appProperties allow at most 124 UTF-8 bytes for each key plus value.
    // The folder hierarchy keeps the readable path; a bounded digest attests deep paths.
    internal static string ManualRelativeProperty(string relative)
        =>Encoding.UTF8.GetByteCount("gshRelative")+Encoding.UTF8.GetByteCount(relative)<=124
            ?relative
            :"sha256:"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(relative)));
    private static bool ManualRelativeMatches(GoogleDriveItem item,string relative)
        =>string.Equals(item.AppProperties.GetValueOrDefault("gshRelative"),ManualRelativeProperty(relative),StringComparison.OrdinalIgnoreCase);

    private static bool IsCurrent(GoogleDriveItem? current,ManualRecoverySnapshot snapshot)=>current is not null&&(current.AppProperties.GetValueOrDefault("gshStageState") is null or "Completed")&&current.AppProperties.GetValueOrDefault("gshCurrentPackage")==snapshot.CurrentPackageId&&current.AppProperties.GetValueOrDefault("gshPreviousPackage")==(snapshot.PreviousPackageId??"")&&current.AppProperties.GetValueOrDefault("gshRecoveryPath")==ManualRecoveryRouteManifest.Reference(snapshot.PortablePath)&&current.AppProperties.GetValueOrDefault("gshRecoveryLayout")=="3"&&!string.IsNullOrWhiteSpace(current.AppProperties.GetValueOrDefault("gshRecoveryLayoutFingerprint"));

    private static bool IsCurrent(GoogleDriveItem? current,ManualRecoverySnapshot snapshot,ManualRecoveryLayout expected,ManualRemoteInventory inventory)=>IsCurrent(current,snapshot)&&current!.AppProperties.GetValueOrDefault("gshRecoveryLayoutFingerprint")==expected.Fingerprint&&inventory.Layout is not null&&inventory.Layout.Fingerprint==expected.Fingerprint;

    private static async Task<ManualRecoveryLayout> BuildLocalManualLayoutAsync(string root,CancellationToken ct)
    {
        var entries=new List<string>();
        foreach(var directory in Directory.EnumerateDirectories(root,"*",SearchOption.AllDirectories))entries.Add("D|"+Path.GetRelativePath(root,directory).Replace('\\','/'));
        foreach(var file in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase)){ct.ThrowIfCancellationRequested();var relative=Path.GetRelativePath(root,file).Replace('\\','/');await using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,131072,true);entries.Add(ManualLayoutFileEntry(relative,Convert.ToHexString(await SHA256.HashDataAsync(stream,ct))));}
        return ManualRecoveryLayout.Create(entries);
    }

    private async Task<ManualRecoveryLayout?> ReadRemoteManualLayoutAsync(string root,CancellationToken ct,[System.Runtime.CompilerServices.CallerMemberName]string progressPhase="")
        =>(await ReadRemoteManualInventoryAsync(root,ct,progressPhase)).Layout;

    private async Task<ManualRemoteInventory> ReadRemoteManualInventoryAsync(string root,CancellationToken ct,[System.Runtime.CompilerServices.CallerMemberName]string progressPhase="")
    {
        var entries=new List<string>();var files=new Dictionary<string,GoogleDriveItem>(StringComparer.OrdinalIgnoreCase);var folders=new Dictionary<string,GoogleDriveItem>(StringComparer.OrdinalIgnoreCase);var valid=true;var itemCount=0;var visited=new HashSet<string>(StringComparer.Ordinal){root};var seenPaths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending=new Queue<(string Parent,string Prefix)>();pending.Enqueue((root,""));
        while(pending.Count>0)
        {
            ct.ThrowIfCancellationRequested();
            // Parallelize only independent reads. Validation and inventory mutation
            // remain ordered; no writes, deletion or integrity checks are skipped.
            var batch=new List<(string Parent,string Prefix)>();while(batch.Count<ManualRecoveryFileParallelism&&pending.Count>0)batch.Add(pending.Dequeue());
            var responses=await Task.WhenAll(batch.Select(node=>api.ListAsync(node.Parent,new Dictionary<string,string>(),ct)));
            for(var index=0;index<batch.Count;index++)
            {
                var (parent,prefix)=batch[index];
                foreach(var item in responses[index])
                {
                    itemCount++;
                    var relative=prefix.Length==0?item.Name:prefix+"/"+item.Name;
                    if(!visited.Add(item.Id)||relative.Count(c=>c=='/')>128)throw new InvalidDataException("La recuperación auxiliar contiene rutas cíclicas; se conserva.");
                    if(!seenPaths.Add(relative))valid=false;
                    if(item.MimeType==FolderMime)
                    {
                        var declared=item.AppProperties.GetValueOrDefault("gshRelative");
                        if(item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-folder"&&!string.IsNullOrWhiteSpace(declared))folders.TryAdd(relative,item);
                        if(item.AppProperties.GetValueOrDefault("gshType")!="manual-recovery-folder"||!ManualRelativeMatches(item,relative))valid=false;
                        else entries.Add("D|"+relative);
                        pending.Enqueue((item.Id,relative));
                    }
                    else
                    {
                        var declared=item.AppProperties.GetValueOrDefault("gshRelative");var hash=item.AppProperties.GetValueOrDefault("gshSha256");
                        if(item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-file"&&!string.IsNullOrWhiteSpace(declared)&&!string.IsNullOrWhiteSpace(hash))files.TryAdd(relative,item);
                        if(item.AppProperties.GetValueOrDefault("gshType")!="manual-recovery-file"||!ManualRelativeMatches(item,relative)||!IsSha256(hash)){valid=false;continue;}
                        entries.Add(ManualLayoutFileEntry(relative,hash!));
                    }
                }
                // Distinct algorithm phases may legitimately verify the same
                // unchanged tree. Repeated polling within one phase is deduplicated.
                (api as IGoogleDriveTransferScopeApi)?.VerifiedStep(progressPhase+":"+root+":"+parent);
            }
        }
        return new(files,folders,valid?ManualRecoveryLayout.Create(entries):null,itemCount);
    }

    private static bool CanUseFlatManualInventory(GoogleDriveItem root)
        =>root.AppProperties.GetValueOrDefault("gshRecoveryLayout") is "2" or "3"||root.AppProperties.GetValueOrDefault("gshIntentSchema")=="1";

    private static ManualRemoteInventory BuildRemoteManualInventory(string root,IReadOnlyList<GoogleDriveItem> operationItems)
    {
        var byParent=operationItems.SelectMany(item=>item.Parents.Select(parent=>(parent,item))).GroupBy(value=>value.parent,StringComparer.Ordinal).ToDictionary(group=>group.Key,group=>group.Select(value=>value.item).ToArray(),StringComparer.Ordinal);var entries=new List<string>();var files=new Dictionary<string,GoogleDriveItem>(StringComparer.OrdinalIgnoreCase);var folders=new Dictionary<string,GoogleDriveItem>(StringComparer.OrdinalIgnoreCase);var pending=new Queue<(string Parent,string Prefix)>();var visited=new HashSet<string>(StringComparer.Ordinal);var valid=true;var itemCount=0;pending.Enqueue((root,""));
        while(pending.Count>0)
        {
            var (parent,prefix)=pending.Dequeue();if(!byParent.TryGetValue(parent,out var children))continue;
            foreach(var item in children)
            {
                itemCount++;if(!visited.Add(item.Id)){valid=false;continue;}var relative=prefix.Length==0?item.Name:prefix+"/"+item.Name;var declared=item.AppProperties.GetValueOrDefault("gshRelative");
                if(item.MimeType==FolderMime)
                {
                    if(item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-folder"&&!string.IsNullOrWhiteSpace(declared))folders.TryAdd(relative,item);
                    if(item.AppProperties.GetValueOrDefault("gshType")!="manual-recovery-folder"||!ManualRelativeMatches(item,relative))valid=false;else entries.Add("D|"+relative);
                    pending.Enqueue((item.Id,relative));continue;
                }
                var hash=item.AppProperties.GetValueOrDefault("gshSha256");if(item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-file"&&!string.IsNullOrWhiteSpace(declared)&&!string.IsNullOrWhiteSpace(hash))files.TryAdd(relative,item);
                if(item.AppProperties.GetValueOrDefault("gshType")!="manual-recovery-file"||!ManualRelativeMatches(item,relative)||!IsSha256(hash)){valid=false;continue;}entries.Add(ManualLayoutFileEntry(relative,hash!));
            }
        }
        return new(files,folders,valid?ManualRecoveryLayout.Create(entries):null,itemCount);
    }

    private sealed record ManualRemoteInventory(IReadOnlyDictionary<string,GoogleDriveItem> Files,IReadOnlyDictionary<string,GoogleDriveItem> Folders,ManualRecoveryLayout? Layout,int ItemCount)
    {
        public static ManualRemoteInventory Empty{get;}=new(new Dictionary<string,GoogleDriveItem>(StringComparer.OrdinalIgnoreCase),new Dictionary<string,GoogleDriveItem>(StringComparer.OrdinalIgnoreCase),ManualRecoveryLayout.Create([]),0);
    }

    private sealed record ManualStagingResolution(GoogleDriveItem? Stage,ManualRemoteInventory Inventory);

    private sealed record ManualRecoveryLayout(string Fingerprint,IReadOnlySet<string> Entries)
    {
        public static ManualRecoveryLayout Create(IEnumerable<string> entries){var normalized=new HashSet<string>(entries,StringComparer.OrdinalIgnoreCase);return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",normalized.Order(StringComparer.OrdinalIgnoreCase))))),normalized);}
    }

    private static string ManualLayoutFileEntry(string relative,string hash)=>relative.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)?"F|"+relative:"F|"+relative+"|"+hash;
    private static bool IsSha256(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    private static bool IsManagedManualRecovery(GoogleDriveItem item)=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery"&&!string.IsNullOrWhiteSpace(item.AppProperties.GetValueOrDefault("gshGame"));
    private static bool IsManagedManualStaging(GoogleDriveItem item)=>item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-staging"&&!string.IsNullOrWhiteSpace(item.AppProperties.GetValueOrDefault("gshGame"));
    private static Dictionary<string,string> ManualStagingQuery(Guid gameId)=>new(){{"gshType","manual-recovery-staging"},{"gshGame",gameId.ToString("N")}};
    private static bool IsActiveMarkedStage(GoogleDriveItem item)=>item.AppProperties.GetValueOrDefault("gshStageState")=="Preparing";
    private bool IsActiveForeignStage(GoogleDriveItem item,ManualRecoverySnapshot snapshot)=>IsActiveMarkedStage(item)&&StageRevision(item)!=ManualStagingRevision(snapshot)&&item.AppProperties.GetValueOrDefault("gshDevice")!=paths.CurrentDeviceId.ToString("N");
    private static string StageRevision(GoogleDriveItem item)=>item.AppProperties.GetValueOrDefault("gshRevision")??item.AppProperties.GetValueOrDefault("gshOperation")??"";
    private static string ManualStagingRevision(ManualRecoverySnapshot snapshot)=>ManualStagingOperationId(snapshot).ToString("N");
    private static Dictionary<string,string> ManualStagingIdentity(ManualRecoverySnapshot snapshot)=>new(Props("manual-recovery-staging",snapshot.GameId)){{"gshRevision",ManualStagingRevision(snapshot)}};
    private Dictionary<string,string> ManualRecoveryProperties(string type,ManualRecoverySnapshot snapshot,string state)=>new(Props(type,snapshot.GameId,snapshot.SaveSetId)){{"gshManagedBy","GameSyncHub"},{"gshLogicalType","ManualRecoveryStaging"},{"gshRevision",ManualStagingRevision(snapshot)},{"gshOperation",ManualTransferOperationId(snapshot).ToString("N")},{"gshStageState",state},{"gshDevice",paths.CurrentDeviceId.ToString("N")},{"gshRecoveryPath",ManualRecoveryRouteManifest.Reference(snapshot.PortablePath)},{"gshBaseCommit",snapshot.BaseCommitId??""},{"gshCandidatePackage",snapshot.CurrentPackageId??""},{"gshCandidateHash",snapshot.PackageHash??""},{"gshIntentSchema","1"}};

    private async Task UploadTreeAsync(string local,string remoteParent,ManualRecoverySnapshot snapshot,GoogleDriveItem? previous,ManualRemoteInventory currentInventory,ManualRemoteInventory stagedInventory,CancellationToken ct,bool repairRouteManifest=false)
    {
        // A completed recovery already contains the current generation.  Staging the complete
        // tree again turned a two-file save delta into dozens of remote copies.  Stage only the
        // entries that are new or whose hash differs; promotion keeps the verified entries in
        // their current Drive identities and still verifies the full resulting layout.
        var currentFiles=currentInventory.Files;
        var sourceFiles=previous is not null&&previous.AppProperties.GetValueOrDefault("gshCurrentPackage")==snapshot.PreviousPackageId?currentFiles:ManualRemoteInventory.Empty.Files;
        var stagedFiles=stagedInventory.Files;
        var currentFolders=currentInventory.Folders;
        var localFiles=new List<ManualRecoveryLocalFile>();
        foreach(var file in Directory.EnumerateFiles(local,"*",SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();var relative=Path.GetRelativePath(local,file).Replace('\\','/');await using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,131072,true);var hash=Convert.ToHexString(await SHA256.HashDataAsync(stream,ct));localFiles.Add(new(file,relative,hash,new FileInfo(file).Length,ManualContentIdentity(snapshot,relative,hash)));
        }
        var pending=new List<ManualRecoveryLocalFile>();
        foreach(var file in localFiles)
        {
            if(stagedFiles.TryGetValue(file.Relative,out var staged))
            {
                if(!ManualFilesMatch(staged,file))throw new InvalidDataException("La preparación pendiente de recuperación manual no coincide con el contenido confirmado.");
                await WriteTransferMetricAsync(snapshot,"SKIP",file.Relative,file.Length,file.Hash,ManualFileOperationId(snapshot,file.Relative,file.Hash),"RETRY_ALREADY_CONFIRMED",ct);continue;
            }
            if(!(repairRouteManifest&&file.Relative==ManualRecoveryRouteManifest.FileName)&&currentFiles.TryGetValue(file.Relative,out var current)&&ManualFilesMatch(current,file))continue;
            pending.Add(file);
        }
        var requiredFolders=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var directory in Directory.EnumerateDirectories(local,"*",SearchOption.AllDirectories))
        {
            var relative=Path.GetRelativePath(local,directory).Replace('\\','/');
            if(previous is null||!currentFolders.ContainsKey(relative))requiredFolders.Add(relative);
        }
        foreach(var file in pending)
        {
            var parent=Path.GetDirectoryName(file.Relative)?.Replace('\\','/');
            while(!string.IsNullOrWhiteSpace(parent)){requiredFolders.Add(parent);parent=Path.GetDirectoryName(parent)?.Replace('\\','/');}
        }
        // A newly required empty leaf may sit below a folder already present in the live tree;
        // the staging tree still needs that ancestor chain in order to promote it safely.
        foreach(var relative in requiredFolders.ToArray())
        {
            var parent=Path.GetDirectoryName(relative)?.Replace('\\','/');
            while(!string.IsNullOrWhiteSpace(parent)){requiredFolders.Add(parent);parent=Path.GetDirectoryName(parent)?.Replace('\\','/');}
        }
        var stagedFolders=await PrepareManualFoldersAsync(requiredFolders,stagedInventory.Folders,remoteParent,snapshot,ct);
        async Task UploadFileAsync(ManualRecoveryLocalFile file,CancellationToken token)
        {
            var parentRelative=Path.GetDirectoryName(file.Relative)?.Replace('\\','/');var parent=string.IsNullOrWhiteSpace(parentRelative)?remoteParent:stagedFolders[parentRelative].Id;var uploadOperation=ManualFileOperationId(snapshot,file.Relative,file.Hash);var properties=new Dictionary<string,string>{{"gshType","manual-recovery-file"},{"gshGame",snapshot.GameId.ToString("N")},{"gshRelative",ManualRelativeProperty(file.Relative)},{"gshSha256",file.Hash},{"gshContentIdentity",file.ContentIdentity},{"gshTransferOperation",ManualTransferOperationId(snapshot).ToString("D")}};
            if(file.Relative!=ManualRecoveryRouteManifest.FileName&&api is IGoogleDriveContentCopyApi copier&&sourceFiles.TryGetValue(SourceRelative(file.Relative),out var source)&&string.Equals(source.AppProperties.GetValueOrDefault("gshSha256"),file.Hash,StringComparison.OrdinalIgnoreCase))
            {
                var copied=await copier.CopyAsync(source.Id,parent,Path.GetFileName(file.Path),properties,token);if(!string.Equals(copied.AppProperties.GetValueOrDefault("gshSha256"),file.Hash,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Google Drive no conservó el hash de un archivo reutilizado de recuperación manual.");await WriteTransferMetricAsync(snapshot,"COPY",file.Relative,file.Length,file.Hash,uploadOperation,"SERVER_COPY_FROM_VERIFIED_CURRENT",token);return;
            }
            var uploaded=await api.UploadAsync(new(uploadOperation,parent,Path.GetFileName(file.Path),file.Path,"application/octet-stream",properties),token);await WriteTransferMetricAsync(snapshot,"UPLOAD",file.Relative,file.Length,file.Hash,uploadOperation,"NEW_OR_CHANGED",token);var downloaded=await api.DownloadAsync(uploaded.Id,token);if(!CryptographicOperations.FixedTimeEquals(SHA256.HashData(downloaded),Convert.FromHexString(file.Hash)))throw new InvalidDataException("Google Drive no verificó un archivo de recuperación manual.");await WriteTransferMetricAsync(snapshot,"VERIFY",file.Relative,file.Length,file.Hash,uploadOperation,"VERIFY_AFTER_UPLOAD",token);
        }
        // The production Google client supports independent concurrent file requests. Test and
        // alternate adapters remain serialized unless they explicitly use that client contract.
        await Parallel.ForEachAsync(pending,new ParallelOptions{CancellationToken=ct,MaxDegreeOfParallelism=api is GoogleDriveApiClient?ManualRecoveryFileParallelism:1},async(file,token)=>await UploadFileAsync(file,token));
    }

    private async Task<Dictionary<string,GoogleDriveItem>> ListManualFilesAsync(string root,CancellationToken ct)
    {
        var result=new Dictionary<string,GoogleDriveItem>(StringComparer.OrdinalIgnoreCase);
        async Task Walk(string parent,string prefix)
        {
            foreach(var item in await api.ListAsync(parent,new Dictionary<string,string>(),ct))
            {
                var relative=prefix.Length==0?item.Name:prefix+"/"+item.Name;
                if(item.MimeType==FolderMime)await Walk(item.Id,relative);else if(item.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-file"&&ManualRelativeMatches(item,relative)&&!string.IsNullOrWhiteSpace(item.AppProperties.GetValueOrDefault("gshSha256")))result.TryAdd(relative,item);
            }
        }
        await Walk(root,"");return result;
    }

    private async Task<Dictionary<string,GoogleDriveItem>> ListManualFoldersAsync(string root,CancellationToken ct)
    {
        var result=new Dictionary<string,GoogleDriveItem>(StringComparer.OrdinalIgnoreCase);
        async Task Walk(string parent,string prefix)
        {
            foreach(var item in await api.ListAsync(parent,new Dictionary<string,string>(),ct))
            {
                if(item.MimeType!=FolderMime||item.AppProperties.GetValueOrDefault("gshType")!="manual-recovery-folder")continue;var relative=prefix.Length==0?item.Name:prefix+"/"+item.Name;if(!ManualRelativeMatches(item,relative))continue;result.TryAdd(relative,item);await Walk(item.Id,relative);
            }
        }
        await Walk(root,"");return result;
    }

    private sealed record ManualRecoveryLocalFile(string Path,string Relative,string Hash,long Length,string ContentIdentity);

    private static bool ManualFilesMatch(GoogleDriveItem remote,ManualRecoveryLocalFile local)
    {
        var identity=remote.AppProperties.GetValueOrDefault("gshContentIdentity");
        return !string.IsNullOrWhiteSpace(identity)
            ? string.Equals(identity,local.ContentIdentity,StringComparison.Ordinal)
            : string.Equals(remote.AppProperties.GetValueOrDefault("gshSha256"),local.Hash,StringComparison.OrdinalIgnoreCase);
    }

    private static bool ManualFilesMatch(GoogleDriveItem left,GoogleDriveItem right)
    {
        var leftIdentity=left.AppProperties.GetValueOrDefault("gshContentIdentity");var rightIdentity=right.AppProperties.GetValueOrDefault("gshContentIdentity");
        return !string.IsNullOrWhiteSpace(leftIdentity)&&!string.IsNullOrWhiteSpace(rightIdentity)
            ? string.Equals(leftIdentity,rightIdentity,StringComparison.Ordinal)
            : string.Equals(left.AppProperties.GetValueOrDefault("gshSha256"),right.AppProperties.GetValueOrDefault("gshSha256"),StringComparison.OrdinalIgnoreCase);
    }

    private static string ManualContentIdentity(ManualRecoverySnapshot snapshot,string relative,string hash)
        => relative.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)
            ? ManualShortcutIdentity(snapshot.PortableParent??string.Empty)
            : "sha256:"+hash;

    private static string ManualShortcutIdentity(string parent)
    {
        var identity="shortcut:"+parent;
        return Encoding.UTF8.GetByteCount("gshContentIdentity")+Encoding.UTF8.GetByteCount(identity)<=124
            ?identity:"shortcut:sha256:"+Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(parent)));
    }

    private async Task<Dictionary<string,GoogleDriveItem>> PrepareManualFoldersAsync(IEnumerable<string> requiredFolders,IReadOnlyDictionary<string,GoogleDriveItem> existingFolders,string remoteParent,ManualRecoverySnapshot snapshot,CancellationToken ct)
    {
        var folders=new Dictionary<string,GoogleDriveItem>(StringComparer.OrdinalIgnoreCase);
        var parallelism=api is GoogleDriveApiClient?ManualRecoveryFileParallelism:1;
        // Complete each depth before starting its children. Only siblings are independent;
        // merge results after the bounded batch so the shared dictionary is never mutated concurrently.
        foreach(var depth in requiredFolders.GroupBy(value=>value.Count(character=>character=='/')).OrderBy(group=>group.Key))
        foreach(var batch in depth.OrderBy(value=>value,StringComparer.OrdinalIgnoreCase).Chunk(parallelism))
        {
            ct.ThrowIfCancellationRequested();
            var prepared=await Task.WhenAll(batch.Select(async relative=>
            {
                if(existingFolders.TryGetValue(relative,out var existing))return (Relative:relative,Item:existing);
                var parentRelative=Path.GetDirectoryName(relative)?.Replace('\\','/');
                var parent=string.IsNullOrWhiteSpace(parentRelative)?remoteParent:folders[parentRelative].Id;
                return (Relative:relative,Item:await GetOrCreateManualFolderAsync(parent,Path.GetFileName(relative),relative,snapshot,ct));
            }));
            foreach(var item in prepared)folders[item.Relative]=item.Item;
        }
        return folders;
    }

    private async Task<GoogleDriveItem> GetOrCreateManualFolderAsync(string parent,string name,string relative,ManualRecoverySnapshot snapshot,CancellationToken ct)
    {
        var properties=new Dictionary<string,string>{{"gshType","manual-recovery-folder"},{"gshGame",snapshot.GameId.ToString("N")},{"gshRelative",ManualRelativeProperty(relative)}};var matches=await api.ListAsync(parent,properties,ct);if(matches.Count>1)throw new InvalidDataException("La preparación de recuperación manual contiene carpetas duplicadas.");if(matches.Count==1&&matches[0].Name!=name)throw new InvalidDataException("La carpeta de recuperación manual no coincide con su ruta declarada.");return matches.Count==1?matches[0]:await api.CreateFolderAsync(parent,name,properties,ct);
    }

    private static string SourceRelative(string target)=>target.StartsWith("Anterior/",StringComparison.OrdinalIgnoreCase)?target["Anterior/".Length..]:target;
    // The parent operation identifies the visible logical task. Transport/session IDs also include
    // the immutable package revision and file hash, so a changed save never reuses a completed upload.
    private static Guid ManualTransferOperationId(ManualRecoverySnapshot snapshot)=>snapshot.TransferOperationId??DeterministicId($"{snapshot.GameId:N}|{snapshot.SaveSetId:N}|manual-recovery");
    private static Guid ManualStagingOperationId(ManualRecoverySnapshot snapshot)=>DeterministicId($"{snapshot.GameId:N}|{snapshot.SaveSetId:N}|{snapshot.CurrentPackageId}|{snapshot.PreviousPackageId}|{snapshot.PortablePath}|manual-recovery-staging-v3");
    private static Guid ManualFileOperationId(ManualRecoverySnapshot snapshot,string relative,string hash)=>DeterministicId($"{ManualStagingOperationId(snapshot):N}|{relative}|{hash}|manual-recovery-file|bounded-property-v2");
    private static Guid DeterministicId(string value)=>new(SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0,16));

    private async Task WriteTransferMetricAsync(ManualRecoverySnapshot snapshot,string action,string relative,long bytes,string hash,Guid operation,string reason,CancellationToken ct)
    {
        var record=JsonSerializer.Serialize(new{timestampUtc=DateTimeOffset.UtcNow,gameId=snapshot.GameId,game=snapshot.GameName,logicalIdentity="manual-recovery",action,resource=relative,bytes,sha256=hash,operationId=operation,reason});var file=Path.Combine(paths.LogsDirectory,"sync-transfer-metrics.jsonl");Directory.CreateDirectory(paths.LogsDirectory);await ManualRecoveryMetricsGate.WaitAsync(ct);try{await File.AppendAllTextAsync(file,record+Environment.NewLine,Encoding.UTF8,ct);}finally{ManualRecoveryMetricsGate.Release();}
    }

    private async Task<Structure> GetStructureAsync(Guid gameId, CancellationToken ct)
    {
        if (cache.TryGetValue(gameId, out var cached)) return cached;
        await structureGate.WaitAsync(ct);
        try
        {
            if (cache.TryGetValue(gameId, out cached)) return cached;
            var credential = await credentials.LoadCredentialAsync(ct) ?? throw new GoogleDriveApiException(SaveSyncErrorCode.AuthenticationRequired, "Google Drive requiere iniciar sesión.", System.Net.HttpStatusCode.Unauthorized);
            if (string.IsNullOrWhiteSpace(credential.RootFolderId)) throw new InvalidDataException("La raíz verificada de Google Drive no está disponible.");
            var globals=await GoogleDriveUnifiedLayout.GetGlobalsAsync(api,credential.RootFolderId,true,ct);var games=globals.Games;
            var identity=new Dictionary<string,string>{{"gshGame",gameId.ToString("N")}};var existing=await SingleAsync(games.Id,identity,false,ct);
            if(existing is null&&api is GoogleDriveApiClient&&paths.IsIsolatedTestMode)throw new InvalidOperationException("Las pruebas y sondas no pueden crear juegos en el Drive real.");
            var created=existing is null;GoogleDriveUnifiedLayout.GameFolders game;try{game=await GoogleDriveUnifiedLayout.GetGameAsync(api,games.Id,gameId,await ResolveGameNameAsync(globals.System.Id,gameId,ct),true,ct,existingFolderName:existing?.Name)??throw new InvalidDataException("No se pudo preparar la carpeta remota del juego.");}catch{if(created){var ghost=await SingleAsync(games.Id,identity,false,CancellationToken.None);if(ghost is not null)await api.DeleteAsync(ghost.Id,CancellationToken.None);}throw;}
            try
            {
                var data = await EnsureFolderAsync(game.Saves.Id, "Datos", Props("data", gameId), ct);
                var state = await EnsureFolderAsync(game.Saves.Id, "Estado", Props("state", gameId), ct);
                var conflicts = await EnsureFolderAsync(game.Saves.Id, "Conflictos", Props("conflicts", gameId), ct);
                var commits = await EnsureFolderAsync(state.Id, "Commits", Props("commits", gameId), ct);
                var recovery = await EnsureFolderAsync(conflicts.Id, "Recuperación", Props("recovery", gameId), ct);
                cached = new(data.Id, state.Id, commits.Id, recovery.Id,game.Saves.Id);
            }
            catch
            {
                if(created){await api.DeleteAsync(game.Game.Id,CancellationToken.None);if(await api.GetAsync(game.Game.Id,CancellationToken.None) is not null)throw new IOException("No se pudo retirar la carpeta de juego incompleta.");}
                throw;
            }
            cache[gameId] = cached;
            return cached;
        }
        finally { structureGate.Release(); }
    }

    private async Task<Structure?> ResolveStructureAfterNotFoundAsync(Guid gameId,bool create,CancellationToken ct)
    {
        try{return create?await GetStructureAsync(gameId,ct):await TryGetStructureAsync(gameId,ct);}
        catch(GoogleDriveApiException ex) when(ex.StatusCode==System.Net.HttpStatusCode.NotFound)
        {
            cache.TryRemove(gameId, out _);
            return create?await GetStructureAsync(gameId,ct):await TryGetStructureAsync(gameId,ct);
        }
    }

    private async Task<Structure?> TryGetStructureAsync(Guid gameId,CancellationToken ct)
    {
        if(cache.TryGetValue(gameId,out var cached))return cached;
        var credential=await credentials.LoadCredentialAsync(ct);if(string.IsNullOrWhiteSpace(credential?.RootFolderId))return null;
        GoogleDriveUnifiedLayout.GlobalFolders globals;try{globals=await GoogleDriveUnifiedLayout.GetGlobalsAsync(api,credential.RootFolderId,false,ct);}catch(InvalidDataException){return null;}
        var game=await GoogleDriveUnifiedLayout.GetGameAsync(api,globals.Games.Id,gameId,null,false,ct);if(game is null)return null;
        var data=await SingleAsync(game.Saves.Id,Props("data",gameId),false,ct);var state=await SingleAsync(game.Saves.Id,Props("state",gameId),false,ct);var conflicts=await SingleAsync(game.Saves.Id,Props("conflicts",gameId),false,ct);
        if(data is null||state is null||conflicts is null)return null;var commits=await SingleAsync(state.Id,Props("commits",gameId),false,ct);var recovery=await SingleAsync(conflicts.Id,Props("recovery",gameId),false,ct);if(commits is null||recovery is null)return null;
        return new(data.Id,state.Id,commits.Id,recovery.Id,game.Saves.Id);
    }

    private async Task<GoogleDriveItem> EnsureFolderAsync(string parent, string name, IReadOnlyDictionary<string, string> properties, CancellationToken ct)
    {
        return await GoogleDriveUnifiedLayout.GetOrCreateCanonicalFolderAsync(api,parent,name,properties,properties,true,ct) ?? throw new InvalidDataException("No se pudo crear la carpeta remota.");
    }

    private async Task<string?> ResolveGameNameAsync(string systemId,Guid gameId,CancellationToken ct)
    {
        var local=gameRepository is null?null:await gameRepository.GetAsync(gameId,ct);
        if(!string.IsNullOrWhiteSpace(local?.Name))return local.Name;
        var catalog=await GoogleDriveUnifiedLayout.SingleAsync(api,systemId,new Dictionary<string,string>{{"gshType","library-catalog"}},ct);if(catalog is null)return null;
        try{return JsonSerializer.Deserialize<RemoteLibraryCatalog>(await api.DownloadAsync(catalog.Id,ct),JsonOptions)?.Games.FirstOrDefault(value=>value.GameId==gameId)?.Name;}catch(JsonException){return null;}
    }

    private async Task<GoogleDriveItem> EnsureFolderByIdentityAsync(string parent, string name, IReadOnlyDictionary<string, string> identity, IReadOnlyDictionary<string, string> desired, CancellationToken ct)
    {
        var existing = await GoogleDriveUnifiedLayout.GetOrCreateCanonicalFolderAsync(api,parent,name,identity,desired,true,ct) ?? throw new InvalidDataException("No se pudo crear la carpeta remota.");
        if (existing.MimeType != FolderMime) throw new InvalidDataException("La identidad remota esperada no es una carpeta.");
        return existing.AppProperties.OrderBy(value => value.Key).SequenceEqual(desired.OrderBy(value => value.Key)) ? existing : await api.UpdateMetadataAsync(existing.Id, desired, ct);
    }

    private async Task<GoogleDriveItem?> SingleAsync(string parent, IReadOnlyDictionary<string, string> properties, bool required, CancellationToken ct)
    {
        var items = await api.ListAsync(parent, properties, ct);
        if (items.Count > 1) throw new InvalidDataException("Google Drive contiene identidades duplicadas; no se elegirá por nombre ni fecha.");
        if (required && items.Count == 0) throw new FileNotFoundException("Recurso gestionado ausente en Google Drive.");
        return items.SingleOrDefault();
    }

    private async Task<GoogleDriveItem> WaitForSingleAsync(string parent, IReadOnlyDictionary<string, string> properties, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 7; attempt++)
        {
            var item = await SingleAsync(parent, properties, false, ct);
            if (item is not null) return item;
            await Task.Delay(TimeSpan.FromMilliseconds(200 * (attempt + 1)), ct);
        }
        throw new IOException("Google Drive no confirmó la identidad del commit publicado; el estado no se avanzará.");
    }

    private async Task<byte[]> ReadPublicationBytesAsync(string id,string parent,string mime,IReadOnlyDictionary<string,string> properties,CancellationToken ct)
    {
        for(var attempt=0;attempt<3;attempt++)
        {
            var before=api is IGoogleDriveCasApi cas?await cas.ReadETagAsync(id,ct):null;
            if(api is IGoogleDriveCasApi&&(string.IsNullOrWhiteSpace(before)||before.StartsWith("W/",StringComparison.Ordinal)))throw new InvalidDataException("Publicación inmutable sin revisión fuerte.");
            var item=await api.GetAsync(id,ct);var bytes=await api.DownloadAsync(id,ct);
            if(api is IGoogleDriveCasApi afterCas&&before!=await afterCas.ReadETagAsync(id,ct))continue;
            if(item is null||item.Trashed||item.Id!=id||item.Parents.Count!=1||item.Parents[0]!=parent||!(mime==PackageMime?IsPackageMime(item.MimeType):item.MimeType==mime)||item.Size!=bytes.LongLength||!properties.All(pair=>pair.Key=="gshSchema"||item.AppProperties.GetValueOrDefault(pair.Key)==pair.Value))throw new InvalidDataException("La publicación inmutable cambió de identidad o ubicación.");
            return bytes;
        }
        throw new IOException("La publicación inmutable cambió repetidamente durante la verificación.");
    }

    private async Task VerifyPackageItemAsync(GoogleDriveItem item, SavePackageRecord package, string parent, CancellationToken ct)
    {
        var properties=new Dictionary<string,string>(Props("package",package.GameId,package.SaveSetId)){{"gshPackage",package.PackageId},{"gshSha256",package.PackageHash},{"gshOperation",package.OperationId.ToString("N")}};
        if(item.MimeType==JsonMime)await NormalizeLegacyPackageMimeAsync(item.Id,package,parent,properties,ct);
        var bytes=await ReadPublicationBytesAsync(item.Id,parent,PackageMime,properties,ct);
        if(bytes.LongLength!=package.Size)throw new InvalidDataException("Tamaño remoto del paquete inconsistente.");
        var temp = Path.Combine(paths.CloudPackageDirectory, "verify-" + package.PackageId + ".gshpack");
        Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
        try
        {
            await File.WriteAllBytesAsync(temp, bytes, ct);
            var validation = await codec.ValidateAsync(temp, package.GameId, package.SaveSetId, ct);
            if (!validation.PackageHash.Equals(package.PackageHash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("SHA-256 remoto diferente del paquete local.");
        }
        finally { try { File.Delete(temp); } catch { } }
    }

    private static bool IsPackageMime(string mime)=>mime is PackageMime or "application/x-zip" or "application/zip";

    private async Task NormalizeLegacyPackageMimeAsync(string id,SavePackageRecord package,string parent,IReadOnlyDictionary<string,string> properties,CancellationToken ct)
    {
        if(api is not IGoogleDriveCasApi cas)throw new InvalidDataException("El tipo legado del package no se puede normalizar sin CAS fuerte.");
        for(var attempt=0;attempt<3;attempt++)
        {
            var before=await cas.ReadETagAsync(id,ct);
            if(string.IsNullOrWhiteSpace(before)||before.StartsWith("W/",StringComparison.Ordinal))throw new InvalidDataException("El tipo legado del package no tiene una revisión fuerte.");
            var live=await api.GetAsync(id,ct);var bytes=await api.DownloadAsync(id,ct);
            if(before!=await cas.ReadETagAsync(id,ct))continue;
            if(live is null||live.Trashed||live.Id!=id||live.Parents.Count!=1||live.Parents[0]!=parent||live.Size!=bytes.LongLength||!properties.All(pair=>pair.Key=="gshSchema"||live.AppProperties.GetValueOrDefault(pair.Key)==pair.Value))throw new InvalidDataException("El package legado cambió de identidad o ubicación.");
            if(IsPackageMime(live.MimeType))return;
            if(live.MimeType!=JsonMime||bytes.LongLength!=package.Size||!Convert.ToHexString(SHA256.HashData(bytes)).Equals(package.PackageHash,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("El package legado no conserva el contenido exacto esperado.");
            var metadata=new Dictionary<string,string>(live.AppProperties);
            var temp=Path.Combine(paths.CloudPackageDirectory,"verify-legacy-mime-"+Guid.NewGuid().ToString("N")+".gshpack");
            Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
            try
            {
                await File.WriteAllBytesAsync(temp,bytes,ct);
                var validation=await codec.ValidateAsync(temp,package.GameId,package.SaveSetId,ct);
                if(validation.Manifest.PackageId!=package.PackageId||validation.Manifest.OperationId!=package.OperationId||!validation.PackageHash.Equals(package.PackageHash,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("La identidad del manifest del package legado no coincide.");
                await cas.WriteConditionalAsync(id,bytes,metadata,before,ct);
                return;
            }
            finally{try{File.Delete(temp);}catch{}}
        }
        throw new IOException("El package legado cambió repetidamente durante la normalización de su tipo.");
    }

    private async Task<T> DownloadJsonAsync<T>(string fileId, CancellationToken ct)
    {
        using var scope=(api as IGoogleDriveInternalReadScopeApi)?.EnterInternalReadScope();
        return JsonSerializer.Deserialize<T>(await api.DownloadAsync(fileId, ct), JsonOptions) ?? throw new InvalidDataException("JSON remoto vacío.");
    }

    private async Task<GoogleDriveItem> UploadBytesAsync(string parent, Guid operationId, string name, byte[] content, string mime, IReadOnlyDictionary<string, string> properties, CancellationToken ct)
    {
        var temp = Path.Combine(paths.CloudPackageDirectory, "metadata-" + operationId.ToString("N") + ".tmp");
        Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
        try
        {
            await File.WriteAllBytesAsync(temp, content, ct);
            return await api.UploadAsync(new(operationId, parent, name, temp, mime, properties), ct);
        }
        finally { try { File.Delete(temp); } catch { } }
    }

    private static Dictionary<string, string> Props(string type, Guid gameId, Guid? saveSetId = null)
    {
        var value = new Dictionary<string, string> { ["gshType"] = type, ["gshGame"] = gameId.ToString("N"), ["gshSchema"] = "12" };
        if (saveSetId.HasValue) value["gshSaveSet"] = saveSetId.Value.ToString("N");
        return value;
    }

    private sealed record Structure(string DataId, string StateId, string CommitsId, string RecoveryId,string SavesId);
}
