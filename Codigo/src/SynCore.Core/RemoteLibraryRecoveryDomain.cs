namespace SynCore.Core;

public enum LocalGameConfigurationState
{
    InstalledAndConfigured,
    FoundPendingConfiguration,
    NotInstalled,
    NeedsReview,
    LocalConfigurationIncomplete
}

public enum LocalSaveInspectionState
{
    Missing,
    Empty,
    InitialConfigurationOnly,
    RealSave,
    ManagedJunction,
    PreviousProfileJunction,
    PreviousProfileActive,
    BrokenJunction,
    RecoverableBrokenJunction,
    ForeignJunction,
    Blocked,
    TooGeneral,
    Locked
}

public enum RemoteSaveChoice { Cloud, Local, KeepBoth, Cancel }
public enum RecoveryOperationStage { Planned, LocalPreserved, RemoteVerified, SourcePrepared, JunctionVerified, Registered, Published, Completed, ReviewRequired, Recoverable, Blocked }
public enum RemoteDataClassification { ValidGame, Incomplete, ConfirmedProbe, Unknown }
public enum RemoteHistoryStatus { Complete, PreviousPackageMissing, Unknown }
public enum RemoteSessionStatus { None, Active, Interrupted, ForeignDevice, Stale }

public sealed class RemoteLibraryCatalog
{
    public int SchemaVersion { get; set; } = 4;
    public Guid CatalogId { get; set; } = Guid.NewGuid();
    public long Revision { get; set; }
    public Guid OperationId { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<RemoteGameCatalogEntry> Games { get; set; } = [];
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public SortedDictionary<Guid, DateTimeOffset>? DeletedGames { get; set; }
}

public sealed class RemoteGameCatalogEntry
{
    public Guid GameId { get; set; }
    public bool? AntiUacRequired { get; set; }
    public DateTimeOffset? AntiUacRequirementUpdatedUtc { get; set; }
    public bool IsRemovedFromLibrary { get; set; }
    public DateTimeOffset? LibraryStateUpdatedUtc { get; set; }
    public string Name { get; set; } = "";
    public string? SortName { get; set; }
    public string? ShortDescription { get; set; }
    public string? Description { get; set; }
    public string? Arguments { get; set; }
    public string? MainProcessName { get; set; }
    public List<string> KnownExecutables { get; set; } = [];
    public string? LastKnownExecutablePathHint { get; set; }
    public string? LastKnownSavePathHint { get; set; }
    public string? LastKnownSavePathPortable { get; set; }
    public DateTimeOffset? LastKnownSavePathConfirmedUtc { get; set; }
    public List<string> Categories { get; set; } = [];
    public List<string> Genres { get; set; } = [];
    public string? Developer { get; set; }
    public string? Publisher { get; set; }
    public DateTimeOffset? ReleaseDate { get; set; }
    public long TotalPlayTimeTicks { get; set; }
    public int UsageSchemaVersion { get; set; }
    public long UnattributedPlayTimeTicks { get; set; }
    public int TotalSessionCount { get; set; }
    public List<RemotePlaySessionEntry> PlaySessions { get; set; } = [];
    public DateTimeOffset? LastPlayedUtc { get; set; }
    public string? RemoteFolderId { get; set; }
    public string MinimumReaderVersion { get; set; } = "0.4.23";
    public List<RemoteSaveSetCatalogEntry> SaveSets { get; set; } = [];
    public List<RemoteKnownSavePath> KnownSavePaths { get; set; } = [];
}

public sealed class RemoteKnownSavePath
{
    public string PortablePath { get; set; } = "";
    public string? Variant { get; set; }
    public string Source { get; set; } = ProductIdentity.DisplayName;
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class RemoteSaveSetCatalogEntry
{
    public Guid SaveSetId { get; set; }
    public string Name { get; set; } = "Partida principal";
    public List<string> RelativePathPatterns { get; set; } = [];
    public string? LastKnownSavePathHint { get; set; }
    public string? CurrentCommitId { get; set; }
    public string? CurrentPackageId { get; set; }
    public string? PreviousCommitId { get; set; }
    public string? PreviousPackageId { get; set; }
    public bool CurrentAvailable { get; set; }
    public bool PreviousAvailable { get; set; }
    public RemoteHistoryStatus HistoryStatus { get; set; } = RemoteHistoryStatus.Unknown;
    public RemoteSessionStatus SessionStatus { get; set; }
    public string RemoteState { get; set; } = "Unknown";
}

public sealed class RemotePlaySessionEntry
{
    public Guid SessionId { get; set; }
    public DateTimeOffset StartUtc { get; set; }
    public DateTimeOffset EndUtc { get; set; }
    public long DurationTicks { get; set; }
    public string Status { get; set; } = "Completed";
}

public sealed class RemoteGameProfile
{
    public int SchemaVersion { get; set; } = 1;
    public Guid GameId { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public string Name { get; set; } = "";
    public string? SortName { get; set; }
    public string? ShortDescription { get; set; }
    public string? Description { get; set; }
    public string? Developer { get; set; }
    public string? Publisher { get; set; }
    public DateTimeOffset? ReleaseDate { get; set; }
    public List<string> Platforms { get; set; } = [];
    public List<string> Genres { get; set; } = [];
    public string? Provider { get; set; }
    public string? ExternalId { get; set; }
    public HashSet<string> UserEditedFields { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public RemoteGameProfileImage? Icon { get; set; }
    public RemoteGameProfileImage? Cover { get; set; }
    public RemoteGameProfileImage? Background { get; set; }
}

public sealed class RemoteGameProfileImage
{
    public string FileName { get; set; } = "";
    public string Sha256 { get; set; } = "";
}

public sealed record RemoteDataReviewItem(string FolderId,string Name,RemoteDataClassification Classification,string Message,Guid? GameId=null,Guid? SaveSetId=null,RemoteHistoryStatus HistoryStatus=RemoteHistoryStatus.Unknown,RemoteSessionStatus SessionStatus=RemoteSessionStatus.None);
public sealed record RemoteLibraryDiscovery(RemoteLibraryCatalog Catalog,IReadOnlyList<RemoteDataReviewItem> Items,Guid OperationId)
{
    public int ValidGames => Items.Count(value=>value.Classification==RemoteDataClassification.ValidGame);
    public int Incomplete => Items.Count(value=>value.Classification==RemoteDataClassification.Incomplete);
    public int PossibleProbeResidues => Items.Count(value=>value.Classification==RemoteDataClassification.ConfirmedProbe);
    public int Unknown => Items.Count(value=>value.Classification==RemoteDataClassification.Unknown);
    public int IncompleteHistories => Items.Count(value=>value.HistoryStatus==RemoteHistoryStatus.PreviousPackageMissing);
}
public sealed record RemoteCatalogResult(bool Success, string Message, RemoteLibraryCatalog? Catalog = null, int Imported = 0, int Existing = 0, bool RequiresRecoveryConfirmation=false, RemoteLibraryDiscovery? Discovery=null);
public sealed record InstallationCandidate(string ExecutablePath, string WorkingDirectory, string Reason, long Size, DateTimeOffset LastWriteUtc);
public sealed record LocalSaveInspection(LocalSaveInspectionState State, string Path, string Message, long FileCount = 0, long TotalBytes = 0, string? ManagedTarget = null);
public enum ConfigureRecommendationKind{LocalProtectionWithRemoteCopy,LocalChangesPending,RemoteContinuation,Divergence,LocalOnly,NeedsAttention}
public sealed record ConfigureThisDeviceInspection(
    Guid GameId,
    IReadOnlyList<InstallationCandidate> InstallationCandidates,
    LocalSaveInspection Save,
    string? SuggestedExecutable,
    string? SuggestedSavePath,
    bool CanRelink,
    bool CanAdopt=false,
    bool RequiresConflictChoice=false,
    string PrimaryAction="Configurar de forma segura",
    string SaveDecisionExplanation="",
    ConfigureRecommendationKind Recommendation=ConfigureRecommendationKind.NeedsAttention,
    string? RemoteCommitId=null);

public sealed class RecoveryOperation
{
    public Guid OperationId { get; set; } = Guid.NewGuid();
    public Guid GameId { get; set; }
    public Guid DeviceId { get; set; }
    public RecoveryOperationStage Stage { get; set; } = RecoveryOperationStage.Planned;
    public RemoteSaveChoice Choice { get; set; }
    public string ExecutablePath { get; set; } = "";
    public string OriginalSavePath { get; set; } = "";
    public string ManagedSavePath { get; set; } = "";
    public string? PreviousJunctionTarget { get; set; }
    public string? RecoveryCopyPath { get; set; }
    public string? RemoteCommitId { get; set; }
    public string? RemotePackageId { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed record ConfigureThisDeviceRequest(
    Guid OperationId,
    Guid GameId,
    string ExecutablePath,
    string SavePath,
    RemoteSaveChoice Choice,
    bool Confirmed,
    string? ExpectedRemoteCommitId=null,
    string? ManagedSavePathOverride=null,
    bool RequireUnchangedRemoteState=false);

public sealed record ConfigureThisDeviceResult(
    bool Success,
    LocalGameConfigurationState State,
    string Message,
    Guid OperationId,
    string? RecoveryCopyPath = null);

public interface IRemoteLibraryCatalogStore
{
    Task<RemoteLibraryCatalog?> ReadAsync(CancellationToken ct = default);
    Task PublishAsync(RemoteLibraryCatalog catalog, CancellationToken ct = default);
    Task<RemoteLibraryDiscovery> DiscoverAsync(CancellationToken ct = default);
}

public interface IRemoteGameProfileStore
{
    Task<RemoteGameProfile?> ReadProfileAsync(Guid gameId, string localDestination, CancellationToken ct = default);
    Task PublishProfileAsync(RemoteGameProfile profile, string localSource, CancellationToken ct = default);
}

public interface IRemoteLibraryService
{
    Task<RemoteCatalogResult> SynchronizeAsync(CancellationToken ct = default);
    Task<RemoteCatalogResult> ConfirmRecoveryAsync(Guid operationId,CancellationToken ct = default);
    Task<RemoteLibraryDiscovery> ReviewRemoteDataAsync(CancellationToken ct = default);
    Task<RemoteLibraryCatalog> BuildLocalCatalogAsync(Guid operationId, CancellationToken ct = default);
    Task<RemoteCatalogResult> ImportAsync(RemoteLibraryCatalog catalog, CancellationToken ct = default);
    Task<RemoteGameCatalogEntry?> GetRemoteGameAsync(Guid gameId, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> ApplyRemoteDeletionsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<Guid>>([]);
    Task UpdateKnownSavePathsAsync(Guid gameId,IReadOnlyList<RemoteKnownSavePath> paths,CancellationToken ct=default) => Task.CompletedTask;
    Task SaveGameProfileAsync(Game game, CancellationToken ct = default) => Task.CompletedTask;
    Task<bool> RestoreGameProfileAsync(Game game, CancellationToken ct = default) => Task.FromResult(false);
    Task ForgetDeletedGameAsync(Guid gameId, CancellationToken ct = default) => Task.CompletedTask;
}

public sealed record RemoteGameDeletionResult(bool Success,string Message,Guid GameId);
public interface IRemoteGameDeletionService
{
    Task<RemoteGameDeletionResult> DeleteAsync(Guid gameId,CancellationToken ct=default);
}

public interface IRemoteRecoveryJournal
{
    Task<RecoveryOperation?> GetAsync(Guid operationId, CancellationToken ct = default);
    Task SaveAsync(RecoveryOperation operation, CancellationToken ct = default);
    Task<IReadOnlyList<RecoveryOperation>> ListAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<RecoveryOperation>>([]);
}

public interface IConfigureThisDeviceService
{
    Task<ConfigureThisDeviceInspection> InspectAsync(Guid gameId, string? executablePath = null, string? savePath = null, CancellationToken ct = default);
    Task<string?> GetConfirmedManualRecoveryPathAsync(Guid gameId,CancellationToken ct=default)=>Task.FromResult<string?>(null);
    Task<ConfigureThisDeviceResult> ConfigureAsync(ConfigureThisDeviceRequest request, CancellationToken ct = default);
    Task<IReadOnlyList<Guid>> ReconcileCompletedRecoveriesAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<Guid>>([]);
}
