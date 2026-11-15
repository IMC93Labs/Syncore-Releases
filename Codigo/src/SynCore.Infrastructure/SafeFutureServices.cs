using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed class DryRunJunctionService : IJunctionService
{
    private static Task<OperationResult> Result(string operation) => Task.FromResult(OperationResult.Simulated($"{operation}: no se modificó ningún junction."));
    public Task<OperationResult> AnalyzeAsync(string path, CancellationToken ct = default) => Result("Análisis Read Only");
    public Task<OperationResult> CreateAsync(string source, string target, CancellationToken ct = default) => Result("Creación Dry Run");
    public Task<OperationResult> ValidateAsync(string path, CancellationToken ct = default) => Result("Validación Dry Run");
    public Task<OperationResult> RepairAsync(string path, CancellationToken ct = default) => Result("Reparación Dry Run");
    public Task<OperationResult> RemoveAsync(string path, CancellationToken ct = default) => Result("Eliminación Dry Run");
    public Task<OperationResult> RollbackAsync(string path, CancellationToken ct = default) => Result("Rollback Dry Run");
    private static JunctionResult Dry(string message,Guid operationId=default,string? source=null,string? target=null)=>new(false,JunctionErrorCode.UnsafePath,message,source,target,null,false,operationId,["Demo no modifica el sistema de archivos."]);
    public Task<JunctionResult> InspectAsync(string path,string? expectedTarget=null,CancellationToken ct=default)=>Task.FromResult(Dry("Junction simulado en Demo.",source:path,target:expectedTarget));
    public Task<JunctionResult> PrepareAsync(JunctionPreparationRequest request,CancellationToken ct=default)=>Task.FromResult(Dry("Demo no crea junctions reales.",source:request.SourcePath,target:request.TargetPath));
    public Task<JunctionResult> VerifyAsync(Guid operationId,CancellationToken ct=default)=>Task.FromResult(Dry("Verificación simulada en Demo.",operationId));
    public Task<JunctionResult> CleanupRedundantBackupAsync(Guid operationId,CancellationToken ct=default)=>Task.FromResult(Dry("Limpieza de backup simulada en Demo.",operationId));
    public Task<JunctionResult> UnlinkKeepingProgressAsync(Guid operationId,CancellationToken ct=default)=>Task.FromResult(Dry("Desvinculación simulada en Demo.",operationId));
    public Task<JunctionResult> UnlinkLegacyManagedAsync(Guid gameId,Guid saveProfileId,string sourcePath,string targetPath,CancellationToken ct=default)=>Task.FromResult(Dry("Desvinculación heredada simulada en Demo.",source:sourcePath,target:targetPath));
    public Task<JunctionResult> ReprotectAfterUnlinkAsync(Guid operationId,CancellationToken ct=default)=>Task.FromResult(Dry("Restauración simulada en Demo.",operationId));
    public Task<JunctionResult> RestorePreviousStateAsync(Guid operationId,CancellationToken ct=default)=>Task.FromResult(Dry("Restauración simulada en Demo.",operationId));
    public Task<IReadOnlyList<JunctionResult>> RecoverIncompleteAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<JunctionResult>>([]);
    public Task<JunctionResult> CheckLaunchSafetyAsync(Guid gameId,CancellationToken ct=default)=>Task.FromResult(new JunctionResult(true,JunctionErrorCode.None,"Demo sin junction real.",null,null,null,false,Guid.Empty,[]));
    public Task<IReadOnlyList<JunctionResult>> CreatePostSessionSnapshotsAsync(Guid gameId,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<JunctionResult>>([]);
}
public sealed class DryRunSnapshotService : ISnapshotService { public Task<OperationResult> SimulateAsync(Guid gameId, CancellationToken ct = default) => Task.FromResult(OperationResult.Simulated("Snapshot simulado; no se leyó ni copió ningún save.")); }
public sealed class LocalFolderStorageProvider : ICloudStorageProvider { public string Name => "Carpeta local"; public FeatureState State => FeatureState.ReadOnly; public Task<OperationResult> CheckAsync(CancellationToken ct = default) => Task.FromResult(new OperationResult(true, State, "Proveedor local disponible; sin escrituras en esta fase.")); }
public sealed class GoogleDriveCloudStorageProvider(IGoogleDriveAccountService account,AppPaths paths) : ICloudStorageProvider { public string Name => "Google Drive directo"; public FeatureState State => paths.IsDemo?FeatureState.Mock:FeatureState.Real; public async Task<OperationResult> CheckAsync(CancellationToken ct = default) { var status=await account.TestConnectionAsync(ct);return new(status.State==GoogleDriveConnectionState.Connected,State,status.Message); } }
public sealed class MockSavePathDiscoveryService : ISavePathDiscoveryService { public Task<OperationResult> AnalyzeAsync(CancellationToken ct = default) => Task.FromResult(OperationResult.Mocked("Detección de saves simulada.")); }
public sealed class LocalSavePathCatalogService : ISavePathCatalogService { public Task<OperationResult> QueryLocalAsync(CancellationToken ct = default) => Task.FromResult(new OperationResult(true, FeatureState.ReadOnly, "Catálogo local consultado sin cambios.")); }
public sealed class MockControllerService : IControllerService { public Task<OperationResult> DetectAsync(CancellationToken ct = default) => Task.FromResult(OperationResult.Mocked("Control por mando no implementado.")); }
public sealed class MockMetadataProvider : IMetadataProvider { public Task<OperationResult> GetAsync(Game game, CancellationToken ct = default) => Task.FromResult(OperationResult.Mocked("Metadatos externos deshabilitados.")); }
public sealed class MockSystemSettingsService : ISystemSettingsService { public Task<OperationResult> OpenAsync(string setting, CancellationToken ct = default) => Task.FromResult(OperationResult.Mocked("No se cambió ningún ajuste de Windows.")); }
