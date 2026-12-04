using SynCore.Core;
using SynCore.Infrastructure;
using SynCore.App.Services;
using Microsoft.Win32;
using Microsoft.Extensions.Logging;
using System.Globalization;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SynCore.App;
public sealed class PcSearchWidthConverter : IValueConverter
{
    public object Convert(object value,Type targetType,object parameter,CultureInfo culture)=>Math.Clamp(value is double width?width/6d:150,120,200);
    public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>Binding.DoNothing;
}
public sealed class PcLibrarySelectionConverter : IMultiValueConverter
{
    public object Convert(object[] values,Type targetType,object parameter,CultureInfo culture)=>values[0] is true&&values[1] is not "Favoritos";
    public object[] ConvertBack(object value,Type[] targetTypes,object parameter,CultureInfo culture)=>throw new NotSupportedException();
}
public sealed class CandidateIconConverter : IValueConverter
{
    public object Convert(object? value,Type targetType,object? parameter,CultureInfo culture)=>value is string path&&File.Exists(path)?path:"/SynCore;component/Assets/Branding/avatar-tile-logo.png";
    public object ConvertBack(object? value,Type targetType,object? parameter,CultureInfo culture)=>DependencyProperty.UnsetValue;
}
public sealed class ConsoleSidebarWidthConverter : IValueConverter
{
    public object Convert(object? value,Type targetType,object? parameter,CultureInfo culture)=>value is true?new GridLength(0):new GridLength(220);
    public object ConvertBack(object? value,Type targetType,object? parameter,CultureInfo culture)=>Binding.DoNothing;
}
public partial class MainWindow : Window
{
    private readonly GuideCompatibilityService guideCompatibility=new(new WindowsGuideCompatibilityPlatform());
    private async void GuideCompatibility_Click(object sender,RoutedEventArgs e)=>await GuideCompatibilityDialogs.OpenAsync(guideCompatibility,this);
    private void GameBarStore_Click(object sender,RoutedEventArgs e)=>GuideCompatibilityDialogs.OpenStore(guideCompatibility,this);
    public static readonly DependencyProperty LibraryListArtworkWidthProperty=DependencyProperty.Register(nameof(LibraryListArtworkWidth),typeof(double),typeof(MainWindow),new PropertyMetadata(52d));
    public static readonly DependencyProperty LibraryListArtworkHeightProperty=DependencyProperty.Register(nameof(LibraryListArtworkHeight),typeof(double),typeof(MainWindow),new PropertyMetadata(66d));
    public static readonly DependencyProperty LibraryGridCardWidthProperty=DependencyProperty.Register(nameof(LibraryGridCardWidth),typeof(double),typeof(MainWindow),new PropertyMetadata(360d));
    public static readonly DependencyProperty LibraryGridArtworkHeightProperty=DependencyProperty.Register(nameof(LibraryGridArtworkHeight),typeof(double),typeof(MainWindow),new PropertyMetadata(190d));
    public static readonly DependencyProperty LibraryGridCardHeightProperty=DependencyProperty.Register(nameof(LibraryGridCardHeight),typeof(double),typeof(MainWindow),new PropertyMetadata(334d));
    public static readonly DependencyProperty LibraryGridTitleFontSizeProperty=DependencyProperty.Register(nameof(LibraryGridTitleFontSize),typeof(double),typeof(MainWindow),new PropertyMetadata(17d));
    public static readonly DependencyProperty LibraryGridActionFontSizeProperty=DependencyProperty.Register(nameof(LibraryGridActionFontSize),typeof(double),typeof(MainWindow),new PropertyMetadata(13d));
    public static readonly DependencyProperty LibraryGridDetailsVisibilityProperty=DependencyProperty.Register(nameof(LibraryGridDetailsVisibility),typeof(Visibility),typeof(MainWindow),new PropertyMetadata(Visibility.Visible));
    public static readonly DependencyProperty LibraryGridCompactVisibilityProperty=DependencyProperty.Register(nameof(LibraryGridCompactVisibility),typeof(Visibility),typeof(MainWindow),new PropertyMetadata(Visibility.Collapsed));
    public static readonly DependencyProperty LibraryListRowHeightProperty=DependencyProperty.Register(nameof(LibraryListRowHeight),typeof(double),typeof(MainWindow),new PropertyMetadata(104d));
    public double LibraryListRowHeight{get=>(double)GetValue(LibraryListRowHeightProperty);private set=>SetValue(LibraryListRowHeightProperty,value);}
    public double LibraryListArtworkWidth{get=>(double)GetValue(LibraryListArtworkWidthProperty);private set=>SetValue(LibraryListArtworkWidthProperty,value);}public double LibraryListArtworkHeight{get=>(double)GetValue(LibraryListArtworkHeightProperty);private set=>SetValue(LibraryListArtworkHeightProperty,value);}public double LibraryGridCardWidth{get=>(double)GetValue(LibraryGridCardWidthProperty);private set=>SetValue(LibraryGridCardWidthProperty,value);}public double LibraryGridArtworkHeight{get=>(double)GetValue(LibraryGridArtworkHeightProperty);private set=>SetValue(LibraryGridArtworkHeightProperty,value);}public double LibraryGridCardHeight{get=>(double)GetValue(LibraryGridCardHeightProperty);private set=>SetValue(LibraryGridCardHeightProperty,value);}public double LibraryGridTitleFontSize{get=>(double)GetValue(LibraryGridTitleFontSizeProperty);private set=>SetValue(LibraryGridTitleFontSizeProperty,value);}public double LibraryGridActionFontSize{get=>(double)GetValue(LibraryGridActionFontSizeProperty);private set=>SetValue(LibraryGridActionFontSizeProperty,value);}public Visibility LibraryGridDetailsVisibility{get=>(Visibility)GetValue(LibraryGridDetailsVisibilityProperty);private set=>SetValue(LibraryGridDetailsVisibilityProperty,value);}public Visibility LibraryGridCompactVisibility{get=>(Visibility)GetValue(LibraryGridCompactVisibilityProperty);private set=>SetValue(LibraryGridCompactVisibilityProperty,value);}
    private const int LibraryItemSizeMaximum=9;
    private int gridItemSize=3,listItemSize=5;
    private const string LibraryUiKey="library.desktop.presentation";
    private sealed record LibraryUiState(bool Grid,int Size,string Sort,string Filter,string Search,int? GridSize=null,int? ListSize=null);
    private readonly ILaunchTargetResolver launchTargets=new LaunchTargetResolver(new WindowsShortcutInspectionService());
    private ShellSessionStateCoordinator shellState=new();private ConsoleOverlayOwnershipCoordinator overlayOwnership=new();private IControllerHostResidency controllerHost=new DisabledControllerVirtualizationSession();
    private readonly StartupUpdatePromptCoordinator startupUpdatePrompt=new();
    private ControlCenterQuickCoordinator? desktopQuickControls;private IControllerControlCenterHost? desktopQuickHost;private bool refreshingDesktopQuickPerformance;
    private OldSaveImportService? oldSaveImport;private OldSaveActivationService? oldSaveActivation;
    private readonly IFirstRunService firstRun;private readonly IWindowThemeService windowTheme;private readonly ILibraryAssetService assets;private readonly IGameDiscoveryService discovery;private readonly ILibraryService library;private readonly ILegacyImportService legacy;private readonly ILogger<MainWindow> logger;private readonly ProtectedGameLaunchCoordinator protectedLauncher;private readonly ProtectedShortcutService protectedShortcuts;private IReadOnlyList<IGameMetadataProvider> metadataProviders=[];private IUnifiedVisualAssetSelector? visualSelector;private IGameMultimediaRefreshService? multimediaRefresh;private SteamGridDbSettingsViewModel? scraperSettings;private AppPaths? paths;private readonly IConsoleInputService consoleInput=new ConsoleInputService();private IConsoleShellService? consoleShell;private IConsoleNavigationService? consoleNavigation;private IGamepadInputProvider? gamepad;private ConsoleShellWindow? consoleWindow;private ConsoleStartupIntroWindow? startupIntroWindow;private GamepadPollingLoop? controllerMonitor;private CancellationTokenSource? startupVibrationCancellation;private HwndSource? nativeWindowSource;private GameEditorWindow? integratedEditor;private string lastDesktopPage="Library";private bool initialLibraryReady,startupIntroRequested,startupIntroRequiresController,activeStartupIntroRequiresController,startupIntroRunning;
    public MainWindow(MainViewModel viewModel,IFirstRunService firstRun,IWindowThemeService windowTheme,ILibraryAssetService assets,IGameDiscoveryService discovery,ILibraryService library,ILegacyImportService legacy,ILogger<MainWindow> logger,ProtectedGameLaunchCoordinator protectedLauncher,ProtectedShortcutService protectedShortcuts){InitializeComponent();Title=App.IsDemo?$"{ProductIdentity.DisplayName} — MODO DEMO":ProductIdentity.DisplayName;DataContext=viewModel;this.firstRun=firstRun;this.windowTheme=windowTheme;this.assets=assets;this.discovery=discovery;this.library=library;this.legacy=legacy;this.logger=logger;this.protectedLauncher=protectedLauncher;this.protectedShortcuts=protectedShortcuts;viewModel.SessionCompleted+=ViewModel_SessionCompleted;viewModel.PropertyChanged+=ViewModel_PropertyChanged;viewModel.CloudGames.CollectionChanged+=(_,_)=>RefreshPcCloudStatus();RefreshPcCloudStatus();StartupUpdateDialog.UpdateRequested+=async(_,_)=>await OpenUpdateAboutAndStartAsync();StartupUpdateDialog.Postponed+=async(_,_)=>await ViewModel.RecordUpdateNoticeAsync(true);Activated+=(_,_)=>Dispatcher.BeginInvoke(TryShowStartupUpdatePrompt,DispatcherPriority.ContextIdle);windowTheme.Attach(this);}
    internal MainWindow(MainViewModel viewModel,bool startupValidation){InitializeComponent();Title="SYNCORE — VALIDACIÓN STA";DataContext=viewModel;firstRun=null!;windowTheme=null!;assets=null!;discovery=null!;library=null!;legacy=null!;logger=null!;protectedLauncher=null!;protectedShortcuts=null!;viewModel.PropertyChanged+=ViewModel_PropertyChanged;viewModel.CloudGames.CollectionChanged+=(_,_)=>RefreshPcCloudStatus();RefreshPcCloudStatus();}
    public MainWindow(MainViewModel viewModel,IFirstRunService firstRun,IWindowThemeService windowTheme,ILibraryAssetService assets,IGameDiscoveryService discovery,ILibraryService library,ILegacyImportService legacy,ILogger<MainWindow> logger,ProtectedGameLaunchCoordinator protectedLauncher,ProtectedShortcutService protectedShortcuts,IConsoleShellService consoleShell,IConsoleNavigationService consoleNavigation,IGamepadInputProvider gamepad,AppPaths paths,IEnumerable<IGameMetadataProvider> metadataProviders,IUnifiedVisualAssetSelector visualSelector,IGameMultimediaRefreshService multimediaRefresh,SteamGridDbSettingsViewModel scraperSettings,ShellSessionStateCoordinator shellState,ConsoleOverlayOwnershipCoordinator overlayOwnership,IControllerVirtualizationSession controllerVirtualization,OldSaveImportService oldSaveImport,OldSaveActivationService oldSaveActivation):this(viewModel,firstRun,windowTheme,assets,discovery,library,legacy,logger,protectedLauncher,protectedShortcuts){this.shellState=shellState;this.overlayOwnership=overlayOwnership;controllerHost=controllerVirtualization as IControllerHostResidency??controllerHost;this.consoleShell=consoleShell;this.consoleNavigation=consoleNavigation;this.gamepad=gamepad;this.paths=paths;this.metadataProviders=metadataProviders.ToArray();this.visualSelector=visualSelector;this.multimediaRefresh=multimediaRefresh;this.scraperSettings=scraperSettings;this.oldSaveImport=oldSaveImport;this.oldSaveActivation=oldSaveActivation;DesktopScraperSettings.DataContext=scraperSettings;controllerMonitor=new(gamepad);if(controllerVirtualization is IControllerControlCenterHost quickHost)ConfigureDesktopQuickControls(consoleShell,quickHost);}
    private MainViewModel ViewModel=>(MainViewModel)DataContext;
    protected override void OnSourceInitialized(EventArgs e){base.OnSourceInitialized(e);var handle=new WindowInteropHelper(this).Handle;var cornerPreference=2;DwmSetWindowAttribute(handle,33,ref cornerPreference,sizeof(int));nativeWindowSource=HwndSource.FromHwnd(handle);nativeWindowSource?.AddHook(NativeWindowProc);}
    private IntPtr NativeWindowProc(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam,ref bool handled)
    {
        if(message==0x0024&&lParam!=IntPtr.Zero)
        {
            var monitor=PcMonitorFromWindow(hwnd,2);var info=new PcMonitorInfo{Size=Marshal.SizeOf<PcMonitorInfo>()};
            if(monitor!=IntPtr.Zero&&PcGetMonitorInfo(monitor,ref info))
            {
                var limits=Marshal.PtrToStructure<PcMinMaxInfo>(lParam);
                limits.MaxPosition=new PcPoint{X=info.Work.Left-info.Monitor.Left,Y=info.Work.Top-info.Monitor.Top};
                limits.MaxSize=new PcPoint{X=info.Work.Right-info.Work.Left,Y=info.Work.Bottom-info.Work.Top};
                Marshal.StructureToPtr(limits,lParam,false);handled=true;return IntPtr.Zero;
            }
        }
        // Taskbar/system-menu minimize must follow the same path as our caption button.
        // In tray mode that path hides the normal window directly, rather than hiding
        // a minimized HWND later from WindowStateChanged's idle callback.
        if(message==0x0112&&(wParam.ToInt64()&0xFFF0)==0xF020&&IsVisible)
        {
            handled=true;MinimizeWindow_Click(this,new RoutedEventArgs());return IntPtr.Zero;
        }
        const int WmDeviceChange=0x0219,DbtDeviceNodesChanged=0x0007,DbtDeviceArrival=0x8000,DbtDeviceRemoveComplete=0x8004;
        var change=wParam.ToInt64();if(message==WmDeviceChange&&change is DbtDeviceNodesChanged or DbtDeviceArrival or DbtDeviceRemoveComplete&&(gamepad is IHidHotplugAwareGamepadInputProvider hotplug)){var kind=change==DbtDeviceArrival?HidTopologyChangeKind.Arrival:change==DbtDeviceRemoveComplete?HidTopologyChangeKind.Removal:HidTopologyChangeKind.Unknown;ControllerRuntimeDiagnostics.Write("NativeProbe",$"WM_DEVICECHANGE received; code=0x{change:X4}; kind={kind}");hotplug.NotifyHidTopologyChanged(kind);}return IntPtr.Zero;
    }
    protected override void OnContentRendered(EventArgs e){base.OnContentRendered(e);ViewModel.NotifyFirstFrame();}
    internal Task PrepareInitialPresentationAsync()=>ViewModel.WaitUntilInitialPresentationReadyAsync();
    private void MinimizeWindow_Click(object sender,RoutedEventArgs e){if(ViewModel.MinimizeToTray)Close();else WindowState=WindowState.Minimized;}
    private void MaximizeRestoreWindow_Click(object sender,RoutedEventArgs e)
    {
        WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;
        Dispatcher.BeginInvoke(()=>Mouse.Synchronize(),DispatcherPriority.Input);
    }
    [StructLayout(LayoutKind.Sequential)]private struct PcPoint{public int X,Y;}
    [StructLayout(LayoutKind.Sequential)]private struct PcRect{public int Left,Top,Right,Bottom;}
    [StructLayout(LayoutKind.Sequential)]private struct PcMinMaxInfo{public PcPoint Reserved,MaxSize,MaxPosition,MinTrackSize,MaxTrackSize;}
    [StructLayout(LayoutKind.Sequential)]private struct PcMonitorInfo{public int Size;public PcRect Monitor,Work;public uint Flags;}
    [DllImport("user32.dll",EntryPoint="MonitorFromWindow")]private static extern IntPtr PcMonitorFromWindow(IntPtr window,uint flags);
    [DllImport("user32.dll",EntryPoint="GetMonitorInfoW")]private static extern bool PcGetMonitorInfo(IntPtr monitor,ref PcMonitorInfo info);
    private void CloseWindow_Click(object sender,RoutedEventArgs e)=>Close();
    private void MainWindow_StateChanged(object? sender,EventArgs e){if(WindowState==WindowState.Minimized)return;var maximized=WindowState==WindowState.Maximized;var chrome=System.Windows.Shell.WindowChrome.GetWindowChrome(this);if(chrome is not null)chrome.CornerRadius=maximized?new CornerRadius(0):new CornerRadius(16);Dispatcher.BeginInvoke(UpdateGlobalLayoutClip,DispatcherPriority.Loaded);if(MaximizeRestoreWindowButton is null)return;MaximizeRestoreWindowButton.Content=maximized?"❐":"□";MaximizeRestoreWindowButton.ToolTip=maximized?"Restaurar":"Maximizar";}
    private void GlobalLayoutFrame_SizeChanged(object sender,SizeChangedEventArgs e)=>UpdateGlobalLayoutClip();
    private void UpdateGlobalLayoutClip(){if(GlobalLayoutFrame is null||WindowState==WindowState.Minimized||GlobalLayoutFrame.ActualWidth<=0||GlobalLayoutFrame.ActualHeight<=0)return;var radius=WindowState==WindowState.Maximized?0d:16d;GlobalLayoutFrame.Clip=new RectangleGeometry(new Rect(0,0,GlobalLayoutFrame.ActualWidth,GlobalLayoutFrame.ActualHeight),radius,radius);}
    private void LibraryGameList_PreviewMouseWheel(object sender,MouseWheelEventArgs e){if(sender is not ListBox list)return;var scroll=FindVisualChild<ScrollViewer>(list);if(scroll is null)return;scroll.ScrollToVerticalOffset(scroll.VerticalOffset-e.Delta);e.Handled=true;}
    private void ToggleLibraryView_Click(object sender,RoutedEventArgs e){var showGrid=LibraryGridView.Visibility!=Visibility.Visible;LibraryGameList.Visibility=showGrid?Visibility.Collapsed:Visibility.Visible;LibraryGridView.Visibility=showGrid?Visibility.Visible:Visibility.Collapsed;UpdateLibraryViewIndicator(showGrid);UpdateLibrarySizeButtons();if(showGrid)Dispatcher.BeginInvoke(()=>UpdateLibraryGridMetrics(LibraryGridView.ActualWidth),DispatcherPriority.Loaded);}
    private void UpdateLibraryViewIndicator(bool grid){LibraryViewToggleButton.Content=grid?"\uE8FD":"\uE80A";LibraryViewToggleButton.ToolTip=grid?"Cambiar a lista":"Cambiar a cuadrícula";}
    private void PcLibraryNavigation_Click(object sender,RoutedEventArgs e){ViewModel.LibraryFilter="Todos";ViewModel.NavigateCommand.Execute("Library");}
    private void PcFavoritesNavigation_Click(object sender,RoutedEventArgs e){ViewModel.LibraryFilter="Favoritos";ViewModel.NavigateCommand.Execute("Library");}
    private void PcArtwork_SizeChanged(object sender,SizeChangedEventArgs e){if(sender is FrameworkElement element)element.Clip=new RectangleGeometry(new Rect(0,0,e.NewSize.Width,e.NewSize.Height),12,12);}
    internal static (string Text,string Color) PcCloudPresentation(bool connected,bool loading,bool error,IReadOnlyList<GameCloudStatus> games)
    {
        if(error)return ("Se necesita atención","#F36B74");
        if(loading)return ("Comprobando…","#9FAEB5");
        if(!connected)return ("Drive no conectado","#F36B74");
        if(games.Count==0)return ("Comprobación pendiente","#9FAEB5");
        if(games.Any(game=>!PcCloudInformational(game)))return ("Se necesita atención","#F36B74");
        if(games.Any(game=>game.Overall=="Paquete pendiente de verificación"))return ("Verificación pendiente","#9FAEB5");
        if(games.Any(game=>game.Overall is "Sincronización pendiente" or "Sin conexión · Sincronización pendiente"))return ("Sincronización pendiente","#9FAEB5");
        var relevant=games.Where(game=>!new CloudGameIssueItem(game).IsUninstalled).ToArray();
        if(relevant.Length==0)return ("Pendiente de vincular","#9FAEB5");
        if(relevant.Any(game=>(game.Overall is "Falta localizar el juego" or "Pendiente de vincular")&&game.Cloud!="Nube resiliente activa"))return ("Pendiente de vincular","#9FAEB5");
        return relevant.All(game=>game.Overall=="Todo sincronizado")?("Comprobación correcta","#BBFA18"):("Sin incidencias detectadas","#BBFA18");
    }
    internal static bool PcCloudInformational(GameCloudStatus game)=>game.Overall is "Falta localizar el juego" or "Pendiente de vincular"?!game.CanReviewMigration&&game.RemoteProtocol==RemoteProtocolVersion.ResilientPackageV2:game.Overall is "Paquete pendiente de verificación" or "Todo sincronizado" or "Sincronización pendiente" or "Sin conexión · Sincronización pendiente" or "Juego en ejecución";
    internal static string PcCloudDetails(IReadOnlyList<GameCloudStatus> games)=>string.Join("\n\n",games.Where(game=>game.Overall!="Todo sincronizado").Select(game=>$"{game.GameName}: {game.Overall}.\n{game.StatusDetails}"));
    private void PcCloudDetails_Click(object sender,RoutedEventArgs e)=>ViewModel.NavigateCommand.Execute("Sync");
    private void RefreshPcCloudStatus()
    {
        var state=PcCloudPresentation(ViewModel.IsGoogleDriveConnected,ViewModel.IsLibraryLoading,!string.IsNullOrWhiteSpace(ViewModel.LibraryLoadError),ViewModel.CloudGames.ToArray());
        PcCloudSummary.Text=state.Text;PcCloudIndicator.Fill=new SolidColorBrush((Color)ColorConverter.ConvertFromString(state.Color));
        var details=PcCloudDetails(ViewModel.CloudGames.ToArray());
        PcCloudSummary.ToolTip=string.Join("\n\n",new[]{ViewModel.SidebarIdentityStatus,ViewModel.LibraryLoadError,details,"Pulsa para consultar el estado de cada juego en Nube automática."}.Where(text=>!string.IsNullOrWhiteSpace(text)));
    }
    private void RefreshPcStorage()
    {
        try{var root=Path.GetPathRoot(paths?.Root??Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));var drive=new DriveInfo(root!);if(!drive.IsReady)throw new IOException();var used=drive.TotalSize-drive.TotalFreeSpace;PcStorageDrive.Text=Environment.MachineName;PcStorageDrive.ToolTip=$"Disco {drive.Name}";PcStorageUsage.Value=100d*used/drive.TotalSize;PcStorageText.Text=$"{used/1073741824d:N1} GB de {drive.TotalSize/1073741824d:N1} GB";}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException){PcStorageDrive.Text=Environment.MachineName;PcStorageUsage.Value=0;PcStorageText.Text="Almacenamiento no disponible";}
    }
    private void ChangeLibraryItemSize_Click(object sender,RoutedEventArgs e){if(sender is not Button{Tag:string value}||!int.TryParse(value,out var direction))return;if(LibraryGridView.Visibility==Visibility.Visible){gridItemSize=Math.Clamp(gridItemSize+direction,-3,LibraryItemSizeMaximum);UpdateLibraryGridMetrics(LibraryGridView.ActualWidth);}else{listItemSize=Math.Clamp(listItemSize+direction,0,LibraryItemSizeMaximum);UpdateLibraryListMetrics();}UpdateLibrarySizeButtons();}
    private void UpdateLibrarySizeButtons(){var size=LibraryGridView.Visibility==Visibility.Visible?gridItemSize:listItemSize;LibrarySizeDownButton.IsEnabled=size>(LibraryGridView.Visibility==Visibility.Visible?-3:0);LibrarySizeUpButton.IsEnabled=size<LibraryItemSizeMaximum;}
    private void UpdateLibraryListMetrics(){LibraryListArtworkWidth=42+2*listItemSize;LibraryListArtworkHeight=56+2*listItemSize;LibraryListRowHeight=74+2*listItemSize;}
    private void LibraryGridView_SizeChanged(object sender,SizeChangedEventArgs e)=>UpdateLibraryGridMetrics(e.NewSize.Width);
    private void UpdateLibraryGridMetrics(double availableWidth)
    {
        if(availableWidth<=0)availableWidth=MainContentHost?.ActualWidth??0;if(availableWidth<=0)return;
        const double itemSpacing=14;var usableWidth=Math.Max(0,availableWidth-24);var targetWidth=156d+9d*gridItemSize;var columns=Math.Max(1,(int)(usableWidth/(targetWidth+itemSpacing)));
        LibraryGridCardWidth=Math.Max(129,Math.Min(targetWidth,usableWidth/columns-itemSpacing));LibraryGridArtworkHeight=Math.Max(188,(LibraryGridCardWidth-20)*1.5);LibraryGridCardHeight=LibraryGridArtworkHeight+(gridItemSize<0?139:123);LibraryGridTitleFontSize=gridItemSize<=3?14:16;LibraryGridActionFontSize=13;
    }
    internal async Task RestoreLibraryUiAsync(ISettingsRepository settings)
    {
        var json=await settings.GetAsync(LibraryUiKey);if(string.IsNullOrWhiteSpace(json))return;
        LibraryUiState? state;try{state=JsonSerializer.Deserialize<LibraryUiState>(json);}catch(JsonException){return;}
        if(state is null)return;gridItemSize=Math.Clamp(state.GridSize??state.Size,-3,LibraryItemSizeMaximum);listItemSize=Math.Clamp(state.ListSize??state.Size,0,LibraryItemSizeMaximum);UpdateLibraryListMetrics();
        LibraryGameList.Visibility=state.Grid?Visibility.Collapsed:Visibility.Visible;LibraryGridView.Visibility=state.Grid?Visibility.Visible:Visibility.Collapsed;UpdateLibraryViewIndicator(state.Grid);
        UpdateLibrarySizeButtons();
        if(ViewModel.LibrarySortOptions.Contains(state.Sort))ViewModel.LibrarySort=state.Sort;if(ViewModel.LibraryFilterOptions.Contains(state.Filter))ViewModel.LibraryFilter=state.Filter;ViewModel.SearchText=state.Search??"";
        _ = Dispatcher.BeginInvoke(()=>UpdateLibraryGridMetrics(LibraryGridView.ActualWidth),DispatcherPriority.Loaded);
    }
    internal Task SaveLibraryUiAsync(ISettingsRepository settings)=>settings.SetAsync(LibraryUiKey,JsonSerializer.Serialize(new LibraryUiState(LibraryGridView.Visibility==Visibility.Visible,gridItemSize,ViewModel.LibrarySort,ViewModel.LibraryFilter,ViewModel.SearchText,gridItemSize,listItemSize)));
    private static T? FindVisualChild<T>(DependencyObject root) where T:DependencyObject{for(var index=0;index<VisualTreeHelper.GetChildrenCount(root);index++){var child=VisualTreeHelper.GetChild(root,index);if(child is T match)return match;if(FindVisualChild<T>(child) is{} nested)return nested;}return null;}
    internal bool ConfirmRgbSettingsLeave()=>RgbSettings.ConfirmLeave();
    private void ViewModel_PropertyChanged(object? sender,PropertyChangedEventArgs e)
    {
        if(e.PropertyName is nameof(MainViewModel.GoogleDriveStatus) or nameof(MainViewModel.IsLibraryLoading) or nameof(MainViewModel.LibraryLoadError))RefreshPcCloudStatus();
        if(e.PropertyName is nameof(MainViewModel.ActiveSession) or nameof(MainViewModel.ActiveSessionElapsed) or nameof(MainViewModel.ActiveSessionGameName))PublishDesktopQuickState();
        if(e.PropertyName!=nameof(MainViewModel.CurrentPage))return;
        if(ViewModel.CurrentPage!="Settings"&&!RgbSettings.ConfirmLeave()){ViewModel.CurrentPage="Settings";return;}
        if(ViewModel.CurrentPage=="Console"&&consoleShell is not null&&consoleNavigation is not null&&gamepad is not null)
        {
            ControllerRuntimeDiagnostics.Write("AutoMode",$"LegacyConsoleSuppressed; returnPage={lastDesktopPage}");
            startupIntroRequiresController=false;startupIntroRequested=true;
            ViewModel.CurrentPage=lastDesktopPage;
            Dispatcher.BeginInvoke(OpenConsoleShell,DispatcherPriority.Loaded);
            return;
        }
        if(ViewModel.CurrentPage!="Console")lastDesktopPage=ViewModel.CurrentPage;
        Dispatcher.BeginInvoke(()=>SettingsContentScroll.ScrollToTop(),DispatcherPriority.Loaded);
        if(ViewModel.IsLibrary)Dispatcher.BeginInvoke(TryShowStartupUpdatePrompt,DispatcherPriority.ContextIdle);
    }
    internal void ConfigureDesktopQuickControls(IConsoleShellService shell,IControllerControlCenterHost host)
    {
        desktopQuickControls=new(shell,()=>ViewModel.ActiveSession,()=>ViewModel.ActiveSessionGameName);desktopQuickHost=host;
        host.QuickCommandReceived+=DesktopQuickCommandReceived;
        if(gamepad is not null)gamepad.ActionPressed+=DesktopOverlayActionPressed;
        Closed+=(_,_)=>{host.QuickCommandReceived-=DesktopQuickCommandReceived;if(gamepad is not null)gamepad.ActionPressed-=DesktopOverlayActionPressed;};
        PublishDesktopQuickState();
    }
    private void DesktopOverlayActionPressed(object? sender,ConsoleAction action)
    {
        if(action!=ConsoleAction.PerformanceOverlay)return;
        Dispatcher.BeginInvoke(async()=>
        {
            if(consoleWindow is {IsLoaded:true}||desktopQuickControls is null||!ViewModel.HasActiveSession)return;
            try{await desktopQuickControls.ToggleOverlayAsync(new PerformanceOverlayService(new WindowsPerformanceHotkeySender()),true);PublishDesktopQuickState();}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidOperationException){ControllerRuntimeDiagnostics.Write("OSD",$"toggleFailed; error={ex.Message}");}
        });
    }
    private void PublishDesktopQuickState()
    {
        if(consoleWindow is {IsLoaded:true}||desktopQuickControls is null||desktopQuickHost is null)return;
        desktopQuickHost.SetQuickState(desktopQuickControls.Capture());
        if(!refreshingDesktopQuickPerformance)_=RefreshDesktopQuickPerformanceAsync();
    }
    private async Task RefreshDesktopQuickPerformanceAsync()
    {
        refreshingDesktopQuickPerformance=true;
        try{await desktopQuickControls!.RefreshPerformanceAsync();}
        catch(Exception ex){desktopQuickControls!.ReportPerformanceError(ex.Message);}
        finally{refreshingDesktopQuickPerformance=false;}
    }
    private void DesktopQuickCommandReceived(ControlCenterQuickCommand command)=>Dispatcher.BeginInvoke(async()=>
    {
        if(consoleWindow is {IsLoaded:true}||desktopQuickControls is null)return;
        try{await desktopQuickControls.ApplyAsync(command);}
        catch(Exception ex)when(ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException){desktopQuickControls.ReportPerformanceError(ex.Message);}
        PublishDesktopQuickState();
    });
    internal bool IsControllerConsoleOpen=>consoleWindow is {IsLoaded:true};
    internal bool CanExitConsoleDuringSaveProtection=>consoleWindow?.CanExitDuringSaveProtection==true;
    private bool preserveResidentDesktop;private WindowState residentDesktopState;
    internal void RequestControllerConsoleEntry()
    {
        if(consoleWindow is not null)return;
        ControllerRuntimeDiagnostics.Write("AutoMode","ControllerConfirmed; console request");
        preserveResidentDesktop=!IsVisible||WindowState==WindowState.Minimized;residentDesktopState=WindowState;startupIntroRequiresController=true;startupIntroRequested=true;
        Dispatcher.BeginInvoke(OpenConsoleShell,DispatcherPriority.Loaded);
    }
    internal void ControllerDisconnected()=>CancelStartupVibration();
    internal void RequestControllerConsoleExit(Action completed)=>Dispatcher.BeginInvoke(async ()=>
    {
        try{if(consoleWindow is {CanExitDuringSaveProtection:true} returning&&!ViewModel.HasActiveSession){if(!shellState.TryBegin(ShellSessionState.ResidentHidden))return;try{await returning.ReturnToTrayAsync();}finally{shellState.Complete(ShellSessionState.ResidentHidden);}return;}if(consoleWindow is not null)await consoleWindow.CloseControlCenterForExitAsync(!ViewModel.HasActiveSession);if(!ViewModel.HasActiveSession)await RunConsoleExitTransitionAsync(true);}
        finally{completed();}
    });

    private async void OpenConsoleShell()
    {
        if(App.IsStartupValidation)return;
        if(consoleWindow is {IsLoaded:true}){consoleWindow.Activate();return;}
        if(consoleShell is null||consoleNavigation is null||gamepad is null)return;
        if(!shellState.TryBegin(ShellSessionState.ConsoleVisible))return;if(!startupIntroRequiresController)preserveResidentDesktop=false;
        try
        {
        await consoleShell.InitializeAsync();
        if(startupIntroRequiresController&&!gamepad.IsConnected){startupIntroRequested=false;startupIntroRequiresController=false;return;}
        var targetMonitorBounds=ConsoleFullscreenWindow.GetMonitorBounds(new WindowInteropHelper(this).EnsureHandle());
        consoleWindow=new ConsoleShellWindow(ViewModel,consoleShell,consoleNavigation,consoleInput,gamepad,paths!,LaunchFromConsole,ExitConsoleMode,MinimizeConsoleToTray,RequestConsoleExitTransition,targetMonitorBounds,overlayOwnership,controllerHost,scraperSettings:scraperSettings,assets:assets,visualSelector:visualSelector,multimediaRefresh:multimediaRefresh,metadataProviders:metadataProviders);
        _=new ConsoleDesktopRenderTargetLease(this,consoleWindow);
        consoleWindow.Closed+=(_,_)=>consoleWindow=null;
        consoleWindow.Closed+=(_,_)=>{if(shellState.State==ShellSessionState.ConsoleVisible)shellState.SetStable(ShellSessionState.ResidentHidden);};
        consoleWindow.Closed+=(_,_)=>Dispatcher.BeginInvoke(TryShowStartupUpdatePrompt,DispatcherPriority.ContextIdle);
        var intro=startupIntroRequested;var requiresController=startupIntroRequiresController;startupIntroRequested=false;startupIntroRequiresController=false;activeStartupIntroRequiresController=requiresController;
        if(!intro){Hide();consoleWindow.ShowFullscreenAndFocus();await consoleWindow.WaitUntilUsableAsync();TryShowStartupUpdatePrompt();return;}
        if(startupIntroRunning)return;startupIntroRunning=true;ConsoleStartupIntroWindow? cover=null;
        try
        {
            cover=startupIntroWindow=new ConsoleStartupIntroWindow(paths!,consoleShell.Preferences,targetMonitorBounds);cover.Show();
            var media=cover.PlayAsync();_ = StartVibrationWithIntroAsync(cover);var ambient=consoleWindow.StartAmbientForStartupAsync();_ = ObserveAmbientStartupAsync(ambient);var introPresented=await cover.WaitUntilPresentedAsync();if(introPresented)Hide();consoleWindow.ShowBehindStartupIntro();var shellReady=consoleWindow.WaitUntilUsableAsync();await media;if(cover.WasCancelled||(requiresController&&gamepad.IsConnected==false)){await cover.ReleasePlaybackAsync();cover.Close();cover=null;consoleWindow.ReturnToDesktop();return;}await shellReady;ControllerRuntimeDiagnostics.Write("AutoMode",$"ConsoleShellReady; ambientCompleted={ambient.IsCompleted}");if(!introPresented)Hide();await consoleWindow.RevealAfterStartupIntroAsync();await consoleWindow.CompleteStartupIntroHandoffAsync();await consoleWindow.WaitForPresentedFrameAsync();await cover.CrossfadeToShellAsync();await cover.ReleasePlaybackAsync();cover.Close();cover=null;ControllerRuntimeDiagnostics.Write("AutoMode","ConsoleShellRevealed");
        }
        catch(Exception ex)
        {
            ControllerRuntimeDiagnostics.Write("AutoMode",$"startupIntroFallback; error={ex.GetType().Name}");if(cover is not null){await cover.ReleasePlaybackAsync();cover.Close();cover=null;}if(consoleWindow is not null){consoleWindow.Opacity=1;await consoleWindow.CompleteStartupIntroHandoffAsync();}
        }
        finally{startupIntroWindow=null;activeStartupIntroRequiresController=false;startupIntroRunning=false;_ = Dispatcher.BeginInvoke(TryShowStartupUpdatePrompt,DispatcherPriority.ContextIdle);}
        }
        finally{if(consoleWindow is {IsLoaded:true})shellState.Complete(ShellSessionState.ConsoleVisible);else shellState.Cancel(ShellSessionState.ConsoleVisible);}
    }
    private static async Task ObserveAmbientStartupAsync(Task ambient)
    {
        try{await ambient.ConfigureAwait(false);ControllerRuntimeDiagnostics.Write("AutoMode","AmbientStartupCompleted");}
        catch(Exception ex){ControllerRuntimeDiagnostics.Write("AutoMode",$"AmbientStartupFailed; error={ex.GetType().Name}");}
    }
    private void StartConsoleStartupVibration()
    {
        if(gamepad is not IConsoleStartupVibrationProvider vibration||startupVibrationCancellation is not null)return;
        var cancellation=new CancellationTokenSource();startupVibrationCancellation=cancellation;_ = RunAsync();
        async Task RunAsync(){try{await vibration.PlayConsoleStartupVibrationAsync(cancellation.Token);}finally{Interlocked.CompareExchange(ref startupVibrationCancellation,null,cancellation);cancellation.Dispose();}}
    }
    private async Task StartVibrationWithIntroAsync(ConsoleStartupIntroWindow intro){if(await intro.WaitUntilPlaybackStartedAsync()&&!intro.WasCancelled&&gamepad?.IsConnected==true)StartConsoleStartupVibration();}
    private void CancelStartupVibration()=>Volatile.Read(ref startupVibrationCancellation)?.Cancel();
    private async void CancelStartupIntroOrExit()=>await RunConsoleExitTransitionAsync(true);
    private async void RequestConsoleExitTransition()=>await RunConsoleExitTransitionAsync(false);
    private async Task RunConsoleExitTransitionAsync(bool controllerTriggered){CancelStartupVibration();if(startupIntroRunning&&startupIntroWindow is not null){if(!controllerTriggered||activeStartupIntroRequiresController)startupIntroWindow.Cancel();return;}if(consoleWindow is null||!shellState.TryBegin(ShellSessionState.ResidentHidden))return;ConsoleStartupIntroWindow? exitCover=null;try{await consoleWindow.CloseControlCenterForExitAsync();exitCover=ConsoleStartupIntroWindow.CreateExit(paths!,consoleWindow.TargetMonitorBounds);exitCover.Show();await exitCover.PlayAsync();if(consoleWindow is {IsLoaded:true}){consoleWindow.Opacity=0;await consoleWindow.ReturnToTrayAsync();}await exitCover.ReleasePlaybackAsync();exitCover.Close();exitCover=null;}catch(Exception ex){ControllerRuntimeDiagnostics.Write("AutoMode",$"consoleExitFallback; error={ex.GetType().Name}");if(consoleWindow is {IsLoaded:true})await consoleWindow.ReturnToTrayAsync();}finally{if(exitCover is not null){await exitCover.ReleasePlaybackAsync();exitCover.Close();}shellState.Complete(ShellSessionState.ResidentHidden);}}
    private void LaunchFromConsole(LibraryGameItem item)=>PlayGame_Click(new Button{DataContext=item},new RoutedEventArgs());
    private void ExitConsoleMode(){if(preserveResidentDesktop){Hide();WindowState=residentDesktopState;preserveResidentDesktop=false;shellState.SetStable(ShellSessionState.ResidentHidden);return;}ViewModel.CurrentPage="Library";Show();if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;Activate();shellState.SetStable(ShellSessionState.DesktopVisible);}
    private void MinimizeConsoleToTray(){ViewModel.CurrentPage="Library";ShowInTaskbar=false;Hide();shellState.SetStable(ShellSessionState.ResidentHidden);}
    internal void EnterConsoleMode()=>ViewModel.CurrentPage="Console";
    internal void RestoreConsolePresentation(){if(!ViewModel.HasActiveSession&&consoleWindow is {IsLoaded:true})consoleWindow.ShowFullscreenAndFocus();}
    internal async Task<bool> RunConsoleVisualValidationAsync(string outputDirectory)
    {
        try{ViewModel.CurrentPage="Console";for(var attempt=0;attempt<40&&consoleWindow is null;attempt++)await Task.Delay(100);if(consoleWindow is null)return false;await consoleWindow.CaptureResolutionsAsync(outputDirectory);consoleWindow.Close();return Directory.GetFiles(outputDirectory,"console-*.png").Length==3;}catch{return false;}
    }
    internal async Task<bool> RunV043VisualValidationAsync(string outputDirectory)
    {
        try
        {
            Directory.CreateDirectory(outputDirectory);await ViewModel.RefreshAsync();await Task.Delay(200);
            var first=new FirstRunWindow(firstRun,App.IsDemo,windowTheme,ViewModel.GoogleDriveAccountService,ViewModel.RemoteLibraryService);first.Show();await Task.Delay(120);
            CaptureSet(first,"first-run",outputDirectory);first.ShowDriveForValidation();await Task.Delay(80);CaptureSet(first,"google-drive",outputDirectory);first.Close();
            ViewModel.CurrentPage="Library";UpdateLayout();CaptureSet(this,"desktop-library",outputDirectory);CaptureSet(this,"installed-game",outputDirectory);CaptureSet(this,"not-installed-game",outputDirectory);
            var draft=ViewModel.CreateDraft(new GameCandidate{SuggestedName="Juego de validación visual",Kind=LaunchTargetKind.Manual,DetectionSource="Visual"});
            var add=new AddGameWizardWindow(draft.Game,draft.Installation,windowTheme);add.Show();await Task.Delay(120);CaptureSet(add,"add-game",outputDirectory);add.Close();
            ViewModel.CurrentPage="Console";for(var attempt=0;attempt<40&&consoleWindow is null;attempt++)await Task.Delay(100);if(consoleWindow is null)return false;
            await consoleWindow.CaptureV043ScenariosAsync(outputDirectory);consoleWindow?.Close();
            return Directory.GetFiles(outputDirectory,"*.png").Length>=66;
        }
        catch(Exception ex){logger.LogError(ex,"Falló la validación visual v0.4.3.");return false;}
    }
    private static void CaptureSet(FrameworkElement element,string scenario,string outputDirectory)
    {
        foreach(var size in new[]{(1280,720),(1920,1080),(2560,1440)})
        {
            element.Measure(new Size(size.Item1,size.Item2));element.Arrange(new Rect(0,0,size.Item1,size.Item2));element.UpdateLayout();
            var bitmap=new RenderTargetBitmap(size.Item1,size.Item2,96,96,PixelFormats.Pbgra32);bitmap.Render(element);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream=File.Create(Path.Combine(outputDirectory,$"{scenario}-{size.Item1}x{size.Item2}.png"));encoder.Save(stream);
        }
    }
    protected override void OnClosed(EventArgs e){StopDesktopLaunchPresentation();nativeWindowSource?.RemoveHook(NativeWindowProc);nativeWindowSource=null;CancelStartupVibration();controllerMonitor?.Dispose();base.OnClosed(e);}
    private async void CheckDriveOnActivation(object? sender,EventArgs e)
    {
        // An open editor or dialog is left alone; the next activation checks again.
        if(App.IsRepairSimulation||integratedEditor is not null||!IsVisible||OwnedWindows.Count>0)return;
        await ViewModel.CheckInstallationsOnDiskAsync();
        await ViewModel.CheckDriveForChangesAsync(DateTimeOffset.UtcNow);
    }
    private async void Window_Loaded(object sender,RoutedEventArgs e)
    {
        Activated-=CheckDriveOnActivation;Activated+=CheckDriveOnActivation;
        RefreshPcStorage();
        var updateCheck=ViewModel.CheckForUpdatesAtStartupAsync();
        _=ObserveStartupUpdateCheckAsync(updateCheck);
        try
        {
            await ViewModel.WaitForFirstFrameAsync();await Dispatcher.Yield(DispatcherPriority.Background);await ViewModel.EnsureInitialRefreshAsync();initialLibraryReady=true;StartupTiming.Mark("LibraryReady");if(visualSelector is not null)VisualPreviewImageCache.QueueLibraryWarmup(ViewModel.LibraryGames.Select(value=>value.Game),visualSelector);TryShowStartupUpdatePrompt();
            if(App.IsRepairSimulation)return;var recovered=await ViewModel.RecoverRemoteLibraryAsync();if(recovered is{Imported:>0})ThemedDialogWindow.Show("Biblioteca recuperada",recovered.Message+".\n\nLos juegos aparecen como no instalados hasta que localices su ejecutable; no se han recuperado rutas del otro PC.",owner:this);
        }
        catch(Exception ex){logger?.LogWarning(ex,"La biblioteca remota no pudo recuperarse durante este inicio.");}
    }
    private async Task ObserveStartupUpdateCheckAsync(Task<UpdateCheckResult?> updateCheck)
    {
        try
        {
            var result=await updateCheck;if(result?.Manifest is {} manifest&&!await ViewModel.ShouldNotifyUpdateAsync(manifest.Version))return;await Dispatcher.InvokeAsync(()=>{startupUpdatePrompt.Queue(result);TryShowStartupUpdatePrompt();},DispatcherPriority.ContextIdle);
        }
        catch(Exception ex){logger?.LogDebug(ex,"La entrega visual de la comprobación automática de actualización no pudo completarse.");}
    }
    internal async Task OpenUpdateAboutAndStartAsync()
    {
        OpenUpdateAbout();
        await ViewModel.StartUpdateFromNoticeAsync();
    }
    internal void OpenUpdateAbout()
    {
        StartupUpdateDialog.Visibility=Visibility.Collapsed;
        if(consoleWindow is {IsLoaded:true} console){console.OpenUpdateAbout();return;}
        ViewModel.CurrentPage="About";
    }
    internal void DeliverPendingUpdateNotice()=>TryShowStartupUpdatePrompt();
    private void TryShowStartupUpdatePrompt()
    {
        if(App.IsStartupValidation)return;
        var transitionActive=startupIntroRunning||shellState.State==ShellSessionState.Transitioning;
        var native=UpdateNoticePreferences.UseBackgroundPanel(IsActive&&IsVisible&&WindowState!=WindowState.Minimized,consoleWindow is {IsLoaded:true,IsActive:true},ViewModel.HasActiveSession);
        if(native)
        {
            var app=(App)Application.Current;
            if(!initialLibraryReady||transitionActive||!app.CanNotifyUpdates)return;
            if(startupUpdatePrompt.TryTake(true,true,false,out var backgroundUpdate)&&backgroundUpdate?.Manifest is {} manifest)
            {app.NotifyUpdate(manifest.Version);}
            return;
        }
        if(consoleWindow is {IsLoaded:true} console)
        {
            if(startupUpdatePrompt.TryTakeForConsole(console.IsUsable,transitionActive,out var consoleUpdate)&&consoleUpdate?.Manifest is not null){console.PresentStartupUpdate(consoleUpdate,true);_=ViewModel.RecordUpdateNoticeAsync();}
            return;
        }
        var desktopInteractive=IsVisible&&WindowState!=WindowState.Minimized&&!OwnedWindows.Cast<Window>().Any(value=>value.IsVisible);
        if(!startupUpdatePrompt.TryTake(initialLibraryReady&&ViewModel.IsLibrary,desktopInteractive,transitionActive,out var update)||update?.Manifest is null)return;
        StartupUpdateDialog.Present(update.Manifest.Version,update.Notes);_=ViewModel.RecordUpdateNoticeAsync();
    }
    private void Console_PreviewKeyDown(object sender,KeyEventArgs e)
    {
        if(DesktopLaunchExperience.Visibility==Visibility.Visible){DesktopLaunchExperience.HandleKey(e);return;}
        if(!ViewModel.IsConsole)return;
        switch(consoleInput.FromKeyboard(e.Key))
        {
            case ConsoleAction.Left: MoveFocus(new TraversalRequest(FocusNavigationDirection.Left));e.Handled=true;break;
            case ConsoleAction.Right: MoveFocus(new TraversalRequest(FocusNavigationDirection.Right));e.Handled=true;break;
            case ConsoleAction.Up: MoveFocus(new TraversalRequest(FocusNavigationDirection.Up));e.Handled=true;break;
            case ConsoleAction.Down: MoveFocus(new TraversalRequest(FocusNavigationDirection.Down));e.Handled=true;break;
            case ConsoleAction.Back: ViewModel.CurrentPage="Library";e.Handled=true;break;
            case ConsoleAction.Copies: ViewModel.CurrentPage="Profiles";e.Handled=true;break;
            case ConsoleAction.Search: ViewModel.CurrentPage="Library";e.Handled=true;break;
            case ConsoleAction.NextPage: SettingsContentScroll.PageDown();e.Handled=true;break;
            case ConsoleAction.PreviousPage: SettingsContentScroll.PageUp();e.Handled=true;break;
            case ConsoleAction.Menu: ThemedDialogWindow.Show("Menú rápido","Continuar · Biblioteca · Copias y conflictos · Ajustes · Salir del modo consola",owner:this);e.Handled=true;break;
        }
    }
    private void Window_KeyDown(object sender,System.Windows.Input.KeyEventArgs e){if(!ViewModel.IsConsole)return;if(e.Key==Key.Escape){ViewModel.CurrentPage="Library";e.Handled=true;return;}if(e.Key==Key.X){ViewModel.CurrentPage="Profiles";e.Handled=true;return;}if(e.Key==Key.Y){ViewModel.CurrentPage="Library";e.Handled=true;return;}if(e.Key==Key.M){ThemedDialogWindow.Show("Menu rapido","Continuar · Biblioteca · Copias y conflictos · Ajustes rapidos · Salir del modo consola",owner:this);e.Handled=true;}}
    private void OpenWizard_Click(object sender,RoutedEventArgs e)=>new FirstRunWindow(firstRun,App.IsDemo,windowTheme,ViewModel.GoogleDriveAccountService,ViewModel.RemoteLibraryService){Owner=this}.ShowDialog();
    private void OpenKnownSavePaths_Click(object sender,RoutedEventArgs e)=>new KnownSavePathsWindow(ViewModel.KnownSavePathKnowledge,ViewModel.UpdateKnownSavePathsAsync,windowTheme){Owner=this}.ShowDialog();
    private void OpenExternalLink_Click(object sender,RoutedEventArgs e){if(sender is FrameworkElement{Tag:string url})Process.Start(new ProcessStartInfo(url){UseShellExecute=true});}
    internal Task RefreshAfterFirstRunAsync()=>ViewModel.RefreshAfterFirstRunAsync();
    internal void ShowLibraryAndActivate(){ViewModel.CurrentPage="Library";ShowInTaskbar=true;if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;Show();Activate();Dispatcher.BeginInvoke(()=>{LibraryConsoleButton.Focus();TryShowStartupUpdatePrompt();},DispatcherPriority.Input);}
    private Task<bool> ShowIntegratedEditorAsync(Game game,GameInstallation installation)
    {
        var completion=new TaskCompletionSource<bool>();integratedEditor=new GameEditorWindow(game,installation,assets,windowTheme,launchTargets,visualSelector,multimediaRefresh){Owner=this};
        if(ViewModel.LibraryGames.FirstOrDefault(item=>item.Game.Id==game.Id) is{} existing)integratedEditor.ConfigureSaveFolder(SaveFolderChangeWorkflow.CurrentPath(ViewModel,game.Id),async()=>{var dialog=new OpenFolderDialog{Title="Cambiar carpeta de partidas",Multiselect=false};if(dialog.ShowDialog(this)==true)await SaveFolderChangeWorkflow.ConfigureAsync(ViewModel,existing,dialog.FolderName,this,logger);return SaveFolderChangeWorkflow.CurrentPath(ViewModel,game.Id);});
        integratedEditor.IntegratedCompleted+=Finish;IntegratedEditorHost.Content=integratedEditor.DetachForIntegratedHost();DesktopPages.Visibility=Visibility.Collapsed;IntegratedEditorHost.Visibility=Visibility.Visible;
        void Finish(bool saved){if(integratedEditor is not null)integratedEditor.IntegratedCompleted-=Finish;IntegratedEditorHost.Content=null;IntegratedEditorHost.Visibility=Visibility.Collapsed;DesktopPages.Visibility=Visibility.Visible;integratedEditor=null;ShowLibraryAndActivate();completion.TrySetResult(saved);}
        return completion.Task;
    }
    private void ChooseDiscoveryFolder_Click(object sender,RoutedEventArgs e){var dialog=new OpenFolderDialog{Title="Selecciona una carpeta de accesos directos o juegos",Multiselect=false};if(dialog.ShowDialog(this)==true)ViewModel.DiscoveryFolder=dialog.FolderName;}
    private async void NewSearch_Click(object sender,RoutedEventArgs e){await ViewModel.NewSearchAsync();DiscoveryFolderInput.Focus();}
    private void RestartDemo_Click(object sender,RoutedEventArgs e){if(!ThemedDialogWindow.Show("Reiniciar en modo Demo","Demo usa SQLite, audit trail, assets y rutas separados. Se cerrará limpiamente esta instancia y se abrirá el mismo EXE con --demo.",true,this))return;if(!App.RestartInMode(true,false,out var error))ThemedDialogWindow.Show("No se pudo iniciar Demo",error??"Error desconocido.",owner:this);}
    private void RestartNormal_Click(object sender,RoutedEventArgs e){if(!ThemedDialogWindow.Show("Salir del modo Demo","Se cerrará esta instancia Demo y se reiniciará el mismo EXE en modo normal. Los datos Demo permanecerán separados.",true,this))return;if(!App.RestartInMode(false,false,out var error))ThemedDialogWindow.Show("No se pudo reiniciar",error??"Error desconocido.",owner:this);}
    private void ResetDemo_Click(object sender,RoutedEventArgs e){if(!ThemedDialogWindow.Show("RESTABLECER SOLO DATOS DEMO","Se eliminará exclusivamente %LOCALAPPDATA%\\SynCore\\Demo\\ y se reiniciará Demo limpio. No se tocarán la biblioteca normal, Legacy, saves ni junctions. ¿Continuar?",true,this))return;if(!App.RestartInMode(true,true,out var error))ThemedDialogWindow.Show("No se pudo restablecer Demo",error??"Error desconocido.",owner:this);}
    private async void AddManualFile_Click(object sender,RoutedEventArgs e)
    {
        var dialog=LauncherFileDialogFactory.CreateAddGameDialog();if(dialog.ShowDialog(this)!=true)return;
        var candidate=await ViewModel.InspectManualAsync(dialog.FileName);if(candidate.Warnings.Any(value=>value.Contains("Windows",StringComparison.OrdinalIgnoreCase))){ThemedDialogWindow.Show("Destino bloqueado",string.Join("\n",candidate.Warnings),owner:this);return;}
        Game? restore=null;Game? recoveredLink=null;AddGameWizardWindow wizard;
        while(true)
        {
            var draft=ViewModel.CreateDraft(candidate);wizard=new AddGameWizardWindow(draft.Game,draft.Installation,candidate,metadataProviders,windowTheme,paths,multimediaRefresh,visualSelector,assets){Owner=this};wizard.RememberedSetupLookup=ViewModel.FindRememberedSetupAsync;if(wizard.ShowDialog()!=true)return;
            Game? matched=null;if(wizard.ConfirmedCandidate?.IsRemoteCandidate==true)matched=await ViewModel.FindGameByExternalIdentityAsync(wizard.ConfirmedCandidate.ProviderId!,wizard.ConfirmedCandidate.ExternalId!);else if(candidate.DuplicateGameId is{ } matchedId)matched=await ViewModel.GetMatchedGameAsync(matchedId);
            if(matched is not null&&!matched.IsRemovedFromLibrary)
            {
                if(await ViewModel.IsInstalledOnThisDeviceAsync(matched.Id)){ThemedDialogWindow.Show("Juego ya añadido","Esta edición ya pertenece a un juego activo de la biblioteca. No se creará una ficha duplicada.",owner:this);return;}
                if(!ThemedDialogWindow.Show("Juego encontrado","Este juego ya se recuperó de Google Drive, pero todavía no estaba instalado en este equipo. Puedes vincular esta instalación al GameId existente sin crear una ficha duplicada.",true,this,"Vincular instalación","Elegir otra edición"))continue;
                recoveredLink=matched;wizard.Game.Id=matched.Id;wizard.Installation.GameId=matched.Id;break;
            }
            if(matched?.IsRemovedFromLibrary==true){if(!ThemedDialogWindow.Show("Juego encontrado","Este juego ya estuvo en tu biblioteca y conserva datos anteriores. Puedes restaurarlo sin crear una ficha duplicada. También puedes volver para elegir otra edición.",true,this,"Restaurar juego","Elegir otra edición"))continue;restore=matched;}
            else{restore=await ViewModel.FindRestorableGameAsync(wizard.Game);if(restore is not null&&!ThemedDialogWindow.Show("Juego encontrado","Este juego ya estuvo en tu biblioteca y conserva datos anteriores. Puedes restaurarlo sin crear una ficha duplicada. También puedes volver para elegir otra edición.",true,this,"Restaurar juego","Elegir otra edición"))continue;}
            if(restore is not null){wizard.Game.Id=restore.Id;wizard.Installation.GameId=restore.Id;}break;
        }
        try{if(recoveredLink is not null)await ViewModel.LinkRecoveredGameAsync(recoveredLink,wizard.Installation);else if(restore is not null)await ViewModel.RestoreGameAsync(wizard.Game,wizard.Installation);else await ViewModel.SaveGameAsync(wizard.Game,wizard.Installation);ShowLibraryAndActivate();}
        catch(Exception ex){logger.LogError(ex,"No se pudo persistir la restauración local del juego {GameId}.",wizard.Game.Id);ThemedDialogWindow.Show("No se pudo restaurar el juego","La restauración no se completó, pero SYNCORE puede continuar abierto.",owner:this);ShowLibraryAndActivate();return;}
        if(wizard.SavePath is not null)
        {
            var association=await ViewModel.AssociateSaveAsync(wizard.Game.Id,wizard.SavePath,false);
            if(association.Status==SaveProfileAssociationStatus.ConfirmationRequired&&ThemedDialogWindow.Show("Confirmar carpeta de partidas",association.Message,true,this,"Proteger carpeta","Cancelar"))association=await ViewModel.AssociateSaveAsync(wizard.Game.Id,wizard.SavePath,true);
            if(association.Status==SaveProfileAssociationStatus.Associated&&association.Profile is not null)
            {
                var protectedResult=await ViewModel.PrepareJunctionAsync(association.Profile);
                ThemedDialogWindow.Show(protectedResult.Success?"Juego añadido y protegido":"Juego añadido; protección pendiente",protectedResult.Message,owner:this);
            }
            else ThemedDialogWindow.Show("Juego añadido; protección pendiente",association.Message,owner:this);
        }
    }
    private async void AddManualInfo_Click(object sender,RoutedEventArgs e){await PreviewAndSaveAsync(new GameCandidate{SuggestedName="Nuevo juego",Kind=LaunchTargetKind.Manual,DetectionSource="Manual",Confidence=CandidateConfidence.Low});}
    private void GameCopies_Click(object sender,RoutedEventArgs e)
    {
        if(sender is not FrameworkElement{DataContext:LibraryGameItem item})return;
        var status=ViewModel.CloudGames.FirstOrDefault(value=>value.GameId==item.Game.Id);
        var message=status is null
            ?"Aún no hay copias configuradas para este juego. La partida local no se modificará."
            :$"Estado: {status.Overall}\nPartida local: {status.LocalProtection}\nNube: {status.Cloud}\n\nCurrent y Previous se conservan mediante el motor estable.";
        ThemedDialogWindow.Show($"Copias de {item.Game.Name}",message,owner:this);
    }
    private async void RepairSynchronization_Click(object sender,RoutedEventArgs e)
    {
        if(sender is not FrameworkElement{DataContext:LibraryGameItem item})return;
        var repairControl=sender as Control;if(repairControl is not null)repairControl.IsEnabled=false;
        try
        {
            await ReviewAndRepairCloudConflictAsync(item,this);
        }
        catch(Exception ex){ThemedDialogWindow.Show("No se pudo reparar la sincronización",ex.Message,owner:this);}
        finally{if(repairControl is not null)repairControl.IsEnabled=true;}
    }
    private void GameMore_Click(object sender,RoutedEventArgs e)
    {
        if(sender is not FrameworkElement source||source.DataContext is not LibraryGameItem item)return;
        var menu=new ContextMenu();
        MenuItem Add(string title,RoutedEventHandler action){var entry=new MenuItem{Header=title,DataContext=item};entry.Click+=action;menu.Items.Add(entry);return entry;}
        Add("Ver detalles",ViewGame_Click);Add("Editar",EditGame_Click);menu.Items.Add(new Separator());Add("Localizar instalación",LocateExecutable_Click);if(item.CanRetryOldSaveImport)Add("Reintentar importación",RetryOldSaveImport_Click);Add(item.NeedsProtectionRecovery?"Reparar protección":item.RequiresImportedConfiguration?"Configurar en este equipo":"Configurar protección de partidas",item.NeedsProtectionRecovery||item.RequiresImportedConfiguration?ConfigureThisDevice_Click:AssociateSave_Click);if(item.HasRemoteRepairPending)Add("Reparar sincronización",RepairSynchronization_Click);if(item.CanRepairSaveHealth)menu.Items.Add(new MenuItem{Header=item.SaveHealthRepairText,Command=ViewModel.RepairSaveHealthCommand,CommandParameter=item});Add("Crear acceso directo protegido",CreateProtectedShortcut_Click);menu.Items.Add(new Separator());
        var remove=Add("Quitar de la biblioteca",(_,_)=>ViewModel.RemoveFromLibraryCommand.Execute(item));remove.SetResourceReference(StyleProperty,"DangerMenuItemStyle");
        source.ContextMenu=menu;menu.PlacementTarget=source;menu.IsOpen=true;
    }
    private void RemoveGame_Click(object sender,RoutedEventArgs e){if(sender is FrameworkElement{DataContext:LibraryGameItem item})ViewModel.RemoveFromLibraryCommand.Execute(item);}
    private async void CreateProtectedShortcut_Click(object sender,RoutedEventArgs e)
    {
        if(sender is not FrameworkElement{DataContext:LibraryGameItem item})return;
        var message="Para máxima protección de tus partidas, inicia el juego desde SYNCORE o desde un acceso directo protegido creado por SYNCORE.\n\nOtros launchers seguirán funcionando mientras el junction esté correcto, pero no pueden garantizar una reparación previa.";
        if(!ThemedDialogWindow.Show("Crear acceso directo protegido",message,true,this,"Crear acceso directo","Cancelar"))return;
        var result=await protectedShortcuts.CreateAsync(item.Game);ThemedDialogWindow.Show(result.Success?"Acceso directo protegido creado":"No se pudo crear el acceso directo",result.Success?result.Message+"\n\n"+result.ShortcutPath:result.Message,owner:this);
    }
    private async void AddUri_Click(object sender,RoutedEventArgs e){if(string.IsNullOrWhiteSpace(ViewModel.ManualUri)){ThemedDialogWindow.Show("URI requerida","Introduce una URI o protocolo registrado.",owner:this);return;}await PreviewAndSaveAsync(await ViewModel.InspectManualAsync(ViewModel.ManualUri));}
    private async Task PreviewAndSaveAsync(GameCandidate candidate){if(candidate.Warnings.Any(value=>value.Contains("Windows",StringComparison.OrdinalIgnoreCase))){ThemedDialogWindow.Show("Destino bloqueado",string.Join("\n",candidate.Warnings),owner:this);return;}if((candidate.Confidence is CandidateConfidence.Low or CandidateConfidence.Ignored||candidate.Warnings.Count>0)&&!ThemedDialogWindow.Show("Revisión requerida",string.Join("\n",candidate.Warnings.Append("El destino no se ejecutará. ¿Continuar con la edición manual?")),true,this))return;var draft=ViewModel.CreateDraft(candidate);if(await ShowIntegratedEditorAsync(draft.Game,draft.Installation))await ViewModel.SaveGameAsync(draft.Game,draft.Installation);}
    private async void EditGame_Click(object sender,RoutedEventArgs e)
    {
        if(sender is not FrameworkElement{DataContext:LibraryGameItem item})return;
        var game=Clone(item.Game);var installation=item.Installation is null?new GameInstallation{GameId=game.Id,DeviceId=library.CurrentDeviceId}:Clone(item.Installation);
        AddGameWizardWindow editor;
        try{editor=AddGameWizardWindow.ForEditing(game,installation,metadataProviders,windowTheme,paths!,multimediaRefresh,visualSelector,assets,launchTargets);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
        {
            logger.LogError(ex,"No se pudo preparar la edición del juego {GameId}.",game.Id);
            ThemedDialogWindow.Show("No se puede editar ahora","No se pudo guardar una copia de las imágenes actuales, así que la ficha no se ha abierto. "+ex.Message,owner:this);return;
        }
        editor.Owner=this;
        editor.ConfigureEditSaveFolder(SaveFolderChangeWorkflow.CurrentPath(ViewModel,game.Id),async()=>{var dialog=new OpenFolderDialog{Title="Cambiar carpeta de partidas",Multiselect=false};if(dialog.ShowDialog(editor)==true)await SaveFolderChangeWorkflow.ConfigureAsync(ViewModel,item,dialog.FolderName,editor,logger);return SaveFolderChangeWorkflow.CurrentPath(ViewModel,game.Id);});
        if(editor.ShowDialog()!=true)await ViewModel.RestoreCardLogoAsync(item.Game);
        else if(editor.LaunchChanged)await ViewModel.SaveGameAsync(game,installation);
        else await ViewModel.SaveCardAsync(game);
        ShowLibraryAndActivate();
    }
    private async void ViewGame_Click(object sender,RoutedEventArgs e){if(sender is not FrameworkElement{DataContext:LibraryGameItem item})return;var session=item.ActiveSession??item.LastSession;var sessionText=session is null?"Sin sesiones registradas":$"{session.Status} · {MainViewModel.FormatDuration(session.Duration)} · {session.StartUtc.ToLocalTime():g}";if(ThemedDialogWindow.Show(item.Game.Name,$"{item.InstallationState}\n\nINSTALACIÓN\nTipo: {item.LaunchType}\nDestino: {item.Installation?.LaunchPath??item.Installation?.ShortcutPath??item.Installation?.ExecutablePath??"Sin destino local"}\nProceso principal: {item.Installation?.MainProcessName??item.Game.MainProcessName??"Sin configurar"}\n\nACTIVIDAD\nSesión actual/última: {sessionText}\n{item.PlayTimeText}\n\nCATEGORÍAS\n{item.CategoriesText}\n\nDESCRIPCIÓN\n{item.Game.ShortDescription??item.Game.Description??"Sin descripción."}",true,this,"Historial de partidas","Cerrar",gameDetails:true))await ViewModel.ShowProtectedSaveHistoryAsync(item,this);}
    private void EditCandidate_Click(object sender,RoutedEventArgs e){if(sender is not FrameworkElement{DataContext:GameCandidate candidate})return;var draft=ViewModel.CreateDraft(candidate);var editor=new GameEditorWindow(draft.Game,draft.Installation,assets,windowTheme,launchTargets,visualSelector,multimediaRefresh){Owner=this};if(editor.ShowDialog()!=true)return;candidate.SuggestedName=editor.Game.Name;candidate.LaunchPath=editor.Installation.LaunchPath;candidate.ResolvedExecutablePath=editor.Installation.ResolvedExecutablePath;candidate.ResolvedTarget=editor.Installation.ResolvedExecutablePath??editor.Game.LaunchUri;candidate.Arguments=editor.Game.Arguments;candidate.WorkingDirectory=editor.Game.WorkingDirectory;candidate.MainProcessName=editor.Game.MainProcessName;candidate.IconPath=editor.Game.IconPath;candidate.Warnings.Add("Candidato editado por el usuario.");ViewModel.RefreshCandidate(candidate);}
    private async void UpdateGameMultimedia_Click(object sender,RoutedEventArgs e)
    {
        if(multimediaRefresh is null||sender is not MenuItem{DataContext:LibraryGameItem item} entry)return;entry.IsEnabled=false;ViewModel.SetRepairStatus("Buscando nuevas imágenes…");
        try
        {
            var game=Clone(item.Game);var installation=item.Installation is null?new GameInstallation{GameId=game.Id,DeviceId=library.CurrentDeviceId}:Clone(item.Installation);var result=await multimediaRefresh.RefreshAsync(game);await ViewModel.SaveGameAsync(game,installation);ViewModel.SetRepairStatus(result.Message);
        }
        catch(Exception ex){ViewModel.SetRepairStatus("No se pudo actualizar la multimedia: "+ex.Message);}
        finally{entry.IsEnabled=true;}
    }
    private void UseExistingCandidate_Click(object sender,RoutedEventArgs e){if(sender is not FrameworkElement{DataContext:GameCandidate candidate}||candidate.DuplicateGameId is null)return;candidate.DuplicateResolution=DuplicateResolution.UseExisting;candidate.IsSelected=true;candidate.IsIgnored=false;candidate.Warnings.Add("Se asociará la instalación al registro existente.");ViewModel.RefreshCandidate(candidate);}
    private void AddEditionCandidate_Click(object sender,RoutedEventArgs e){if(sender is not FrameworkElement{DataContext:GameCandidate candidate})return;candidate.DuplicateResolution=DuplicateResolution.AddSeparate;candidate.IsSelected=true;candidate.IsIgnored=false;candidate.Warnings.Add("Se añadirá como otra edición o instalación independiente.");ViewModel.RefreshCandidate(candidate);}
    private async void AssociateSave_Click(object sender,RoutedEventArgs e){if(sender is FrameworkElement{DataContext:LibraryGameItem item})await AssociateSaveAsync(item);}
    private async Task AssociateSaveAsync(LibraryGameItem item)
    {
        if(ViewModel.IsSaveAssociationBusy)return;
        if(item.NeedsProtectionRecovery){OpenConfigureThisDevice(item);return;}
        var dialog=new OpenFolderDialog{Title="Selecciona una ruta candidata de saves",Multiselect=false};if(dialog.ShowDialog(this)!=true)return;
        await SaveFolderChangeWorkflow.ConfigureAsync(ViewModel,item,dialog.FolderName,this,logger);
    }
    private async void PrepareJunction_Click(object sender,RoutedEventArgs e)
    {
        if(sender is not FrameworkElement{DataContext:SaveProfile profile})return;if(App.IsDemo){ThemedDialogWindow.Show("Demo protegido","Demo usa junction y proveedor simulados; no crea enlaces ni escribe en carpetas remotas reales.",owner:this);return;}try{var source=profile.NormalizedPath??profile.OriginalPathTemplate;var target=ViewModel.GetControlledCachePath(profile);var files=Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories).Select(path=>new FileInfo(path)).ToArray();var preview=$"Juego: {profile.DisplayGameName}\nRuta usada por el juego: {source}\nCaché local controlada: {target}\nArchivos: {files.Length}\nTamaño: {files.Sum(value=>value.Length):N0} bytes\nClasificación: {profile.SafetyLevel}\nSnapshot: copia local completa con manifest y SHA-256\n\nAcción real: snapshot → staging → caché local → backup del origen → junction NTFS → verificación.\nEl juego nunca apuntará directamente a la carpeta remota.";if(!ThemedDialogWindow.Show("Preparar caché local-first",preview,true,this,"Crear junction seguro","Cancelar"))return;var result=await ViewModel.PrepareJunctionAsync(profile,target);ThemedDialogWindow.Show(result.Success?"Caché local activa":"Operación bloqueada",result.Message+(result.Warnings.Count>0?"\n\n"+string.Join("\n",result.Warnings):""),owner:this);}
        catch(Exception ex){logger.LogError(ex,"Fallo controlado al preparar junction para {ProfileId}.",profile.Id);ThemedDialogWindow.Show("Operación bloqueada",ex.Message,owner:this);}
    }
    private async void ConfigureSync_Click(object sender,RoutedEventArgs e){if(sender is not FrameworkElement{DataContext:SaveProfile profile})return;if(string.IsNullOrWhiteSpace(profile.LocalCachePath)&&!App.IsDemo){ThemedDialogWindow.Show("Caché requerida","Prepara primero la caché local y su junction desde Partidas.",owner:this);return;}var dialog=new OpenFolderDialog{Title="Selecciona una carpeta local o sincronizada por una herramienta de nube",Multiselect=false};if(dialog.ShowDialog(this)!=true)return;var message=$"Proveedor: carpeta del sistema de archivos\nDestino remoto: {dialog.FolderName}\nCaché local: {profile.LocalCachePath}\n\nPuedes elegir una carpeta local o una carpeta transportada por una herramienta de nube. Para la API directa usa el botón Google Drive directo.\n\nLa carpeta remota no será usada directamente por el juego y no se borrarán archivos ajenos.";if(!ThemedDialogWindow.Show("Configurar destino remoto",message,true,this,"Validar y configurar","Cancelar"))return;var result=await ViewModel.ConfigureSyncAsync(profile,dialog.FolderName,true);ThemedDialogWindow.Show(result.Success?"Proveedor configurado":"Configuración bloqueada",result.Message,owner:this);await ViewModel.RefreshAsync();}
    private async void ConfigureGoogleDrive_Click(object sender,RoutedEventArgs e){if(sender is not FrameworkElement{DataContext:SaveProfile profile}||ViewModel.IsGoogleDriveConfigurationBusy)return;if(string.IsNullOrWhiteSpace(profile.LocalCachePath)&&!App.IsDemo){ThemedDialogWindow.Show("Caché requerida","Prepara primero la caché local y su junction desde Partidas.",owner:this);return;}if(!ThemedDialogWindow.Show("Configurar o reparar Google Drive",$"Se han detectado recursos de una migración anterior.\n\nSYNCORE puede consolidarlos y completar la estructura sin borrar partidas. Los datos se unirán en la estructura principal y los contenedores anteriores se conservarán en la zona de recuperación.\n\nDestino: SYNCORE Server/Juegos/{profile.DisplayGameName}/{profile.DisplayProfileName}.\n\nLa primera subida seguirá pendiente.",true,this,"Consolidar y reparar","Cancelar"))return;var result=await ViewModel.ConfigureGoogleDriveAsync(profile);ThemedDialogWindow.Show(result.Success?"Google Drive configurado":"Diagnóstico de migración",result.Message+(result.Warnings is{Count:>0}?"\n\nDiagnóstico:\n"+string.Join("\n",result.Warnings):""),owner:this);}
    private async void ImportGoogleOAuth_Click(object sender,RoutedEventArgs e)
    {
        var dialog=new OpenFileDialog{Title="Importar configuración OAuth de escritorio",Filter="JSON OAuth de Google (*.json)|*.json",CheckFileExists=true,Multiselect=false};if(dialog.ShowDialog(this)!=true)return;
        var result=await ViewModel.ImportGoogleOAuthAsync(dialog.FileName);
        if(!result.Success){ThemedDialogWindow.Show("Configuración rechazada",result.Message,owner:this);return;}
        if(ThemedDialogWindow.Show("Configuración importada","La configuración se ha protegido para este usuario.\n\n¿Conectar ahora tu cuenta de Google Drive?",true,this,"Conectar ahora","Más tarde"))ConnectGoogleDrive_Click(sender,e);
    }
    private async void ConnectGoogleDrive_Click(object sender,RoutedEventArgs e)
    {
        var result=await ViewModel.ConnectGoogleDriveAsync();
        if(ViewModel.PendingRemoteRecovery is { } recovery)
        {
            if(ThemedDialogWindow.Show("Hemos encontrado una biblioteca anterior",$"Hemos encontrado {recovery.ValidGames} juego{(recovery.ValidGames==1?"":"s")} recuperable{(recovery.ValidGames==1?"":"s")}.\n\nLa búsqueda no ha modificado ningún dato remoto.",true,this,"Recuperar biblioteca","Más tarde"))
            {var recovered=await ViewModel.ConfirmRemoteRecoveryAsync();ThemedDialogWindow.Show("Biblioteca recuperada",recovered.Message,owner:this);}
            return;
        }
        ThemedDialogWindow.Show(result.State==GoogleDriveConnectionState.Connected?"Google Drive conectado":"Conexión no completada",result.Message,owner:this);
    }
    private void GoogleDriveMore_Click(object sender,RoutedEventArgs e)
    {
        if(sender is Button{ContextMenu: { } menu} button){menu.PlacementTarget=button;menu.IsOpen=true;}
    }
    private async void TestGoogleDrive_Click(object sender,RoutedEventArgs e){var result=await ViewModel.TestGoogleDriveAsync();ThemedDialogWindow.Show("Diagnóstico de Google Drive",$"Estado: {result.State}\n{result.Message}\nScope: {result.Scope??"No disponible"}",owner:this);}
    private void ReviewRemoteData_Click(object sender,RoutedEventArgs e)
    {
        new RemoteDataReviewWindow(ct=>ViewModel.ReviewRemoteDataAsync(ct),windowTheme){Owner=this}.ShowDialog();
    }
    private async void RebuildRemoteCatalog_Click(object sender,RoutedEventArgs e)
    {
        try{var preview=await ViewModel.ReviewRemoteDataAsync();if(preview.ValidGames==0){ThemedDialogWindow.Show("Catálogo no reconstruido","No hay juegos válidos recuperables.",owner:this);return;}if(!ThemedDialogWindow.Show("Reconstruir catálogo",$"Se publicará un catálogo verificado con {preview.ValidGames} juego(s). No se modificarán paquetes, commits ni carpetas de juego.",true,this,"Reconstruir catálogo","Cancelar"))return;var result=await ViewModel.RemoteLibraryService.ConfirmRecoveryAsync(preview.OperationId);await ViewModel.RefreshAsync();ThemedDialogWindow.Show("Catálogo verificado",result.Message,owner:this);}catch(Exception ex){ThemedDialogWindow.Show("Catálogo no reconstruido",ex.Message,owner:this);}
    }
    private async void OpenGoogleDrive_Click(object sender,RoutedEventArgs e){var uri=ViewModel.GetGoogleDriveRootUri();if(uri is null){var status=await ViewModel.TestGoogleDriveAsync();uri=ViewModel.GetGoogleDriveRootUri();if(uri is null){ThemedDialogWindow.Show("Carpeta no disponible",status.Message,owner:this);return;}}Process.Start(new ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true});}
    private async void DisconnectGoogleDrive_Click(object sender,RoutedEventArgs e){if(!ThemedDialogWindow.Show("Desconectar de este equipo","Se eliminará solo el refresh token protegido local. La caché, snapshots, junctions y archivos remotos permanecerán.",true,this,"Desconectar","Cancelar"))return;await ViewModel.DisconnectGoogleDriveAsync();ThemedDialogWindow.Show("Cuenta desconectada","Los datos locales y remotos permanecen intactos.",owner:this);}
    private async void RevokeGoogleDrive_Click(object sender,RoutedEventArgs e){if(!ThemedDialogWindow.Show("Revocar acceso de SYNCORE","Google dejará de autorizar esta instalación. Los archivos de Drive y todos los datos locales permanecerán.",true,this,"Revocar acceso","Cancelar",false))return;var result=await ViewModel.RevokeGoogleDriveAsync();ThemedDialogWindow.Show("Revocación",result.Message,owner:this);}
    private async void ForgetGoogleOAuth_Click(object sender,RoutedEventArgs e){try{if(!ThemedDialogWindow.Show("Olvidar configuración OAuth","Solo se retirará la configuración protegida de este cliente. No se borrarán partidas ni Drive.",true,this,"Olvidar configuración","Cancelar"))return;await ViewModel.ForgetGoogleDriveConfigurationAsync();}catch(Exception ex){ThemedDialogWindow.Show("No se puede olvidar",ex.Message,owner:this);}}
    private async void CheckSync_Click(object sender,RoutedEventArgs e){if(sender is not FrameworkElement{DataContext:SaveProfile profile})return;var result=await ViewModel.CheckSyncAsync(profile);ThemedDialogWindow.Show("Estado de sincronización",$"{result.State}: {result.Message}\nDecisión: {result.Decision}\nSe puede jugar: {(result.CanPlaySafely?"sí":"no")}",owner:this);await ViewModel.RefreshAsync();}
    private async void SyncNow_Click(object sender,RoutedEventArgs e){if(sender is not FrameworkElement{DataContext:SaveProfile profile}||ViewModel.IsSyncBusy)return;var result=await ViewModel.SyncNowAsync(profile);if(result.ErrorCode==SaveSyncErrorCode.InitialConfirmationRequired&&result.Decision is SaveSyncDecision.InitialPush or SaveSyncDecision.InitialPull){var message=result.Decision==SaveSyncDecision.InitialPush?"Se creará la primera copia segura de esta partida en Google Drive.\n\nLa partida local no se borrará ni se moverá.\nSYNCORE conservará una copia de seguridad antes de subirla.":$"{result.Message}\n\nSe conservará una copia local antes de preparar la partida.";if(!ThemedDialogWindow.Show("Primera sincronización",message,true,this,result.Decision==SaveSyncDecision.InitialPush?"Crear copia segura":"Preparar partida","Cancelar"))return;result=await ViewModel.SyncNowAsync(profile,true);}if(result.ConflictId.HasValue){var local=result.LocalManifest?.ManifestHash??"rama local";var remote=result.RemoteManifest?.ManifestHash??"rama remota";ThemedDialogWindow.Show("🔴 Conflicto de partidas",$"Las dos ramas avanzaron desde una base común y se han conservado sin elegir ganador.\n\nRama local: {local}\nRama remota: {remote}\n\nLa sincronización queda bloqueada hasta una futura resolución segura.",owner:this);}ThemedDialogWindow.Show(result.Success?"Sincronización":"Sincronización detenida",result.Message,owner:this);await ViewModel.RefreshAsync();}
    private async void DisconnectSync_Click(object sender,RoutedEventArgs e){if(sender is not FrameworkElement{DataContext:SaveProfile profile})return;if(!ThemedDialogWindow.Show("Desconectar proveedor","Se retirará únicamente la configuración. Caché, remoto, snapshots, partidas y junction permanecerán intactos.",true,this,"Olvidar configuración","Cancelar"))return;await ViewModel.DisconnectSyncAsync(profile,true);ThemedDialogWindow.Show("Proveedor desconectado","Los datos locales y remotos permanecen intactos.",owner:this);}
    private async void VerifyJunction_Click(object sender,RoutedEventArgs e){if(sender is not FrameworkElement{DataContext:SaveProfile profile})return;var result=await ViewModel.VerifyJunctionAsync(profile);ThemedDialogWindow.Show(result.Success?"Integridad válida":"Integridad bloqueada",result.Message,owner:this);}
    private async void UnlinkJunction_Click(object sender,RoutedEventArgs e){if(sender is not FrameworkElement{DataContext:SaveProfile profile})return;if(!ThemedDialogWindow.Show("Desvincular conservando progreso","Se creará un snapshot del progreso actual, se retirará únicamente el junction y la ruta original volverá a ser una carpeta normal. El destino y el backup inicial permanecerán intactos.",true,this,"Desvincular","Cancelar"))return;var result=await ViewModel.UnlinkJunctionAsync(profile,false);ThemedDialogWindow.Show(result.Success?"Desvinculado":"Operación bloqueada",result.Message,owner:this);}
    private async void RestorePreviousJunction_Click(object sender,RoutedEventArgs e){if(sender is not FrameworkElement{DataContext:SaveProfile profile})return;if(!ThemedDialogWindow.Show("ADVERTENCIA: restaurar estado anterior","La carpeta original volverá al estado previo a la vinculación y descartará allí el progreso posterior. El progreso nuevo NO se borrará: permanecerá en el destino y en un snapshot local posterior.",true,this,"Restaurar estado anterior","Cancelar",false))return;var result=await ViewModel.UnlinkJunctionAsync(profile,true);ThemedDialogWindow.Show(result.Success?"Estado anterior restaurado":"Operación bloqueada",result.Message,owner:this);}
    private async void LocateExecutable_Click(object sender,RoutedEventArgs e){if(sender is not FrameworkElement{DataContext:LibraryGameItem item})return;await BindInstallationAsync(item.Game.Id);}
    private async Task<bool> BindInstallationAsync(Guid gameId)
    {
        var dialog=new OpenFileDialog{Title="Localizar instalación",Filter="Ejecutables y lanzadores (*.exe;*.lnk;*.bat;*.cmd)|*.exe;*.lnk;*.bat;*.cmd",CheckFileExists=true,Multiselect=false};if(dialog.ShowDialog(this)!=true)return false;var plan=await ViewModel.PrepareGameBindingAsync(gameId,dialog.FileName);var source=plan.SourceGameId.HasValue?"\n\nSe detectó otro registro con esta instalación. Se quitará el duplicado de la biblioteca de forma reversible.":"";if(!ThemedDialogWindow.Show("Confirmar instalación canónica",$"{plan.Summary}\n\nLauncher: {Path.GetFileName(plan.SelectedPath)}\nEjecutable detectado: {Path.GetFileName(plan.ResolvedExecutable)}\nArgumentos: {plan.Arguments??"Sin argumentos"}\nDirectorio: {plan.WorkingDirectory}\nSeñales: {string.Join(", ",plan.Signals)}{source}\n\nNo se tocarán saves ni Google Drive.",true,this,"Localizar instalación","Cancelar"))return false;var result=await ViewModel.ConfirmGameBindingAsync(plan,plan.SourceGameId.HasValue);ThemedDialogWindow.Show(result.Success?"Instalación localizada":"Vinculación detenida",result.Message,owner:this);return result.Success;
    }
    private async void LinkCloudGame_Click(object sender,RoutedEventArgs e){if(sender is FrameworkElement{DataContext:GameCloudStatus item})await BindInstallationAsync(item.GameId);}
    private async void ReviewMigration_Click(object sender,RoutedEventArgs e){if(sender is FrameworkElement{DataContext:GameCloudStatus item})await ReviewMigrationAsync(item);}
    private async Task ReviewMigrationAsync(GameCloudStatus item)
    {
        var preview=await ViewModel.PreviewMigrationAsync(item.GameId);var details=$"Origen legacy: {preview.LegacyPath}\nGeneración activa: {preview.LegacyGenerationId??"No identificada"}\nRuta local: {preview.LocalPath}\nArchivos: {preview.FileCount}\nTamaño: {preview.TotalBytes} bytes\nHash local: {preview.LocalContentHash}\nHash legacy conocido: {preview.KnownLegacyContentHash??"No demostrado"}\nCoinciden: {(preview.HashesMatch?"sí":"no")}\n\nSe crearán Datos/, Estado/, Conflictos/, un .gshpack, commit inicial y CurrentPackage.\nPartida principal no se borrará.\n\n{preview.Message}";if(!ThemedDialogWindow.Show("Actualizar la nube al nuevo sistema seguro",details,true,this,"Preparar localmente","Cancelar"))return;var result=await ViewModel.PrepareMigrationAsync(preview);ThemedDialogWindow.Show(result.Success?"Migración preparada":"Preparación detenida",result.Message+"\n\nNo se ha ejecutado ninguna migración real en Google Drive.",owner:this);
    }
    private async void ActivateMigration_Click(object sender,RoutedEventArgs e){if(sender is FrameworkElement{DataContext:GameCloudStatus item})await ActivateMigrationAsync(item);}
    private async Task ActivateMigrationAsync(GameCloudStatus item)
    {
        if(!ThemedDialogWindow.Show("ACTIVAR NUBE RESILIENTE","Esta acción publicará el .gshpack, el commit inicial y CurrentPackage en la nube configurada. Partida principal se conservará intacta.\n\nContinúa solo durante la fase manual autorizada.",true,this,"Migrar y activar","Cancelar",false))return;var result=await ViewModel.ExecuteMigrationAsync(item.GameId,true);ThemedDialogWindow.Show(result.Success?"Nube resiliente activa":"Migración recuperable",result.Message,owner:this);
    }
    private async void PlayGame_Click(object sender,RoutedEventArgs e)
    {
        if(sender is FrameworkElement{DataContext:LibraryGameItem recovering}&&ViewModel.IsGameRecoveryInProgress(recovering.Game.Id))return;
        if(sender is FrameworkElement{DataContext:LibraryGameItem imported}&&imported.RequiresImportedConfiguration){OpenConfigureThisDevice(imported);return;}
        if(sender is FrameworkElement{DataContext:LibraryGameItem broken}&&broken.NeedsProtectionRecovery){OpenConfigureThisDevice(broken);return;}
        if(sender is FrameworkElement{DataContext:LibraryGameItem itemToConfigure}&&!itemToConfigure.HasPlayableInstallation&&itemToConfigure.RemoteGame is not null){OpenConfigureThisDevice(itemToConfigure);return;}
        if(sender is FrameworkElement{DataContext:LibraryGameItem itemToBind}&&!itemToBind.HasPlayableInstallation){await BindInstallationAsync(itemToBind.Game.Id);return;}
        if(sender is not FrameworkElement{DataContext:LibraryGameItem item})return;
        var consoleOwner=consoleWindow is {IsVisible:true}?consoleWindow:null;var launchOwner=(Window?)consoleOwner??this;var consoleLaunchSucceeded=false;
        if(item.RequiresReview)
        {
            var repairButton=sender as Control;if(repairButton is not null)repairButton.IsEnabled=false;
            try{if(!await ReviewAndRepairCloudConflictAsync(item,launchOwner)){if(consoleOwner is not null)await consoleOwner.RestoreFailedConsoleLaunchAsync(item.Game.Id);return;}}
            finally{if(repairButton is not null)repairButton.IsEnabled=true;}
        }
        if(!item.HasSavePath&&await ViewModel.ShouldWarnUnprotectedPlayAsync(item.Game.Id))
        {
            var warning=ThemedDialogWindow.ShowWithOption("Partidas sin proteger","Este juego todavía no tiene configurada la protección de partidas. Puedes jugar normalmente, pero SYNCORE no realizará copias ni sincronizará sus partidas.","No volver a avisar para este juego",launchOwner,"Jugar igualmente","Configurar protección");
            if(warning.Cancelled){if(consoleOwner is not null)await consoleOwner.RestoreFailedConsoleLaunchAsync(item.Game.Id);return;}
            if(!warning.Confirmed)
            {
                if(consoleOwner is not null){consoleOwner.ReturnToDesktop();_ = Dispatcher.BeginInvoke(()=>AssociateSave_Click(new Button{DataContext=item},new RoutedEventArgs()));}
                else AssociateSave_Click(new Button{DataContext=item},new RoutedEventArgs());
                return;
            }
            if(warning.OptionSelected)await ViewModel.SuppressUnprotectedPlayWarningAsync(item.Game.Id);
        }
        if(!ViewModel.TryBeginLaunch()){if(consoleOwner is not null)await consoleOwner.RestoreFailedConsoleLaunchAsync(item.Game.Id);return;}
        if(consoleOwner is null)ShowDesktopLaunchPresentation(item);
        try
        {
            SetLaunchPresentationStatus(consoleOwner,"Comprobando la protección de partidas…");
            if(item.HasSavePath)
            {
                var sync=await ViewModel.PrepareSaveSyncForLaunchAsync(item);if(sync.Decision==SaveSyncDecision.InitialPush){var choice=ThemedDialogWindow.ShowChoice("Primera copia pendiente","Se creará la primera copia segura de esta partida en Google Drive.\n\nLa partida local no se borrará ni se moverá. SYNCORE conservará una copia de seguridad antes de subirla.","Crear primera copia y jugar","Jugar ahora sin crearla","Cancelar",launchOwner);if(choice==ThemedDialogWindow.Choice.Tertiary)return;if(choice==ThemedDialogWindow.Choice.Primary){sync=await ViewModel.PrepareSaveSyncForLaunchAsync(item,true);if(!sync.CanPlaySafely){ThemedDialogWindow.Show("No se puede iniciar",sync.Message,owner:launchOwner);return;}}}if(sync.State==SaveSyncState.Conflict){ThemedDialogWindow.Show("🔴 Conflicto de partidas","Las dos ramas se han conservado y ninguna se sobrescribirá. La sincronización y el lanzamiento protegido quedan bloqueados hasta una resolución segura.",owner:launchOwner);return;}if(sync.State is SaveSyncState.Offline or SaveSyncState.PushPending)ThemedDialogWindow.Show("Sin conexión","Sin conexión. Puedes jugar con la copia local. Los cambios se guardarán y se sincronizarán cuando vuelva la conexión.",owner:launchOwner);if(!sync.CanPlaySafely){ThemedDialogWindow.Show("No se puede iniciar",sync.Message,owner:launchOwner);return;}
            }
            var firstLaunch=string.IsNullOrWhiteSpace(item.Installation?.LaunchTrustSignature);SetLaunchPresentationStatus(consoleOwner,"Comprobando el destino de lanzamiento…");var preparation=await ViewModel.PrepareLaunchAsync(item);if(!preparation.Success){ThemedDialogWindow.Show("No se puede iniciar",preparation.Message,owner:launchOwner);return;}if(preparation.RequiresConfirmation){var confirmedExe=firstLaunch&&string.Equals(preparation.SourcePath,preparation.ResolvedExecutable,StringComparison.OrdinalIgnoreCase)&&string.Equals(preparation.SourcePath,item.Installation?.ExecutablePath,StringComparison.OrdinalIgnoreCase);if(!confirmedExe){var details=$"Juego: {item.Game.Name}\nOrigen: {preparation.SourcePath}\nDestino resuelto: {preparation.ResolvedExecutable}\nArgumentos: {preparation.Arguments??"Sin argumentos"}\nDirectorio de trabajo: {preparation.WorkingDirectory}\nProceso esperado: {preparation.ExpectedProcess}\n\nSYNCORE solo abrirá y observará el proceso.";if(!ThemedDialogWindow.Show("Confirmar destino de lanzamiento",details,true,launchOwner,"Jugar","Cancelar")){await ViewModel.CancelLaunchAsync(item);return;}}await ViewModel.ConfirmLaunchAsync(item,preparation);}SetLaunchPresentationStatus(consoleOwner,"Iniciando el proceso del juego…");var result=await ViewModel.LaunchAsync(item);if(result.ErrorCode==GameLaunchErrorCode.SaveConflict){if(!await ReviewAndRepairCloudConflictAsync(item,launchOwner))return;result=await ViewModel.LaunchAsync(item);}if(result.ErrorCode==GameLaunchErrorCode.AntiUacSetupRequired){SetLaunchPresentationStatus(consoleOwner,"Esperando autorización para iniciar el juego…");if(consoleOwner is not null){consoleOwner.Show();consoleOwner.Activate();}if(!ThemedDialogWindow.Show("Configurar Anti-UAC",$"{item.Game.Name} necesita elevación. Windows solicitará permiso una sola vez para registrar una regla ligada exclusivamente a este GameId y launcher.",true,launchOwner,"Configurar","Cancelar"))return;var configured=await ViewModel.ConfigureAntiUacAsync(item,preparation);consoleOwner?.ResumeLaunchTransitionAnimation();if(!configured.Success){if(!ThemedDialogWindow.Show("No se pudo configurar Anti-UAC",configured.Message+"\n\nPuedes intentar el lanzamiento normal.",true,launchOwner,"Jugar normalmente","Cancelar"))return;ViewModel.BypassAntiUacOnce(item.Game.Id);}result=await ViewModel.LaunchAsync(item);}if(!result.Success){if(consoleOwner is not null)await consoleOwner.RestoreFailedConsoleLaunchAsync(item.Game.Id);ThemedDialogWindow.Show("No se pudo iniciar",result.Message,owner:launchOwner);return;}consoleLaunchSucceeded=true;SetLaunchPresentationStatus(consoleOwner,"Esperando la ventana del juego…");consoleOwner?.ConfirmConsoleLaunch(item.Game.Id,result.SessionId,preparation.ExpectedProcess);if(consoleOwner is null){var activation=new GameWindowActivationService(new WindowsGameWindowPlatform());activation.StartupWindowReady+=StopDesktopLaunchPresentation;await activation.FollowStartupWindowsAsync(()=>GameWindowProcessSelector.Select(ViewModel.ActiveSession,item.Game.Id,result.SessionId,preparation.ExpectedProcess),()=>IsActive&&IsVisible&&WindowState!=WindowState.Minimized);if(ViewModel.ShouldMinimizeOnLaunch)WindowState=WindowState.Minimized;}
        }
        catch(Exception ex){if(consoleOwner is not null)await consoleOwner.RestoreFailedConsoleLaunchAsync(item.Game.Id);logger.LogError(ex,"Fallo controlado en la interfaz de lanzamiento para {GameId}.",item.Game.Id);ThemedDialogWindow.Show("No se pudo iniciar","El lanzamiento falló de forma controlada. SYNCORE puede continuar.",owner:launchOwner);}finally{StopDesktopLaunchPresentation();ViewModel.EndLaunch();if(consoleOwner is not null&&!consoleLaunchSucceeded)await consoleOwner.RestoreFailedConsoleLaunchAsync(item.Game.Id);}
    }
    internal async Task<bool> ReviewAndRepairCloudConflictAsync(LibraryGameItem item,Window owner)
    {
        if(!ViewModel.TryBeginRepairPresentation(item.Game.Id))return false;
        try
        {
            ViewModel.SetRepairStatus("Comprobando partidas…");
            var preparation=await ViewModel.RepairSynchronizationAsync(item.Game.Id);
            if(preparation.Success){ThemedDialogWindow.Show(ViewModel.RepairCompletionMessage,ViewModel.RepairCompletionMessage,owner:owner);return true;}
            if(preparation.State!=CloudEngineState.Conflict){ThemedDialogWindow.Show("No se pudo preparar la reparación",preparation.Message,owner:owner);return false;}
            ViewModel.SetRepairStatus("Preparando reparación…");
            var review=await ViewModel.ReviewCloudConflictAsync(item.Game.Id);
            if(review is null){ThemedDialogWindow.Show("No se pudo preparar la reparación",preparation.Message,owner:owner);return false;}
            var local=$"Partida local\nEquipo de origen: {review.Local.DeviceId}\nVerificación: SHA-256 comprobado\nFecha: {review.Local.CreatedUtc.ToLocalTime():g}\nArchivos: {review.Local.FileCount} · Tamaño: {review.Local.TotalBytes:N0} bytes\nHash de partidas: {review.Local.PayloadHash}\nCommit: {review.Local.CommitId}";
            var remote=$"Partida de Google Drive\nEquipo de origen: {review.Remote.DeviceId}\nVerificación: SHA-256 comprobado\nFecha: {review.Remote.CreatedUtc.ToLocalTime():g}\nArchivos: {review.Remote.FileCount} · Tamaño: {review.Remote.TotalBytes:N0} bytes\nHash de partidas: {review.Remote.PayloadHash}\nCommit: {review.Remote.CommitId}";
            CloudEngineResult resolution;
            if(review.PayloadsEqual)
            {
                ViewModel.SetRepairStatus("Corrigiendo historial…");
                resolution=await ViewModel.AutoResolveCloudConflictAsync(review.ConflictId,item.Game.Id);
            }
            else
            {
                var differences=review.DifferentFiles.Count==0?"No se pudo determinar el detalle de archivos.":string.Join("\n",review.DifferentFiles.Take(12));
                var chosenCommit=ThemedDialogWindow.ShowVersionChoice("¿Qué partida quieres usar?","Hay versiones diferentes. La partida actual y las alternativas se conservarán.\nArchivos diferentes:\n"+differences,new[]{new ThemedDialogWindow.VersionOption(review.Local.CommitId,"USAR PARTIDA LOCAL",local),new ThemedDialogWindow.VersionOption(review.Remote.CommitId,"USAR PARTIDA DE NUBE",remote)},owner);
                if(chosenCommit is null){ViewModel.SetRepairStatus("Selección cancelada; ambas versiones permanecen conservadas.");return false;}
                ViewModel.SetRepairStatus("Corrigiendo historial…");
                resolution=await ViewModel.ResolveCloudConflictAsync(review.ConflictId,chosenCommit,item.Game.Id);
            }
            if(!resolution.Success){ThemedDialogWindow.Show("No se pudo corregir",resolution.Message,owner:owner);return false;}
            ViewModel.SetRepairStatus("Sincronizando…");
            var completed=await ViewModel.RepairSynchronizationAsync(item.Game.Id);
            ThemedDialogWindow.Show(completed.Success?ViewModel.RepairCompletionMessage:"No se pudo finalizar la reparación",completed.Success?ViewModel.RepairCompletionMessage:completed.Message,owner:owner);
            return completed.Success;
        }
        finally{ViewModel.EndRepairPresentation(item.Game.Id);}
    }
    private async void ConfigureThisDevice_Click(object sender,RoutedEventArgs e){if(sender is FrameworkElement{DataContext:LibraryGameItem item})await OpenConfigureThisDeviceAsync(item);}
    private void OpenConfigureThisDevice(LibraryGameItem item)=>_=OpenConfigureThisDeviceAsync(item);
    private async Task OpenConfigureThisDeviceAsync(LibraryGameItem item)
    {
        if(ViewModel.IsGameRecoveryInProgress(item.Game.Id))return;
        if(item.RequiresImportedConfiguration){_ = OpenImportedConfigurationAsync(item);return;}
        var dialog=LauncherFileDialogFactory.CreateAddGameDialog();
        if(dialog.ShowDialog(this)!=true)return;
        GameCandidate candidate;Game draft;
        try
        {
            candidate=await ViewModel.InspectManualAsync(dialog.FileName);
            draft=await ViewModel.LoadRecoveredGameDraftAsync(item.Game.Id);
        }
        catch(Exception ex){ThemedDialogWindow.Show("Ficha no disponible","No se pudo preparar el asistente: "+ex.Message,owner:this);return;}
        var executable=candidate.ResolvedExecutablePath??candidate.SourcePath;
        if(!Path.IsPathFullyQualified(executable)||!Path.GetExtension(executable).Equals(".exe",StringComparison.OrdinalIgnoreCase)||!File.Exists(executable))
        {ThemedDialogWindow.Show("Ejecutable no válido","Elige un archivo que resuelva al ejecutable .exe de este equipo.",owner:this);return;}
        var window=new AddGameWizardWindow(ViewModel,item,windowTheme,draft,candidate,executable,metadataProviders,paths,multimediaRefresh,visualSelector,assets){Owner=this};
        window.ShowDialog();if(!window.DeviceConfigurationSucceeded)return;
        ViewModel.CurrentPage="Library";Activate();_ = Dispatcher.BeginInvoke(()=>LibraryConsoleButton.Focus(),System.Windows.Threading.DispatcherPriority.Input);
    }
    private void ViewModel_SessionCompleted(object? sender,GameSession session){}
    internal async Task<bool> ConfirmExitCompletelyAsync(){var shutdown=await ViewModel.GetApplicationExitDecisionAsync();if(shutdown.ShowPendingDialog){if(!ThemedDialogWindow.Show(shutdown.Title,shutdown.Message,true,this,shutdown.AcceptText,shutdown.CancelText,acceptPrimary:false,acceptDanger:true))return false;ViewModel.CancelSyncAtSafePoint();}if(ViewModel.HasActiveSession){var choice=ThemedDialogWindow.ShowChoice("Sesión en curso","Hay un juego en ejecución. Salir completamente detendrá el seguimiento, sin borrar la partida.","Continuar en segundo plano","Salir completamente","Cancelar",this);if(choice!=ThemedDialogWindow.Choice.Secondary)return false;await ViewModel.PrepareForShutdownAsync();}return true;}
    private async void ExitCompletely_Click(object sender,RoutedEventArgs e)=>await ((App)Application.Current).ExitCompletelyAsync();
    internal async Task<bool> RunStartupValidationAsync(string reportPath)
    {
        var lines=new List<string>{$"SYNCORE v{AppVersionInfo.Version} - validacion OneFile {(App.IsDemo?"DEMO":"NORMAL")} - {DateTimeOffset.Now:O}"};var success=true;
        void Pass(string scenario,string detail="Correcto")=>lines.Add($"PASS | {scenario} | {detail}");
        void Fail(string scenario,string detail){success=false;lines.Add($"FAIL | {scenario} | {detail}");}
        try
        {
            await ViewModel.RefreshAsync();await Task.Delay(250);UpdateLayout();
            if(IsLoaded&&IsVisible&&IsEnabled)Pass("MainWindow visible y operativa");else Fail("MainWindow visible y operativa","La ventana no quedo activa.");
            foreach(var item in new[]{("Home","Inicio"),("Library","Juegos"),("Profiles","Partidas"),("Sync","Sincronizar"),("Settings","Ajustes"),("Audit","Auditoria"),("Settings","Diagnostico y Demo"),("About","Acerca de"),("Import","Importacion Legacy"),("Console","Vista previa de consola"),("Sync","Configuracion de sincronizacion"),("Settings","Google Drive")})
            {
                ViewModel.CurrentPage=item.Item1;UpdateLayout();await Task.Delay(120);if(ViewModel.CurrentPage==item.Item1)Pass(item.Item2,"Vista activada y layout actualizado.");else Fail(item.Item2,"No se activo la vista esperada.");
            }
            if(App.IsDemo)
            {
                if(ViewModel.IsDemoMode)Pass("Google Drive Demo","Panel cargado; proveedor simulado, sin iniciar OAuth real.");else Fail("Google Drive Demo","La instancia no se identifico como Demo.");
            }
            else
            {
                if(ViewModel.GoogleDriveAccountText=="Sin cuenta")Pass("Google Drive desconectado",$"Cuenta: {ViewModel.GoogleDriveAccountText}; scope: {ViewModel.GoogleDriveScope}.");else Fail("Google Drive desconectado",$"Estado inesperado: {ViewModel.GoogleDriveAccountText}.");
                var cancelled=false;var ticks=0;var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(100)};
                timer.Tick+=(_,_)=>
                {
                    ticks++;var handle=FindWindow("#32770","Importar configuración OAuth de escritorio");
                    if(handle!=IntPtr.Zero){cancelled=PostMessage(handle,0x0010,IntPtr.Zero,IntPtr.Zero);timer.Stop();}
                    else if(ticks>=50){var foreground=GetForegroundWindow();if(foreground!=IntPtr.Zero){GetWindowThreadProcessId(foreground,out var processId);if(processId==(uint)Environment.ProcessId)PostMessage(foreground,0x0010,IntPtr.Zero,IntPtr.Zero);}timer.Stop();}
                };
                timer.Start();ImportGoogleOAuth_Click(this,new RoutedEventArgs());timer.Stop();await Task.Delay(150);
                if(cancelled)Pass("Importar OAuth cancelado","Dialogo real abierto y cerrado sin seleccionar archivo ni autorizar cuenta.");else Fail("Importar OAuth cancelado","No se confirmo el cierre automatizado del dialogo.");
            }
            ViewModel.CurrentPage="Home";UpdateLayout();await Task.Delay(120);Pass("Volver a Inicio");
        }
        catch(Exception ex){Fail("Excepciones de UI",ex.GetType().Name+": "+ex.Message);}
        finally
        {
            lines.Add($"{(success?"PASS":"FAIL")} | Cierre limpio solicitado | Sin modificar saves, junctions, caches ni datos remotos.");Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);await File.WriteAllLinesAsync(reportPath,lines,new System.Text.UTF8Encoding(false));
        }
        return success;
    }
    [DllImport("dwmapi.dll")]private static extern int DwmSetWindowAttribute(IntPtr window,int attribute,ref int value,int valueSize);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]private static extern IntPtr FindWindow(string? className,string? windowName);
    [DllImport("user32.dll")]private static extern bool PostMessage(IntPtr window,uint message,IntPtr wParam,IntPtr lParam);
    [DllImport("user32.dll")]private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(IntPtr window,out uint processId);
    private static T Clone<T>(T value)=>JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value))??throw new InvalidOperationException("No se pudo clonar el registro.");
}

public sealed class PcActionColumnsConverter:IValueConverter
{
    public object Convert(object value,Type targetType,object parameter,CultureInfo culture)=>value is double width&&width<156?3:6;
    public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>Binding.DoNothing;
}
