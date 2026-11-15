namespace SynCore.Core;

public interface IGameRepository
{
    Task<IReadOnlyList<Game>> GetAllAsync(CancellationToken ct = default); Task<IReadOnlyList<Game>> QueryAsync(GameQuery query, CancellationToken ct = default);
    Task<Game?> GetAsync(Guid id, CancellationToken ct = default); Task UpsertAsync(Game value, CancellationToken ct = default);
    Task DeleteRecordAsync(Guid id, CancellationToken ct = default); Task<int> CountAsync(CancellationToken ct = default);
}
public interface IGameInstallationRepository
{
    Task<IReadOnlyList<GameInstallation>> GetAllAsync(CancellationToken ct = default); Task<GameInstallation?> GetAsync(Guid gameId, Guid deviceId, CancellationToken ct = default);
    Task UpsertAsync(GameInstallation value, CancellationToken ct = default); Task RemoveFromDeviceAsync(Guid gameId, Guid deviceId, CancellationToken ct = default);
}
public interface ICategoryRepository
{
    Task<IReadOnlyList<GameCategory>> GetAllAsync(CancellationToken ct = default); Task<GameCategory> CreateAsync(string name, CancellationToken ct = default);
    Task RenameAsync(Guid id, string name, CancellationToken ct = default); Task DeleteAsync(Guid id, CancellationToken ct = default);
}
public interface ISaveProfileRepository { Task<IReadOnlyList<SaveProfile>> GetAllAsync(CancellationToken ct = default); Task<IReadOnlyList<SaveProfile>> GetByGameAsync(Guid gameId, CancellationToken ct = default); Task<SaveProfile?> FindEquivalentAsync(Guid gameId,Guid deviceId,string normalizedPath,CancellationToken ct=default); Task<bool> TryAddAsync(SaveProfile value,CancellationToken ct=default); Task UpsertAsync(SaveProfile value, CancellationToken ct = default); Task DeleteAsync(Guid id,CancellationToken ct=default); Task<int> CountAsync(CancellationToken ct = default); }
public interface IDeviceRepository { }
public interface IGameSessionRepository
{
    Task<IReadOnlyList<GameSession>> GetAllAsync(CancellationToken ct=default);Task<IReadOnlyList<GameSession>> GetOpenAsync(Guid deviceId,CancellationToken ct=default);Task<GameSession?> GetActiveAsync(Guid gameId,Guid deviceId,CancellationToken ct=default);Task<GameSession?> GetAsync(Guid id,CancellationToken ct=default);Task UpsertAsync(GameSession value,CancellationToken ct=default);Task CompleteAndApplyAsync(GameSession session,Game game,CancellationToken ct=default);
}
public interface ISnapshotRepository { }
public interface ISaveSyncRepository
{
    Task<SaveSyncConfiguration?> GetConfigurationAsync(Guid profileId,CancellationToken ct=default);Task<IReadOnlyList<SaveSyncConfiguration>> GetConfigurationsAsync(CancellationToken ct=default);Task UpsertConfigurationAsync(SaveSyncConfiguration value,CancellationToken ct=default);Task RemoveConfigurationAsync(Guid profileId,CancellationToken ct=default);
    Task<SaveSyncOperation?> GetOperationAsync(Guid operationId,CancellationToken ct=default);Task<IReadOnlyList<SaveSyncOperation>> GetIncompleteOperationsAsync(CancellationToken ct=default);Task UpsertOperationAsync(SaveSyncOperation value,CancellationToken ct=default);
    Task<SaveSyncConflict?> GetConflictAsync(Guid conflictId,CancellationToken ct=default);Task<IReadOnlyList<SaveSyncConflict>> GetOpenConflictsAsync(Guid? profileId=null,CancellationToken ct=default);Task UpsertConflictAsync(SaveSyncConflict value,CancellationToken ct=default);Task UpsertSnapshotAsync(Snapshot value,CancellationToken ct=default);
}
public interface IJunctionOperationRepository
{
    Task<JunctionOperation?> GetAsync(Guid operationId,CancellationToken ct=default);Task<JunctionOperation?> GetActiveByProfileAsync(Guid profileId,CancellationToken ct=default);Task<IReadOnlyList<JunctionOperation>> GetIncompleteAsync(CancellationToken ct=default);Task<IReadOnlyList<JunctionOperation>> GetAllAsync(CancellationToken ct=default);Task UpsertAsync(JunctionOperation operation,CancellationToken ct=default);
}
public interface ISettingsRepository { Task<string?> GetAsync(string key, CancellationToken ct = default); Task SetAsync(string key, string value, CancellationToken ct = default); Task RemoveAsync(string key,CancellationToken ct=default)=>SetAsync(key,"",ct); }
public interface IFirstRunService { Task<FirstRunState> GetAsync(CancellationToken ct = default); Task SaveAsync(FirstRunState state, CancellationToken ct = default); }
public interface IAuditTrailService
{
    Task<AuditEntry> AppendAsync(AuditEntry entry, CancellationToken ct = default);
    Task<(bool IsValid, string Message, long Entries)> VerifyAsync(CancellationToken ct = default);
    Task ExportAsync(string destination, bool redactPersonalPaths, CancellationToken ct = default);
    Task<IReadOnlyList<AuditEntry>> ReadAsync(CancellationToken ct = default);
}
public interface IPathSafetyService { PathSafetyResult Evaluate(string path, bool communityOnly = false); PathSafetyResult EvaluateRecoveryJunctionSource(string path)=>Evaluate(path); string ToPortableTemplate(string path); }
public interface ILegacyImportService { Task<LegacyImportPreview> PreviewAsync(string folder, CancellationToken ct = default); Task<int> ImportAsync(IEnumerable<LegacyImportItem> selected, CancellationToken ct = default); }
public interface IExecutableInspectionService { Task<ExecutableInspectionResult> InspectAsync(string path, Guid? gameId = null, CancellationToken ct = default); }
public interface IShortcutInspectionService { Task<ShortcutInspectionResult> InspectAsync(string path, CancellationToken ct = default); }
public interface ILaunchTargetResolver { Task<LaunchTargetResolution> ResolveAsync(string launchPath,CancellationToken ct=default); }
public interface IGameDiscoveryService
{
    IReadOnlyList<DiscoveryLocation> GetDefaultLocations();
    Task<GameCandidate> InspectManualAsync(string pathOrUri, CancellationToken ct = default);
    Task<DiscoveryResult> AnalyzeAsync(DiscoveryRequest request, IProgress<DiscoveryProgress>? progress = null, CancellationToken ct = default);
}
public interface ILibraryAssetService { Task<string> CopyAsync(Guid gameId, string sourcePath, string kind, CancellationToken ct = default); }
public interface ILibraryService
{
    Guid CurrentDeviceId { get; }
    Task<Game> SaveAsync(Game game, GameInstallation? installation, CancellationToken ct = default);
    Task SetFavoriteAsync(Guid gameId, bool value, CancellationToken ct = default);
    Task RemoveFromLibraryAsync(Guid gameId, CancellationToken ct = default);
    Task MarkRemoteContentDeletedAsync(Guid gameId, CancellationToken ct = default);
    Task<Game?> FindRestorableAsync(Game identity, CancellationToken ct = default);
    Task<Game?> FindByExternalIdentityAsync(string providerId,string externalId,CancellationToken ct=default);
    Task RenameCategoryAsync(Guid categoryId, string name, CancellationToken ct = default);
    PathSafetyResult EvaluateSavePath(string path);
    string GetPortableSavePath(string path);
    Task<SaveProfileAssociationResult> AssociateSavePathAsync(Guid gameId, string path, bool confirmSuspicious, CancellationToken ct = default);
    Task<LibraryImportSummary> ImportCandidatesAsync(IEnumerable<GameCandidate> candidates, CancellationToken ct = default);
    Task<Guid?> ImportLegacyAsync(LegacyImportItem item, CancellationToken ct = default);
}
public interface ISavePathDiscoveryService { Task<OperationResult> AnalyzeAsync(CancellationToken ct = default); }
public interface ISavePathCatalogService { Task<OperationResult> QueryLocalAsync(CancellationToken ct = default); }
public interface IJunctionService
{
    Task<OperationResult> AnalyzeAsync(string path, CancellationToken ct = default); Task<OperationResult> CreateAsync(string source, string target, CancellationToken ct = default);
    Task<OperationResult> ValidateAsync(string path, CancellationToken ct = default); Task<OperationResult> RepairAsync(string path, CancellationToken ct = default);
    Task<OperationResult> RemoveAsync(string path, CancellationToken ct = default); Task<OperationResult> RollbackAsync(string path, CancellationToken ct = default);
    Task<JunctionResult> InspectAsync(string path,string? expectedTarget=null,CancellationToken ct=default);
    Task<JunctionResult> PrepareAsync(JunctionPreparationRequest request,CancellationToken ct=default);
    Task<JunctionResult> VerifyAsync(Guid operationId,CancellationToken ct=default);
    Task<JunctionResult> CleanupRedundantBackupAsync(Guid operationId,CancellationToken ct=default);
    Task<JunctionResult> UnlinkKeepingProgressAsync(Guid operationId,CancellationToken ct=default);
    Task<JunctionResult> UnlinkLegacyManagedAsync(Guid gameId,Guid saveProfileId,string sourcePath,string targetPath,CancellationToken ct=default);
    Task<JunctionResult> ReprotectAfterUnlinkAsync(Guid operationId,CancellationToken ct=default);
    Task<JunctionResult> RestorePreviousStateAsync(Guid operationId,CancellationToken ct=default);
    Task<IReadOnlyList<JunctionResult>> RecoverIncompleteAsync(CancellationToken ct=default);
    Task<JunctionResult> CheckLaunchSafetyAsync(Guid gameId,CancellationToken ct=default);
    Task<IReadOnlyList<JunctionResult>> CreatePostSessionSnapshotsAsync(Guid gameId,CancellationToken ct=default);
}
public interface ISnapshotService { Task<OperationResult> SimulateAsync(Guid gameId, CancellationToken ct = default); }
public interface ISaveSyncProvider
{
    string ProviderId { get; }
    bool UsesLocalFileSystem=>true;bool CanHandleRemote(string remoteRoot)=>true;string GetDisplayRemoteRoot(string remoteRoot)=>remoteRoot;
    Task<SaveSyncProviderResult> CheckAvailabilityAsync(string remoteRoot,CancellationToken ct=default);Task<SaveSyncProviderResult> CheckCapabilitiesAsync(string remoteRoot,bool allowCreate,CancellationToken ct=default);
    Task<SaveSyncProviderResult<SaveSyncManifest>> ReadManifestAsync(string remoteRoot,CancellationToken ct=default);Task<SaveSyncProviderResult<SaveSyncManifest>> InventoryAsync(string root,Guid gameId,Guid profileId,Guid deviceId,long generation,string? parentManifestHash,Guid? sessionId,CancellationToken ct=default);
    Task<SaveSyncProviderResult> UploadToStagingAsync(SaveSyncTransferRequest request,CancellationToken ct=default);Task<SaveSyncProviderResult> PromoteUploadAsync(SaveSyncTransferRequest request,CancellationToken ct=default);Task<SaveSyncProviderResult> DownloadToStagingAsync(SaveSyncTransferRequest request,CancellationToken ct=default);Task<SaveSyncProviderResult> PreserveConflictAsync(Guid conflictId,string remoteRoot,string localRoot,SaveSyncManifest localManifest,SaveSyncManifest remoteManifest,CancellationToken ct=default);
}
public interface IRemoteLayoutMigrationCommitter { Task CommitMigrationAsync(string remoteRoot,CancellationToken ct=default); }
public interface IGoogleCredentialStore
{
    Task SaveClientConfigurationAsync(GoogleOAuthClientConfiguration value,CancellationToken ct=default);Task<GoogleOAuthClientConfiguration?> LoadClientConfigurationAsync(CancellationToken ct=default);Task DeleteClientConfigurationAsync(CancellationToken ct=default);
    Task SaveCredentialAsync(GoogleCredentialRecord value,CancellationToken ct=default);Task<GoogleCredentialRecord?> LoadCredentialAsync(CancellationToken ct=default);Task DeleteCredentialAsync(CancellationToken ct=default);
}
public interface IGoogleDriveAccountService
{
    Task<GoogleOAuthImportResult> ImportDesktopConfigurationAsync(string absoluteJsonPath,CancellationToken ct=default);Task<GoogleDriveAccountStatus> GetStatusAsync(CancellationToken ct=default);Task<GoogleDriveAccountStatus> ConnectAsync(CancellationToken ct=default);Task<GoogleDriveAccountStatus> TestConnectionAsync(CancellationToken ct=default);Task DisconnectAsync(CancellationToken ct=default);Task<GoogleDriveAccountStatus> RevokeAsync(CancellationToken ct=default);Task ForgetConfigurationAsync(CancellationToken ct=default);Task<string> GetProfileRemoteLocatorAsync(Guid profileId,CancellationToken ct=default);Task<string> GetProfileRemoteLocatorAsync(Guid profileId,Guid gameId,string gameName,string profileName,CancellationToken ct=default);Uri? GetVerifiedRootBrowserUri();
}
public interface ISaveSyncService
{
    string GetControlledCachePath(Guid gameId,Guid profileId);Task<SaveSyncCheckResult> ConfigureAsync(Guid profileId,string remoteRoot,bool confirmed,CancellationToken ct=default);Task<SaveSyncCheckResult> CheckAsync(Guid profileId,CancellationToken ct=default);Task<SaveSyncCheckResult> SynchronizeAsync(Guid profileId,bool confirmInitial=false,bool gameRunning=false,CancellationToken ct=default,IProgress<SaveSyncProgress>? progress=null);Task<SaveSyncCheckResult> PrepareForLaunchAsync(Guid gameId,bool confirmInitial=false,CancellationToken ct=default,IProgress<SaveSyncProgress>? progress=null);Task<IReadOnlyList<SaveSyncCheckResult>> SynchronizeAfterSessionAsync(Guid gameId,Guid sessionId,CancellationToken ct=default,IProgress<SaveSyncProgress>? progress=null);Task<SaveSyncCheckResult> ResolveConflictAsync(Guid conflictId,SaveConflictResolution resolution,bool keepLocalActive=true,CancellationToken ct=default);Task<IReadOnlyList<SaveSyncCheckResult>> RecoverIncompleteAsync(CancellationToken ct=default);Task DisconnectAsync(Guid profileId,bool forget,CancellationToken ct=default);
}
public interface ICloudStorageProvider { string Name { get; } FeatureState State { get; } Task<OperationResult> CheckAsync(CancellationToken ct = default); }
public interface IGameLauncherService
{
    event EventHandler<GameSession>? SessionChanged;
    GameSession? ActiveSession { get; }
    Task<GameLaunchPreparation> PrepareAsync(Game game,GameInstallation installation,CancellationToken ct=default);
    Task ConfirmAsync(GameInstallation installation,GameLaunchPreparation preparation,CancellationToken ct=default);
    Task CancelAsync(Game game,CancellationToken ct=default);
    Task<GameLaunchResult> LaunchAsync(Game game,GameInstallation installation,CancellationToken ct=default);
    Task<IReadOnlyList<GameSession>> RecoverAsync(CancellationToken ct=default);
    Task PrepareForShutdownAsync(CancellationToken ct=default);
}
public interface IProcessRuntime
{
    ProcessSnapshot Start(string executable,string? arguments,string workingDirectory);
    ProcessSnapshot? TryGet(int processId);
    IReadOnlyList<ProcessSnapshot> FindCandidates(ProcessDetectionQuery query);
}
public interface IControllerService { Task<OperationResult> DetectAsync(CancellationToken ct = default); }
public interface IMetadataProvider { Task<OperationResult> GetAsync(Game game, CancellationToken ct = default); }
/// <summary>Contrato extensible para buscar y enriquecer juegos mediante fuentes externas.</summary>
public interface IGameMetadataProvider
{
    string ProviderId { get; }
    Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default);
    Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default);
}

public interface IProgressiveGameMetadataProvider:IGameMetadataProvider
{
    Task<GameMetadata?> GetDetailsAsync(string externalId,IProgress<MetadataLookupProgress>? progress,CancellationToken ct=default);
}
public interface IRefreshableGameMetadataProvider:IGameMetadataProvider
{
    Task<GameMetadata?> RefreshDetailsAsync(string externalId,IProgress<MetadataLookupProgress>? progress=null,CancellationToken ct=default);
}
public interface IFallbackGameMetadataSearchProvider
{
    Task<IReadOnlyList<GameCandidate>> SearchFallbackAsync(string query,CancellationToken ct=default);
}
public interface IDescriptionTranslator
{
    Task<string?> TranslateToSpanishAsync(string text,string sourceLanguage,CancellationToken ct=default);
}
public interface ISystemSettingsService { Task<OperationResult> OpenAsync(string setting, CancellationToken ct = default); }
