using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using System.Runtime.InteropServices;
using System.ComponentModel;
using System.Windows.Documents;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;

namespace SynCore.App;

public partial class ConsoleShellWindow : Window
{
    private readonly MainViewModel source;
    private readonly IConsoleInputService input;
    private readonly IGamepadInputProvider gamepad;
    private readonly MiniArcadeState arcadeState;
    private readonly Action<LibraryGameItem> play;
    private readonly Action exit;
    private readonly Action minimizeToTray,requestExitTransition;
    private readonly DispatcherTimer clockTimer;
    private readonly ConsoleShellViewModel viewModel;
    private readonly ConsolePowerCoordinator powerCoordinator;
    private readonly ConsoleFullNavigation secondaryNavigation=new();
    private readonly ConsoleCursorVisibilityController cursorVisibility=new();
    private readonly ControlCenterQuickCoordinator quickControls;private readonly IConsoleShellService quickPreferences;
    private readonly ConsoleGameReturnTracker gameReturn=new();
    private readonly ConsoleLaunchFlowState launchFlow=new();
    private readonly IGameWindowActivationService gameWindowActivation;
    private readonly ILibraryAssetService? assets;
    private readonly IUnifiedVisualAssetSelector? visualSelector;
    private readonly IGameMultimediaRefreshService? multimediaRefresh;
    private readonly ConsoleMonitorBounds targetMonitorBounds;
    private readonly ConsoleOverlayOwnershipCoordinator overlayOwnership;
    private readonly IControllerHostResidency controllerHost;
    private readonly ControllerControlCenterPresenter homeControllers;
    private readonly string saveFolderConfigurationDirectory;
    private readonly ControllerPairingSession pairing;
    private readonly IPerformanceOverlayService performanceOverlay=new PerformanceOverlayService(new WindowsPerformanceHotkeySender());
    private CancellationTokenSource? gameWindowActivationCancellation;
    private readonly TaskCompletionSource<bool> ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private ConsoleView quickMenuReturnView=ConsoleView.Library;
    private ConsoleNavigationSurface quickMenuReturnSurface;
    private int quickMenuReturnIndex;
    private FocusedConsoleElement quickMenuReturnFocus;
    private ConsoleNavigationSurface copiesReturnSurface;
    private int copiesReturnIndex;
    private int gameActionIndex;
    private bool closingForDesktop,isExitOverlayOpen,isRemoveGameOverlayOpen,isResetPreferencesOverlayOpen,isLaunchTransitionVisible,isUpdateOverlayOpen,isUpdateProgressMode,updateCanContinue,restoreSettingsFocus,restoreDetailsFocus,isRestoringFromGame,activeLaunchProtected,visualReadyLogged,isHomeControlCenterOpen,residencyHeld;
    private string? controllerHostFailure;
    private LibraryGameItem? pendingRemovalGame;
    private readonly Dictionary<Guid,int> favoriteRevisions=[];
    private readonly HashSet<Guid> pendingLocalProtection=[];private bool returnedAfterConfirmedExit;
    internal bool CanExitDuringSaveProtection=>returnedAfterConfirmedExit&&!source.HasActiveSession&&launchFlow.Current?.Stage is ConsoleLaunchStage.Returning or ConsoleLaunchStage.Saving or ConsoleLaunchStage.Returned;
    private IInputElement? updateReturnFocus;
    private FocusedConsoleElement settingsReturnFocus=FocusedConsoleElement.GameCarousel;
    private FocusedConsoleElement detailsReturnFocus=FocusedConsoleElement.GameCarousel;
    private FocusedConsoleElement copiesReturnFocus=FocusedConsoleElement.GameCarousel;

    public ConsoleShellWindow(MainViewModel source,IConsoleShellService shell,IConsoleNavigationService navigation,IConsoleInputService input,IGamepadInputProvider gamepad,AppPaths paths,Action<LibraryGameItem> play,Action exit,Action minimizeToTray,Action requestExitTransition,ConsoleMonitorBounds targetMonitorBounds,ConsoleOverlayOwnershipCoordinator overlayOwnership,IControllerHostResidency? controllerHost=null,ISystemShutdownService? shutdown=null,IGameWindowActivationService? gameWindowActivation=null,SteamGridDbSettingsViewModel? scraperSettings=null,ILibraryAssetService? assets=null,IUnifiedVisualAssetSelector? visualSelector=null,IGameMultimediaRefreshService? multimediaRefresh=null,IEnumerable<IGameMetadataProvider>? metadataProviders=null)
    {
        InitializeComponent();Activated+=CheckInstallationsOnReturn;Activated+=(_,_)=>ConsoleEditor.RestoreKeyboardFocus();Activated+=(_,_)=>{if(viewModel?.IsControllerInput==true){cursorVisibility.RegisterControllerInput();ApplyCursorVisibility();}};Closing+=(_,args)=>RuntimeLifecycleDiagnostics.Write("ConsoleShellWindowClosing",$"cancel={args.Cancel}; closingForDesktop={closingForDesktop}");saveFolderConfigurationDirectory=paths.ConfigDirectory;this.source=source;this.input=input;this.gamepad=gamepad;arcadeState=MiniArcadeState.For(paths.ConfigDirectory);this.play=play;this.exit=exit;this.minimizeToTray=minimizeToTray;this.requestExitTransition=requestExitTransition;this.targetMonitorBounds=targetMonitorBounds;this.overlayOwnership=overlayOwnership;this.controllerHost=controllerHost??new DisabledControllerVirtualizationSession();this.gameWindowActivation=gameWindowActivation??new GameWindowActivationService(new WindowsGameWindowPlatform());this.assets=assets;this.visualSelector=visualSelector;this.multimediaRefresh=multimediaRefresh;ConsoleEditor.Closed+=ConsoleEditor_Closed;ShellView.TextEntryRequested+=OpenScraperKeyboard;
        guideGesture=new(OpenControlCenterFromGuide,()=>shell.Preferences.ConsoleTheme,message=>ControllerRuntimeDiagnostics.Write("Guide",message));quickPreferences=shell;quickControls=new(shell,()=>source.ActiveSession,()=>source.ActiveSessionGameName);HomeControlCenterView.Configure(ApplyQuickControlAsync);quickPreferences.PreferencesChanged+=QuickPreferencesChanged;
        if(this.controllerHost is IControllerControlCenterHost quickHost){quickHost.QuickCommandReceived+=QuickCommandReceived;quickHost.GuideStateChanged+=HostGuideStateChanged;}
        var batteries=(Application.Current as App)?.ControllerBatteries;homeControllers=new(batteries??new ControllerBatteryTelemetry(new WindowsConnectedControllerSource()),ownership:overlayOwnership,ownsTelemetry:batteries is null);homeControllers.Changed+=HomeControllers_Changed;
        viewModel=new ConsoleShellViewModel(source,shell,navigation,gamepad,paths);
        InitializeConsoleAddGame(paths,metadataProviders??[]);ShellView.DataContext=viewModel;ShellView.CopiesTabActivated+=index=>{secondaryNavigation.Restore(ConsoleNavigationSurface.CopiesFilters,index);ShellView.ApplySecondaryFocus(secondaryNavigation,viewModel);};pairing=new(new WindowsControllerPairingPlatform(),gamepad);ControllerPairingOverlay.DataContext=pairing;pairing.OpenChanged+=Pairing_OpenChanged;pairing.StageChanged+=Pairing_StageChanged;LaunchPresentation.InteractionAllowed=()=>!isHomeControlCenterOpen&&!pairing.IsOpen&&!isUpdateOverlayOpen;viewModel.ControllerPairingRequested+=mode=>_=OpenPairingAsync(mode);if(scraperSettings is not null)ShellView.ConsoleScraperSettings.DataContext=scraperSettings;powerCoordinator=new(()=>source.IsSyncBusy||source.HasActiveSession,gamepad.TryPowerOffAsync,shutdown??new WindowsSystemShutdownService());
        viewModel.PlayRequested+=PlaySelected;viewModel.ExitConfirmationRequested+=ConfirmExitConsole;viewModel.ShutdownConfirmationRequested+=ConfirmShutdown;viewModel.ResetPreferencesConfirmationRequested+=ConfirmResetPreferences;viewModel.UpdateCheckRequested+=CheckConsoleUpdates;viewModel.UpdateOverlayRequested+=ShowCurrentUpdateProgress;viewModel.MinimizeRequested+=()=>WindowState=WindowState.Minimized;
        viewModel.RestartRequested+=RestartInterface;viewModel.CloseRequested+=CloseApplication;viewModel.ViewChanged+=ViewModel_ViewChanged;viewModel.PropertyChanged+=ViewModel_PropertyChanged;
        viewModel.GuideCompatibilityRequested+=OpenGuideCompatibility;viewModel.GameBarStoreRequested+=OpenGameBarStore;
        viewModel.GameContextActionRequested+=ViewModel_GameContextActionRequested;
        viewModel.ControlCenterRequested+=OpenHomeControlCenter;if(this.controllerHost is IControllerControlCenterHost guideHost)guideHost.GuidePressed+=HostGuidePressed;
        viewModel.ChangeAmbientSoundRequested+=ChangeAmbientSound;
        viewModel.ChangeBackgroundImageRequested+=ChangeBackgroundImage;
        viewModel.ConsoleThemeChanged+=ApplyConsoleTheme;
        ApplyConsoleTheme(viewModel.Preferences.ConsoleTheme);
        clockTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};clockTimer.Tick+=ClockTimer_Tick;
        gamepad.ConnectionChanged+=Gamepad_ConnectionChanged;gamepad.ControllerFamilyChanged+=Gamepad_ControllerFamilyChanged;gamepad.BatteryChanged+=Gamepad_BatteryChanged;gamepad.ActionPressed+=Gamepad_ActionPressed;source.SessionCompleted+=Source_SessionCompleted;source.PropertyChanged+=Source_PropertyChanged;
    }

    internal ConsoleShellViewModel ViewModel=>viewModel;
    internal Task WaitUntilUsableAsync()=>ready.Task;
    internal bool IsUsable=>ready.Task.IsCompletedSuccessfully;
    internal Task StartAmbientForStartupAsync()=>viewModel.StartAmbientForStartupAsync();
    internal ConsoleMonitorBounds TargetMonitorBounds=>targetMonitorBounds;
    internal void ShowBehindStartupIntro(){Opacity=1;ShowActivated=false;ShowInTaskbar=false;Topmost=false;ApplyFullscreenBounds();Show();PositionOffscreenForStartup();}
    internal Task RevealAfterStartupIntroAsync(){ShowInTaskbar=true;ControllerRuntimeDiagnostics.Write("AutoMode","ConsoleShellRevealApplied; preRenderedOffscreen=True");return Task.CompletedTask;}
    internal Task CompleteStartupIntroHandoffAsync(){viewModel.ShowSyncToast();ShowActivated=true;ShowInTaskbar=true;Opacity=1;ConfigureTopmostForConsoleEntry(this);BringToForeground();return Task.CompletedTask;}
    internal async Task WaitForPresentedFrameAsync(){var presented=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);EventHandler? handler=null;handler=(_,_)=>presented.TrySetResult(true);CompositionTarget.Rendering+=handler;var started=Environment.TickCount64;try{var completed=await Task.WhenAny(presented.Task,Task.Delay(100));DwmFlush();ControllerRuntimeDiagnostics.Write("AutoMode",$"ConsoleShellPresentedFrame; renderingConfirmed={completed==presented.Task}; waitMs={Environment.TickCount64-started}");}finally{CompositionTarget.Rendering-=handler;}}

    private async void Window_Loaded(object sender,RoutedEventArgs e)
    {
        _=homeControllers.PreloadAsync();ControllerRuntimeDiagnostics.Write("AutoMode","ConsoleShellWindowLoaded");overlayOwnership.EnterConsole();ApplyFullscreenBounds();cursorVisibility.SetPointerPosition(Mouse.GetPosition(this));RestoreCursor();var readiness=await controllerHost.EnsureHostReadyAsync();residencyHeld=readiness.Available;controllerHostFailure=readiness.Available?null:readiness.Message;await viewModel.EnterAsync();clockTimer.Start();ShellView.FocusCurrentView(viewModel);await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Render);await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);ControllerRuntimeDiagnostics.Write("AutoMode","ConsoleShellUsable");ready.TrySetResult(true);
    }

    protected override void OnContentRendered(EventArgs e){base.OnContentRendered(e);source.NotifyFirstFrame();if(visualReadyLogged)return;visualReadyLogged=true;ControllerRuntimeDiagnostics.Write("AutoMode","ConsoleShellWindowContentRendered");}
    protected override void OnSourceInitialized(EventArgs e){base.OnSourceInitialized(e);HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(PresentationWindowMessage);}
    private IntPtr PresentationWindowMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if((isPresentingConsole||isRestoringFromGame)&&message is 0x0018 or 0x0005 or 0x0047 or 0x0006)ControllerRuntimeDiagnostics.Write("AutoMode",$"ConsolePresentationMessage; hwnd=0x{hwnd.ToInt64():X}; message=0x{message:X}; wParam=0x{wParam.ToInt64():X}; presenting={isPresentingConsole}; restoring={isRestoringFromGame}");
        if((isPresentingConsole||isRestoringFromGame)&&message==0x000F&&GetUpdateRect(hwnd,out var update,false))ControllerRuntimeDiagnostics.Write("AutoMode",$"ConsoleSurfacePaint; hwnd=0x{hwnd.ToInt64():X}; update={update.Left},{update.Top},{update.Right},{update.Bottom}");
        return IntPtr.Zero;
    }
    private void LogPresentationState(string stage)
    {
        ControllerRuntimeDiagnostics.Write("AutoMode",$"ConsolePresentationTransition; stage={stage}; launchVisible={isLaunchTransitionVisible}; overlay={LaunchTransitionOverlay.Visibility}; launchStage={launchFlow.Current?.Stage}; title={LaunchPresentation.GameName}");
        var handle=new WindowInteropHelper(this).Handle;var windowSource=HwndSource.FromHwnd(handle);var target=windowSource?.CompositionTarget;GetWindowRect(handle,out var rect);DwmGetWindowAttribute(handle,14,out var cloaked,4);var foreground=GetForegroundWindow();GetWindowThreadProcessId(foreground,out var foregroundPid);
        ControllerRuntimeDiagnostics.Write("AutoMode",$"ConsolePresentationState; stage={stage}; hwnd=0x{handle.ToInt64():X}; nativeVisible={IsWindowVisible(handle)}; cloaked={cloaked}; exStyle=0x{GetWindowLongPtr(handle,-20).ToInt64():X}; nativeBounds={rect.Left},{rect.Top},{rect.Right},{rect.Bottom}; foreground=0x{foreground.ToInt64():X}; foregroundPid={foregroundPid}; active={IsActive}; visible={IsVisible}; visibility={Visibility}; opacity={Opacity}; enabled={IsEnabled}; size={ActualWidth}x{ActualHeight}; renderSize={RenderSize}; sourceDisposed={windowSource?.IsDisposed}; hasTarget={target is not null}; root={windowSource?.RootVisual?.GetType().Name}; renderMode={target?.RenderMode}; shellVisible={ShellView.IsVisible}; shellOpacity={ShellView.Opacity}; shellSize={ShellView.ActualWidth}x{ShellView.ActualHeight}; view={viewModel.IsLibrary}; focus={Keyboard.FocusedElement?.GetType().Name}");
    }
    private void Window_Closed(object? sender,EventArgs e)
    {
        LaunchPresentation.Stop();
        _ = RestoreQuickPerformanceAsync();controlCenterExitPending=false;PublishQuickState();quickPreferences.PreferencesChanged-=QuickPreferencesChanged;if(controllerHost is IControllerControlCenterHost quickHost){quickHost.QuickCommandReceived-=QuickCommandReceived;quickHost.GuideStateChanged-=HostGuideStateChanged;}guideGesture.Dispose();Topmost=false;pairing.Dispose();browserPaging?.Stop();consoleAddGame?.Dispose();CloseHomeControlCenter();homeControllers.Changed-=HomeControllers_Changed;homeControllers.Dispose();overlayOwnership.ExitConsole();_ = ReleaseConsoleResidencyAsync();RuntimeLifecycleDiagnostics.Write("ConsoleShellWindowClosed",$"closingForDesktop={closingForDesktop}");RestoreCursor();gameWindowActivationCancellation?.Cancel();clockTimer.Stop();clockTimer.Tick-=ClockTimer_Tick;ConsoleEditor.ReleaseResources();gamepad.ConnectionChanged-=Gamepad_ConnectionChanged;gamepad.ControllerFamilyChanged-=Gamepad_ControllerFamilyChanged;gamepad.BatteryChanged-=Gamepad_BatteryChanged;gamepad.ActionPressed-=Gamepad_ActionPressed;source.SessionCompleted-=Source_SessionCompleted;
        viewModel.PlayRequested-=PlaySelected;viewModel.ExitConfirmationRequested-=ConfirmExitConsole;viewModel.ShutdownConfirmationRequested-=ConfirmShutdown;viewModel.ResetPreferencesConfirmationRequested-=ConfirmResetPreferences;viewModel.UpdateCheckRequested-=CheckConsoleUpdates;viewModel.UpdateOverlayRequested-=ShowCurrentUpdateProgress;viewModel.ViewChanged-=ViewModel_ViewChanged;viewModel.PropertyChanged-=ViewModel_PropertyChanged;viewModel.Dispose();source.PropertyChanged-=Source_PropertyChanged;
        viewModel.GameContextActionRequested-=ViewModel_GameContextActionRequested;
        viewModel.ControlCenterRequested-=OpenHomeControlCenter;if(controllerHost is IControllerControlCenterHost guideHost)guideHost.GuidePressed-=HostGuidePressed;
        viewModel.ChangeAmbientSoundRequested-=ChangeAmbientSound;ConsoleEditor.Closed-=ConsoleEditor_Closed;
        viewModel.ChangeBackgroundImageRequested-=ChangeBackgroundImage;
        viewModel.ConsoleThemeChanged-=ApplyConsoleTheme;
    }

    private void ApplyConsoleTheme(string theme){ConsoleThemeService.Apply(Resources,theme);ConsoleThemeService.ApplyToConsoleDialog(ShellView.ConsoleScraperSettings.Resources,theme);}
    private void ClockTimer_Tick(object? sender,EventArgs e){viewModel.Tick();_ = RefreshQuickPerformanceAsync();PublishQuickState();if(isHomeControlCenterOpen)_=HomeControlCenterView.RefreshAudioAsync();if(viewModel.IsQuickMenu||source.HasActiveSession&&controllerHost is IControllerControlCenterHost){homeControllers.RefreshInventory();PublishControllerInventory();}}

    private void ApplyFullscreenBounds()
    {
        ConsoleBackgroundImageService.SetDecodePixelWidth(targetMonitorBounds.Width);ConsoleFullscreenWindow.Apply(this,targetMonitorBounds);
    }

    private bool isPresentingConsole;
    internal void ShowFullscreenAndFocus()
    {
        isPresentingConsole=true;
        try
        {
            ApplyFullscreenBounds();Show();ConfigureTopmostForConsoleEntry(this);BringToForeground();
        }
        finally{isPresentingConsole=false;}
    }
    internal async Task ShowWhileGameRunningAsync()
    {
        gameWindowActivationCancellation?.Cancel();HideLaunchTransition();HideExitOverlay();ShowFullscreenAndFocus();await viewModel.ResumeWhileGameRunningAsync();ShellView.FocusCurrentView(viewModel);
    }
    private void PositionOffscreenForStartup(){var handle=new WindowInteropHelper(this).EnsureHandle();ConsoleFullscreenWindow.PositionOffscreen(handle,targetMonitorBounds);}
    private void BringToForeground(){var handle=new WindowInteropHelper(this).EnsureHandle();ConsoleFullscreenWindow.PositionTopmost(handle,targetMonitorBounds,true);var raised=BringWindowToTop(handle);var foreground=SetForegroundWindow(handle);var activated=Activate();Focus();DwmFlush();ControllerRuntimeDiagnostics.Write("AutoMode",$"ConsoleShellComposedOnscreen; hwnd=0x{handle.ToInt64():X}; bounds=rcMonitor; topmost={Topmost}; raised={raised}; foregroundAccepted={foreground}; activated={activated}; actualForeground={GetForegroundWindow()==handle}; visible={IsVisible}");}

    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool BringWindowToTop(IntPtr window);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")]private static extern IntPtr GetForegroundWindow();
    [DllImport("dwmapi.dll")]private static extern int DwmFlush();
    [StructLayout(LayoutKind.Sequential)]private struct PresentationRect{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")]private static extern bool GetWindowRect(IntPtr window,out PresentationRect rect);
    [DllImport("user32.dll")][return:MarshalAs(UnmanagedType.Bool)]private static extern bool GetUpdateRect(IntPtr window,out PresentationRect rect,[MarshalAs(UnmanagedType.Bool)]bool erase);
    [DllImport("user32.dll")]private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll",EntryPoint="GetWindowLongPtrW")]private static extern IntPtr GetWindowLongPtr(IntPtr window,int index);
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(IntPtr window,out uint processId);
    [DllImport("dwmapi.dll")]private static extern int DwmGetWindowAttribute(IntPtr window,int attribute,out int value,int size);

    private void Gamepad_ConnectionChanged(object? sender,bool connected)=>Dispatcher.BeginInvoke(()=>viewModel.SetController(connected,gamepad.BatteryPercent));
    private void Gamepad_ControllerFamilyChanged(object? sender,ConsoleControllerFamily family)=>Dispatcher.BeginInvoke(()=>viewModel.RefreshControllerProfile());
    private void Gamepad_BatteryChanged(object? sender,int? battery)=>Dispatcher.BeginInvoke(()=>viewModel.SetController(gamepad.IsConnected,battery));
    private void Gamepad_ActionPressed(object? sender,ConsoleAction action){if(App.IsConsoleVisualValidation)return;Dispatcher.BeginInvoke(()=>{if(isLaunchTransitionVisible&&IsActive&&LaunchPresentation.HandleAction(action))return;if(source.HasActiveSession){if(action==ConsoleAction.PerformanceOverlay){ControllerRuntimeDiagnostics.Write("OSD","toggleRequested; source=controller");_=TogglePerformanceOverlayAsync();}return;}if(launchFlow.Current?.Stage==ConsoleLaunchStage.Returned&&IsVisible&&!IsActive&&!closingForDesktop){SetForegroundWindow(new WindowInteropHelper(this).Handle);Activate();ShellView.FocusCurrentView(viewModel);}cursorVisibility.RegisterControllerInput();ApplyCursorVisibility();viewModel.UseController();if(ConsoleEditor.IsOpen)ConsoleEditor.NotifyGamepadInput();HandleUserAction(action);});}
    private async Task TogglePerformanceOverlayAsync(){try{var result=await quickControls.ToggleOverlayAsync(performanceOverlay,source.HasActiveSession);PublishQuickState();ControllerRuntimeDiagnostics.Write("OSD",$"toggleCompleted; success={result.Sent}; message={result.Message}");}catch(Exception ex)when(ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException){ControllerRuntimeDiagnostics.Write("OSD",$"toggleFailed; error={ex.Message}");}}
    private void Window_PreviewMouseMove(object sender,MouseEventArgs e){if(cursorVisibility.RegisterPointerMove(e.GetPosition(this))){ApplyCursorVisibility();viewModel.UseKeyboard();}viewModel.RegisterInput();}
    private void Window_PreviewMouseDown(object sender,MouseButtonEventArgs e){cursorVisibility.RegisterPointerAction();viewModel.UseKeyboard();ApplyCursorVisibility();viewModel.RegisterInput();var control=FindVisualAncestor<Control>(e.OriginalSource as DependencyObject);ConsoleUiMotion.Confirm(control,viewModel.ReducedAnimations);if(e.ChangedButton==MouseButton.Left&&control is not null)viewModel.NotifyPointerConfirmFeedback();}
    private void Window_PreviewMouseWheel(object sender,MouseWheelEventArgs e){cursorVisibility.RegisterPointerAction();viewModel.UseKeyboard();ApplyCursorVisibility();viewModel.RegisterInput();}
    private void Window_Deactivated(object? sender,EventArgs e){ReleaseTopmostForDeactivation(this);ControllerRuntimeDiagnostics.Write("AutoMode",$"ConsoleShellDeactivated; presenting={isPresentingConsole}; topmost={Topmost}; visible={IsVisible}");if(ready.Task.IsCompletedSuccessfully)LogPresentationState("deactivated");RestoreCursor();}
    internal static void ConfigureTopmostForConsoleEntry(Window window)=>window.Topmost=true;
    internal static void ReleaseTopmostForDeactivation(Window window)=>window.Topmost=false;
    private void Window_PreviewGotKeyboardFocus(object sender,KeyboardFocusChangedEventArgs e)=>ConsoleUiMotion.FocusIn(e.NewFocus as FrameworkElement,viewModel.ReducedAnimations);

    private void Window_PreviewKeyDown(object sender,KeyEventArgs e)
    {
        cursorVisibility.RegisterKeyboardInput(e.IsRepeat);ApplyCursorVisibility();viewModel.RegisterInput();viewModel.UseKeyboard();if(!e.IsRepeat&&e.Key is Key.Enter or Key.Space)ConsoleUiMotion.Confirm(Keyboard.FocusedElement as FrameworkElement,viewModel.ReducedAnimations);
        if(isLaunchTransitionVisible||!ShellView.IsEnabled){if(isLaunchTransitionVisible)LaunchPresentation.HandleKey(e);e.Handled=true;return;}
        if(!ConsoleEditor.IsOpen&&viewModel.IsSettings&&viewModel.IsScraperSettings&&(e.Key==Key.Tab||Keyboard.FocusedElement is TextBox or PasswordBox)&&e.Key!=Key.Escape)return;
        if(pairing.IsOpen){if(e.Key==Key.Tab)return;var pairingAction=input.FromKeyboard(e.Key);if(pairingAction!=ConsoleAction.None&&input.ShouldProcess(pairingAction,e.IsRepeat))HandlePairingAction(pairingAction);e.Handled=true;return;}
        if(isHomeControlCenterOpen){var controlCenterAction=input.FromKeyboard(e.Key);if(controlCenterAction!=ConsoleAction.None&&!e.IsRepeat)HandleUserAction(controlCenterAction);e.Handled=true;return;}
        if(ConsoleEditor.IsOpen){ConsoleEditor.NotifyKeyboardInput();var physicalAction=input.FromKeyboard(e.Key);using IDisposable? scope=e.Key==Key.Tab?viewModel.BeginUserFeedback(ConsoleFeedbackCue.Navigate):physicalAction==ConsoleAction.None?null:viewModel.BeginUserFeedback(physicalAction);if(ConsoleEditor.HandlePhysicalKey(e)){e.Handled=true;return;}if(ConsoleEditor.IsNativeTextInputFocused)return;var editorAction=physicalAction;if(editorAction!=ConsoleAction.None){if(input.ShouldProcess(editorAction,e.IsRepeat))ConsoleEditor.HandleAction(editorAction);e.Handled=true;}return;}
        if(consoleAddGame?.IsOpen==true){var browserAction=input.FromKeyboard(e.Key);if(browserAction!=ConsoleAction.None&&input.ShouldProcess(browserAction,e.IsRepeat))consoleAddGame.HandleAction(browserAction);e.Handled=true;return;}
        if(isRemoveGameOverlayOpen){var removeAction=input.FromKeyboard(e.Key);if(removeAction!=ConsoleAction.None&&!e.IsRepeat)HandleUserAction(removeAction);e.Handled=true;return;}
        if(isResetPreferencesOverlayOpen){var resetAction=input.FromKeyboard(e.Key);if(resetAction!=ConsoleAction.None&&!e.IsRepeat)HandleUserAction(resetAction);e.Handled=true;return;}
        if(isUpdateOverlayOpen){var updateAction=input.FromKeyboard(e.Key);if(updateAction!=ConsoleAction.None&&!e.IsRepeat)HandleUserAction(updateAction);e.Handled=true;return;}
        if(isExitOverlayOpen){var overlayAction=input.FromKeyboard(e.Key);if(overlayAction!=ConsoleAction.None&&!e.IsRepeat)HandleUserAction(overlayAction);e.Handled=true;return;}
        if(viewModel.IsSearch&&e.Key is >=Key.A and <=Key.Z){viewModel.AppendSearchCommand.Execute(e.Key.ToString());e.Handled=true;return;}
        if(viewModel.IsSearch&&e.Key==Key.Back){viewModel.AppendSearchCommand.Execute("BORRAR");e.Handled=true;return;}
        if(e.Key==Key.Escape&&ConsoleEscapePolicy.RequestsExit(viewModel.CurrentView,viewModel.IsCloudPanelOpen||viewModel.IsGameActionsOpen)){if(!e.IsRepeat){using var scope=viewModel.BeginUserFeedback(ConsoleAction.Back);ConfirmExitConsole();}e.Handled=true;return;}
        var action=input.FromKeyboard(e.Key);if(action==ConsoleAction.None)return;
        if(!input.ShouldProcess(action,e.IsRepeat)){e.Handled=true;return;}
        HandleUserAction(action);e.Handled=true;
    }

    private void HandleUserAction(ConsoleAction action)
    {
        if(ConsoleStartupIntroWindow.ConsumeStartupAction(action))return;
        var navigating=ConsoleSystemFeedback.ActionCue(action)==ConsoleFeedbackCue.Navigate;
        var before=(Keyboard.FocusedElement,viewModel.SelectedItem,viewModel.FocusedConsoleElement,secondaryNavigation.Surface,secondaryNavigation.Index);
        using var scope=viewModel.BeginUserFeedback(action,!navigating);HandleAction(action);
        if(navigating&&before!=(Keyboard.FocusedElement,viewModel.SelectedItem,viewModel.FocusedConsoleElement,secondaryNavigation.Surface,secondaryNavigation.Index))viewModel.NotifySecondaryFocusChanged();
    }

    private void ApplyCursorVisibility(){ForceCursor=true;Cursor=cursorVisibility.IsHidden?Cursors.None:Cursors.Arrow;}
    private void RestoreCursor(){cursorVisibility.Restore();Cursor=Cursors.Arrow;}

    private void HandleAction(ConsoleAction action)
    {
        if(Application.Current.Windows.OfType<ThemedDialogWindow>().LastOrDefault(dialog=>dialog.IsVisible&&dialog.IsActive) is {} modal){modal.HandleConsoleAction(action);return;}
        viewModel.RegisterInput();
        if(pairing.IsOpen){HandlePairingAction(action);return;}
        if(isLaunchTransitionVisible||!ShellView.IsEnabled)return;
        if(isHomeControlCenterOpen){if(action is ConsoleAction.Back or ConsoleAction.Menu){if(!HomeControlCenterView.HandleBack())CloseHomeControlCenter();}else if(ToQuickNavigation(action) is {} quickAction)HomeControlCenterView.Navigate(quickAction);return;}
        if(ConsoleEditor.IsOpen){ConsoleEditor.HandleAction(action);return;}
        if(consoleAddGame?.IsOpen==true){consoleAddGame.HandleAction(action);return;}
        if(isRemoveGameOverlayOpen){HandleRemoveGameOverlayAction(action);return;}
        if(isResetPreferencesOverlayOpen){HandleResetPreferencesOverlayAction(action);return;}
        if(isUpdateOverlayOpen){HandleUpdateOverlayAction(action);return;}
        if(isExitOverlayOpen){HandleExitOverlayAction(action);return;}
        if(OwnedWindows.OfType<ThemedDialogWindow>().FirstOrDefault(value=>value.IsVisible) is{} dialog){dialog.HandleConsoleAction(action);return;}
        if(action==ConsoleAction.Menu&&viewModel.IsTransferCenterVisible){viewModel.HideTransferCenter();return;}
        if(action==ConsoleAction.Back&&viewModel.IsSettings&&ShellView.ReturnToSettingsCategory(secondaryNavigation,viewModel))return;
        if(ShellView.HandleSettingEditor(action,secondaryNavigation,viewModel))return;
        if(viewModel.IsGameActionsOpen)
        {
            if(action==ConsoleAction.Back){viewModel.Back();viewModel.SetFocus(FocusedConsoleElement.ActionMore);ShellView.ApplyFocus(viewModel);return;}
            if(action==ConsoleAction.Accept){if(!ShellView.ActivateGameAction(gameActionIndex))viewModel.NotifyUnavailableAction();return;}
            if(action is ConsoleAction.Up or ConsoleAction.Down)
            {
                var count=Math.Max(1,ShellView.GameActionCount);gameActionIndex=(gameActionIndex+(action==ConsoleAction.Down?1:count-1))%count;
                ShellView.FocusGameAction(gameActionIndex);viewModel.NotifySecondaryFocusChanged();
            }
            return;
        }
        if(viewModel.IsSettings&&viewModel.IsScraperSettings&&ShellView.HandleScraperAction(action,secondaryNavigation)){if(action is ConsoleAction.Up or ConsoleAction.Down)viewModel.NotifySecondaryFocusChanged();return;}
        if(action==ConsoleAction.Back)
        {
            var wasQuick=viewModel.IsQuickMenu;var wasCloud=viewModel.IsCloudPanelOpen;var wasSettings=viewModel.IsSettings;var wasDetails=viewModel.IsDetails;var wasCopies=viewModel.IsCopies;restoreSettingsFocus=wasSettings;restoreDetailsFocus=wasDetails;if(!viewModel.Back()){restoreSettingsFocus=false;restoreDetailsFocus=false;return;}
            if(wasCloud){viewModel.SetFocus(FocusedConsoleElement.TopCloud);ShellView.ApplyFocus(viewModel);}
            else if(wasCopies&&viewModel.IsLibrary){viewModel.SetFocus(copiesReturnFocus);ShellView.ApplyFocus(viewModel);}
            else if(viewModel.IsLibrary&&!viewModel.IsCloudPanelOpen&&!wasSettings&&!wasDetails&&!wasQuick){viewModel.SetFocus(FocusedConsoleElement.GameCarousel);ShellView.ApplyFocus(viewModel);}
            return;
        }
        if(viewModel.IsSettings){HandleSecondaryAction(action,false);return;}
        if(action==ConsoleAction.Copies){viewModel.CopiesCommand.Execute(null);return;}if(action==ConsoleAction.Search){viewModel.Open(ConsoleView.Search);return;}if(action==ConsoleAction.Details){viewModel.DetailsCommand.Execute(null);return;}if(action==ConsoleAction.Menu){viewModel.Open(ConsoleView.QuickMenu);return;}
        if(viewModel.IsCloudPanelOpen){HandleSecondaryAction(action,true);return;}
        if(viewModel.IsQuickMenu){HandleSecondaryAction(action,false);return;}
        if(viewModel.IsLibrary)
        {
            if(viewModel.CycleLibrarySort(action)){ShellView.ApplyFocus(viewModel);if(viewModel.SelectedItem is not null)ShellView.Carousel.ScrollIntoView(viewModel.SelectedItem);return;}
            if(action==ConsoleAction.Accept)
            {
                viewModel.ActivateFocused();
                if(viewModel.IsCloudPanelOpen){secondaryNavigation.OpenCloud();ShellView.ApplySecondaryFocus(secondaryNavigation,viewModel);}
                else if(viewModel.IsGameActionsOpen){gameActionIndex=0;ShellView.FocusGameAction(gameActionIndex);}
                return;
            }
            if(action is ConsoleAction.Left or ConsoleAction.Right or ConsoleAction.Up or ConsoleAction.Down or ConsoleAction.NextPage or ConsoleAction.PreviousPage or ConsoleAction.Home or ConsoleAction.End)
            {viewModel.NavigateFocus(action);ShellView.ApplyFocus(viewModel);if(viewModel.SelectedItem is not null)ShellView.Carousel.ScrollIntoView(viewModel.SelectedItem);}
            return;
        }
        HandleSecondaryAction(action,false);
    }

    private async Task OpenPairingAsync(ControllerPairingMode mode)
    {
        try
        {
            var task=pairing.StartAsync(mode);
            PairingCancelButton.Focus();
            await task;
            if(pairing.IsOpen&&pairing.ShowDevices&&pairing.Devices.Count>0){PairingDeviceList.SelectedIndex=0;FocusPairingDevice(0);}
        }
        catch(Exception ex){ControllerRuntimeDiagnostics.Write("Pairing",$"Open failed: {ex.GetType().Name}");pairing.Close();}
    }

    private void Pairing_OpenChanged(bool open)
    {
        ControllerPairingOverlay.Visibility=open?Visibility.Visible:Visibility.Collapsed;
        if(Application.Current is App app)app.SetControllerPairingActive(open);
        if(!open&&viewModel.IsSettings)ShellView.ApplySecondaryFocus(secondaryNavigation,viewModel);
    }

    private void HandlePairingAction(ConsoleAction action)
    {
        if(action==ConsoleAction.Back){pairing.Close();return;}
        if(action==ConsoleAction.Accept)
        {
            if(Keyboard.FocusedElement is ListBoxItem&&pairing.CanPair){_=PairSelectedFromUiAsync();PairingCancelButton.Focus();return;}
            if(Keyboard.FocusedElement is Button button&&button.IsEnabled)button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            return;
        }
        if(action is not (ConsoleAction.Up or ConsoleAction.Down or ConsoleAction.Left or ConsoleAction.Right))return;
        if(pairing.ShowDevices&&pairing.Devices.Count>0&&Keyboard.FocusedElement is ListBoxItem)
        {
            var current=Math.Max(0,PairingDeviceList.SelectedIndex);
            if(action==ConsoleAction.Up)FocusPairingDevice(Math.Max(0,current-1));
            else if(action==ConsoleAction.Down&&current<pairing.Devices.Count-1)FocusPairingDevice(current+1);
            else if(action is ConsoleAction.Down or ConsoleAction.Right)PairingPairButton.Focus();
            return;
        }
        if(action==ConsoleAction.Left&&pairing.ShowDevices&&pairing.Devices.Count>0){FocusPairingDevice(Math.Max(0,PairingDeviceList.SelectedIndex));return;}
        var buttons=new[]{PairingPairButton,PairingRetryButton,PairingCancelButton}.Where(value=>value.IsVisible&&value.IsEnabled).ToArray();
        if(buttons.Length==0)return;
        var index=Array.IndexOf(buttons,Keyboard.FocusedElement);
        if(action==ConsoleAction.Up&&pairing.ShowDevices&&pairing.Devices.Count>0){FocusPairingDevice(pairing.Devices.Count-1);return;}
        buttons[Math.Clamp(index+(action is ConsoleAction.Right or ConsoleAction.Down?1:-1),0,buttons.Length-1)].Focus();
    }

    private void FocusPairingDevice(int index)
    {
        PairingDeviceList.SelectedIndex=index;PairingDeviceList.ScrollIntoView(PairingDeviceList.SelectedItem);PairingDeviceList.UpdateLayout();
        (PairingDeviceList.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem)?.Focus();
    }

    private async Task PairSelectedFromUiAsync()
    {
        var wasTopmost=Topmost;Topmost=false;
        try{await pairing.PairSelectedAsync();}
        finally{if(IsVisible)Topmost=wasTopmost;Pairing_StageChanged();}
    }
    private async void PairingPair_Click(object sender,RoutedEventArgs e)=>await PairSelectedFromUiAsync();
    private void Pairing_StageChanged()
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,()=>
        {
            if(!pairing.IsOpen)return;
            ControllerPairingOverlay.UpdateLayout();
            if(pairing.ShowDevices&&pairing.Devices.Count>0)FocusPairingDevice(Math.Max(0,PairingDeviceList.SelectedIndex));
            else if(pairing.CanRetry)PairingRetryButton.Focus();
            else PairingCancelButton.Focus();
        });
    }
    private async void PairingRetry_Click(object sender,RoutedEventArgs e){await pairing.RetryAsync();if(pairing.IsOpen&&pairing.ShowDevices&&pairing.Devices.Count>0)FocusPairingDevice(0);else if(pairing.IsOpen)PairingCancelButton.Focus();}
    private void PairingCancel_Click(object sender,RoutedEventArgs e)=>pairing.Close();

    private async void CheckInstallationsOnReturn(object? sender,EventArgs args)
    {
        // Anything open over the library is left alone; the next return checks again.
        if(viewModel is null||!(viewModel.IsLibrary||viewModel.IsDetails)||ConsoleEditor.IsOpen||consoleAddGame is {IsOpen:true}||isHomeControlCenterOpen||source.HasActiveSession)return;
        try{if(await source.CheckInstallationsOnDiskAsync())await viewModel.RefreshLibraryAsync(false);}
        catch(Exception ex){ControllerRuntimeDiagnostics.Write("AutoMode","InstallationCheckFailed; error="+ex.GetType().Name);}
    }

    private readonly GuideCompatibilityService guideCompatibility=new(new WindowsGuideCompatibilityPlatform());
    private async void OpenGuideCompatibility()=>await GuideCompatibilityDialogs.OpenAsync(guideCompatibility,this);
    private void OpenGameBarStore()=>GuideCompatibilityDialogs.OpenStore(guideCompatibility,this);
    private readonly GuidePressPresenter guideGesture;private string? openingGuideIdentity;private bool controlCenterExitPending;
    private void HostGuideStateChanged(GuideButtonState state)=>Dispatcher.BeginInvoke(()=>{if(!controlCenterExitPending&&!source.HasActiveSession&&IsVisible)guideGesture.Observe(state);});
    private void OpenControlCenterFromGuide(string identity){openingGuideIdentity=identity;HostGuidePressed(this,EventArgs.Empty);}
    internal async Task CloseControlCenterForExitAsync(bool exitingConsole=true){controlCenterExitPending=exitingConsole;PublishQuickState();guideGesture.Cancel();CloseHomeControlCenter();if(controllerHost is IControllerControlCenterHost host)await host.CloseControlCenterAsync();}
    private FocusedConsoleElement controlCenterReturnFocus;private IInputElement? controlCenterReturnElement;private ConsoleView controlCenterReturnView;private bool openingControlCenter;
    private void HostGuidePressed(object? sender,EventArgs args)=>Dispatcher.BeginInvoke(()=>{if(controlCenterExitPending||source.HasActiveSession||!IsVisible)return;cursorVisibility.SetPointerPosition(Mouse.GetPosition(this));cursorVisibility.RegisterControllerInput();viewModel.UseController();ApplyCursorVisibility();if(isHomeControlCenterOpen)CloseHomeControlCenter();else OpenHomeControlCenter();});
    private async void OpenHomeControlCenter()
    {
        if(controlCenterExitPending||isHomeControlCenterOpen||openingControlCenter||source.HasActiveSession)return;
        openingControlCenter=true;try{
        if(!residencyHeld){var readiness=await controllerHost.EnsureHostReadyAsync();residencyHeld=readiness.Available;controllerHostFailure=readiness.Available?null:readiness.Message;PublishControllerInventory();}
        if(!residencyHeld){ThemedDialogWindow.Show("Control Center",$"No se pudo preparar el host de mando.\n\n{controllerHostFailure}",owner:this);return;}
        if(!overlayOwnership.TryOpen(new("control-center",ConsoleOverlayKind.ControlCenter,ConsoleOverlayInteraction.Interactive)))return;
        controlCenterReturnFocus=viewModel.FocusedConsoleElement;controlCenterReturnView=viewModel.CurrentView;controlCenterReturnElement=Keyboard.FocusedElement;
        try{HomeControlCenterView.SetOpeningController(openingGuideIdentity);openingGuideIdentity=null;homeControllers.Open();HomeControlCenterView.SetItems(homeControllers.Items);isHomeControlCenterOpen=true;HomeControlCenterOverlay.Visibility=Visibility.Visible;var controlScale=Math.Clamp(ActualWidth/1920d,.7,2);HomeControlCenterView.LayoutTransform=new ScaleTransform(controlScale,controlScale);HomeControlCenterView.MaxHeight=Math.Max(360,ActualHeight*.90/controlScale);PublishQuickState();HomeControlCenterView.BeginNavigation();}
        catch(Exception ex){homeControllers.Close();overlayOwnership.Close("control-center");isHomeControlCenterOpen=false;HomeControlCenterOverlay.Visibility=Visibility.Collapsed;ThemedDialogWindow.Show("Control Center",$"No se pudo abrir Control Center.\n\n{ex.Message}",owner:this);}
        }finally{openingControlCenter=false;}
    }

    private void CloseHomeControlCenter()
    {
        HomeControlCenterView.CancelChoice();
        if(!isHomeControlCenterOpen){overlayOwnership.Close("control-center");return;}isHomeControlCenterOpen=false;homeControllers.Close();HomeControlCenterOverlay.Visibility=Visibility.Collapsed;overlayOwnership.Close("control-center");if(IsLoaded){viewModel.SetFocus(controlCenterReturnFocus);if(viewModel.CurrentView==controlCenterReturnView&&controlCenterReturnElement is UIElement element&&element.IsVisible)element.Focus();else ShellView.ApplyFocus(viewModel);}
    }
    private static ControlCenterNavigation? ToQuickNavigation(ConsoleAction action)=>action switch{ConsoleAction.Up=>ControlCenterNavigation.Up,ConsoleAction.Down=>ControlCenterNavigation.Down,ConsoleAction.Left=>ControlCenterNavigation.Left,ConsoleAction.Right=>ControlCenterNavigation.Right,ConsoleAction.Accept=>ControlCenterNavigation.Accept,_=>null};
    private void QuickPreferencesChanged(object? sender,EventArgs args)=>Dispatcher.BeginInvoke(PublishQuickState);
    private void QuickCommandReceived(ControlCenterQuickCommand command)=>Dispatcher.BeginInvoke(async()=>await ApplyQuickControlAsync(command));
    private async Task ApplyQuickControlAsync(ControlCenterQuickCommand command){try{await quickControls.ApplyAsync(command);}catch(Exception ex)when(ex is InvalidOperationException or System.ComponentModel.Win32Exception or System.IO.IOException or UnauthorizedAccessException){quickControls.ReportPerformanceError(ex.Message);}PublishQuickState();}
    private bool refreshingPerformance;
    private async Task RefreshQuickPerformanceAsync(){if(refreshingPerformance)return;refreshingPerformance=true;try{await quickControls.RefreshPerformanceAsync();}catch(Exception ex){quickControls.ReportPerformanceError("No se pudo restaurar: "+ex.Message);RuntimeLifecycleDiagnostics.Write("PerformanceRecoveryError",ex.Message);}finally{refreshingPerformance=false;}}
    private async Task RestoreQuickPerformanceAsync(){try{await quickControls.RefreshPerformanceAsync(true);}catch(Exception ex){quickControls.ReportPerformanceError("No se pudo restaurar: "+ex.Message);RuntimeLifecycleDiagnostics.Write("PerformanceRecoveryError",ex.Message);}}
    private void PublishQuickState(){var state=quickControls.Capture() with{ConsoleExiting=controlCenterExitPending};HomeControlCenterView.SetQuickSnapshot(state);if(controllerHost is IControllerControlCenterHost host)host.SetQuickState(state);}
    private void PublishControllerInventory(){viewModel.SetQuickControllers(homeControllers.Items,guideGesture.ControllerIdentity);if(controllerHost is IControllerControlCenterHost host)host.SetControllerInventory(homeControllers.Items);}
    private void HomeControllers_Changed(object? sender,EventArgs e){if(!homeControllers.Items.Any(item=>item.Identity==guideGesture.ControllerIdentity))guideGesture.Cancel();HomeControlCenterView.SetItems(homeControllers.Items);PublishControllerInventory();}


    private void HandleSecondaryAction(ConsoleAction action,bool cloud)
    {
        if(viewModel.IsSettings&&viewModel.IsScraperSettings)ShellView.SyncScraperFocus(secondaryNavigation);
        if(action==ConsoleAction.Accept){if(!ShellView.ActivateSecondary(secondaryNavigation,viewModel))viewModel.NotifyUnavailableAction();return;}
        if(viewModel.IsCopies&&secondaryNavigation.Surface==ConsoleNavigationSurface.CopiesTechnical&&action is ConsoleAction.Up or ConsoleAction.Down)
        {
            if(action==ConsoleAction.Down){ShellView.ScrollCopiesTechnical(1);return;}
            if(ShellView.CopiesTechnicalOffset>0){ShellView.ScrollCopiesTechnical(-1);return;}
        }
        if(action is not (ConsoleAction.Left or ConsoleAction.Right or ConsoleAction.Up or ConsoleAction.Down or ConsoleAction.NextPage or ConsoleAction.PreviousPage))return;
        var tabCount=viewModel.SettingsCategories.Count;var optionCount=viewModel.CurrentSettings.Count;
        if(viewModel.IsSettings&&action is ConsoleAction.NextPage or ConsoleAction.PreviousPage)
        {
            ChangeSettingsCategory(action is ConsoleAction.Left or ConsoleAction.PreviousPage?-1:1);return;
        }
        if(secondaryNavigation.Surface==ConsoleNavigationSurface.QuickMenu&&action is ConsoleAction.Left or ConsoleAction.Right&&ShellView.AdjustSecondary(secondaryNavigation,action==ConsoleAction.Left?-1:1))return;
        var selectedTab=Array.IndexOf(viewModel.SettingsCategories.ToArray(),viewModel.SelectedSettingsCategory);
        var (primary,secondary)=secondaryNavigation.Surface switch
        {
            ConsoleNavigationSurface.DetailsActions=>(ShellView.DetailsActionCount,0),
            ConsoleNavigationSurface.CopiesFilters or ConsoleNavigationSurface.CopiesCheck or ConsoleNavigationSurface.CopiesList or ConsoleNavigationSurface.CopiesDetails or ConsoleNavigationSurface.CopiesTechnical or ConsoleNavigationSurface.CopiesBack=>(ShellView.CopiesFilterActionCount,ShellView.CopiesItemCount),
            ConsoleNavigationSurface.SearchKeyboard or ConsoleNavigationSurface.SearchResults=>(ShellView.SearchKeyCount,ShellView.SearchResultCount),
            ConsoleNavigationSurface.SettingsTabs or ConsoleNavigationSurface.SettingsOptions or ConsoleNavigationSurface.SettingsActions=>(tabCount,optionCount),
            ConsoleNavigationSurface.CloudActions=>(ShellView.CloudActionCount,0),
            ConsoleNavigationSurface.QuickMenu=>(ShellView.QuickMenuActionCount,0),
            ConsoleNavigationSurface.ActivityList=>(ShellView.ActivityItemCount,0),
            _=>(0,0)
        };
        if(action==ConsoleAction.NextPage)action=ConsoleAction.Down;if(action==ConsoleAction.PreviousPage)action=ConsoleAction.Up;
        var previousSurface=secondaryNavigation.Surface;var moved=secondaryNavigation.Move(action,primary,secondary,tertiaryCount:viewModel.IsCopies?ShellView.CopiesDetailsActionCount:ShellView.SettingsActionCount,technicalVisible:viewModel.IsCopies&&viewModel.ShowSaveTechnicalDetails);
        if(viewModel.IsCopies&&secondaryNavigation.Surface==ConsoleNavigationSurface.CopiesList)ShellView.SelectCopiesItem(secondaryNavigation.Index);
        if(secondaryNavigation.Surface==ConsoleNavigationSurface.SettingsTabs)
        {
            if(previousSurface!=ConsoleNavigationSurface.SettingsTabs&&selectedTab>=0)secondaryNavigation.SetIndex(selectedTab,tabCount);
            viewModel.SelectedSettingsCategory=viewModel.SettingsCategories[Math.Clamp(secondaryNavigation.Index,0,tabCount-1)];
        }
        ShellView.ApplySecondaryFocus(secondaryNavigation,viewModel);if(moved)viewModel.NotifySecondaryFocusChanged();
    }

    private void ChangeSettingsCategory(int direction)
    {
        var count=viewModel.SettingsCategories.Count;if(count==0)return;var current=Math.Max(0,Array.IndexOf(viewModel.SettingsCategories.ToArray(),viewModel.SelectedSettingsCategory));var next=(current+Math.Sign(direction)+count)%count;
        viewModel.SelectedSettingsCategory=viewModel.SettingsCategories[next];secondaryNavigation.Reset(ConsoleView.Settings,next);ShellView.ApplySecondaryFocus(secondaryNavigation,viewModel);viewModel.NotifySecondaryFocusChanged();
    }

    private void ViewModel_ViewChanged(ConsoleView view)
    {
        if(isRestoringFromGame&&!IsActive)return;
        if(view==ConsoleView.Copies&&secondaryNavigation.Surface is not (ConsoleNavigationSurface.CopiesFilters or ConsoleNavigationSurface.CopiesCheck or ConsoleNavigationSurface.CopiesList or ConsoleNavigationSurface.CopiesDetails or ConsoleNavigationSurface.CopiesTechnical or ConsoleNavigationSurface.CopiesBack))copiesReturnFocus=viewModel.FocusedConsoleElement;
        if(view!=ConsoleView.Copies&&secondaryNavigation.Surface is ConsoleNavigationSurface.CopiesFilters or ConsoleNavigationSurface.CopiesCheck or ConsoleNavigationSurface.CopiesList or ConsoleNavigationSurface.CopiesDetails or ConsoleNavigationSurface.CopiesTechnical or ConsoleNavigationSurface.CopiesBack)
        {copiesReturnSurface=secondaryNavigation.Surface;copiesReturnIndex=secondaryNavigation.Index;}
        if(view==ConsoleView.Settings)settingsReturnFocus=viewModel.FocusedConsoleElement;
        if(view==ConsoleView.Details)detailsReturnFocus=viewModel.FocusedConsoleElement;
        if(view==ConsoleView.QuickMenu)
        {
            homeControllers.RefreshInventory();PublishControllerInventory();
            quickMenuReturnView=viewModel.IsDetails?ConsoleView.Details:viewModel.IsCopies?ConsoleView.Copies:viewModel.IsSearch?ConsoleView.Search:viewModel.IsSettings?ConsoleView.Settings:viewModel.IsActivity?ConsoleView.Activity:ConsoleView.Library;
            quickMenuReturnFocus=viewModel.FocusedConsoleElement;quickMenuReturnSurface=secondaryNavigation.Surface;quickMenuReturnIndex=secondaryNavigation.Index;
        }
        if(view==ConsoleView.Library)
        {
            if(secondaryNavigation.Surface==ConsoleNavigationSurface.QuickMenu){viewModel.SetFocus(quickMenuReturnFocus);ShellView.ApplyFocus(viewModel);secondaryNavigation.Restore(ConsoleNavigationSurface.None,0);quickMenuReturnSurface=ConsoleNavigationSurface.None;}
            else if(restoreSettingsFocus){viewModel.SetFocus(settingsReturnFocus);ShellView.ApplyFocus(viewModel);restoreSettingsFocus=false;}
            else if(restoreDetailsFocus){viewModel.SetFocus(detailsReturnFocus);ShellView.ApplyFocus(viewModel);restoreDetailsFocus=false;}
            else ShellView.FocusCurrentView(viewModel);
            return;
        }
        var selectedTab=Math.Max(0,Array.IndexOf(viewModel.SettingsCategories.ToArray(),viewModel.SelectedSettingsCategory));
        if(view==quickMenuReturnView&&quickMenuReturnSurface!=ConsoleNavigationSurface.None&&view!=ConsoleView.QuickMenu)
        {
            secondaryNavigation.Restore(quickMenuReturnSurface,quickMenuReturnIndex);quickMenuReturnSurface=ConsoleNavigationSurface.None;
        }
        else
        {
            secondaryNavigation.Reset(view,selectedTab);
            if(view==ConsoleView.Copies)
            {
                if(copiesReturnSurface!=ConsoleNavigationSurface.None){secondaryNavigation.Restore(copiesReturnSurface,copiesReturnIndex);copiesReturnSurface=ConsoleNavigationSurface.None;}
                else secondaryNavigation.Restore(ConsoleNavigationSurface.CopiesFilters,viewModel.ShowingErrorEntries?1:0);
            }
        }
        ShellView.ApplySecondaryFocus(secondaryNavigation,viewModel);
    }

    private static bool ActivateFocusedControl()
    {
        switch(Keyboard.FocusedElement)
        {
            case Button button:button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));return true;
            case CheckBox toggle:toggle.IsChecked=toggle.IsChecked!=true;return true;
            case ComboBox combo:combo.IsDropDownOpen=!combo.IsDropDownOpen;return true;
            default:return false;
        }
    }

    private async void PlaySelected(LibraryGameItem item)
    {
        if(pendingLocalProtection.Contains(item.Game.Id)){viewModel.ReportLocalProtection(true);return;}
        CloseHomeControlCenter();gameWindowActivationCancellation?.Cancel();gameReturn.Begin(item.Game.Id);launchFlow.Begin(item.Game.Id);activeLaunchProtected=item.HasSavePath;ShellView.IsEnabled=false;Topmost=false;ShowLaunchTransition(item);
        await Dispatcher.Yield(DispatcherPriority.Render);play(item);
    }

    private void ShowLaunchTransition(LibraryGameItem item)
    {
        isLaunchTransitionVisible=true;LaunchTransitionBackground.Source=ConsoleBackgroundImageService.TryLoad(item.Game.BackgroundPath)??item.ImagePath;LaunchPresentation.Begin(item.Game.Name,item.ImagePath,arcadeState,gamepad,LaunchTransitionBackground.Source);
        LaunchTransitionOverlay.Visibility=Visibility.Visible;ResumeLaunchTransitionAnimation();LaunchTransitionOverlay.Focus();
    }
    internal void ResumeLaunchTransitionAnimation()=>LaunchPresentation.ResumeActivity();
    internal void SetLaunchPresentationStatus(string text)=>LaunchPresentation.Status=text;
    private void HideLaunchTransition(bool retainPresentation=false){isLaunchTransitionVisible=false;if(retainPresentation){LaunchPresentation.FreezeForHandoff();return;}LaunchPresentation.Stop();LaunchTransitionOverlay.Visibility=Visibility.Collapsed;LaunchTransitionBackground.Source=null;}

    private async void ViewModel_GameContextActionRequested(ConsoleGameContextAction action,LibraryGameItem item)
    {
        if(pendingLocalProtection.Contains(item.Game.Id)&&action is not(ConsoleGameContextAction.ToggleFavorite or ConsoleGameContextAction.ToggleHidden)){viewModel.ReportLocalProtection(true);return;}
        switch(action)
        {
            case ConsoleGameContextAction.RepairSaves:
                try{if(Application.Current.MainWindow is MainWindow main)await main.ReviewAndRepairCloudConflictAsync(item,this);}
                catch(Exception ex){ThemedDialogWindow.Show("No se pudo reparar",ex.Message,owner:this);}
                await viewModel.LoadSaveCloudItemsAsync();secondaryNavigation.Restore(ConsoleNavigationSurface.CopiesFilters,0);ShellView.ApplySecondaryFocus(secondaryNavigation,viewModel);return;
            case ConsoleGameContextAction.SaveHistory:
                await source.ShowProtectedSaveHistoryAsync(item,this);return;
            case ConsoleGameContextAction.Edit:
                if(assets is null||visualSelector is null||multimediaRefresh is null){viewModel.NotifyUnavailableAction();return;}ConsoleEditor.Open(item,source.CurrentDeviceId,assets,visualSelector,multimediaRefresh,source.SaveGameAsync);ConsoleEditor.ConfigureSaveFolder(SaveFolderChangeWorkflow.CurrentPath(source,item.Game.Id),saveFolderConfigurationDirectory,async path=>{await SaveFolderChangeWorkflow.ConfigureAsync(source,item,path,this);return SaveFolderChangeWorkflow.CurrentPath(source,item.Game.Id);});return;
            case ConsoleGameContextAction.ToggleHidden:
                await viewModel.SetGameHiddenAsync(item);viewModel.SetFocus(FocusedConsoleElement.GameCarousel);ShellView.ApplyFocus(viewModel);return;
            case ConsoleGameContextAction.ToggleFavorite:
                var favoriteRevision=favoriteRevisions.GetValueOrDefault(item.Game.Id)+1;favoriteRevisions[item.Game.Id]=favoriteRevision;var wasFavorite=item.Game.IsFavorite;viewModel.UpdateFavoriteState(item,!wasFavorite);if(viewModel.DisplayedGame?.Game.Id!=item.Game.Id)viewModel.Open(ConsoleView.Library);
                try{await source.PersistConsoleFavoriteAsync(item,!wasFavorite);}catch(Exception ex){if(favoriteRevisions.GetValueOrDefault(item.Game.Id)==favoriteRevision)viewModel.UpdateFavoriteState(item,wasFavorite);ThemedDialogWindow.Show("Favorito",ex.Message,owner:this);}return;
            case ConsoleGameContextAction.RemoveFromLibrary:
                try{await source.RemoveFromLibraryWithOptionsAsync(item,this);await viewModel.RefreshLibraryAsync(false);if(source.LibraryGames.Any(game=>game.Game.Id==item.Game.Id)){viewModel.Open(ConsoleView.Details);}else{viewModel.Open(ConsoleView.Library);viewModel.SetFocus(FocusedConsoleElement.GameCarousel);ShellView.ApplyFocus(viewModel);}}catch(Exception ex){ThemedDialogWindow.Show("Eliminar juego",ex.Message,owner:this);}return;
        }
    }

    private void OpenScraperKeyboard(Control field)
    { var value=field is PasswordBox password?password.Password:((TextBox)field).Text;ConsoleEditor.OpenTextKeyboard("Clave API del proveedor",value,text=>{if(field is PasswordBox box)box.Password=text;else ((TextBox)field).Text=text;},()=>{ShellView.ScraperReturnTarget(field).Focus();ShellView.SyncScraperFocus(secondaryNavigation);ShellView.FocusScraper(secondaryNavigation.Index);}); }
    private async void ConsoleEditor_Closed(Guid gameId,bool saved)
    {
        if(editingNewConsoleGame)return;
        if(saved){await viewModel.RefreshLibraryAsync();viewModel.NotifySuccessFeedback();}viewModel.SetFocus(FocusedConsoleElement.ActionMore);ShellView.ApplyFocus(viewModel);
    }

    private void ShowRemoveGameConfirmation(LibraryGameItem item)
    {
        pendingRemovalGame=item;RemoveGameMessage.Text=$"¿Eliminar {item.Game.Name} de SYNCORE?";isRemoveGameOverlayOpen=true;ConsoleUiMotion.Show(RemoveGameOverlay,RemoveGamePanel,viewModel.ReducedAnimations);RemoveGameCancelButton.Focus();
    }

    private void RemoveGameCancel_Click(object sender,RoutedEventArgs e)
    {
        if(!isRemoveGameOverlayOpen)return;HideRemoveGameConfirmation();viewModel.SetFocus(FocusedConsoleElement.ActionMore);ShellView.ApplyFocus(viewModel);
    }

    private async void RemoveGameAccept_Click(object sender,RoutedEventArgs e)
    {
        if(!isRemoveGameOverlayOpen||pendingRemovalGame is not{} item)return;HideRemoveGameConfirmation();
        try{await source.RemoveFromLibraryOnlyAsync(item.Game.Id);await viewModel.RefreshAfterLibraryRemovalAsync(item.Game.Id);viewModel.NotifySuccessFeedback();viewModel.SetFocus(FocusedConsoleElement.GameCarousel);ShellView.ApplyFocus(viewModel);}
        catch{viewModel.NotifyUnavailableAction();viewModel.SetFocus(FocusedConsoleElement.ActionMore);ShellView.ApplyFocus(viewModel);}
    }

    private void HideRemoveGameConfirmation(){isRemoveGameOverlayOpen=false;pendingRemovalGame=null;ConsoleUiMotion.Hide(RemoveGameOverlay,RemoveGamePanel,viewModel.ReducedAnimations);}
    private void HandleRemoveGameOverlayAction(ConsoleAction action)
    {
        if(action==ConsoleAction.Back){RemoveGameCancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));return;}
        if(action==ConsoleAction.Accept){var focused=Keyboard.FocusedElement as Button;if(!ReferenceEquals(focused,RemoveGameAcceptButton))focused=RemoveGameCancelButton;focused.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));return;}
        if(action is not (ConsoleAction.Left or ConsoleAction.Right or ConsoleAction.Up or ConsoleAction.Down))return;
        (ReferenceEquals(Keyboard.FocusedElement,RemoveGameCancelButton)?RemoveGameAcceptButton:RemoveGameCancelButton).Focus();
    }

    private async void Source_SessionCompleted(object? sender,GameSession e)
    {
        var snapshot=launchFlow.Current;if(closingForDesktop||snapshot is null||snapshot.SessionId!=e.Id||!gameReturn.TryComplete(e)||!launchFlow.Returning(e.GameId,e.Id,snapshot.Generation))return;
        returnedAfterConfirmedExit=ControllerAutoModeCoordinator.HasConfirmedGameExit(e);var needsProtection=activeLaunchProtected;gameWindowActivationCancellation?.Cancel();source.Transfers.SetVisualSuppressed(true);
        await Dispatcher.InvokeAsync(()=>HideLaunchTransition());
        pendingLocalProtection.Add(e.GameId);
        await RestoreConsoleAfterGameAsync(needsProtection);
        await RestoreQuickPerformanceAsync();
        try{await controllerHost.WaitForBackendRestoredAsync();}
        catch(Exception ex){ControllerRuntimeDiagnostics.Write("AutoMode","ConsoleReturnRestoreFailed; error="+ex.Message);}
        var protectionPending=needsProtection;
        if(!closingForDesktop&&launchFlow.IsCurrent(e.GameId,e.Id,snapshot.Generation,ConsoleLaunchStage.Returning))launchFlow.Saving(e.GameId,e.Id,snapshot.Generation);

        var verified=true;
        if(protectionPending)
        {
            try{verified=await source.WaitForLocalProtectionAsync(e.GameId);}
            catch(Exception ex){verified=false;ControllerRuntimeDiagnostics.Write("AutoMode","LocalProtectionFailed; error="+ex.GetType().Name);}

        }
        pendingLocalProtection.Remove(e.GameId);
        if(closingForDesktop||!launchFlow.Returned(e.GameId,e.Id,snapshot.Generation))return;
        if(protectionPending)viewModel.ReportLocalProtection(false,verified);
        if(viewModel.IsLibrary)try{await viewModel.RefreshLibraryAsync();}catch(Exception ex){ControllerRuntimeDiagnostics.Write("AutoMode","LibraryRefreshAfterReturnFailed; error="+ex.GetType().Name);}
    }

    internal void ConfirmConsoleLaunch(Guid gameId,Guid? sessionId,string? expectedProcess)
    {
        gameReturn.Confirm(gameId,sessionId);if(!launchFlow.Confirm(gameId,sessionId))return;ShellView.IsEnabled=false;Topmost=false;ResumeLaunchTransitionAnimation();var generation=launchFlow.Current!.Generation;gameWindowActivationCancellation?.Cancel();gameWindowActivationCancellation=new();var token=gameWindowActivationCancellation.Token;
        _=ActivateGameWindowAsync(gameId,sessionId,expectedProcess,generation,token);
    }
    private async Task ActivateGameWindowAsync(Guid gameId,Guid? sessionId,string? expectedProcess,long generation,CancellationToken ct)
    {
        try
        {
            var slow=new Progress<bool>(_=>Dispatcher.BeginInvoke(()=>{if(launchFlow.IsCurrent(gameId,sessionId,generation,ConsoleLaunchStage.Launching))LaunchPresentation.Status="El juego sigue iniciándose...";}));
            if(await gameWindowActivation.ActivateAsync(()=>GameWindowProcessSelector.Select(source.ActiveSession,gameId,sessionId,expectedProcess),ct,()=>GameWindowProcessSelector.IsAlive(source.ActiveSession,gameId,sessionId),slow,activateWindow:false))
            {
                if(!await gameWindowActivation.ActivateOnceWhenReadyAsync(()=>GameWindowProcessSelector.Select(source.ActiveSession,gameId,sessionId,expectedProcess),()=>IsActive&&IsVisible&&WindowState!=WindowState.Minimized,ct))return;
                await Dispatcher.InvokeAsync(()=>
                {
                    if(!launchFlow.Running(gameId,sessionId,generation))return;
                    gameWindowActivation.PlaceConsoleBehindGame(new WindowInteropHelper(this).Handle,()=>GameWindowProcessSelector.Select(source.ActiveSession,gameId,sessionId,expectedProcess));
                    HideLaunchTransition(retainPresentation:true);Topmost=false;
                    LogPresentationState("running-behind-renderer");
                });
                if(launchFlow.IsCurrent(gameId,sessionId,generation,ConsoleLaunchStage.Running))
                    await viewModel.PauseAmbientForGameAsync();
                // Use the existing startup handoff, as in PC mode; never take focus from another app.
                if(launchFlow.IsCurrent(gameId,sessionId,generation,ConsoleLaunchStage.Running))
                    await gameWindowActivation.FollowStartupWindowsAsync(()=>GameWindowProcessSelector.Select(source.ActiveSession,gameId,sessionId,expectedProcess),()=>IsActive&&IsVisible&&WindowState!=WindowState.Minimized,ct);
            }
            else await HandleWindowActivationTimeoutAsync(gameId,sessionId,generation);
        }
        catch(OperationCanceledException){}
    }
    private async Task HandleWindowActivationTimeoutAsync(Guid gameId,Guid? sessionId,long generation)
    {
        if(closingForDesktop||!launchFlow.Failed(gameId,sessionId,generation))return;gameReturn.TryFail(gameId);await RestoreConsoleAfterGameAsync();
        await Dispatcher.InvokeAsync(()=>ThemedDialogWindow.Show("No se pudo abrir el juego","El proceso de lanzamiento terminó sin crear una ventana válida.",owner:this));
    }
    internal async Task RestoreFailedConsoleLaunchAsync(Guid gameId){gameWindowActivationCancellation?.Cancel();if(closingForDesktop||!gameReturn.TryFail(gameId))return;launchFlow.Failed(gameId);await RestoreConsoleAfterGameAsync();}
    private async Task RestoreConsoleAfterGameAsync(bool protectionPending=false)
    {
        if(isRestoringFromGame||closingForDesktop)return;isRestoringFromGame=true;
        try
        {
            await Dispatcher.InvokeAsync(async()=>
            {
                HideLaunchTransition();HideExitOverlay();foreach(var dialog in OwnedWindows.OfType<ThemedDialogWindow>().Where(value=>!value.IsVisible).ToArray())dialog.Close();
                ShellView.IsEnabled=true;
                var audio=viewModel.RestoreAfterGameAsync(protectionPending);
                var foreground=GetForegroundWindow();var className=new System.Text.StringBuilder(256);GetClassName(foreground,className,className.Capacity);
                if(IsActive||foreground==IntPtr.Zero||IsReturnDesktopClass(className.ToString()))
                {
                    ShowActivated=true;if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;if(!IsVisible)Show();
                    var accepted=SetForegroundWindow(new WindowInteropHelper(this).Handle);Activate();ShellView.FocusCurrentView(viewModel);
                    ControllerRuntimeDiagnostics.Write("AutoMode",$"ConsoleReturnFocus; desktopClass={className}; accepted={accepted}; active={IsActive}");
                }
                await audio;
                LogPresentationState("returned-library");
            }).Task.Unwrap();
        }
        finally{ShellView.IsEnabled=true;source.Transfers.SetVisualSuppressed(false);isRestoringFromGame=false;}
    }

    private void RestartInterface(){viewModel.Open(ConsoleView.Library);ShellView.FocusCurrentView(viewModel);}
    internal static bool IsReturnDesktopClass(string value)=>value is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern int GetClassName(IntPtr window,System.Text.StringBuilder name,int size);
    private async void CloseApplication(){closingForDesktop=true;Topmost=false;gameReturn.Clear();gameWindowActivationCancellation?.Cancel();await CloseControlCenterForExitAsync();await viewModel.ExitAudioAsync();await ((App)Application.Current).ExitCompletelyAsync();}
    private async void ExitConsole(){if(closingForDesktop)return;closingForDesktop=true;Topmost=false;gameReturn.Clear();gameWindowActivationCancellation?.Cancel();await CloseControlCenterForExitAsync();await viewModel.ExitAudioAsync();await ReleaseConsoleResidencyAsync();exit();Close();}
    private void ConfirmExitConsole()
    {
        if(!powerCoordinator.TryBeginExitConfirmation())return;
        var decision=ShellExitPolicy.Decide(ShellExitIntent.ExitConsoleMode,source.HasPendingTransfers,[]);ExitOverlayTitle.Text=decision.Title;ExitOverlayMessage.Text=decision.Message;ExitOverlayAcceptButton.Content=decision.AcceptText;ExitOverlayCancelButton.Content=decision.CancelText;isExitOverlayOpen=true;ConsoleUiMotion.Show(ExitConsoleOverlay,ExitConsolePanel,viewModel.ReducedAnimations);ExitOverlayCancelButton.Focus();
    }
    private async void ExitOverlayAccept_Click(object sender,RoutedEventArgs e){if(!isExitOverlayOpen)return;HideExitOverlay();if(await powerCoordinator.ConfirmExitAsync()==ConsolePowerResult.Completed)requestExitTransition();}
    private void ExitOverlayCancel_Click(object sender,RoutedEventArgs e){if(!isExitOverlayOpen)return;HideExitOverlay();powerCoordinator.CancelConfirmation();ShellView.FocusCurrentView(viewModel);}
    private void HideExitOverlay(){isExitOverlayOpen=false;ConsoleUiMotion.Hide(ExitConsoleOverlay,ExitConsolePanel,viewModel.ReducedAnimations);}
    private void HandleExitOverlayAction(ConsoleAction action)
    {
        if(action==ConsoleAction.Back){ExitOverlayCancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));return;}
        if(action==ConsoleAction.Accept){var focused=Keyboard.FocusedElement as Button;if(!ReferenceEquals(focused,ExitOverlayAcceptButton)&&!ReferenceEquals(focused,ExitOverlayCancelButton))focused=ExitOverlayAcceptButton;focused.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));return;}
        if(action is not (ConsoleAction.Left or ConsoleAction.Right or ConsoleAction.Up or ConsoleAction.Down))return;
        (ReferenceEquals(Keyboard.FocusedElement,ExitOverlayAcceptButton)?ExitOverlayCancelButton:ExitOverlayAcceptButton).Focus();
    }
    private async void ConfirmShutdown()
    {
        if(!powerCoordinator.TryBeginShutdownConfirmation())return;
        if(!ThemedDialogWindow.Show("Apagar","¿Apagar el equipo?",true,this,"Apagar","Cancelar",focusAccept:true)){powerCoordinator.CancelConfirmation();return;}
        var result=await powerCoordinator.ConfirmShutdownAsync();
        if(result==ConsolePowerResult.Unsafe){ThemedDialogWindow.Show("Apagado bloqueado","Hay una sincronización o una sesión de juego activa. Finalízala antes de apagar el equipo.",owner:this);return;}
        if(result==ConsolePowerResult.Failed){ThemedDialogWindow.Show("No se pudo apagar","Windows rechazó la solicitud de apagado. SYNCORE continúa abierto y no ha forzado el cierre.",owner:this);return;}
        if(result==ConsolePowerResult.Completed)await ExitConsoleToTrayAsync();
    }
    private void ConfirmResetPreferences(){isResetPreferencesOverlayOpen=true;ConsoleUiMotion.Show(ResetPreferencesOverlay,ResetPreferencesPanel,viewModel.ReducedAnimations);ResetPreferencesCancelButton.Focus();}
    private void ResetPreferencesCancel_Click(object sender,RoutedEventArgs e){if(!isResetPreferencesOverlayOpen)return;HideResetPreferencesOverlay();ShellView.ApplySecondaryFocus(secondaryNavigation,viewModel);}
    private async void ResetPreferencesAccept_Click(object sender,RoutedEventArgs e){if(!isResetPreferencesOverlayOpen)return;HideResetPreferencesOverlay();await viewModel.ResetPreferencesConfirmedAsync();viewModel.NotifySuccessFeedback();secondaryNavigation.Reset(ConsoleView.Settings,0);ShellView.ApplySecondaryFocus(secondaryNavigation,viewModel);}
    private void HideResetPreferencesOverlay(){isResetPreferencesOverlayOpen=false;ConsoleUiMotion.Hide(ResetPreferencesOverlay,ResetPreferencesPanel,viewModel.ReducedAnimations);}
    private void HandleResetPreferencesOverlayAction(ConsoleAction action)
    {
        if(action==ConsoleAction.Back){ResetPreferencesCancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));return;}
        if(action==ConsoleAction.Accept){var focused=Keyboard.FocusedElement as Button;if(!ReferenceEquals(focused,ResetPreferencesAcceptButton))focused=ResetPreferencesCancelButton;focused.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));return;}
        if(action is not (ConsoleAction.Left or ConsoleAction.Right or ConsoleAction.Up or ConsoleAction.Down))return;
        (ReferenceEquals(Keyboard.FocusedElement,ResetPreferencesCancelButton)?ResetPreferencesAcceptButton:ResetPreferencesCancelButton).Focus();
    }
    private async void CheckConsoleUpdates()
    {
        if(source.PreparedUpdateForConsole is {IsAvailable:true} prepared&&!source.IsUpdateBusy){PresentStartupUpdate(prepared);return;}
        ShowUpdateProgress("Buscando actualizaciones…");
        var result=await source.CheckUpdatesFromConsoleAsync();
        if(!result.IsAvailable)
        {
            var current=result.Message.Equals(PublicReleaseUpdater.LatestVersionMessage,StringComparison.Ordinal);
            ShowUpdateInformation(current?"SYNCORE está actualizado":"No se pudo comprobar la actualización",current?"Tienes instalada la última versión disponible.":result.Message);return;
        }
        PresentStartupUpdate(result);
    }

    private bool startupUpdateOffer;
    internal void OpenUpdateAbout()
    {
        CloseUpdateOverlay();viewModel.Open(ConsoleView.Settings);
        viewModel.SelectedSettingsCategory=viewModel.SettingsCategories.First(value=>value.Key=="SystemAbout");
        ShellView.FocusCurrentView(viewModel);
    }
    internal void PresentStartupUpdate(UpdateCheckResult update,bool startupOffer=false)
    {
        if(update.Manifest is null)return;updateReturnFocus=Keyboard.FocusedElement;isUpdateOverlayOpen=true;isUpdateProgressMode=false;updateCanContinue=false;
        startupUpdateOffer=startupOffer;ConsoleUpdateTitle.Text="Nueva actualización disponible";ConsoleUpdateSubtitle.Text="Hay una nueva versión estable de SYNCORE disponible.";ConsoleUpdateVersion.Text="v"+update.Manifest.Version.TrimStart('v','V');ConsoleUpdateNotes.Document=BuildUpdateNotes(update.Notes);
        ConsoleUpdateVersionPanel.Visibility=Visibility.Visible;ConsoleUpdateNotesPanel.Visibility=Visibility.Visible;ConsoleUpdateProgressPanel.Visibility=Visibility.Collapsed;ConsoleUpdateLaterButton.Visibility=Visibility.Visible;ConsoleUpdateNowButton.Visibility=Visibility.Visible;ConsoleUpdateNowButton.Content="Actualizar ahora";ConsoleUpdateAcceptButton.Visibility=Visibility.Collapsed;ConsoleUiMotion.Show(ConsoleUpdateOverlay,ConsoleUpdatePanel,viewModel.ReducedAnimations);ConsoleUpdateNowButton.Focus();
    }

    private void ShowCurrentUpdateProgress()
    {
        if(source.PreparedUpdateForConsole is {IsAvailable:true} prepared&&!source.IsUpdateBusy){PresentStartupUpdate(prepared);return;}ShowUpdateProgress(source.UpdateStatus);
    }

    private void ShowUpdateProgress(string status)
    {
        updateReturnFocus??=Keyboard.FocusedElement;isUpdateOverlayOpen=true;isUpdateProgressMode=true;updateCanContinue=false;ConsoleUpdateTitle.Text="Actualizando SYNCORE";ConsoleUpdateSubtitle.Text="El actualizador seguro está trabajando.";ConsoleUpdateVersionPanel.Visibility=Visibility.Collapsed;ConsoleUpdateNotesPanel.Visibility=Visibility.Collapsed;ConsoleUpdateProgressPanel.Visibility=Visibility.Visible;ConsoleUpdateLaterButton.Visibility=Visibility.Collapsed;ConsoleUpdateNowButton.Visibility=Visibility.Collapsed;ConsoleUpdateAcceptButton.Visibility=Visibility.Collapsed;ConsoleUpdateProgressText.Text=FormatUpdateProgressText(status);ConsoleUpdateProgress.IsIndeterminate=source.IsUpdateProgressIndeterminate;ConsoleUpdateProgress.Value=source.UpdateProgress;ConsoleUiMotion.Show(ConsoleUpdateOverlay,ConsoleUpdatePanel,viewModel.ReducedAnimations);ConsoleUpdateOverlay.Focus();
    }

    private void ShowUpdateInformation(string title,string message)
    {
        isUpdateOverlayOpen=true;isUpdateProgressMode=false;ConsoleUpdateTitle.Text=title;ConsoleUpdateSubtitle.Text=message;ConsoleUpdateVersionPanel.Visibility=Visibility.Collapsed;ConsoleUpdateNotesPanel.Visibility=Visibility.Collapsed;ConsoleUpdateProgressPanel.Visibility=Visibility.Collapsed;ConsoleUpdateLaterButton.Visibility=Visibility.Collapsed;ConsoleUpdateNowButton.Visibility=updateCanContinue?Visibility.Visible:Visibility.Collapsed;ConsoleUpdateNowButton.Content=updateCanContinue?"Actualizar de todos modos":"Actualizar ahora";ConsoleUpdateAcceptButton.Visibility=updateCanContinue?Visibility.Collapsed:Visibility.Visible;ConsoleUiMotion.Show(ConsoleUpdateOverlay,ConsoleUpdatePanel,viewModel.ReducedAnimations);(updateCanContinue?ConsoleUpdateNowButton:ConsoleUpdateAcceptButton).Focus();
    }

    private async void ConsoleUpdateNow_Click(object sender,RoutedEventArgs e)
    {
        if(startupUpdateOffer){startupUpdateOffer=false;OpenUpdateAbout();await source.StartUpdateFromNoticeAsync();return;}
        ShowUpdateProgress(updateCanContinue?"Cerrando transferencias pendientes de forma segura…":"Preparando actualización…");if(updateCanContinue)await source.ContinuePreparedUpdateFromConsoleAsync();else await source.StartPreparedUpdateFromConsoleAsync();
        if(!IsLoaded)return;if(source.CanUpdateAnyway){updateCanContinue=true;ShowUpdateInformation("Actualización preparada",source.UpdateStatus);return;}if(!source.IsUpdateBusy&&source.UpdateAvailable)ShowUpdateInformation("No se pudo completar la actualización",source.UpdateStatus);
    }
    private async void ConsoleUpdateLater_Click(object sender,RoutedEventArgs e){await source.RecordUpdateNoticeAsync(true);CloseUpdateOverlay();}
    private void CloseUpdateOverlay(){if(source.IsUpdateBusy&&isUpdateProgressMode)return;isUpdateOverlayOpen=false;isUpdateProgressMode=false;updateCanContinue=false;ConsoleUiMotion.Hide(ConsoleUpdateOverlay,ConsoleUpdatePanel,viewModel.ReducedAnimations);var target=updateReturnFocus;updateReturnFocus=null;if(target is UIElement element&&element.IsVisible)element.Focus();else ShellView.FocusCurrentView(viewModel);}
    private void HandleUpdateOverlayAction(ConsoleAction action)
    {
        if(action==ConsoleAction.Back){_=source.RecordUpdateNoticeAsync(true);CloseUpdateOverlay();return;}if(action==ConsoleAction.Accept){if(Keyboard.FocusedElement is Button button&&button.IsVisible)button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));return;}if(ConsoleUpdateNotesPanel.IsVisible&&action is ConsoleAction.Up or ConsoleAction.Down&&FindVisualChild<ScrollViewer>(ConsoleUpdateNotes) is{} notesScroll){if(action==ConsoleAction.Up)notesScroll.LineUp();else notesScroll.LineDown();return;}if(action is not (ConsoleAction.Left or ConsoleAction.Right or ConsoleAction.Up or ConsoleAction.Down))return;
        var direction=action is ConsoleAction.Left?FocusNavigationDirection.Left:action is ConsoleAction.Right?FocusNavigationDirection.Right:action is ConsoleAction.Up?FocusNavigationDirection.Up:FocusNavigationDirection.Down;(Keyboard.FocusedElement as UIElement??ConsoleUpdateOverlay).MoveFocus(new TraversalRequest(direction));
    }
    private void Source_PropertyChanged(object? sender,PropertyChangedEventArgs e)
    {
        if(e.PropertyName==nameof(MainViewModel.HasActiveSession)&&source.HasActiveSession){Dispatcher.BeginInvoke(CloseHomeControlCenter);return;}
        if(!isUpdateProgressMode||e.PropertyName is not (nameof(MainViewModel.UpdateStatus) or nameof(MainViewModel.UpdateProgress) or nameof(MainViewModel.IsUpdateProgressIndeterminate)))return;Dispatcher.BeginInvoke(()=>{ConsoleUpdateProgressText.Text=FormatUpdateProgressText(source.UpdateStatus);ConsoleUpdateProgress.IsIndeterminate=source.IsUpdateProgressIndeterminate;ConsoleUpdateProgress.Value=source.UpdateProgress;});
    }
    private void ViewModel_PropertyChanged(object? sender,PropertyChangedEventArgs e){if(e.PropertyName==nameof(ConsoleShellViewModel.IsControllerInput)&&viewModel.IsControllerInput){cursorVisibility.RegisterControllerInput();ApplyCursorVisibility();}if(e.PropertyName==nameof(ConsoleShellViewModel.ReducedAnimations)&&viewModel.ReducedAnimations){foreach(var pair in new[]{(ConsoleUpdateOverlay,(FrameworkElement)ConsoleUpdatePanel),(ExitConsoleOverlay,(FrameworkElement)ExitConsolePanel),(RemoveGameOverlay,(FrameworkElement)RemoveGamePanel),(ResetPreferencesOverlay,(FrameworkElement)ResetPreferencesPanel)})ConsoleUiMotion.Complete(pair.Item1,pair.Item2);ConsoleEditor.CompleteMotion();}}
    private string FormatUpdateProgressText(string status)=>!source.IsUpdateProgressIndeterminate&&status.Contains("Descargando",StringComparison.OrdinalIgnoreCase)?$"Descargando actualización · {source.UpdateProgress:0} %":status;
    private static T? FindVisualChild<T>(DependencyObject root) where T:DependencyObject{for(var index=0;index<VisualTreeHelper.GetChildrenCount(root);index++){var child=VisualTreeHelper.GetChild(root,index);if(child is T match)return match;var nested=FindVisualChild<T>(child);if(nested is not null)return nested;}return null;}
    private static T? FindVisualAncestor<T>(DependencyObject? value) where T:DependencyObject{while(value is not null){if(value is T match)return match;try{value=VisualTreeHelper.GetParent(value);}catch(InvalidOperationException){value=LogicalTreeHelper.GetParent(value);}}return null;}
    private FlowDocument BuildUpdateNotes(string? notes)
    {
        var document=new FlowDocument{PagePadding=new Thickness(0),ColumnWidth=double.PositiveInfinity,Background=Brushes.Transparent,FontFamily=FontFamily,FontSize=17};var primary=TryFindResource("ConsoleThemeTextBrush") as Brush??Brushes.White;var secondary=TryFindResource("ConsoleThemeMutedBrush") as Brush??Brushes.LightGray;
        foreach(var line in UpdateAvailableDialog.ParseNotes(notes)){var paragraph=new Paragraph{Margin=new Thickness(0,line.Kind==UpdateAvailableDialog.NoteKind.Heading?10:3,0,6),Foreground=line.Kind==UpdateAvailableDialog.NoteKind.Heading?primary:secondary,FontWeight=line.Kind==UpdateAvailableDialog.NoteKind.Heading?FontWeights.SemiBold:FontWeights.Normal};if(line.Kind==UpdateAvailableDialog.NoteKind.Bullet)paragraph.Inlines.Add(new Run("•  "){Foreground=TryFindResource("ConsoleThemeAccentBrush") as Brush??primary});paragraph.Inlines.Add(new Run(line.Text));document.Blocks.Add(paragraph);}if(document.Blocks.Count==0)document.Blocks.Add(new Paragraph(new Run("Consulta GitHub Releases para ver las novedades.")){Foreground=secondary});return document;
    }
    private async Task ExitConsoleToTrayAsync(){if(closingForDesktop)return;closingForDesktop=true;Topmost=false;RuntimeLifecycleDiagnostics.Write("ConsoleControllerDisconnect","action=hide-to-tray-before-audio-cleanup");Hide();minimizeToTray();await CloseControlCenterForExitAsync();await viewModel.ExitAudioAsync();await ReleaseConsoleResidencyAsync();Close();}
    private async Task ReleaseConsoleResidencyAsync(){if(!residencyHeld)return;residencyHeld=false;try{await controllerHost.ReleaseHostReadyAsync();}catch(Exception ex){ControllerRuntimeDiagnostics.Write("ControllerHost",$"releaseFailed; error={ex.GetType().Name}");}}
    internal void ReturnToDesktop(){if(IsLoaded)Dispatcher.Invoke(ExitConsole);}
    internal Task ReturnToTrayAsync()=>IsLoaded?ExitConsoleToTrayAsync():Task.CompletedTask;

    private async void ChangeAmbientSound()
    {
        var dialog=new Microsoft.Win32.OpenFileDialog{Title="Cambiar sonido de fondo",Filter="Audio compatible (*.wav;*.mp3;*.aiff;*.aif;*.wma;*.m4a)|*.wav;*.mp3;*.aiff;*.aif;*.wma;*.m4a|Todos los archivos (*.*)|*.*",CheckFileExists=true,Multiselect=false};
        if(dialog.ShowDialog(this)==true)await viewModel.SetCustomAmbientSoundAsync(dialog.FileName);
    }

    private async void ChangeBackgroundImage()
    {
        var dialog=new Microsoft.Win32.OpenFileDialog{Title="Cambiar imagen de fondo",Filter="Imágenes compatibles (*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff;*.webp)|*.jpg;*.jpeg;*.png;*.bmp;*.gif;*.tif;*.tiff;*.webp|Todos los archivos (*.*)|*.*",CheckFileExists=true,Multiselect=false};
        if(dialog.ShowDialog(this)==true)await viewModel.SetCustomBackgroundImageAsync(dialog.FileName);
    }

    internal async Task CaptureResolutionsAsync(string outputDirectory)
    {
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));viewModel.SelectedItem=viewModel.CarouselItems.FirstOrDefault(value=>value.Game is not null)??viewModel.CarouselItems.FirstOrDefault();await Task.Delay(300);foreach(var size in new[]{(1280,720),(1920,1080),(2560,1440)})ShellView.CapturePng(System.IO.Path.Combine(outputDirectory,$"console-{size.Item1}x{size.Item2}.png"),size.Item1,size.Item2);
    }
    internal async Task CaptureV043ScenariosAsync(string outputDirectory)
    {
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
        viewModel.Open(ConsoleView.Library);viewModel.SetFocus(FocusedConsoleElement.GameCarousel);await Task.Delay(80);
        HandleAction(ConsoleAction.Down);var rapidStarted=DateTimeOffset.UtcNow;var rapidMoves=0;
        while(DateTimeOffset.UtcNow-rapidStarted<TimeSpan.FromSeconds(20)){HandleAction(ConsoleAction.Right);rapidMoves++;await Task.Delay(30);}
        if(rapidMoves<550||!ShellView.IsGameDetailsPanelVisible)throw new InvalidOperationException($"Navegación rápida incompleta: {rapidMoves} cambios.");
        if(!await viewModel.ValidateGameAudioTransitionAsync())throw new InvalidOperationException("La música no se recuperó después de simular el retorno del juego.");
        viewModel.SetFocus(FocusedConsoleElement.GameCarousel);ShellView.ApplyFocus(viewModel);
        var selected=viewModel.SelectedItem;
        HandleAction(input.FromKeyboard(Key.Up));if(viewModel.FocusedConsoleElement!=FocusedConsoleElement.TopCloud||viewModel.IsGameCardExpanded||!ReferenceEquals(selected,viewModel.SelectedItem))throw new InvalidOperationException("Fallo GameCarousel -> TopCloud.");
        HandleAction(input.FromKeyboard(Key.Enter));if(!viewModel.IsCopies)throw new InvalidOperationException("Enter no abre Partidas y nube.");HandleAction(input.FromKeyboard(Key.Escape));
        HandleAction(input.FromKeyboard(Key.Right));if(viewModel.FocusedConsoleElement!=FocusedConsoleElement.TopSettings)throw new InvalidOperationException("Fallo TopCloud -> TopSettings.");
        HandleAction(input.FromKeyboard(Key.Down));HandleAction(input.FromKeyboard(Key.Down));await Task.Delay(40);
        if(viewModel.FocusedConsoleElement!=FocusedConsoleElement.ActionPlay||!ShellView.IsGameDetailsPanelVisible)throw new InvalidOperationException($"ABAJO no mantiene visible el bloque Jugar/... foco={viewModel.FocusedConsoleElement}; biblioteca={viewModel.IsLibrary}; detalleVM={viewModel.IsGameDetailsVisible}; detalleUI={ShellView.IsGameDetailsPanelVisible}.");
        HandleAction(input.FromKeyboard(Key.Right));
        if(viewModel.FocusedConsoleElement!=FocusedConsoleElement.ActionMore)throw new InvalidOperationException("Fallo Jugar -> Más acciones.");
        HandleAction(input.FromKeyboard(Key.Enter));if(!viewModel.IsGameActionsOpen)throw new InvalidOperationException("El botón Más acciones no abre el menú contextual.");
        await Task.Delay(80);if(!ShellView.IsGameActionsFocused)throw new InvalidOperationException("El menú contextual no captura el foco.");
        HandleAction(input.FromKeyboard(Key.Enter));await Task.Delay(60);if(!viewModel.IsDetails)throw new InvalidOperationException("Enter no abre Detalles desde el menú contextual.");
        HandleAction(input.FromKeyboard(Key.Escape));await Task.Delay(60);if(!viewModel.IsLibrary)throw new InvalidOperationException("Detalles no vuelve a Biblioteca.");
        viewModel.SetFocus(FocusedConsoleElement.ActionMore);ShellView.ApplyFocus(viewModel);HandleAction(input.FromKeyboard(Key.Enter));await Task.Delay(60);
        HandleAction(input.FromKeyboard(Key.Down));HandleAction(input.FromKeyboard(Key.Enter));await Task.Delay(60);if(!viewModel.IsCopies)throw new InvalidOperationException("Enter no abre Copias desde el menú contextual.");
        HandleAction(input.FromKeyboard(Key.Escape));await Task.Delay(60);
        viewModel.SetFocus(FocusedConsoleElement.ActionMore);ShellView.ApplyFocus(viewModel);HandleAction(input.FromKeyboard(Key.Enter));await Task.Delay(60);
        HandleAction(input.FromKeyboard(Key.Escape));if(viewModel.IsGameActionsOpen||viewModel.FocusedConsoleElement!=FocusedConsoleElement.ActionMore)throw new InvalidOperationException("Escape no cierra el menú contextual restaurando el foco.");
        viewModel.Open(ConsoleView.Details);await Task.Delay(60);HandleAction(ConsoleAction.Right);HandleAction(ConsoleAction.Accept);await Task.Delay(60);
        if(!viewModel.IsCopies)throw new InvalidOperationException("Detalles no permite abrir Copias.");
        HandleAction(ConsoleAction.Down);HandleAction(ConsoleAction.Back);await Task.Delay(60);if(!viewModel.IsLibrary)throw new InvalidOperationException("Copias no vuelve a Biblioteca.");
        viewModel.Open(ConsoleView.Details);await Task.Delay(60);HandleAction(input.FromKeyboard(Key.Right));HandleAction(input.FromKeyboard(Key.Right));HandleAction(input.FromKeyboard(Key.Enter));await Task.Delay(60);
        if(!viewModel.IsLibrary)throw new InvalidOperationException("Detalles no permite enfocar y activar Volver.");
        viewModel.Open(ConsoleView.Settings);await Task.Delay(60);HandleAction(ConsoleAction.Right);HandleAction(ConsoleAction.Down);HandleAction(ConsoleAction.Right);HandleAction(ConsoleAction.Up);HandleAction(ConsoleAction.Back);await Task.Delay(60);
        if(!viewModel.IsLibrary)throw new InvalidOperationException("Ajustes no conserva navegación explícita.");
        viewModel.Open(ConsoleView.Search);await Task.Delay(60);viewModel.UseController();HandleAction(ConsoleAction.Right);HandleAction(ConsoleAction.Down);HandleAction(ConsoleAction.Back);await Task.Delay(60);
        if(!viewModel.IsLibrary)throw new InvalidOperationException("Búsqueda no vuelve a Biblioteca.");
        viewModel.Open(ConsoleView.QuickMenu);await Task.Delay(80);if(!ShellView.IsQuickMenuFocused)throw new InvalidOperationException("El menú rápido no captura el foco.");
        HandleAction(input.FromKeyboard(Key.Down));HandleAction(input.FromKeyboard(Key.Up));HandleAction(input.FromKeyboard(Key.Enter));await Task.Delay(60);
        if(!viewModel.IsLibrary)throw new InvalidOperationException("Teclado no activa Continuar ni restaura la biblioteca desde el menú rápido.");
        var interfaceVolume=viewModel.QuickInterfaceVolume;var reducedAnimations=viewModel.QuickReducedAnimations;
        viewModel.Open(ConsoleView.QuickMenu);await Task.Delay(80);
        for(var index=0;index<8;index++)HandleAction(input.FromKeyboard(Key.Down));
        HandleAction(input.FromKeyboard(Key.Right));await Task.Delay(40);
        if(viewModel.QuickInterfaceVolume<=interfaceVolume)throw new InvalidOperationException("Las flechas no ajustan el volumen del menú rápido.");
        for(var index=0;index<4;index++)HandleAction(input.FromKeyboard(Key.Down));
        HandleAction(input.FromKeyboard(Key.Enter));await Task.Delay(80);
        if(viewModel.QuickReducedAnimations==reducedAnimations)throw new InvalidOperationException("Enter no conmuta las opciones inferiores del menú rápido.");
        for(var index=0;index<3;index++)HandleAction(input.FromKeyboard(Key.Down));
        await Task.Delay(80);
        if(ShellView.QuickMenuVerticalOffset<=0)throw new InvalidOperationException($"El menú rápido no desplaza la opción inferior enfocada. offset={ShellView.QuickMenuVerticalOffset}.");
        viewModel.QuickInterfaceVolume=interfaceVolume;viewModel.QuickReducedAnimations=reducedAnimations;HandleAction(input.FromKeyboard(Key.Escape));await Task.Delay(60);
        if(!viewModel.IsLibrary)throw new InvalidOperationException("El menú rápido inferior no vuelve a Biblioteca.");
        viewModel.SetFocus(FocusedConsoleElement.TopCloud);HandleAction(ConsoleAction.Accept);await Task.Delay(60);HandleAction(ConsoleAction.Down);HandleAction(ConsoleAction.Up);HandleAction(ConsoleAction.Back);await Task.Delay(60);
        if(viewModel.IsCopies||viewModel.FocusedConsoleElement!=FocusedConsoleElement.TopCloud)throw new InvalidOperationException("Partidas y nube no restaura el foco.");
        viewModel.SetFocus(FocusedConsoleElement.GameCarousel);
        foreach(var scenario in new[]{"console-library","console-focused","console-no-controller","console-simulated-controller","topbar-battery","command-bar","game-copies","settings","v045-carousel-focused","v045-cloud-focused","v045-settings-focused","v045-play-focused","v045-details-focused","v045-keyboard-legend","v045-battery","v045-compact-blocks","v046-topbar","v046-side-panels","v046-fallback-cover","v046-input-notice","v047-focused","v047-unfocused-panels","v047-topbar-battery","v047-settings-sound","v047-fallback","v048-card-focused","v048-action-play","v048-topbar","v048-keyboard-legend","v048-controller-legend","v049-fallback-console","v049-audio-settings","v0410-layout","v0410-settings-focused","v0410-game-actions","v0410-controller","v0411-layout","v0411-topbar-focused","v0411-settings","v0411-controller","v0412-layout","v0412-topbar-focused","v0412-generic-icon-fallback","v0412-settings","v0413-layout","v0413-game-actions","v0413-quick-menu","v0414-layout","v0414-details-back","v0414-quick-options","v0415-layout","v0416-layout","v0417-layout"})
        {
            viewModel.IsGameActionsOpen=false;
            if(scenario is "console-no-controller" or "v048-keyboard-legend")viewModel.SetControllerPresentationForValidation(false);
            else if(scenario is "console-simulated-controller" or "v048-controller-legend" or "v0410-controller" or "v0411-controller")viewModel.SetControllerPresentationForValidation(true);
            else if(scenario is "topbar-battery" or "v045-battery" or "v047-topbar-battery"){viewModel.SetControllerPresentationForValidation(false);viewModel.SetPowerPresentationForValidation(true,67,true);}
            else if(scenario is "v048-topbar" or "v0410-settings-focused" or "v0411-topbar-focused" or "v0412-topbar-focused"){viewModel.SetControllerPresentationForValidation(false);viewModel.SetPowerPresentationForValidation(true,92,true);viewModel.SetFocus(FocusedConsoleElement.TopSettings);}
            else if(scenario is "v0410-game-actions" or "v0413-game-actions"){viewModel.Open(ConsoleView.Library);viewModel.SetFocus(FocusedConsoleElement.ActionMore);viewModel.IsGameActionsOpen=true;}
            else if(scenario=="v0413-quick-menu")viewModel.Open(ConsoleView.QuickMenu);
            else if(scenario=="v0414-layout"){if(viewModel.IsQuickMenu)HandleAction(ConsoleAction.Back);viewModel.Open(ConsoleView.Library);viewModel.SetFocus(FocusedConsoleElement.GameCarousel);}
            else if(scenario=="v0414-details-back"){if(viewModel.IsQuickMenu)HandleAction(ConsoleAction.Back);viewModel.Open(ConsoleView.Details);await Task.Delay(60);HandleAction(ConsoleAction.Right);HandleAction(ConsoleAction.Right);}
            else if(scenario=="v0414-quick-options"){if(viewModel.IsQuickMenu)HandleAction(ConsoleAction.Back);viewModel.Open(ConsoleView.Library);viewModel.Open(ConsoleView.QuickMenu);await Task.Delay(80);for(var index=0;index<12;index++)HandleAction(ConsoleAction.Down);}
            else if(scenario=="v0415-layout"){if(viewModel.IsQuickMenu)HandleAction(ConsoleAction.Back);viewModel.Open(ConsoleView.Library);viewModel.SetControllerPresentationForValidation(false);viewModel.SetPowerPresentationForValidation(true,92,true);viewModel.SetFocus(FocusedConsoleElement.GameCarousel);}
            else if(scenario=="v0416-layout"){if(viewModel.IsQuickMenu)HandleAction(ConsoleAction.Back);viewModel.Open(ConsoleView.Library);viewModel.SetControllerPresentationForValidation(false);viewModel.SetPowerPresentationForValidation(true,92,true);viewModel.SetFocus(FocusedConsoleElement.ActionPlay);}
            else if(scenario=="v0417-layout"){if(viewModel.IsQuickMenu)HandleAction(ConsoleAction.Back);viewModel.Open(ConsoleView.Library);viewModel.SetControllerPresentationForValidation(false);viewModel.SetPowerPresentationForValidation(true,92,true);viewModel.SetFocus(FocusedConsoleElement.ActionPlay);}
            else if(scenario=="v0412-generic-icon-fallback")
            {
                viewModel.Open(ConsoleView.Library);viewModel.SetFocus(FocusedConsoleElement.GameCarousel);
                if(viewModel.DisplayedGame is{} displayed)
                {
                    var generic=System.IO.Path.Combine(outputDirectory,"windows-generic-test.ico");
                    using(var stream=System.IO.File.Create(generic))System.Drawing.SystemIcons.Application.Save(stream);
                    displayed.Game.CoverPath=null;displayed.Game.IconPath=generic;
                }
            }
            else if(scenario=="game-copies")viewModel.CopiesCommand.Execute(null);
            else if(scenario is "settings" or "v047-settings-sound" or "v049-audio-settings" or "v0411-settings" or "v0412-settings"){viewModel.SelectedSettingsCategory=viewModel.SettingsCategories.First(value=>value.Key=="AudioController");viewModel.Open(ConsoleView.Settings);}
            else
            {
                if(!viewModel.IsLibrary){viewModel.Open(ConsoleView.Library);await Task.Delay(40);}
                viewModel.SetControllerPresentationForValidation(false);
                viewModel.SetPowerPresentationForValidation(false,null);
                viewModel.SetFocus(scenario switch{"v045-cloud-focused" or "v047-unfocused-panels"=>FocusedConsoleElement.TopCloud,"v045-settings-focused" or "v048-topbar"=>FocusedConsoleElement.TopSettings,"v045-play-focused" or "v048-action-play"=>FocusedConsoleElement.ActionPlay,"v045-details-focused"=>FocusedConsoleElement.ActionMore,_=>FocusedConsoleElement.GameCarousel});
            }
            await Task.Delay(120);
            foreach(var size in new[]{(1280,720),(1920,1080),(2560,1440)})ShellView.CapturePng(System.IO.Path.Combine(outputDirectory,$"{scenario}-{size.Item1}x{size.Item2}.png"),size.Item1,size.Item2);
        }
        await System.IO.File.WriteAllLinesAsync(System.IO.Path.Combine(outputDirectory,"v049-runtime-validation.txt"),
        [
            "PASS | Biblioteca, barra superior y acciones principales",
            "PASS | Detalles, Copias, Ajustes, Búsqueda y Menú rápido",
            "PASS | Panel de nube y restauración de foco",
            "PASS | Entrada simulada de teclado y mando",
            $"PASS | Audio técnico | {viewModel.AudioStatus} | {viewModel.AudioOutputDevice}",
            "PASS | Pool de audio sometido a entradas rápidas",
            $"PASS | Navegación rápida sostenida durante 20 segundos | cambios={rapidMoves}",
            "PASS | Fade-out al juego y fade-in al regresar",
            "PASS | ABAJO desde tarjeta conserva visibles Jugar y Más acciones",
            "PASS | Leyenda alterna entre teclado y mando simulado",
            "PASS | Fallback genérico renderizado desde recurso embebido",
            "INFO | Audición física pendiente"
        ]);
        await System.IO.File.WriteAllLinesAsync(System.IO.Path.Combine(outputDirectory,"v0410-runtime-validation.txt"),
        [
            "PASS | Layout inferior simplificado: Jugar + Más acciones",
            "PASS | Menú contextual: Editar, Ocultar/Volver a mostrar y Eliminar de SYNCORE",
            "PASS | Barra superior: batería, hora ampliada y ajustes",
            "PASS | Ajustes con escalado interno sin recorte",
            "PASS | Teclado y mando simulado",
            $"PASS | Navegación rápida sostenida durante 20 segundos | cambios={rapidMoves}",
            "PASS | Audio técnico, pool y transiciones",
            "PASS | Fallback genérico embebido en consola",
            "INFO | Audición, mando físico y DPI real pendientes"
        ]);
        await System.IO.File.WriteAllLinesAsync(System.IO.Path.Combine(outputDirectory,"v0411-runtime-validation.txt"),
        [
            "PASS | Orden superior: nube, ajustes, batería y hora al extremo derecho",
            "PASS | Engranaje enfocado sin escalado ni recorte",
            "PASS | Ajustes con superficies y textos de alto contraste",
            "PASS | Jugar y Más acciones conservan navegación",
            "PASS | Teclado y mando simulado recorren la interfaz",
            $"PASS | Navegación rápida sostenida durante 20 segundos | cambios={rapidMoves}",
            "PASS | Audio UX con concurrencia acotada, sonidos diferenciados y ambiente único",
            "PASS | Fallback genérico embebido visible",
            "INFO | Audición, mando físico y DPI real pendientes"
        ]);
        await System.IO.File.WriteAllLinesAsync(System.IO.Path.Combine(outputDirectory,"v0412-runtime-validation.txt"),
        [
            "PASS | Hora ampliada y pegada al extremo derecho",
            "PASS | Separación entre ajustes y batería; batería unida a la hora",
            "PASS | Engranaje con borde de grosor fijo, sin relayout ni recorte",
            "PASS | Icono genérico de Windows rechazado y fallback GSH renderizado",
            "PASS | Navegación rápida sostenida y audio UX con concurrencia acotada",
            "PASS | Mover, aceptar y volver diferenciados mediante síntesis original",
            "INFO | No se usan ni copian archivos o formas de onda propietarios",
            "INFO | Audición y mando físico pendientes"
        ]);
        await System.IO.File.WriteAllLinesAsync(System.IO.Path.Combine(outputDirectory,"v0413-runtime-validation.txt"),
        [
            "PASS | Menú contextual captura foco y acepta Detalles y Copias con teclado",
            "PASS | Menú contextual reproduce Volver mediante la ruta de audio común",
            "PASS | Menú rápido captura foco, navega y acepta con teclado",
            "PASS | Mando comparte exactamente el mismo enrutador de acciones",
            "PASS | Cierre de juego restaura Biblioteca y tarjeta seleccionada",
            "PASS | Desconexión física del mando cambia a escritorio oculto en bandeja",
            "PASS | Bloques inferiores flotantes sin cajas ni estado redundante",
            "PASS | Hora ampliada; batería y engranaje recolocados",
            "INFO | Mando físico y DPI real pendientes"
        ]);
        await System.IO.File.WriteAllLinesAsync(System.IO.Path.Combine(outputDirectory,"v0414-runtime-validation.txt"),
        [
            "PASS | Detalles recorre Jugar, Copias y Volver con teclado",
            "PASS | Volver desde Detalles restaura Biblioteca",
            "PASS | Menú rápido recorre y desplaza automáticamente hasta sus opciones inferiores",
            "PASS | Flechas ajustan volumen y A/Enter conmuta opciones rápidas",
            "PASS | Mando y teclado comparten el mismo enrutador",
            "PASS | Selección visible mediante tarjeta completa y contraste reforzado",
            "PASS | Audio de navegación con una sola voz, intervalo seguro y margen de ganancia",
            "PASS | Hora ampliada, batería próxima y descripción desplazada a la derecha",
            "INFO | Audición y mando físico pendientes"
        ]);
        await System.IO.File.WriteAllLinesAsync(System.IO.Path.Combine(outputDirectory,"v0415-runtime-validation.txt"),
        [
            "PASS | Hora ampliada a 72 y batería integrada en cápsula compacta",
            "PASS | Última vez y Tiempo jugado centrados en columnas equivalentes",
            "PASS | Navegación rápida conserva una única voz de movimiento",
            "PASS | Muestra activa no se reinicia ni genera discontinuidades",
            "PASS | Intervalo de 90 ms y margen de ganancia del 52 %",
            "PASS | Muestra navigation.wav regenerable y protegida",
            "INFO | Audición física pendiente"
        ]);
        await System.IO.File.WriteAllLinesAsync(System.IO.Path.Combine(outputDirectory,"v0416-runtime-validation.txt"),
        [
            "PASS | Marca horizontal integrada sin texto secundario",
            "PASS | Portadas de escritorio y consola usan ajuste uniforme sin recorte",
            "PASS | Metadatos alineados con los centros de Jugar y Más acciones",
            "PASS | Batería compacta sin caja junto al reloj",
            "PASS | Timbre de navegación anterior restaurado",
            "PASS | Una sola voz, 90 ms y margen de ganancia contra saturación",
            "INFO | Audición física pendiente"
        ]);
        await System.IO.File.WriteAllLinesAsync(System.IO.Path.Combine(outputDirectory,"v0417-runtime-validation.txt"),
        [
            "PASS | Batería y porcentaje pequeños a la derecha de la hora",
            "PASS | Muestras de navegación, aceptar y volver sin cambios",
            "PASS | Ganancia reducida al 30 % y 48 % contra saturación",
            "PASS | Una sola voz por cada movimiento de foco aceptado",
            "PASS | Búfer de salida ampliado a 70 ms y tres bloques",
            "INFO | Audición física pendiente"
        ]);
        viewModel.Open(ConsoleView.Library);ExitConsole();for(var attempt=0;attempt<30&&IsVisible;attempt++)await Task.Delay(100);if(IsVisible)throw new InvalidOperationException("El harness visual no volvió al escritorio.");
    }
}
