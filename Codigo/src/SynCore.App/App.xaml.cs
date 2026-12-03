using SynCore.Core;
using SynCore.Infrastructure;
using SynCore.LegacyImport;
using SynCore.App.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;

namespace SynCore.App;

public partial class App : System.Windows.Application
{
    private ServiceProvider? provider;
    internal OsdTelemetrySnapshot? CurrentOsdTelemetry=>provider?.GetService<IOsdTelemetryProvider>()?.CurrentSnapshot;
    internal GameSession? CurrentGameSession=>provider?.GetService<IGameLauncherService>()?.ActiveSession;
    private ApplicationInstanceCoordinator? instances;
    private ApplicationInstanceCoordinator? legacyInstances;
    private AgentUiHost? agentUi;
    internal bool CanNotifyUpdates=>agentUi is not null;
    private async Task NotifyResidentUpdateAsync()
    {
        try
        {
            if(provider is null)return;
            var result=await provider.GetRequiredService<StartupUpdateCheckCoordinator>().CheckOnceAsync();
            if(result?.IsAvailable!=true||result.Manifest is not {} manifest)return;
            if(provider.GetRequiredService<IMainWindowCoordinator>().Current is {} window){window.DeliverPendingUpdateNotice();return;}
            var preferences=new UpdateNoticePreferences(provider.GetRequiredService<ISettingsRepository>());
            if(!await preferences.ShouldNotifyAsync(manifest.Version))return;
            if(agentUi is null)return;agentUi.NotifyUpdate(manifest.Version,later=>preferences.RecordAsync(manifest.Version,later));
        }
        catch(Exception ex){System.Diagnostics.Debug.WriteLine(ex);}
    }
    internal void NotifyUpdate(string version)=>agentUi?.NotifyUpdate(version,later=>new UpdateNoticePreferences(provider!.GetRequiredService<ISettingsRepository>()).RecordAsync(version,later));
    private ResidentControllerAutoEntry? residentControllerAutoEntry;
    internal void SetControllerPairingActive(bool active)=>residentControllerAutoEntry?.SetPairingActive(active);
    private GameControllerNoticeWindow? controllerNotice;
    internal ControllerBatteryTelemetry? ControllerBatteries=>provider?.GetService<ControllerBatteryTelemetry>();
    private SystemPowerLifecycleHost? powerLifecycleHost;
    private OsdLifecycleHost? osdLifecycleHost;
    private RgbLightingHost? rgbLightingHost;
    internal RgbLightingService? RgbLighting { get; private set; }
    private Task<int>? agentTask;
    public static bool IsDemo { get; private set; }
    // Local-only visual validation mode: production UI and workflow, with an
    // explicit isolated root and the file-backed cloud store.
    public static bool IsRepairSimulation { get; private set; }
    private static bool UsesSimulatedCloud => IsDemo || IsRepairSimulation;
    internal static bool IsStartupValidation { get; private set; }
    internal static bool IsConsoleVisualValidation { get; private set; }
    internal static bool IsV043VisualValidation { get; private set; }
    internal static bool IsControllerVirtualizationEnabled { get; private set; }
    internal static IWindowThemeService? WindowTheme { get; private set; }
    private static string? activeExplicitDataRoot;
    private static Uri? localUpdaterE2EFeed;

    protected override async void OnStartup(StartupEventArgs e)
    {
        if(LegacyRuntimeBinaryMigration.TryRelay(e.Args)){base.OnStartup(e);Shutdown(0);return;}
        LegacyRuntimeBinaryMigration.Cleanup(e.Args);
        if(WinMmCapabilityProbe.IsHelper(e.Args)){base.OnStartup(e);Shutdown(WinMmCapabilityProbe.RunHelper(e.Args));return;}
        RuntimeLifecycleDiagnostics.CandidateDiagnosticsEnabled=e.Args.Any(value=>value.Equals("--candidate-diagnostics",StringComparison.OrdinalIgnoreCase));
        RuntimeLifecycleDiagnostics.Write("Startup",$"version={AppVersionInfo.Version}; startedUtc={DateTimeOffset.UtcNow:O}");
        RuntimeLifecycleDiagnostics.Candidate("Startup");
        DispatcherUnhandledException+=(_,args)=>RuntimeLifecycleDiagnostics.Fatal("DispatcherUnhandledException",args.Exception);
        AppDomain.CurrentDomain.UnhandledException+=(_,args)=>RuntimeLifecycleDiagnostics.Fatal("AppDomainUnhandledException",args.ExceptionObject);
        AppDomain.CurrentDomain.ProcessExit+=(_,_)=>{RuntimeLifecycleDiagnostics.Write("ProcessExit","observed");RuntimeLifecycleDiagnostics.Candidate("ProcessExit");};
        TaskScheduler.UnobservedTaskException+=(_,args)=>RuntimeLifecycleDiagnostics.Fatal("UnobservedTaskException",args.Exception);
        StartupTiming.Mark("AppStartup");base.OnStartup(e);
        try
        {
            if(SetupUpdateHelper.IsHelper(e.Args)){Shutdown(await SetupUpdateHelper.RunAsync(e.Args));return;}
            localUpdaterE2EFeed=ResolveLocalUpdaterE2EFeed(e.Args);IsStartupValidation=e.Args.Any(value=>value.Equals("--startup-validation",StringComparison.OrdinalIgnoreCase));IsConsoleVisualValidation=e.Args.Any(value=>value.Equals("--console-visual-validation",StringComparison.OrdinalIgnoreCase));IsV043VisualValidation=e.Args.Any(value=>value.Equals("--v043-visual-validation",StringComparison.OrdinalIgnoreCase));IsControllerVirtualizationEnabled=ControllerVirtualizationFeature.IsEnabled(e.Args);RuntimeLifecycleDiagnostics.Write("FeatureFlag",$"ControllerVirtualizationEnabled = {IsControllerVirtualizationEnabled.ToString().ToLowerInvariant()}");IsDemo=AppPaths.IsDemoLaunch(e.Args);var simulationRoot=GetRepairSimulationRoot(e.Args);IsRepairSimulation=simulationRoot is not null;var effectiveArguments=simulationRoot is null?e.Args:e.Args.Concat(["--data-root",simulationRoot]).ToArray();var resetDemo=AppPaths.IsDemoResetRequested(e.Args);if(resetDemo&&!IsDemo)throw new InvalidOperationException("El restablecimiento solo está permitido en modo Demo.");var parentProcessId=AppPaths.GetParentProcessToWaitFor(e.Args);if(parentProcessId.HasValue){try{using var parent=Process.GetProcessById(parentProcessId.Value);parent.WaitForExit(15000);}catch(ArgumentException){}}
            var paths=AppPaths.FromArguments(IsDemo,effectiveArguments);activeExplicitDataRoot=paths.IsExplicitDataRoot?paths.Root:null;GameArtworkResolver.Configure(paths);if(resetDemo)paths.ResetDemoData();instances=new ApplicationInstanceCoordinator(paths);var agentOnly=e.Args.Any(value=>value.Equals("--agent",StringComparison.OrdinalIgnoreCase));var startVisible=e.Args.Any(value=>value.Equals("--start-visible",StringComparison.OrdinalIgnoreCase));var launchIndex=Array.FindIndex(e.Args,value=>value.Equals("--launch-game",StringComparison.OrdinalIgnoreCase));Guid? requestedGame=null;if(launchIndex>=0){if(launchIndex+1>=e.Args.Length||!Guid.TryParse(e.Args[launchIndex+1],out var parsedGame))throw new InvalidDataException("--launch-game requiere un GameId válido.");requestedGame=parsedGame;}
            if(!instances.TryAcquireAgent())
            {
                var ipcCommand=e.Args.Any(value=>value.Equals("--toggle-main-window",StringComparison.OrdinalIgnoreCase))?"ToggleMainWindowVisibility":e.Args.Any(value=>value.Equals("--close-to-tray",StringComparison.OrdinalIgnoreCase))?"RequestCloseToTray":e.Args.Any(value=>value.Equals("--hide-main-window",StringComparison.OrdinalIgnoreCase))?"HideMainWindow":e.Args.Any(value=>value.Equals("--minimize-main-window",StringComparison.OrdinalIgnoreCase))?"MinimizeMainWindow":e.Args.Any(value=>value.Equals("--close-main-window",StringComparison.OrdinalIgnoreCase))?"CloseMainWindow":e.Args.Any(value=>value.Equals("--shutdown-application",StringComparison.OrdinalIgnoreCase))?"ShutdownApplication":"ShowMainWindow";var message=requestedGame.HasValue?new AgentMessage("Launch",requestedGame):agentOnly&&!startVisible&&ipcCommand=="ShowMainWindow"?new AgentMessage("Ping"):new AgentMessage(ipcCommand);var delivered=false;for(var attempt=0;attempt<40&&!delivered;attempt++){delivered=await instances.SendAsync(message,TimeSpan.FromMilliseconds(300));if(!delivered)await Task.Delay(100);}Shutdown(delivered?0:2);return;
            }
            if(!resetDemo&&paths.LegacyDataRoot is { } legacyRoot&&Directory.Exists(legacyRoot)){legacyInstances=new ApplicationInstanceCoordinator(paths,identityRootOverride:OperatingSystem.IsWindows()?legacyRoot.ToUpperInvariant():legacyRoot);if(!legacyInstances.TryAcquireAgent())throw new IOException("La instalación anterior sigue activa; cierra SYNCORE antes de migrar sus datos.");paths.MigrateLegacyDataRoot();}
            GameRateService.Configure(paths.Root);try{await GameRateService.Shared.RefreshAsync(null,true);}catch(Exception ex){RuntimeLifecycleDiagnostics.Write("GameRatesStartupRecoveryError",ex.Message);}
            ControlCenterPerformance.ConfigureJournal(Path.Combine(paths.Root,"Recovery","control-center-performance.json"));try{await ControlCenterPerformance.Shared.RefreshAsync(null,null,true);}catch(Exception ex){RuntimeLifecycleDiagnostics.Write("PerformanceStartupRecoveryError",ex.Message);}
            try{await Task.Run(()=>LegacyDlss5Recovery.RestorePendingAsync());}catch(Exception ex){RuntimeLifecycleDiagnostics.Write("ExperimentalDlss5RecoveryError",ex.Message);}
            Dlss5Service.Shared.Observe(null,null);
            if(!IsDemo&&!IsRepairSimulation&&!IsStartupValidation)
                try{await Dlss5Orchestration.Shared.RecoverAsync();}catch(Exception ex){RuntimeLifecycleDiagnostics.Write("Dlss5OrchestrationRecoveryError",ex.Message);}
            _ = ConsoleStartupMediaEngine.WarmAsync(paths);var services=new ServiceCollection();services.AddSingleton(paths);services.AddSingleton(instances);services.AddSingleton<ShellSessionStateCoordinator>();services.AddSingleton<ConsoleOverlayOwnershipCoordinator>();AddProductionOsdTelemetry(services);services.AddSingleton<IOsdOverlay,OsdOverlayWindowHost>();services.AddSingleton<IPerformanceOverlayService>(_=>new PerformanceOverlayService(new WindowsPerformanceHotkeySender()));services.AddSingleton(sp=>new OsdLifecycleHost(sp.GetRequiredService<IGameLauncherService>(),sp.GetRequiredService<IOsdTelemetryProvider>(),sp.GetRequiredService<IOsdOverlay>(),sp.GetRequiredService<ConsoleOverlayOwnershipCoordinator>(),sp.GetRequiredService<IConsoleShellService>(),sp.GetRequiredService<IPerformanceOverlayService>(),OsdLifecycleHost.HasRendererWindow));services.AddSingleton<ISystemPowerLifecycleParticipant,OsdPowerLifecycleParticipant>();services.AddSingleton<ISystemPowerLifecycleParticipant,ControllerPowerLifecycleParticipant>();services.AddSingleton<ISystemPowerLifecycleParticipant,CloudPowerLifecycleParticipant>();services.AddSingleton<SystemPowerLifecycleCoordinator>();services.AddSingleton<ISystemPowerEventSource,WindowsSystemPowerEventSource>();services.AddSingleton<SystemPowerLifecycleHost>();services.AddSingleton<TransferCenterService>();
            services.AddSingleton<IDatabaseBackupService,DatabaseBackupService>();services.AddSingleton<SqliteDatabase>(); services.AddSingleton<IGameRepository, GameRepository>(); services.AddSingleton<IGameInstallationRepository, GameInstallationRepository>(); services.AddSingleton<ICategoryRepository, CategoryRepository>(); services.AddSingleton<ISaveProfileRepository, SaveProfileRepository>();services.AddSingleton<IGameSessionRepository,GameSessionRepository>();services.AddSingleton<IJunctionOperationRepository,JunctionOperationRepository>();services.AddSingleton<ISaveSyncRepository,SaveSyncRepository>();
            services.AddSingleton<ISettingsRepository, SettingsRepository>(); services.AddSingleton<IFirstRunService, FirstRunService>(); services.AddSingleton<IPathSafetyService, PathSafetyService>();
            services.AddSingleton<IAuditTrailService, AuditTrailService>(); services.AddSingleton<ILegacyImportService, LegacyImportService>();
            services.AddSingleton<ISaveSyncProvider,LocalFolderSyncProvider>();services.AddSingleton(new HttpClient{Timeout=TimeSpan.FromSeconds(100)});
            if(IsDemo){services.AddSingleton<IGoogleDriveAccountService,DemoGoogleDriveAccountService>();services.AddSingleton<ISaveSyncService,DemoSaveSyncService>();}
            else if(IsRepairSimulation)
            {
                services.AddSingleton<IGoogleDriveAccountService>(_=>new FileBackedGoogleDriveAccountService(Path.Combine(paths.Root,"FakeDrive-v0312")));
                services.AddSingleton<ISaveSyncService>(sp=>new LocalFirstSaveSyncService(sp.GetRequiredService<AppPaths>(),sp.GetRequiredService<ISaveSyncRepository>(),sp.GetRequiredService<ISaveProfileRepository>(),sp.GetServices<ISaveSyncProvider>(),sp.GetRequiredService<IAuditTrailService>(),cloudState:sp.GetRequiredService<ICloudStateRepository>()));
            }
            else
            {
                services.AddSingleton(GoogleApiEndpoints.Official);services.AddSingleton<GoogleOAuthClientImporter>();services.AddSingleton<IGoogleCredentialStore,GoogleCredentialStore>();services.AddSingleton<IExternalBrowserLauncher,SystemExternalBrowserLauncher>();services.AddSingleton<IOAuthApplicationActivator,OAuthApplicationActivator>();services.AddSingleton<GoogleOAuthService>();services.AddSingleton<GoogleAccessTokenProvider>();services.AddSingleton<GoogleUploadSessionStore>();services.AddSingleton<IGoogleDriveApi,GoogleDriveApiClient>();services.AddSingleton<IGoogleDriveAccountService,GoogleDriveAccountService>();services.AddSingleton<ISaveSyncProvider,GoogleDriveSyncProvider>();services.AddSingleton<ISaveSyncService>(sp=>new LocalFirstSaveSyncService(sp.GetRequiredService<AppPaths>(),sp.GetRequiredService<ISaveSyncRepository>(),sp.GetRequiredService<ISaveProfileRepository>(),sp.GetServices<ISaveSyncProvider>(),sp.GetRequiredService<IAuditTrailService>(),cloudState:sp.GetRequiredService<ICloudStateRepository>()));
            }
            services.AddSingleton<RemoteLifecycleCoordinator>();if(UsesSimulatedCloud)services.AddSingleton<IRemoteGameDeletionService,UnavailableRemoteGameDeletionService>();else services.AddSingleton<IRemoteGameDeletionService,GoogleDriveRemoteGameDeletionService>();
            services.AddSingleton<ICloudStateRepository,CloudStateRepository>();services.AddSingleton<DurableCloudJournalStore>();services.AddSingleton<StableSnapshotService>();services.AddSingleton<SavePackageCodec>();services.AddSingleton<CloudLocalLayout>();services.AddSingleton<ISaveHealthFileSystem,SaveHealthFileSystem>();services.AddSingleton<ISaveHealthCheckService,SaveHealthCheckService>();services.AddSingleton<ISafeJunctionRepairPlatform,SafeJunctionRepairPlatform>();services.AddSingleton<ISafeSaveRepairService,SafeSaveRepairService>();services.AddSingleton<ISafeRemoteSaveRecoveryService,SafeRemoteSaveRecoveryService>();services.AddSingleton<IFastPreLaunchSaveGuard,FastPreLaunchSaveGuard>();services.AddSingleton<IAntiUacElevationDetector,WindowsAntiUacElevationDetector>();services.AddSingleton<IAntiUacTaskPlatform>(_=>AppCompositionPolicy.AntiUacPlatform(paths));services.AddSingleton<AntiUacService>();
            if(IsDemo)services.AddSingleton<IImmutableCloudStore>(sp=>new FileImmutableCloudStore(Path.Combine(paths.Root,"FakeDrive-v0312"),sp.GetRequiredService<SavePackageCodec>()));else if(IsRepairSimulation)services.AddSingleton<IImmutableCloudStore>(sp=>new DelayedImmutableCloudStore(new FileImmutableCloudStore(Path.Combine(paths.Root,"FakeDrive-v0312"),sp.GetRequiredService<SavePackageCodec>()),TimeSpan.FromMilliseconds(500)));else services.AddSingleton<IImmutableCloudStore,GoogleDriveImmutableCloudStore>();
            if(UsesSimulatedCloud)services.AddSingleton<IRemoteLibraryCatalogStore>(_=>new FileRemoteLibraryCatalogStore(Path.Combine(paths.Root,"FakeDrive-v0312")));else services.AddSingleton<IRemoteLibraryCatalogStore,GoogleDriveRemoteLibraryCatalogStore>();
            services.AddSingleton<IRemoteRecoveryJournal,RemoteRecoveryJournal>();services.AddSingleton<IRemoteLibraryService,RemoteLibraryService>();services.AddSingleton<IConfigureThisDeviceService,ConfigureThisDeviceService>();
            services.AddSingleton<ICloudFaultInjector>(_=>ExternalCheckpointCloudFaultInjector.CreateForIsolatedProcess(paths));services.AddSingleton<ResilientCloudEngine>();services.AddSingleton<LegacyCloudMigrationService>();services.AddSingleton<GameBindingService>();services.AddSingleton<GameCloudStatusService>();services.AddSingleton<CloudCurrentVerificationService>();services.AddSingleton<ProtectedGameLaunchCoordinator>();services.AddSingleton<ProtectedShortcutService>();services.AddSingleton<UnprotectedPlayWarningService>();services.AddSingleton<CloudAgentHost>();services.AddSingleton<IAutoStartManager>(_=>AppCompositionPolicy.AutoStartManager(paths));services.AddSingleton<BackgroundPreferencesService>();
            services.AddSingleton<OldSaveImportService>();
            services.AddSingleton<OldSaveActivationService>();
            services.AddSingleton<SaveSetPathMigrationService>();
            services.AddSingleton<IJunctionService>(sp=>IsDemo?new DryRunJunctionService():new WindowsJunctionService(sp.GetRequiredService<AppPaths>(),sp.GetRequiredService<IJunctionOperationRepository>(),sp.GetRequiredService<IAuditTrailService>())); services.AddSingleton<ISnapshotService, DryRunSnapshotService>();
            services.AddSingleton<IExecutableInspectionService, ExecutableInspectionService>(); services.AddSingleton<IShortcutInspectionService, WindowsShortcutInspectionService>();services.AddSingleton<ILaunchTargetResolver,LaunchTargetResolver>();
            services.AddSingleton<IGameMetadataProvider>(sp=>new SteamPublicMetadataProvider(new HttpClient(),sp.GetRequiredService<AppPaths>()));
            services.AddSingleton<ISteamGridDbCredentialStore,SteamGridDbCredentialStore>();services.AddSingleton<SteamGridDbApiClient>();services.AddSingleton<SteamGridDbCandidateCatalog>();services.AddSingleton<ISteamGridDbVisualProvider,SteamGridDbVisualProvider>();services.AddSingleton<ITheGamesDbCredentialStore,TheGamesDbCredentialStore>();services.AddSingleton<TheGamesDbApiClient>();services.AddSingleton<TheGamesDbCandidateCatalog>();services.AddSingleton<ITheGamesDbVisualProvider,TheGamesDbVisualProvider>();if(!UsesSimulatedCloud)services.AddSingleton<ScraperCredentialSyncService>();services.AddSingleton<AutomaticVisualSelectionCatalog>();services.AddSingleton<IUnifiedVisualAssetSelector,UnifiedVisualAssetSelector>();services.AddSingleton<IGameMultimediaRefreshService,GameMultimediaRefreshService>();services.AddSingleton<SteamGridDbSettingsViewModel>();
            services.AddSingleton<ILibraryAssetService, LibraryAssetService>(); services.AddSingleton<ILibraryService, LibraryService>();
            services.AddSingleton<IGameDiscoveryService>(sp => IsDemo ? new DemoGameDiscoveryService(sp.GetRequiredService<IAuditTrailService>()) : new GameDiscoveryService(sp.GetRequiredService<IExecutableInspectionService>(),sp.GetRequiredService<IShortcutInspectionService>(),sp.GetRequiredService<IGameRepository>(),sp.GetRequiredService<IGameInstallationRepository>(),sp.GetRequiredService<IAuditTrailService>(),sp.GetRequiredService<AppPaths>(),launchTargets:sp.GetRequiredService<ILaunchTargetResolver>())); services.AddSingleton<ISavePathDiscoveryService, MockSavePathDiscoveryService>();
            services.AddSingleton<ISavePathCatalogService, LocalSavePathCatalogService>();services.AddSingleton<ISavePathKnowledgeBase,LocalSavePathKnowledgeBase>();services.AddSingleton<IProcessRuntime>(_=>new RealProcessRuntime(executable=>Dlss5SwapperBackend.Shared.LaunchEnvironment(executable),allowEnvironmentFallback:true));services.AddSingleton<IControllerVirtualizationSession>(sp=>IsControllerVirtualizationEnabled?new WindowsControllerVirtualizationSession(sp.GetRequiredService<AppPaths>(),sp.GetRequiredService<ILogger<WindowsControllerVirtualizationSession>>()):new DisabledControllerVirtualizationSession());services.AddSingleton<IGameLauncherService>(sp=>{if(IsDemo)return new DemoGameLauncherService(sp.GetRequiredService<IGameInstallationRepository>(),sp.GetRequiredService<IGameSessionRepository>(),sp.GetRequiredService<IAuditTrailService>(),sp.GetRequiredService<AppPaths>());IGameLauncherService launcher=new GameLauncherService(sp.GetRequiredService<IGameRepository>(),sp.GetRequiredService<IGameInstallationRepository>(),sp.GetRequiredService<IGameSessionRepository>(),sp.GetRequiredService<IShortcutInspectionService>(),sp.GetRequiredService<IExecutableInspectionService>(),sp.GetRequiredService<IAuditTrailService>(),sp.GetRequiredService<IProcessRuntime>(),sp.GetRequiredService<AppPaths>(),sp.GetRequiredService<ILogger<GameLauncherService>>(),antiUac:sp.GetRequiredService<AntiUacService>());return IsControllerVirtualizationEnabled?new ControllerVirtualizingGameLauncherService(launcher,sp.GetRequiredService<IControllerVirtualizationSession>(),sp.GetRequiredService<ILogger<ControllerVirtualizingGameLauncherService>>(),sp.GetRequiredService<IProcessRuntime>()):launcher;});
            services.AddSingleton<IControllerService, MockControllerService>(); services.AddSingleton<IMetadataProvider, MockMetadataProvider>(); services.AddSingleton<ISystemSettingsService, MockSystemSettingsService>();
            services.AddSingleton<ICloudStorageProvider, LocalFolderStorageProvider>(); services.AddSingleton<ICloudStorageProvider, GoogleDriveCloudStorageProvider>();
            services.AddSingleton<IPublicReleaseUpdater>(sp=>new PublicReleaseUpdater(sp.GetRequiredService<HttpClient>(),sp.GetRequiredService<ISettingsRepository>(),Path.Combine(paths.Root,"Updates"),localUpdaterE2EFeed,localUpdaterE2EFeed is not null));services.AddSingleton<StartupUpdateCheckCoordinator>();
            services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Information).AddProvider(new TechnicalFileLoggerProvider(paths)));
            services.AddSingleton<IWindowThemeService, WindowsWindowThemeService>();services.AddSingleton<WindowPlacementService>();services.AddSingleton<IConsoleNavigationService,ConsoleNavigationService>();services.AddSingleton<IConsoleInputService,ConsoleInputService>();services.AddSingleton<IConsolePreferencesService,ConsolePreferencesService>();services.AddSingleton<IConsoleShellService,ConsoleShellService>();services.AddSingleton<IGamepadInputProvider,WindowsGamepadInputProvider>();
            services.AddSingleton<ControllerBatteryTelemetry>(_=>new(new WindowsConnectedControllerSource()));
            services.AddSingleton(sp => new RgbLightingService(sp.GetRequiredService<ISettingsRepository>(),
                new WindowsSoyoRgbOutput(), hardwareAllowed: !IsDemo && !IsRepairSimulation && !IsStartupValidation && !IsConsoleVisualValidation && !IsV043VisualValidation));
            services.AddSingleton<RgbLightingHost>();
            services.AddSingleton<ISystemPowerLifecycleParticipant>(sp => sp.GetRequiredService<RgbLightingHost>());
            services.AddSingleton<MainViewModel>();services.AddTransient<MainWindow>();services.AddSingleton<IMainWindowCoordinator,MainWindowCoordinator>();provider=services.BuildServiceProvider();WindowTheme=provider.GetRequiredService<IWindowThemeService>();osdLifecycleHost=provider.GetRequiredService<OsdLifecycleHost>();powerLifecycleHost=provider.GetRequiredService<SystemPowerLifecycleHost>();
            StartupTiming.Mark("ServicesRegistered");_ = provider.GetRequiredService<StartupUpdateCheckCoordinator>().CheckOnceAsync();var database = provider.GetRequiredService<SqliteDatabase>(); await database.InitializeAsync();var executable=Environment.ProcessPath??throw new InvalidOperationException("No se pudo resolver el ejecutable actual.");await provider.GetRequiredService<BackgroundPreferencesService>().InitializeAsync(executable);await provider.GetRequiredService<TransferCenterService>().InitializeAsync();await provider.GetRequiredService<IConsoleShellService>().InitializeAsync();osdLifecycleHost.Start();powerLifecycleHost.Start();RgbLighting=provider.GetRequiredService<RgbLightingService>();rgbLightingHost=provider.GetRequiredService<RgbLightingHost>();rgbLightingHost.Start();
            StartupTiming.Mark("PrerequisitesReady");var logger = provider.GetRequiredService<ILogger<App>>();var auditTrail=provider.GetRequiredService<IAuditTrailService>();foreach(var item in database.LastSaveProfileConsolidations)await auditTrail.AppendAsync(new AuditEntry{EventType="DuplicateSaveProfilesConsolidated",GameId=item.GameId,DeviceId=item.DeviceId,Operation="Migration3ConsolidateExactDuplicates",PortablePath=item.PortablePath,Result="Completed",Message=$"Migración 3 consolidó {item.Removed} perfil(es) duplicado(s) sin tocar carpetas externas.",CorrelationId=item.CorrelationId});
            if (IsDemo) await SeedDemoAsync(provider);logger.LogInformation("Inicio de SYNCORE {Version}. Modo={Mode}", AppVersionInfo.Version, IsDemo ? "DEMO" : "NORMAL");logger.LogInformation("T3DIAG-20260925-1 Binary={Binary}; DataRoot={DataRoot}; Demo={Demo}; RepairSimulation={RepairSimulation}",Environment.ProcessPath,paths.Root,IsDemo,IsRepairSimulation);logger.LogInformation("ControllerVirtualizationEnabled = {ControllerVirtualizationEnabled}",IsControllerVirtualizationEnabled);
            if(e.Args.Any(value=>value.Equals("--v0419-profile-diagnostics",StringComparison.OrdinalIgnoreCase)))
            {
                await RunV0419ProfileDiagnosticsAsync(e.Args,paths,instances,provider,logger);
                Shutdown(0);return;
            }
            ShutdownMode=ShutdownMode.OnExplicitShutdown;var windowCoordinator=provider.GetRequiredService<IMainWindowCoordinator>();
            if(!IsStartupValidation&&!IsConsoleVisualValidation)
            {
                var gamepad=provider.GetRequiredService<IGamepadInputProvider>();
                var shellState=provider.GetRequiredService<ShellSessionStateCoordinator>();residentControllerAutoEntry=new(gamepad,action=>Dispatcher.BeginInvoke(action),
                    ()=>provider.GetRequiredService<IConsoleShellService>().Preferences.AutoEnterWithController,
                    ()=>shellState.State==ShellSessionState.ConsoleVisible,
                    async ()=>
                    {
                        try
                        {
                            await windowCoordinator.EnsureForConsoleAsync();
                            if(residentControllerAutoEntry is not null&&gamepad.IsConnected)windowCoordinator.Current?.RequestControllerConsoleEntry();
                        }
                        catch(Exception ex){ControllerRuntimeDiagnostics.Write("AutoMode",$"ResidentEntryFailed; error={ex.GetType().Name}");}
                    },()=>{if(windowCoordinator.Current is {} current)current.RequestControllerConsoleExit(()=>residentControllerAutoEntry?.CompleteExit());else residentControllerAutoEntry?.CompleteExit();},()=>windowCoordinator.Current?.ControllerDisconnected(),()=>ControllerAutoModeCoordinator.IsGameOrHandoffActive(provider.GetRequiredService<IGameLauncherService>().ActiveSession,provider.GetRequiredService<IControllerVirtualizationSession>().State,windowCoordinator.Current?.CanExitConsoleDuringSaveProtection==true));
                residentControllerAutoEntry.Start();
                controllerNotice=new(gamepad,()=>provider.GetRequiredService<IGameLauncherService>().ActiveSession is {EndUtc:null,Status:GameSessionStatus.Starting or GameSessionStatus.Running or GameSessionStatus.Recovered},provider.GetRequiredService<ControllerBatteryTelemetry>());
            }
            if(!requestedGame.HasValue&&(!agentOnly||startVisible)){await windowCoordinator.ShowOrActivateAsync();await provider.GetRequiredService<MainViewModel>().WaitForFirstFrameAsync();await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);}
            var agent=provider.GetRequiredService<CloudAgentHost>();agentUi=new AgentUiHost(executable,windowCoordinator,ExitCompletelyAsync,instances.Diagnostics,provider.GetRequiredService<TransferCenterService>(),provider.GetRequiredService<IGameLauncherService>(),provider.GetRequiredService<ConsoleOverlayOwnershipCoordinator>());agent.CommandHandler=async(message,ct)=>message.Command switch{"ShowMainWindow" or "ActivateMainWindow"=>await ShowAsync(windowCoordinator),"ToggleMainWindowVisibility"=>await ToggleAsync(windowCoordinator),"HideMainWindow"=>await HideAsync(windowCoordinator),"MinimizeMainWindow"=>await MinimizeAsync(windowCoordinator),"RequestCloseToTray"=>await RequestCloseToTrayAsync(windowCoordinator),"CloseMainWindow"=>await CloseAsync(windowCoordinator),"ShutdownApplication"=>await ExitCompletelyAsync(),"SyncStatusChanged" or "ProgressChanged"=>true,_=>false};StartupTiming.Mark("AgentStart");agentTask=agent.RunAsync(agentUi.Token);if(windowCoordinator.Current is {} noticeWindow)noticeWindow.DeliverPendingUpdateNotice();else _=NotifyResidentUpdateAsync();StartupTiming.Mark("AgentScheduled");_ = agentTask.ContinueWith(task=>{if(task.IsFaulted)logger.LogError(task.Exception,"El agente terminó inesperadamente; la ventana principal seguirá disponible.");},CancellationToken.None,TaskContinuationOptions.None,TaskScheduler.Default);
            // Without Game Bar the Xbox button would make Windows ask for an application to open its links.
            if(!IsDemo&&!IsRepairSimulation&&!IsStartupValidation&&!IsConsoleVisualValidation&&!paths.IsExplicitDataRoot)
                _=Task.Run(()=>{try{GameBarLinkSilencer.ForCurrentUser().Apply();}catch(Exception ex) when(ex is UnauthorizedAccessException or System.Security.SecurityException or IOException){logger.LogWarning(ex,"No se pudo silenciar el aviso de Game Bar.");}});
            if(requestedGame.HasValue){var result=await provider.GetRequiredService<ProtectedGameLaunchCoordinator>().LaunchAsync(requestedGame.Value);if(!result.Success)throw new InvalidOperationException(result.Message);return;}
            if(agentOnly&&!startVisible)return;
            var main=windowCoordinator.Current??throw new InvalidOperationException("No se pudo crear la ventana principal única.");if(!IsDemo&&!IsRepairSimulation)_=RunStartupRecoveryAsync(provider,paths,logger);
            CompleteUpdateHandshake(e.Args);CompleteSetupUpdateHandshake(e.Args);
            var startupValidation=Array.FindIndex(e.Args,value=>value.Equals("--startup-validation",StringComparison.OrdinalIgnoreCase));
            if(startupValidation>=0)
            {
                if(!paths.IsIsolatedTestMode)throw new InvalidOperationException("La validacion de arranque solo esta permitida en modo de pruebas aislado.");
                var reportIndex=Array.FindIndex(e.Args,value=>value.Equals("--startup-validation-report",StringComparison.OrdinalIgnoreCase));if(reportIndex<0||reportIndex+1>=e.Args.Length)throw new InvalidOperationException("Falta --startup-validation-report.");
                var reportPath=Path.GetFullPath(e.Args[reportIndex+1]);var allowed=Path.TrimEndingDirectorySeparator(Path.GetFullPath(@"C:\GameSyncHub_Test"));if(!reportPath.StartsWith(allowed+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("El informe debe permanecer dentro de C:\\GameSyncHub_Test.");
                var valid=await main.RunStartupValidationAsync(reportPath);main.Close();Shutdown(valid?0:1);return;
            }
            if(IsConsoleVisualValidation)
            {
                if(!paths.IsIsolatedTestMode)throw new InvalidOperationException("La validación visual solo está permitida en modo de pruebas aislado.");
                var outputIndex=Array.FindIndex(e.Args,value=>value.Equals("--console-visual-validation-dir",StringComparison.OrdinalIgnoreCase));if(outputIndex<0||outputIndex+1>=e.Args.Length)throw new InvalidOperationException("Falta --console-visual-validation-dir.");
                var outputDirectory=Path.GetFullPath(e.Args[outputIndex+1]);var allowed=Path.TrimEndingDirectorySeparator(Path.GetFullPath(@"C:\GameSyncHub_Test"));if(!outputDirectory.StartsWith(allowed+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Las capturas deben permanecer dentro de C:\\GameSyncHub_Test.");
                var valid=await main.RunConsoleVisualValidationAsync(outputDirectory);main.Close();Shutdown(valid?0:1);return;
            }
            if(IsV043VisualValidation)
            {
                if(!paths.IsIsolatedTestMode)throw new InvalidOperationException("La validación visual v0.4.3 solo está permitida en modo de pruebas aislado.");
                var outputIndex=Array.FindIndex(e.Args,value=>value.Equals("--v043-visual-validation-dir",StringComparison.OrdinalIgnoreCase));if(outputIndex<0||outputIndex+1>=e.Args.Length)throw new InvalidOperationException("Falta --v043-visual-validation-dir.");
                var outputDirectory=Path.GetFullPath(e.Args[outputIndex+1]);var allowed=Path.TrimEndingDirectorySeparator(Path.GetFullPath(@"C:\GameSyncHub_Test"));if(!outputDirectory.StartsWith(allowed+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Las capturas deben permanecer dentro de C:\\GameSyncHub_Test.");
                var valid=await main.RunV043VisualValidationAsync(outputDirectory);main.Close();Shutdown(valid?0:1);return;
            }
            if(e.Args.Any(value=>value.Equals("--v044-drive-validation",StringComparison.OrdinalIgnoreCase)))
            {
                if(!paths.IsIsolatedTestMode||IsDemo)throw new InvalidOperationException("La validación Drive v0.4.4 exige modo normal con datos locales aislados.");
                var reportIndex=Array.FindIndex(e.Args,value=>value.Equals("--v044-drive-validation-report",StringComparison.OrdinalIgnoreCase));if(reportIndex<0||reportIndex+1>=e.Args.Length)throw new InvalidOperationException("Falta --v044-drive-validation-report.");
                var report=Path.GetFullPath(e.Args[reportIndex+1]);var allowed=Path.TrimEndingDirectorySeparator(Path.GetFullPath(@"C:\GameSyncHub_Test"));if(!report.StartsWith(allowed+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("El informe Drive debe permanecer dentro de C:\\GameSyncHub_Test.");
                var account=provider.GetRequiredService<IGoogleDriveAccountService>();var status=await account.TestConnectionAsync();var valid=status.State==GoogleDriveConnectionState.Connected&&status.RootState==RemoteRootState.Verified&&status.CanOpenRoot&&account.GetVerifiedRootBrowserUri() is not null;
                Directory.CreateDirectory(Path.GetDirectoryName(report)!);await File.WriteAllLinesAsync(report,[$"{(valid?"PASS":"FAIL")} | OAuth existente | Credencial protegida leída sin exponer secretos",$"{(valid?"PASS":"FAIL")} | Raíz canónica | {status.RootState}; creación deshabilitada",$"{(valid?"PASS":"FAIL")} | Acceso mínimo real | Identidad y carpeta verificadas en modo solo comprobación",$"INFO | Diagnóstico controlado | {status.Message}","PASS | Partidas | No se enumeraron ni modificaron saves locales o remotos","PASS | Escrituras remotas | 0"],new System.Text.UTF8Encoding(false));
                main.Close();Shutdown(valid?0:1);return;
            }
            var firstRun = provider.GetRequiredService<IFirstRunService>(); var state = await firstRun.GetAsync();
            if (!state.IsCompleted) new FirstRunWindow(
                firstRun,
                IsDemo,
                provider.GetRequiredService<IWindowThemeService>(),
                provider.GetRequiredService<IGoogleDriveAccountService>(),
                provider.GetRequiredService<IRemoteLibraryService>()) { Owner = main }.ShowDialog();
            _ = provider.GetRequiredService<MainViewModel>().EnsureInitialRefreshAsync();
            if(provider.GetRequiredService<IConsoleShellService>().Preferences.StartInConsole)main.EnterConsoleMode();
        }
        catch (Exception ex)
        {
            try{provider?.GetService<ILogger<App>>()?.LogError(ex,"Error fatal durante el inicio de SYNCORE.");}catch{}
            FatalStartupDialogWindow.ShowFailure(ex); Shutdown(1);
        }
    }
    internal static IServiceCollection AddProductionOsdTelemetry(IServiceCollection services)
    {
        services.AddSingleton<IOsdTelemetryProvider>(_=>new RealOsdTelemetryProvider());
        return services;
    }
    private static async Task RunManualRecoveryBackfillAsync(ResilientCloudEngine engine,ILogger logger)
    {
        logger.LogInformation("T3DIAG startup backfill begin");
        try{await engine.BackfillManualRecoveryAsync();logger.LogInformation("T3DIAG startup backfill end");}
        catch(Exception ex){logger.LogWarning(ex,"No se pudo completar en segundo plano la recuperación manual auxiliar.");}
    }
    private static async Task RunStartupRecoveryAsync(IServiceProvider services,AppPaths paths,ILogger logger)
    {
        try
        {
            logger.LogInformation("T3DIAG startup recovery begin");
            // CloudAgentHost owns durable cloud recovery. Running it here as well created
            // a second competing recovery for the same GameId during startup.
            await services.GetRequiredService<IJunctionService>().RecoverIncompleteAsync();await services.GetRequiredService<ISaveSyncService>().RecoverIncompleteAsync();var cloud=services.GetRequiredService<ResilientCloudEngine>();await cloud.ReconcileDurableStateAsync();var reconciled=await services.GetRequiredService<IConfigureThisDeviceService>().ReconcileCompletedRecoveriesAsync();foreach(var gameId in reconciled)await services.GetRequiredService<MainViewModel>().RefreshGameHealthAsync(gameId);await services.GetRequiredService<SaveSetPathMigrationService>().RecoverIncompleteAsync();await services.GetRequiredService<TransferCenterService>().RestorePendingAsync(services.GetRequiredService<ICloudStateRepository>(),services.GetRequiredService<IGameRepository>(),paths.CurrentDeviceId);await services.GetRequiredService<IGameLauncherService>().RecoverAsync();logger.LogInformation("T3DIAG startup prerequisites complete");await RunManualRecoveryBackfillAsync(cloud,logger);
        }
        catch(Exception ex){logger.LogError(ex,"La recuperación de inicio quedó pendiente; la aplicación continúa disponible.");}
    }
    private static async Task RunV0419ProfileDiagnosticsAsync(IReadOnlyList<string> arguments,AppPaths paths,ApplicationInstanceCoordinator instance,IServiceProvider services,ILogger logger)
    {
        var reportIndex=Array.FindIndex(arguments.ToArray(),value=>value.Equals("--v0419-profile-diagnostics-report",StringComparison.OrdinalIgnoreCase));
        if(reportIndex<0||reportIndex+1>=arguments.Count)throw new InvalidOperationException("Falta --v0419-profile-diagnostics-report.");
        var report=Path.GetFullPath(arguments[reportIndex+1]);var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(paths.Root));
        if(!report.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("El diagnóstico debe guardarse dentro del perfil efectivo.");
        if(arguments.Any(value=>value.Equals("--v0419-seed-sentinel",StringComparison.OrdinalIgnoreCase)))
        {
            if(paths.IsExplicitDataRoot||Environment.GetEnvironmentVariable("GAMESYNCHUB_TEST_MODE")!="1")throw new InvalidOperationException("La semilla v0.4.19 solo está permitida en el perfil sintético predeterminado.");
            var gameRepository=services.GetRequiredService<IGameRepository>();var existing=(await gameRepository.GetAllAsync()).FirstOrDefault(value=>value.Name=="SENTINEL_DEFAULT_PROFILE");
            if(existing is null)await gameRepository.UpsertAsync(new Game{Name="SENTINEL_DEFAULT_PROFILE",SortName="SENTINEL_DEFAULT_PROFILE"});
            await services.GetRequiredService<IFirstRunService>().SaveAsync(new FirstRunState{IsCompleted=true,CurrentStep=1,StorageOption="Later",CompletedUtc=DateTimeOffset.UtcNow,WizardVersion=3});
            await services.GetRequiredService<ISettingsRepository>().SetAsync("v0419.sentinel.machine-id",paths.CurrentDeviceId.ToString("D"));
        }
        paths.EnsureDirectories();logger.LogInformation("Diagnóstico v0.4.19: Root={Root}; Database={Database}; MachineId={MachineId}",paths.Root,paths.DatabasePath,paths.CurrentDeviceId);
        var games=await services.GetRequiredService<IGameRepository>().GetAllAsync();var sessions=await services.GetRequiredService<IGameSessionRepository>().GetAllAsync();var onboarding=await services.GetRequiredService<IFirstRunService>().GetAsync();
        var payload=new
        {
            Version=AppVersionInfo.Version,
            EffectiveRoot=paths.Root,
            paths.ProfileType,
            paths.IsExplicitDataRoot,
            paths.DatabasePath,
            paths.ConfigDirectory,
            paths.CacheDirectory,
            paths.LogsDirectory,
            OAuthDirectory=paths.GoogleCredentialsDirectory,
            paths.OperationsDirectory,
            paths.TempDirectory,
            paths.MediaDirectory,
            MachineId=paths.CurrentDeviceId,
            InstanceIdentity=instance.Identity,
            OnboardingCompleted=onboarding.IsCompleted,
            Games=games.Select(value=>value.Name).OrderBy(value=>value).ToArray(),
            SessionCount=sessions.Count,
            OAuthFiles=Directory.Exists(paths.GoogleCredentialsDirectory)?Directory.GetFiles(paths.GoogleCredentialsDirectory,"*",SearchOption.AllDirectories).Length:0,
            CreatedUtc=DateTimeOffset.UtcNow
        };
        Directory.CreateDirectory(Path.GetDirectoryName(report)!);await File.WriteAllTextAsync(report,JsonSerializer.Serialize(payload,new JsonSerializerOptions{WriteIndented=true}),new System.Text.UTF8Encoding(false));
    }

    private static async Task<bool> ShowAsync(IMainWindowCoordinator coordinator){await coordinator.ShowOrActivateAsync();return coordinator.IsAlive;}
    private static async Task<bool> ToggleAsync(IMainWindowCoordinator coordinator){await coordinator.ToggleVisibilityAsync();return coordinator.IsAlive;}
    private static async Task<bool> HideAsync(IMainWindowCoordinator coordinator){await coordinator.HideAsync();return true;}
    private static async Task<bool> MinimizeAsync(IMainWindowCoordinator coordinator){await coordinator.MinimizeAsync();return true;}
    private static async Task<bool> RequestCloseToTrayAsync(IMainWindowCoordinator coordinator){await coordinator.RequestUserCloseAsync();return true;}
    private static async Task<bool> CloseAsync(IMainWindowCoordinator coordinator){await coordinator.CloseUiAsync();return true;}
    internal async Task<bool> ExitCompletelyAsync(){if(provider is null||agentUi is null)return false;var coordinator=provider.GetRequiredService<IMainWindowCoordinator>();var viewModel=provider.GetRequiredService<MainViewModel>();if(coordinator.Current is{} main){if(!await main.ConfirmExitCompletelyAsync())return false;}else{var shutdown=await viewModel.GetApplicationExitDecisionAsync();if(shutdown.ShowPendingDialog&&!ThemedDialogWindow.Show(shutdown.Title,shutdown.Message,true,acceptText:shutdown.AcceptText,cancelText:shutdown.CancelText,acceptPrimary:false,acceptDanger:true))return false;if(shutdown.ShowPendingDialog)viewModel.CancelSyncAtSafePoint();}RuntimeLifecycleDiagnostics.Write("ShutdownRequested","reason=ExitCompletely");provider.GetRequiredService<ResilientCloudEngine>().RequestShutdown();agentUi.RequestShutdown();await coordinator.ExitUiAsync();_ = Dispatcher.BeginInvoke(new Action(()=>Shutdown(0)),System.Windows.Threading.DispatcherPriority.Background);return true;}

    private static void CompleteUpdateHandshake(IReadOnlyList<string> args)
    {
        var handshake=ValueAfter(args,"--update-handshake");if(!string.IsNullOrWhiteSpace(handshake)){try{Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(handshake))!);File.WriteAllText(handshake,ValueAfter(args,"--update-token")??string.Empty);}catch{}}
    }
    private static void CompleteSetupUpdateHandshake(IReadOnlyList<string> args)
    {
        var journal=ValueAfter(args,"--setup-update-confirm");if(string.IsNullOrWhiteSpace(journal))return;
        try{var planPath=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(journal))!,"plan.json");var plan=JsonSerializer.Deserialize<SetupUpdatePlan>(File.ReadAllText(planPath));if(plan is not null)SetupUpdateTransaction.Confirm(plan,ValueAfter(args,"--update-operation")??"",ValueAfter(args,"--update-token")??"",AppVersionInfo.Version,AppVersionInfo.SourceCommit,AppVersionInfo.ProductVersion);}catch{}
    }
    private static string? ValueAfter(IReadOnlyList<string> args,string name){for(var i=0;i<args.Count-1;i++)if(args[i].Equals(name,StringComparison.OrdinalIgnoreCase))return args[i+1];return null;}
    internal static Uri? ResolveLocalUpdaterE2EFeed(IReadOnlyList<string> args)
    {var value=ValueAfter(args,"--local-updater-e2e");if(value is null)return null;if(!Uri.TryCreate(value,UriKind.Absolute,out var uri)||!PublicReleaseUpdater.IsLoopbackFeed(uri)||uri.AbsolutePath!="/releases"||!string.IsNullOrEmpty(uri.Query)||!string.IsNullOrEmpty(uri.Fragment))throw new InvalidDataException("El feed E2E solo admite http://127.0.0.1:<puerto>/releases.");return uri;}

    protected override void OnExit(ExitEventArgs e)
    {
        // Records are already queued while playing; only application shutdown may wait for disk.
        try{MiniArcadeState.FlushAllAsync().Wait(TimeSpan.FromSeconds(1));}catch(AggregateException){}
        powerLifecycleHost?.Dispose();powerLifecycleHost=null;
        rgbLightingHost?.Dispose();rgbLightingHost=null;RgbLighting=null;
        osdLifecycleHost?.Dispose();osdLifecycleHost=null;
        residentControllerAutoEntry?.Dispose();residentControllerAutoEntry=null;
        controllerNotice?.Dispose();controllerNotice=null;
        RuntimeLifecycleDiagnostics.Write("ApplicationExit",$"exitCode={e.ApplicationExitCode}");agentUi?.RequestShutdown();try{agentTask?.Wait(TimeSpan.FromSeconds(2));}catch(AggregateException){}ConsoleStartupMediaEngine.Dispose();agentUi?.Dispose();provider?.Dispose();instances?.Dispose();legacyInstances?.Dispose();base.OnExit(e);
    }

    public static bool RestartInMode(bool demo, bool resetDemo, out string? error)
    {
        error = null;
        try
        {
            if (resetDemo && (!IsDemo || !demo)) throw new InvalidOperationException("Solo una instancia Demo puede restablecer sus datos Demo.");
            var executable = Environment.ProcessPath ?? ""; if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable)) throw new FileNotFoundException("No se pudo localizar el ejecutable actual.");
            var arguments = new List<string>(); if (demo) arguments.Add("--demo");if(!string.IsNullOrWhiteSpace(activeExplicitDataRoot)){arguments.Add("--data-root");arguments.Add(activeExplicitDataRoot);} if (resetDemo) { arguments.Add("--reset-demo"); arguments.Add("--wait-for-pid"); arguments.Add(Environment.ProcessId.ToString()); }
            var startInfo=new ProcessStartInfo(executable){UseShellExecute=false};foreach(var argument in arguments)startInfo.ArgumentList.Add(argument);var process=Process.Start(startInfo);if(process is null)throw new InvalidOperationException("Windows no confirmó el inicio de la nueva instancia.");
            Current.Shutdown(); return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    private static string? GetRepairSimulationRoot(IReadOnlyList<string> arguments)
    {
        var index=Array.FindIndex(arguments.ToArray(),value=>value.Equals("--repair-simulation",StringComparison.OrdinalIgnoreCase));
        if(index<0)return null;
        if(index+1>=arguments.Count||arguments[index+1].StartsWith("--",StringComparison.Ordinal))throw new InvalidDataException("--repair-simulation requiere una ruta aislada.");
        if(arguments.Skip(index+1).Any(value=>value.Equals("--repair-simulation",StringComparison.OrdinalIgnoreCase)))throw new InvalidDataException("--repair-simulation solo puede indicarse una vez.");
        if(arguments.Any(value=>value.Equals("--data-root",StringComparison.OrdinalIgnoreCase)||value.StartsWith("--data-root=",StringComparison.OrdinalIgnoreCase)))throw new InvalidDataException("--repair-simulation no se combina con --data-root.");
        var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(arguments[index+1]));var allowed=Path.TrimEndingDirectorySeparator(Path.GetFullPath(@"C:\GameSyncHub_Test\RepairSimulation"));
        if(!root.StartsWith(allowed+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("La simulación debe permanecer dentro de C:\\GameSyncHub_Test\\RepairSimulation.");
        return root;
    }

    private static async Task SeedDemoAsync(IServiceProvider services)
    {
        var settings=services.GetRequiredService<ISettingsRepository>();if(await settings.GetAsync("demo.seed.version")=="2")return;
        var games=services.GetRequiredService<IGameRepository>();var library=services.GetRequiredService<ILibraryService>();var existing=await games.GetAllAsync();
        var nebula=existing.FirstOrDefault(value=>value.Name.Contains("Nebula Racers",StringComparison.OrdinalIgnoreCase))??new Game{Name="Nebula Racers (ficticio)",SortName="Nebula Racers"};nebula.IsFavorite=true;nebula.Categories=["Carreras","Multijugador"];await library.SaveAsync(nebula,new GameInstallation{IsInstalled=true,LaunchUri="demo://nebula",DetectedSource="Demo",Notes="Instalación ficticia aislada"});
        var pixel=existing.FirstOrDefault(value=>value.Name.Contains("Pixel Odyssey",StringComparison.OrdinalIgnoreCase))??new Game{Name="Pixel Odyssey (ficticio)",SortName="Pixel Odyssey"};pixel.Categories=["Aventura","Pendientes"];await library.SaveAsync(pixel,new GameInstallation{IsInstalled=false,LaunchUri="demo://pixel",DetectedSource="Demo",Notes="No instalado (dato ficticio)"});
        if(await services.GetRequiredService<ISaveProfileRepository>().CountAsync()==0)await services.GetRequiredService<ISaveProfileRepository>().UpsertAsync(new SaveProfile{GameId=nebula.Id,OriginalPathTemplate="%USERPROFILE%\\Saved Games\\DemoGame",DetectionSource="Demo",UserConfirmed=true});
        await settings.SetAsync("demo.seed.version","2");
    }
}
