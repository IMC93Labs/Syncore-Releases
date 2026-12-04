using System.Collections.ObjectModel;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;

namespace SynCore.App;

public sealed class MainViewModel : INotifyPropertyChanged
{
    private readonly IGameRepository games; private readonly IGameInstallationRepository installations; private readonly IGameSessionRepository sessions;private readonly ISettingsRepository settings;private readonly IGameLauncherService launcher;private readonly ProtectedGameLaunchCoordinator protectedLauncher;private readonly UnprotectedPlayWarningService unprotectedWarnings;private readonly ICategoryRepository categoryRepository; private readonly ISaveProfileRepository profiles;private readonly IJunctionService junctions;private readonly ISaveSyncService saveSync;private readonly IGoogleDriveAccountService googleDrive; private readonly IAuditTrailService audit; private readonly ILegacyImportService legacy; private readonly ILibraryService library; private readonly IGameDiscoveryService discovery; private readonly IExecutableInspectionService executables;private readonly GameBindingService binding;private readonly GameCloudStatusService cloudStatus;private readonly LegacyCloudMigrationService migration;private readonly ICloudStateRepository cloudState;private readonly BackgroundPreferencesService background;private readonly IRemoteLibraryService remoteLibrary;private readonly IRemoteGameDeletionService remoteGameDeletion=null!;private readonly IConfigureThisDeviceService configureDevice;private readonly DispatcherTimer sessionTimer;
    private readonly AppPaths paths;private readonly ISaveHealthCheckService saveHealth;private readonly ISafeSaveRepairService saveRepair;private readonly ISafeRemoteSaveRecoveryService remoteSaveRecovery;private readonly AntiUacService antiUac;private readonly TransferCenterService transfers;private readonly IPublicReleaseUpdater? updater;private readonly StartupUpdateCheckCoordinator? startupUpdateCheck;private readonly ResilientCloudEngine cloudEngine;private readonly IConsoleShellService? consoleShell;private readonly OldSaveImportService? oldSaveImport;private readonly OldSaveActivationService? oldSaveActivation;private readonly SaveSetPathMigrationService? pathMigration;private readonly IRemoteRecoveryJournal? recoveryJournal;private readonly CloudCurrentVerificationService? currentVerifier;private readonly OsdSettings validationOsd=new();
    private long libraryRefreshGeneration;
    private readonly ConcurrentDictionary<Guid,byte> remoteDeleteWork=[];
    private readonly ConcurrentDictionary<Guid,(int Attempts,DateTimeOffset RetryAfter)> remoteDeleteCleanupRetry=[];
    internal Task LibraryRefreshCompletion{get;private set;}=Task.CompletedTask;
    private long BeginLibraryRefresh()=>Interlocked.Increment(ref libraryRefreshGeneration);
    private bool IsCurrentLibraryRefresh(long generation)=>generation==Volatile.Read(ref libraryRefreshGeneration);
    private readonly SemaphoreSlim saveAssociationGate=new(1,1);private readonly SaveRepairOperationCoordinator repairCoordinator=new();private readonly StartupRefreshCoordinator startupRefresh=new();private readonly CloudHealthRefreshTracker cloudHealthRefreshTracker=new();private readonly Task initialPresentationReady;private readonly TaskCompletionSource firstFrame=new(TaskCreationOptions.RunContinuationsAsynchronously);private readonly TaskCompletionSource initialLocalLibraryReady=new(TaskCreationOptions.RunContinuationsAsynchronously);private Task<UpdateCheckResult?>? startupUpdatePresentation;private bool remoteLibrarySynchronized;private readonly Dictionary<Guid,SaveHealthResult> saveHealthResults=[];
    private string currentPage="Library",status="Preparado",legacyFolder,searchText="",libraryFilter="Todos",librarySort="Nombre",discoveryFolder="",discoveryProgress="Sin análisis",discoveryScope="Alcance: todavía no definido",discoverySummary="Sin diagnóstico disponible",manualUri="",categoryRenameName="",launchBehavior="Minimizar SYNCORE",googleDriveConfigurationStatus="Preparado para configurar Google Drive.",syncProgressMessage="Partidas protegidas",autoStartStatusText="Inicio con Windows desactivado.",updateStatus="Actualizaciones: sin comprobar.";private GameCategory? selectedCategory;private CancellationTokenSource? discoveryCancellation;private CancellationTokenSource? syncCancellation;private bool includeSubfolders;private bool lastDiscoveryUsedDefaults;private bool hasDiscoveryScope;private bool isLaunchBusy;private bool isSyncBusy;private bool isSyncProgressIndeterminate=true;private double syncProgressValue,updateProgress;private bool isGoogleDriveConfigurationBusy,isUpdateBusy,isUpdateProgressIndeterminate=true,updateAvailable,canUpdateAnyway;private GameSession? activeSession;private bool startWithWindows,startMinimized=true,minimizeToTray=true,showTrayNotice=true,backgroundLoaded,autoStartNeedsRepair,showAdvancedOptions,antiUacEnabled,antiUacLoaded;private UpdateCheckResult? pendingUpdate;private UpdateDownloadResult? downloadedUpdate;private SetupUpdatePlan? pendingInstallPlan;
    public MainViewModel(IGameRepository games,IGameInstallationRepository installations,IGameSessionRepository sessions,ISettingsRepository settings,IGameLauncherService launcher,ProtectedGameLaunchCoordinator protectedLauncher,UnprotectedPlayWarningService unprotectedWarnings,ICategoryRepository categoryRepository,ISaveProfileRepository profiles,IJunctionService junctions,ISaveSyncService saveSync,IGoogleDriveAccountService googleDrive,IAuditTrailService audit,ILegacyImportService legacy,ILibraryService library,IGameDiscoveryService discovery,IExecutableInspectionService executables,GameBindingService binding,GameCloudStatusService cloudStatus,LegacyCloudMigrationService migration,ICloudStateRepository cloudState,BackgroundPreferencesService background,IRemoteLibraryService remoteLibrary,IRemoteGameDeletionService remoteGameDeletion,IConfigureThisDeviceService configureDevice,ISaveHealthCheckService saveHealth,ISafeSaveRepairService saveRepair,ISafeRemoteSaveRecoveryService remoteSaveRecovery,AppPaths paths,AntiUacService antiUac,TransferCenterService transfers,IPublicReleaseUpdater updater,ResilientCloudEngine cloudEngine,IConsoleShellService consoleShell,StartupUpdateCheckCoordinator? sharedStartupUpdateCheck=null,OldSaveImportService? oldSaveImport=null,OldSaveActivationService? oldSaveActivation=null,SaveSetPathMigrationService? pathMigration=null,IRemoteRecoveryJournal? recoveryJournal=null,CloudCurrentVerificationService? currentVerifier=null)
    {
        ObserveCloudIssuePresentation();
        this.games=games;this.installations=installations;this.sessions=sessions;this.settings=settings;this.launcher=launcher;this.protectedLauncher=protectedLauncher;this.unprotectedWarnings=unprotectedWarnings;this.categoryRepository=categoryRepository;this.profiles=profiles;this.junctions=junctions;this.saveSync=saveSync;this.googleDrive=googleDrive;this.audit=audit;this.legacy=legacy;this.library=library;this.discovery=discovery;this.executables=executables;this.binding=binding;this.cloudStatus=cloudStatus;this.migration=migration;this.cloudState=cloudState;this.background=background;this.remoteLibrary=remoteLibrary;this.remoteGameDeletion=remoteGameDeletion;this.configureDevice=configureDevice;this.saveHealth=saveHealth;this.saveRepair=saveRepair;this.remoteSaveRecovery=remoteSaveRecovery;this.paths=paths;this.antiUac=antiUac;this.transfers=transfers;this.updater=updater;this.cloudEngine=cloudEngine;this.consoleShell=consoleShell;if(consoleShell is not null)consoleShell.PreferencesChanged+=SharedOsdPreferencesChanged;this.oldSaveImport=oldSaveImport;this.oldSaveActivation=oldSaveActivation;this.pathMigration=pathMigration;this.recoveryJournal=recoveryJournal;this.currentVerifier=currentVerifier;cloudEngine.RecoveryStateChanged+=CloudEngine_RecoveryStateChanged;transfers.Changed+=Transfers_Changed;legacyFolder=FindLegacyFolder();DefaultLocationsSummary="Ubicaciones habituales: "+string.Join(", ",discovery.GetDefaultLocations().Select(value=>value.Source));
        NavigateCommand=new RelayCommand(value=>CurrentPage=value?.ToString()??"Home");RefreshCommand=new AsyncRelayCommand(RefreshAsync);PreviewLegacyCommand=new AsyncRelayCommand(PreviewLegacyAsync);ImportLegacyCommand=new AsyncRelayCommand(ImportLegacyAsync);AnalyzeFolderCommand=new AsyncRelayCommand(AnalyzeSelectedFolderAsync);AnalyzeDefaultLocationsCommand=new AsyncRelayCommand(AnalyzeDefaultLocationsAsync);AnalyzeGamesCommand=AnalyzeFolderCommand;ReanalyzeCommand=new AsyncRelayCommand(ReanalyzeAsync);ClearResultsCommand=new AsyncRelayCommand(async()=>await ClearResultsAsync());CancelAnalysisCommand=new RelayCommand(_=>discoveryCancellation?.Cancel(),_=>IsAnalyzing);ImportCandidatesCommand=new AsyncRelayCommand(ImportCandidatesAsync);SelectHighConfidenceCommand=new RelayCommand(_=>SelectHighConfidence());DeselectCandidatesCommand=new RelayCommand(_=>DeselectCandidates());ToggleFavoriteCommand=new AsyncRelayCommand(ToggleFavoriteAsync);RemoveFromLibraryCommand=new AsyncRelayCommand(value=>RemoveFromLibraryWithOptionsAsync(value));RetryRemoteDeleteCommand=new AsyncRelayCommand(RetryRemoteDeleteAsync);IgnoreCandidateCommand=new RelayCommand(IgnoreCandidate);RenameCategoryCommand=new AsyncRelayCommand(RenameCategoryAsync);
        startupUpdateCheck=sharedStartupUpdateCheck??new(updater);CheckSaveHealthCommand=new AsyncRelayCommand(CheckSaveHealthAsync);RepairSaveHealthCommand=new AsyncRelayCommand(RepairSaveHealthAsync);RepairAllSafeSaveHealthCommand=new AsyncRelayCommand(RepairAllSafeSaveHealthAsync);RepairAutoStartCommand=new AsyncRelayCommand(RepairAutoStartAsync);CheckUpdatesCommand=new AsyncRelayCommand(CheckUpdatesManualAsync);UpdateNowCommand=new AsyncRelayCommand(UpdateNowAsync);UpdateAnywayCommand=new AsyncRelayCommand(UpdateAnywayAsync);launcher.SessionChanged+=Launcher_SessionChanged;sessionTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};sessionTimer.Tick+=(_,_)=>{OnChanged(nameof(ActiveSessionElapsed));OnChanged(nameof(ActiveSessionStatus));};sessionTimer.Start();_=LoadLaunchBehaviorAsync();_=LoadAntiUacAsync();_=LoadBackgroundPreferencesAsync();_=LoadRemoteDeletePendingAsync();initialPresentationReady=InitializeAfterFirstFrameAsync();
    }
    internal MainViewModel(bool startupValidation,AppPaths? validationPaths=null,IConfigureThisDeviceService? validationConfigureDevice=null,IPublicReleaseUpdater? validationUpdater=null,Task? validationInitialization=null,IConsoleShellService? validationConsoleShell=null,IRemoteRecoveryJournal? validationRecoveryJournal=null)
    {
        ObserveCloudIssuePresentation();
        games=null!;installations=null!;sessions=null!;settings=null!;launcher=null!;protectedLauncher=null!;unprotectedWarnings=null!;categoryRepository=null!;profiles=null!;junctions=null!;saveSync=null!;googleDrive=null!;audit=null!;legacy=null!;library=null!;discovery=null!;executables=null!;binding=null!;cloudStatus=null!;migration=null!;cloudState=null!;background=null!;remoteLibrary=null!;saveHealth=null!;saveRepair=null!;remoteSaveRecovery=null!;antiUac=null!;updater=validationUpdater;startupUpdateCheck=updater is null?null:new(updater);cloudEngine=null!;transfers=new();configureDevice=validationConfigureDevice!;recoveryJournal=validationRecoveryJournal;paths=validationPaths!;consoleShell=validationConsoleShell;if(consoleShell is not null)consoleShell.PreferencesChanged+=SharedOsdPreferencesChanged;legacyFolder="";DefaultLocationsSummary="Validación de arranque";sessionTimer=new DispatcherTimer();initialPresentationReady=validationInitialization??Task.CompletedTask;
        NavigateCommand=new RelayCommand(value=>CurrentPage=value?.ToString()??"Home");var noOp=new RelayCommand(_=>{});RefreshCommand=noOp;PreviewLegacyCommand=noOp;ImportLegacyCommand=noOp;AnalyzeGamesCommand=noOp;AnalyzeFolderCommand=noOp;AnalyzeDefaultLocationsCommand=noOp;ReanalyzeCommand=noOp;ClearResultsCommand=noOp;CancelAnalysisCommand=noOp;ImportCandidatesCommand=noOp;SelectHighConfidenceCommand=noOp;DeselectCandidatesCommand=noOp;ToggleFavoriteCommand=noOp;RemoveFromLibraryCommand=noOp;RetryRemoteDeleteCommand=noOp;IgnoreCandidateCommand=noOp;RenameCategoryCommand=noOp;CheckSaveHealthCommand=noOp;RepairSaveHealthCommand=noOp;RepairAllSafeSaveHealthCommand=noOp;RepairAutoStartCommand=noOp;CheckUpdatesCommand=noOp;UpdateNowCommand=noOp;UpdateAnywayCommand=noOp;
    }
    private IReadOnlyList<LibraryGameItem> cloudIssueLibraryItems=[];
    internal LibraryGameItem? FindCloudIssueGame(Guid gameId)=>cloudIssueLibraryItems.FirstOrDefault(item=>item.Game.Id==gameId)??LibraryGames.FirstOrDefault(item=>item.Game.Id==gameId);
    public IReadOnlyList<CloudGameIssueItem> CloudIssueGames=>CloudGames.Select(status=>new CloudGameIssueItem(status)).OrderBy(row=>row.SortOrder).ThenBy(row=>row.Status.GameName,StringComparer.CurrentCultureIgnoreCase).ToArray();
    public CloudIssueSummary CloudIssuesSummary=>CloudIssueSummary.From(CloudGames);
    private void ObserveCloudIssuePresentation()=>CloudGames.CollectionChanged+=(_,_)=>{OnChanged(nameof(CloudIssueGames));OnChanged(nameof(CloudIssuesSummary));};
    internal async Task RefreshCloudIssueStatusAsync(){Replace(CloudGames,await cloudStatus.GetAllAsync());}
    internal Task RepairCloudHealthAsync(LibraryGameItem item)=>RepairSaveHealthAsync(item);
    public event PropertyChangedEventHandler? PropertyChanged;
    public string CurrentPage{get=>currentPage;set{if(currentPage==value)return;currentPage=value;OnChanged();foreach(var name in new[]{nameof(IsHome),nameof(IsDashboard),nameof(IsGames),nameof(IsLibrary),nameof(IsDiscovery),nameof(IsProfiles),nameof(IsImport),nameof(IsSync),nameof(IsAudit),nameof(IsSettings),nameof(IsAdvanced),nameof(IsSettingsGroup),nameof(IsConsole),nameof(IsAbout)})OnChanged(name);}}
    public bool IsHome=>CurrentPage=="Home";public bool IsDashboard=>IsHome;public bool IsGames=>CurrentPage is "Library" or "Discovery" or "Import";public bool IsLibrary=>CurrentPage=="Library";public bool IsDiscovery=>CurrentPage=="Discovery";public bool IsProfiles=>CurrentPage=="Profiles";public bool IsImport=>CurrentPage=="Import";public bool IsSync=>CurrentPage=="Sync";public bool IsAudit=>CurrentPage=="Audit";public bool IsSettings=>CurrentPage=="Settings";public bool IsAdvanced=>CurrentPage=="Advanced";public bool IsSettingsGroup=>CurrentPage is "Settings" or "Advanced" or "Audit";public bool IsConsole=>CurrentPage=="Console";public bool IsAbout=>CurrentPage=="About";
    public bool AntiUacEnabled{get=>antiUacEnabled;set{if(antiUacEnabled==value)return;antiUacEnabled=value;OnChanged();if(antiUacLoaded)_=antiUac.SetEnabledAsync(value);}}
    public bool ShowSyncNotifications{get=>transfers.NotificationsEnabled;set{if(value==transfers.NotificationsEnabled)return;_=transfers.SetNotificationsEnabledAsync(value);OnChanged();}}
    private OsdSettings Osd=>consoleShell?.Preferences.Osd??validationOsd;
    public IReadOnlyList<string> OsdModeOptions{get;}=["Desactivado","SYNCORE","RTSS","Automático"];
    public int OsdSizePercent {get=>Osd.SizePercent;set{var size=Math.Clamp(value,75,150);if(Osd.SizePercent==size)return;Osd.SizePercent=size;SaveOsd(nameof(OsdSizePercent));}}
    public IReadOnlyList<string> OsdPositionOptions{get;}=["Superior izquierda","Superior derecha","Inferior izquierda","Inferior derecha"];
    public string OsdModeSelection{get=>Osd.Mode switch{Services.OsdMode.Own=>"SYNCORE",Services.OsdMode.Rtss=>"RTSS",Services.OsdMode.Auto=>"Automático",_=>"Desactivado"};set{var mode=value switch{"SYNCORE"=>Services.OsdMode.Own,"RTSS"=>Services.OsdMode.Rtss,"Automático"=>Services.OsdMode.Auto,_=>Services.OsdMode.Disabled};if(Osd.Mode==mode)return;Osd.Mode=mode;SaveOsd(nameof(OsdModeSelection));}}
    public string OsdPositionSelection{get=>Osd.Position switch{OsdPosition.TopLeft=>"Superior izquierda",OsdPosition.BottomLeft=>"Inferior izquierda",OsdPosition.BottomRight=>"Inferior derecha",_=>"Superior derecha"};set{var position=value switch{"Superior izquierda"=>OsdPosition.TopLeft,"Inferior izquierda"=>OsdPosition.BottomLeft,"Inferior derecha"=>OsdPosition.BottomRight,_=>OsdPosition.TopRight};if(Osd.Position==position)return;Osd.Position=position;SaveOsd(nameof(OsdPositionSelection));}}
    public bool OsdShowGpuTemperature{get=>Osd.ShowGpuTemperature;set{if(Osd.ShowGpuTemperature==value)return;Osd.ShowGpuTemperature=value;SaveOsd();}}public bool OsdShowCpuTemperature{get=>Osd.ShowCpuTemperature;set{if(Osd.ShowCpuTemperature==value)return;Osd.ShowCpuTemperature=value;SaveOsd();}}
    public bool OsdShowFps{get=>Osd.ShowFps;set{if(Osd.ShowFps==value)return;Osd.ShowFps=value;SaveOsd();}}public bool OsdShowFrameTime{get=>Osd.ShowFrameTime;set{if(Osd.ShowFrameTime==value)return;Osd.ShowFrameTime=value;SaveOsd();}}public bool OsdShowCpu{get=>Osd.ShowCpu;set{if(Osd.ShowCpu==value)return;Osd.ShowCpu=value;SaveOsd();}}public bool OsdShowGpu{get=>Osd.ShowGpu;set{if(Osd.ShowGpu==value)return;Osd.ShowGpu=value;SaveOsd();}}public bool OsdShowRam{get=>Osd.ShowRam;set{if(Osd.ShowRam==value)return;Osd.ShowRam=value;SaveOsd();}}public bool OsdShowVram{get=>Osd.ShowVram;set{if(Osd.ShowVram==value)return;Osd.ShowVram=value;SaveOsd();}}
    private void SharedOsdPreferencesChanged(object? sender,EventArgs e){var dispatcher=System.Windows.Application.Current?.Dispatcher;if(dispatcher is not null&&!dispatcher.CheckAccess()){dispatcher.BeginInvoke(()=>SharedOsdPreferencesChanged(sender,e));return;}OnChanged(nameof(OsdPositionSelection));OnChanged(nameof(OsdSizePercent));OnChanged(nameof(OsdShowGpuTemperature));OnChanged(nameof(OsdShowCpuTemperature));}
    private void SaveOsd([CallerMemberName]string? property=null){OnChanged(property);if(property==nameof(OsdModeSelection))OnChanged(nameof(OsdRtssStatus));if(consoleShell is not null)_=consoleShell.SavePreferencesAsync();}
    public string OsdRtssStatus=>PerformanceOverlayService.InspectLocal(consoleShell?.Preferences.PerformanceOverlayHotkey??PerformanceOverlayService.Automatic).RtssRoot is not null?"RTSS disponible.":"RTSS no está disponible; Automático usará SYNCORE.";
    internal void ReportOldSaveImportResult(string message)=>Status=message;
    public int GameCount{get;private set;}public int ProfileCount{get;private set;}public string AuditStatus{get;private set;}="Pendiente";public bool IsDemoMode=>App.IsDemo;public bool IsNormalMode=>!App.IsDemo;public string ModeLabel=>App.IsDemo?"MODO DEMO — DATOS AISLADOS":"MODO NORMAL";public string SidebarIdentity=>ResolveSidebarIdentity(GoogleDriveStatus,Environment.UserName);public string SidebarIdentityStatus=>IsGoogleDriveConnected?"Google Drive conectado":"⚠ Sin Google Drive";public string Status{get=>status;private set{status=value;OnChanged();}}
    public string ProductDisplayName=>ProductIdentity.DisplayName;public string HeaderVersionLabel=>AppVersionInfo.HeaderLabel;public string FooterVersionLabel=>AppVersionInfo.FooterLabel;public string AboutVersionTitle=>AppVersionInfo.AboutTitle;public string AboutPhaseDescription=>AppVersionInfo.AboutDescription;
    public string InstalledVersionText=>$"Versión instalada: {AppVersionInfo.Version}";public string UpdateStatus{get=>updateStatus;private set{updateStatus=value;OnChanged();}}public bool IsUpdateBusy{get=>isUpdateBusy;private set{isUpdateBusy=value;OnChanged();OnChanged(nameof(IsUpdateIdle));}}public bool IsUpdateIdle=>!IsUpdateBusy;public bool IsUpdateProgressIndeterminate{get=>isUpdateProgressIndeterminate;private set{isUpdateProgressIndeterminate=value;OnChanged();}}public double UpdateProgress{get=>updateProgress;private set{updateProgress=value;OnChanged();}}public bool UpdateAvailable{get=>updateAvailable;private set{updateAvailable=value;OnChanged();OnChanged(nameof(UpdateButtonText));}}public bool CanUpdateAnyway{get=>canUpdateAnyway;private set{canUpdateAnyway=value;OnChanged();}}public string UpdateButtonText=>UpdateAvailable?"Actualizar ahora":"Buscar actualizaciones";
    public string? AvailableUpdateVersion=>pendingUpdate?.Manifest?.Version;public string? AvailableUpdateNotes=>pendingUpdate?.Notes;internal UpdateCheckResult? PreparedUpdateForConsole=>pendingUpdate;
    public string DataProfilePath=>paths?.Root??"Validación de arranque";public string DataProfileType=>paths?.ProfileType??"Perfil de validación";public string DataDatabasePath=>paths?.DatabasePath??"";public string DataLogsPath=>paths?.LogsDirectory??"";public string DataMachineId=>paths?.CurrentDeviceId.ToString("D")??"";
    internal IGoogleDriveAccountService GoogleDriveAccountService=>googleDrive;
    internal IRemoteLibraryService RemoteLibraryService=>remoteLibrary;
    // Asked to the repository: the library list may be filtered and would hide installed games.
    private IReadOnlySet<Guid>? shownAsInstalled;
    private bool installationCheckRunning;
    // Games are uninstalled or deleted outside SYNCORE, so what is on disk is checked again when the player comes back.
    internal async Task<bool> CheckInstallationsOnDiskAsync()
    {
        if(installationCheckRunning||installations is null||shownAsInstalled is null||ActiveSession is not null||IsLaunchBusy)return false;
        installationCheckRunning=true;
        try
        {
            if((await Task.Run(GetGamesInstalledHereAsync)).SetEquals(shownAsInstalled))return false;
            await RefreshAsync();return true;
        }
        catch(Exception ex){Status="No se pudo comprobar qué juegos siguen instalados: "+ex.Message;return false;}
        finally{installationCheckRunning=false;}
    }
    internal async Task<IReadOnlySet<Guid>> GetGamesInstalledHereAsync()=>installations is null
        ?LibraryGames.Where(value=>value.IsInstalled).Select(value=>value.Game.Id).ToHashSet()
        :(await installations.GetAllAsync()).Where(value=>value.DeviceId==library.CurrentDeviceId&&value.IsInstalled).Select(value=>value.GameId).ToHashSet();
    internal async Task<IReadOnlyDictionary<Guid,(GameSaveSet Set,SavePackageRecord? Package)>> GetConsoleCloudEvidenceAsync()
    {
        var sets=(await cloudState.GetSaveSetsAsync()).Where(value=>value.DeviceId==library.CurrentDeviceId).GroupBy(value=>value.GameId).Select(value=>value.OrderByDescending(set=>set.UpdatedUtc).First()).ToArray();
        var result=new Dictionary<Guid,(GameSaveSet,SavePackageRecord?)>();
        foreach(var set in sets)result[set.GameId]=(set,string.IsNullOrWhiteSpace(set.CurrentPackageId)?null:await cloudState.GetPackageAsync(set.CurrentPackageId));
        return result;
    }
    public GoogleDriveAccountStatus GoogleDriveStatus{get;private set;}=new(GoogleDriveConnectionState.NotConfigured,"Sin configurar.");public string GoogleDriveStatusText=>$"{GoogleDriveStatus.State switch{GoogleDriveConnectionState.Connected=>"Conectado con Google Drive",GoogleDriveConnectionState.Connecting=>"Conectando",GoogleDriveConnectionState.NotConfigured or GoogleDriveConnectionState.ConfigurationImported or GoogleDriveConnectionState.SignInRequired=>"No conectado",_=>"Requiere atención"}}. {GoogleDriveConnectionMessage}";public string GoogleDriveAccountText=>GoogleDriveStatus.EmailAddress??GoogleDriveStatus.DisplayName??GoogleDriveStatus.AccountId??"Sin cuenta";public string GoogleDriveScope=>GoogleDriveStatus.Scope??"https://www.googleapis.com/auth/drive.file";public string GoogleDriveRootStateText=>$"Raíz remota: {GoogleDriveStatus.RootState}";public bool CanOpenGoogleDriveRoot=>GoogleDriveStatus.CanOpenRoot;public bool IsGoogleDriveConnected=>GoogleDriveStatus.State==GoogleDriveConnectionState.Connected;public string RepairCompletionMessage=>IsGoogleDriveConnected?"Partidas reparadas y sincronizadas.":"Partidas reparadas localmente.";public bool CanDeleteRemoteGameData=>IsGoogleDriveConnected&&GoogleDriveStatus.CanOpenRoot;
    internal static bool NeedsDefaultDriveAuthorization(GoogleDriveAccountStatus value,bool demo=false)=>!demo&&value.State==GoogleDriveConnectionState.Connected&&!(value.Scope??"").Split(' ',StringSplitOptions.RemoveEmptyEntries).Contains(GoogleOAuthService.DriveScope,StringComparer.Ordinal);
    public bool NeedsGoogleDriveAuthorization=>NeedsDefaultDriveAuthorization(GoogleDriveStatus,App.IsDemo);
    public bool CanConnectGoogleDrive=>!IsGoogleDriveConnected||NeedsGoogleDriveAuthorization;
    public string GoogleDriveConnectText=>NeedsGoogleDriveAuthorization?"Completar conexión":"Conectar";
    private string GoogleDriveConnectionMessage=>NeedsGoogleDriveAuthorization?GoogleDriveStatus.Message+" Completa la conexión con Google para habilitar todas las operaciones; la conexión actual se conservará.":GoogleDriveStatus.Message;
    public RemoteLibraryDiscovery? PendingRemoteRecovery{get;private set;}
    public bool IsGoogleDriveConfigurationBusy{get=>isGoogleDriveConfigurationBusy;private set{isGoogleDriveConfigurationBusy=value;OnChanged();OnChanged(nameof(IsGoogleDriveConfigurationIdle));}}public bool IsGoogleDriveConfigurationIdle=>!IsGoogleDriveConfigurationBusy;public string GoogleDriveConfigurationStatus{get=>googleDriveConfigurationStatus;private set{googleDriveConfigurationStatus=value;OnChanged();}}
    public string LegacyFolder{get=>legacyFolder;set{legacyFolder=value;OnChanged();}}public string SearchText{get=>searchText;set{searchText=value;OnChanged();LibraryRefreshCompletion=RefreshLibraryAsync();}}public string LibraryFilter{get=>libraryFilter;set{libraryFilter=value;OnChanged();LibraryRefreshCompletion=RefreshLibraryAsync();}}public string LibrarySort{get=>librarySort;set{librarySort=value;OnChanged();LibraryRefreshCompletion=RefreshLibraryAsync();}}public string DiscoveryFolder{get=>discoveryFolder;set{discoveryFolder=value;OnChanged();if(!lastDiscoveryUsedDefaults)UpdateManualScope();}}public bool IncludeSubfolders{get=>includeSubfolders;set{includeSubfolders=value;OnChanged();if(!lastDiscoveryUsedDefaults)UpdateManualScope();}}public string DiscoveryScope{get=>discoveryScope;private set{discoveryScope=value;OnChanged();}}public string DiscoverySummary{get=>discoverySummary;private set{discoverySummary=value;OnChanged();}}public string DefaultLocationsSummary{get;}public string DiscoveryProgress{get=>discoveryProgress;private set{discoveryProgress=value;OnChanged();}}public string ManualUri{get=>manualUri;set{manualUri=value;OnChanged();}}public string CategoryRenameName{get=>categoryRenameName;set{categoryRenameName=value;OnChanged();}}public GameCategory? SelectedCategory{get=>selectedCategory;set{selectedCategory=value;CategoryRenameName=value?.Name??"";OnChanged();OnChanged(nameof(CategoryRenameName));LibraryRefreshCompletion=RefreshLibraryAsync();}}
    public bool IsAnalyzing=>discoveryCancellation is not null;public bool IsSaveAssociationBusy{get;private set;}public bool IsSaveAssociationIdle=>!IsSaveAssociationBusy;public IReadOnlyList<string> LibraryFilterOptions{get;}=["Todos","Favoritos","Instalados","No instalados"];public IReadOnlyList<string> LibrarySortOptions{get;}=["Nombre","Modificados","Creados"];
    public bool IsLaunchBusy{get=>isLaunchBusy;private set{isLaunchBusy=value;OnChanged();OnChanged(nameof(IsLaunchIdle));}}public bool IsLaunchIdle=>!IsLaunchBusy;public GameSession? ActiveSession{get=>activeSession;private set{activeSession=value;OnChanged();OnChanged(nameof(HasActiveSession));OnChanged(nameof(ActiveSessionElapsed));OnChanged(nameof(ActiveSessionStatus));OnChanged(nameof(ActiveSessionGameName));}}public bool HasActiveSession=>ActiveSession is {EndUtc:null,Status:GameSessionStatus.Running or GameSessionStatus.Recovered or GameSessionStatus.Starting};public string ActiveSessionElapsed=>ActiveSession is null?"00:00":FormatDuration(HasActiveSession?DateTimeOffset.UtcNow-ActiveSession.StartUtc:ActiveSession.Duration);public string ActiveSessionStatus=>ActiveSession is null?"Sin sesión activa":$"{ActiveSession.Status} · {ActiveSessionElapsed}";public string ActiveSessionGameName=>ActiveSession is null?"":Games.FirstOrDefault(value=>value.Id==ActiveSession.GameId)?.Name??"Juego en ejecución";public IReadOnlyList<string> LaunchBehaviorOptions{get;}=["Minimizar SYNCORE","Mantener SYNCORE visible"];public string LaunchBehavior{get=>launchBehavior;set{if(launchBehavior==value)return;launchBehavior=value;OnChanged();OnChanged(nameof(MinimizeOnLaunch));OnChanged(nameof(KeepVisibleOnLaunch));if(settings is not null)_=settings.SetAsync("launcher.behavior",LaunchBehaviorSettingValue(value));}}public bool MinimizeOnLaunch{get=>LaunchBehavior==LaunchBehaviorOptions[0];set{if(value)LaunchBehavior=LaunchBehaviorOptions[0];}}public bool KeepVisibleOnLaunch{get=>LaunchBehavior==LaunchBehaviorOptions[1];set{if(value)LaunchBehavior=LaunchBehaviorOptions[1];}}public bool ShouldMinimizeOnLaunch=>MinimizeOnLaunch;
    public bool StartWithWindows{get=>startWithWindows;set{if(startWithWindows==value)return;startWithWindows=value;OnChanged();OnChanged(nameof(CanConfigureStartMinimized));if(backgroundLoaded)_=SaveBackgroundPreferencesAsync();}}public bool StartMinimized{get=>startMinimized;set{if(startMinimized==value)return;startMinimized=value;OnChanged();if(backgroundLoaded)_=SaveBackgroundPreferencesAsync();}}public bool MinimizeToTray{get=>minimizeToTray;set{if(minimizeToTray==value)return;minimizeToTray=value;OnChanged();if(backgroundLoaded)_=SaveBackgroundPreferencesAsync();}}public bool ShowTrayNotice{get=>showTrayNotice;set{if(showTrayNotice==value)return;showTrayNotice=value;OnChanged();if(backgroundLoaded)_=SaveBackgroundPreferencesAsync();}}public bool CanConfigureStartMinimized=>StartWithWindows;public string AutoStartStatusText{get=>autoStartStatusText;private set{autoStartStatusText=value;OnChanged();}}public bool AutoStartNeedsRepair{get=>autoStartNeedsRepair;private set{autoStartNeedsRepair=value;OnChanged();}}public bool ShowAdvancedOptions{get=>showAdvancedOptions;set{if(showAdvancedOptions==value)return;showAdvancedOptions=value;OnChanged();}}
    public bool IsSyncBusy{get=>isSyncBusy||transfers.Current.HasBlockingWork;private set{isSyncBusy=value;OnChanged();OnChanged(nameof(IsSyncIdle));}}private UpdateShutdownAssessment UpdateSafety=>UpdateShutdownSafety.Assess(HasActiveSession,isSyncBusy||IsRecoveryBusy||repairCoordinator.HasActiveOperations,transfers.Current);private bool HasCriticalSyncWork=>!UpdateSafety.SafeToInstall;public bool IsSyncIdle=>!IsSyncBusy;public bool HasPendingTransfers=>transfers.Current.HasBlockingWork;public string GlobalSyncStatus=>!IsGoogleDriveConnected&&!transfers.Current.HasBlockingWork?"Sin Google Drive · partidas locales conservadas":transfers.Current.GlobalStatus;internal TransferCenterService Transfers=>transfers;public string SyncProgressMessage{get=>syncProgressMessage;private set{syncProgressMessage=value;OnChanged();}}public double SyncProgressValue{get=>syncProgressValue;private set{syncProgressValue=value;OnChanged();}}public bool IsSyncProgressIndeterminate{get=>isSyncProgressIndeterminate;private set{isSyncProgressIndeterminate=value;OnChanged();}}
    public ObservableCollection<Game> Games{get;}=[];public ObservableCollection<LibraryGameItem> LibraryGames{get;}=[];public ObservableCollection<LibraryGameItem> FavoriteGames{get;}=[];public ObservableCollection<LibraryGameItem> RecentGames{get;}=[];public ObservableCollection<GameSessionItem> RecentSessions{get;}=[];public ObservableCollection<GameCandidate> Candidates{get;}=[];public ObservableCollection<GameCategory> Categories{get;}=[];public ObservableCollection<SaveProfile> Profiles{get;}=[];public ObservableCollection<KnownSavePathKnowledgeItem> KnownSavePathKnowledge{get;}=[];public int KnownSavePathGameCount=>KnownSavePathKnowledge.Select(value=>GameNameNormalizer.Normalize(value.GameName)).Distinct(StringComparer.OrdinalIgnoreCase).Count();public ObservableCollection<GameCloudStatus> CloudGames{get;}=[];public ObservableCollection<AuditEntry> AuditEntries{get;}=[];public ObservableCollection<string> LegacyResults{get;}=[];public ObservableCollection<LegacyImportChoice> LegacyChoices{get;}=[];
    public ICommand NavigateCommand{get;}public ICommand RefreshCommand{get;}public ICommand PreviewLegacyCommand{get;}public ICommand ImportLegacyCommand{get;}public ICommand AnalyzeGamesCommand{get;}public ICommand AnalyzeFolderCommand{get;}public ICommand AnalyzeDefaultLocationsCommand{get;}public ICommand ReanalyzeCommand{get;}public ICommand ClearResultsCommand{get;}public ICommand CancelAnalysisCommand{get;}public ICommand ImportCandidatesCommand{get;}public ICommand SelectHighConfidenceCommand{get;}public ICommand DeselectCandidatesCommand{get;}public ICommand ToggleFavoriteCommand{get;}public ICommand RemoveFromLibraryCommand{get;}public ICommand RetryRemoteDeleteCommand{get;}public ICommand IgnoreCandidateCommand{get;}public ICommand RenameCategoryCommand{get;}public ICommand CheckSaveHealthCommand{get;}public ICommand RepairSaveHealthCommand{get;}public ICommand RepairAllSafeSaveHealthCommand{get;}public ICommand RepairAutoStartCommand{get;}public ICommand CheckUpdatesCommand{get;}public ICommand UpdateNowCommand{get;}public ICommand UpdateAnywayCommand{get;}
    public bool HasRemoteDeletePending{get;private set;}public string RemoteDeletePendingText{get;private set;}="";public bool HasSaveHealthSummary=>!string.IsNullOrWhiteSpace(SaveHealthSummary);public bool HasRepairableSaveHealth=>saveHealthResults.Values.Any(value=>value.CanRepairSafely);public string SaveHealthSummary{get;private set;}="";public bool IsSaveHealthNotificationVisible{get;private set;}private CancellationTokenSource? saveHealthNotificationCancellation;

    public bool IsLibraryLoading{get;private set;}=true;
    public bool IsLibraryLoadingEmpty=>IsLibraryLoading&&LibraryGames.Count==0;
    public bool IsLibraryEmpty=>!IsLibraryLoading&&LibraryLoadError is null&&LibraryGames.Count==0;
    public bool IsLibraryErrorEmpty=>!IsLibraryLoading&&LibraryLoadError is not null&&LibraryGames.Count==0;
    public bool IsLibraryLoadFailed=>!IsLibraryLoading&&LibraryLoadError is not null&&LibraryGames.Count>0;
    public string? LibraryLoadError{get;private set;}
    private void NotifyLibraryLoadState(){foreach(var name in new[]{nameof(IsLibraryLoading),nameof(IsLibraryLoadingEmpty),nameof(IsLibraryEmpty),nameof(IsLibraryErrorEmpty),nameof(IsLibraryLoadFailed),nameof(LibraryLoadError)})OnChanged(name);}
    public async Task RefreshAsync(){var generation=BeginLibraryRefresh();IsLibraryLoading=true;LibraryLoadError=null;NotifyLibraryLoadState();try{var gameValues=await games.GetAllAsync();transfers?.RememberGameNames(gameValues);if(LibraryGames.Count==0&&gameValues.Count>0){var local=(await installations.GetAllAsync()).Where(value=>value.DeviceId==library.CurrentDeviceId).ToDictionary(value=>value.GameId);if(IsCurrentLibraryRefresh(generation)){Replace(LibraryGames,gameValues.Where(value=>!value.IsRemovedFromLibrary).Select(value=>new LibraryGameItem(value,local.GetValueOrDefault(value.Id))).ToArray());NotifyLibraryLoadState();}}initialLocalLibraryReady.TrySetResult();ProfileCount=await profiles.CountAsync();var check=await Task.Run(()=>audit.VerifyAsync());AuditStatus=check.IsValid?check.Message:"ERROR: "+check.Message;var names=gameValues.ToDictionary(value=>value.Id,value=>value.Name);var sessionValues=await sessions.GetAllAsync();var installationValues=(await installations.GetAllAsync()).Where(value=>value.DeviceId==library.CurrentDeviceId).ToDictionary(value=>value.GameId);ActiveSession=launcher.ActiveSession??sessionValues.FirstOrDefault(value=>value.DeviceId==library.CurrentDeviceId&&value.EndUtc is null&&value.Status is GameSessionStatus.Starting or GameSessionStatus.Running or GameSessionStatus.Recovered);Replace(RecentSessions,sessionValues.Take(8).Select(value=>new GameSessionItem(value,names.GetValueOrDefault(value.GameId,"Juego eliminado"))));var profileValues=await profiles.GetAllAsync();foreach(var profile in profileValues){profile.DisplayGameName=profile.GameId.HasValue&&names.TryGetValue(profile.GameId.Value,out var name)?name:"Juego sin identificar";profile.DisplayDeviceName=profile.DeviceId==library.CurrentDeviceId?"Este equipo":profile.DeviceId?.ToString()??"Dispositivo no identificado";}Replace(Profiles,profileValues);await RefreshKnownSavePathKnowledgeAsync(gameValues,profileValues);Replace(CloudGames,await cloudStatus.GetAllAsync());Replace(AuditEntries,await Task.Run(()=>audit.ReadAsync()));Replace(Categories,await categoryRepository.GetAllAsync());await RefreshGoogleDriveStatusAsync();await RefreshLibraryAsync(gameValues,installationValues,sessionValues,generation);OnChanged(nameof(GameCount));OnChanged(nameof(ProfileCount));OnChanged(nameof(AuditStatus));if(IsCurrentLibraryRefresh(generation)&&LibraryLoadError is null)Status="Datos actualizados";}catch(Exception ex){initialLocalLibraryReady.TrySetResult();if(IsCurrentLibraryRefresh(generation)){Status="Error: "+ex.Message;LibraryLoadError="No se pudo cargar la biblioteca. "+ex.Message;}}finally{if(IsCurrentLibraryRefresh(generation)){IsLibraryLoading=false;NotifyLibraryLoadState();}}}

    internal void NotifyFirstFrame()=>firstFrame.TrySetResult();
    internal Task WaitForFirstFrameAsync()=>firstFrame.Task;
    private async Task InitializeAfterFirstFrameAsync(){await firstFrame.Task;await Dispatcher.Yield(DispatcherPriority.Background);await InitializeLibraryAsync();}
    internal Task EnsureInitialRefreshAsync()=>startupRefresh.RunOnceAsync(RefreshAsync);
    internal Task WaitForInitialLocalLibraryAsync()=>initialLocalLibraryReady.Task;
    internal async Task RefreshAfterFirstRunAsync(){await RefreshGoogleDriveStatusAsync();await RefreshLibraryAsync();}
    internal Task WaitUntilInitialPresentationReadyAsync()=>initialPresentationReady;

    private async Task InitializeLibraryAsync(){await EnsureInitialRefreshAsync();try{await PerformSaveHealthCheckAsync(false);}catch(Exception ex){Status="La biblioteca se abrió; la comprobación de salud quedó pendiente: "+ex.Message;}}

    private async Task RefreshKnownSavePathKnowledgeAsync(IReadOnlyList<Game> gameValues,IReadOnlyList<SaveProfile> profileValues)
    {
        var activeNames=gameValues.Where(value=>!value.IsRemovedFromLibrary).Select(value=>GameNameNormalizer.Normalize(value.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);var items=new List<KnownSavePathKnowledgeItem>();foreach(var game in gameValues.Where(value=>!value.IsRemovedFromLibrary||!activeNames.Contains(GameNameNormalizer.Normalize(value.Name)))){var remote=await remoteLibrary.GetRemoteGameAsync(game.Id);var localProfiles=profileValues.Where(value=>value.GameId==game.Id).Select(value=>new RemoteKnownSavePath{PortablePath=PortableSavePath.TryNormalize(value.OriginalPathTemplate)??"",Source=value.DetectionSource??"Local"}).ToArray();var confirmed=localProfiles.Select(value=>PortableSavePath.CanonicalPortable(value.PortablePath)).Where(value=>value is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);var remotePaths=(remote?.KnownSavePaths??[]).Where(value=>!value.Source.Equals("1 Direcciones.txt",StringComparison.OrdinalIgnoreCase)||confirmed.Contains(PortableSavePath.CanonicalPortable(value.PortablePath)));var values=PortableSavePath.Deduplicate(remotePaths.Concat(localProfiles));var aliases=string.Join(" ",new[]{game.Name,game.SortName,game.LocalProductName,game.LocalFileDescription}.Where(value=>!string.IsNullOrWhiteSpace(value)));var displayIcon=ResolveKnownPathIcon(game);foreach(var value in values)items.Add(new(game.Id,game.Name,displayIcon,aliases,value.PortablePath,PortableSavePath.Expand(value.PortablePath),$"{game.TotalSessionCount} sesiones · {FormatDuration(game.TrackedPlayTime+game.ImportedPlayTime)} · {(remote?.SaveSets.Count??0)} historial(es)",!game.IsRemovedFromLibrary,game.ModifiedUtc));}Replace(KnownSavePathKnowledge,items.OrderBy(value=>value.GameName).ThenBy(value=>value.PortablePath));OnChanged(nameof(KnownSavePathGameCount));
    }
    // Most games have no icon; their cover is shown instead of the generic logo.
    private string? ResolveKnownPathIcon(Game game){var icon=ResolveOwnIcon(game);return File.Exists(icon)?icon:game.CoverPath??icon;}
    private string? ResolveOwnIcon(Game game)
    {
        if(game.UserEditedMetadataFields.Contains(nameof(Game.IconPath)))return game.IconPath;
        if(!string.IsNullOrWhiteSpace(game.MetadataProviderId)&&!string.IsNullOrWhiteSpace(game.MetadataExternalId))
        {
            var directory=Path.Combine(paths.LibraryAssetsDirectory,"GeneratedIcons");var prefix=SafeAssetIdentity(game.MetadataProviderId)+"-"+SafeAssetIdentity(game.MetadataExternalId)+"-";
            if(Directory.Exists(directory)){var generated=Directory.EnumerateFiles(directory,prefix+"*.png").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();if(generated is not null)return generated;}
        }
        return game.IconPath;
    }
    private static string SafeAssetIdentity(string value)=>string.Concat(value.Select(ch=>char.IsLetterOrDigit(ch)?ch:'-'));
    internal async Task RefreshLibraryAsync(IReadOnlyList<Game>? knownGames=null,IReadOnlyDictionary<Guid,GameInstallation>? knownInstallations=null,IReadOnlyList<GameSession>? knownSessions=null,long? refreshGeneration=null,Guid? healthGameId=null){var generation=refreshGeneration??BeginLibraryRefresh();if(!IsCurrentLibraryRefresh(generation))return;try{var filter=LibraryFilter;var sort=LibrarySort=="Modificados"?"Modified":LibrarySort=="Creados"?"Created":"Name";var query=new GameQuery(SearchText,SelectedCategory?.Name,filter=="Favoritos"?true:null,filter=="Instalados"?true:filter=="No instalados"?false:null,false,sort,library.CurrentDeviceId);var values=await games.QueryAsync(query);var local=knownInstallations??(await installations.GetAllAsync()).Where(value=>value.DeviceId==library.CurrentDeviceId).ToDictionary(value=>value.GameId);shownAsInstalled=local.Values.Where(value=>value.IsInstalled).Select(value=>value.GameId).ToHashSet();var sessionValues=knownSessions??await sessions.GetAllAsync();var setValues=(await cloudState.GetSaveSetsAsync()).Where(value=>value.DeviceId==library.CurrentDeviceId).ToDictionary(value=>value.GameId);var importStatuses=oldSaveImport is null?new Dictionary<Guid,string>():(await oldSaveImport.ListLocalAsync()).ToDictionary(value=>value.GameId,value=>value.Status);var protectedGames=(await profiles.GetAllAsync()).Where(value=>value.GameId.HasValue&&value.DeviceId==library.CurrentDeviceId&&!string.IsNullOrWhiteSpace(value.NormalizedPath)).Select(value=>value.GameId!.Value).ToHashSet();var all=(knownGames??await games.GetAllAsync()).Where(value=>!value.IsRemovedFromLibrary).ToArray();var rootCorrections=oldSaveActivation is null?new HashSet<Guid>():all.Where(value=>oldSaveActivation.RequiresRootCorrection(value.Id)).Select(value=>value.Id).ToHashSet();var openConflicts=new HashSet<Guid>();foreach(var game in all)if((await cloudState.GetOpenConflictsAsync(game.Id)).Any())openConflicts.Add(game.Id);var remoteEntries=new Dictionary<Guid,RemoteGameCatalogEntry?>();foreach(var value in all)remoteEntries[value.Id]=await remoteLibrary.GetRemoteGameAsync(value.Id);await GameArtworkResolver.PreloadAsync(all.Select(value=>(value.CoverPath,value.IconPath)));LibraryGameItem Item(Game value)=>new(value,local.GetValueOrDefault(value.Id),sessionValues.FirstOrDefault(session=>session.GameId==value.Id&&session.EndUtc is null),sessionValues.FirstOrDefault(session=>session.GameId==value.Id&&session.EndUtc is not null),remoteEntries.GetValueOrDefault(value.Id),setValues.GetValueOrDefault(value.Id),protectedGames.Contains(value.Id),IsGoogleDriveConnected,saveHealthResults.GetValueOrDefault(value.Id),openConflicts.Contains(value.Id),importStatuses.GetValueOrDefault(value.Id),rootCorrections.Contains(value.Id),activeRecoveryGameId==value.Id);var items=values.Select(Item).ToArray();if(!IsCurrentLibraryRefresh(generation))return;Replace(Games,all);GameCount=all.Length;OnChanged(nameof(GameCount));IsLibraryLoading=false;LibraryLoadError=null;items=InstalledFirst(items);PublishLibraryItems(items,healthGameId);var allItems=all.Select(Item).ToArray();cloudIssueLibraryItems=allItems;Replace(FavoriteGames,allItems.Where(value=>value.Game.IsFavorite).Take(5));Replace(RecentGames,allItems.Where(value=>value.Game.LastPlayedUtc.HasValue).OrderByDescending(value=>value.Game.LastPlayedUtc).Take(5));}catch(Exception ex){if(IsCurrentLibraryRefresh(generation)){Status="No se pudo filtrar la biblioteca: "+ex.Message;LibraryLoadError=Status;IsLibraryLoading=false;NotifyLibraryLoadState();}}}
    // Installed games lead every sort option; the chosen order is kept inside each group.
    internal static LibraryGameItem[] InstalledFirst(IEnumerable<LibraryGameItem> items)=>items.OrderByDescending(item=>item.IsInstalled).ToArray();
    private void PublishLibraryItems(LibraryGameItem[] items,Guid? healthGameId)
    {
        if(healthGameId.HasValue&&LibraryGames.Select(value=>value.Game.Id).SequenceEqual(items.Select(value=>value.Game.Id)))
        {
            var index=Array.FindIndex(items,value=>value.Game.Id==healthGameId.Value);
            if(index>=0)LibraryGames[index]=items[index];
        }
        else Replace(LibraryGames,items);
        NotifyLibraryLoadState();
    }
    private Task AnalyzeSelectedFolderAsync(){if(string.IsNullOrWhiteSpace(DiscoveryFolder)){Status="Selecciona primero una carpeta.";return Task.CompletedTask;}var full=Path.GetFullPath(DiscoveryFolder);lastDiscoveryUsedDefaults=false;hasDiscoveryScope=true;UpdateManualScope();return AnalyzeGamesAsync(new DiscoveryRequest([new(full,"Carpeta elegida por el usuario",true,IncludeSubfolders)],false),DiscoveryScope);}
    private Task AnalyzeDefaultLocationsAsync(){lastDiscoveryUsedDefaults=true;hasDiscoveryScope=true;DiscoveryScope="Alcance: "+string.Join(", ",discovery.GetDefaultLocations().Select(value=>value.Source))+" autorizados";return AnalyzeGamesAsync(new DiscoveryRequest([],true),DiscoveryScope);}
    private Task ReanalyzeAsync(){if(!hasDiscoveryScope){Status="Aún no hay un alcance que reanalizar.";return Task.CompletedTask;}return lastDiscoveryUsedDefaults?AnalyzeDefaultLocationsAsync():AnalyzeSelectedFolderAsync();}
    private async Task AnalyzeGamesAsync(DiscoveryRequest request,string scope){if(IsAnalyzing)return;Candidates.Clear();OnChanged(nameof(Candidates));DiscoveryProgress="Preparando análisis…";DiscoverySummary="Análisis en curso";discoveryCancellation=new();OnChanged(nameof(IsAnalyzing));(CancelAnalysisCommand as RelayCommand)?.RaiseCanExecuteChanged();CurrentPage="Discovery";var progress=new Progress<DiscoveryProgress>(value=>DiscoveryProgress=$"Archivos examinados {value.FilesFound} · tipos descartados {value.TypesDiscarded} · duplicados descartados {value.DuplicatesDiscarded} · candidatos {value.CandidatesAccepted} · errores {value.Errors}");try{var result=await discovery.AnalyzeAsync(request,progress,discoveryCancellation.Token);Replace(Candidates,result.Candidates);var recursive=request.Locations.Count>0?request.Locations.Any(value=>value.Recursive)?"sí":"no":"según ubicación habitual";DiscoverySummary=$"{scope} · recursivo: {recursive} · archivos: {result.Progress.FilesFound} · tipos descartados: {result.Progress.TypesDiscarded} · duplicados descartados: {result.Progress.DuplicatesDiscarded} · revisables: {result.Candidates.Count} · errores: {result.Progress.Errors}";DiscoveryProgress=result.Cancelled?"Análisis cancelado; los resultados parciales sustituyen a los anteriores.":$"Análisis completado · {result.Candidates.Count} candidatos únicos revisables";Status=result.Cancelled?"Análisis cancelado sin importar.":"Candidatos únicos listos para revisión.";}finally{discoveryCancellation.Dispose();discoveryCancellation=null;OnChanged(nameof(IsAnalyzing));(CancelAnalysisCommand as RelayCommand)?.RaiseCanExecuteChanged();}}
    public async Task<bool> ClearResultsAsync(bool confirm=true){if(Candidates.Count==0){DiscoveryProgress="Sin resultados";DiscoverySummary="Contador: 0 candidatos";return true;}if(confirm&&!ThemedDialogWindow.Show("Limpiar resultados",$"Se vaciarán únicamente los {Candidates.Count} candidatos temporales. La Biblioteca, perfiles, archivos y saves no se modificarán.",true))return false;var count=Candidates.Count;Candidates.Clear();DiscoveryProgress="Sin resultados";DiscoverySummary="Contador: 0 candidatos";Status="Resultados temporales limpiados; la Biblioteca permanece intacta.";await audit.AppendAsync(new AuditEntry{EventType="DiscoveryResultsCleared",Operation="ClearTemporaryCandidates",Result="Completed",Message=$"Se limpiaron {count} candidatos temporales; la biblioteca no se modificó."});return true;}
    public async Task NewSearchAsync(){if(!await ClearResultsAsync())return;hasDiscoveryScope=false;lastDiscoveryUsedDefaults=false;UpdateManualScope();DiscoveryProgress="Nueva búsqueda preparada";Status="Elige una carpeta o las ubicaciones habituales.";}
    private async Task ImportCandidatesAsync(){var selected=Candidates.Where(value=>value.IsSelected&&!value.IsIgnored).ToArray();var reviewed=Candidates.Where(value=>value.IsSelected||value.IsIgnored||value.DuplicateResolution==DuplicateResolution.Ignore).ToArray();if(selected.Length==0){Status="No hay candidatos seleccionados.";return;}var duplicates=selected.Count(value=>value.DuplicateGameId.HasValue&&value.DuplicateResolution==DuplicateResolution.Review);var newGames=selected.Count(value=>!value.DuplicateGameId.HasValue||value.DuplicateResolution==DuplicateResolution.AddSeparate);var installationCount=selected.Length-duplicates;var ignored=reviewed.Count(value=>value.IsIgnored||value.DuplicateResolution==DuplicateResolution.Ignore);var warnings=selected.Sum(value=>value.Warnings.Count);if(!ThemedDialogWindow.Show("Confirmar importación",$"Juegos nuevos: {newGames}\nInstalaciones asociadas: {installationCount}\nDuplicados pendientes: {duplicates}\nIgnorados: {ignored}\nAdvertencias: {warnings}\n\nSolo se crearán registros locales; no se ejecutará ningún juego.",true)){Status="Importación cancelada.";return;}var summary=await library.ImportCandidatesAsync(reviewed);foreach(var id in summary.ProcessedCandidateIds.ToArray()){var candidate=Candidates.FirstOrDefault(value=>value.Id==id);if(candidate is not null)Candidates.Remove(candidate);}await RecalculatePendingDuplicatesAsync();await RefreshAsync();var imported=summary.ProcessedCandidateIds.Count-summary.Ignored;DiscoverySummary=$"Importados: {imported}; juegos nuevos: {summary.GamesCreated}; instalaciones: {summary.InstallationsCreated}; ignorados: {summary.Ignored}; fallidos: {summary.Errors.Count}; pendientes: {Candidates.Count}";Status=$"Importados: {imported}; ignorados: {summary.Ignored}; fallidos: {summary.Errors.Count}; pendientes: {Candidates.Count}."+(Candidates.Count==0?" Usa Nueva búsqueda o Ir a Biblioteca.":"");}
    public async Task<GameCandidate> InspectManualAsync(string value)=>await discovery.InspectManualAsync(value);
    public (Game Game,GameInstallation Installation) CreateDraft(GameCandidate candidate){var launch=candidate.LaunchPath??candidate.SourcePath;var proposed=candidate.ResolvedExecutablePath??(candidate.ResolvedTarget?.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)==true?candidate.ResolvedTarget:null);var resolved=!string.IsNullOrWhiteSpace(proposed)&&File.Exists(proposed)&&Path.GetExtension(proposed).Equals(".exe",StringComparison.OrdinalIgnoreCase)?Path.GetFullPath(proposed):null;var game=new Game{Name=candidate.SuggestedName,SortName=candidate.SuggestedName,ExecutablePath=resolved,ShortcutPath=launch.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)?launch:null,LaunchUri=candidate.Kind==LaunchTargetKind.Uri?candidate.ResolvedTarget??candidate.SourcePath:null,Arguments=candidate.Arguments,WorkingDirectory=candidate.WorkingDirectory,MainProcessName=resolved is null?null:candidate.MainProcessName,IconPath=candidate.IconPath,Developer=candidate.CompanyName,LocalProductName=candidate.ProductName,LocalFileDescription=candidate.FileDescription,LocalCompanyName=candidate.CompanyName,LocalProductVersion=candidate.ProductVersion};var installation=new GameInstallation{GameId=game.Id,DeviceId=library.CurrentDeviceId,IsInstalled=candidate.Kind!=LaunchTargetKind.Manual,LaunchPath=candidate.Kind==LaunchTargetKind.Uri?null:launch,ResolvedExecutablePath=resolved,ExecutablePath=resolved,ShortcutPath=launch.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)?launch:null,LaunchUri=candidate.Kind==LaunchTargetKind.Uri?candidate.ResolvedTarget??candidate.SourcePath:null,Arguments=candidate.Arguments,WorkingDirectory=candidate.WorkingDirectory,MainProcessName=resolved is null?null:candidate.MainProcessName,DetectedSource=candidate.DetectionSource};return(game,installation);}
    public Task SaveGameAsync(Game game,GameInstallation installation)=>SaveGameCoreAsync(game,installation,false);
    // Artwork and details only: nothing about how the game starts is touched, so it does not need to be installed.
    internal async Task SaveCardAsync(Game game)
    {
        var saved=await library.SaveAsync(game,null);
        await remoteLibrary.SaveGameProfileAsync(saved);Status=$"Ficha de '{saved.Name}' guardada.";
        await RefreshGameHealthAsync(saved.Id);
        if(IsGoogleDriveConnected)_ = SynchronizeLibraryStateInBackgroundAsync(saved.Id,$"Ficha de '{saved.Name}' guardada y sincronizada.");
    }
    internal async Task StageImportedActivationAsync(Game game,GameInstallation installation)
    {
        var existing=await games.GetAsync(game.Id)??throw new InvalidOperationException("La ficha importada ya no existe.");
        var path=installation.ResolvedExecutablePath??installation.ExecutablePath??game.ExecutablePath;
        if(string.IsNullOrWhiteSpace(path))throw new InvalidDataException("Selecciona y verifica el ejecutable del juego.");
        var inspected=await executables.InspectAsync(path,game.Id);
        if(!inspected.Success||inspected.IsBlocked||inspected.IsSuspicious)throw new InvalidDataException("El ejecutable seleccionado no es seguro o ya no está disponible.");
        game.Id=existing.Id;game.IsStorageOnly=true;game.IsInstalled=false;game.ExecutablePath=inspected.Path;game.MainProcessName=inspected.MainProcessName??game.MainProcessName;
        game.KnownExecutables=game.KnownExecutables.Concat([Path.GetFullPath(inspected.Path)]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        await games.UpsertAsync(game);
    }
    // An imported save has a verified Current before it has a library-catalog entry.  Publish that
    // entry before ConfigureThisDevice reads it; otherwise activation must stop before touching
    // the local save path or creating a junction.
    internal async Task EnsureImportedActivationCatalogAsync(Guid gameId)
    {
        var game=await games.GetAsync(gameId)??throw new InvalidOperationException("La ficha importada ya no existe.");
        await remoteLibrary.SaveGameProfileAsync(game);
        await remoteLibrary.SynchronizeAsync();
        if(await remoteLibrary.GetRemoteGameAsync(gameId) is null)
            throw new IOException("No se pudo publicar la ficha importada en el catálogo remoto.");
    }
    internal Guid CurrentDeviceId=>library.CurrentDeviceId;
    public Task RestoreGameAsync(Game game,GameInstallation installation)=>SaveGameCoreAsync(game,installation,true);
    public async Task<bool> IsInstalledOnThisDeviceAsync(Guid gameId)=>(await installations.GetAsync(gameId,library.CurrentDeviceId))?.IsInstalled==true;
    public async Task LinkRecoveredGameAsync(Game recovered,GameInstallation installation)
    {
        installation.GameId=recovered.Id;installation.DeviceId=library.CurrentDeviceId;var saved=await library.SaveAsync(recovered,installation);await remoteLibrary.SaveGameProfileAsync(saved);await RefreshGameHealthAsync(saved.Id);await RefreshLocalLibraryStateAsync();Status=$"'{saved.Name}' vinculado a este equipo sin crear otra ficha.";if(IsGoogleDriveConnected)_=SynchronizeLibraryStateInBackgroundAsync(saved.Id,$"'{saved.Name}' vinculado y sincronizado.");
    }
    private async Task SaveGameCoreAsync(Game game,GameInstallation installation,bool restoring)
    {
        var requestedId=game.Id;var previous=await installations.GetAsync(game.Id,library.CurrentDeviceId);var resolved=installation.ResolvedExecutablePath??installation.ExecutablePath??game.ExecutablePath;
        if(!string.IsNullOrWhiteSpace(resolved)&&File.Exists(resolved)){var info=await executables.InspectAsync(resolved,game.Id);if(string.IsNullOrWhiteSpace(game.IconPath)||!File.Exists(game.IconPath))game.IconPath=info.IconPath??game.IconPath;game.ExecutablePath=info.Path;installation.ResolvedExecutablePath=info.Path;installation.ExecutablePath=info.Path;installation.LaunchPath??=installation.ShortcutPath??info.Path;installation.WorkingDirectory=string.IsNullOrWhiteSpace(installation.WorkingDirectory)?info.WorkingDirectory:installation.WorkingDirectory;installation.MainProcessName=string.IsNullOrWhiteSpace(installation.MainProcessName)?info.MainProcessName:installation.MainProcessName;}
        if(restoring){game.IsRemovedFromLibrary=false;game.IsArchived=false;game.ArchivedUtc=null;game.LibraryStateUpdatedUtc=DateTimeOffset.UtcNow;game.LibraryStateSyncPending=true;}
        var saved=await library.SaveAsync(game,installation);
        if(previous is not null&&LaunchConfigurationChanged(previous,installation))await antiUac.RemoveAsync(saved.Id);
        OperationResult? antiUacResult=null;
        try{var launch=await launcher.PrepareAsync(saved,installation);antiUacResult=launch.Success?await antiUac.ConfigureRequiredAsync(installation,launch):null;if(launch.Success){var required=antiUac.RequiresRule(installation,launch);if(saved.AntiUacRequired!=required){saved.AntiUacRequired=required;saved.AntiUacRequirementUpdatedUtc=DateTimeOffset.UtcNow;await games.UpsertAsync(saved);}}if(antiUacResult is not null){antiUacEnabled=await antiUac.IsEnabledAsync();OnChanged(nameof(AntiUacEnabled));}}
        catch(Exception ex){antiUacResult=new(false,FeatureState.Real,ex.Message);}
        await remoteLibrary.SaveGameProfileAsync(saved);Status=saved.Id!=requestedId?$"'{saved.Name}' volvió a añadirse reutilizando sus datos anteriores.":restoring?$"'{saved.Name}' restaurado en la biblioteca · Sincronización pendiente.":$"'{saved.Name}' guardado sin ejecutar archivos externos.";
        if(antiUacResult is {Success:false})Status+=" Anti-UAC pendiente: "+antiUacResult.Message;
        await RefreshGameHealthAsync(saved.Id);
        if(restoring){_ = CompleteRestorationInBackgroundAsync(saved.Id);return;}
        if(IsGoogleDriveConnected)_ = SynchronizeLibraryStateInBackgroundAsync(saved.Id,$"'{saved.Name}' guardado y sincronizado.");
    }
    private async Task CompleteRestorationInBackgroundAsync(Guid gameId)
    {
        try
        {
            var saved=await games.GetAsync(gameId);if(saved is null||saved.IsRemovedFromLibrary)return;
            if(IsGoogleDriveConnected&&await remoteLibrary.RestoreGameProfileAsync(saved)){saved.IsRemovedFromLibrary=false;saved.IsArchived=false;saved.ArchivedUtc=null;saved.LibraryStateSyncPending=true;await games.UpsertAsync(saved);await remoteLibrary.SaveGameProfileAsync(saved);await RefreshLocalLibraryStateAsync();}
            if(IsGoogleDriveConnected)await remoteLibrary.SynchronizeAsync();
            var current=await games.GetAsync(gameId);Status=current?.LibraryStateSyncPending==true?"Juego restaurado · Sincronización pendiente.":"Juego restaurado y sincronizado.";
        }
        catch{Status="Juego restaurado localmente · Sincronización pendiente.";}
    }
    private async Task RefreshLocalLibraryStateAsync()
    {
        var generation=BeginLibraryRefresh();var gameValues=await games.GetAllAsync();UpdateRemoteDeletePending(gameValues);var installationValues=(await installations.GetAllAsync()).Where(value=>value.DeviceId==library.CurrentDeviceId).ToDictionary(value=>value.GameId);var sessionValues=await sessions.GetAllAsync();if(!IsCurrentLibraryRefresh(generation))return;GameCount=gameValues.Count(value=>!value.IsRemovedFromLibrary);Replace(Games,gameValues.Where(value=>!value.IsRemovedFromLibrary));await RefreshLibraryAsync(gameValues,installationValues,sessionValues,generation);OnChanged(nameof(GameCount));
    }
    private void UpdateRemoteDeletePending(IReadOnlyList<Game> values)
    {
        var pending=values.Where(value=>value.RemoteDeletePending).ToArray();HasRemoteDeletePending=pending.Length>0;
        RemoteDeletePendingText=pending.Length==0?"":pending.All(value=>value.RemoteContentDeletedUtc.HasValue)?"Finalización local pendiente · Reintentar":pending.Any(value=>!string.IsNullOrWhiteSpace(value.RemoteDeleteError))?"No se pudo completar el borrado de Google Drive · Reintentar":"Eliminando datos de Google Drive…";
        OnChanged(nameof(HasRemoteDeletePending));OnChanged(nameof(RemoteDeletePendingText));
    }
    private async Task LoadRemoteDeletePendingAsync()=>UpdateRemoteDeletePending(await games.GetAllAsync());
    internal static readonly TimeSpan DriveCheckInterval=TimeSpan.FromMinutes(2);
    private DateTimeOffset lastDriveCheckUtc;
    private bool driveCheckRunning;
    // Changes made on another PC arrive when the player comes back to the window. Nothing is downloaded during a game.
    internal async Task<bool> CheckDriveForChangesAsync(DateTimeOffset now)
    {
        if(driveCheckRunning||!remoteLibrarySynchronized||!IsGoogleDriveConnected||PendingRemoteRecovery is not null
            ||ActiveSession is not null||IsLaunchBusy||activeRecoveryGameId is not null||now-lastDriveCheckUtc<DriveCheckInterval)return false;
        driveCheckRunning=true;lastDriveCheckUtc=now;
        try
        {
            var before=await DriveSyncedStateAsync();
            var result=await Task.Run(()=>remoteLibrary.SynchronizeAsync());
            if(result.RequiresRecoveryConfirmation||before==await DriveSyncedStateAsync())return false;
            await RefreshAsync();Status="Biblioteca actualizada desde Google Drive.";return true;
        }
        catch(Exception ex){Status="No se pudieron comprobar los cambios en Google Drive: "+ex.Message;return false;}
        finally{driveCheckRunning=false;}
    }
    // What the player can see change. Artwork keeps its file name when replaced, so the file itself is compared too.
    private async Task<string> DriveSyncedStateAsync()
    {
        // This comparison only decides whether to redraw; it must never make a synchronization fail.
        if(games is null)return string.Empty;
        static string FileState(string? path){if(string.IsNullOrWhiteSpace(path))return "";var file=new FileInfo(path);return file.Exists?$"{path}*{file.Length}*{file.LastWriteTimeUtc.Ticks}":path;}
        return string.Join(Environment.NewLine,(await games.GetAllAsync()).OrderBy(game=>game.Id).Select(game=>string.Join("|",game.Id,game.Name,game.IsRemovedFromLibrary,game.TrackedPlayTime+game.ImportedPlayTime,game.LastPlayedUtc,FileState(game.IconPath),FileState(game.CoverPath),FileState(game.BackgroundPath))));
    }
    // An automatic logo is stored as soon as it is chosen; a cancelled edit puts the previous one back.
    internal async Task RestoreCardLogoAsync(Game original)
    {
        var logoField=nameof(Game.LogoPath);
        if(await games.GetAsync(original.Id) is not {} stored)return;
        var wasManual=original.UserEditedMetadataFields.Contains(logoField);
        if(stored.LogoPath==original.LogoPath&&stored.UserEditedMetadataFields.Contains(logoField)==wasManual)return;
        stored.LogoPath=original.LogoPath;
        if(wasManual)stored.UserEditedMetadataFields.Add(logoField);else stored.UserEditedMetadataFields.Remove(logoField);
        await games.UpsertAsync(stored);
    }
    private async Task SynchronizeLibraryStateInBackgroundAsync(Guid gameId,string completed)
    {
        try{await remoteLibrary.SynchronizeAsync();var current=await games.GetAsync(gameId);Status=current?.LibraryStateSyncPending==true?"Sincronización pendiente.":completed;}
        catch{Status="Sincronización pendiente.";}
    }
    public PathSafetyResult EvaluateSavePath(string path)=>library.EvaluateSavePath(path);
    public string GetPortableSavePath(string path)=>library.GetPortableSavePath(path);
    public async Task<SaveProfileAssociationResult> AssociateSaveAsync(Guid gameId,string path,bool confirmSuspicious)
    {
        var safety=EvaluateSavePath(path);if(!await saveAssociationGate.WaitAsync(0))return new(SaveProfileAssociationStatus.Busy,safety,null,"Ya hay una asociación de partidas en curso.");
        IsSaveAssociationBusy=true;OnChanged(nameof(IsSaveAssociationBusy));OnChanged(nameof(IsSaveAssociationIdle));
        try{var result=await library.AssociateSavePathAsync(gameId,path,confirmSuspicious);Status=result.Message;if(result.Status==SaveProfileAssociationStatus.Associated){await unprotectedWarnings.ClearAsync(gameId);await RefreshGameHealthAsync(gameId);}return result;}
        finally{IsSaveAssociationBusy=false;OnChanged(nameof(IsSaveAssociationBusy));OnChanged(nameof(IsSaveAssociationIdle));saveAssociationGate.Release();}
    }
    public async Task<bool> HasSameGameSavePathOverlapAsync(Guid gameId,string path)
    {
        var normalized=EvaluateSavePath(path).NormalizedPath;if(string.IsNullOrWhiteSpace(normalized))return false;
        return (await GetVerifiedOwnProfilesAsync(gameId,normalized,await profiles.GetAllAsync())).Count>0;
    }
    public async Task<bool> HasDistinctMigrationContentsAsync(Guid gameId,string path)
    {
        var normalized=EvaluateSavePath(path).NormalizedPath;if(string.IsNullOrWhiteSpace(normalized)||!Directory.Exists(normalized)||!Directory.EnumerateFileSystemEntries(normalized).Any())return false;
        var own=await GetVerifiedOwnProfilesAsync(gameId,normalized,await profiles.GetAllAsync());
        return own.Count==1&&!string.IsNullOrWhiteSpace(own[0].JunctionTarget)&&Directory.Exists(own[0].JunctionTarget)
            &&!PathsOverlap(own[0].NormalizedPath!,normalized)&&await HashTreeAsync(own[0].JunctionTarget!)!=await HashTreeAsync(normalized);
    }
    public async Task<SaveProtectionConfigurationResult> ConfigureSaveProtectionAsync(Guid gameId,string path,bool createAdditionalCopy=false,bool useNewFiles=false)
    {
        var safety=EvaluateSavePath(path);if(safety.Level==PathSafetyLevel.Blocked||string.IsNullOrWhiteSpace(safety.NormalizedPath))return new(false,false,"Ruta bloqueada: "+string.Join(" ",safety.Reasons),null);
        if(!await saveAssociationGate.WaitAsync(0))return new(false,false,"Ya hay una configuración de protección en curso.",null);
        IsSaveAssociationBusy=true;OnChanged(nameof(IsSaveAssociationBusy));OnChanged(nameof(IsSaveAssociationIdle));
        try
        {
            var targetPath=safety.NormalizedPath;var all=await profiles.GetAllAsync();
            await RebindVerifiedHistoricalProfileAsync(gameId,targetPath,all);all=await profiles.GetAllAsync();
            SaveProfile? foreign=null;foreach(var value in all.Where(value=>value.GameId!=gameId&&value.DeviceId==library.CurrentDeviceId&&!string.IsNullOrWhiteSpace(value.NormalizedPath)&&PathsOverlap(value.NormalizedPath,targetPath)))if(!await SameHistoricalGameAsync(gameId,value.GameId)){foreign=value;break;}
            if(foreign is not null)return new(false,false,"La ruta de partidas se solapa con la protección de otro juego. Elige una carpeta que no comparta contenido administrado.",null);
            var own=(await GetVerifiedOwnProfilesAsync(gameId,targetPath,all)).ToArray();
            if(own.Length>1)return new(false,false,"Hay varias protecciones solapadas de este juego; la migración se detuvo para conservar todas las copias.",null);
            if(own.Length==1)
            {
                var previous=own[0];if(string.IsNullOrWhiteSpace(previous.NormalizedPath))return new(false,true,"La protección anterior no tiene un junction verificable; no se modificó nada.",null);
                if(!PathsOverlap(previous.NormalizedPath,targetPath)&&Directory.Exists(targetPath)&&Directory.EnumerateFileSystemEntries(targetPath).Any()
                   &&await HashTreeAsync(previous.JunctionTarget!)!=await HashTreeAsync(targetPath))
                {
                    if(pathMigration is null)return new(false,true,"El coordinador de migración no está disponible; ninguna partida se modificó.",null);
                    var migrated=await pathMigration.StartAsync(gameId,previous.Id,targetPath,useNewFiles,createAdditionalCopy);
                    if(migrated.Completed){await unprotectedWarnings.ClearAsync(gameId);await RefreshGameHealthAsync(gameId);}
                    return new(migrated.Completed,true,migrated.Message,null);
                }
                var optionalCopy=createAdditionalCopy?await CreateOptionalMigrationCopyAsync(gameId,previous):null;
                if(!PathsOverlap(previous.NormalizedPath,targetPath))return await MigrateDistinctSavePathAsync(gameId,targetPath,previous,safety.Level==PathSafetyLevel.Suspicious,optionalCopy);
                var unlink=await UnlinkPreviousProfileAsync(gameId,previous);if(!unlink.Success)return new(false,true,unlink.Message,null);var previousOperationId=previous.ActiveJunctionOperationId;if(previousOperationId is null)return new(false,true,"La desvinculación anterior no produjo una operación recuperable; se conservaron todas las copias.",null);
                var association=await library.AssociateSavePathAsync(gameId,targetPath,safety.Level==PathSafetyLevel.Suspicious);
                if(association.Status!=SaveProfileAssociationStatus.Associated||association.Profile is null)
                {
                    var rollback=await junctions.ReprotectAfterUnlinkAsync(previousOperationId.Value);return new(false,true,association.Message+(rollback.Success?" El junction anterior se restauró.":" No se pudo restaurar automáticamente el junction anterior; se conservaron todas las copias."),null);
                }
                var prepared=await PrepareJunctionAsync(association.Profile);
                if(!prepared.Success)
                {
                    await profiles.DeleteAsync(association.Profile.Id);var rollback=await junctions.ReprotectAfterUnlinkAsync(previousOperationId.Value);return new(false,true,prepared.Message+(rollback.Success?" El junction anterior se restauró y verificó.":" No se pudo restaurar automáticamente el junction anterior; no se eliminó ninguna copia."),null);
                }
                var restored=await RestorePreviousLocationAsync(previous,targetPath);try{await saveSync.DisconnectAsync(previous.Id,true);}catch{}
                await profiles.DeleteAsync(previous.Id);await unprotectedWarnings.ClearAsync(gameId);await RefreshGameHealthAsync(gameId);
                return new(true,true,"Protección migrada y verificada: hashes comprobados, junction anterior retirado y nuevo junction activo."+CopyAndRestoreMessage(optionalCopy,restored),association.Profile);
            }
            var result=await library.AssociateSavePathAsync(gameId,targetPath,safety.Level==PathSafetyLevel.Suspicious);
            if(result.Status!=SaveProfileAssociationStatus.Associated||result.Profile is null)return new(false,false,result.Message,null);
            var junction=await PrepareJunctionAsync(result.Profile);if(!junction.Success)return new(false,false,junction.Message,null);
            await unprotectedWarnings.ClearAsync(gameId);return new(true,false,junction.Message,result.Profile);
        }
        finally{IsSaveAssociationBusy=false;OnChanged(nameof(IsSaveAssociationBusy));OnChanged(nameof(IsSaveAssociationIdle));saveAssociationGate.Release();}
    }
    private async Task RebindVerifiedHistoricalProfileAsync(Guid gameId,string targetPath,IReadOnlyList<SaveProfile> all)
    {
        var matches=new List<SaveProfile>();foreach(var value in all.Where(value=>value.GameId!=gameId&&value.DeviceId==library.CurrentDeviceId&&!string.IsNullOrWhiteSpace(value.NormalizedPath)&&!string.IsNullOrWhiteSpace(value.JunctionTarget)&&value.JunctionStatus.Equals("Active",StringComparison.OrdinalIgnoreCase)&&PathsOverlap(value.NormalizedPath,targetPath)))
        {
            if(!await SameHistoricalGameAsync(gameId,value.GameId))continue;var inspected=await junctions.InspectAsync(value.NormalizedPath!,value.JunctionTarget);if(inspected.Success)matches.Add(value);
        }
        if(matches.Count!=1)return;var profile=matches[0];profile.GameId=gameId;await profiles.UpsertAsync(profile);await audit.AppendAsync(new AuditEntry{EventType="HistoricalSaveProfileRebound",GameId=gameId,DeviceId=library.CurrentDeviceId,Operation="ConfigureSaveProtection",PortablePath=profile.OriginalPathTemplate,Result="Completed",Message="Perfil histórico vinculado al mismo juego mediante proveedor e identificador externo estables."});
    }
    private async Task<bool> SameHistoricalGameAsync(Guid gameId,Guid? historicalGameId)
    {
        if(!historicalGameId.HasValue)return false;if(historicalGameId.Value==gameId)return true;var current=await games.GetAsync(gameId);var historical=await games.GetAsync(historicalGameId.Value);return !string.IsNullOrWhiteSpace(current?.MetadataProviderId)&&!string.IsNullOrWhiteSpace(current?.MetadataExternalId)&&current.MetadataProviderId.Equals(historical?.MetadataProviderId,StringComparison.OrdinalIgnoreCase)&&current.MetadataExternalId.Equals(historical?.MetadataExternalId,StringComparison.OrdinalIgnoreCase);
    }
    private async Task<IReadOnlyList<SaveProfile>> GetVerifiedOwnProfilesAsync(Guid gameId,string targetPath,IReadOnlyList<SaveProfile> all)
    {
        var result=new List<SaveProfile>();foreach(var value in all.Where(value=>value.GameId==gameId&&value.DeviceId==library.CurrentDeviceId&&!string.IsNullOrWhiteSpace(value.NormalizedPath)&&!SamePath(value.NormalizedPath,targetPath)))
        {
            if(value.ActiveJunctionOperationId is not null){result.Add(value);continue;}
            if(!value.JunctionStatus.Equals("Active",StringComparison.OrdinalIgnoreCase)||string.IsNullOrWhiteSpace(value.JunctionTarget))continue;
            if((await junctions.InspectAsync(value.NormalizedPath!,value.JunctionTarget)).Success)result.Add(value);
        }
        return result;
    }
    private async Task<JunctionResult> UnlinkPreviousProfileAsync(Guid gameId,SaveProfile profile)
    {
        if(profile.ActiveJunctionOperationId is Guid operationId)return await junctions.UnlinkKeepingProgressAsync(operationId);
        if(string.IsNullOrWhiteSpace(profile.NormalizedPath)||string.IsNullOrWhiteSpace(profile.JunctionTarget)||!profile.JunctionStatus.Equals("Active",StringComparison.OrdinalIgnoreCase))return new(false,JunctionErrorCode.RecoveryBlocked,"La protección anterior no tiene un junction verificable.",profile.NormalizedPath,profile.JunctionTarget,null,false,Guid.Empty,[]);
        var result=await junctions.UnlinkLegacyManagedAsync(gameId,profile.Id,profile.NormalizedPath,profile.JunctionTarget);if(result.Success&&result.OperationId!=Guid.Empty){profile.ActiveJunctionOperationId=result.OperationId;await profiles.UpsertAsync(profile);}return result;
    }
    private async Task<SaveProtectionConfigurationResult> MigrateDistinctSavePathAsync(Guid gameId,string targetPath,SaveProfile previous,bool confirmSuspicious,string? optionalCopy)
    {
        if(string.IsNullOrWhiteSpace(previous.JunctionTarget)||!Directory.Exists(previous.JunctionTarget)||string.IsNullOrWhiteSpace(previous.NormalizedPath))return new(false,true,"La caché protegida anterior no está disponible; no se modificó ninguna ruta.",null);
        var verified=previous.ActiveJunctionOperationId is Guid operationId?await junctions.VerifyAsync(operationId):await junctions.InspectAsync(previous.NormalizedPath,previous.JunctionTarget);if(!verified.Success)return new(false,true,"El junction anterior no está verificado: "+verified.Message,null);
        var oldHash=await HashTreeAsync(previous.JunctionTarget);var targetExists=Directory.Exists(targetPath);var targetEmpty=targetExists&&!Directory.EnumerateFileSystemEntries(targetPath).Any();var createdTargetData=false;var restoreEmptyTarget=false;
        if(targetExists&&!targetEmpty)
        {
            var targetHash=await HashTreeAsync(targetPath);if(!StringComparer.Ordinal.Equals(oldHash,targetHash))return new(false,true,"La nueva ruta contiene datos distintos o desconocidos. No se sobrescribió nada; conserva ambas copias y resuélvelas manualmente.",null);
        }
        var staging=$"{targetPath}.gsh-migration-staging-{Guid.NewGuid():N}";var staged=false;SaveProfile? next=null;
        try
        {
            if(!targetExists||targetEmpty)
            {
                await CopyTreeAsync(previous.JunctionTarget,staging);staged=true;
                if(!StringComparer.Ordinal.Equals(oldHash,await HashTreeAsync(staging)))throw new IOException("La copia de migración no coincide con la caché protegida.");
                if(targetExists){Directory.Delete(targetPath,false);restoreEmptyTarget=true;}Directory.Move(staging,targetPath);staged=false;createdTargetData=true;
            }
            var association=await library.AssociateSavePathAsync(gameId,targetPath,confirmSuspicious);
            if(association.Status!=SaveProfileAssociationStatus.Associated||association.Profile is null)return new(false,true,association.Message,null);
            next=association.Profile;var prepared=await PrepareJunctionAsync(next);
            if(!prepared.Success){await profiles.DeleteAsync(next.Id);await RollbackCreatedTargetAsync(targetPath,oldHash,createdTargetData,restoreEmptyTarget);return new(false,true,prepared.Message+" La protección anterior sigue activa.",null);}
            var unlink=await UnlinkPreviousProfileAsync(gameId,previous);
            if(!unlink.Success)
            {
                if(next.ActiveJunctionOperationId is not null)await junctions.UnlinkKeepingProgressAsync(next.ActiveJunctionOperationId.Value);
                await profiles.DeleteAsync(next.Id);await RollbackCreatedTargetAsync(targetPath,oldHash,createdTargetData,restoreEmptyTarget);return new(false,true,unlink.Message+" La protección anterior se conserva y la migración nueva se revirtió.",null);
            }
            var restored=await RestorePreviousLocationAsync(previous,targetPath);try{await saveSync.DisconnectAsync(previous.Id,true);}catch{}
            await profiles.DeleteAsync(previous.Id);await unprotectedWarnings.ClearAsync(gameId);await RefreshGameHealthAsync(gameId);
            return new(true,true,"Protección migrada a la nueva ruta y verificada; hashes comprobados, GameId e historial remoto conservados."+CopyAndRestoreMessage(optionalCopy,restored),next);
        }
        catch(Exception ex)
        {
            if(next is not null){if(next.ActiveJunctionOperationId is not null)await junctions.UnlinkKeepingProgressAsync(next.ActiveJunctionOperationId.Value);await profiles.DeleteAsync(next.Id);}await RollbackCreatedTargetAsync(targetPath,oldHash,createdTargetData,restoreEmptyTarget);
            return new(false,true,"La migración se detuvo de forma segura: "+ex.Message+" La protección anterior no se modificó.",null);
        }
        finally{if(staged&&Directory.Exists(staging))Directory.Delete(staging,true);}
    }
    private async Task<string?> CreateOptionalMigrationCopyAsync(Guid gameId,SaveProfile previous)
    {
        if(string.IsNullOrWhiteSpace(previous.JunctionTarget)||!Directory.Exists(previous.JunctionTarget))throw new IOException("No se pudo crear la copia opcional: falta la caché protegida actual.");var folder=Path.Combine(paths.RecoveryDirectory,"ProtectedPathCopies",gameId.ToString("N"),DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss"));await CopyTreeAsync(previous.JunctionTarget,folder);if(!StringComparer.Ordinal.Equals(await HashTreeAsync(previous.JunctionTarget),await HashTreeAsync(folder)))throw new IOException("La copia opcional no superó la verificación de hashes.");return folder;
    }
    private async Task<PreviousLocationRestoreResult> RestorePreviousLocationAsync(SaveProfile previous,string newPath)
    {
        if(string.IsNullOrWhiteSpace(previous.NormalizedPath)||string.IsNullOrWhiteSpace(previous.JunctionTarget)||string.IsNullOrWhiteSpace(previous.JunctionBackupPath)||!Directory.Exists(previous.NormalizedPath)||!Directory.Exists(previous.JunctionTarget)||!Directory.Exists(previous.JunctionBackupPath))return new(false,"No se pudo determinar con seguridad el estado previo de la ruta antigua; se conservaron sus datos y el backup verificable.");
        var oldPath=previous.NormalizedPath;var backup=previous.JunctionBackupPath;var oldCurrent=await HashTreeAsync(previous.JunctionTarget);
        if(PathsOverlap(newPath,oldPath)&&!newPath.StartsWith(oldPath+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))return new(false,"La nueva ruta contiene la anterior; no se restauró automáticamente la ubicación antigua para no sustituir datos.");
        try
        {
            if(!PathsOverlap(oldPath,newPath))
            {
                if(!StringComparer.Ordinal.Equals(oldCurrent,await HashTreeAsync(oldPath)))return new(false,"La ruta antigua cambió durante la migración; se conservaron todas las copias y el backup.");
                var original=await HashTreeAsync(backup);Directory.Delete(oldPath,true);Directory.Move(backup,oldPath);if(!StringComparer.Ordinal.Equals(original,await HashTreeAsync(oldPath)))throw new IOException("La restauración de la ruta antigua no coincide con su estado previo.");return new(true,"La ruta antigua se restauró como carpeta física con su contenido previo.");
            }
            var relative=Path.GetRelativePath(oldPath,newPath);if(relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal)||relative=="..")return new(false,"La nueva ruta engloba la anterior; se conservaron los datos previos para no adivinar qué contenido restaurar.");
            var preserved=relative.Split(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)[0];if(string.IsNullOrWhiteSpace(preserved)||!Directory.Exists(Path.Combine(oldPath,preserved)))return new(false,"No se pudo conservar con seguridad la rama protegida nueva; se conservaron todas las copias.");
            if(!StringComparer.Ordinal.Equals(await HashTreeAsync(previous.JunctionTarget,preserved),await HashTreeAsync(oldPath,preserved)))return new(false,"La ruta antigua contiene datos no verificados fuera de la nueva protección; no se borró nada.");
            foreach(var entry in Directory.EnumerateFileSystemEntries(oldPath).Where(value=>!Path.GetFileName(value).Equals(preserved,StringComparison.OrdinalIgnoreCase)).ToArray())DeleteKnownEntry(entry);CopyTopLevelExcept(backup,oldPath,preserved);
            if(!StringComparer.Ordinal.Equals(await HashTreeAsync(backup,preserved),await HashTreeAsync(oldPath,preserved)))throw new IOException("La restauración parcial de la ruta antigua no coincide con el estado previo.");Directory.Delete(backup,true);return new(true,"La ruta antigua volvió a ser física; se restauró su contenido previo y se conservó la subcarpeta ahora protegida.");
        }
        catch(Exception ex){return new(false,"No se pudo restaurar con certeza la ruta antigua: "+ex.Message+" Se conservaron todas las copias disponibles.");}
    }
    private static string CopyAndRestoreMessage(string? optionalCopy,PreviousLocationRestoreResult restored)=>!string.IsNullOrWhiteSpace(optionalCopy)?$" Copia adicional verificada: {optionalCopy}. {restored.Message}":" "+restored.Message;
    private static void DeleteKnownEntry(string path){var attributes=File.GetAttributes(path);if(attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException("Se detectó un enlace inesperado al restaurar la ruta antigua.");if(attributes.HasFlag(FileAttributes.Directory))Directory.Delete(path,true);else File.Delete(path);}
    private static void CopyTopLevelExcept(string source,string destination,string excluded){foreach(var entry in Directory.EnumerateFileSystemEntries(source).Where(value=>!Path.GetFileName(value).Equals(excluded,StringComparison.OrdinalIgnoreCase))){var target=Path.Combine(destination,Path.GetFileName(entry));if(Directory.Exists(entry)){Directory.CreateDirectory(target);CopyTreeAsync(entry,target).GetAwaiter().GetResult();}else File.Copy(entry,target,false);}}
    private static async Task RollbackCreatedTargetAsync(string targetPath,string expectedHash,bool createdTargetData,bool restoreEmptyTarget)
    {
        if(!createdTargetData||!Directory.Exists(targetPath))return;if(!StringComparer.Ordinal.Equals(expectedHash,await HashTreeAsync(targetPath)))return;Directory.Delete(targetPath,true);if(restoreEmptyTarget)Directory.CreateDirectory(targetPath);
    }
    private static async Task CopyTreeAsync(string source,string destination)
    {
        if(Directory.Exists(destination))throw new IOException("El staging de migración ya existe.");Directory.CreateDirectory(destination);
        foreach(var directory in Directory.EnumerateDirectories(source,"*",SearchOption.AllDirectories))Directory.CreateDirectory(Path.Combine(destination,Path.GetRelativePath(source,directory)));
        foreach(var file in Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories)){var copy=Path.Combine(destination,Path.GetRelativePath(source,file));Directory.CreateDirectory(Path.GetDirectoryName(copy)!);await using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,81920,FileOptions.Asynchronous|FileOptions.SequentialScan);await using var output=new FileStream(copy,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,FileOptions.Asynchronous|FileOptions.SequentialScan);await input.CopyToAsync(output);}
    }
    private static async Task<string> HashTreeAsync(string root,string? excludedTopLevel=null)
    {
        var pending=new Stack<string>();pending.Push(root);while(pending.Count>0){var entry=pending.Pop();var attributes=File.GetAttributes(entry);if(attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException("La carpeta contiene un enlace inesperado; no se migrará.");if(attributes.HasFlag(FileAttributes.Directory))foreach(var child in Directory.EnumerateFileSystemEntries(entry))pending.Push(child);}
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);foreach(var file in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories).OrderBy(value=>Path.GetRelativePath(root,value),StringComparer.OrdinalIgnoreCase)){var relative=Path.GetRelativePath(root,file);if(!string.IsNullOrWhiteSpace(excludedTopLevel)&&(relative.Equals(excludedTopLevel,StringComparison.OrdinalIgnoreCase)||relative.StartsWith(excludedTopLevel+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)))continue;hash.AppendData(Encoding.UTF8.GetBytes(relative.Replace('\\','/')));await using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,81920,FileOptions.Asynchronous|FileOptions.SequentialScan);var buffer=new byte[81920];int read;while((read=await stream.ReadAsync(buffer))>0)hash.AppendData(buffer.AsSpan(0,read));}
        foreach(var directory in Directory.EnumerateDirectories(root,"*",SearchOption.AllDirectories).Where(value=>!Directory.EnumerateFileSystemEntries(value).Any()).OrderBy(value=>Path.GetRelativePath(root,value),StringComparer.OrdinalIgnoreCase)){var relative=Path.GetRelativePath(root,directory);if(!string.IsNullOrWhiteSpace(excludedTopLevel)&&(relative.Equals(excludedTopLevel,StringComparison.OrdinalIgnoreCase)||relative.StartsWith(excludedTopLevel+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)))continue;hash.AppendData(Encoding.UTF8.GetBytes("DIR:"+relative.Replace('\\','/')));}
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    public string GetControlledCachePath(SaveProfile profile)=>profile.GameId.HasValue?saveSync.GetControlledCachePath(profile.GameId.Value,profile.Id):"";
    public async Task<JunctionResult> PrepareJunctionAsync(SaveProfile profile,string? target=null)
    {
        target??=GetControlledCachePath(profile);if(profile.GameId is null||string.IsNullOrWhiteSpace(profile.NormalizedPath)||string.IsNullOrWhiteSpace(target))return new(false,JunctionErrorCode.InvalidPath,"El perfil no tiene juego, ruta expandida o caché controlada.",profile.NormalizedPath,target,null,false,Guid.Empty,[]);Directory.CreateDirectory(Path.GetDirectoryName(target)!);var game=await games.GetAsync(profile.GameId.Value);JunctionResult result;
        var previous=await junctions.InspectAsync(profile.NormalizedPath,null);if(previous.Success&&!string.IsNullOrWhiteSpace(previous.TargetPath))
        {
            if(!SamePath(previous.TargetPath,target))await ForeignJunctionMigration.MigrateAsync(profile.NormalizedPath,previous.TargetPath,target,new StableSnapshotService());
            result=new(true,JunctionErrorCode.None,"Junction anterior migrado y verificado; su destino original se conserva intacto.",profile.NormalizedPath,target,previous.ReparseTag,true,Guid.Empty,[]);
        }
        else result=await junctions.PrepareAsync(new(profile.GameId.Value,profile.Id,profile.DeviceId??library.CurrentDeviceId,profile.NormalizedPath,target,!App.IsDemo,game?.MainProcessName));
        if(result.Success)
        {
            profile.GameId=profile.GameId.Value;profile.DeviceId=library.CurrentDeviceId;profile.JunctionStatus="Active";profile.SnapshotStatus="Verified";profile.ActiveJunctionOperationId=result.OperationId==Guid.Empty?null:result.OperationId;profile.JunctionTarget=target;profile.JunctionBackupPath=result.OperationId==Guid.Empty?null:$"{profile.NormalizedPath}.gsh-backup-{result.OperationId:N}";profile.JunctionSnapshotPath=App.IsDemo?null:"Snapshot local verificado";profile.JunctionLastVerifiedUtc=DateTimeOffset.UtcNow;profile.LocalCachePath=target;profile.SyncStatus=CloudEngineState.LocalReady.ToString();await profiles.UpsertAsync(profile);
            var persisted=(await profiles.GetByGameAsync(profile.GameId.Value)).SingleOrDefault(value=>value.Id==profile.Id&&value.DeviceId==library.CurrentDeviceId);if(persisted is null||!SamePath(persisted.NormalizedPath,profile.NormalizedPath)||!SamePath(persisted.LocalCachePath,target))throw new IOException("El perfil de partidas no quedó persistido con la misma identidad y rutas.");
            var initial=await protectedLauncher.ConfigureProtectionPathAsync(persisted);persisted.SyncStatus=initial.State.ToString();await profiles.UpsertAsync(persisted);if(initial.Success&&persisted.ActiveJunctionOperationId is Guid operationId)await junctions.CleanupRedundantBackupAsync(operationId);result=result with{Message=initial.Success?$"{result.Message} Protección de partidas actualizada: {initial.Message}":$"{result.Message} Protección local conservada. {initial.Message}"};
        }
        Status=result.Message;await RefreshGameHealthAsync(profile.GameId.Value);return result;
    }
    private static bool SamePath(string? left,string? right){if(string.IsNullOrWhiteSpace(left)||string.IsNullOrWhiteSpace(right))return false;try{return Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),StringComparison.OrdinalIgnoreCase);}catch{return false;}}
    private static bool PathsOverlap(string left,string right){var a=Path.TrimEndingDirectorySeparator(Path.GetFullPath(left));var b=Path.TrimEndingDirectorySeparator(Path.GetFullPath(right));return a.Equals(b,StringComparison.OrdinalIgnoreCase)||a.StartsWith(b+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||b.StartsWith(a+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);}
    public async Task<JunctionResult> VerifyJunctionAsync(SaveProfile profile){if(profile.ActiveJunctionOperationId is null)return new(false,JunctionErrorCode.InvalidPath,"El perfil no tiene junction activo.",profile.NormalizedPath,profile.JunctionTarget,null,false,Guid.Empty,[]);var result=await junctions.VerifyAsync(profile.ActiveJunctionOperationId.Value);if(result.Success){profile.JunctionLastVerifiedUtc=DateTimeOffset.UtcNow;profile.JunctionStatus="Active";await profiles.UpsertAsync(profile);}Status=result.Message;if(profile.GameId.HasValue)await RefreshGameHealthAsync(profile.GameId.Value);return result;}
    public async Task<JunctionResult> UnlinkJunctionAsync(SaveProfile profile,bool restorePrevious){if(profile.ActiveJunctionOperationId is null)return new(false,JunctionErrorCode.InvalidPath,"El perfil no tiene junction activo.",profile.NormalizedPath,profile.JunctionTarget,null,false,Guid.Empty,[]);var result=restorePrevious?await junctions.RestorePreviousStateAsync(profile.ActiveJunctionOperationId.Value):await junctions.UnlinkKeepingProgressAsync(profile.ActiveJunctionOperationId.Value);if(result.Success){profile.JunctionStatus="Inactive";profile.SnapshotStatus="Verified";profile.ActiveJunctionOperationId=null;profile.JunctionLastVerifiedUtc=DateTimeOffset.UtcNow;await profiles.UpsertAsync(profile);}Status=result.Message;if(profile.GameId.HasValue)await RefreshGameHealthAsync(profile.GameId.Value);return result;}
    public Task<IReadOnlyList<JunctionResult>> CreatePostSessionSnapshotsAsync(Guid gameId)=>junctions.CreatePostSessionSnapshotsAsync(gameId);
    public Task<IReadOnlyList<SaveSyncCheckResult>> SynchronizeAfterSessionAsync(Guid gameId,Guid sessionId)=>RunSyncAsync((progress,ct)=>saveSync.SynchronizeAfterSessionAsync(gameId,sessionId,ct,progress));
    public Task<SaveSyncCheckResult> ConfigureSyncAsync(SaveProfile profile,string remoteRoot,bool confirmed)=>saveSync.ConfigureAsync(profile.Id,remoteRoot,confirmed);
    public Task<SaveSyncCheckResult> CheckSyncAsync(SaveProfile profile)=>saveSync.CheckAsync(profile.Id);
    public Task<SaveSyncCheckResult> SyncNowAsync(SaveProfile profile,bool confirmInitial=false)=>RunSyncAsync((progress,ct)=>saveSync.SynchronizeAsync(profile.Id,confirmInitial,HasActiveSession,ct,progress));
    public bool TryBeginRepairPresentation(Guid gameId)=>repairCoordinator.TryBeginPresentation(gameId);
    public void EndRepairPresentation(Guid gameId)=>repairCoordinator.EndPresentation(gameId);
    public void SetRepairStatus(string message)=>Status=message;
    public Task<CloudEngineResult> RepairSynchronizationAsync(Guid gameId)=>CoordinateRepairAsync(gameId,"Comprobando partidas…",()=>cloudEngine.RepairSynchronizationAsync(gameId));
    public async Task<CloudConflictReview?> ReviewCloudConflictAsync(Guid gameId)
    {
        var conflict=(await cloudState.GetOpenConflictsAsync(gameId)).OrderBy(value=>value.CreatedUtc).FirstOrDefault();
        return conflict is null?null:await cloudEngine.ReviewConflictAsync(conflict.ConflictId);
    }
    public Task<CloudEngineResult> AutoResolveCloudConflictAsync(Guid conflictId,Guid gameId)=>CoordinateRepairAsync(gameId,"Corrigiendo historial…",()=>cloudEngine.AutoResolveSyntheticConflictAsync(conflictId));
    public Task<IReadOnlyList<ProtectedSaveVersion>> ListProtectedSaveVersionsAsync(Guid gameId)=>cloudEngine.ListProtectedVersionsAsync(gameId);
    public Task<CloudEngineResult> RestoreProtectedSaveVersionAsync(Guid gameId,string versionId)=>CoordinateRepairAsync(gameId,"Restaurando versión protegida…",()=>cloudEngine.RestoreProtectedVersionAsync(gameId,versionId));
    public async Task ShowProtectedSaveHistoryAsync(LibraryGameItem item,System.Windows.Window owner)
    {
        try
        {
            var versions=await ListProtectedSaveVersionsAsync(item.Game.Id);
            if(versions.Count==0){ThemedDialogWindow.Show("Historial de partidas","Todavía no hay versiones conservadas en este equipo.",owner:owner);return;}
            var bytes=versions.DistinctBy(v=>v.PackageHash).Sum(v=>v.Size);
            while(true)
            {
                var chosen=ThemedDialogWindow.ShowVersionChoice("¿Qué partida quieres recuperar?",$"{item.Game.Name} · {versions.Count} versiones conservadas · {bytes/1048576.0:F1} MB\nElige una versión. Todas permanecerán protegidas. B / Esc: volver.",versions.Select(version=>new ThemedDialogWindow.VersionOption(version.Id,$"{version.DeviceName} · {version.CreatedUtc.ToLocalTime():g}",$"{version.Reason}\nRespaldo local verificado · paquete y contenido SHA-256 comprobados\nSHA-256: {version.ContentHash}")).ToArray(),owner);
                if(chosen is null)return;
                var version=versions.Single(value=>value.Id==chosen);
                if(!ThemedDialogWindow.Show("Restaurar partida","Se guardará y verificará la partida actual antes de restaurar esta versión. Las demás versiones permanecerán intactas. Cierra el juego antes de continuar.",true,owner,"Restaurar","Cancelar"))continue;
                var result=await RestoreProtectedSaveVersionAsync(item.Game.Id,version.Id);ThemedDialogWindow.Show("Historial de partidas",result.Message,owner:owner);return;
            }
        }
        catch(Exception ex){ThemedDialogWindow.Show("Historial de partidas","La operación no se ha confirmado. Se conservan las versiones protegidas: "+ex.Message,owner:owner);}
    }
    public Task<CloudEngineResult> ResolveCloudConflictAsync(Guid conflictId,string chosenCommitId,Guid gameId)=>CoordinateRepairAsync(gameId,"Corrigiendo historial…",()=>cloudEngine.ResolveConflictAsync(conflictId,chosenCommitId));
    private Task<CloudEngineResult> CoordinateRepairAsync(Guid gameId,string preparing,Func<Task<CloudEngineResult>> action)
    {
        return repairCoordinator.JoinOrStartAsync(gameId,async()=>
        {
            Status=preparing;
            return await RunCoordinatedRepairAsync(action);
        });
    }
    private async Task<CloudEngineResult> RunCoordinatedRepairAsync(Func<Task<CloudEngineResult>> action)
    {
        var result=await action();
        await RefreshAsync();
        Status=result.Success?RepairCompletionMessage:result.Message;
        return result;
    }
    public Task<SaveSyncCheckResult> ResolveConflictAsync(Guid conflictId,SaveConflictResolution resolution,bool localActive=true)=>saveSync.ResolveConflictAsync(conflictId,resolution,localActive);
    public async Task DisconnectSyncAsync(SaveProfile profile,bool forget){await saveSync.DisconnectAsync(profile.Id,forget);await RefreshAsync();}
    private long googleDriveGeneration;
    public async Task<GoogleOAuthImportResult> ImportGoogleOAuthAsync(string path){var generation=googleDriveGeneration;var result=await googleDrive.ImportDesktopConfigurationAsync(path);if(generation==googleDriveGeneration)await RefreshGoogleDriveStatusAsync();return result;}
    public async Task<GoogleDriveAccountStatus> ConnectGoogleDriveAsync(){var generation=++googleDriveGeneration;var result=await googleDrive.ConnectAsync();if(generation!=googleDriveGeneration)return GoogleDriveStatus;GoogleDriveStatus=result;NotifyGoogleDrive();if(GoogleDriveStatus.State==GoogleDriveConnectionState.Connected){remoteLibrarySynchronized=false;await RecoverRemoteLibraryAsync();await cloudEngine.ProcessRemoteQueueAsync();await cloudEngine.BackfillManualRecoveryAsync();await cloudEngine.ProcessDeferredHistoryAuditsAsync();}await RefreshAsync();return GoogleDriveStatus;}
    public async Task<RemoteCatalogResult?> RecoverRemoteLibraryAsync(){if(remoteLibrarySynchronized||!IsGoogleDriveConnected)return null;remoteLibrarySynchronized=true;lastDriveCheckUtc=DateTimeOffset.UtcNow;try{var before=await DriveSyncedStateAsync();var result=await remoteLibrary.SynchronizeAsync();PendingRemoteRecovery=result.Discovery is not null&&result.RequiresRecoveryConfirmation?result.Discovery:null;Status=result.Message;if(result.Imported>0||result.Catalog?.DeletedGames is {Count:>0}||before!=await DriveSyncedStateAsync())await RefreshAsync();return result;}catch{remoteLibrarySynchronized=false;throw;}}
    public async Task<RemoteCatalogResult> ConfirmRemoteRecoveryAsync(){var pending=PendingRemoteRecovery??throw new InvalidOperationException("No hay una recuperación pendiente.");var result=await remoteLibrary.ConfirmRecoveryAsync(pending.OperationId);PendingRemoteRecovery=null;await RefreshAsync();return result;}
    public Task<RemoteLibraryDiscovery> ReviewRemoteDataAsync(CancellationToken ct=default)=>remoteLibrary.ReviewRemoteDataAsync(ct);
    public Task<ConfigureThisDeviceInspection> InspectConfigureThisDeviceAsync(Guid gameId,string? executablePath=null,string? savePath=null,CancellationToken ct=default)=>configureDevice.InspectAsync(gameId,executablePath,savePath,ct);
    public Task<string?> GetConfirmedManualRecoveryPathAsync(Guid gameId,CancellationToken ct=default)=>configureDevice.GetConfirmedManualRecoveryPathAsync(gameId,ct);
    private Guid? activeRecoveryGameId;
    private string recoveryStatus="";
    private bool recoveryFooterVisible;
    private bool recoveryHasError;
    public bool IsRecoveryBusy=>activeRecoveryGameId.HasValue;
    public bool IsRecoveryFooterVisible{get=>recoveryFooterVisible;private set{recoveryFooterVisible=value;OnChanged();}}
    public string RecoveryStatus{get=>recoveryStatus;private set{recoveryStatus=value;OnChanged();}}
    public bool RecoveryHasError{get=>recoveryHasError;private set{recoveryHasError=value;OnChanged();}}
    public bool IsGameRecoveryInProgress(Guid gameId)=>activeRecoveryGameId==gameId;
    internal async Task<Game> LoadRecoveredGameDraftAsync(Guid gameId)
    {
        var local=await games.GetAsync(gameId)??throw new InvalidOperationException("La ficha recuperada no está disponible.");
        var game=new Game{Id=gameId};
        if(!await remoteLibrary.RestoreGameProfileAsync(game))game=local;
        var assetsRoot=Path.Combine(paths.LibraryAssetsDirectory,gameId.ToString("N"));
        if(Directory.Exists(assetsRoot))
        {
            static string? Available(string? current,string directory,string kind)=>!string.IsNullOrWhiteSpace(current)&&File.Exists(current)
                ?current:Directory.EnumerateFiles(directory,kind+".*",SearchOption.TopDirectoryOnly).FirstOrDefault();
            game.IconPath=Available(game.IconPath,assetsRoot,"icon");
            game.CoverPath=Available(game.CoverPath,assetsRoot,"cover");
            game.BackgroundPath=Available(game.BackgroundPath,assetsRoot,"background");
        }
        return game;
    }
    internal async Task UpdateRecoveredMetadataAsync(Guid gameId,IReadOnlyDictionary<string,string?> changes)
    {
        if(changes.Count==0)return;
        var game=await games.GetAsync(gameId)??throw new InvalidOperationException("La ficha recuperada ya no está disponible.");
        var remoteDraft=new Game{Id=gameId};
        if(!await remoteLibrary.RestoreGameProfileAsync(remoteDraft))remoteDraft=game;
        var assets=new LibraryAssetService(paths);
        foreach(var (field,value) in changes)
        {
            switch(field)
            {
                case nameof(Game.Name):game.Name=remoteDraft.Name=value??game.Name;game.SortName=remoteDraft.SortName=game.Name;break;
                case nameof(Game.Developer):game.Developer=remoteDraft.Developer=value;break;
                case nameof(Game.Publisher):game.Publisher=remoteDraft.Publisher=value;break;
                case nameof(Game.Description):game.Description=remoteDraft.Description=value;break;
                case nameof(Game.ReleaseDate):game.ReleaseDate=remoteDraft.ReleaseDate=DateTimeOffset.TryParse(value,out var date)?date:null;break;
                case nameof(Game.Genres):game.Genres=remoteDraft.Genres=value?.Split('|',StringSplitOptions.RemoveEmptyEntries).ToList()??[];break;
                case nameof(Game.Platforms):game.Platforms=remoteDraft.Platforms=value?.Split('|',StringSplitOptions.RemoveEmptyEntries).ToList()??[];break;
                case nameof(Game.IconPath):game.IconPath=remoteDraft.IconPath=value is null?null:await assets.CopyAsync(gameId,value,"icon");break;
                case nameof(Game.CoverPath):game.CoverPath=remoteDraft.CoverPath=value is null?null:await assets.CopyAsync(gameId,value,"cover");break;
                case nameof(Game.BackgroundPath):game.BackgroundPath=remoteDraft.BackgroundPath=value is null?null:await assets.CopyAsync(gameId,value,"background");break;
                default:throw new InvalidOperationException("Campo de ficha no permitido.");
            }
            game.UserEditedMetadataFields.Add(field);
            remoteDraft.UserEditedMetadataFields.Add(field);
        }
        await remoteLibrary.SaveGameProfileAsync(remoteDraft);
        await games.UpsertAsync(game);
    }
    public async Task StartConfirmedDeviceRecoveryAsync(ConfigureThisDeviceRequest request,string gameName)
    {
        if(recoveryJournal is null)throw new InvalidOperationException("El journal de recuperación no está disponible.");
        if(!request.Confirmed||request.Choice==RemoteSaveChoice.Cancel||request.GameId==Guid.Empty
            ||!Path.IsPathFullyQualified(request.ExecutablePath)||!Path.IsPathFullyQualified(request.SavePath))
            throw new InvalidOperationException("La restauración confirmada no contiene rutas e identidad válidas.");
        if(IsRecoveryBusy)throw new InvalidOperationException("Ya hay una restauración en curso.");
        var pending=(await recoveryJournal.ListAsync()).Where(value=>value.GameId==request.GameId&&value.DeviceId==paths.CurrentDeviceId
            &&value.Stage!=RecoveryOperationStage.Completed&&value.Stage!=RecoveryOperationStage.Blocked
            &&value.Stage!=RecoveryOperationStage.ReviewRequired).ToArray();
        if(pending.Length>1||pending.Length==1&&(!SameRecoveryPath(pending[0].OriginalSavePath,request.SavePath)
            ||!SameRecoveryPath(pending[0].ExecutablePath,request.ExecutablePath)||pending[0].Choice!=request.Choice))
            throw new InvalidOperationException("Hay otra recuperación pendiente para este juego; revisa su estado antes de iniciar una nueva.");
        if(pending.Length==1)
        {
            request=request with{OperationId=pending[0].OperationId};
        }
        else await recoveryJournal.SaveAsync(new RecoveryOperation{OperationId=request.OperationId,GameId=request.GameId,DeviceId=paths.CurrentDeviceId,
            Stage=RecoveryOperationStage.Planned,Choice=request.Choice,ExecutablePath=Path.GetFullPath(request.ExecutablePath),
            OriginalSavePath=Path.GetFullPath(request.SavePath),RemoteCommitId=request.ExpectedRemoteCommitId});
        activeRecoveryGameId=request.GameId;RecoveryHasError=false;RecoveryStatus=$"Comprobando {gameName} y preparando la restauración…";IsRecoveryFooterVisible=true;OnChanged(nameof(IsRecoveryBusy));SetRecoveryItemState(request.GameId,true);
        _=RunConfirmedDeviceRecoveryAsync(request,gameName);
    }
    private async Task RunConfirmedDeviceRecoveryAsync(ConfigureThisDeviceRequest request,string gameName)
    {
        var finished=false;
        void Changed(RecoveryOperation operation)
        {
            if(operation.OperationId!=request.OperationId)return;
            var stage=operation.Stage;
            void Update(){if(!finished)RecoveryStatus=$"{gameName}: {RecoveryPhase(stage)}";}
            var dispatcher=System.Windows.Application.Current?.Dispatcher;
            if(dispatcher is not null&&!dispatcher.CheckAccess())_=dispatcher.BeginInvoke(Update);
            else Update();
        }
        if(recoveryJournal is RemoteRecoveryJournal source)source.Changed+=Changed;
        try
        {
            var result=await ConfigureThisDeviceAsync(request);
            finished=true;
            RecoveryHasError=!result.Success;
            RecoveryStatus=result.Success?$"¡Partidas restauradas! {gameName} ya está protegido":$"No se pudo completar la restauración de {gameName}: {result.Message}";
        }
        catch(Exception ex){finished=true;RecoveryHasError=true;RecoveryStatus=$"No se pudo completar la restauración de {gameName}: {ex.Message}";}
        finally
        {
            if(recoveryJournal is RemoteRecoveryJournal journalSource)journalSource.Changed-=Changed;
            activeRecoveryGameId=null;OnChanged(nameof(IsRecoveryBusy));SetRecoveryItemState(request.GameId,false);
            var shown=RecoveryStatus;_ = HideRecoveryResultLaterAsync(shown);
        }
    }
    private static string RecoveryPhase(RecoveryOperationStage stage)=>stage switch
    {
        RecoveryOperationStage.LocalPreserved=>"Partida local conservada; comprobando Google Drive…",
        RecoveryOperationStage.RemoteVerified=>"Preparando la protección local…",
        RecoveryOperationStage.SourcePrepared=>"Reparando la carpeta de partidas…",
        RecoveryOperationStage.JunctionVerified=>"Verificando los archivos recuperados…",
        RecoveryOperationStage.Registered or RecoveryOperationStage.Published or RecoveryOperationStage.Completed=>"Finalizando y limpiando archivos temporales…",
        RecoveryOperationStage.Recoverable or RecoveryOperationStage.Blocked=>"Restauración detenida; se conserva el journal para reanudar…",
        _=>"Comprobando Current y preparando la restauración…"
    };
    private async Task HideRecoveryResultLaterAsync(string shown)
    {
        await Task.Delay(TimeSpan.FromSeconds(8));
        if(!IsRecoveryBusy&&RecoveryStatus==shown)IsRecoveryFooterVisible=false;
    }
    private static bool SameRecoveryPath(string left,string right)=>string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),StringComparison.OrdinalIgnoreCase);
    private void SetRecoveryItemState(Guid gameId,bool busy)
    {
        foreach(var item in LibraryGames.Concat(FavoriteGames).Concat(RecentGames).Where(value=>value.Game.Id==gameId))item.SetRecoveryInProgress(busy);
    }
    public async Task<ConfigureThisDeviceResult> ConfigureThisDeviceAsync(ConfigureThisDeviceRequest request){var result=await Task.Run(()=>configureDevice.ConfigureAsync(request));var pathHintPending=false;string? reviewPending=null;if(result.Success){try{var configuredGame=await games.GetAsync(request.GameId);var configuredInstallation=await installations.GetAsync(request.GameId,library.CurrentDeviceId);if(configuredGame is not null&&configuredInstallation is not null){var preparedLaunch=await launcher.PrepareAsync(configuredGame,configuredInstallation);if(preparedLaunch.Success){var antiUacSetup=await antiUac.ConfigureRequiredAsync(configuredInstallation,preparedLaunch);if(antiUacSetup is not null){antiUacEnabled=await antiUac.IsEnabledAsync();OnChanged(nameof(AntiUacEnabled));if(!antiUacSetup.Success)reviewPending="Anti-UAC pendiente: "+antiUacSetup.Message;}}}}catch(Exception ex){reviewPending="Anti-UAC pendiente: "+ex.Message;}try{await configureDevice.ReconcileCompletedRecoveriesAsync();}catch(Exception ex){reviewPending=ex.Message;}if(remoteLibrary is not null)try{await remoteLibrary.SynchronizeAsync();}catch{pathHintPending=true;}if(saveHealth is not null)await RefreshGameHealthAsync(request.GameId);CurrentPage="Library";}if(result.Success&&unprotectedWarnings is not null)await unprotectedWarnings.ClearAsync(request.GameId);Status=reviewPending is not null?"La restauración terminó, pero quedó pendiente revisar un conflicto anterior: "+reviewPending:pathHintPending?"La configuración local terminó; la última ubicación se publicará cuando vuelva Drive.":result.Message;return result;}
    public Task<RemoteGameCatalogEntry?> GetRemoteGameAsync(Guid gameId)=>remoteLibrary.GetRemoteGameAsync(gameId);
    public async Task<RememberedGameSetup?> FindRememberedSetupAsync(string name,string? providerId,string? externalId)=>
        await RememberedGameSetupFinder.FindAsync(await games.GetAllAsync(),id=>remoteLibrary.GetRemoteGameAsync(id),name,providerId,externalId);
    public async Task UpdateKnownSavePathsAsync(Guid gameId,IReadOnlyList<string> paths)
    {
        var canonical=paths.Select(PortableSavePath.CanonicalPortable).Where(value=>value is not null).Select(value=>value!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if(canonical.Length!=paths.Count||canonical.Any(value=>!PortableSavePath.IsSafe(value)))throw new InvalidOperationException("Cada ruta debe ser portable y estar bajo una ubicación segura, como %APPDATA%, %LOCALAPPDATA%, %LOCALLOW% o %DOCUMENTS%.");
        var local=(await profiles.GetByGameAsync(gameId)).Where(value=>value.DeviceId==library.CurrentDeviceId).ToArray();
        foreach(var profile in local.Where(value=>{var path=PortableSavePath.CanonicalPortable(value.OriginalPathTemplate);return path is not null&&!canonical.Contains(path,StringComparer.OrdinalIgnoreCase);})){if(!string.IsNullOrWhiteSpace(profile.JunctionTarget)||profile.JunctionStatus.Equals("Enabled",StringComparison.OrdinalIgnoreCase)||profile.JunctionStatus.Equals("Active",StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("La ruta protegida activa no se edita desde esta lista. Usa «Configurar protección de partidas» en el juego.");await profiles.DeleteAsync(profile.Id);}
        await remoteLibrary.UpdateKnownSavePathsAsync(gameId,canonical.Select(value=>new RemoteKnownSavePath{PortablePath=value,Source="Editada por el usuario"}).ToArray());
        ApplyKnownSavePathKnowledgeDelta(gameId,canonical);Status="Rutas conocidas actualizadas.";
    }
    private void ApplyKnownSavePathKnowledgeDelta(Guid gameId,IReadOnlyList<string> paths)
    {
        var existing=KnownSavePathKnowledge.Where(value=>value.GameId==gameId).ToArray();var seed=existing.OrderByDescending(value=>value.IsActive).ThenByDescending(value=>value.ModifiedUtc).FirstOrDefault();if(seed is null)return;var replacement=paths.Select(path=>seed with{PortablePath=path,ResolvedPath=PortableSavePath.Expand(path),ModifiedUtc=DateTimeOffset.UtcNow}).ToArray();var first=KnownSavePathKnowledge.IndexOf(existing[0]);foreach(var value in existing)KnownSavePathKnowledge.Remove(value);for(var index=0;index<replacement.Length;index++)KnownSavePathKnowledge.Insert(Math.Min(first+index,KnownSavePathKnowledge.Count),replacement[index]);OnChanged(nameof(KnownSavePathGameCount));
    }
    public async Task<GoogleDriveAccountStatus> TestGoogleDriveAsync(){var generation=googleDriveGeneration;if(GoogleDriveStatus.State==GoogleDriveConnectionState.Connected){GoogleDriveStatus=GoogleDriveStatus with{Message="Comprobando la carpeta remota…",CanOpenRoot=false,RootState=RemoteRootState.Resolving};NotifyGoogleDrive();}var result=await googleDrive.TestConnectionAsync();if(generation!=googleDriveGeneration)return GoogleDriveStatus;GoogleDriveStatus=result;NotifyGoogleDrive();await RefreshLibraryAsync();return GoogleDriveStatus;}
    private readonly object currentVerificationGate=new();
    private Task<IReadOnlyList<CloudCurrentVerificationResult>>? currentVerificationWork;
    public Task<IReadOnlyList<CloudCurrentVerificationResult>> VerifyPendingCloudPackagesAsync(CancellationToken ct=default)
    {
        if(currentVerifier is null||!IsGoogleDriveConnected)return Task.FromResult<IReadOnlyList<CloudCurrentVerificationResult>>([]);
        lock(currentVerificationGate)
            return currentVerificationWork is {IsCompleted:false} ? currentVerificationWork : currentVerificationWork=RunCurrentVerificationAsync(googleDriveGeneration,ct);
    }
    private async Task<IReadOnlyList<CloudCurrentVerificationResult>> RunCurrentVerificationAsync(long generation,CancellationToken ct)
    {
        var results=await Task.Run(()=>currentVerifier!.VerifyPendingAsync(ct),ct);
        if(generation!=googleDriveGeneration||!IsGoogleDriveConnected||results.Count==0)return results;
        var states=await cloudStatus.GetAllAsync(ct);
        void Apply()
        {
            if(generation!=googleDriveGeneration||!IsGoogleDriveConnected)return;
            Replace(CloudGames,states.Select(state=>results.FirstOrDefault(result=>result.GameId==state.GameId&&!result.Verified) is {} failure
                ? state with{StatusDetails=state.StatusDetails+"\n"+failure.Message}:state));
        }
        var dispatcher=System.Windows.Application.Current?.Dispatcher;
        if(dispatcher is not null&&!dispatcher.CheckAccess())await dispatcher.InvokeAsync(Apply);else Apply();
        return results;
    }
    private async Task QueueCurrentVerificationAsync()
    {
        try{await VerifyPendingCloudPackagesAsync();}
        catch(Exception ex){System.Diagnostics.Debug.WriteLine("Cloud verification pending: "+ex.Message);}
    }
    public async Task DisconnectGoogleDriveAsync(){var generation=++googleDriveGeneration;await googleDrive.DisconnectAsync();if(generation!=googleDriveGeneration)return;await RefreshGoogleDriveStatusAsync();await RefreshLibraryAsync();}
    public async Task<GoogleDriveAccountStatus> RevokeGoogleDriveAsync(){var generation=++googleDriveGeneration;var result=await googleDrive.RevokeAsync();if(generation!=googleDriveGeneration)return GoogleDriveStatus;GoogleDriveStatus=result;NotifyGoogleDrive();await RefreshLibraryAsync();return GoogleDriveStatus;}
    public async Task ForgetGoogleDriveConfigurationAsync(){var generation=++googleDriveGeneration;await googleDrive.ForgetConfigurationAsync();if(generation!=googleDriveGeneration)return;await RefreshGoogleDriveStatusAsync();await RefreshLibraryAsync();}
    public async Task<SaveSyncCheckResult> ConfigureGoogleDriveAsync(SaveProfile profile)
    {
        if(IsGoogleDriveConfigurationBusy)return new(false,SaveSyncState.Error,SaveSyncDecision.None,SaveSyncErrorCode.Busy,"Ya hay una configuración de Google Drive en curso.",true,null,null);
        IsGoogleDriveConfigurationBusy=true;GoogleDriveConfigurationStatus="Configurando estructura remota…";Status=GoogleDriveConfigurationStatus;
        try
        {
            if(profile.GameId is null)return new(false,SaveSyncState.Error,SaveSyncDecision.None,SaveSyncErrorCode.NotConfigured,"El perfil no está asociado a un juego.",false,null,null);var game=await games.GetAsync(profile.GameId.Value);if(game is null)return new(false,SaveSyncState.Error,SaveSyncDecision.None,SaveSyncErrorCode.NotConfigured,"El juego asociado ya no existe.",false,null,null);var locator=await googleDrive.GetProfileRemoteLocatorAsync(profile.Id,game.Id,game.Name,profile.DisplayProfileName);var result=await saveSync.ConfigureAsync(profile.Id,locator,true);await RefreshAsync();var refreshed=Profiles.FirstOrDefault(value=>value.Id==profile.Id);var path=refreshed?.RepositoryPath??profile.RepositoryPath??"SYNCORE Server/Juegos";GoogleDriveConfigurationStatus=result.Success?$"Google Drive configurado; los recursos anteriores se consolidaron sin borrar partidas. Primera subida pendiente. Remoto: {path}":result.ErrorCode==SaveSyncErrorCode.RecoveryBlocked?"Migración incompleta detectada. Puede consolidarse de forma segura sin borrar partidas; revisa el diagnóstico y vuelve a intentarlo.":$"No se pudo configurar Google Drive: {result.Message}";Status=GoogleDriveConfigurationStatus;return result with{Message=result.Success?$"Google Drive configurado y estructura reparada.\n\nLos recursos anteriores se han consolidado sin borrar partidas.\n\nRuta remota:\n{path}\n\nLa primera subida todavía no se ha realizado.":result.ErrorCode==SaveSyncErrorCode.RecoveryBlocked?GoogleDriveConfigurationStatus:result.Message};
        }
        catch(Exception ex){GoogleDriveConfigurationStatus="No se pudo configurar Google Drive: "+ex.Message;Status=GoogleDriveConfigurationStatus;return new(false,SaveSyncState.Error,SaveSyncDecision.None,SaveSyncErrorCode.Unexpected,GoogleDriveConfigurationStatus,false,null,null);}
        finally{IsGoogleDriveConfigurationBusy=false;}
    }
    public Uri? GetGoogleDriveRootUri()=>googleDrive.GetVerifiedRootBrowserUri();
    private async Task RefreshGoogleDriveStatusAsync(){var generation=googleDriveGeneration;var result=await googleDrive.GetStatusAsync();if(generation!=googleDriveGeneration)return;GoogleDriveStatus=result;NotifyGoogleDrive();_=ResumeConfirmedRemoteDeleteCleanupAsync();if(IsGoogleDriveConnected)_=QueueCurrentVerificationAsync();}
    private void NotifyGoogleDrive(){foreach(var name in new[]{nameof(GoogleDriveStatus),nameof(GoogleDriveStatusText),nameof(GoogleDriveAccountText),nameof(GoogleDriveScope),nameof(GoogleDriveRootStateText),nameof(CanOpenGoogleDriveRoot),nameof(IsGoogleDriveConnected),nameof(NeedsGoogleDriveAuthorization),nameof(CanConnectGoogleDrive),nameof(GoogleDriveConnectText),nameof(RepairCompletionMessage),nameof(CanDeleteRemoteGameData),nameof(SidebarIdentity),nameof(SidebarIdentityStatus),nameof(GlobalSyncStatus)})OnChanged(name);}
    internal static string ResolveSidebarIdentity(GoogleDriveAccountStatus status,string? windowsUserName){var availableEmail=!string.IsNullOrWhiteSpace(status.EmailAddress)?status.EmailAddress:status.DisplayName?.Contains('@')==true?status.DisplayName:null;var email=status.State==GoogleDriveConnectionState.Connected?availableEmail?.Trim():null;var local=windowsUserName?.Trim().Split('\\','/').LastOrDefault();return !string.IsNullOrWhiteSpace(email)?email:!string.IsNullOrWhiteSpace(local)?local:"Usuario local";}
    public Task<bool> ShouldWarnUnprotectedPlayAsync(Guid gameId)=>unprotectedWarnings.ShouldWarnAsync(gameId);
    public Task SuppressUnprotectedPlayWarningAsync(Guid gameId)=>unprotectedWarnings.SuppressAsync(gameId);
    public Task<SaveSyncCheckResult> PrepareSaveSyncForLaunchAsync(LibraryGameItem item,bool confirmInitial=false)=>Task.FromResult(new SaveSyncCheckResult(true,SaveSyncState.NoChanges,SaveSyncDecision.None,SaveSyncErrorCode.None,"La nube automática se comprobará en el lanzamiento protegido.",true,null,null));
    public async Task<GameLaunchPreparation> PrepareLaunchAsync(LibraryGameItem item){if(IsGameRecoveryInProgress(item.Game.Id))return new(false,GameLaunchErrorCode.BlockedPath,"La restauración de partidas sigue en curso.",null,null,null,null,null,"",false,[]);if(item.Installation is null)return new(false,GameLaunchErrorCode.NotInstalled,"No existe una instalación local.",null,null,null,null,null,"",false,[]);if(!item.HasSavePath)return await launcher.PrepareAsync(item.Game,item.Installation);return await launcher.PrepareAsync(item.Game,item.Installation);}
    public Task<GameBindingPlan> PrepareGameBindingAsync(Guid gameId,string selectedPath)=>binding.PrepareAsync(gameId,selectedPath);
    public async Task<GameBindingResult> ConfirmGameBindingAsync(GameBindingPlan plan,bool removeDuplicate){var result=await binding.ConfirmAsync(plan,removeDuplicate);if(result.Success)await antiUac.RemoveAsync(plan.TargetGameId);if(result.Success&&result.RemovedGameId.HasValue){try{await remoteLibrary.SynchronizeAsync();}catch{Status="La retirada del duplicado se sincronizará cuando vuelva la conexión.";}}await RefreshAsync();return result;}
    public async Task<LegacyMigrationPreview> PreviewMigrationAsync(Guid gameId)
    {
        var saveSet=await cloudState.GetSaveSetAsync(gameId,library.CurrentDeviceId)??throw new InvalidOperationException("El juego no tiene un SaveSet local.");var profile=(await profiles.GetByGameAsync(gameId)).SingleOrDefault()??throw new InvalidOperationException("La partida legacy no es inequívoca.");return await migration.PreviewAsync(saveSet,profile);
    }
    public async Task<LegacyMigrationExecutionResult> PrepareMigrationAsync(LegacyMigrationPreview preview){var result=await migration.PrepareAsync(preview);await RefreshAsync();return result;}
    public async Task<LegacyMigrationExecutionResult> ExecuteMigrationAsync(Guid gameId,bool confirmed){var saveSet=await cloudState.GetSaveSetAsync(gameId,library.CurrentDeviceId)??throw new InvalidOperationException("El SaveSet ya no existe.");if(saveSet.MigrationOperationId is null)throw new InvalidOperationException("No existe una migración preparada.");var result=await migration.ExecuteAsync(gameId,saveSet.MigrationOperationId.Value,confirmed);await RefreshAsync();return result;}
    public bool TryBeginLaunch(){if(IsLaunchBusy)return false;IsLaunchBusy=true;return true;}
    public void EndLaunch()=>IsLaunchBusy=false;
    public Task ConfirmLaunchAsync(LibraryGameItem item,GameLaunchPreparation preparation)=>launcher.ConfirmAsync(item.Installation!,preparation);
    public Task CancelLaunchAsync(LibraryGameItem item)=>launcher.CancelAsync(item.Game);
    public async Task<GameLaunchResult> LaunchAsync(LibraryGameItem item)
    {
        if(IsGameRecoveryInProgress(item.Game.Id))return new(false,GameLaunchErrorCode.BlockedPath,"La restauración de partidas sigue en curso.",null,null,null,null,[]);
        if(item.Installation is null)return new(false,GameLaunchErrorCode.NotInstalled,"No existe una instalación local.",null,null,null,null,[]);
        var dlssExecutable=item.Installation.ResolvedExecutablePath??item.Installation.ExecutablePath??item.Installation.LaunchPath;
        if(!await Dlss5SwapperBackend.Shared.PrepareForLaunchAsync(dlssExecutable,item.Installation.Arguments))return new(false,GameLaunchErrorCode.BlockedPath,"Hay una preparación DLSS 5 pendiente de recuperación; no se han sobrescrito los cambios del juego.",null,null,null,null,[]);
        if(item.Installation is null)return new(false,GameLaunchErrorCode.NotInstalled,"No existe una instalación local.",null,null,null,null,[]);GameLaunchResult result;if(!item.HasSavePath){result=await launcher.LaunchAsync(item.Game,item.Installation);Status=result.Success?"Juego iniciado sin protección de partidas.":result.Message;}else{var protectedResult=await protectedLauncher.LaunchAsync(item.Game.Id);result=protectedResult.Launch??new GameLaunchResult(false,protectedResult.Cloud.State==CloudEngineState.Conflict?GameLaunchErrorCode.SaveConflict:GameLaunchErrorCode.Unexpected,protectedResult.Message,null,null,null,null,[]);Status=protectedResult.Message;await RefreshGameHealthAsync(item.Game.Id);}if(result.Success){ActiveSession=launcher.ActiveSession;Dlss5Service.Shared.Observe(ActiveSession?.TrackedProcessId,ActiveSession?.TrackedProcessStartUtc);}else await RefreshAsync();return result;
    }
    public Task PrepareForShutdownAsync()=>launcher.PrepareForShutdownAsync();
    internal async Task<ShellExitDecision> GetApplicationExitDecisionAsync(CancellationToken ct=default)
    {
        if(isSyncBusy)return ShellExitPolicy.Decide(ShellExitIntent.ShutdownApplication,true,[]);
        try{return ShellExitPolicy.Decide(ShellExitIntent.ShutdownApplication,false,await cloudState.GetIncompleteOperationsAsync(ct));}
        catch{return ShellExitPolicy.Decide(ShellExitIntent.ShutdownApplication,true,[]);}
    }
    public void CancelSyncAtSafePoint(){syncCancellation?.Cancel();cloudEngine.RequestShutdown();}
    private async Task<T> RunSyncAsync<T>(Func<IProgress<SaveSyncProgress>,CancellationToken,Task<T>> action)
    {
        if(IsSyncBusy)throw new InvalidOperationException("Ya hay una sincronización en curso.");var operation=Guid.NewGuid();transfers.StartOrUpdate(operation,null,"","Sincronización de partidas",TransferStage.Preparing);syncCancellation=new();IsSyncBusy=true;SyncProgressMessage="Comprobando tu partida…";IsSyncProgressIndeterminate=true;SyncProgressValue=0;var progress=new Progress<SaveSyncProgress>(value=>{SyncProgressMessage=value.Message;IsSyncProgressIndeterminate=!value.Percentage.HasValue;if(value.Percentage.HasValue)SyncProgressValue=value.Percentage.Value;Status=value.Message;var stage=value.Message.Contains("descarg",StringComparison.OrdinalIgnoreCase)?TransferStage.Downloading:value.Message.Contains("verific",StringComparison.OrdinalIgnoreCase)?TransferStage.Verifying:value.Message.Contains("sub",StringComparison.OrdinalIgnoreCase)?TransferStage.Uploading:TransferStage.Preparing;transfers.Report(operation,stage,(long)(value.Percentage??0),100);});try{var result=await action(progress,syncCancellation.Token);transfers.Complete(operation);return result;}catch(OperationCanceledException){transfers.Cancel(operation);throw;}catch(Exception ex){transfers.Fail(operation,ex.Message,ex is HttpRequestException);throw;}finally{syncCancellation.Dispose();syncCancellation=null;IsSyncBusy=false;}
    }
    public void AddCandidate(GameCandidate candidate){Candidates.Add(candidate);CurrentPage="Discovery";}
    public void RefreshCandidate(GameCandidate candidate){var index=Candidates.IndexOf(candidate);if(index<0)return;Candidates.RemoveAt(index);Candidates.Insert(index,candidate);}
    private void SelectHighConfidence(){foreach(var candidate in Candidates)candidate.IsSelected=candidate.Confidence==CandidateConfidence.High&&!candidate.IsIgnored&&!candidate.IsAlreadyRegistered;Replace(Candidates,Candidates.ToArray());}
    private void DeselectCandidates(){foreach(var candidate in Candidates)candidate.IsSelected=false;Replace(Candidates,Candidates.ToArray());}
    private void IgnoreCandidate(object? value){if(value is not GameCandidate candidate)return;candidate.IsIgnored=true;candidate.IsSelected=false;candidate.DuplicateResolution=DuplicateResolution.Ignore;candidate.Warnings.Add("Ignorado por el usuario.");Replace(Candidates,Candidates.ToArray());}
    internal async Task ToggleFavoriteAsync(object? value){if(value is not LibraryGameItem item)return;await library.SetFavoriteAsync(item.Game.Id,!item.Game.IsFavorite);await RefreshAsync();}
    private readonly SemaphoreSlim favoriteWrites=new(1,1);
    internal async Task PersistConsoleFavoriteAsync(LibraryGameItem item,bool value){await favoriteWrites.WaitAsync();try{await Task.Run(()=>library.SetFavoriteAsync(item.Game.Id,value));}finally{favoriteWrites.Release();}}
    internal void SetFavoritePresentation(LibraryGameItem item,bool value)
    {
        item.Game.IsFavorite=value;item.NotifyFavoriteChanged();foreach(var game in Games.Where(game=>game.Id==item.Game.Id))game.IsFavorite=value;
        foreach(var row in LibraryGames.Where(row=>row.Game.Id==item.Game.Id)){row.Game.IsFavorite=value;row.NotifyFavoriteChanged();}
        if(value&&!FavoriteGames.Any(row=>row.Game.Id==item.Game.Id))FavoriteGames.Add(item);else if(!value)foreach(var row in FavoriteGames.Where(row=>row.Game.Id==item.Game.Id).ToArray())FavoriteGames.Remove(row);
    }
    internal async Task RemoveFromLibraryWithOptionsAsync(object? value,System.Windows.Window? owner=null)
    {
        if(value is not LibraryGameItem item)return;
        var first=ThemedDialogWindow.ShowWithOption("¿Quitar este juego de la biblioteca?","El juego desaparecerá de SYNCORE, pero no se borrarán el juego instalado, tus partidas locales ni las copias guardadas en Google Drive. Si vuelves a añadirlo en el futuro, SYNCORE podrá recuperar sus datos anteriores.","Eliminar también todo el contenido de este juego en Google Drive",acceptText:"Quitar de la biblioteca",cancelText:"Cancelar",optionEnabled:CanDeleteRemoteGameData,optionUnavailableText:"Conecta Google Drive para eliminar también los datos remotos.",owner:owner);
        if(!first.Confirmed)return;
        if(!first.OptionSelected){await RemoveNormallyAsync(item.Game.Id);return;}
        if(!CanDeleteRemoteGameData)
        {
            if(ThemedDialogWindow.Show("Sin conexión a Google Drive","No se puede eliminar de Google Drive mientras no haya conexión. Puedes cancelar o quitar solo el juego de la Biblioteca conservando sus datos en Google Drive.",true,acceptText:"Quitar solo de la Biblioteca",cancelText:"Cancelar",owner:owner))await RemoveNormallyAsync(item.Game.Id);
            return;
        }
        if(!ThemedDialogWindow.Show("¿Eliminar también los datos de Google Drive?","Se eliminará todo el contenido de este juego guardado por SYNCORE en Google Drive. No se eliminarán el juego instalado ni tus partidas locales.\n\nEsta acción no se puede deshacer desde SYNCORE.",true,acceptText:"Eliminar también de Drive",cancelText:"Cancelar",acceptDanger:true,owner:owner))return;
        var authGeneration=googleDriveGeneration;var driveStatus=await googleDrive.TestConnectionAsync();if(authGeneration!=googleDriveGeneration)return;GoogleDriveStatus=driveStatus;NotifyGoogleDrive();if(!CanDeleteRemoteGameData){ThemedDialogWindow.Show("Borrado remoto cancelado","La conexión con Google Drive ya no está disponible. No se eliminó ningún dato remoto.",owner:owner);return;}
        await library.RemoveFromLibraryAsync(item.Game.Id);var pending=await games.GetAsync(item.Game.Id)??throw new InvalidOperationException("Juego no encontrado.");pending.RemoteDeletePending=true;pending.RemoteDeleteError=null;await games.UpsertAsync(pending);await RefreshLocalLibraryStateAsync();Status="Eliminando datos de Google Drive…";_ = ExecuteRemoteDeleteInBackgroundAsync(item.Game.Id);
    }
    private async Task ExecuteRemoteDeleteInBackgroundAsync(Guid gameId,bool confirmedCleanupOnly=false)
    {
        if(!remoteDeleteWork.TryAdd(gameId,0))return;
        Game? game=null;DateTimeOffset? confirmedDeletedUtc=null;var localIntentChanged=false;
        try
        {
            game=await games.GetAsync(gameId);if(game is null||!game.IsRemovedFromLibrary||!game.RemoteDeletePending)return;
            confirmedDeletedUtc=game.RemoteContentDeletedUtc;
            if(confirmedCleanupOnly&&confirmedDeletedUtc is null)return;
            if(confirmedDeletedUtc is null)
            {
                var deletion=await remoteGameDeletion.DeleteAsync(gameId);
                if(deletion.Success)
                {
                    confirmedDeletedUtc=DateTimeOffset.UtcNow;
                    game=await games.GetAsync(gameId);
                    if(game is null||!game.IsRemovedFromLibrary||!game.RemoteDeletePending)
                    {
                        localIntentChanged=true;
                        throw new IOException("La intención local cambió mientras Drive confirmaba el borrado anterior.");
                    }
                    // One durable write records both the verified remote result and the
                    // remaining local work before any auxiliary cleanup can fail or stop.
                    game.RemoteContentDeletedUtc=confirmedDeletedUtc;game.RemoteDeletePending=true;game.RemoteDeleteError=null;
                    game.IsRemovedFromLibrary=true;game.LibraryStateUpdatedUtc=confirmedDeletedUtc;game.LibraryStateSyncPending=false;
                    await games.UpsertAsync(game);
                }
                else throw new IOException(deletion.Message);
            }
            await antiUac.RemoveAsync(gameId);
            await remoteLibrary.ForgetDeletedGameAsync(gameId);
            await library.MarkRemoteContentDeletedAsync(gameId);
            UpdateRemoteDeletePending(await games.GetAllAsync());
            remoteDeleteCleanupRetry.TryRemove(gameId,out _);Status="Datos eliminados de Google Drive";
        }
        catch(Exception ex)
        {
            if(localIntentChanged)
            {
                try{UpdateRemoteDeletePending(await games.GetAllAsync());}catch { }
                Status="Drive confirmó el borrado anterior; el estado local cambió y se conserva sin modificar.";
                return;
            }
            if(confirmedDeletedUtc.HasValue)
                remoteDeleteCleanupRetry.AddOrUpdate(gameId,_=>(1,DateTimeOffset.UtcNow.AddMinutes(1)),(_,prior)=>
                {
                    var attempts=Math.Min(5,prior.Attempts+1);
                    return(attempts,DateTimeOffset.UtcNow.AddMinutes(Math.Min(15,Math.Pow(2,attempts-1))));
                });
            var message=confirmedDeletedUtc.HasValue?"Datos de Drive eliminados; finalización local pendiente · Reintentar":"No se pudo completar el borrado de Google Drive · Reintentar";
            try
            {
                game=await games.GetAsync(gameId);
                if(game is not null)
                {
                    game.RemoteDeletePending=true;game.RemoteDeleteError=ex.Message;game.IsRemovedFromLibrary=true;
                    game.RemoteContentDeletedUtc??=confirmedDeletedUtc;game.LibraryStateSyncPending=game.RemoteContentDeletedUtc is null;
                    await games.UpsertAsync(game);
                    UpdateRemoteDeletePending(await games.GetAllAsync());
                }
            }
            catch { } // The already-persisted intent remains pending if the database is unavailable.
            HasRemoteDeletePending=true;RemoteDeletePendingText=message;OnChanged(nameof(HasRemoteDeletePending));OnChanged(nameof(RemoteDeletePendingText));Status=message;
        }
        finally{remoteDeleteWork.TryRemove(gameId,out _);}
    }
    private async Task RetryRemoteDeleteAsync()
    {
        try
        {
            var pending=(await games.GetAllAsync()).FirstOrDefault(value=>value.RemoteDeletePending);if(pending is null)return;
            if(pending.RemoteContentDeletedUtc is null&&!CanDeleteRemoteGameData){Status="Conecta Google Drive para reintentar el borrado remoto.";return;}
            if(remoteDeleteWork.ContainsKey(pending.Id))return;
            Status=pending.RemoteContentDeletedUtc.HasValue?"Finalizando limpieza local…":"Eliminando datos de Google Drive…";
            await ExecuteRemoteDeleteInBackgroundAsync(pending.Id);
        }
        catch(Exception){HasRemoteDeletePending=true;RemoteDeletePendingText="No se pudo leer la finalización pendiente · Reintentar";OnChanged(nameof(HasRemoteDeletePending));OnChanged(nameof(RemoteDeletePendingText));Status=RemoteDeletePendingText;}
    }
    private async Task ResumeConfirmedRemoteDeleteCleanupAsync()
    {
        try
        {
            var pending=(await games.GetAllAsync()).FirstOrDefault(value=>value.IsRemovedFromLibrary&&value.RemoteDeletePending&&value.RemoteContentDeletedUtc.HasValue
                &&!remoteDeleteWork.ContainsKey(value.Id)&&(!remoteDeleteCleanupRetry.TryGetValue(value.Id,out var retry)||retry.RetryAfter<=DateTimeOffset.UtcNow));
            if(pending is not null)await ExecuteRemoteDeleteInBackgroundAsync(pending.Id,confirmedCleanupOnly:true);
        }
        catch { } // A later existing status refresh retries local work; this never starts a remote deletion.
    }
    private async Task RemoveNormallyAsync(Guid gameId){await library.RemoveFromLibraryAsync(gameId);await RefreshLocalLibraryStateAsync();Status="Juego quitado localmente · Sincronización pendiente.";if(IsGoogleDriveConnected)_ = SynchronizeLibraryStateInBackgroundAsync(gameId,"Juego quitado y sincronizado.");}
    internal Task RemoveFromLibraryOnlyAsync(Guid gameId)=>RemoveNormallyAsync(gameId);
    public Task<Game?> FindRestorableGameAsync(Game identity)=>library.FindRestorableAsync(identity);
    public Task<Game?> FindGameByExternalIdentityAsync(string providerId,string externalId)=>library.FindByExternalIdentityAsync(providerId,externalId);
    public Task<Game?> GetMatchedGameAsync(Guid gameId)=>games.GetAsync(gameId);
    private async Task RemoveFromLibraryAsync(object? value){if(value is not LibraryGameItem item)return;if(!ThemedDialogWindow.Show("¿Quitar este juego de la biblioteca?","El juego desaparecerá de SYNCORE, pero no se borrarán el juego instalado, tus partidas locales ni las copias guardadas en Google Drive. Si vuelves a añadirlo en el futuro, SYNCORE podrá recuperar sus datos anteriores.",true,acceptText:"Quitar de la biblioteca",cancelText:"Cancelar"))return;await library.RemoveFromLibraryAsync(item.Game.Id);var pending=false;try{await remoteLibrary.SynchronizeAsync();}catch{pending=true;}await RefreshAsync();if(pending)Status="Juego quitado localmente; la marca se sincronizará cuando vuelva la conexión.";}
    private async Task RenameCategoryAsync(){if(SelectedCategory is null||string.IsNullOrWhiteSpace(CategoryRenameName))return;await library.RenameCategoryAsync(SelectedCategory.Id,CategoryRenameName);await RefreshAsync();}
    private async Task PreviewLegacyAsync(){LegacyResults.Clear();LegacyChoices.Clear();try{var preview=await legacy.PreviewAsync(LegacyFolder);foreach(var item in preview.Items)LegacyChoices.Add(new(item));foreach(var warning in preview.Warnings)LegacyResults.Add("AVISO: "+warning);Status=$"Vista previa Read Only: {preview.Items.Count} perfiles con propuesta conjunta de juego, instalación y save.";}catch(Exception ex){LegacyResults.Add("ERROR: "+ex.Message);Status="No se pudo leer Legacy";}}
    private async Task ImportLegacyAsync(){var selected=LegacyChoices.Where(choice=>choice.IsSelected&&choice.IsSelectable).Select(choice=>choice.Item with{Selected=true}).ToArray();if(selected.Length==0){Status="No hay perfiles permitidos seleccionados.";return;}if(!ThemedDialogWindow.Show("Confirmar importación Legacy",$"Se importarán {selected.Length} revisiones conjuntas. Legacy seguirá en solo lectura; no se crearán junctions ni se moverán saves.",true)){Status="Importación cancelada sin cambios.";return;}var imported=await legacy.ImportAsync(selected);Status=$"Importación completada: {imported} registros conjuntos. Legacy no se modificó.";await RefreshAsync();}
    private void UpdateManualScope(){DiscoveryScope=string.IsNullOrWhiteSpace(DiscoveryFolder)?"Alcance: selecciona una carpeta":$"Alcance: solo {DiscoveryFolder} · subcarpetas: {(IncludeSubfolders?"sí":"no")}";}
    private async Task RecalculatePendingDuplicatesAsync(){foreach(var candidate in Candidates.ToArray()){try{var refreshed=await discovery.InspectManualAsync(candidate.SourcePath);candidate.DuplicateGameId=refreshed.DuplicateGameId;candidate.IsAlreadyRegistered=refreshed.IsAlreadyRegistered;candidate.IsInstalledOnDevice=refreshed.IsInstalledOnDevice;if(refreshed.DuplicateGameId.HasValue&&!candidate.Warnings.Any(value=>value.Contains("duplicado",StringComparison.OrdinalIgnoreCase)))candidate.Warnings.AddRange(refreshed.Warnings.Where(value=>value.Contains("duplicado",StringComparison.OrdinalIgnoreCase)));}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException){candidate.Warnings.Add("No se pudo recalcular el estado del candidato: "+ex.Message);}}Replace(Candidates,Candidates.ToArray());}
    private static void Replace<T>(ObservableCollection<T> target,IEnumerable<T> values){target.Clear();foreach(var value in values)target.Add(value);}
    internal static string LaunchBehaviorSettingValue(string value)=>value.StartsWith("Minimizar",StringComparison.Ordinal)?"Minimize":"KeepVisible";
    internal static string LaunchBehaviorLabel(string? value)=>value=="KeepVisible"?"Mantener SYNCORE visible":"Minimizar SYNCORE";
    private async Task LoadLaunchBehaviorAsync(){launchBehavior=LaunchBehaviorLabel(await settings.GetAsync("launcher.behavior"));OnChanged(nameof(LaunchBehavior));OnChanged(nameof(MinimizeOnLaunch));OnChanged(nameof(KeepVisibleOnLaunch));}
    private async Task LoadAntiUacAsync(){antiUacEnabled=await antiUac.InitializeAsync();antiUacLoaded=true;OnChanged(nameof(AntiUacEnabled));}
    internal Task<bool> ShouldNotifyUpdateAsync(string version)=>new UpdateNoticePreferences(settings).ShouldNotifyAsync(version);
    internal async Task RecordUpdateNoticeAsync(bool later=false)
    {
        if(AvailableUpdateVersion is not {} version)return;
        try{await new UpdateNoticePreferences(settings).RecordAsync(version,later);}
        catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex);}
    }
    internal Task<UpdateCheckResult?> CheckForUpdatesAtStartupAsync()=>startupUpdatePresentation??=ObserveInitialUpdateAsync();
    private async Task<UpdateCheckResult?> ObserveInitialUpdateAsync()
    {
        if(updater is null||startupUpdateCheck is null)return null;
        IsUpdateBusy=true;IsUpdateProgressIndeterminate=true;UpdateProgress=0;UpdateStatus="Buscando actualizaciones…";
        try
        {
            var result=await startupUpdateCheck.CheckOnceAsync();if(result is not null)ApplyUpdateCheck(result,false);return result;
        }
        catch(Exception){return null;/* La comprobación automática nunca debe afectar al arranque. */}
        finally{IsUpdateBusy=false;}
    }
    private async Task CheckUpdatesManualAsync()
    {
        CurrentPage="About";
        _=await CheckUpdatesFromConsoleAsync();
    }
    internal async Task<UpdateCheckResult> CheckUpdatesFromConsoleAsync()
    {
        if(updater is null)return UpdateCheckResult.None("El actualizador no está disponible.");
        if(IsUpdateBusy)return UpdateCheckResult.None("Ya hay una comprobación de actualizaciones en curso.");
        CanUpdateAnyway=false;IsUpdateBusy=true;IsUpdateProgressIndeterminate=true;UpdateProgress=0;UpdateStatus="Buscando actualizaciones…";UpdateAvailable=false;
        try{var result=await updater.CheckAsync(true);ApplyUpdateCheck(result,true);return result;}
        finally{IsUpdateBusy=false;}
    }
    private bool updateNoticeStarting;
    internal async Task StartUpdateFromNoticeAsync()
    {
        if(updateNoticeStarting||IsUpdateBusy)return;
        updateNoticeStarting=true;
        try
        {
            if(!UpdateAvailable)await CheckUpdatesFromConsoleAsync();
            if(UpdateAvailable)await UpdateNowAsync();
        }
        finally{updateNoticeStarting=false;}
    }
    internal Task StartPreparedUpdateFromConsoleAsync()=>UpdateNowAsync();
    internal Task ContinuePreparedUpdateFromConsoleAsync()=>UpdateAnywayAsync();
    private void ApplyUpdateCheck(UpdateCheckResult result,bool manual)
    {
        pendingUpdate=result.IsAvailable?result:null;var nextStatus=result.IsAvailable?$"Disponible v{result.Manifest!.Version}. {result.Notes??"Consulta GitHub Releases para ver todas las notas."}":result.Message;var availabilityChanged=updateAvailable!=result.IsAvailable;var statusChanged=updateStatus!=nextStatus;updateAvailable=result.IsAvailable;updateStatus=nextStatus;if(statusChanged)OnChanged(nameof(UpdateStatus));if(availabilityChanged){OnChanged(nameof(UpdateAvailable));OnChanged(nameof(UpdateButtonText));}OnChanged(nameof(AvailableUpdateVersion));OnChanged(nameof(AvailableUpdateNotes));
    }
    private async Task UpdateNowAsync()
    {
        CurrentPage="About";
        if(IsUpdateBusy)return;if(updater is null)return;if(!UpdateAvailable){await CheckUpdatesManualAsync();return;}if(pendingUpdate is null){UpdateStatus="No hay una actualización preparada. Vuelve a buscar actualizaciones.";return;}
        var safety=UpdateSafety;if(!safety.SafeToInstall){CanUpdateAnyway=false;UpdateStatus=safety.Message;return;}
        if(safety.HasRecoverableCloudWork)
        {
            IsUpdateBusy=true;IsUpdateProgressIndeterminate=true;UpdateStatus="SYNCORE está terminando una sincronización. La actualización comenzará cuando sea seguro.";
            try{await Task.Delay(TimeSpan.FromSeconds(3));}finally{IsUpdateBusy=false;}
            safety=UpdateSafety;if(!safety.SafeToInstall){CanUpdateAnyway=false;UpdateStatus=safety.Message;return;}
            if(safety.HasRecoverableCloudWork){CanUpdateAnyway=true;UpdateStatus="La sincronización no ha terminado, pero no hay ninguna operación crítica sobre tus partidas. Puedes actualizar de todos modos.";return;}
        }
        await StartUpdateAsync(false);
    }
    private async Task UpdateAnywayAsync()
    {
        if(IsUpdateBusy||!CanUpdateAnyway)return;var safety=UpdateSafety;if(!safety.SafeToInstall){CanUpdateAnyway=false;UpdateStatus=safety.Message;return;}
        await StartUpdateAsync(true);
    }
    private async Task StartUpdateAsync(bool deferCloudWork)
    {
        if(updater is null||pendingUpdate is null)return;
        CurrentPage="About";
        if(updater.InstallationProblem is {} problem){UpdateStatus=problem;Status=problem;return;}
        IsUpdateBusy=true;IsUpdateProgressIndeterminate=true;UpdateProgress=0;CanUpdateAnyway=false;try
        {
            if(deferCloudWork){UpdateStatus="Cerrando transferencias pendientes de forma segura…";transfers.DeferRecoverableWorkForUpdate();if(!UpdateSafety.SafeToInstall){UpdateStatus=UpdateSafety.Message;return;}}
            UpdateStatus="Descargando actualización…";
            var progress=new Progress<double?>(value=>{IsUpdateProgressIndeterminate=!value.HasValue;if(value.HasValue)UpdateProgress=value.Value;});
            var download=downloadedUpdate=await updater.DownloadAsync(pendingUpdate,progress);if(!download.Success){UpdateStatus=download.Message;return;}
            UpdateStatus="Verificando descarga y preparando actualización…";IsUpdateProgressIndeterminate=true;
            var install=await updater.PrepareInstallAsync(download,()=>UpdateSafety.SafeToInstall);if(!install.Success||install.Plan is null){UpdateStatus=install.Message;Status=install.Message;return;}
            pendingInstallPlan=install.Plan;UpdateStatus="Preparando actualización…";SetupUpdateHelper.Start(install.Plan);System.Windows.Application.Current.Shutdown();
        }
        catch(Exception ex){UpdateStatus="No se pudo iniciar la actualización: "+ex.Message;Status=UpdateStatus;}
        finally{IsUpdateBusy=false;}
    }
    public Task<OperationResult> ConfigureAntiUacAsync(LibraryGameItem item,GameLaunchPreparation preparation)=>item.Installation is null?Task.FromResult(new OperationResult(false,FeatureState.Real,"No existe una instalación local.")):antiUac.ConfigureAsync(item.Installation,preparation);
    public void BypassAntiUacOnce(Guid gameId)=>antiUac.BypassOnce(gameId);
    private static bool LaunchConfigurationChanged(GameInstallation one,GameInstallation two)=>!string.Equals(one.LaunchPath,two.LaunchPath,StringComparison.OrdinalIgnoreCase)||!string.Equals(one.ResolvedExecutablePath,two.ResolvedExecutablePath,StringComparison.OrdinalIgnoreCase)||!string.Equals(one.Arguments,two.Arguments,StringComparison.Ordinal)||!string.Equals(one.WorkingDirectory,two.WorkingDirectory,StringComparison.OrdinalIgnoreCase)||!string.Equals(one.MainProcessName,two.MainProcessName,StringComparison.OrdinalIgnoreCase);
    private async Task LoadBackgroundPreferencesAsync(){var value=background.Current;startWithWindows=value.StartWithWindows;startMinimized=value.StartMinimized;minimizeToTray=value.MinimizeToTray;showTrayNotice=value.ShowTrayNotice;AutoStartStatusText=background.AutoStartStatus.Message;AutoStartNeedsRepair=background.AutoStartStatus.NeedsRepair;backgroundLoaded=true;foreach(var name in new[]{nameof(StartWithWindows),nameof(StartMinimized),nameof(MinimizeToTray),nameof(ShowTrayNotice),nameof(CanConfigureStartMinimized)})OnChanged(name);await Task.CompletedTask;}
    private async Task SaveBackgroundPreferencesAsync(){try{var value=await background.SaveAsync(new(StartWithWindows,StartMinimized,MinimizeToTray,ShowTrayNotice));AutoStartStatusText=background.AutoStartStatus.Message;AutoStartNeedsRepair=background.AutoStartStatus.NeedsRepair;Status="Preferencias de segundo plano guardadas.";}catch(Exception ex){AutoStartStatusText="No se pudo actualizar el inicio: "+ex.Message;AutoStartNeedsRepair=StartWithWindows;}}
    private async Task RepairAutoStartAsync(){try{var result=await background.RepairAsync();AutoStartStatusText=result.Message;AutoStartNeedsRepair=result.NeedsRepair;}catch(Exception ex){AutoStartStatusText="No se pudo reparar el inicio: "+ex.Message;AutoStartNeedsRepair=true;}}
    private (Guid Id,int? Pid,DateTimeOffset? Started)? presentedSession;
    internal bool ShouldRefreshSession(GameSession session){var identity=(session.Id,session.TrackedProcessId,session.TrackedProcessStartUtc);var refresh=session.EndUtc.HasValue||presentedSession!=identity;presentedSession=session.EndUtc.HasValue?null:identity;return refresh;}
    private void Launcher_SessionChanged(object? sender,GameSession session)
    {
        Dlss5Service.Shared.Observe(session.EndUtc is null?session.TrackedProcessId:null,session.EndUtc is null?session.TrackedProcessStartUtc:null);
        void Apply(){var refresh=ShouldRefreshSession(session);ActiveSession=session.EndUtc is null?session:null;if(session.EndUtc.HasValue)SessionCompleted?.Invoke(this,session);if(refresh)_=RefreshAfterSessionAsync(session);}
        var dispatcher=System.Windows.Application.Current?.Dispatcher;if(dispatcher is null||dispatcher.CheckAccess())Apply();else dispatcher.Invoke(Apply);
    }
    private async Task RefreshAfterSessionAsync(GameSession session){await RefreshAsync();if(session.EndUtc.HasValue&&IsGoogleDriveConnected){try{await remoteLibrary.SynchronizeAsync();}catch(Exception ex){Status="El tiempo jugado se guardó en este equipo; se publicará cuando Drive vuelva a estar disponible: "+ex.Message;}}}
    public Task<bool> WaitForLocalProtectionAsync(Guid gameId)=>protectedLauncher.WaitForLocalProtectionAsync(gameId);
    public event EventHandler<GameSession>? SessionCompleted;
    public static string FormatDuration(TimeSpan value){if(value<TimeSpan.Zero)value=TimeSpan.Zero;return value.TotalHours>=1?$"{(int)value.TotalHours} h {value.Minutes} min":$"{Math.Max(0,(int)value.TotalMinutes)} min";}
    private Task CheckSaveHealthAsync()=>PerformSaveHealthCheckAsync(true);
    private async Task PerformSaveHealthCheckAsync(bool showFeedback)
    {
        var generation=BeginLibraryRefresh();Status="Comprobando salud de las partidas…";
        var activeGames=(await games.GetAllAsync()).Where(value=>!value.IsRemovedFromLibrary).ToArray();
        var localProfiles=(await profiles.GetAllAsync()).Where(value=>value.DeviceId==library.CurrentDeviceId&&value.GameId.HasValue).GroupBy(value=>value.GameId!.Value).ToDictionary(value=>value.Key,value=>value.OrderByDescending(profile=>profile.ModifiedUtc).First());
        var saveSets=(await cloudState.GetSaveSetsAsync()).Where(value=>value.DeviceId==library.CurrentDeviceId).GroupBy(value=>value.GameId).ToDictionary(value=>value.Key,value=>value.OrderByDescending(set=>set.UpdatedUtc).First());
        if(!IsCurrentLibraryRefresh(generation))return;
        saveHealthResults.Clear();
        foreach(var game in activeGames)
        {
            var profile=localProfiles.GetValueOrDefault(game.Id);RemoteSaveRecoveryInfo? remoteInfo=null;
            if(IsGoogleDriveConnected&&profile is not null&&!string.IsNullOrWhiteSpace(profile.LocalCachePath)&&!Directory.Exists(profile.LocalCachePath))remoteInfo=await remoteSaveRecovery.ProbeAsync(game.Id);
            var health=await saveHealth.CheckAsync(new(game.Id,library.CurrentDeviceId,profile,saveSets.GetValueOrDefault(game.Id),IsGoogleDriveConnected,remoteInfo));
            if(health.RepairKind==SaveHealthRepairKind.UnknownLocalConflict)await remoteSaveRecovery.PreserveUnknownLocalAsync(health);
            if(!IsCurrentLibraryRefresh(generation))return;
            saveHealthResults[game.Id]=health;
        }
        UpdateSaveHealthSummary();
        await RefreshLibraryAsync(activeGames,refreshGeneration:generation);if(IsCurrentLibraryRefresh(generation)){Status="Comprobación de salud finalizada sin modificar partidas.";ShowSaveHealthNotification(showFeedback);}
    }

    private void CloudEngine_RecoveryStateChanged(IReadOnlyList<Guid> gameIds)
    {
        var dispatcher=System.Windows.Application.Current?.Dispatcher;if(dispatcher is null)return;
        _=dispatcher.InvokeAsync(async()=>
        {
            try
            {
                var refreshLibrary=false;
                foreach(var gameId in gameIds.Distinct())
                {
                    if((await games.GetAsync(gameId))?.RemoteContentDeletedUtc is not null){saveHealthResults.Remove(gameId);refreshLibrary=true;continue;}
                    await RefreshGameHealthAsync(gameId);
                }
                if(refreshLibrary)await RefreshLocalLibraryStateAsync();
                Replace(CloudGames,await cloudStatus.GetAllAsync());UpdateSaveHealthSummary();Status=refreshLibrary?"Biblioteca de Google Drive actualizada.":"Protección de partidas actualizada.";
            }
            catch(Exception ex){Status="La recuperación terminó; el refresco visual queda disponible al actualizar: "+ex.Message;}
        }).Task.Unwrap();
    }

    private void Transfers_Changed(object? sender,TransferCenterSnapshot snapshot)
    {
        var dispatcher=System.Windows.Application.Current?.Dispatcher;if(dispatcher is null)return;
        _=dispatcher.InvokeAsync(async()=>
        {
            OnChanged(nameof(IsSyncBusy));OnChanged(nameof(IsSyncIdle));OnChanged(nameof(GlobalSyncStatus));OnChanged(nameof(HasPendingTransfers));
            var gameIds=cloudHealthRefreshTracker.Observe(snapshot);if(gameIds.Count==0)return;
            try{foreach(var gameId in gameIds)await RefreshGameHealthAsync(gameId);Replace(CloudGames,await cloudStatus.GetAllAsync());UpdateSaveHealthSummary();}
            catch(Exception ex){Status="La sincronización terminó; el refresco visual queda disponible al actualizar: "+ex.Message;}
        }).Task.Unwrap();
    }

    private void UpdateSaveHealthSummary()
    {
        var green=saveHealthResults.Values.Count(value=>value.State==SaveHealthState.ProtectionCorrect);var yellow=saveHealthResults.Values.Count(value=>value.State==SaveHealthState.Repairable);var red=saveHealthResults.Values.Count(value=>value.State==SaveHealthState.RequiresAttention);var white=saveHealthResults.Values.Count(value=>value.State==SaveHealthState.Unprotected);
        SaveHealthSummary=$"Resultado: {green} correctas · {yellow} reparables · {red} requieren atención · {white} sin proteger";OnChanged(nameof(SaveHealthSummary));OnChanged(nameof(HasSaveHealthSummary));OnChanged(nameof(HasRepairableSaveHealth));
    }

    private void ShowSaveHealthNotification(bool requested)
    {
        saveHealthNotificationCancellation?.Cancel();saveHealthNotificationCancellation?.Dispose();saveHealthNotificationCancellation=null;var hasProblem=saveHealthResults.Values.Any(value=>value.State!=SaveHealthState.ProtectionCorrect);IsSaveHealthNotificationVisible=hasProblem||requested;OnChanged(nameof(IsSaveHealthNotificationVisible));if(!IsSaveHealthNotificationVisible)return;saveHealthNotificationCancellation=new();_=HideSaveHealthNotificationAsync(saveHealthNotificationCancellation.Token);
    }
    private async Task HideSaveHealthNotificationAsync(CancellationToken token){try{await Task.Delay(TimeSpan.FromSeconds(5),token);IsSaveHealthNotificationVisible=false;OnChanged(nameof(IsSaveHealthNotificationVisible));}catch(OperationCanceledException)when(token.IsCancellationRequested){}}

    private async Task RepairSaveHealthAsync(object? value)
    {
        if(value is not LibraryGameItem item||!saveHealthResults.TryGetValue(item.Game.Id,out var health)||!health.CanRepairSafely)return;
        if(health.RepairKind==SaveHealthRepairKind.RemoteCurrentRecovery)
        {
            var installation=await installations.GetAsync(item.Game.Id,library.CurrentDeviceId);var executable=installation?.ResolvedExecutablePath??installation?.ExecutablePath??installation?.LaunchPath??installation?.ShortcutPath;
            if(string.IsNullOrWhiteSpace(executable)||string.IsNullOrWhiteSpace(health.SavePath)){Status="No se puede recuperar hasta localizar una instalación válida.";return;}
            var recovered=await configureDevice.ConfigureAsync(new(Guid.NewGuid(),item.Game.Id,executable,health.SavePath,RemoteSaveChoice.Cloud,true));Status=recovered.Message;await RefreshGameHealthAsync(item.Game.Id);UpdateSaveHealthSummary();ShowSaveHealthNotification(false);return;
        }
        var result=await saveRepair.RepairAsync(health);Status=result.Message;await RefreshGameHealthAsync(item.Game.Id);UpdateSaveHealthSummary();ShowSaveHealthNotification(false);
    }

    private async Task RepairAllSafeSaveHealthAsync()
    {
        var repairable=saveHealthResults.Values.Where(value=>value.CanRepairSafely&&value.RepairKind is SaveHealthRepairKind.MissingJunction or SaveHealthRepairKind.BrokenJunction).ToArray();var results=await saveRepair.RepairAllAsync(repairable);
        foreach(var result in results.Where(value=>value.Value.Success))await RefreshGameHealthAsync(result.Key);
        UpdateSaveHealthSummary();ShowSaveHealthNotification(false);Status=$"Reparaciones seguras completadas: {results.Count(value=>value.Value.Success)} de {repairable.Length}.";
    }

    public async Task RefreshGameHealthAsync(Guid gameId)
    {
        var generation=BeginLibraryRefresh();
        var game=await games.GetAsync(gameId);if(game is null||game.IsRemovedFromLibrary)return;
        var gameProfiles=await profiles.GetByGameAsync(gameId);var profile=gameProfiles.Where(value=>value.DeviceId==library.CurrentDeviceId).OrderByDescending(value=>value.ModifiedUtc).FirstOrDefault();var saveSet=await cloudState.GetSaveSetAsync(gameId,library.CurrentDeviceId);
        var health=await saveHealth.CheckAsync(new(gameId,library.CurrentDeviceId,profile,saveSet,false));
        if(!IsCurrentLibraryRefresh(generation))return;
        saveHealthResults[gameId]=health;
        // A health response must use the current query, never insert a stale game outside its filter.
        await RefreshLibraryAsync(refreshGeneration:generation,healthGameId:gameId);
        if(!IsCurrentLibraryRefresh(generation))return;
        OnChanged(nameof(HasRepairableSaveHealth));
    }

    private static string FindLegacyFolder(){var current=new DirectoryInfo(AppContext.BaseDirectory);while(current is not null){foreach(var candidate in new[]{Path.Combine(current.FullName,"Legacy","SaveSyncGUI_v2.6.52"),Path.Combine(current.FullName,"Codigo","Legacy","SaveSyncGUI_v2.6.52")})if(Directory.Exists(candidate))return candidate;current=current.Parent;}return Path.Combine(AppContext.BaseDirectory,"Legacy","SaveSyncGUI_v2.6.52");}
    private void OnChanged([CallerMemberName]string? name=null)=>PropertyChanged?.Invoke(this,new(name));
}

public sealed class LibraryGameItem(Game game,GameInstallation? installation,GameSession? activeSession=null,GameSession? lastSession=null,RemoteGameCatalogEntry? remoteGame=null,GameSaveSet? saveSet=null,bool hasSavePath=false,bool isDriveConnected=false,SaveHealthResult? saveHealthResult=null,bool hasOpenConflict=false,string? oldSaveImportStatus=null,bool requiresImportedCorrection=false,bool recoveryInProgress=false) : INotifyPropertyChanged
{
    private bool recovering=recoveryInProgress;
    public event PropertyChangedEventHandler? PropertyChanged;
    internal void NotifyFavoriteChanged(){PropertyChanged?.Invoke(this,new(nameof(FavoriteMark)));PropertyChanged?.Invoke(this,new(nameof(FavoriteIcon)));}
    public void SetRecoveryInProgress(bool value){if(recovering==value)return;recovering=value;PropertyChanged?.Invoke(this,new(nameof(CanPlay)));PropertyChanged?.Invoke(this,new(nameof(PrimaryActionText)));PropertyChanged?.Invoke(this,new(nameof(GridPrimaryActionText)));PropertyChanged?.Invoke(this,new(nameof(HumanStatus)));}
    public bool CanRetryOldSaveImport=>oldSaveImportStatus is OldSaveImportService.LocalPending or OldSaveImportService.PreparingCopy or OldSaveImportService.RemoteConflict;
    public bool IsDivergenceConflict=>saveSet?.State==CloudEngineState.Conflict;private bool IsImportedRouteOnlyHealth=>saveSet?.LocalRoutePending==true&&!string.IsNullOrWhiteSpace(saveSet.CurrentCommitId)&&!string.IsNullOrWhiteSpace(saveSet.CurrentPackageId)&&!RequiresReview&&saveHealthResult?.State==SynCore.Core.SaveHealthState.Unprotected;public bool HasSaveHealthResult=>(saveHealthResult is not null&&!IsImportedRouteOnlyHealth)||IsDivergenceConflict;public bool CanRepairSaveHealth=>saveHealthResult?.CanRepairSafely==true;public bool HasRemoteRepairPending=>saveSet?.RemoteRepairPending==true;public string SaveHealthRepairText=>saveHealthResult?.RepairKind==SaveHealthRepairKind.RemoteCurrentRecovery?"Recuperar partida protegida":"Reparar";public string SaveHealthText=>IsDivergenceConflict?"🔴 Conflicto de partidas":IsImportedRouteOnlyHealth?"":saveHealthResult?.DisplayText??"";public string SaveHealthDetails=>IsDivergenceConflict?$"Ramas preservadas por relación de commits. Base: {saveSet?.BaseCommitId??"inicial"} · Local: {saveSet?.CurrentCommitId??"pendiente"}.":saveHealthResult?.Message??"";public SaveHealthState? SaveHealthState=>saveHealthResult?.State;
    public Game Game=>game;public GameInstallation? Installation=>installation;public GameSession? ActiveSession=>activeSession;public GameSession? LastSession=>lastSession;public RemoteGameCatalogEntry? RemoteGame=>remoteGame;public bool HasSavePath=>hasSavePath;public bool IsDriveConnected=>isDriveConnected;public ImageSource ImagePath=>Services.GameArtworkResolver.Resolve(game.CoverPath,game.IconPath);public string InstallationState=>activeSession is not null?"EJECUTÁNDOSE":installation?.IsInstalled==true?"INSTALADO EN ESTE EQUIPO":"NO INSTALADO EN ESTE EQUIPO";public string LaunchType=>!string.IsNullOrWhiteSpace(installation?.LaunchUri)?"URI":!string.IsNullOrWhiteSpace(installation?.LaunchPath)?Path.GetExtension(installation.LaunchPath).TrimStart('.').ToUpperInvariant():!string.IsNullOrWhiteSpace(installation?.ShortcutPath)?"LNK":!string.IsNullOrWhiteSpace(installation?.ExecutablePath)?"EXE":"MANUAL";public bool IsRunning=>activeSession is not null;public bool CanPlay=>!IsRunning&&!recovering;public bool HasPlayableInstallation=>installation?.IsInstalled==true&&(!string.IsNullOrWhiteSpace(installation.LaunchPath)||!string.IsNullOrWhiteSpace(installation.ExecutablePath)||!string.IsNullOrWhiteSpace(installation.ShortcutPath)||App.IsDemo&&!string.IsNullOrWhiteSpace(installation.LaunchUri));public bool RequiresReview=>hasOpenConflict||saveSet?.State is CloudEngineState.Conflict or CloudEngineState.NeedsAttention or CloudEngineState.RecoveryRequired;public bool IsProtectionWarning=>HasPlayableInstallation&&(!HasSavePath||!IsDriveConnected);public bool HasVerifiedHint=>remoteGame is not null&&!string.IsNullOrWhiteSpace(remoteGame.LastKnownExecutablePathHint)&&File.Exists(remoteGame.LastKnownExecutablePathHint);public string PlayButtonText=>IsRunning?"Ejecutándose":HasPlayableInstallation?"Jugar":"Localizar instalación";public string PlayTimeText=>$"Rastreado: {MainViewModel.FormatDuration(game.TrackedPlayTime)} · Importado: {MainViewModel.FormatDuration(game.TrackedPlayTime+game.ImportedPlayTime)} · {game.TotalSessionCount} sesiones";public string LastPlayedText=>game.LastPlayedUtc.HasValue?$"Última vez: {game.LastPlayedUtc.Value.ToLocalTime():g}":"Todavía no jugado desde SYNCORE";public bool IsInstalled=>installation?.IsInstalled==true;public string PcLastPlayedText=>game.LastPlayedUtc.HasValue?$"Última vez: {game.LastPlayedUtc.Value.ToLocalTime():dd/MM/yy}":"Última vez: —";public string PcPlayTimeText{get{var total=game.TrackedPlayTime+game.ImportedPlayTime;return $"{(long)total.TotalHours}h:{total.Minutes:00} min";}}public string TotalPlayTimeText=>$"Tiempo jugado: {MainViewModel.FormatDuration(game.TrackedPlayTime+game.ImportedPlayTime)}";public string FavoriteIcon=>game.IsFavorite?"\uE735":"\uE734";public string CategoriesText=>game.Categories.Count==0?"Sin categorías":string.Join(" · ",game.Categories);public string FavoriteMark=>game.IsFavorite?"★ Favorito":"☆ Favorito";
    public bool RequiresImportedConfiguration=>requiresImportedCorrection||saveSet?.LocalRoutePending==true||game.IsStorageOnly&&!HasSavePath;
    public bool NeedsProtectionRecovery=>RemoteGame is not null&&HasPlayableInstallation&&HasSavePath&&!RequiresReview&&saveHealthResult?.State is SynCore.Core.SaveHealthState.RequiresAttention or SynCore.Core.SaveHealthState.Repairable;
    public string PrimaryActionText=>recovering?"Restaurando…":RequiresImportedConfiguration?"Configurar en este equipo":IsRunning?"Ejecutándose":HasPlayableInstallation&&!HasSavePath?"Jugar":RequiresReview?"Revisar y corregir partidas":NeedsProtectionRecovery?"Reparar protección":HasPlayableInstallation?"Jugar":RemoteGame is not null?"Configurar en este equipo":"Localizar juego";
    public string GridPrimaryActionText=>PrimaryActionText switch{"Configurar en este equipo"=>"Config.","Revisar y corregir partidas"=>"Revisar","Reparar protección"=>"Reparar","Localizar juego"=>"Buscar","Restaurando…"=>"Restaurar","Ejecutándose"=>"En curso",var value=>value};
    public string HumanStatus{get{var imported=saveSet?.LocalRoutePending==true&&!string.IsNullOrWhiteSpace(saveSet.CurrentCommitId)&&!string.IsNullOrWhiteSpace(saveSet.CurrentPackageId);var state=saveSet?.PathMigrationOperationId.HasValue==true?"Migración de partidas pendiente · Juego bloqueado":IsRunning?"Juego en ejecución":CanRetryOldSaveImport?oldSaveImportStatus!:imported?OldSaveImportService.ProtectedRoutePending:HasPlayableInstallation&&!HasSavePath?"Instalado en este equipo · ⚠ Partidas sin proteger":hasOpenConflict?"Conflicto de partidas pendiente":RequiresReview||NeedsProtectionRecovery?"Necesita revisión":HasPlayableInstallation&&HasRemoteRepairPending?"Instalado en este equipo · Partida local protegida · Sincronización pendiente":HasPlayableInstallation&&!IsDriveConnected?"Instalado en este equipo · ⚠ Guardada solo en este equipo":HasPlayableInstallation?"Instalado en este equipo":HasVerifiedHint?"Pendiente de configurar":"No instalado en este equipo";return game.LibraryStateSyncPending?state+" · Sincronización pendiente":state;}}
    public string HumanSummary=>$"{LastPlayedText} · {MainViewModel.FormatDuration(game.TrackedPlayTime+game.ImportedPlayTime)} jugadas";
    public double VisualOpacity=>HasPlayableInstallation?1d:.48d;
}
internal sealed class CloudHealthRefreshTracker
{
    private readonly HashSet<Guid> gameIds=[];
    internal IReadOnlyList<Guid> Observe(TransferCenterSnapshot snapshot)
    {
        foreach(var operation in snapshot.Operations)if(operation.GameId is Guid gameId)gameIds.Add(gameId);
        if(snapshot.HasBlockingWork||gameIds.Count==0)return [];
        var completed=gameIds.ToArray();gameIds.Clear();return completed;
    }
}
public sealed class GameSessionItem(GameSession session,string gameName){public GameSession Session=>session;public string GameName=>gameName;public string Summary=>$"{session.Status} · {MainViewModel.FormatDuration(session.Duration)} · {session.StartUtc.ToLocalTime():g}";}
public sealed record SaveProtectionConfigurationResult(bool Success,bool IsMigration,string Message,SaveProfile? Profile);
internal sealed record PreviousLocationRestoreResult(bool Restored,string Message);
public sealed record KnownSavePathKnowledgeItem(Guid GameId,string GameName,string? IconPath,string Aliases,string PortablePath,string ResolvedPath,string HistorySummary,bool IsActive=false,DateTimeOffset ModifiedUtc=default);
public sealed class RelayCommand(Action<object?> execute,Predicate<object?>? canExecute=null):ICommand{public event EventHandler? CanExecuteChanged;public bool CanExecute(object? p)=>canExecute?.Invoke(p)??true;public void Execute(object? p)=>execute(p);public void RaiseCanExecuteChanged()=>CanExecuteChanged?.Invoke(this,EventArgs.Empty);}
public sealed class AsyncRelayCommand:ICommand{private readonly Func<object?,Task> execute;private readonly Predicate<object?>? canExecute;private bool running;public AsyncRelayCommand(Func<Task> execute):this(_=>execute()){}public AsyncRelayCommand(Func<object?,Task> execute,Predicate<object?>? canExecute=null){this.execute=execute;this.canExecute=canExecute;}public event EventHandler? CanExecuteChanged;public bool CanExecute(object? p)=>!running&&(canExecute?.Invoke(p)??true);public async void Execute(object? p){if(!CanExecute(p))return;try{running=true;CanExecuteChanged?.Invoke(this,EventArgs.Empty);await execute(p);}catch(Exception ex){ThemedDialogWindow.Show("Error",ex.Message);}finally{running=false;CanExecuteChanged?.Invoke(this,EventArgs.Empty);}}}
public sealed class LegacyImportChoice(LegacyImportItem item):INotifyPropertyChanged{private bool selected;public LegacyImportItem Item{get;}=item;public string Display=>$"[{Item.Safety.Level}] {Item.Name} — {Item.PortablePath}"+(Item.DuplicateGameId.HasValue?" · posible duplicado":"");public bool IsSelectable=>Item.Safety.Level!=PathSafetyLevel.Blocked;public bool IsSelected{get=>selected;set{if(!IsSelectable)return;selected=value;PropertyChanged?.Invoke(this,new(nameof(IsSelected)));}}public event PropertyChangedEventHandler? PropertyChanged;}
