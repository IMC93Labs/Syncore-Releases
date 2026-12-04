using System.Text.Json.Serialization;

namespace SynCore.Core;

public enum FeatureState { ReadOnly, DryRun, Mock, NotImplemented, Real }
public enum PathSafetyLevel { Allowed, Suspicious, Blocked }
public enum SaveProfileAssociationStatus { Associated, Duplicate, Blocked, ConfirmationRequired, Invalid, Busy }
public enum LaunchTargetKind { Manual, Executable, Shortcut, Script, Uri }
public enum CandidateConfidence { Ignored, Low, Medium, High }
public enum DuplicateResolution { Review, UseExisting, AddSeparate, Ignore }
public enum GameSessionStatus { Starting, Running, Completed, LaunchFailed, ProcessLost, Interrupted, Recovered }
public enum GameLaunchErrorCode { None, Cancelled, NotInstalled, MissingExecutable, BrokenShortcut, BlockedPath, InvalidExecutable, AccessDenied, StartFailed, ExitedImmediately, AlreadyRunning, InvalidArguments, MissingWorkingDirectory, ProcessNotDetected, AntiUacSetupRequired, AntiUacUnavailable, Unexpected, SaveConflict }
public enum JunctionOperationState { Planned,Validated,SnapshotCreated,CopyStarted,CopyVerified,SourceRenamed,JunctionCreated,JunctionVerified,Active,RollbackStarted,JunctionRemoved,SourceRestored,RollbackVerified,Completed,FailedRecoverable,FailedBlocked }
public enum JunctionErrorCode { None,InvalidPath,UnsafePath,UnsupportedVolume,GameRunning,AlreadyActive,Busy,CopyFailed,HashMismatch,SnapshotFailed,SourceRenameFailed,JunctionCreateFailed,NotExpectedJunction,Tampered,TargetMissing,RecoveryBlocked,AccessDenied,Unexpected }
public enum SaveSyncState { NotConfigured,LocalOnly,FirstPushPending,Checking,NoChanges,LocalChanges,RemoteChanges,PushPending,PullPending,Uploading,Downloading,Verifying,Synced,Offline,Conflict,RecoveryPending,FailedSafe,Interrupted,Recoverable,Error,InitialDecisionRequired }
public enum SaveSyncDecision { None,NoChanges,Push,Pull,Conflict,InitialPush,InitialPull,InitialDecisionRequired }
public enum SaveSyncErrorCode { None,NotConfigured,InvalidPath,UnsafePath,ProviderUnavailable,AuthenticationRequired,AccessRevoked,RateLimited,QuotaExceeded,AccessDenied,InsufficientSpace,InvalidManifest,HashMismatch,GenerationMismatch,GameRunning,Busy,Conflict,InitialConfirmationRequired,Interrupted,RecoveryBlocked,Unexpected }
public enum SaveSyncOperationState { Planned,Staging,Transferred,Verified,Promoting,Completed,Interrupted,Recoverable,FailedBlocked }
public enum SaveConflictResolution { KeepLocal,KeepRemote,KeepBoth,Cancel }
public enum GoogleDriveConnectionState { NotConfigured,ConfigurationImported,Connecting,Connected,Offline,SignInRequired,AccessRevoked,Error }
public enum GoogleOAuthState { NotConfigured,Configured,Connected,Expired,Revoked }
public enum RemoteRootState { Unknown,Resolving,Verified,Missing,Ambiguous,Unavailable }

public sealed record OperationResult(bool Success, FeatureState State, string Message)
{
    public static OperationResult Simulated(string message) => new(true, FeatureState.DryRun, message);
    public static OperationResult Mocked(string message) => new(true, FeatureState.Mock, message);
}

public sealed record JunctionResult(bool Success,JunctionErrorCode ErrorCode,string Message,string? SourcePath,string? TargetPath,uint? ReparseTag,bool JunctionVerified,Guid OperationId,IReadOnlyList<string> Warnings);
public sealed record JunctionPreparationRequest(Guid GameId,Guid SaveProfileId,Guid DeviceId,string SourcePath,string TargetPath,bool UserConfirmedRealOperation,string? GameProcessName=null,string? VerifiedExistingTargetHash=null);
public sealed record SaveSyncFile(string RelativePath,long Size,string Sha256,DateTimeOffset LastWriteUtc);
public sealed class SaveSyncManifest
{
    public int SchemaVersion { get; set; }=1;public Guid GameId { get; set; }public Guid SaveProfileId { get; set; }public Guid DeviceId { get; set; }public long Generation { get; set; }
    public DateTimeOffset CreatedUtc { get; set; }=DateTimeOffset.UtcNow;public DateTimeOffset UpdatedUtc { get; set; }=DateTimeOffset.UtcNow;public DateTimeOffset? LastSuccessfulSyncUtc { get; set; }public Guid? LastSessionId { get; set; }
    public string? ParentManifestHash { get; set; }public string ManifestHash { get; set; }="";public string ContentHash { get; set; }="";public long FileCount { get; set; }public long TotalBytes { get; set; }
    public List<SaveSyncFile> Files { get; set; }=[];public List<string> EmptyDirectories { get; set; }=[];public string State { get; set; }="Complete";public string ProviderId { get; set; }="local-folder";public string GameSyncHubVersion { get; set; }=AppVersionInfo.Version;
}
public class SaveSyncProviderResult
{
    public bool Success { get; set; }public SaveSyncErrorCode ErrorCode { get; set; }public string Message { get; set; }="";public Guid OperationId { get; set; }public string ProviderId { get; set; }="local-folder";public long FilesProcessed { get; set; }public long BytesProcessed { get; set; }public string? ManifestHash { get; set; }public List<string> Warnings { get; set; }=[];
}
public sealed class SaveSyncProviderResult<T>:SaveSyncProviderResult { public T? Value { get; set; } }
public sealed record SaveSyncTransferRequest(Guid OperationId,string RemoteRoot,string LocalRoot,SaveSyncManifest? Manifest=null,string? ExpectedManifestHash=null,long? ExpectedGeneration=null);
public sealed class SaveSyncConfiguration
{
    public Guid SaveProfileId { get; set; }public Guid GameId { get; set; }public Guid DeviceId { get; set; }public string ProviderId { get; set; }="local-folder";public string RemoteRoot { get; set; }="";public bool Enabled { get; set; }=true;public SaveSyncState State { get; set; }=SaveSyncState.NotConfigured;
    public string? BaseManifestHash { get; set; }public string? BaseContentHash { get; set; }public long LocalGeneration { get; set; }public long RemoteGeneration { get; set; }public DateTimeOffset? LastSuccessfulSyncUtc { get; set; }public string? LastError { get; set; }public Guid? PendingOperationId { get; set; }public DateTimeOffset UpdatedUtc { get; set; }=DateTimeOffset.UtcNow;
    public string? AccountId { get; set; }public string? RootFolderId { get; set; }public string? ProfileFolderId { get; set; }public string? RemoteGenerationId { get; set; }public string? HeadFileId { get; set; }public string? RemoteVersion { get; set; }public string? RemoteDisplayPath { get; set; }public DateTimeOffset? LastRemoteVerificationUtc { get; set; }
}
public sealed class SaveSyncOperation
{
    public Guid OperationId { get; set; }=Guid.NewGuid();public Guid SaveProfileId { get; set; }public Guid GameId { get; set; }public Guid DeviceId { get; set; }public string Kind { get; set; }="Check";public SaveSyncOperationState State { get; set; }=SaveSyncOperationState.Planned;public string LocalRoot { get; set; }="";public string RemoteRoot { get; set; }="";public string? ExpectedManifestHash { get; set; }public string? ResultManifestHash { get; set; }public DateTimeOffset StartedUtc { get; set; }=DateTimeOffset.UtcNow;public DateTimeOffset UpdatedUtc { get; set; }=DateTimeOffset.UtcNow;public DateTimeOffset? CompletedUtc { get; set; }public string? Error { get; set; }
}
public sealed class SaveSyncConflict
{
    public Guid ConflictId { get; set; }=Guid.NewGuid();public Guid SaveProfileId { get; set; }public Guid GameId { get; set; }public Guid DeviceId { get; set; }public string? BaseManifestHash { get; set; }public SaveSyncManifest LocalManifest { get; set; }=new();public SaveSyncManifest RemoteManifest { get; set; }=new();public string PreservedPath { get; set; }="";public DateTimeOffset CreatedUtc { get; set; }=DateTimeOffset.UtcNow;public SaveConflictResolution? Resolution { get; set; }public DateTimeOffset? ResolvedUtc { get; set; }
}
public sealed record SaveSyncCheckResult(bool Success,SaveSyncState State,SaveSyncDecision Decision,SaveSyncErrorCode ErrorCode,string Message,bool CanPlaySafely,SaveSyncManifest? LocalManifest,SaveSyncManifest? RemoteManifest,Guid? OperationId=null,Guid? ConflictId=null,IReadOnlyList<string>? Warnings=null);
public sealed record SaveSyncProgress(string Stage,string Message,long FilesProcessed=0,long TotalFiles=0,long BytesProcessed=0,long TotalBytes=0,bool CanCancel=true)
{
    public double? Percentage=>TotalBytes>0?Math.Clamp(BytesProcessed*100d/TotalBytes,0,100):TotalFiles>0?Math.Clamp(FilesProcessed*100d/TotalFiles,0,100):null;
}
public sealed class GoogleOAuthClientConfiguration
{
    public int FormatVersion { get; set; }=1;public Guid InstallationId { get; set; }=Guid.NewGuid();public string ClientId { get; set; }="";public string? ClientSecret { get; set; }public string AuthorizationEndpoint { get; set; }="";public string TokenEndpoint { get; set; }="";public DateTimeOffset ImportedUtc { get; set; }=DateTimeOffset.UtcNow;
}
public sealed class GoogleCredentialRecord
{
    public int FormatVersion { get; set; }=1;public string RefreshToken { get; set; }="";public string ClientId { get; set; }="";public string AccountId { get; set; }="";public string? DisplayName { get; set; }public string? EmailAddress { get; set; }public string? RootFolderId { get; set; }public List<string> Scopes { get; set; }=[];public DateTimeOffset AuthorizedUtc { get; set; }=DateTimeOffset.UtcNow;public DateTimeOffset? LastVerifiedUtc { get; set; }
}
public sealed record GoogleOAuthImportResult(bool Success,string Message,string? MaskedClientId=null);
public sealed record GoogleDriveAccountStatus(GoogleDriveConnectionState State,string Message,string? AccountId=null,string? DisplayName=null,string? RootFolderName=null,string? Scope=null,DateTimeOffset? LastSuccessfulAccessUtc=null,bool CanOpenRoot=false,RemoteRootState RootState=RemoteRootState.Unknown,string? EmailAddress=null);
public sealed class JunctionOperation
{
    public Guid OperationId { get; set; }=Guid.NewGuid();public Guid GameId { get; set; }public Guid SaveProfileId { get; set; }public Guid DeviceId { get; set; }
    public string SourcePath { get; set; }="";public string TargetPath { get; set; }="";public string BackupPath { get; set; }="";public string SnapshotPath { get; set; }="";public JunctionOperationState State { get; set; }=JunctionOperationState.Planned;
    public DateTimeOffset StartedUtc { get; set; }=DateTimeOffset.UtcNow;public DateTimeOffset UpdatedUtc { get; set; }=DateTimeOffset.UtcNow;public DateTimeOffset? CompletedUtc { get; set; }
    public string? ManifestHash { get; set; }public string? JunctionTarget { get; set; }public uint? ReparseTag { get; set; }public DateTimeOffset? LastVerificationUtc { get; set; }public string? FailureReason { get; set; }
}

public sealed record PathSafetyResult(PathSafetyLevel Level, string? NormalizedPath, IReadOnlyList<string> Reasons);
public sealed record SaveProfileAssociationResult(SaveProfileAssociationStatus Status, PathSafetyResult Safety, SaveProfile? Profile, string Message);
public sealed record GameLaunchPreparation(bool Success,GameLaunchErrorCode ErrorCode,string Message,string? SourcePath,string? ResolvedExecutable,string? Arguments,string? WorkingDirectory,string? ExpectedProcess,string TrustSignature,bool RequiresConfirmation,IReadOnlyList<string> Warnings);
public sealed record GameLaunchResult(bool Success,GameLaunchErrorCode ErrorCode,string Message,int? LaunchedProcessId,string? ResolvedExecutable,DateTimeOffset? StartedUtc,Guid? SessionId,IReadOnlyList<string> Warnings);
public sealed record ProcessSnapshot(int ProcessId,string ProcessName,DateTimeOffset StartUtc,string? ExecutablePath);
public sealed record ProcessDetectionQuery(DateTimeOffset NotBeforeUtc,string? ExpectedProcessName,IReadOnlyList<string> KnownExecutables,string? ExecutablePath,string? AuthorizedDirectory);
public sealed record LauncherTiming(TimeSpan DetectionWindow,TimeSpan StabilityDelay,TimeSpan PollInterval,TimeSpan HeartbeatInterval)
{
    public static LauncherTiming Default { get; }=new(TimeSpan.FromSeconds(25),TimeSpan.FromMilliseconds(750),TimeSpan.FromMilliseconds(500),TimeSpan.FromSeconds(25));
}

public sealed class Game
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public bool? AntiUacRequired { get; set; }
    public DateTimeOffset? AntiUacRequirementUpdatedUtc { get; set; }
    public string Name { get; set; } = "";
    public string SortName { get; set; } = "";
    public string? ShortDescription { get; set; }
    public string? Description { get; set; }
    public string? ExecutablePath { get; set; }
    public string? ShortcutPath { get; set; }
    public string? LaunchUri { get; set; }
    public string? Arguments { get; set; }
    public string? WorkingDirectory { get; set; }
    public string? MainProcessName { get; set; }
    public List<string> AlternativeNames { get; set; } = [];
    public List<string> KnownExecutables { get; set; } = [];
    public bool IsInstalled { get; set; }
    public bool IsFavorite { get; set; }
    public bool IsStorageOnly { get; set; }
    // Lectura compatible con bibliotecas antiguas; los valores true se migran al cargar.
    public bool IsArchived { get; set; }
    public DateTimeOffset? ArchivedUtc { get; set; }
    public bool IsRemovedFromLibrary { get; set; }
    public DateTimeOffset? LibraryStateUpdatedUtc { get; set; }
    public bool LibraryStateSyncPending { get; set; }
    public DateTimeOffset? RemoteContentDeletedUtc { get; set; }
    public bool RemoteDeletePending { get; set; }
    public string? RemoteDeleteError { get; set; }
    public List<string> Categories { get; set; } = [];
    public List<string> Genres { get; set; } = [];
    public string? Developer { get; set; }
    public string? Publisher { get; set; }
    public DateTimeOffset? ReleaseDate { get; set; }
    public List<string> Platforms { get; set; } = [];
    public string? MetadataProviderId { get; set; }
    public string? MetadataExternalId { get; set; }
    public DateTimeOffset? MetadataUpdatedUtc { get; set; }
    public HashSet<string> UserEditedMetadataFields { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public string? LocalProductName { get; set; }
    public string? LocalFileDescription { get; set; }
    public string? LocalCompanyName { get; set; }
    public string? LocalProductVersion { get; set; }
    public string? ControllerSupport { get; set; }
    public string? CoverPath { get; set; }
    public string? BackgroundPath { get; set; }
    public string? FullscreenBackgroundPath { get; set; }
    public string? LogoPath { get; set; }
    public string? IconPath { get; set; }
    public DateTimeOffset? LastPlayedUtc { get; set; }
    public TimeSpan TrackedPlayTime { get; set; }
    public TimeSpan ImportedPlayTime { get; set; }
    public int TotalSessionCount { get; set; }
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ModifiedUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class GameMetadata
{
    public string? OfficialTitle { get; init; }
    public IReadOnlyList<string> AlternativeTitles { get; init; } = [];
    public string? ProviderId { get; init; }
    public string? ExternalId { get; init; }
    public DateTimeOffset? ReleaseDate { get; init; }
    public int? Year => ReleaseDate?.Year;
    public string? Developer { get; init; }
    public string? Publisher { get; init; }
    public IReadOnlyList<string> Genres { get; init; } = [];
    public string? Description { get; init; }
    public IReadOnlyList<string> Platforms { get; init; } = [];
    public string? CoverPath { get; init; }
    public string? CoverSourceUrl { get; init; }
    public string? BackgroundPath { get; init; }
    public string? BackgroundSourceUrl { get; init; }
    public string? DescriptionSourceUrl { get; init; }
    public string? DescriptionLanguage { get; init; }
    public string? TitleSourceUrl { get; init; }
    public string? DeveloperSourceUrl { get; init; }
    public string? PublisherSourceUrl { get; init; }
    public string? ReleaseDateSourceUrl { get; init; }
    public string? PlatformsSourceUrl { get; init; }
    public string? LogoPath { get; init; }
    public string? IconPath { get; init; }
    public bool IsAdditionalContent { get; init; }
    public DateTimeOffset UpdatedUtc { get; init; } = DateTimeOffset.UtcNow;
}

public enum MetadataLookupStage { Searching,Retrying }
public sealed record MetadataLookupProgress(MetadataLookupStage Stage,int Attempt=1);
public enum MetadataFailureKind { Network,Timeout,RateLimited,Server,InvalidResponse }

public sealed class MetadataProviderException(MetadataFailureKind kind,string message,Exception? inner=null):Exception(message,inner)
{
    public MetadataFailureKind Kind { get; }=kind;
}

public sealed class GameInstallation
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid GameId { get; set; }
    public Guid DeviceId { get; set; }
    public bool IsInstalled { get; set; }
    public string? LaunchPath { get; set; }
    public string? ResolvedExecutablePath { get; set; }
    public string? ExecutablePath { get; set; }
    public string? ShortcutPath { get; set; }
    public string? LaunchUri { get; set; }
    public string? Arguments { get; set; }
    public string? WorkingDirectory { get; set; }
    public string? MainProcessName { get; set; }
    public List<string> KnownExecutables { get; set; } = [];
    public string? LaunchTrustSignature { get; set; }
    public DateTimeOffset? LaunchTrustedUtc { get; set; }
    public string LaunchBehavior { get; set; } = "Default";
    public bool ForceAntiUac { get; set; }
    public string? AntiUacTaskName { get; set; }
    public string? AntiUacRuleSignature { get; set; }
    public DateTimeOffset? AntiUacConfiguredUtc { get; set; }
    public string DetectedSource { get; set; } = "Manual";
    public DateTimeOffset? LastVerifiedUtc { get; set; }
    // Program a shortcut or script used to start, remembered once it has been deleted.
    public string? DeletedProgramPath { get; set; }
    public bool ExecutableExists { get; set; }
    public bool ShortcutExists { get; set; }
    public string? Notes { get; set; }
}

public sealed class GameCategory
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
}

public sealed record GameQuery(string? Search = null, string? Category = null, bool? Favorites = null, bool? Installed = null, bool IncludeArchived = false, string SortBy = "Name", Guid? DeviceId = null);

public sealed record ExecutableInspectionResult(
    bool Success, string Path, string SuggestedName, string? ProductName, string? FileDescription,
    string? CompanyName, string? ProductVersion, string? WorkingDirectory, string? MainProcessName,
    string? IconPath, bool IsSuspicious, bool IsBlocked, IReadOnlyList<string> Warnings);

public sealed record ShortcutInspectionResult(
    bool Success, string ShortcutPath, string? TargetPath, string? Arguments, string? WorkingDirectory,
    string? IconLocation, string? Description, LaunchTargetKind TargetKind, bool IsBroken,
    IReadOnlyList<string> Warnings);

public sealed record LaunchTargetResolution(bool Success,string LaunchPath,string? ResolvedExecutablePath,string? Arguments,string? WorkingDirectory,string? IconLocation,bool IsComplex,IReadOnlyList<string> Warnings);

public sealed class GameCandidate
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string SuggestedName { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public LaunchTargetKind Kind { get; set; }
    public string? ResolvedTarget { get; set; }
    public string? LaunchPath { get; set; }
    public string? ResolvedExecutablePath { get; set; }
    public string? Arguments { get; set; }
    public string? WorkingDirectory { get; set; }
    public string? IconPath { get; set; }
    public string DetectionSource { get; set; } = "Manual";
    public CandidateConfidence Confidence { get; set; }
    public List<string> ConfidenceReasons { get; set; } = [];
    public List<string> Warnings { get; set; } = [];
    public Guid? DuplicateGameId { get; set; }
    public string? MainProcessName { get; set; }
    public bool IsAlreadyRegistered { get; set; }
    public bool IsInstalledOnDevice { get; set; }
    public bool IsSelected { get; set; }
    public bool IsIgnored { get; set; }
    public DuplicateResolution DuplicateResolution { get; set; }
    public string? ProviderId { get; set; }
    public string? ExternalId { get; set; }
    public int? ReleaseYear { get; set; }
    public string? Developer { get; set; }
    public string? Publisher { get; set; }
    public List<string> Platforms { get; set; } = [];
    public string? Description { get; set; }
    public string? CoverPath { get; set; }
    public string? BackgroundPath { get; set; }
    public string? ThumbnailPath { get; set; }
    public string? LogoPath { get; set; }
    public string? DescriptionLanguage { get; set; }
    // Expansions and other add-ons share the words of the game they extend; they are labelled and listed after it.
    public bool IsAdditionalContent { get; set; }
    public string? PreviewImagePath => CoverPath??ThumbnailPath;
    public CandidateDetailsLoadState DetailsLoadState { get; set; }
    public bool IsRemoteCandidate => !string.IsNullOrWhiteSpace(ProviderId)&&!string.IsNullOrWhiteSpace(ExternalId);
    public bool IsManualConfiguration { get; set; }
    public string DisplayName => IsManualConfiguration?"Configurar manualmente":SuggestedName;
    public string ProviderDisplay => ProviderId?.Contains("steam",StringComparison.OrdinalIgnoreCase)==true?"Steam":string.IsNullOrWhiteSpace(DetectionSource)?"Proveedor externo":DetectionSource.Replace(" público","",StringComparison.OrdinalIgnoreCase);
    public string Provenance => IsNone?"Selección manual":DetectionSource.Equals("Nombre manual",StringComparison.OrdinalIgnoreCase)?"Nombre manual":string.IsNullOrWhiteSpace(ProviderId)?"Detectado localmente":$"{ProviderDisplay} · {(IsAdditionalContent?"Contenido adicional":MatchLevel)}";
    public string DescriptionPreview => IsRemoteCandidate&&DetailsLoadState is CandidateDetailsLoadState.NotStarted or CandidateDetailsLoadState.Loading?"Cargando información…":DetailsLoadState==CandidateDetailsLoadState.Failed?"No se pudo cargar la información.":string.IsNullOrWhiteSpace(Description)?"Sin descripción":Description;
    public string CoverAvailability => LoadingText??(DetailsLoadState==CandidateDetailsLoadState.Failed?"Conexión no disponible":string.IsNullOrWhiteSpace(CoverPath)&&string.IsNullOrWhiteSpace(ThumbnailPath)?"○ Sin portada":"● Portada");
    public string BackgroundAvailability => LoadingText??(DetailsLoadState==CandidateDetailsLoadState.Failed?"Conexión no disponible":string.IsNullOrWhiteSpace(BackgroundPath)?"○ Sin fondo":"● Fondo");
    public string DescriptionAvailability => LoadingText??(DetailsLoadState==CandidateDetailsLoadState.Failed?"Conexión no disponible":string.IsNullOrWhiteSpace(Description)?"○ Sin descripción":"● Descripción");
    public string CardCoverStatus => LoadingText??(DetailsLoadState==CandidateDetailsLoadState.Failed?"No disponible por conexión":"Sin portada");
    public string CardBackgroundStatus => LoadingText??(DetailsLoadState==CandidateDetailsLoadState.Failed?"No disponible por conexión":"Sin fondo");
    private string? LoadingText => IsRemoteCandidate&&DetailsLoadState is CandidateDetailsLoadState.NotStarted or CandidateDetailsLoadState.Loading?"Cargando información…":null;
    public double MatchScore { get; set; }
    public string DescriptionLanguageLabel => DescriptionLanguage switch{"es"=>"Descripción en español","en"=>"Descripción en inglés",_=>string.IsNullOrWhiteSpace(Description)?"":"Idioma no identificado"};
    public string MatchLevel => MatchScore >= .8 ? "Coincidencia alta" : MatchScore >= .5 ? "Coincidencia media" : "Coincidencia baja";
    public bool IsNone { get; set; }
    public bool IsExecutableDuplicate { get; set; }
    public bool HasStableDuplicateIdentity { get; set; }
    public string? ProductName { get; set; }
    public string? FileDescription { get; set; }
    public string? CompanyName { get; set; }
    public string? ProductVersion { get; set; }
}

public enum CandidateDetailsLoadState { NotStarted,Loading,Loaded,Failed }

public sealed record DiscoveryLocation(string Path, string Source, bool IsUserAuthorized, bool Recursive = true);
public sealed record DiscoveryRequest(IReadOnlyList<DiscoveryLocation> Locations, bool IncludeDefaultLocations = true, int MaxDepth = 4, int MaxFiles = 5000);
public sealed record DiscoveryProgress(int LocationsReviewed, int FilesFound, int CandidatesAccepted, int CandidatesDiscarded, int Errors, string CurrentLocation, int TypesDiscarded = 0, int DuplicatesDiscarded = 0);
public sealed record DiscoveryResult(IReadOnlyList<GameCandidate> Candidates, IReadOnlyList<string> Warnings, DiscoveryProgress Progress, bool Cancelled);
public sealed record LibraryImportSummary(int GamesCreated, int InstallationsCreated, int Duplicates, int Ignored, int Warnings, IReadOnlyList<string> Errors, IReadOnlyList<Guid> ProcessedCandidateIds);

public sealed class SaveProfile
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? GameId { get; set; }
    public string? Name { get; set; }
    public string OriginalPathTemplate { get; set; } = "";
    [JsonIgnore] public string? ExpandedOriginalPath { get; set; }
    public string? NormalizedPath { get; set; }
    public string? LocalCachePath { get; set; }
    public string? RepositoryPath { get; set; }
    public string JunctionStatus { get; set; } = "Disabled";
    public Guid? ActiveJunctionOperationId { get; set; }
    public string? JunctionTarget { get; set; }
    public string? JunctionBackupPath { get; set; }
    public string? JunctionSnapshotPath { get; set; }
    public DateTimeOffset? JunctionLastVerifiedUtc { get; set; }
    public string SnapshotStatus { get; set; } = "Disabled";
    public string SyncStatus { get; set; } = "NotImplemented";
    public string? SyncProviderName { get; set; }
    public Guid? LastSnapshotId { get; set; }
    public DateTimeOffset? LastSnapshotUtc { get; set; }
    public DateTimeOffset? LastSyncCheckUtc { get; set; }
    public string DetectionSource { get; set; } = "Manual";
    public double Confidence { get; set; }
    public bool UserConfirmed { get; set; }
    public Guid? DeviceId { get; set; }
    public PathSafetyLevel SafetyLevel { get; set; } = PathSafetyLevel.Suspicious;
    public string SafetyReason { get; set; } = "Pendiente de revisión";
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ModifiedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastPathConfirmedUtc { get; set; }
    [JsonIgnore] public string DisplayGameName { get; set; } = "Juego sin identificar";
    [JsonIgnore] public string DisplayProfileName => string.IsNullOrWhiteSpace(Name) ? "Partida principal" : Name.Trim();
    [JsonIgnore] public string DisplayDeviceName { get; set; } = "Dispositivo no identificado";
    [JsonIgnore] public string SyncActionText=>SyncStatus switch { nameof(SaveSyncState.FirstPushPending) or nameof(SaveSyncState.LocalOnly)=>"Crear primera copia segura",nameof(SaveSyncState.Conflict)=>"Revisar conflicto",nameof(SaveSyncState.RecoveryPending) or nameof(SaveSyncState.PushPending) or nameof(SaveSyncState.PullPending) or nameof(SaveSyncState.FailedSafe)=>"Reintentar sincronización",_=>"Sincronizar ahora" };
    [JsonIgnore] public string SyncStatusText=>SyncStatus switch { nameof(SaveSyncState.NotConfigured)=>"Sin copia en Google Drive",nameof(SaveSyncState.LocalOnly)=>"Sin copia en Google Drive",nameof(SaveSyncState.FirstPushPending)=>"Primera copia pendiente",nameof(SaveSyncState.Synced) or nameof(SaveSyncState.NoChanges)=>"Sistema anterior detectado",nameof(SaveSyncState.LocalChanges) or nameof(SaveSyncState.PushPending)=>"Cambios pendientes de subir",nameof(SaveSyncState.RemoteChanges) or nameof(SaveSyncState.PullPending)=>"Hay una copia más reciente en Google Drive",nameof(SaveSyncState.Offline)=>"Sin conexión: se sincronizará después",nameof(SaveSyncState.Conflict)=>"Necesita revisión: se han conservado las dos versiones",nameof(SaveSyncState.RecoveryPending) or nameof(SaveSyncState.FailedSafe)=>"La operación continúa; tus partidas siguen protegidas",_=>"Comprobando el estado de tu partida" };
}

public sealed class Device
{
    public Guid Id { get; set; } = Guid.NewGuid(); public string DisplayName { get; set; } = "";
    public string WindowsMachineName { get; set; } = ""; public DateTimeOffset RegisteredUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastSeenUtc { get; set; } = DateTimeOffset.UtcNow; public string? PreferredController { get; set; }
    public string? PreferredDisplay { get; set; } public string? PreferredAudioOutput { get; set; }
}

public sealed class GameSession
{
    public Guid Id { get; set; } = Guid.NewGuid(); public Guid GameId { get; set; } public Guid GameInstallationId { get; set; } public Guid DeviceId { get; set; }
    public DateTimeOffset StartUtc { get; set; } public DateTimeOffset? EndUtc { get; set; } public TimeSpan Duration { get; set; } public DateTimeOffset? LastHeartbeatUtc { get; set; }
    public int? LaunchedProcessId { get; set; } public int? TrackedProcessId { get; set; } public DateTimeOffset? TrackedProcessStartUtc { get; set; }
    public string? DetectedProcess { get; set; } public string? ExecutablePath { get; set; } public string LaunchType { get; set; } = "EXE";public GameSessionStatus Status { get; set; }=GameSessionStatus.Starting;
    public bool CompletedNormally { get; set; } public string? EndReason { get; set; } public bool PlayTimeApplied { get; set; }
    public Guid? PreviousSnapshotId { get; set; } public Guid? ResultingSnapshotId { get; set; }
}

public sealed class Snapshot
{
    public Guid Id { get; set; } = Guid.NewGuid(); public Guid? ParentSnapshotId { get; set; } public Guid GameId { get; set; }
    public Guid DeviceId { get; set; } public Guid? SaveProfileId { get; set; } public Guid? SessionId { get; set; } public int SchemaVersion { get; set; }=1; public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public long FileCount { get; set; } public long TotalSize { get; set; } public string? ManifestHash { get; set; }
    public string VerificationStatus { get; set; } = "NotImplemented"; public string? Reason { get; set; }
    public string? LocalPath { get; set; } public string? BaseManifestHash { get; set; } public string UploadStatus { get; set; } = "NotImplemented";
    public string ConflictStatus { get; set; } = "None";
}

public sealed class SavePathDefinition
{
    public Guid Id { get; set; } = Guid.NewGuid(); public string GameName { get; set; } = "";
    public List<string> AlternativeNames { get; set; } = []; public List<string> KnownExecutables { get; set; } = [];
    public string PortablePathTemplate { get; set; } = ""; public string? PlatformOrEdition { get; set; }
    public string Source { get; set; } = "Local"; public double Confidence { get; set; }
    public string ValidationStatus { get; set; } = "Pending"; public List<string> ExpectedFiles { get; set; } = [];
    public List<string> Exclusions { get; set; } = []; public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastVerifiedUtc { get; set; }
}

public sealed class AuditEntry
{
    public long Sequence { get; set; } public DateTimeOffset TimestampUtc { get; set; } = DateTimeOffset.UtcNow;
    public string EventType { get; set; } = ""; public Guid? GameId { get; set; } public Guid? DeviceId { get; set; }
    public string Operation { get; set; } = ""; public string? PortablePath { get; set; }
    public string? LocalPath { get; set; } public string? PreviousState { get; set; } public string? ResultingState { get; set; }
    public string Result { get; set; } = ""; public string Message { get; set; } = "";
    public Guid CorrelationId { get; set; } = Guid.NewGuid(); public string PreviousHash { get; set; } = "GENESIS";
    public string CurrentHash { get; set; } = "";
}

public sealed class FirstRunState
{
    public bool IsCompleted { get; set; } public int CurrentStep { get; set; }
    public string StorageOption { get; set; } = "Later"; public bool GameScanEnabled { get; set; }
    public bool SaveScanEnabled { get; set; } public bool LegacyImportEnabled { get; set; }
    public bool CatalogScanEnabled { get; set; } public int PendingReviewCount { get; set; }
    public DateTimeOffset? CompletedUtc { get; set; } public int WizardVersion { get; set; } = 1;
}

public sealed record LegacyImportItem(string Name, string SourcePath, string PortablePath, PathSafetyResult Safety, string? IconPath, string? ShortcutPath, bool Selected = false, string? ExecutablePath = null, Guid? DuplicateGameId = null);
public sealed record LegacyImportPreview(IReadOnlyList<LegacyImportItem> Items, IReadOnlyList<string> Warnings, IReadOnlyDictionary<string, string> Settings);
