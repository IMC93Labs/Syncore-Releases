using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;

namespace SynCore.App;

public sealed class ConsoleShellViewModel : INotifyPropertyChanged,IDisposable
{
    internal static readonly TimeSpan StartupTransitionDuration=TimeSpan.FromMilliseconds(350);
    private readonly MainViewModel source;
    private readonly IConsoleShellService shell;
    private readonly IConsoleNavigationService navigation;
    private readonly IGamepadInputProvider gamepad;
    private readonly ISystemPowerStatusProvider power;
    private readonly AppPaths paths;
    private readonly ConsoleFocusNavigator focus=new();
    private readonly ConsoleInputDeviceTracker inputDevice=new();
    private readonly ConsoleAudioService audio;
    private readonly ConsoleSystemFeedback feedback;
    private readonly List<ConsoleCarouselItem> carousel=[];
    private CancellationTokenSource? selectionDelay;
    private CancellationTokenSource? logoLoad;
    private CancellationTokenSource? inputNoticeDelay;
    private CancellationTokenSource? notificationDelay;
    private ConsoleCarouselItem? selectedItem;
    private ConsoleCarouselItem? displayedItem;
    private ImageSource? backgroundImage;
    private bool? lastDynamicBackground;
    private string? lastCustomBackground;
    private ConsoleSettingsCategory? selectedSettingsCategory;
    private string clock="",controllerStatus="Teclado activo",batteryStatus="",notification="",searchText="",inputDeviceNotice="";
    private string networkStatus="Sin conexión";
    private int networkRevision;
    private ConsoleLogoPresentation? displayedLogo;
    private bool isBooting,isCloudPanelOpen,isGameActionsOpen,isCheckingPartidas,batteryCharging,batteryPowerConnected;
    private ConsoleCopiesFilter copiesFilter=ConsoleCopiesFilter.Copies;
    private int? batteryPercent;
    private DateTimeOffset lastInputUtc=DateTimeOffset.UtcNow;
    private ConsoleView underlayView=ConsoleView.Library;

    public ConsoleShellViewModel(MainViewModel source,IConsoleShellService shell,IConsoleNavigationService navigation,IGamepadInputProvider gamepad,AppPaths paths,ISystemPowerStatusProvider? power=null)
    {
        this.source=source;this.shell=shell;this.navigation=navigation;this.gamepad=gamepad;this.paths=paths;this.power=power??new WindowsSystemPowerStatusProvider();audio=new ConsoleAudioService(paths);feedback=new ConsoleSystemFeedback(audio,gamepad,()=>Preferences,()=>inputDevice.IsController);
        source.Transfers.Changed+=TransfersChanged;
        NetworkChange.NetworkAddressChanged+=NetworkAddressChanged;NetworkChange.NetworkAvailabilityChanged+=NetworkAvailabilityChanged;RefreshNetworkStatus();
        focus.FocusChanged+=(_,_)=>NotifyFocusChanged();
        PlayCommand=new RelayCommand(_=>RequestPlay());DetailsCommand=new RelayCommand(_=>OpenGameActionView(ConsoleView.Details));CopiesCommand=new RelayCommand(_=>OpenCopies(ConsoleCopiesFilter.Copies));ErrorsCommand=new RelayCommand(_=>OpenCopies(ConsoleCopiesFilter.Errors));
        ToggleGameActionsCommand=new RelayCommand(_=>OpenGameActionView(ConsoleView.Details));ToggleFavoriteCommand=new RelayCommand(_=>RequestGameAction(ConsoleGameContextAction.ToggleFavorite));
        SaveHistoryCommand=new RelayCommand(_=>RequestGameAction(ConsoleGameContextAction.SaveHistory));
        EditGameCommand=new RelayCommand(_=>RequestGameAction(ConsoleGameContextAction.Edit));
        ToggleHiddenGameCommand=new RelayCommand(_=>RequestGameAction(ConsoleGameContextAction.ToggleHidden));
        RemoveFromLibraryCommand=new RelayCommand(_=>RequestGameAction(ConsoleGameContextAction.RemoveFromLibrary));
        SearchCommand=new RelayCommand(_=>Open(ConsoleView.Search));LibraryCommand=new RelayCommand(_=>Open(ConsoleView.Library));SettingsCommand=new RelayCommand(_=>Open(ConsoleView.Settings));
        ActivityCommand=new RelayCommand(_=>Open(ConsoleView.Activity));QuickMenuCommand=new RelayCommand(_=>OpenQuickMenu());ControlCenterCommand=new RelayCommand(_=>ControlCenterRequested?.Invoke());BackCommand=new RelayCommand(_=>Back());
        ExitCommand=new RelayCommand(_=>ExitConfirmationRequested?.Invoke());ShutdownCommand=new RelayCommand(_=>ShutdownConfirmationRequested?.Invoke());MinimizeCommand=new RelayCommand(_=>MinimizeRequested?.Invoke());ToggleCloudPanelCommand=new RelayCommand(_=>OpenTopStatus());TopStatusCommand=new RelayCommand(_=>OpenTopStatus());
        HideTransferCenterCommand=new RelayCommand(_=>HideTransferCenter());
        ClearSearchCommand=new RelayCommand(_=>SearchText="");AppendSearchCommand=new RelayCommand(value=>AppendSearch(value?.ToString()));
        CheckNowCommand=new AsyncRelayCommand(CheckNowAsync);ResetPreferencesCommand=new RelayCommand(_=>ResetPreferencesConfirmationRequested?.Invoke());
        RepairSelectedSaveCloudGameCommand=new RelayCommand(_=>{if(CanRepairSelectedSaveCloudGame&&SelectedSaveCloudItem is {Game:var game})GameContextActionRequested?.Invoke(ConsoleGameContextAction.RepairSaves,game);});OpenSelectedSaveCloudGameCommand=new RelayCommand(_=>OpenSelectedSaveCloudGame());ToggleSaveTechnicalDetailsCommand=new RelayCommand(_=>{ShowSaveTechnicalDetails=!ShowSaveTechnicalDetails;OnChanged(nameof(ShowSaveTechnicalDetails));});
        TestMusicCommand=new AsyncRelayCommand(TestMusicAsync);ChangeAmbientSoundCommand=new RelayCommand(_=>ChangeAmbientSoundRequested?.Invoke());RestoreDefaultAmbientCommand=new AsyncRelayCommand(RestoreDefaultAmbientAsync);ChangeBackgroundImageCommand=new RelayCommand(_=>ChangeBackgroundImageRequested?.Invoke());RestoreDefaultBackgroundCommand=new AsyncRelayCommand(RestoreDefaultBackgroundAsync);TestMoveSoundCommand=new RelayCommand(_=>TestUiSound(ConsoleUiSound.Move));TestAcceptSoundCommand=new RelayCommand(_=>TestUiSound(ConsoleUiSound.Accept));TestBackSoundCommand=new RelayCommand(_=>TestUiSound(ConsoleUiSound.Back));TestNotificationSoundCommand=new RelayCommand(_=>TestUiSound(ConsoleUiSound.Notification));
        RecentCommand=new RelayCommand(_=>ShowLibraryPreset("Recent"));FavoritesCommand=new RelayCommand(_=>ShowLibraryPreset("Favorites"));
        QuickOfflineCommand=new RelayCommand(_=>QuickOffline=!QuickOffline);
        ReturnDesktopCommand=new RelayCommand(_=>ExitConfirmationRequested?.Invoke());RestartInterfaceCommand=new RelayCommand(_=>RestartRequested?.Invoke());CloseCommand=new RelayCommand(_=>CloseRequested?.Invoke());
        shell.PreferencesChanged+=SharedOsdPreferencesChanged;SettingsCategories=BuildCategories();SelectedSettingsCategory=SettingsCategories[0];
        source.CloudGames.CollectionChanged+=CloudGamesChanged;source.LibraryGames.CollectionChanged+=LibraryGamesChanged;source.PropertyChanged+=SourcePropertyChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<LibraryGameItem>? PlayRequested;
    public event Action? AddGameRequested;
    public event Action? ExitConfirmationRequested;
    public event Action? ShutdownConfirmationRequested;
    public event Action? MinimizeRequested;
    public event Action? RestartRequested;
    public event Action? CloseRequested;
    public event Action? GuideCompatibilityRequested;
    public event Action? GameBarStoreRequested;
    public event Action? ResetPreferencesConfirmationRequested;
    public event Action? UpdateCheckRequested;
    public event Action? UpdateOverlayRequested;
    public event Action<ConsoleGameContextAction,LibraryGameItem>? GameContextActionRequested;
    public event Action? ChangeAmbientSoundRequested;
    public event Action? ChangeBackgroundImageRequested;
    public event Action? ControlCenterRequested;
    internal event Action<ControllerPairingMode>? ControllerPairingRequested;
    public event Action<string>? ConsoleThemeChanged;
    public event Action<ConsoleView>? ViewChanged;

    public ObservableCollection<ConsoleCarouselItem> CarouselItems { get; }=[];
    public ObservableCollection<ConsoleCarouselItem> SearchResults { get; }=[];
    public ObservableCollection<ConsoleActivityItem> Activities { get; }=[];
    public ObservableCollection<ConsoleSettingItem> CurrentSettings { get; }=[];
    public ObservableCollection<ConsoleSaveCloudItem> SaveCloudItems { get; }=[];
    public IEnumerable<GameCloudStatus> CloudGames=>source.CloudGames;
    public IEnumerable<GameCloudStatus> FilteredCloudGames=>source.CloudGames.Where(value=>copiesFilter==ConsoleCopiesFilter.Errors?IsCloudProblem(value):IsCloudCopyAvailable(value));
    public IEnumerable<ConsoleSaveCloudItem> VisibleSaveCloudItems=>SaveCloudItems.Where(value=>copiesFilter==ConsoleCopiesFilter.Copies||value.IsProblem);
    public int SaveProblemCount=>SaveCloudItems.Count(value=>value.IsProblem);
    public string SaveProblemCountText=>IsSaveCloudLoading||SaveCloudError is not null?"—":SaveProblemCount==1?"1 problema":$"{SaveProblemCount} problemas";
    public string ProblemsTabText=>"PROBLEMAS · "+SaveProblemCountText;
    public string SaveCloudHeaderStatus=>IsSaveCloudLoading?"Cargando partidas":SaveCloudError is not null?"No se pudo comprobar":!source.IsGoogleDriveConnected?"Sin conexión":SaveCloudItems.Count==0?"Sin partidas":SaveProblemCount>0?SaveProblemCountText:TransferSnapshot.PendingCount>0?CloudStatus:"Sin problemas detectados";
    public bool IsSaveCloudLoading{get;private set;}
    public bool HasSaveCloudError=>SaveCloudError is not null;
    public string? SaveCloudError{get;private set;}
    public bool IsSaveCloudEmpty=>!IsSaveCloudLoading&&SaveCloudError is null&&!VisibleSaveCloudItems.Any();
    public string SaveCloudEmptyMessage=>ShowingErrorEntries?"No hay problemas con tus partidas.":"No hay juegos en la biblioteca.";
    private ConsoleSaveCloudItem? selectedSaveCloudItem;
    private int saveCloudRevision;
    public ConsoleSaveCloudItem? SelectedSaveCloudItem{get=>selectedSaveCloudItem;set{if(ReferenceEquals(selectedSaveCloudItem,value))return;selectedSaveCloudItem=value;ShowSaveTechnicalDetails=false;OnChanged(nameof(ShowSaveTechnicalDetails));OnChanged();OnChanged(nameof(HasSelectedSaveCloudItem));OnChanged(nameof(CanOpenSelectedSaveCloudGame));OnChanged(nameof(CanRepairSelectedSaveCloudGame));}}
    public bool HasSelectedSaveCloudItem=>SelectedSaveCloudItem is not null;
    public bool CanOpenSelectedSaveCloudGame=>SelectedSaveCloudItem is {Game:var game}&&CarouselItems.Any(value=>value.Game?.Game.Id==game.Game.Id);
    public bool CanRepairSelectedSaveCloudGame=>SelectedSaveCloudItem is {IsProblem:true,SaveSet:not null};
    public ICommand RepairSelectedSaveCloudGameCommand{get;}
    public bool ShowSaveTechnicalDetails{get;private set;}
    public ICommand OpenSelectedSaveCloudGameCommand{get;}
    public ICommand ToggleSaveTechnicalDetailsCommand{get;}
    public IReadOnlyList<ConsoleSettingsCategory> SettingsCategories { get; }
    public IReadOnlyList<string> OnScreenKeys { get; }="ABCDEFGHIJKLMNOPQRSTUVWXYZ".Select(value=>value.ToString()).Append("ESPACIO").Append("BORRAR").ToArray();
    public ConsolePreferences Preferences=>shell.Preferences;
    public ConsoleView CurrentView=>shell.View;

    public ICommand PlayCommand { get; } public ICommand DetailsCommand { get; } public ICommand CopiesCommand { get; } public ICommand ErrorsCommand { get; } public ICommand SearchCommand { get; }
    public ICommand LibraryCommand { get; } public ICommand SettingsCommand { get; } public ICommand ActivityCommand { get; } public ICommand QuickMenuCommand { get; } public ICommand ControlCenterCommand { get; }
    public ICommand BackCommand { get; } public ICommand ExitCommand { get; } public ICommand ShutdownCommand { get; } public ICommand MinimizeCommand { get; } public ICommand ToggleCloudPanelCommand { get; } public ICommand TopStatusCommand { get; }
    public ICommand HideTransferCenterCommand { get; }
    public ICommand ClearSearchCommand { get; } public ICommand AppendSearchCommand { get; } public ICommand CheckNowCommand { get; } public ICommand ResetPreferencesCommand { get; }
    public ICommand TestMusicCommand { get; } public ICommand ChangeAmbientSoundCommand { get; } public ICommand RestoreDefaultAmbientCommand { get; } public ICommand TestMoveSoundCommand { get; } public ICommand TestAcceptSoundCommand { get; } public ICommand TestBackSoundCommand { get; } public ICommand TestNotificationSoundCommand { get; } public ICommand ReturnDesktopCommand { get; } public ICommand RestartInterfaceCommand { get; } public ICommand CloseCommand { get; }
    public ICommand ChangeBackgroundImageCommand { get; } public ICommand RestoreDefaultBackgroundCommand { get; }
    public ICommand RecentCommand { get; } public ICommand FavoritesCommand { get; }
    public ICommand QuickOfflineCommand { get; }
    public ICommand ToggleFavoriteCommand { get; } public ICommand ToggleGameActionsCommand { get; } public ICommand SaveHistoryCommand { get; } public ICommand EditGameCommand { get; } public ICommand ToggleHiddenGameCommand { get; }
    public ICommand RemoveFromLibraryCommand { get; }

    public ConsoleCarouselItem? SelectedItem
    {
        get=>selectedItem;
        set
        {
            if(ReferenceEquals(selectedItem,value))return;selectedItem=value;OnChanged();UpdateCarouselFocus();
            DisplayedItem=value;
            if(value?.Game is not null)_=shell.SelectGameAsync(value.Game.Game.Id);
            if(value is not null)ScheduleDisplayed(value);
        }
    }
    public ConsoleCarouselItem? DisplayedItem{get=>displayedItem;private set{displayedItem=value;OnChanged();NotifyDetails();}}
    public LibraryGameItem? DisplayedGame=>DisplayedItem?.Game;
    public string DisplayedTitle=>DisplayedGame?.Game.Name??(DisplayedItem?.IsAdd==true?"Añadir un juego":"Espacio disponible");
    public string DisplayedSubtitle=>DisplayedGame?.CategoriesText??"BIBLIOTECA PERSONAL";
    public string DisplayedDescription=>DisplayedGame?.Game.Description??DisplayedGame?.Game.ShortDescription??(IsDisplayedAdd?"Elige un juego instalado en este equipo y añádelo a tu biblioteca.":"Sin descripción disponible.");
    public bool IsDisplayedAdd=>DisplayedItem?.IsAdd==true;
    public bool IsDisplayedGameCard=>!IsDisplayedAdd;
    public string PlayActionText=>IsDisplayedAdd?"Añadir":"Jugar";
    public string DisplayedPlayTime=>DisplayedGame is null?"—":MainViewModel.FormatDuration(DisplayedGame.Game.TrackedPlayTime+DisplayedGame.Game.ImportedPlayTime);
    public string DisplayedLastPlayed=>DisplayedGame?.Game.LastPlayedUtc?.ToLocalTime().ToString("g")??"Todavía no jugado";
    public string DisplayedInstallation=>DisplayedGame?.InstallationState??"Sin instalación";
    public string DisplayedSyncStatus=>DisplayedGame is null?"⚠ Guardada solo en este equipo":!DisplayedGame.HasSavePath?"⚠ Partidas sin proteger":!source.IsGoogleDriveConnected?"⚠ Guardada solo en este equipo":HumanStatus(source.CloudGames.FirstOrDefault(value=>value.GameId==DisplayedGame.Game.Id)?.Overall);
    private ConsoleThemePalette Theme=>ConsoleThemeService.Get(Preferences.ConsoleTheme);
    public Brush DisplayedSyncStatusBrush=>Theme.Brush(DisplayedGame is not null&&DisplayedGame.HasSavePath&&source.IsGoogleDriveConnected?Theme.Success:Theme.Warning);
    public string DisplayedBriefStatus=>DisplayedGame?.HumanStatus??DisplayedSyncStatus;
    public bool CanPlayDisplayed=>DisplayedGame is not null||IsDisplayedAdd;
    public bool IsDisplayedGameHidden=>DisplayedGame is not null&&Preferences.HiddenGameIds.Contains(DisplayedGame.Game.Id);
    public string HideRestoreGameText=>IsDisplayedGameHidden?"Volver a mostrar":"Ocultar juego";
    public ImageSource BackgroundPath=>backgroundImage??ConsoleBackgroundImageService.Default;
    public ConsoleBackgroundPresentationMode BackgroundPresentationMode=>ConsoleBackgroundImageService.PresentationFor(BackgroundPath);
    public bool IsAmbientFit=>BackgroundPresentationMode==ConsoleBackgroundPresentationMode.AmbientFit;
    public string BackgroundImageName=>string.IsNullOrWhiteSpace(Preferences.CustomBackgroundImagePath)?"Predeterminada de SYNCORE":Path.GetFileName(Preferences.CustomBackgroundImagePath);
    public ImageSource? DisplayedLogo=>Preferences.UseGameLogo?displayedLogo?.Source:null;
    public bool HasDisplayedLogo=>DisplayedLogo is not null;
    public bool ShowIdentityFallbackTitle=>!HasDisplayedLogo;
    public bool ShowSecondaryGameTitle=>Preferences.ShowGameTitle&&HasDisplayedLogo;
    public VerticalAlignment CarouselVerticalAlignment=>Preferences.CarouselPosition switch{"Centro" or "Izquierda" or "Derecha"=>VerticalAlignment.Center,"Abajo"=>VerticalAlignment.Bottom,_=>VerticalAlignment.Top};
    public bool IsCenteredCarousel=>Preferences.CarouselPosition=="Centro";
    public bool IsSideCarousel=>Preferences.CarouselPosition is "Izquierda" or "Derecha";
    public HorizontalAlignment CarouselHorizontalAlignment=>IsSideCarousel?(Preferences.CarouselPosition=="Izquierda"?HorizontalAlignment.Left:HorizontalAlignment.Right):HorizontalAlignment.Stretch;
    public double CarouselHeight=>IsSideCarousel?820:350;
    public double CarouselWidth=>IsSideCarousel?520:double.NaN;
    public double GameInformationWidth=>IsSideCarousel?740:960;
    public double GameDetailsWidth=>double.NaN;
    public double GameDetailsHeight=>IsCenteredCarousel?210:340;
    public double InterfaceHorizontalOffset=>Preferences.InterfaceHorizontalOffset;
    public Thickness GameDetailsMargin=>IsSideCarousel?new(Preferences.CarouselPosition=="Izquierda"?720:60,0,Preferences.CarouselPosition=="Derecha"?720:60,220):new(88,0,88,Preferences.CarouselPosition=="Abajo"?52+InterfaceScale*(229-CarouselVerticalOffset+132*CarouselScale*FocusedCoverScale):112-(IsCenteredCarousel?Math.Max(0,132*CarouselScale*(FocusedCoverScale-1.2))*InterfaceScale:0));
    public double CarouselVerticalOffset
    {
        get
        {
            var expansion=350*(CarouselScale-1)/2;
            return Preferences.CarouselPosition switch
            {
                "Izquierda" or "Derecha"=>-38,
                "Centro"=>-38+Math.Clamp(Preferences.CarouselVerticalOffset,-120,Math.Min(120,Math.Max(0,190-132*CarouselScale*FocusedCoverScale))),
                "Abajo"=>Math.Clamp(Preferences.CarouselVerticalOffset,-120,-Math.Max(0,expansion))-Math.Max(0,132*CarouselScale*(FocusedCoverScale-1.2)),
                _=>Math.Clamp(Preferences.CarouselVerticalOffset,expansion,150-expansion)+Math.Max(0,132*CarouselScale*(FocusedCoverScale-1.3))
            };
        }
    }
    public double CarouselScale=>Preferences.CarouselCoverSize/100d;
    public double FocusedCoverScale=>Preferences.FocusedCoverSize/100d;
    public Thickness CarouselItemMargin=>new(0,38,0,38);
    public string Clock{get=>clock;private set{clock=value;OnChanged();}}
    public string NetworkStatus{get=>networkStatus;private set{if(networkStatus==value)return;networkStatus=value;OnChanged();}}
    private void NetworkAddressChanged(object? sender,EventArgs e)=>RefreshNetworkStatus();
    private void NetworkAvailabilityChanged(object? sender,NetworkAvailabilityEventArgs e)=>RefreshNetworkStatus();
    private void RefreshNetworkStatus()
    {
        var revision=Interlocked.Increment(ref networkRevision);
        _=Task.Run(ConsoleNetworkStatus.Read).ContinueWith(task=>Application.Current?.Dispatcher.BeginInvoke(()=>{if(revision==networkRevision&&task.IsCompletedSuccessfully)NetworkStatus=task.Result;}));
    }
    // The header does not count games known not to be installed here, except for conflicts, which need a decision.
    private bool ConcernsThisPc(GameCloudStatus status)=>status.Overall.Contains("Conflicto",StringComparison.OrdinalIgnoreCase)
        ||source.LibraryGames.FirstOrDefault(value=>value.Game.Id==status.GameId) is not {IsInstalled:false};
    private ConsoleSyncStatusPresentation SyncStatus=>ConsoleSyncStatusPresentation.Create(source.Transfers.Current,source.CloudGames.Where(ConcernsThisPc),source.IsGoogleDriveConnected,source.IsSyncBusy||isCheckingPartidas,source.IsUpdateBusy,source.UpdateStatus);
    public string CloudStatus=>SyncStatus.Text;
    public bool IsCloudInteractive=>SyncStatus.Tone!=ConsoleSyncStatusTone.Success;
    private FocusedConsoleElement CloudFocusTarget=>IsCloudInteractive?FocusedConsoleElement.TopCloud:FocusedConsoleElement.TopControllers;
    public string FavoriteActionText=>DisplayedGame?.Game.IsFavorite==true?"Quitar de favoritos":"Favorito";
    public bool IsDisplayedFavorite=>DisplayedGame?.Game.IsFavorite==true;
    internal void UpdateFavoriteState(LibraryGameItem game,bool value)
    {
        source.SetFavoritePresentation(game,value);OnChanged(nameof(FavoriteActionText));OnChanged(nameof(IsDisplayedFavorite));
        if(Preferences.LibrarySort=="Favoritos")
        {
            var id=SelectedItem?.Game?.Game.Id;var index=Math.Max(0,CarouselItems.IndexOf(SelectedItem!));
            if(!value){foreach(var card in CarouselItems.Where(card=>card.Game?.Game.Id==game.Game.Id).ToArray()){CarouselItems.Remove(card);carousel.Remove(card);}}
            else if(game.IsInstalled&&!CarouselItems.Any(card=>card.Game?.Game.Id==game.Game.Id)){var card=beforeFavoritesItems.FirstOrDefault(card=>card.Game?.Game.Id==game.Game.Id)??new ConsoleCarouselItem(game,false,false);var at=CarouselItems.TakeWhile(card=>StringComparer.CurrentCultureIgnoreCase.Compare(card.Name,game.Game.Name)<0).Count();CarouselItems.Insert(at,card);carousel.Insert(at,card);}
            RestoreCarouselSelection(id,index);OnChanged(nameof(IsFavoritesEmpty));OnChanged(nameof(IsLibraryEmpty));
        }
    }
    public bool IsFavoritesEmpty=>Preferences.LibrarySort=="Favoritos"&&CarouselItems.Count==0&&!source.IsLibraryLoading&&!source.IsLibraryLoadFailed;
    public Brush CloudStatusBrush=>Theme.Brush(SyncStatus.Tone switch{ConsoleSyncStatusTone.Error=>Theme.Error,ConsoleSyncStatusTone.Warning=>Theme.Warning,ConsoleSyncStatusTone.Active=>Theme.Accent,_=>Theme.Success});
    public string CloudDetail=>source.IsGoogleDriveConnected?source.GoogleDriveAccountText:"Sin cuenta conectada";
    public string PendingOperationsText=>TransferSnapshot.PendingCount switch{0=>"Sin operaciones pendientes",1=>"1 operación pendiente",var count=>$"{count} operaciones pendientes"};
    private TransferCenterSnapshot TransferSnapshot=>source.Transfers.Current;
    public bool IsTransferCenterVisible=>TransferSnapshot.IsVisible;public string TransferCenterGame=>TransferSnapshot.JustCompleted?"✓ Todo sincronizado":TransferSnapshot.PrimaryGameName;public string TransferCenterStatus=>TransferSnapshot.JustCompleted?"Todas las operaciones están verificadas.":TransferSnapshot.CompactStatus+(TransferSnapshot.GlobalPercentage is double percentage?$" · {percentage:0} %":"");public string TransferCenterPending=>TransferSnapshot.PendingGameCount==1?"1 juego pendiente":$"{TransferSnapshot.PendingGameCount} juegos pendientes";public bool IsTransferProgressVisible=>!TransferSnapshot.JustCompleted&&TransferSnapshot.HasBlockingWork;public bool IsTransferProgressIndeterminate=>TransferSnapshot.GlobalPercentage is null;public double TransferProgress=>TransferSnapshot.GlobalPercentage??0;
    public void HideTransferCenter()=>source.Transfers.HideManually();
    public string LastCheckText=>Activities.FirstOrDefault()?.Time is string time?$"Última actividad: {time}":"Sin actividad reciente";
    public bool ShowingCopyEntries=>copiesFilter==ConsoleCopiesFilter.Copies;
    public bool ShowingErrorEntries=>copiesFilter==ConsoleCopiesFilter.Errors;
    public bool HasFilteredCloudGames=>FilteredCloudGames.Any();
    public string EmptyCopiesMessage=>ShowingErrorEntries?"No hay problemas con tus partidas.":"No hay copias disponibles.";
    private IReadOnlyList<ControllerControlCenterItem> quickControllers=[];
    private string? quickControllerIdentity;
    public ControllerControlCenterItem? QuickController=>quickControllers.FirstOrDefault(item=>item.Identity==quickControllerIdentity)??(quickControllers.Count==1?quickControllers[0]:null);
    public string QuickDeviceText=>IsControllerInput?(QuickController is {} item?$"{item.Name} · {item.Battery}":ControllerStatus):"Teclado";
    internal void SetQuickControllers(IReadOnlyList<ControllerControlCenterItem> items,string? identity){quickControllers=items;quickControllerIdentity=identity;OnChanged(nameof(QuickController));OnChanged(nameof(QuickDeviceText));}
    public string ControllerStatus{get=>controllerStatus;private set{controllerStatus=value;OnChanged();}}
    public string InputStatus=>gamepad.IsConnected&&gamepad.IsPhysicalDevice?$"{ConsoleInputBindings.ControllerName(gamepad.ControllerFamily)} conectado":"Teclado activo";
    public string BatteryStatus{get=>batteryStatus;private set{batteryStatus=value;OnChanged();OnChanged(nameof(HasBattery));}}
    public bool HasMainsPower { get; private set; }
    public bool HasBattery=>!string.IsNullOrWhiteSpace(BatteryStatus);
    public bool BatteryCharging{get=>batteryCharging;private set{batteryCharging=value;OnChanged();}}
    public bool BatteryPowerConnected{get=>batteryPowerConnected;private set{batteryPowerConnected=value;OnChanged();}}
    public int? BatteryPercent{get=>batteryPercent;private set{batteryPercent=value;OnChanged();OnChanged(nameof(BatteryFillWidth));OnChanged(nameof(BatteryFillHeight));OnChanged(nameof(BatteryBrush));}}
    public double BatteryFillWidth=>Math.Clamp((BatteryPercent??0)/100d*28,0,28);
    public double BatteryFillHeight=>Math.Clamp((BatteryPercent??0)/100d*24,0,24);
    public Brush BatteryBrush=>Theme.Brush(BatteryPercent<20?Theme.Error:BatteryPercent<=50?Theme.Warning:Theme.Success);
    public string InputDeviceNotice{get=>inputDeviceNotice;private set{inputDeviceNotice=value;OnChanged();OnChanged(nameof(HasInputDeviceNotice));}}
    public bool HasInputDeviceNotice=>!string.IsNullOrWhiteSpace(InputDeviceNotice);
    public string AudioStatus=>audio.AudioStatus;
    public string AudioOutputDevice=>audio.OutputDevice;
    public string AmbientSoundName=>string.IsNullOrWhiteSpace(Preferences.CustomAmbientAudioPath)?"Predeterminado de SYNCORE":Path.GetFileName(Preferences.CustomAmbientAudioPath);
    public bool IsControllerInput=>inputDevice.IsController;
    public bool IsKeyboardInput=>inputDevice.IsKeyboard;
    public string CopiesLegendText=>"Partidas y nube";
    public string SearchLegendText=>"Buscar";
    public string CopiesKeyboardGlyph=>ConsoleInputBindings.For(ConsoleAction.Copies).KeyboardGlyph;
    public string SearchKeyboardGlyph=>ConsoleInputBindings.For(ConsoleAction.Search).KeyboardGlyph;
    public string ControllerAcceptGlyph=>ConsoleInputBindings.ControllerGlyph(ConsoleAction.Accept,gamepad.ControllerFamily);
    public string ControllerBackGlyph=>ConsoleInputBindings.ControllerGlyph(ConsoleAction.Back,gamepad.ControllerFamily);
    public string ControllerCopiesGlyph=>ConsoleInputBindings.ControllerGlyph(ConsoleAction.Copies,gamepad.ControllerFamily);
    public string ControllerSearchGlyph=>ConsoleInputBindings.ControllerGlyph(ConsoleAction.Search,gamepad.ControllerFamily);
    public string ControllerMenuGlyph=>ConsoleInputBindings.ControllerGlyph(ConsoleAction.Menu,gamepad.ControllerFamily);
    public string ControllerDetailsGlyph=>ConsoleInputBindings.ControllerGlyph(ConsoleAction.Details,gamepad.ControllerFamily);
    public FocusedConsoleElement FocusedConsoleElement=>focus.FocusedElement;
    public bool IsGameCardExpanded=>IsLibrary&&!IsCloudPanelOpen&&(focus.FocusedElement is FocusedConsoleElement.GameCarousel or FocusedConsoleElement.ActionPlay or FocusedConsoleElement.ActionMore);
    public double EffectiveFocusedCoverScale=>IsGameCardExpanded?FocusedCoverScale:1;
    public bool IsGameDetailsVisible=>IsLibrary&&focus.FocusedElement is FocusedConsoleElement.GameCarousel or FocusedConsoleElement.ActionPlay or FocusedConsoleElement.ActionMore;
    public bool IsTopCloudFocused=>focus.FocusedElement==FocusedConsoleElement.TopCloud;
    public bool IsTopControllersFocused=>focus.FocusedElement==FocusedConsoleElement.TopControllers;
    public bool IsTopSettingsFocused=>focus.FocusedElement==FocusedConsoleElement.TopSettings;
    public bool IsActionPlayFocused=>focus.FocusedElement==FocusedConsoleElement.ActionPlay;
    public bool IsActionMoreFocused=>focus.FocusedElement==FocusedConsoleElement.ActionMore;
    public Brush PlayActionBackground=>Theme.Brush(IsActionPlayFocused?Theme.Accent:Theme.Panel);
    public string Notification{get=>notification;private set{notification=value;OnChanged();OnChanged(nameof(HasNotification));}}
    public bool HasNotification=>Preferences.ShowNotifications&&!string.IsNullOrWhiteSpace(Notification);
    public bool IsBooting{get=>isBooting;private set{isBooting=value;OnChanged();}}
    public bool IsCloudPanelOpen{get=>isCloudPanelOpen;set{isCloudPanelOpen=value;OnChanged();NotifyFocusChanged();}}
    public bool IsGameActionsOpen{get=>isGameActionsOpen;set{if(isGameActionsOpen==value)return;isGameActionsOpen=value;OnChanged();}}
    public bool ShowClock=>Preferences.ShowClock;
    public bool ShowCommandBar=>Preferences.ShowCommandBar;
    public double BackgroundOpacity=>Preferences.BackgroundIntensity/100d;
    public double InterfaceScale=>Preferences.InterfaceScale switch{"Pequeña"=>.92,"Grande"=>1.08,_=>1};
    public bool ReducedTransparency=>Preferences.ReduceTransparency;
    public bool ReducedAnimations=>Preferences.ReduceAnimations;
    public string EffectiveBackgroundMotion=>Preferences.ReduceAnimations?"Estático":Preferences.BackgroundMotion;
    public string BackgroundMotionSpeed=>Preferences.BackgroundMotionSpeed;
    public int QuickInterfaceVolume{get=>Preferences.InterfaceVolume;set{Preferences.InterfaceVolume=value;SavePreferences();OnChanged();}}
    public int QuickMusicVolume{get=>Preferences.MusicVolume;set{Preferences.MusicVolume=value;SavePreferences();OnChanged();}}
    public bool QuickMusicEnabled{get=>Preferences.AmbientMusic;set{Preferences.AmbientMusic=value;SavePreferences();OnChanged();}}
    public bool QuickNotificationsEnabled{get=>Preferences.ShowNotifications;set{Preferences.ShowNotifications=value;SavePreferences();OnChanged();}}
    public bool QuickReducedAnimations{get=>Preferences.ReduceAnimations;set{Preferences.ReduceAnimations=value;SavePreferences();OnChanged();}}
    public bool QuickOffline{get=>Preferences.WorkOffline;set{Preferences.WorkOffline=value;SavePreferences();OnChanged();}}
    public bool IsLibrary=>EffectiveView==ConsoleView.Library;
    public bool IsLibraryLoadingEmpty=>source.IsLibraryLoadingEmpty;
    public bool IsLibraryEmpty=>source.IsLibraryEmpty&&!IsFavoritesEmpty;
    public bool IsLibraryErrorEmpty=>source.IsLibraryErrorEmpty;
    public bool IsLibraryLoadFailed=>source.IsLibraryLoadFailed;
    public string? LibraryLoadError=>source.LibraryLoadError;
    public ICommand RetryLibraryCommand=>source.RefreshCommand;
    public bool IsDetails=>EffectiveView==ConsoleView.Details;
    public bool IsCopies=>EffectiveView==ConsoleView.Copies;
    public bool IsSearch=>EffectiveView==ConsoleView.Search;
    public bool IsSettings=>EffectiveView==ConsoleView.Settings;
    public bool IsActivity=>EffectiveView==ConsoleView.Activity;
    public bool IsQuickMenu=>shell.View==ConsoleView.QuickMenu;
    public bool IsIdle=>shell.View==ConsoleView.Idle;
    private ConsoleView EffectiveView=>shell.View is ConsoleView.QuickMenu or ConsoleView.Idle?underlayView:shell.View;
    public string SearchText{get=>searchText;set{searchText=value??"";OnChanged();RefreshSearch();}}
    public ConsoleSettingsCategory? SelectedSettingsCategory{get=>selectedSettingsCategory;set{selectedSettingsCategory=value;OnChanged();OnChangedSettingsCategory();BuildSettings();}}
    public bool IsSoundSettings=>SelectedSettingsCategory?.Key=="AudioController";
    public bool IsControllerSettings=>SelectedSettingsCategory?.Key=="Controllers";
    public bool IsDisplaySettings=>SelectedSettingsCategory?.Key=="Display";
    public bool IsCloudSettings=>SelectedSettingsCategory?.Key=="Cloud";
    public bool IsScraperSettings=>SelectedSettingsCategory?.Key=="Cloud";
    public bool IsSystemSettings=>SelectedSettingsCategory?.Key=="SystemAbout";
    public bool IsAboutSettings=>false;
    public bool IsGenericSettings=>!IsDisplaySettings&&!IsSoundSettings&&!IsControllerSettings&&!IsCloudSettings&&!IsScraperSettings&&!IsSystemSettings&&!IsAboutSettings;
    public string WindowTitle=>$"{ProductIdentity.DisplayName} — Modo consola";public string VersionText=>$"{ProductIdentity.DisplayName} {AppVersionInfo.Version}";
    public string EngineText=>"Motor estable v0.3.17";

    private Task? entryInitialization,ambientStartup;
    public async Task EnterAsync()
    {
        await InitializeForEntryAsync();_ = StartAmbientOnceAsync();if(source.IsLibraryLoading)await source.WaitForInitialLocalLibraryAsync();
        BuildCarousel();BuildActivities();SearchText="";
        var remembered=CarouselItems.FirstOrDefault(value=>value.Game is not null&&value.Game.Game.Id==shell.SelectedGameId);
        SelectedItem=remembered??CarouselItems.FirstOrDefault(value=>value.Game is not null)??CarouselItems.FirstOrDefault();
        backgroundImage=await ConsoleBackgroundImageService.LoadAsync(Preferences.DynamicGameBackground?SelectedItem?.Game?.Game.BackgroundPath:null,Preferences.CustomBackgroundImagePath);DisplayedItem=SelectedItem;underlayView=shell.View is ConsoleView.QuickMenu or ConsoleView.Idle?ConsoleView.Library:shell.View;
        lastDynamicBackground=Preferences.DynamicGameBackground;lastCustomBackground=Preferences.CustomBackgroundImagePath;
        Clock=FormatClock();SetController(gamepad.IsConnected,gamepad.BatteryPercent);RefreshPowerStatus();
        ShowSyncToast();ShowInputNotice(inputDevice.IsController?"Mando conectado":"Teclado activo");IsBooting=Preferences.ShowStartupAnimation;OnViewsChanged();if(IsBooting){ControllerRuntimeDiagnostics.Write("AutoMode",$"transitionShown; durationMs={StartupTransitionDuration.TotalMilliseconds:0}");await Task.Delay(StartupTransitionDuration);IsBooting=false;ControllerRuntimeDiagnostics.Write("AutoMode","transitionHidden");}
        if(!string.IsNullOrWhiteSpace(Preferences.CustomBackgroundImagePath)&&!await ConsoleBackgroundImageService.ValidateAsync(Preferences.CustomBackgroundImagePath)){Preferences.CustomBackgroundImagePath=null;await shell.SavePreferencesAsync();}OnChanged(nameof(BackgroundPath));OnChanged(nameof(BackgroundImageName));OnChanged(nameof(AudioStatus));
    }

    internal async Task StartAmbientForStartupAsync(){await InitializeForEntryAsync();await StartAmbientOnceAsync();}
    private Task InitializeForEntryAsync()=>entryInitialization??=InitializeEntryCoreAsync();
    private async Task InitializeEntryCoreAsync(){await shell.EnterAsync();ConsoleThemeChanged?.Invoke(Preferences.ConsoleTheme);audio.Apply(Preferences);gamepad.Configure(Preferences.DeadZone,Preferences.StickRepeat);}
    private Task StartAmbientOnceAsync()=>ambientStartup??=StartAmbientAudioAsync();

    private async Task StartAmbientAudioAsync()
    {
        try
        {
            await audio.EnterAsync(Preferences);
            if(Preferences.AmbientMusic&&!string.IsNullOrWhiteSpace(Preferences.CustomAmbientAudioPath)&&!audio.UsingCustomAmbient){Preferences.CustomAmbientAudioPath=null;await shell.SavePreferencesAsync();OnChanged(nameof(AmbientSoundName));}
            OnChanged(nameof(AudioStatus));
        }
        catch { }
    }

    public void Tick()
    {
        Clock=FormatClock();RefreshPowerStatus();
        var minutes=Preferences.IdleAfter switch{"5 minutos"=>5,"10 minutos"=>10,"20 minutos"=>20,_=>0};
        if(minutes>0&&shell.View!=ConsoleView.Idle&&DateTimeOffset.UtcNow-lastInputUtc>=TimeSpan.FromMinutes(minutes)){underlayView=EffectiveView;shell.Open(ConsoleView.Idle);OnViewsChanged();}
    }

    public void RegisterInput()
    {
        lastInputUtc=DateTimeOffset.UtcNow;
        if(shell.View==ConsoleView.Idle){shell.Back();OnViewsChanged();}
    }

    internal void ForceIdleForTest(){underlayView=EffectiveView;shell.Open(ConsoleView.Idle);OnViewsChanged();}
    public void SetController(bool connected,int? battery)
    {
        feedback.ControllerConnectionChanged(connected);
        if(!connected)
        {
            var wasController=inputDevice.IsController;inputDevice.UseKeyboard();ControllerStatus="Teclado activo";NotifyInputDeviceChanged();if(wasController)ShowInputNotice("Mando desconectado");
        }
        else
        {
            var changed=inputDevice.UseController(true);ControllerStatus=gamepad.IsPhysicalDevice?$"{ConsoleInputBindings.ControllerName(gamepad.ControllerFamily)} conectado":"Mando simulado";NotifyInputDeviceChanged();if(changed)ShowInputNotice(ControllerStatus);
        }
    }
    internal void SetControllerPresentationForValidation(bool connected){ControllerStatus=connected?"Mando simulado para validación":"Teclado activo";var changed=connected?inputDevice.UseController(true):inputDevice.UseKeyboard();NotifyInputDeviceChanged();if(changed)ShowInputNotice(connected?"Mando conectado":"Mando desconectado");}
    internal void SetPowerPresentationForValidation(bool available,int? percent,bool charging=false){BatteryPercent=available?percent:null;BatteryStatus=available&&percent.HasValue?$"{percent.Value}%":"";BatteryCharging=available&&charging;BatteryPowerConnected=available&&charging;}
    public void UseKeyboard(){if(inputDevice.UseKeyboard()){NotifyInputDeviceChanged();ShowInputNotice("Teclado activo");}ControllerStatus="Teclado activo";}
    public void UseController(){if(gamepad.IsConnected){if(inputDevice.UseController(true)){NotifyInputDeviceChanged();ShowInputNotice("Mando conectado");}ControllerStatus=gamepad.IsPhysicalDevice?$"{ConsoleInputBindings.ControllerName(gamepad.ControllerFamily)} conectado":"Mando simulado";}}
    internal IDisposable BeginUserFeedback(ConsoleAction action,bool emitInitial=true)=>feedback.BeginUserInteraction(action,emitInitial);
    internal IDisposable BeginUserFeedback(ConsoleFeedbackCue cue)=>feedback.BeginUserInteraction(cue);
    internal void NotifyPointerConfirmFeedback()=>feedback.PlayUser(ConsoleFeedbackCue.Confirm,false);
    internal void NotifySuccessFeedback()=>feedback.PlaySystem(ConsoleFeedbackCue.Success);
    public void RefreshControllerProfile(){if(gamepad.IsConnected)ControllerStatus=gamepad.IsPhysicalDevice?$"{ConsoleInputBindings.ControllerName(gamepad.ControllerFamily)} conectado":"Mando simulado";NotifyInputDeviceChanged();OnChanged(nameof(InputStatus));}

    private void RefreshPowerStatus()
    {
        var status=power.Read();HasMainsPower=!status.HasBattery&&status.HasExternalPower;OnChanged(nameof(HasMainsPower));var presentation=ConsolePowerPresentation.From(status);BatteryPercent=presentation.IsVisible?presentation.Percent:null;BatteryStatus=presentation.IsVisible?$"{presentation.Percent!.Value}%":"";BatteryCharging=presentation.IsCharging;BatteryPowerConnected=presentation.ShowPowerGlyph;
    }

    public void MoveSelection(ConsoleAction action)
    {
        if(CarouselItems.Count==0)return;var index=SelectedItem is null?0:CarouselItems.IndexOf(SelectedItem);
        var next=navigation.Move(index,CarouselItems.Count,action,Math.Max(4,Preferences.VisibleGames));
        if(next>=0)SelectedItem=CarouselItems[next];
    }

    public bool NavigateFocus(ConsoleAction action)
    {
        var before=focus.FocusedElement;var moved=NavigateShellFocus(action);
        // That card has no "more actions" button, so the focus must not move onto it.
        if(IsDisplayedAdd&&focus.FocusedElement==FocusedConsoleElement.ActionMore){focus.Set(FocusedConsoleElement.ActionPlay);return before!=FocusedConsoleElement.ActionPlay;}
        return moved;
    }

    private bool NavigateShellFocus(ConsoleAction action)
    {
        if(!IsLibrary)return false;
        if(IsSideCarousel)
        {
            if(focus.FocusedElement==FocusedConsoleElement.GameCarousel)
            {
                if(action is ConsoleAction.Up or ConsoleAction.Down){if(CarouselItems.Count==0)return false;var index=SelectedItem is null?0:CarouselItems.IndexOf(SelectedItem);SelectedItem=CarouselItems[(index+(action==ConsoleAction.Up?-1:1)+CarouselItems.Count)%CarouselItems.Count];return true;}
                if(action==ConsoleAction.Right)return focus.Set(FocusedConsoleElement.ActionPlay);
                if(action==ConsoleAction.Left)return focus.Set(CloudFocusTarget);
            }
            if(focus.FocusedElement==FocusedConsoleElement.ActionPlay&&action==ConsoleAction.Left)return focus.Set(FocusedConsoleElement.GameCarousel);
            if(focus.FocusedElement==FocusedConsoleElement.ActionMore&&action==ConsoleAction.Left)return focus.Set(FocusedConsoleElement.ActionPlay);
            if(focus.FocusedElement is FocusedConsoleElement.TopCloud or FocusedConsoleElement.TopControllers or FocusedConsoleElement.TopSettings && action==ConsoleAction.Down)return focus.Set(FocusedConsoleElement.GameCarousel);
            if(focus.FocusedElement is FocusedConsoleElement.ActionPlay or FocusedConsoleElement.ActionMore && action==ConsoleAction.Up)return focus.Set(CloudFocusTarget);
        }
        if(Preferences.CarouselPosition=="Abajo")
        {
            if(focus.FocusedElement is FocusedConsoleElement.TopCloud or FocusedConsoleElement.TopControllers or FocusedConsoleElement.TopSettings && action==ConsoleAction.Down)return focus.Set(FocusedConsoleElement.ActionPlay);
            if(focus.FocusedElement is FocusedConsoleElement.ActionPlay or FocusedConsoleElement.ActionMore){if(action==ConsoleAction.Down)return focus.Set(FocusedConsoleElement.GameCarousel);if(action==ConsoleAction.Up)return focus.Set(CloudFocusTarget);}
            if(focus.FocusedElement==FocusedConsoleElement.GameCarousel && action==ConsoleAction.Up)return focus.Set(FocusedConsoleElement.ActionPlay);
            if(focus.FocusedElement==FocusedConsoleElement.GameCarousel && action==ConsoleAction.Down)return false;
        }
        if(focus.FocusedElement==FocusedConsoleElement.GameCarousel&&action is ConsoleAction.Left or ConsoleAction.Right or ConsoleAction.NextPage or ConsoleAction.PreviousPage or ConsoleAction.Home or ConsoleAction.End)
        {
            var before=SelectedItem;MoveSelection(action);return !ReferenceEquals(before,SelectedItem);
        }
        var moved=focus.Move(action);if(!IsCloudInteractive&&focus.FocusedElement==FocusedConsoleElement.TopCloud)focus.Set(action==ConsoleAction.Left?FocusedConsoleElement.TopSettings:FocusedConsoleElement.TopControllers);return moved;
    }

    public void ActivateFocused()
    {
        var activation=focus.Activate();feedback.Play(ConsoleFeedbackCue.Confirm);
        // The "Añadir juego" card has a single action, wherever it is activated from.
        if(IsDisplayedAdd&&activation is ConsoleActivation.Play or ConsoleActivation.OpenGameActions){AddGameRequested?.Invoke();return;}
        switch(activation)
        {
            case ConsoleActivation.OpenCloud:OpenTopStatus();break;
            case ConsoleActivation.OpenControlCenter:ControlCenterRequested?.Invoke();break;
            case ConsoleActivation.OpenSettings:OpenWithoutSound(ConsoleView.Settings);break;
            case ConsoleActivation.Play:RequestPlay();break;
            case ConsoleActivation.OpenGameActions:OpenGameActionView(ConsoleView.Details);break;
            case ConsoleActivation.OpenQuickMenu:OpenQuickMenu();break;
        }
    }

    public void SetFocus(FocusedConsoleElement value)=>focus.Set(value==FocusedConsoleElement.TopCloud?CloudFocusTarget:value);
    public void NotifySecondaryFocusChanged()=>feedback.Play(ConsoleFeedbackCue.Navigate);
    public void NotifyUnavailableAction()=>feedback.PlaySystem(ConsoleFeedbackCue.WarningError);
    internal async Task<bool> ValidateGameAudioTransitionAsync(){await audio.SetPausedForGameAsync(true);await audio.SetPausedForGameAsync(false);OnChanged(nameof(AudioStatus));return audio.IsAmbientPlaying;}

    public void AdjustSetting(int index,int direction)
    {
        if(index<0||index>=CurrentSettings.Count)return;var item=CurrentSettings[index];direction=Math.Sign(direction);
        if(item.IsToggle)item.BoolValue=direction>=0;
        else if(item.IsRange)item.NumberValue=Math.Clamp(item.NumberValue+direction*5,item.Minimum,item.Maximum);
        else if(item.IsChoice&&item.Choices.Count>0){var current=Math.Max(0,Array.IndexOf(item.Choices.ToArray(),item.ChoiceValue));item.ChoiceValue=item.Choices[(current+direction+item.Choices.Count)%item.Choices.Count];}
    }

    public void ActivateSetting(int index)
    {
        if(index<0||index>=CurrentSettings.Count)return;var item=CurrentSettings[index];if(item.IsToggle)item.BoolValue=!item.BoolValue;else if(item.IsAction)item.ExecuteAction();
    }


    public void Accept()
    {
        if(IsIdle){RegisterInput();return;}
        if(EffectiveView==ConsoleView.Library)ActivateFocused();
    }

    public bool Back()
    {
        if(IsGameActionsOpen){feedback.Play(ConsoleFeedbackCue.Back);IsGameActionsOpen=false;return true;}
        var target=ConsoleBackPolicy.Resolve(shell.View,IsCloudPanelOpen);if(target==ConsoleBackTarget.None)return false;
        feedback.Play(ConsoleFeedbackCue.Back);
        if(IsActivity){OpenWithoutSound(ConsoleView.Copies);return true;}
        switch(target)
        {
            case ConsoleBackTarget.CloseOverlay:IsCloudPanelOpen=false;return true;
            default:shell.Back();OnViewsChanged();return true;
        }
    }

    public void Open(ConsoleView view)
    {
        feedback.Play(ConsoleFeedbackCue.Confirm);if(view==ConsoleView.QuickMenu){OpenQuickMenu();return;}
        OpenWithoutSound(view);
    }

    private void OpenWithoutSound(ConsoleView view){IsGameActionsOpen=false;shell.Open(view);underlayView=view;OnViewsChanged();}
    private void OpenGameActionView(ConsoleView view){if(view==ConsoleView.Details&&DisplayedGame is null)return;IsGameActionsOpen=false;Open(view);}
    private void RequestGameAction(ConsoleGameContextAction action)
    {
        var game=DisplayedGame;if(game is null){feedback.PlaySystem(ConsoleFeedbackCue.WarningError);return;}IsGameActionsOpen=false;feedback.Play(ConsoleFeedbackCue.Confirm);GameContextActionRequested?.Invoke(action,game);
    }

    private void OpenQuickMenu()
    {
        if(shell.View==ConsoleView.QuickMenu){Back();return;}underlayView=EffectiveView;shell.Open(ConsoleView.QuickMenu);OnViewsChanged();
    }

    private void OpenCopies(ConsoleCopiesFilter filter)
    {
        if(IsCopies){copiesFilter=filter;SelectedSaveCloudItem=VisibleSaveCloudItems.FirstOrDefault();ShowSaveTechnicalDetails=false;OnChanged(nameof(ShowSaveTechnicalDetails));NotifyCopiesFilterChanged();NotifySaveCloudState();return;}
        copiesFilter=filter;NotifyCopiesFilterChanged();OpenGameActionView(ConsoleView.Copies);_ = LoadSaveCloudItemsAsync();
    }

    internal async Task LoadSaveCloudItemsAsync()
    {
        var revision=Interlocked.Increment(ref saveCloudRevision);
        var selectedId=SelectedSaveCloudItem?.Game.Game.Id;
        IsSaveCloudLoading=true;SaveCloudError=null;NotifySaveCloudState();
        if(source.IsLibraryLoading)return;
        if(source.LibraryLoadError is not null){SaveCloudError=source.LibraryLoadError;IsSaveCloudLoading=false;NotifySaveCloudState();return;}
        try
        {
            var evidence=await source.GetConsoleCloudEvidenceAsync();
            var status=source.CloudGames.ToDictionary(value=>value.GameId);var installedHere=await source.GetGamesInstalledHereAsync();
            var games=source.Games.Count>0?source.Games.Select(game=>source.LibraryGames.FirstOrDefault(value=>value.Game.Id==game.Id)??new LibraryGameItem(game,null)):source.LibraryGames.AsEnumerable();
            var items=games.Select(game=>
            {
                evidence.TryGetValue(game.Game.Id,out var found);
                return new ConsoleSaveCloudItem(game,status.GetValueOrDefault(game.Game.Id),found.Set,found.Package,source.IsGoogleDriveConnected){InstalledHere=installedHere.Contains(game.Game.Id)};
            }).ToArray();
            if(revision!=saveCloudRevision)return;
            SaveCloudItems.Clear();foreach(var item in items)SaveCloudItems.Add(item);
            SelectedSaveCloudItem=VisibleSaveCloudItems.FirstOrDefault(value=>value.Game.Game.Id==selectedId)??VisibleSaveCloudItems.FirstOrDefault();
        }
        catch(Exception ex){if(revision==saveCloudRevision)SaveCloudError="No se pudieron cargar las partidas. "+ex.Message;}
        finally{if(revision==saveCloudRevision){IsSaveCloudLoading=false;NotifySaveCloudState();}}
    }
    private void NotifySaveCloudState(){foreach(var name in new[]{nameof(IsSaveCloudLoading),nameof(SaveCloudError),nameof(HasSaveCloudError),nameof(VisibleSaveCloudItems),nameof(SaveProblemCount),nameof(SaveProblemCountText),nameof(ProblemsTabText),nameof(SaveCloudHeaderStatus),nameof(IsSaveCloudEmpty),nameof(SaveCloudEmptyMessage)})OnChanged(name);}
    private void OpenSelectedSaveCloudGame()
    {
        var game=SelectedSaveCloudItem?.Game;if(game is null)return;
        var target=CarouselItems.FirstOrDefault(value=>value.Game?.Game.Id==game.Game.Id);if(target is null)return;
        SelectedItem=target;
        Open(ConsoleView.Details);
    }

    private void RequestPlay()
    {
        if(IsDisplayedAdd){AddGameRequested?.Invoke();return;}
        if(DisplayedGame is null){Notification="Añade juegos desde el modo escritorio";shell.Notify(Notification);feedback.PlaySystem(ConsoleFeedbackCue.WarningError);return;}
        Notification="Comprobando partida";shell.Notify("Juego iniciado","Game",DisplayedGame.Game.Id);PlayRequested?.Invoke(DisplayedGame);
    }

    internal Task PauseAmbientForGameAsync()=>audio.SetPausedForGameAsync(true);

    public async Task RestoreAfterGameAsync(bool protectionPending=false)
    {
        BuildCarousel();BuildActivities();SelectedItem=CarouselItems.FirstOrDefault(value=>value.Game is not null&&value.Game.Game.Id==shell.SelectedGameId)??CarouselItems.FirstOrDefault();
        DisplayedItem=SelectedItem;OpenWithoutSound(ConsoleView.Library);focus.Set(FocusedConsoleElement.GameCarousel);Notification=protectionPending?"Protegiendo la partida en segundo plano…":"Biblioteca disponible";await audio.SetPausedForGameAsync(false);OnChanged(nameof(CloudStatus));
    }
    internal void ReportLocalProtection(bool pending,bool verified=true){Notification=pending?"Protegiendo la partida en segundo plano…":verified?"Partida protegida localmente":"La protección de la partida necesita atención";OnChanged(nameof(CloudStatus));}

    internal async Task ResumeWhileGameRunningAsync()
    {
        DisplayedItem=SelectedItem;OpenWithoutSound(ConsoleView.Library);focus.Set(FocusedConsoleElement.GameCarousel);Notification="Juego en ejecución";await audio.SetPausedForGameAsync(false);OnChanged(nameof(CloudStatus));
    }

    public async Task RefreshLibraryAsync(bool refreshSource=true)
    {
        var selectedId=DisplayedGame?.Game.Id;var previousIndex=Math.Max(0,CarouselItems.IndexOf(SelectedItem!));if(refreshSource)await source.RefreshAsync();BuildCarousel();BuildActivities();
        var onAddCard=IsDisplayedAdd;RestoreCarouselSelection(selectedId,previousIndex);
        if(onAddCard&&CarouselItems.FirstOrDefault(item=>item.IsAdd) is{} addCard){SelectedItem=addCard;DisplayedItem=addCard;}
        OnChanged(nameof(CloudStatus));
    }

    public async Task SetGameHiddenAsync(LibraryGameItem item)
    {
        var id=item.Game.Id;var hidden=Preferences.HiddenGameIds.Contains(id);var previousIndex=Math.Max(0,CarouselItems.IndexOf(SelectedItem!));
        if(hidden)Preferences.HiddenGameIds.RemoveAll(value=>value==id);else Preferences.HiddenGameIds.Add(id);
        await shell.SavePreferencesAsync();BuildCarousel();RestoreCarouselSelection(hidden?id:null,previousIndex);
        Notification=hidden?"Juego visible de nuevo":"Juego ocultado";
    }

    public async Task RefreshAfterLibraryRemovalAsync(Guid removedGameId)
    {
        var previousIndex=Math.Max(0,CarouselItems.IndexOf(SelectedItem!));Preferences.HiddenGameIds.RemoveAll(value=>value==removedGameId);await shell.SavePreferencesAsync();BuildCarousel();BuildActivities();RestoreCarouselSelection(null,previousIndex);Notification="Juego eliminado de SYNCORE";
    }

    private void BuildCarousel()
    {
        BuildCarousel(VisibleGames(source.LibraryGames,Preferences.HiddenGameIds,Preferences.ShowHiddenGames));
    }

    private void BuildCarousel(IEnumerable<LibraryGameItem> games)
    {
        carousel.Clear();var values=SortLibrary(games,Preferences.LibrarySort).ToArray();
        foreach(var game in values)carousel.Add(new(game,false,false,Preferences.HiddenGameIds.Contains(game.Game.Id)));
        if(Preferences.LibrarySort!="Favoritos")carousel.Add(new(null,true,false));
        CarouselItems.Clear();foreach(var item in carousel)CarouselItems.Add(item);OnChanged(nameof(IsFavoritesEmpty));OnChanged(nameof(IsLibraryEmpty));
    }

    internal static IEnumerable<LibraryGameItem> VisibleGames(IEnumerable<LibraryGameItem> games,IEnumerable<Guid> hiddenGameIds,bool showHidden)
    {
        var hidden=hiddenGameIds.ToHashSet();return games.Where(value=>!value.Game.IsRemovedFromLibrary&&(showHidden||!hidden.Contains(value.Game.Id)));
    }

    internal static IEnumerable<LibraryGameItem> SortLibrary(IEnumerable<LibraryGameItem> games,string order)
    {
        var visible=order=="Todos los juegos"?games:games.Where(game=>game.IsInstalled);
        return order switch
        {
        "Nombre A–Z" or "Todos los juegos"=>visible.OrderBy(value=>value.Game.Name,StringComparer.CurrentCultureIgnoreCase),
        "Favoritos"=>visible.Where(value=>value.Game.IsFavorite).OrderBy(value=>value.Game.Name,StringComparer.CurrentCultureIgnoreCase),
        "Nombre Z–A"=>visible.OrderByDescending(value=>value.Game.Name,StringComparer.CurrentCultureIgnoreCase),
        _=>visible.OrderByDescending(value=>value.Game.LastPlayedUtc).ThenBy(value=>value.Game.Name,StringComparer.CurrentCultureIgnoreCase)
        };
    }
    private Guid? beforeFavoritesGame;
    private ConsoleCarouselItem[] beforeFavoritesItems=[];
    private void SetLibrarySort(string order)
    {
        var selectedId=SelectedItem?.Game?.Game.Id;var onAddCard=SelectedItem?.IsAdd==true;
        if(order=="Favoritos"&&Preferences.LibrarySort!="Favoritos"){beforeFavoritesGame=selectedId;beforeFavoritesItems=CarouselItems.ToArray();}
        if(order!="Favoritos"&&Preferences.LibrarySort=="Favoritos")selectedId=beforeFavoritesGame??selectedId;
        var existing=CarouselItems.Concat(beforeFavoritesItems).Where(item=>item.Game is not null).DistinctBy(item=>item.Game!.Game.Id).ToDictionary(item=>item.Game!.Game.Id);
        Preferences.LibrarySort=order;
        var games=VisibleGames(source.LibraryGames,Preferences.HiddenGameIds,Preferences.ShowHiddenGames);
        var ordered=SortLibrary(games,order).Select(game=>existing.TryGetValue(game.Game.Id,out var old)&&ReferenceEquals(old.Game,game)?old:new ConsoleCarouselItem(game,false,false,Preferences.HiddenGameIds.Contains(game.Game.Id))).ToArray();
        if(order!="Favoritos")ordered=[..ordered,CarouselItems.Concat(beforeFavoritesItems).FirstOrDefault(item=>item.IsAdd)??new ConsoleCarouselItem(null,true,false)];
        foreach(var item in CarouselItems.Except(ordered).ToArray())CarouselItems.Remove(item);
        for(var index=0;index<ordered.Length;index++){if(!CarouselItems.Contains(ordered[index]))CarouselItems.Insert(index,ordered[index]);else CarouselItems.Move(CarouselItems.IndexOf(ordered[index]),index);}
        carousel.Clear();carousel.AddRange(CarouselItems);SelectedItem=CarouselItems.FirstOrDefault(item=>onAddCard?item.IsAdd:item.Game is not null&&item.Game.Game.Id==selectedId)??CarouselItems.FirstOrDefault();
        if(order!="Favoritos")beforeFavoritesItems=[];OnChanged(nameof(IsFavoritesEmpty));OnChanged(nameof(IsLibraryEmpty));ShowOrderNotice(order);
    }
    internal bool CycleLibrarySort(ConsoleAction action)
    {
        if(!IsLibrary||IsCloudPanelOpen||IsGameActionsOpen||(FocusedConsoleElement!=FocusedConsoleElement.GameCarousel&&CarouselItems.Any(item=>!item.IsAdd))||action is not (ConsoleAction.PreviousPage or ConsoleAction.NextPage))return false;
        string[] orders=["Nombre A–Z","Nombre Z–A","Jugados recientemente","Favoritos","Todos los juegos"];
        var index=Array.IndexOf(orders,Preferences.LibrarySort);
        SetLibrarySort(orders[(Math.Max(0,index)+(action==ConsoleAction.NextPage?1:orders.Length-1))%orders.Length]);SavePreferences();return true;
    }

    private void RestoreCarouselSelection(Guid? selectedId,int previousIndex)
    {
        SelectedItem=selectedId.HasValue?CarouselItems.FirstOrDefault(value=>value.Game?.Game.Id==selectedId):null;
        SelectedItem??=CarouselItems.Count==0?null:CarouselItems[Math.Clamp(previousIndex,0,CarouselItems.Count-1)];DisplayedItem=SelectedItem;NotifyDetails();
    }

    private void ApplyHiddenVisibility(bool show)
    {
        var selectedId=DisplayedGame?.Game.Id;var previousIndex=Math.Max(0,CarouselItems.IndexOf(SelectedItem!));Preferences.ShowHiddenGames=show;BuildCarousel();RestoreCarouselSelection(selectedId,previousIndex);
    }

    private void ShowLibraryPreset(string preset)
    {
        var games=VisibleGames(source.LibraryGames,Preferences.HiddenGameIds,Preferences.ShowHiddenGames);
        games=preset=="Favorites"?games.Where(value=>value.Game.IsFavorite):games.OrderByDescending(value=>value.Game.LastPlayedUtc);
        BuildCarousel(games);SelectedItem=CarouselItems.FirstOrDefault(value=>value.Game is not null)??CarouselItems.FirstOrDefault();DisplayedItem=SelectedItem;Open(ConsoleView.Library);
    }

    private void RefreshSearch()
    {
        SearchResults.Clear();foreach(var item in carousel.Where(value=>value.Game is not null&&(string.IsNullOrWhiteSpace(SearchText)||value.Game.Game.Name.Contains(SearchText,StringComparison.CurrentCultureIgnoreCase))))SearchResults.Add(item);
    }

    private void AppendSearch(string? value)
    {
        if(value=="BORRAR"){if(SearchText.Length>0)SearchText=SearchText[..^1];return;}if(value=="ESPACIO"){SearchText+=" ";return;}if(value?.Length==1)SearchText+=value;
    }

    private void BuildActivities()
    {
        Activities.Clear();
        foreach(var item in shell.Notifications.Take(8))Activities.Add(new(item.Message,item.CreatedUtc.ToLocalTime().ToString("t"),item.Kind));
        foreach(var entry in source.AuditEntries.OrderByDescending(value=>value.TimestampUtc).Select(ToActivity).Where(value=>value is not null).Take(Math.Max(0,10-Activities.Count)).Cast<ConsoleActivityItem>())Activities.Add(entry);
        if(Activities.Count==0)Activities.Add(new("El sistema está preparado",DateTime.Now.ToString("t"),"Info"));
    }

    private ConsoleActivityItem? ToActivity(AuditEntry entry)
    {
        var text=(entry.EventType+" "+entry.Operation+" "+entry.ResultingState).ToLowerInvariant();
        var message=text.Contains("conflict")?"Conflicto detectado":text.Contains("restore")?"Copia restaurada":text.Contains("launch")||text.Contains("sessionstart")?"Juego iniciado":text.Contains("upload")||text.Contains("sync")&&entry.Result.Contains("complete",StringComparison.OrdinalIgnoreCase)?"Partida guardada en la nube":text.Contains("offline")?"Partida guardada en este equipo":text.Contains("recover")?"Conexión recuperada":text.Contains("snapshot")||text.Contains("save")?"Partida comprobada":null;
        return message is null?null:new(message,entry.TimestampUtc.ToLocalTime().ToString("t"),message.Contains("Conflicto")?"Warning":"Info");
    }

    private IReadOnlyList<ConsoleSettingsCategory> BuildCategories()=>[
        Category("General","GENERAL","IconSettings"),Category("Display","APARIENCIA","IconDisplay"),Category("LibraryMultimedia","BIBLIOTECA Y PRESENTACIÓN","IconLibrary"),Category("Osd","OSD DE RENDIMIENTO","IconDisplay"),Category("AudioController","SONIDO","IconSound"),Category("Controllers","MANDOS","IconSound"),
        Category("Cloud","NUBE Y PARTIDAS","IconCloud"),
        Category("Accessibility","ACCESIBILIDAD","IconAccessibility"),Category("SystemAbout","SISTEMA Y ACERCA DE","IconSystem")];

    private static ConsoleSettingsCategory Category(string key,string title,string iconKey)=>new(key,title,Application.Current.TryFindResource(iconKey) as Geometry);

    private void SharedOsdPreferencesChanged(object? sender,EventArgs e){var dispatcher=Application.Current?.Dispatcher;if(dispatcher is not null&&!dispatcher.CheckAccess()){dispatcher.BeginInvoke(()=>SharedOsdPreferencesChanged(sender,e));return;}if(SelectedSettingsCategory?.Key!="Osd")return;CurrentSettings.FirstOrDefault(item=>item.Label=="Temperatura GPU")?.RefreshToggle(Preferences.Osd.ShowGpuTemperature);CurrentSettings.FirstOrDefault(item=>item.Label=="Temperatura CPU")?.RefreshToggle(Preferences.Osd.ShowCpuTemperature);CurrentSettings.FirstOrDefault(item=>item.Label=="Tamaño del OSD")?.RefreshNumber(Preferences.Osd.SizePercent);CurrentSettings.FirstOrDefault(item=>item.Label=="Posición")?.RefreshChoice(Preferences.Osd.Position switch{OsdPosition.TopLeft=>"Superior izquierda",OsdPosition.BottomLeft=>"Inferior izquierda",OsdPosition.BottomRight=>"Inferior derecha",_=>"Superior derecha"});}
    private void BuildSettings()
    {
        CurrentSettings.Clear();var key=SelectedSettingsCategory?.Key;
        void Toggle(string label,string help,Func<bool> get,Action<bool> set,bool rebuild=false)=>CurrentSettings.Add(ConsoleSettingItem.Toggle(label,help,get(),value=>{set(value);SavePreferences();if(rebuild)BuildSettings();}));
        void Choice(string label,string help,Func<string> get,Action<string> set,params string[] choices)=>CurrentSettings.Add(ConsoleSettingItem.Choice(label,help,get(),choices,value=>{set(value);SavePreferences();}));
        void Range(string label,string help,Func<int> get,Action<int> set,int min=0,int max=100,int step=1)=>CurrentSettings.Add(ConsoleSettingItem.Range(label,help,get(),min,max,value=>{set(value);SavePreferences();},step));
        void Action(string label,string help,string action,Action execute)=>CurrentSettings.Add(ConsoleSettingItem.Action(label,help,action,execute));
        switch(key)
        {
            case "Controllers":
                Action("Emparejar por Bluetooth","Busca mandos Bluetooth cercanos.","BUSCAR",()=>ControllerPairingRequested?.Invoke(ControllerPairingMode.Bluetooth));
                Action("Emparejar con adaptador Xbox","Busca mandos Xbox Wireless cercanos.","BUSCAR",()=>ControllerPairingRequested?.Invoke(ControllerPairingMode.XboxAdapter));
                Toggle("Respuesta háptica","Refuerza las acciones del mando con impulsos discretos.",()=>Preferences.InterfaceVibration,v=>Preferences.InterfaceVibration=v);
                Range("Intensidad háptica","Ajusta la fuerza de la respuesta del sistema.",()=>Preferences.VibrationIntensity,v=>Preferences.VibrationIntensity=v,0,200);
                    Choice("Repetición del stick","Velocidad al mantener una dirección.",()=>Preferences.StickRepeat,v=>Preferences.StickRepeat=v,"Lenta","Normal","Rápida");
                    Range("Zona muerta","Filtra movimientos involuntarios.",()=>Preferences.DeadZone,v=>Preferences.DeadZone=v,5,50);
                    Toggle("Atajo del OSD","Menu/Start + View/Select durante un juego muestra u oculta el overlay seleccionado.",()=>Preferences.PerformanceOverlayShortcut,v=>{Preferences.PerformanceOverlayShortcut=v;Preferences.PerformanceOverlayShortcutConfigured=true;},true);
                    if(Preferences.PerformanceOverlayShortcut)Choice("Tecla de compatibilidad de RTSS",PerformanceOverlayService.InspectLocal(Preferences.PerformanceOverlayHotkey).Message+" Solo se usa si la API directa no está disponible.",()=>Preferences.PerformanceOverlayHotkey,v=>Preferences.PerformanceOverlayHotkey=v,"Automático","F8","F9","F10","F11","F12","Ctrl+F10","Ctrl+F11","Ctrl+F12");
                Action("Compatibilidad del botón Guide","Corrección opcional del conflicto de Guide mantenido con Xbox Game Bar. Comprueba la instalación para tu usuario antes de ofrecer cambios.","ABRIR",()=>GuideCompatibilityRequested?.Invoke());
                Action("Reinstalar Xbox Game Bar","Abre su página oficial en Microsoft Store. No instala ni modifica nada automáticamente.","MICROSOFT STORE",()=>GameBarStoreRequested?.Invoke());

                break;
            case "General":
                var arcade=MiniArcadeState.For(paths.ConfigDirectory);
                CurrentSettings.Add(ConsoleSettingItem.Toggle("Mini Arcade al iniciar juegos","Entretenimiento temporal durante la carga.",arcade.Enabled,value=>_=arcade.SetEnabledAsync(value)));
                CurrentSettings.Add(ConsoleSettingItem.Toggle("Sonidos del Mini Arcade","Efectos opcionales; no cambian los sonidos de navegación.",arcade.Sounds,value=>_=arcade.SetSoundsAsync(value)));
                Toggle("Iniciar directamente en Modo consola","Abre esta experiencia al iniciar SYNCORE.",()=>Preferences.StartInConsole,v=>Preferences.StartInConsole=v);
                Toggle("Entrar al conectar un mando","Activa el Modo consola al confirmar un mando real.",()=>Preferences.AutoEnterWithController,v=>Preferences.AutoEnterWithController=v);
                Toggle("Recordar último juego","Mantiene el juego seleccionado entre sesiones.",()=>Preferences.RememberLastGame,v=>Preferences.RememberLastGame=v);
                Toggle("Mostrar notificaciones","Muestra avisos visuales dentro del Modo consola.",()=>Preferences.ShowNotifications,v=>Preferences.ShowNotifications=v);
                Toggle("Transición interna de entrada","Muestra una transición breve interna de 0,35 segundos. No controla el vídeo principal.",()=>Preferences.ShowStartupAnimation,v=>Preferences.ShowStartupAnimation=v);
                break;
            case "Display":
                Choice("Tema","Tema de Modo consola para colores, paneles, foco y diálogos.",()=>Preferences.ConsoleTheme,v=>{Preferences.ConsoleTheme=ConsoleThemeService.Normalize(v);ConsoleThemeChanged?.Invoke(Preferences.ConsoleTheme);NotifyThemeChanged();},ConsoleThemeService.Names.ToArray());

                    Toggle("Mostrar reloj","Visible en la barra superior.",()=>Preferences.ShowClock,v=>Preferences.ShowClock=v);
                    Toggle("Formato de 24 horas","Usa la cultura del sistema por defecto; permite elegir 21:30 en lugar de 9:30.",()=>Preferences.Use24HourClock,v=>Preferences.Use24HourClock=v);

                break;
            case "AudioController":
                Toggle("Sonidos de interfaz","Navegación, aceptar, volver y error.",()=>Preferences.InterfaceSounds,v=>Preferences.InterfaceSounds=v);
                Range("Volumen de interfaz","Volumen independiente de navegación.",()=>Preferences.InterfaceVolume,v=>Preferences.InterfaceVolume=v);
                Toggle("Sonido ambiente","Pista ambiental local en bucle continuo.",()=>Preferences.AmbientMusic,v=>Preferences.AmbientMusic=v);
                Range("Volumen ambiente","Nivel independiente del sonido ambiente.",()=>Preferences.MusicVolume,v=>Preferences.MusicVolume=v,0,150);
                    Toggle("Silenciar al iniciar un juego","Realiza un fade suave antes de jugar.",()=>Preferences.MuteWhenLaunching,v=>Preferences.MuteWhenLaunching=v);
                    Action("Sonido personalizado",AmbientSoundName,string.IsNullOrWhiteSpace(Preferences.CustomAmbientAudioPath)?"CAMBIAR":"RESTAURAR",()=>{if(string.IsNullOrWhiteSpace(Preferences.CustomAmbientAudioPath))ChangeAmbientSoundRequested?.Invoke();else _=RestoreDefaultAmbientAsync();});

                break;
            case "Osd":
                Choice("Modo","Automático prioriza SYNCORE y usa RTSS solo como alternativa.",()=>Preferences.Osd.Mode switch{OsdMode.Own=>"SYNCORE",OsdMode.Rtss=>"RTSS",OsdMode.Auto=>"Automático",_=>"Desactivado"},v=>Preferences.Osd.Mode=v switch{"SYNCORE"=>OsdMode.Own,"RTSS"=>OsdMode.Rtss,"Automático"=>OsdMode.Auto,_=>OsdMode.Disabled},"Desactivado","SYNCORE","RTSS","Automático");
                Choice("Posición","Margen seguro respecto al borde de la pantalla.",()=>Preferences.Osd.Position switch{OsdPosition.TopLeft=>"Superior izquierda",OsdPosition.BottomLeft=>"Inferior izquierda",OsdPosition.BottomRight=>"Inferior derecha",_=>"Superior derecha"},v=>Preferences.Osd.Position=v switch{"Superior izquierda"=>OsdPosition.TopLeft,"Inferior izquierda"=>OsdPosition.BottomLeft,"Inferior derecha"=>OsdPosition.BottomRight,_=>OsdPosition.TopRight},"Superior izquierda","Superior derecha","Inferior izquierda","Inferior derecha");
                Range("Tamaño del OSD","Se aplica al instante.",()=>Preferences.Osd.SizePercent,v=>Preferences.Osd.SizePercent=v,75,150,5);
                Toggle("FPS","Fotogramas por segundo cuando la fuente está disponible.",()=>Preferences.Osd.ShowFps,v=>Preferences.Osd.ShowFps=v);
                Toggle("Frame time","Tiempo por fotograma en milisegundos.",()=>Preferences.Osd.ShowFrameTime,v=>Preferences.Osd.ShowFrameTime=v);
                Toggle("CPU", "Uso total del procesador.",()=>Preferences.Osd.ShowCpu,v=>Preferences.Osd.ShowCpu=v);
                Toggle("GPU", "Uso del adaptador gráfico.",()=>Preferences.Osd.ShowGpu,v=>Preferences.Osd.ShowGpu=v);
                Toggle("RAM", "Memoria física en uso.",()=>Preferences.Osd.ShowRam,v=>Preferences.Osd.ShowRam=v);
                Toggle("VRAM","Memoria gráfica en uso.",()=>Preferences.Osd.ShowVram,v=>Preferences.Osd.ShowVram=v);
                Toggle("Temperatura GPU","Sensor real, si está disponible.",()=>Preferences.Osd.ShowGpuTemperature,v=>Preferences.Osd.ShowGpuTemperature=v);
                Toggle("Temperatura CPU","Sensor fiable, si está disponible.",()=>Preferences.Osd.ShowCpuTemperature,v=>Preferences.Osd.ShowCpuTemperature=v);
                if((Preferences.Osd.Mode is OsdMode.Rtss or OsdMode.Auto)&&PerformanceOverlayService.InspectLocal(Preferences.PerformanceOverlayHotkey).RtssRoot is null)Action("RTSS no disponible","SYNCORE no instalará ni iniciará componentes externos.","ENTENDIDO",()=>{});
                break;
            case "LibraryMultimedia":
                Choice("Orden de juegos","Solo instalados; Todos los juegos incluye también los no instalados.",()=>Preferences.LibrarySort,SetLibrarySort,"Nombre A–Z","Nombre Z–A","Jugados recientemente","Favoritos","Todos los juegos");
                Toggle("Mostrar juegos ocultos","Permite revisar y volver a mostrar juegos ocultos en el carrusel.",()=>Preferences.ShowHiddenGames,ApplyHiddenVisibility);
                Choice("Posición del carrusel","Coloca las carátulas sin limitar el fondo.",()=>Preferences.CarouselPosition,v=>Preferences.CarouselPosition=v,"Arriba","Centro","Abajo","Izquierda","Derecha");
                Range("Tamaño de carátulas","Escala segura del carrusel.",()=>Preferences.CarouselCoverSize,v=>Preferences.CarouselCoverSize=v,80,120);
                Range("Tamaño de carátula en foco","Escala de la carátula seleccionada.",()=>Preferences.FocusedCoverSize,v=>Preferences.FocusedCoverSize=v,100,140,5);
                Range("Separación entre carátulas","De carátulas juntas a mayor espacio entre ellas.",()=>Preferences.CarouselSpacing,v=>Preferences.CarouselSpacing=v,0,20);
                Range("Intensidad del fondo","Brillo de la imagen de fondo: mínimo atenuado, máximo visible.",()=>Preferences.BackgroundIntensity,v=>Preferences.BackgroundIntensity=v,25,100);
                Choice("Movimiento del fondo","Movimiento ambiental sutil aplicado únicamente al artwork del juego.",()=>Preferences.BackgroundMotion,v=>Preferences.BackgroundMotion=v,"Estático","Zoom lento","Pan suave");
                Choice("Velocidad","Ritmo del movimiento ambiental del fondo.",()=>Preferences.BackgroundMotionSpeed,v=>Preferences.BackgroundMotionSpeed=v,"Lenta","Normal","Rápida");


                    Toggle("Usar fondo del juego","Muestra el fondo real cuando está disponible.",()=>Preferences.DynamicGameBackground,v=>Preferences.DynamicGameBackground=v);
                    Toggle("Usar logo del juego","Muestra el logo real cuando está disponible.",()=>Preferences.UseGameLogo,v=>{Preferences.UseGameLogo=v;if(v&&displayedLogo is null)NotifyDetails();});
                    Toggle("Mostrar título","Añade el nombre de texto cuando el diseño lo requiere.",()=>Preferences.ShowGameTitle,v=>Preferences.ShowGameTitle=v);

                break;
            case "Cloud":
                Action("Comprobar ahora","Actualiza el estado de nube y partidas.","COMPROBAR",()=>_=CheckNowAsync());
                Action("Ver copias y conflictos","Abre las copias disponibles y cualquier revisión pendiente.","ABRIR",()=>CopiesCommand.Execute(null));
                Toggle("Mostrar avisos de sincronización","Muestra el Centro de transferencias sin afectar a la sincronización.",()=>source.ShowSyncNotifications,v=>source.ShowSyncNotifications=v);
                break;
            case "Accessibility":
                Range("Ajuste horizontal","Calibración de la interfaz; 0 devuelve al centro.",()=>Preferences.InterfaceHorizontalOffset,v=>Preferences.InterfaceHorizontalOffset=v,-20,20);
                Range("Ajuste vertical","Desplazamiento fino respecto a la posición elegida.",()=>Preferences.CarouselVerticalOffset,v=>Preferences.CarouselVerticalOffset=v,-120,120);
                Choice("Tamaño de interfaz","Escala general para televisor.",()=>Preferences.InterfaceScale,v=>Preferences.InterfaceScale=v,"Pequeña","Normal","Grande");
                Toggle("Reducir animaciones","Evita transiciones no esenciales.",()=>Preferences.ReduceAnimations,v=>Preferences.ReduceAnimations=v);
                Toggle("Mostrar ayuda de controles","Mantiene visibles las indicaciones de mando y teclado.",()=>Preferences.ShowCommandBar,v=>{Preferences.ShowCommandBar=v;Preferences.KeepControlHelpVisible=v;});
                break;
            case "SystemAbout":
                Choice("Inactividad","Atenúa la interfaz sin bloquear Windows.",()=>Preferences.IdleAfter,v=>Preferences.IdleAfter=v,"Nunca","5 minutos","10 minutos","20 minutos");
                Action(source.UpdateAvailable?$"Actualización disponible · v{source.AvailableUpdateVersion}":"Comprobar actualizaciones",source.UpdateAvailable?"La actualización está preparada para revisarla o instalarla.":"Usa el actualizador estable de SYNCORE.",source.UpdateAvailable?"VER ACTUALIZACIÓN":"COMPROBAR",()=>{if(source.IsUpdateBusy)UpdateOverlayRequested?.Invoke();else UpdateCheckRequested?.Invoke();});
                Action("Restablecer preferencias","Restablece solo las preferencias del Modo consola; conserva las API keys protegidas.","RESTABLECER",()=>ResetPreferencesCommand.Execute(null));
                break;
        }
        if(key=="LibraryMultimedia"){CurrentSettings[0].SectionHeading="BIBLIOTECA";CurrentSettings[2].SectionHeading="PRESENTACIÓN";}
    }

    private async Task CheckNowAsync()
    {
        if(isCheckingPartidas)return;isCheckingPartidas=true;NotifyCloudStateChanged();SetNotification("Comprobando la nube");
        try{var drive=await source.TestGoogleDriveAsync();if(drive.State==GoogleDriveConnectionState.Connected)await source.VerifyPendingCloudPackagesAsync();await source.RefreshAsync();if(source.LibraryLoadError is not null)throw new IOException(source.LibraryLoadError);BuildActivities();if(IsCopies)await LoadSaveCloudItemsAsync();}
        catch(Exception ex){SaveCloudError="No se pudo comprobar la nube. "+ex.Message;NotifySaveCloudState();SetNotification("No se pudo comprobar la nube");feedback.PlaySystem(ConsoleFeedbackCue.WarningError);return;}
        finally{isCheckingPartidas=false;NotifyCloudStateChanged();}
        SetNotification(CloudStatus,TimeSpan.FromSeconds(4));feedback.PlaySystem(ConsoleFeedbackCue.Success);
    }

    private void OpenTopStatus()=>OpenCopies(ConsoleCopiesFilter.Copies);

    private async Task TestMusicAsync(){await audio.TestMusicAsync();OnChanged(nameof(AudioStatus));}
    public async Task<bool> SetCustomAmbientSoundAsync(string path)
    {
        if(!await ConsoleAudioService.ValidateAmbientFileAsync(path)){Notification="El archivo de audio no es compatible o está dañado";feedback.PlaySystem(ConsoleFeedbackCue.WarningError);return false;}
        Preferences.CustomAmbientAudioPath=Path.GetFullPath(path);await shell.SavePreferencesAsync();audio.Apply(Preferences);await audio.RefreshAmbientAsync();OnChanged(nameof(AmbientSoundName));OnChanged(nameof(AudioStatus));Notification="Sonido ambiente actualizado";BuildSettings();return true;
    }
    private async Task RestoreDefaultAmbientAsync(){Preferences.CustomAmbientAudioPath=null;await shell.SavePreferencesAsync();audio.Apply(Preferences);await audio.RefreshAmbientAsync();OnChanged(nameof(AmbientSoundName));OnChanged(nameof(AudioStatus));Notification="Sonido ambiente predeterminado restaurado";BuildSettings();}
    public async Task<bool> SetCustomBackgroundImageAsync(string path)
    {
        if(!await ConsoleBackgroundImageService.ValidateAsync(path)){Notification="La imagen no es compatible o está dañada";feedback.PlaySystem(ConsoleFeedbackCue.WarningError);return false;}
        Preferences.CustomBackgroundImagePath=Path.GetFullPath(path);await shell.SavePreferencesAsync();RefreshSelectedBackground();OnChanged(nameof(BackgroundImageName));Notification="Imagen de fondo actualizada";return true;
    }
    private async Task RestoreDefaultBackgroundAsync(){ConsoleBackgroundImageService.Invalidate(Preferences.CustomBackgroundImagePath);Preferences.CustomBackgroundImagePath=null;await shell.SavePreferencesAsync();RefreshSelectedBackground();OnChanged(nameof(BackgroundImageName));Notification="Imagen predeterminada restaurada";}
    public Task ExitAudioAsync()=>audio.ExitAsync();
    private void TestUiSound(ConsoleUiSound sound){audio.PlayUi(sound);OnChanged(nameof(AudioStatus));}

    private void ShowInputNotice(string message)
    {
        if(InputDeviceNotice==message&&inputNoticeDelay is not null)return;
        var owner=ReplaceDelay(ref inputNoticeDelay);var token=owner.Token;InputDeviceNotice=message;
        var delay=message.EndsWith("conectado",StringComparison.OrdinalIgnoreCase)&&!message.Contains("desconectado",StringComparison.OrdinalIgnoreCase)?5800:3800;
        _=Task.Run(async()=>{try{await Task.Delay(delay,token);Application.Current.Dispatcher.Invoke(()=>{if(!token.IsCancellationRequested)InputDeviceNotice="";});}catch(OperationCanceledException){}finally{CompleteDelay(ref inputNoticeDelay,owner);}});
    }
    private CancellationTokenSource? syncToastDelay,orderNoticeDelay;
    private bool isSyncToastVisible;
    private string orderNotice="";
    public bool IsSyncToastVisible{get=>isSyncToastVisible;private set{isSyncToastVisible=value;OnChanged();}}
    public string OrderNotice{get=>orderNotice;private set{orderNotice=value;OnChanged();OnChanged(nameof(HasOrderNotice));}}
    public bool HasOrderNotice=>Preferences.ShowNotifications&&OrderNotice.Length>0;
    internal void ShowSyncToast()
    {
        CancelDelay(ref syncToastDelay);IsSyncToastVisible=true;
        if(SyncStatus.Tone==ConsoleSyncStatusTone.Error)return;
        var owner=ReplaceDelay(ref syncToastDelay);var token=owner.Token;
        _=ExpireAsync(owner,token,true);
    }
    private void ShowOrderNotice(string order)
    {
        CancelDelay(ref orderNoticeDelay);OrderNotice=order;
        var owner=ReplaceDelay(ref orderNoticeDelay);_=ExpireAsync(owner,owner.Token,false);
    }
    private async Task ExpireAsync(CancellationTokenSource owner,CancellationToken token,bool sync)
    {
        try{await Task.Delay(sync?(SyncStatus.Tone==ConsoleSyncStatusTone.Success?7000:4000):2000,token);await Application.Current.Dispatcher.InvokeAsync(()=>{if(token.IsCancellationRequested)return;if(sync)IsSyncToastVisible=false;else OrderNotice="";});}
        catch(OperationCanceledException){}
        finally{if(sync)CompleteDelay(ref syncToastDelay,owner);else CompleteDelay(ref orderNoticeDelay,owner);}
    }
    private void SetNotification(string message,TimeSpan? duration=null)
    {
        CancelDelay(ref notificationDelay);Notification=message;
        if(duration is null||string.IsNullOrWhiteSpace(message))return;
        var owner=ReplaceDelay(ref notificationDelay);var token=owner.Token;
        _=Task.Run(async()=>{try{await Task.Delay(duration.Value,token);Application.Current.Dispatcher.Invoke(()=>{if(!token.IsCancellationRequested&&Notification==message)Notification="";});}catch(OperationCanceledException){}finally{CompleteDelay(ref notificationDelay,owner);}});
    }

    public async Task ResetPreferencesConfirmedAsync()
    {
        await shell.ResetPreferencesAsync();audio.Apply(Preferences);SelectedSettingsCategory=SettingsCategories[0];NotifyPreferencesChanged();Notification="Preferencias restauradas";
    }

    private void SavePreferences()
    {
        audio.Apply(Preferences);gamepad.Configure(Preferences.DeadZone,Preferences.StickRepeat);_ = shell.SavePreferencesAsync();NotifyPreferencesChanged();_ = audio.RefreshAmbientAsync();
    }

    private void NotifyPreferencesChanged()
    {
        foreach(var name in new[]{nameof(Preferences),nameof(ShowClock),nameof(ShowCommandBar),nameof(BackgroundOpacity),nameof(InterfaceScale),nameof(ReducedTransparency),nameof(ReducedAnimations),nameof(EffectiveBackgroundMotion),nameof(BackgroundMotionSpeed),nameof(BackgroundPath),nameof(BackgroundPresentationMode),nameof(IsAmbientFit),nameof(BackgroundImageName),nameof(DisplayedLogo),nameof(HasDisplayedLogo),nameof(ShowIdentityFallbackTitle),nameof(ShowSecondaryGameTitle),nameof(CarouselVerticalAlignment),nameof(IsSideCarousel),nameof(CarouselHorizontalAlignment),nameof(CarouselHeight),nameof(CarouselWidth),nameof(GameDetailsWidth),nameof(GameInformationWidth),nameof(IsCenteredCarousel),nameof(GameDetailsHeight),nameof(GameDetailsMargin),nameof(CarouselVerticalOffset),nameof(InterfaceHorizontalOffset),nameof(CarouselScale),nameof(FocusedCoverScale),nameof(EffectiveFocusedCoverScale),nameof(CarouselItemMargin),nameof(QuickInterfaceVolume),nameof(QuickMusicVolume),nameof(QuickMusicEnabled),nameof(QuickNotificationsEnabled),nameof(QuickReducedAnimations),nameof(QuickOffline),nameof(AmbientSoundName)})OnChanged(name);
        if(lastDynamicBackground!=Preferences.DynamicGameBackground||!string.Equals(lastCustomBackground,Preferences.CustomBackgroundImagePath,StringComparison.OrdinalIgnoreCase))RefreshSelectedBackground();
    }
    private void RefreshSelectedBackground(){lastDynamicBackground=Preferences.DynamicGameBackground;lastCustomBackground=Preferences.CustomBackgroundImagePath;if(SelectedItem is not null)ScheduleDisplayed(SelectedItem);}

    private void NotifyThemeChanged(){foreach(var name in new[]{nameof(DisplayedSyncStatusBrush),nameof(BatteryBrush),nameof(PlayActionBackground)})OnChanged(name);}

    private void NotifyFocusChanged()
    {
        UpdateCarouselFocus();
        foreach(var name in new[]{nameof(FocusedConsoleElement),nameof(IsGameCardExpanded),nameof(EffectiveFocusedCoverScale),nameof(IsGameDetailsVisible),nameof(IsTopCloudFocused),nameof(IsTopControllersFocused),nameof(IsTopSettingsFocused),nameof(IsActionPlayFocused),nameof(IsActionMoreFocused),nameof(PlayActionBackground)})OnChanged(name);
    }

    private void UpdateCarouselFocus(){foreach(var item in CarouselItems)item.IsFocusedSelection=IsGameCardExpanded&&ReferenceEquals(item,SelectedItem);}

    private void NotifyInputDeviceChanged(){foreach(var name in new[]{nameof(QuickDeviceText),nameof(QuickController),nameof(IsControllerInput),nameof(IsKeyboardInput),nameof(InputStatus),nameof(ControllerStatus),nameof(ControllerAcceptGlyph),nameof(ControllerBackGlyph),nameof(ControllerCopiesGlyph),nameof(ControllerSearchGlyph),nameof(ControllerMenuGlyph),nameof(ControllerDetailsGlyph)})OnChanged(name);}

    private void OnChangedSettingsCategory(){foreach(var name in new[]{nameof(IsDisplaySettings),nameof(IsSoundSettings),nameof(IsControllerSettings),nameof(IsCloudSettings),nameof(IsScraperSettings),nameof(IsSystemSettings),nameof(IsAboutSettings),nameof(IsGenericSettings)})OnChanged(name);}
    private void ScheduleDisplayed(ConsoleCarouselItem value)
    {
        var owner=ReplaceDelay(ref selectionDelay);
        var index=CarouselItems.IndexOf(value);
        var neighbors=new[]{index-2,index-1,index+1,index+2}.Where(i=>i>=0&&i<CarouselItems.Count).Select(i=>CarouselItems[i].Game?.Game.BackgroundPath).ToArray();
        _=LoadSelectedBackgroundAsync(value,neighbors,owner);
    }
    private async Task LoadSelectedBackgroundAsync(ConsoleCarouselItem value,string?[] neighbors,CancellationTokenSource owner)
    {
        var token=owner.Token;
        try
        {
            var image=await ConsoleBackgroundImageService.LoadAsync(Preferences.DynamicGameBackground?value.Game?.Game.BackgroundPath:null,Preferences.CustomBackgroundImagePath,token);
            await Application.Current.Dispatcher.InvokeAsync(()=>{if(token.IsCancellationRequested||!ReferenceEquals(SelectedItem,value))return;backgroundImage=image;NotifyBackground();});
            if(Preferences.DynamicGameBackground)foreach(var path in neighbors)await ConsoleBackgroundImageService.PreloadAsync(path,token);
        }
        catch(OperationCanceledException){}
        finally{CompleteDelay(ref selectionDelay,owner);}
    }
    private void NotifyBackground(){foreach(var name in new[]{nameof(BackgroundPath),nameof(BackgroundPresentationMode),nameof(IsAmbientFit)})OnChanged(name);}
    private void NotifyDetails()
    {
        CancelDelay(ref logoLoad);displayedLogo=null;
        foreach(var name in new[]{nameof(DisplayedGame),nameof(IsDisplayedAdd),nameof(IsDisplayedGameCard),nameof(PlayActionText),nameof(CanPlayDisplayed),nameof(DisplayedTitle),nameof(FavoriteActionText),nameof(IsDisplayedFavorite),nameof(DisplayedSubtitle),nameof(DisplayedDescription),nameof(DisplayedPlayTime),nameof(DisplayedLastPlayed),nameof(DisplayedInstallation),nameof(DisplayedSyncStatus),nameof(DisplayedSyncStatusBrush),nameof(DisplayedBriefStatus),nameof(CanPlayDisplayed),nameof(IsDisplayedGameHidden),nameof(HideRestoreGameText),nameof(DisplayedLogo),nameof(HasDisplayedLogo),nameof(ShowIdentityFallbackTitle),nameof(ShowSecondaryGameTitle)})OnChanged(name);
        if(DisplayedGame is not { } game)return;
        var selected=DisplayedItem;var owner=ReplaceDelay(ref logoLoad);var token=owner.Token;
        _=Task.Run(async()=>{try{token.ThrowIfCancellationRequested();var logo=LoadSelectedLogo(game.Game,paths);token.ThrowIfCancellationRequested();await Application.Current.Dispatcher.InvokeAsync(()=>{if(token.IsCancellationRequested||!ReferenceEquals(DisplayedItem,selected))return;displayedLogo=logo;foreach(var name in new[]{nameof(DisplayedLogo),nameof(HasDisplayedLogo),nameof(ShowIdentityFallbackTitle),nameof(ShowSecondaryGameTitle)})OnChanged(name);if(Environment.GetEnvironmentVariable("GSH_VISUAL_DIAGNOSTICS")=="1")LogLogoDiagnostics(game.Game,paths,logo);});}catch(OperationCanceledException){}finally{CompleteDelay(ref logoLoad,owner);}});
    }
    private void OnViewsChanged(){NotifyFocusChanged();foreach(var name in new[]{nameof(IsLibrary),nameof(IsDetails),nameof(IsCopies),nameof(IsSearch),nameof(IsSettings),nameof(IsActivity),nameof(IsQuickMenu),nameof(IsIdle),nameof(IsGameDetailsVisible),nameof(SearchLegendText)})OnChanged(name);ViewChanged?.Invoke(shell.View);}
    private string AggregateCloudStatus(){var values=source.CloudGames.Select(value=>value.Overall).ToArray();if(values.Any(value=>value.Contains("conflict",StringComparison.OrdinalIgnoreCase)||value.Contains("revisi",StringComparison.OrdinalIgnoreCase)||value.Contains("error",StringComparison.OrdinalIgnoreCase)))return "Necesita revisión";if(values.Length>0&&values.All(value=>value.Contains("sincronizado",StringComparison.OrdinalIgnoreCase)))return "Todo sincronizado";return source.IsGoogleDriveConnected?"Guardada en este equipo":"Guardada en este equipo";}
    private static string HumanStatus(string? value){if(string.IsNullOrWhiteSpace(value))return "Guardada en este equipo";if(value.Contains("conflict",StringComparison.OrdinalIgnoreCase)||value.Contains("revisi",StringComparison.OrdinalIgnoreCase)||value.Contains("error",StringComparison.OrdinalIgnoreCase))return "Necesita revisión";if(value.Contains("sincronizado",StringComparison.OrdinalIgnoreCase))return "Todo sincronizado";if(value.Contains("sub",StringComparison.OrdinalIgnoreCase)||value.Contains("guard",StringComparison.OrdinalIgnoreCase))return "Guardando";return "Guardada en este equipo";}
    private string FormatClock()=>DateTime.Now.ToString(Preferences.Use24HourClock?"HH:mm":"h:mm tt");
    private static string? Existing(string? path)=>!string.IsNullOrWhiteSpace(path)&&File.Exists(path)?path:null;
    internal static string? ResolveAvailableLogo(Game? game,AppPaths paths)
    {
        _=paths;return Existing(game?.LogoPath);
    }
    internal static ConsoleLogoPresentation? LoadSelectedLogo(Game? game,AppPaths paths)
    {
        var path=ResolveAvailableLogo(game,paths);if(path is null||game is null)return null;
        try
        {
            var bytes=File.ReadAllBytes(path);SteamArtworkQuality.TryInspect(bytes,out var info);using var stream=new MemoryStream(bytes,false);var image=new System.Windows.Media.Imaging.BitmapImage();image.BeginInit();image.CacheOption=System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;image.CreateOptions=System.Windows.Media.Imaging.BitmapCreateOptions.PreservePixelFormat;if(info?.Width>1600)image.DecodePixelWidth=1600;image.StreamSource=stream;image.EndInit();image.Freeze();
            var catalog=ReadAutomaticLogo(game.Id,paths);var matches=catalog is not null&&PathEquals(catalog.AssetPath,path);var provider=matches?catalog!.Provider:game.UserEditedMetadataFields.Contains(nameof(Game.LogoPath))?"manual":"persisted";return new(path,image,provider,matches?catalog!.ProviderAssetId:null,info?.Format??Path.GetExtension(path).TrimStart('.').ToLowerInvariant(),info?.Width??image.PixelWidth,info?.Height??image.PixelHeight,info?.HasAlpha??HasAlpha(image));
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or NotSupportedException or UriFormatException or FileFormatException){return null;}
    }
    private static void LogLogoDiagnostics(Game game,AppPaths paths,ConsoleLogoPresentation? final)
    {
        var catalog=ReadAutomaticLogo(game.Id,paths);ControllerRuntimeDiagnostics.Write("Logo",$"gameId={game.Id:N}; LogoPath={game.LogoPath??"<null>"}; catalogProvider={catalog?.Provider??"<none>"}; catalogAssetId={catalog?.ProviderAssetId??"<none>"}; catalogPath={catalog?.AssetPath??"<none>"}; finalPath={final?.Path??"<none>"}; exists={(final is not null&&File.Exists(final.Path))}; format={final?.Format??"<none>"}; dimensions={(final is null?"0x0":$"{final.Width}x{final.Height}")}; alpha={final?.HasAlpha.ToString()??"unknown"}; Image.Source={(final?.Source.GetType().Name??"<null>")}");
    }
    private static AutomaticVisualAssetSelection? ReadAutomaticLogo(Guid gameId,AppPaths paths)
    {
        var selectionPath=Path.Combine(paths.MetadataCacheDirectory,"VisualSelections",$"{gameId:N}-logo.json");if(!File.Exists(selectionPath))return null;try{return JsonSerializer.Deserialize<AutomaticVisualAssetSelection>(File.ReadAllBytes(selectionPath));}catch(JsonException){return null;}catch(IOException){return null;}catch(UnauthorizedAccessException){return null;}
    }
    private static bool PathEquals(string left,string right){try{return Path.GetFullPath(left).Equals(Path.GetFullPath(right),StringComparison.OrdinalIgnoreCase);}catch(Exception ex) when(ex is ArgumentException or NotSupportedException or PathTooLongException){return false;}}
    private static bool HasAlpha(System.Windows.Media.Imaging.BitmapSource image)=>image.Format==System.Windows.Media.PixelFormats.Bgra32||image.Format==System.Windows.Media.PixelFormats.Pbgra32||image.Format==System.Windows.Media.PixelFormats.Prgba64||image.Format==System.Windows.Media.PixelFormats.Rgba128Float;
    private void TransfersChanged(object? sender,TransferCenterSnapshot value)=>Application.Current?.Dispatcher.BeginInvoke(()=>{OnChanged(nameof(IsCloudInteractive));if(!IsCloudInteractive&&focus.FocusedElement==FocusedConsoleElement.TopCloud)focus.Set(FocusedConsoleElement.TopControllers);ShowSyncToast();foreach(var name in new[]{nameof(IsTransferCenterVisible),nameof(TransferCenterGame),nameof(TransferCenterStatus),nameof(TransferCenterPending),nameof(IsTransferProgressVisible),nameof(IsTransferProgressIndeterminate),nameof(TransferProgress),nameof(SyncStatus),nameof(CloudStatus),nameof(CloudStatusBrush),nameof(PendingOperationsText)})OnChanged(name);});
    private void CloudGamesChanged(object? sender,NotifyCollectionChangedEventArgs e)=>NotifyCloudStateChanged();
    private void LibraryGamesChanged(object? sender,NotifyCollectionChangedEventArgs e)
    {
        if(e.Action!=NotifyCollectionChangedAction.Replace)return;
        var selectedId=SelectedItem?.Game?.Game.Id;var previousIndex=Math.Max(0,CarouselItems.IndexOf(SelectedItem!));BuildCarousel();
        selectedItem=selectedId.HasValue?CarouselItems.FirstOrDefault(value=>value.Game?.Game.Id==selectedId):null;selectedItem??=CarouselItems.Count==0?null:CarouselItems[Math.Clamp(previousIndex,0,CarouselItems.Count-1)];displayedItem=selectedItem;OnChanged(nameof(SelectedItem));OnChanged(nameof(DisplayedItem));UpdateCarouselFocus();NotifyDetails();if(selectedItem is not null)ScheduleDisplayed(selectedItem);
    }
    private void SourcePropertyChanged(object? sender,PropertyChangedEventArgs e)
    {
        if(e.PropertyName==nameof(MainViewModel.IsLibraryLoading)&&!source.IsLibraryLoading)
        {
            var selectedId=SelectedItem?.Game?.Game.Id;var onAddCard=SelectedItem?.IsAdd==true;BuildCarousel();SelectedItem=CarouselItems.FirstOrDefault(value=>onAddCard?value.IsAdd:value.Game is not null&&value.Game.Game.Id==selectedId)??CarouselItems.FirstOrDefault(value=>value.Game is not null)??CarouselItems.FirstOrDefault();
            if(IsCopies)_=LoadSaveCloudItemsAsync();
        }
        if(e.PropertyName is nameof(MainViewModel.IsLibraryLoadingEmpty) or nameof(MainViewModel.IsLibraryEmpty) or nameof(MainViewModel.IsLibraryErrorEmpty) or nameof(MainViewModel.IsLibraryLoadFailed) or nameof(MainViewModel.LibraryLoadError))
            foreach(var name in new[]{nameof(IsLibraryLoadingEmpty),nameof(IsFavoritesEmpty),nameof(IsLibraryEmpty),nameof(IsLibraryErrorEmpty),nameof(IsLibraryLoadFailed),nameof(LibraryLoadError)})OnChanged(name);
        if(e.PropertyName is nameof(MainViewModel.IsGoogleDriveConnected) or nameof(MainViewModel.IsSyncBusy) or nameof(MainViewModel.GoogleDriveStatus) or nameof(MainViewModel.IsUpdateBusy) or nameof(MainViewModel.UpdateStatus) or nameof(MainViewModel.UpdateProgress) or nameof(MainViewModel.IsUpdateProgressIndeterminate))NotifyCloudStateChanged();
        if(e.PropertyName is nameof(MainViewModel.UpdateAvailable) or nameof(MainViewModel.AvailableUpdateVersion)){NotifyCloudStateChanged();if(SelectedSettingsCategory?.Key=="SystemAbout")BuildSettings();}
    }
    private void NotifyCloudStateChanged(){if(!IsCloudInteractive&&focus.FocusedElement==FocusedConsoleElement.TopCloud)focus.Set(FocusedConsoleElement.TopControllers);OnChanged(nameof(IsCloudInteractive));ShowSyncToast();foreach(var name in new[]{nameof(SyncStatus),nameof(CloudStatus),nameof(CloudStatusBrush),nameof(CloudDetail),nameof(PendingOperationsText),nameof(DisplayedSyncStatus),nameof(FilteredCloudGames),nameof(HasFilteredCloudGames),nameof(EmptyCopiesMessage),nameof(SaveCloudHeaderStatus)})OnChanged(name);}
    private void NotifyCopiesFilterChanged(){foreach(var name in new[]{nameof(FilteredCloudGames),nameof(ShowingCopyEntries),nameof(ShowingErrorEntries),nameof(HasFilteredCloudGames),nameof(EmptyCopiesMessage)})OnChanged(name);}
    internal static bool IsCloudProblem(GameCloudStatus value)
    {
        var status=string.Join(' ',value.Overall,value.Cloud,value.LocalProtection,value.AutomaticEngine);
        return ConsoleSyncStatusPresentation.IsConflict(status)||ConsoleSyncStatusPresentation.IsError(status);
    }
    internal static bool IsCloudCopyAvailable(GameCloudStatus value)=>!IsCloudProblem(value)&&(value.Overall.Contains("sincronizado",StringComparison.OrdinalIgnoreCase)||value.Cloud.Contains("resiliente activa",StringComparison.OrdinalIgnoreCase));
    private void OnChanged([CallerMemberName]string? name=null)=>PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(name));
    private static CancellationTokenSource ReplaceDelay(ref CancellationTokenSource? field){var next=new CancellationTokenSource();var previous=Interlocked.Exchange(ref field,next);if(previous is not null){previous.Cancel();previous.Dispose();}return next;}
    private static void CompleteDelay(ref CancellationTokenSource? field,CancellationTokenSource owner){if(ReferenceEquals(Interlocked.CompareExchange(ref field,null,owner),owner))owner.Dispose();}
    private static void CancelDelay(ref CancellationTokenSource? field){var current=Interlocked.Exchange(ref field,null);if(current is null)return;current.Cancel();current.Dispose();}
    public void Dispose(){shell.PreferencesChanged-=SharedOsdPreferencesChanged;NetworkChange.NetworkAddressChanged-=NetworkAddressChanged;NetworkChange.NetworkAvailabilityChanged-=NetworkAvailabilityChanged;Interlocked.Increment(ref networkRevision);source.Transfers.Changed-=TransfersChanged;source.CloudGames.CollectionChanged-=CloudGamesChanged;source.LibraryGames.CollectionChanged-=LibraryGamesChanged;source.PropertyChanged-=SourcePropertyChanged;CancelDelay(ref selectionDelay);CancelDelay(ref logoLoad);CancelDelay(ref inputNoticeDelay);CancelDelay(ref notificationDelay);CancelDelay(ref syncToastDelay);CancelDelay(ref orderNoticeDelay);feedback.Dispose();audio.Dispose();}
}

internal enum ConsoleCopiesFilter { Copies,Errors }

public sealed record ConsoleSaveCloudItem(LibraryGameItem Game,GameCloudStatus? Status,GameSaveSet? SaveSet,SavePackageRecord? Package,bool Online)
{
    public bool HasLocalCopy=>Package is {Verified:true}&&SaveSet?.CurrentPackageId==Package.PackageId&&File.Exists(Package.LocalPath);
    /// <summary>Whether the game is installed on this PC.</summary>
    public bool InstalledHere{get;init;}=Game.IsInstalled;
    private bool HasConflict=>SaveSet?.State==CloudEngineState.Conflict||Status?.Overall.Contains("Conflicto",StringComparison.OrdinalIgnoreCase)==true;
    // Progress that only exists on this PC and has not reached the cloud yet.
    private bool HasUnsentProgress=>HasLocalCopy&&Status?.Overall!="Todo sincronizado"&&SaveSet?.State is CloudEngineState.ProtectedLocally or CloudEngineState.PackagePending
        or CloudEngineState.Uploading or CloudEngineState.VerifyingRemote or CloudEngineState.Publishing or CloudEngineState.OfflinePending or CloudEngineState.InterruptedSession;
    // A game that is not installed here needs nothing, unless something could be lost or needs a decision.
    public bool IsDormant=>!InstalledHere&&!HasConflict&&!HasUnsentProgress;
    public bool IsProblem=>!IsDormant&&(Status?.Overall!="Todo sincronizado"||SaveSet?.CurrentPackageId is not null&&!HasLocalCopy);
    public string StateText=>IsDormant?"No instalado en este equipo":SaveSet?.CurrentPackageId is not null&&!HasLocalCopy?"Copia local no disponible":!Online&&Status?.Overall=="Todo sincronizado"?"Sin conexión · estado remoto sin comprobar":Status?.Overall??"Partida sin configurar";
    public string LocalText=>Status?.LocalProtection??"Sin protección local configurada";
    public string CloudText=>!Online?"Sin conexión · la nube no se ha comprobado ahora":Status is null?"Sin sincronización configurada":"Estado registrado: "+Status.Cloud;
    public string CopiesText=>HasLocalCopy?"1 copia local registrada":"Sin copia local disponible";
    public string CopyDateText=>HasLocalCopy?$"Copia creada: {Package!.CreatedUtc.ToLocalTime():g}":"Fecha de copia no disponible";
    public string ProblemText=>IsDormant?"Este juego no está instalado en este equipo.":SaveSet?.CurrentPackageId is not null&&!HasLocalCopy?"La copia local registrada no está disponible.":Status?.Overall??"Este juego todavía no tiene una partida configurada en SYNCORE.";
    public string ImpactText=>IsDormant?"No hay nada que corregir. Las copias guardadas no se modifican.":Status?.CanLinkInstallation==true?"No se puede iniciar desde este equipo hasta localizar el juego.":Status?.Overall.Contains("Conflicto",StringComparison.OrdinalIgnoreCase)==true?"Hay versiones distintas; ninguna se sustituirá automáticamente.":SaveSet?.CurrentPackageId is not null&&!HasLocalCopy?"No hay una copia local verificada para recuperar sin conexión. La partida activa no se modifica.":Status?.LocalProtection.Contains("revisión",StringComparison.OrdinalIgnoreCase)==true?"La protección local requiere revisión antes de confiar en esta partida.":"La copia en la nube no está confirmada para este juego.";
    public string HelpText=>IsDormant?"Cuando quieras jugar aquí, instálalo y configúralo en este equipo.":Status?.CanLinkInstallation==true?"Abre el juego para localizar su instalación.":Status?.CanReviewMigration==true?"Revisa la migración desde Partidas en el modo escritorio.":"Usa Reparar partidas para revisar y recuperar lo que sea seguro; si hay versiones diferentes, podrás elegir sin perder las alternativas.";
    public string TechnicalDetails=>$"Juego: {Game.Game.Id:D}\nEstado local: {SaveSet?.State.ToString()??"Sin SaveSet"}\nPaquete: {SaveSet?.CurrentPackageId??"Ninguno"}\nProtocolo: {Status?.RemoteProtocol.ToString()??"Desconocido"}";
}
internal enum ConsoleSyncStatusTone { Success,Active,Warning,Error }
internal sealed record ConsoleSyncStatusPresentation(string Text,ConsoleSyncStatusTone Tone)
{
    internal static ConsoleSyncStatusPresentation Create(TransferCenterSnapshot transfer,IEnumerable<GameCloudStatus> games,bool driveConnected,bool checking,bool updateBusy=false,string? updateStatus=null)
    {
        var gameStatuses=games.Select(value=>string.Join(' ',value.Overall,value.Cloud,value.LocalProtection,value.AutomaticEngine)).ToArray();
        if(gameStatuses.Any(IsConflict))return new("Conflicto de partidas",ConsoleSyncStatusTone.Error);
        var blocking=transfer.Operations.Where(value=>value.IsBlocking).ToArray();
        var errors=blocking.Count(value=>value.IsError)+gameStatuses.Count(IsError);
        if(errors>0)return new(errors==1?"1 error de sincronización":$"{errors} errores de sincronización",ConsoleSyncStatusTone.Error);
        if(updateBusy)return new(UpdateText(updateStatus),ConsoleSyncStatusTone.Active);
        if(blocking.Any(value=>value.Stage==TransferStage.Uploading))return new(TransferText("Subiendo",blocking),ConsoleSyncStatusTone.Active);
        if(blocking.Any(value=>value.Stage==TransferStage.Downloading))return new(TransferText("Descargando",blocking),ConsoleSyncStatusTone.Active);
        if(blocking.Any(value=>value.Stage==TransferStage.Verifying))return new("Verificando partidas…",ConsoleSyncStatusTone.Active);
        if(checking||blocking.Any(value=>value.Stage==TransferStage.Preparing))return new("Comprobando partidas…",ConsoleSyncStatusTone.Active);
        if(blocking.Length>0)return new(blocking.Length==1?"1 operación pendiente":$"{blocking.Length} operaciones pendientes",ConsoleSyncStatusTone.Warning);
        var pendingGames=gameStatuses.Count(value=>!value.Contains("Todo sincronizado",StringComparison.OrdinalIgnoreCase));
        if(pendingGames>0)return new(pendingGames==1?"1 juego sin sincronización verificada":$"{pendingGames} juegos sin sincronización verificada",ConsoleSyncStatusTone.Warning);
        if(!driveConnected)return new("Sin conexión",ConsoleSyncStatusTone.Warning);
        return new("Todo sincronizado",ConsoleSyncStatusTone.Success);
    }
    private static string UpdateText(string? status)=>status?.Contains("Descargando",StringComparison.OrdinalIgnoreCase)==true?"Descargando actualización…":status?.Contains("Buscando",StringComparison.OrdinalIgnoreCase)==true?"Buscando actualización…":"Actualizando GSH…";
    private static string TransferText(string verb,IReadOnlyCollection<TransferOperationSnapshot> operations)
    {
        var games=operations.Where(value=>value.GameId.HasValue).Select(value=>value.GameId).Distinct().Count();
        return games>1?$"{verb} {games} partidas…":$"{verb} partidas…";
    }
    internal static bool IsConflict(string value)=>value.Contains("conflict",StringComparison.OrdinalIgnoreCase);
    internal static bool IsError(string value)=>value.Contains("error",StringComparison.OrdinalIgnoreCase)||value.Contains("fall",StringComparison.OrdinalIgnoreCase)||value.Contains("incomplet",StringComparison.OrdinalIgnoreCase)||value.Contains("corrupt",StringComparison.OrdinalIgnoreCase)||value.Contains("revisi",StringComparison.OrdinalIgnoreCase);
}

internal sealed record ConsoleLogoPresentation(string Path,ImageSource Source,string Provider,string? ProviderAssetId,string Format,int Width,int Height,bool HasAlpha);

public sealed class ConsoleCarouselItem(LibraryGameItem? game,bool isAdd,bool isSpacer,bool isHidden=false) : INotifyPropertyChanged
{
    private bool isFocusedSelection;
    public LibraryGameItem? Game { get; }=game;
    public bool IsAdd { get; }=isAdd;
    public bool IsSpacer { get; }=isSpacer;
    public bool IsHidden { get; }=isHidden;
    public bool IsFocusedSelection{get=>isFocusedSelection;set{if(isFocusedSelection==value)return;isFocusedSelection=value;PropertyChanged?.Invoke(this,new(nameof(IsFocusedSelection)));}}
    public string Name=>Game?.Game.Name??(IsAdd?"Añadir juego":"Espacio disponible");
    public ImageSource? ImagePath=>Game?.ImagePath;
    public bool HasImage=>Game is not null;
    public bool IsFavorite=>Game?.Game.IsFavorite==true;
    public bool IsPlaceholder=>Game is null;
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed record ConsoleActivityItem(string Message,string Time,string Kind);
public enum ConsoleGameContextAction { Edit,ToggleHidden,RemoveFromLibrary,ToggleFavorite,SaveHistory,RepairSaves }
public sealed record ConsoleSettingsCategory(string Key,string Title,Geometry? Icon);

public enum ConsoleSettingKind { Toggle,Choice,Range,Action }
public sealed class ConsoleSettingItem : INotifyPropertyChanged
{
    private Action<bool>? boolChanged;private Action<string>? choiceChanged;private Action<int>? numberChanged;private Action? action;
    private bool boolValue;private string choiceValue="";private int numberValue;
    private ConsoleSettingItem(string label,string help,ConsoleSettingKind kind){Label=label;Help=help;Kind=kind;}
    public string SectionHeading { get; set; }=""; public bool HasSectionHeading=>SectionHeading.Length>0; public string Label { get; } public string Help { get; } public ConsoleSettingKind Kind { get; } public IReadOnlyList<string> Choices { get; private init; }=[];public string ActionText { get; private init; }="ABRIR";public ICommand? ActionCommand { get; private init; }
    public int Minimum { get; private init; } public int Maximum { get; private init; }=100;public int Step { get; private init; }=1;
    public bool IsToggle=>Kind==ConsoleSettingKind.Toggle;public bool IsChoice=>Kind==ConsoleSettingKind.Choice;public bool IsRange=>Kind==ConsoleSettingKind.Range;public bool IsAction=>Kind==ConsoleSettingKind.Action;
    public bool BoolValue{get=>boolValue;set{if(boolValue==value)return;boolValue=value;OnChanged();boolChanged?.Invoke(value);}}
    public string ChoiceValue{get=>choiceValue;set{if(choiceValue==value)return;choiceValue=value;OnChanged();choiceChanged?.Invoke(value);}}
    public int NumberValue{get=>numberValue;set{var adjusted=Minimum+(int)Math.Round((Math.Clamp(value,Minimum,Maximum)-Minimum)/(double)Step,MidpointRounding.AwayFromZero)*Step;adjusted=Math.Clamp(adjusted,Minimum,Maximum);if(numberValue==adjusted)return;numberValue=adjusted;OnChanged();numberChanged?.Invoke(adjusted);}}
    public static ConsoleSettingItem Toggle(string label,string help,bool value,Action<bool> changed)=>new(label,help,ConsoleSettingKind.Toggle){boolValue=value,boolChanged=changed};
    public static ConsoleSettingItem Choice(string label,string help,string value,IReadOnlyList<string> choices,Action<string> changed)=>new(label,help,ConsoleSettingKind.Choice){choiceValue=value,Choices=choices,choiceChanged=changed};
    public static ConsoleSettingItem Range(string label,string help,int value,int min,int max,Action<int> changed,int step=1)=>new(label,help,ConsoleSettingKind.Range){numberValue=value,Minimum=min,Maximum=max,Step=Math.Max(1,step),numberChanged=changed};
    public static ConsoleSettingItem Action(string label,string help,string actionText,Action action)=>new(label,help,ConsoleSettingKind.Action){ActionText=actionText,action=action,ActionCommand=new RelayCommand(_=>action())};
    internal void RefreshToggle(bool value){if(boolValue==value)return;boolValue=value;OnChanged(nameof(BoolValue));}
    internal void RefreshNumber(int value){if(numberValue==value)return;numberValue=value;OnChanged(nameof(NumberValue));}
    internal void RefreshChoice(string value){if(choiceValue==value)return;choiceValue=value;OnChanged(nameof(ChoiceValue));}
    public void ExecuteAction(){if(IsAction)action?.Invoke();}
    public event PropertyChangedEventHandler? PropertyChanged;private void OnChanged([CallerMemberName]string? name=null)=>PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(name));
}
