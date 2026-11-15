namespace SynCore.Core;

public static class CloudIdentity
{
    public static Guid SaveSetId(Guid gameId)
    {
        var bytes = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes("gamesync-save-set:" + gameId.ToString("N")));
        return new Guid(bytes.AsSpan(0, 16));
    }
}

public enum CloudEngineState
{
    Uninitialized,LocalReady,Synced,PreflightChecking,DownloadPending,Downloading,ApplyingDownload,ReadyToPlay,Playing,
    WaitingForStability,CreatingSnapshot,ProtectedLocally,PackagePending,Uploading,VerifyingRemote,Publishing,CleanupPending,
    OfflinePending,InterruptedSession,Conflict,NeedsAttention,RecoveryRequired
}

public enum SaveSetMigrationState { Native,Migrated,NeedsAttention }
public enum RemoteProtocolVersion { Unknown,LegacyGenerationV1,ResilientPackageV2 }
public enum LegacyMigrationState { LegacyUnknown,LegacyDetected,LegacyVerified,MigrationPrepared,MigrationInProgress,ResilientActive,MigrationFailedRecoverable }
public enum CloudOperationKind { Preflight,Snapshot,Package,Upload,Publish,Download,Apply,Cleanup,Recovery }
public enum CloudOperationStage { Planned,Started,Durable,Transferred,Verified,Published,Completed,Interrupted,Blocked,Superseded }

public sealed class GameSaveSet
{
    public Guid Id { get; set; }=Guid.NewGuid();public Guid GameId { get; set; }public Guid DeviceId { get; set; }
    // Monotonic optimistic-concurrency token. A background task may only persist the
    // snapshot it read while this revision is still current.
    public long Revision { get; set; }
    public CloudEngineState State { get; set; }=CloudEngineState.Uninitialized;public SaveSetMigrationState MigrationState { get; set; }=SaveSetMigrationState.Native;
    public RemoteProtocolVersion RemoteProtocolVersion { get; set; }=RemoteProtocolVersion.Unknown;public LegacyMigrationState LegacyMigrationState { get; set; }=LegacyMigrationState.LegacyUnknown;public bool ResilientActivationVerified { get; set; }
    public string? LegacyGenerationId { get; set; }public Guid? MigrationOperationId { get; set; }
    public string? CurrentCommitId { get; set; }public string? BaseCommitId { get; set; }public string? CurrentPackageId { get; set; }public string? PreviousPackageId { get; set; }
    // The newest immutable local generation may be ahead of the authoritative remote Current.
    // These fields never identify mutable live-save bytes.
    public string? LocalHeadCommitId { get; set; }public string? LocalHeadPackageId { get; set; }public long NextGenerationSequence { get; set; }=1;
    public bool HasLocalChanges { get; set; }public bool HasValidLocalCopy { get; set; }public Guid? ActiveSessionId { get; set; }
    // An imported archive is protected, but has not yet been bound to this PC's game save path.
    public bool LocalRoutePending { get; set; }
    // A durable path migration owns this SaveSet until both the remote generation and
    // the local junction/profile have been verified.
    public Guid? PathMigrationOperationId { get; set; }
    // A remote auxiliary resource needs reconstruction. This never invalidates a verified local save.
    public bool RemoteRepairPending { get; set; }public string? RemoteRepairMessage { get; set; }
    // Local history recovery must not clear an independent pending remote repair.
    public bool ProtectedHistoryRecoveryPending { get; set; }public string? ProtectedHistoryRecoveryMessage { get; set; }
    // Manual recovery is an auxiliary copy. A provider refusal must not keep normal save sync retrying forever.
    public bool ManualRecoveryPending { get; set; }public string? ManualRecoveryMessage { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; }=DateTimeOffset.UtcNow;public List<SaveSource> Sources { get; set; }=[];
}

public sealed record SaveSetAuxiliaryUpdate(bool? RemoteRepairPending=null,string? RemoteRepairMessage=null,bool? ManualRecoveryPending=null,string? ManualRecoveryMessage=null);

public sealed class CloudStateConcurrencyException(Guid gameId,long expectedRevision):InvalidOperationException($"El estado de partidas cambió mientras se procesaba la operación (GameId={gameId}, Revision={expectedRevision}).")
{
    public Guid GameId { get; }=gameId;public long ExpectedRevision { get; }=expectedRevision;
}

public sealed class SaveSource
{
    public Guid Id { get; set; }=Guid.NewGuid();public Guid SaveSetId { get; set; }public Guid? LegacySaveProfileId { get; set; }
    public string OriginalPath { get; set; }="";public string ActivePath { get; set; }="";public bool JunctionRequired { get; set; }=true;
    public string LogicalName { get; set; }="Partida";public bool Verified { get; set; }
}

public sealed record SavePackageEntry(string RelativePath,long Size,string Sha256,bool IsDirectory=false);

public sealed class SavePackageManifest
{
    public int SchemaVersion { get; set; }=1;public Guid GameId { get; set; }public Guid SaveSetId { get; set; }public Guid DeviceId { get; set; }
    public string PackageId { get; set; }="";public string CommitId { get; set; }="";public string? ParentCommitId { get; set; }
    public Guid OperationId { get; set; }public DateTimeOffset CreatedUtc { get; set; }public string ManifestHash { get; set; }="";
    public long FileCount { get; set; }public long TotalBytes { get; set; }public List<SavePackageEntry> Entries { get; set; }=[];
}

public sealed class SavePackageRecord
{
    public string PackageId { get; set; }="";public Guid SaveSetId { get; set; }public Guid GameId { get; set; }public Guid DeviceId { get; set; }
    public Guid OperationId { get; set; }public string CommitId { get; set; }="";
    public string LocalPath { get; set; }="";public string PackageHash { get; set; }="";public string ManifestHash { get; set; }="";
    public long Size { get; set; }public bool Verified { get; set; }public DateTimeOffset CreatedUtc { get; set; }=DateTimeOffset.UtcNow;
}

public sealed class RemoteCommit
{
    public int SchemaVersion { get; set; }=1;public string CommitId { get; set; }="";public string? ParentCommitId { get; set; }
    public string? ContentCommitId { get; set; }public List<string> SupersedesCommitIds { get; set; }=[];
    public string PackageId { get; set; }="";public string PackageHash { get; set; }="";public string ManifestHash { get; set; }="";
    public Guid GameId { get; set; }public Guid SaveSetId { get; set; }public Guid DeviceId { get; set; }public Guid OperationId { get; set; }
    public long FileCount { get; set; }public long TotalBytes { get; set; }public DateTimeOffset CreatedUtc { get; set; }
}

public sealed class RemoteCloudState
{
    [System.Text.Json.Serialization.JsonIgnore]
    public RemoteStateRevision? Revision { get; set; }
    public int SchemaVersion { get; set; }=1;public Guid GameId { get; set; }public Guid SaveSetId { get; set; }
    public string? CurrentCommitId { get; set; }public string? CurrentPackageId { get; set; }public string? PreviousCommitId { get; set; }
    public string? PreviousPackageId { get; set; }public Guid OperationId { get; set; }public long Sequence { get; set; }
    public string? HistoryAuditedThrough { get; set; }public string? HistoryAuditTarget { get; set; }
    public HistoryAuditStage HistoryAuditState { get; set; }=HistoryAuditStage.Pending;public int HistoryAuditAttempts { get; set; }public string? HistoryAuditError { get; set; }
    public List<string> GcRetiredPackageIds { get; set; }=[];
    public DateTimeOffset UpdatedUtc { get; set; }
}

public enum HistoryAuditStage { Pending,Running,Verified,Completed }

public sealed record RemoteStateRevision(string FileId,string ETag);

public sealed class CloudSyncOperation
{
    public Guid OperationId { get; set; }=Guid.NewGuid();public Guid SaveSetId { get; set; }public Guid GameId { get; set; }
    public CloudOperationKind Kind { get; set; }public CloudOperationStage Stage { get; set; }=CloudOperationStage.Planned;
    public string? BaseCommitId { get; set; }public string? CommitId { get; set; }public string? PackageId { get; set; }
    public Guid? SessionId { get; set; }public Guid? PredecessorOperationId { get; set; }public long GenerationSequence { get; set; }
    public DateTimeOffset? LocalSealCompletedUtc { get; set; }public string? SnapshotPath { get; set; }public bool BackgroundGeneration { get; set; }
    // Durable two-phase publication intent.  The immutable package and the visible manual
    // recovery staging may be prepared concurrently, but the authoritative state is not
    // advanced until both are recorded as verified.
    public int TransactionSchemaVersion { get; set; }public string? TransactionBaseCommitId { get; set; }public string? TransactionPreviousPackageId { get; set; }
    public string? TransactionManualRecoveryStageId { get; set; }public string? TransactionManualRecoveryFingerprint { get; set; }
    public bool TransactionPackageVerified { get; set; }public bool TransactionManualRecoveryPrepared { get; set; }public bool TransactionStatePublished { get; set; }
    public long Sequence { get; set; }public string? Error { get; set; }public DateTimeOffset UpdatedUtc { get; set; }=DateTimeOffset.UtcNow;
}

public sealed class CloudSessionJournal
{
    public Guid SessionId { get; set; }=Guid.NewGuid();public Guid GameId { get; set; }public Guid SaveSetId { get; set; }public Guid DeviceId { get; set; }
    public string? BaseCommitId { get; set; }public string? BaseManifestHash { get; set; }public CloudEngineState State { get; set; }=CloudEngineState.Playing;
    public string DeviceDisplayName { get; set; }=Environment.MachineName;public string LaunchOrigin { get; set; }="GameSyncHub";
    public DateTimeOffset StartedUtc { get; set; }=DateTimeOffset.UtcNow;public DateTimeOffset? EndedUtc { get; set; }public TimeSpan Duration { get; set; }public DateTimeOffset UpdatedUtc { get; set; }=DateTimeOffset.UtcNow;
    public int FilesChanged { get; set; }public long BytesChanged { get; set; }public bool WasInterrupted { get; set; }public bool WasOffline { get; set; }public int? ExitCode { get; set; }
    public string? MainProcessPath { get; set; }public int? MainProcessId { get; set; }public DateTimeOffset? ProcessStartUtc { get; set; }public Guid? OperationId { get; set; }
    public long Sequence { get; set; }public string Checksum { get; set; }="";
}

public sealed class SessionLease
{
    public Guid SessionId { get; set; }public Guid GameId { get; set; }public Guid SaveSetId { get; set; }public Guid DeviceId { get; set; }
    public string? BaseCommitId { get; set; }public DateTimeOffset StartedUtc { get; set; }public DateTimeOffset ExpiresUtc { get; set; }
    public string State { get; set; }="Playing";
}

// Optional capability: completing an old session must never replace a newer lease.
public interface IConditionalSessionLeaseStore
{
    Task<bool> TryCompleteLeaseAsync(SessionLease expected,string completedCommitId,CancellationToken ct=default);
}

public sealed class CloudConflict
{
    public Guid ConflictId { get; set; }=Guid.NewGuid();public Guid GameId { get; set; }public Guid SaveSetId { get; set; }
    public string BaseCommitId { get; set; }="";public string LocalCommitId { get; set; }="";public string RemoteCommitId { get; set; }="";
    public DateTimeOffset CreatedUtc { get; set; }=DateTimeOffset.UtcNow;public DateTimeOffset? ResolvedUtc { get; set; }
    public string? DiscardedCommitId { get; set; }public DateTimeOffset? RecoveryRetainedUtc { get; set; }public string RecoveryReason { get; set; }="Conflicto entre dispositivos";
}

public sealed record CloudConflictBranchReview(string CommitId,string? ParentCommitId,string PackageId,string PayloadHash,long FileCount,long TotalBytes,DateTimeOffset CreatedUtc,IReadOnlyList<string> Files,Guid DeviceId=default,bool Verified=false);
public sealed record CloudConflictReview(Guid ConflictId,Guid GameId,string BaseCommitId,CloudConflictBranchReview Local,CloudConflictBranchReview Remote,IReadOnlyList<string> DifferentFiles)
{
    public bool PayloadsEqual=>DifferentFiles.Count==0&&string.Equals(Local.PayloadHash,Remote.PayloadHash,StringComparison.OrdinalIgnoreCase);
}

public sealed record CloudEngineResult(bool Success,CloudEngineState State,string Message,bool CanPlay,string? CommitId=null,string? PackageId=null,Guid? ConflictId=null);
public sealed record CloudLaunchDecision(bool CanLaunch,bool WaitForLocalCritical,string Message);

public interface ICloudStateRepository
{
    Task<GameSaveSet?> GetSaveSetAsync(Guid gameId,Guid deviceId,CancellationToken ct=default);Task<IReadOnlyList<GameSaveSet>> GetSaveSetsAsync(CancellationToken ct=default);Task UpsertSaveSetAsync(GameSaveSet value,CancellationToken ct=default);
    Task<bool> TryUpsertSaveSetAsync(GameSaveSet value,CancellationToken ct=default);
    Task<bool> TryUpdateSaveSetAuxiliaryAsync(Guid gameId,Guid deviceId,long expectedRevision,SaveSetAuxiliaryUpdate update,CancellationToken ct=default);
    Task UpsertOperationAsync(CloudSyncOperation value,CancellationToken ct=default);Task<IReadOnlyList<CloudSyncOperation>> GetIncompleteOperationsAsync(CancellationToken ct=default);Task<CloudSyncOperation?> GetOperationAsync(Guid operationId,CancellationToken ct=default)=>Task.FromResult<CloudSyncOperation?>(null);
    Task<IReadOnlyList<CloudSyncOperation>> GetOperationsForGameAsync(Guid gameId,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<CloudSyncOperation>>([]);
    Task UpsertSessionAsync(CloudSessionJournal value,CancellationToken ct=default);Task<IReadOnlyList<CloudSessionJournal>> GetInterruptedSessionsAsync(CancellationToken ct=default);
    Task<CloudSessionJournal?> GetSessionAsync(Guid sessionId,CancellationToken ct=default)=>Task.FromResult<CloudSessionJournal?>(null);Task<CloudSessionJournal?> GetSessionByOperationAsync(Guid operationId,CancellationToken ct=default)=>Task.FromResult<CloudSessionJournal?>(null);
    Task ApplyReconciliationAsync(IReadOnlyList<CloudSyncOperation> operations,IReadOnlyList<CloudSessionJournal> sessions,IReadOnlyList<GameSaveSet> saveSets,CancellationToken ct=default);
    Task UpsertPackageAsync(SavePackageRecord value,CancellationToken ct=default);Task<SavePackageRecord?> GetPackageAsync(string packageId,CancellationToken ct=default);
    Task UpsertCommitAsync(RemoteCommit value,CancellationToken ct=default);Task UpsertConflictAsync(CloudConflict value,CancellationToken ct=default);
    Task<RemoteCommit?> GetCommitAsync(string commitId,CancellationToken ct=default)=>Task.FromResult<RemoteCommit?>(null);
    Task<CloudConflict?> GetConflictAsync(Guid conflictId,CancellationToken ct=default);Task<IReadOnlyList<CloudConflict>> GetOpenConflictsAsync(Guid gameId,CancellationToken ct=default);
}

public interface IImmutableCloudStore
{
    Task<RemoteCloudState?> ReadStateAsync(Guid gameId,CancellationToken ct=default);Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid gameId,CancellationToken ct=default);
    Task PutPackageAsync(SavePackageRecord package,CancellationToken ct=default);Task<Stream> OpenPackageAsync(Guid gameId,string packageId,CancellationToken ct=default);
    Task PutCommitAsync(RemoteCommit commit,CancellationToken ct=default);Task WriteStateAsync(RemoteCloudState state,CancellationToken ct=default);
    Task<SessionLease?> ReadLeaseAsync(Guid gameId,CancellationToken ct=default);Task WriteLeaseAsync(SessionLease lease,CancellationToken ct=default);
    Task<IReadOnlyList<string>> CollectGarbageAsync(Guid gameId,IReadOnlySet<string> retainedPackageIds,DateTimeOffset olderThan,CancellationToken ct=default);
    Task RepairReferencesAsync(Guid gameId,CancellationToken ct=default)=>Task.CompletedTask;
    Task PublishManualRecoveryAsync(ManualRecoverySnapshot snapshot,CancellationToken ct=default)=>Task.CompletedTask;
    Task<ManualRecoveryPreparation?> PrepareManualRecoveryAsync(ManualRecoverySnapshot snapshot,CancellationToken ct=default)=>Task.FromResult<ManualRecoveryPreparation?>(null);
    Task PromoteManualRecoveryAsync(ManualRecoverySnapshot snapshot,ManualRecoveryPreparation preparation,CancellationToken ct=default)=>Task.CompletedTask;
    Task AbortManualRecoveryPreparationAsync(ManualRecoverySnapshot snapshot,ManualRecoveryPreparation preparation,CancellationToken ct=default)=>Task.CompletedTask;
    Task<bool> IsManualRecoveryCurrentAsync(Guid gameId,string currentPackageId,string? previousPackageId,string? portablePath=null,CancellationToken ct=default)=>Task.FromResult(false);
    Task<string?> ReadManualRecoveryPortablePathAsync(Guid gameId,Guid saveSetId,string currentPackageId,CancellationToken ct=default)=>Task.FromResult<string?>(null);
    Task<bool> TryRepathManualRecoveryAsync(ManualRecoveryRoute route,CancellationToken ct=default)=>Task.FromResult(false);
}

public sealed record ManualRecoverySnapshot(Guid GameId,Guid SaveSetId,string GameName,string CurrentSource,string? PreviousSource,string SaveFolderName,string PortableParent,string ResolvedParent,string Readme,string? CurrentPackageId=null,string? PreviousPackageId=null,Guid? TransferOperationId=null,string? PortablePath=null,string? VerifiedPayloadRoot=null,string? BaseCommitId=null,string? PackageHash=null);
public sealed record ManualRecoveryRoute(Guid GameId,Guid SaveSetId,string GameName,string SaveFolderName,string PortableParent,string ResolvedParent,string Readme,string CurrentPackageId,string? PreviousPackageId,string PortablePath);
public sealed record ManualRecoveryPreparation(string? StagingId,string LayoutFingerprint,bool AlreadyCurrent=false);
