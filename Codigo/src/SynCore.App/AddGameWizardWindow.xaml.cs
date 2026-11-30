using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Microsoft.Win32;
using System.IO;
using System.Net.Http;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SynCore.App;

internal sealed record ImportedSaveActivationContext(OldSaveActivationService Service,Guid GameId,Func<Game,GameInstallation,OldSaveActivationRequest,Task> BeginActivationAsync);

public partial class AddGameWizardWindow : Window
{
    internal event Action<bool>? IntegratedCompleted;
    internal FrameworkElement DetachForIntegratedHost(){var view=(FrameworkElement)Content;Content=null;return view;}
    private static readonly HttpClient WikidataHttp=new();
    private readonly GameMetadataAssistant assistant;
    private readonly GameCandidateComparisonService comparison;
    private readonly CandidateMetadataPreloader candidatePreloader;
    private readonly AutomaticGameIconService automaticIcons;private readonly IGameMultimediaRefreshService? multimediaRefresh;private readonly IUnifiedVisualAssetSelector? visualSelector;private readonly ILibraryAssetService? libraryAssets;private readonly IWindowThemeService theme;private readonly AppPaths? paths;private readonly AddGameDraftMultimediaSession? draftMultimedia;private readonly GameMetadataDiscoveryDiagnostics? diagnostics;
    private readonly GameCandidate analysis;
    private readonly ImportedSaveActivationContext? importedActivation;
    private OldSaveActivationPreview? importedPreview;
    private string? importedFolder;
    private IReadOnlyList<GameCandidate> localCandidates=[];
    private GameCandidatePreview? selectedPreview;
    private GameCandidate? confirmedCandidate;
    private CancellationTokenSource? searchCancellation;
    private CancellationTokenSource? artworkCancellation,candidatePreviewCancellation,importedPreviewCancellation,importedDescriptionCancellation;
    private IReadOnlyDictionary<string,Task<CandidatePreloadResult>> candidatePreloads=new Dictionary<string,Task<CandidatePreloadResult>>();
    private long preloadGeneration,artworkGeneration,candidatePreviewGeneration,importedPreviewGeneration,importedDescriptionGeneration;
    private string? iconPath;
    private string? coverPath;
    private string? backgroundPath;
    private string? viewerField;
    private string enrichmentStatus="";
    private bool lastSearchWasManual;
    private readonly TransientActivationGuard mediaActivationGuard=new();
    private int page,importedProtectedFileCount;private bool committed,importedActivationQueued;
    public Game Game { get; }
    public GameInstallation Installation { get; }
    public GameCandidate? ConfirmedCandidate=>confirmedCandidate;
    public string? SavePath=>string.IsNullOrWhiteSpace(SavePathBox.Text)?null:SavePathBox.Text.Trim();
    private Window DialogOwner=>IsVisible?this:Owner??this;

    public AddGameWizardWindow(Game game,GameInstallation installation,IWindowThemeService theme)
        :this(game,installation,new GameCandidate{SuggestedName=game.Name,SourcePath=installation.LaunchPath??installation.ShortcutPath??installation.ExecutablePath??"",ResolvedTarget=installation.ResolvedExecutablePath??installation.ExecutablePath,LaunchPath=installation.LaunchPath??installation.ShortcutPath??installation.ExecutablePath,ResolvedExecutablePath=installation.ResolvedExecutablePath??installation.ExecutablePath,Kind=installation.LaunchPath?.EndsWith(".bat",StringComparison.OrdinalIgnoreCase)==true||installation.LaunchPath?.EndsWith(".cmd",StringComparison.OrdinalIgnoreCase)==true?LaunchTargetKind.Script:installation.LaunchPath?.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)==true?LaunchTargetKind.Shortcut:LaunchTargetKind.Executable,WorkingDirectory=installation.WorkingDirectory,MainProcessName=installation.MainProcessName,IconPath=game.IconPath},[],theme,null){ }

    public AddGameWizardWindow(Game game,GameInstallation installation,GameCandidate analysis,IEnumerable<IGameMetadataProvider> providers,IWindowThemeService theme,AppPaths? paths=null,IGameMultimediaRefreshService? multimediaRefresh=null,IUnifiedVisualAssetSelector? visualSelector=null,ILibraryAssetService? libraryAssets=null)
        :this(game,installation,analysis,providers,theme,paths,multimediaRefresh,visualSelector,libraryAssets,null) { }
    internal AddGameWizardWindow(Game game,GameInstallation installation,GameCandidate analysis,IEnumerable<IGameMetadataProvider> providers,IWindowThemeService theme,AppPaths? paths,IGameMultimediaRefreshService? multimediaRefresh,IUnifiedVisualAssetSelector? visualSelector,ILibraryAssetService? libraryAssets,ImportedSaveActivationContext? importedActivation)
    {
        InitializeComponent();Game=game;Installation=installation;this.analysis=analysis;this.importedActivation=importedActivation;this.multimediaRefresh=multimediaRefresh;this.visualSelector=visualSelector;this.libraryAssets=libraryAssets;this.theme=theme;this.paths=paths;SavePathBox.TextChanged+=SavePathBox_TextChanged;if(multimediaRefresh is not null&&visualSelector is not null&&libraryAssets is not null&&paths is not null)draftMultimedia=new(game,multimediaRefresh,visualSelector,libraryAssets,paths);diagnostics=paths is null?null:new GameMetadataDiscoveryDiagnostics(paths);assistant=new(providers,paths is null?null:new SteamInstallationIdentityResolver(),paths is null?null:new SteamIdentityCorrectionStore(paths),wikidataResolver:paths is null?null:new WikidataGameIdentityResolver(WikidataHttp,paths),diagnosticLog:diagnostics is null?null:diagnostics.Write);comparison=new(assistant);candidatePreloader=new(assistant);automaticIcons=new(Path.Combine(paths?.LibraryAssetsDirectory??Path.Combine(Path.GetTempPath(),"SynCore"),"GeneratedIcons"));
        if(importedActivation is not null){Title="Configurar partidas importadas";ReviewNoticeText.Text="Se actualizará la ficha importada existente. Current, SaveSetId e historial protegido no se reemplazarán hasta completar las validaciones.";}
        localCandidates=assistant.BuildLocalCandidates(analysis);SearchBox.Text=localCandidates.First().SuggestedName;CandidateList.ItemsSource=localCandidates;CandidateList.SelectedIndex=-1;
        var launch=installation.LaunchPath??installation.ShortcutPath??analysis.LaunchPath??analysis.SourcePath;var proposed=installation.ResolvedExecutablePath??installation.ExecutablePath??analysis.ResolvedExecutablePath;var resolved=ValidResolvedExecutable(proposed);TargetText.Text=launch is null?installation.LaunchUri??"Se localizará después":$"Launcher: {Path.GetFileName(launch)}"+(resolved is null?"":$"\nEjecutable detectado: {Path.GetFileName(resolved)}");LocalExecutableName.Text=Path.GetFileName(launch??analysis.SourcePath);LocalExecutableIcon.Source=LoadLocalImage(analysis.IconPath);diagnostics?.Write($"SelectedLaunchPath={Path.GetFileName(launch)??""}");diagnostics?.Write($"ResolvedExecutable={Path.GetFileName(resolved)??"null"}");diagnostics?.Write($"ResolvedExists={resolved is not null}");
        mediaActivationGuard.Arm(TimeSpan.FromMilliseconds(450));PreviewMouseDown+=IgnoreResidualMouseInput;PreviewMouseUp+=IgnoreResidualMouseInput;if(importedActivation is not null)ProtectExistingMedia(game.Id);LoadPreview();theme.Attach(this);Closed+=(_,_)=>{CancelPending();FinishDraftMultimedia();};
    }

    private async void Window_Loaded(object sender,RoutedEventArgs e)
    {
        var handle=new System.Windows.Interop.WindowInteropHelper(this).Handle;
        var screen=System.Windows.Forms.Screen.FromHandle(handle);
        var transform=PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice??Matrix.Identity;
        var area=Rect.Transform(new Rect(screen.WorkingArea.Left,screen.WorkingArea.Top,screen.WorkingArea.Width,screen.WorkingArea.Height),transform);
        var margin=12d;MaxWidth=Math.Max(1,area.Width-2*margin);MaxHeight=Math.Max(1,area.Height-2*margin);
        MinWidth=Math.Min(MinWidth,MaxWidth);MinHeight=Math.Min(MinHeight,MaxHeight);
        Width=Math.Min(Width,MaxWidth);Height=Math.Min(Height,MaxHeight);
        var owner=Owner is {IsVisible:true}?Owner:null;
        var centerX=owner is null?area.Left+area.Width/2:owner.Left+owner.ActualWidth/2;
        var centerY=owner is null?area.Top+area.Height/2:owner.Top+owner.ActualHeight/2;
        Left=Math.Clamp(centerX-Width/2,area.Left+margin,area.Right-margin-Width);
        Top=Math.Clamp(centerY-Height/2,area.Top+margin,area.Bottom-margin-Height);
        ApplyResponsiveLayout();SearchBox.Focus();if(deviceViewModel is not null)await LoadConfirmedManualRecoverySuggestionAsync();
        RuntimeLifecycleDiagnostics.Candidate("WizardLoaded");
        // Opening an existing card never searches or changes anything on its own.
        if(editModel is null)await SearchCandidatesAsync(SearchBox.Text,true);
    }
    private void IgnoreResidualMouseInput(object sender,MouseButtonEventArgs e){if(mediaActivationGuard.IsBlocked)e.Handled=true;}
    private void Window_SizeChanged(object sender,SizeChangedEventArgs e)=>ApplyResponsiveLayout();
    private void ApplyResponsiveLayout()
    {
        if(!IsInitialized)return;var stacked=ActualWidth>0&&ActualWidth<900;
        if(stacked){CandidateListColumn.Width=new GridLength(1,GridUnitType.Star);ComparisonGapColumn.Width=new GridLength(0);ComparisonGrid.RowDefinitions[0].Height=new GridLength(210);StackedPreviewRow.Height=new GridLength(1,GridUnitType.Star);Grid.SetColumnSpan(CandidateListPanel,3);Grid.SetColumn(CandidatePreviewPanel,0);Grid.SetColumnSpan(CandidatePreviewPanel,3);Grid.SetRow(CandidatePreviewPanel,1);CandidatePreviewPanel.Margin=new Thickness(0,9,0,0);}
        else{CandidateListColumn.Width=new GridLength(420);ComparisonGapColumn.Width=new GridLength(12);ComparisonGrid.RowDefinitions[0].Height=new GridLength(1,GridUnitType.Star);StackedPreviewRow.Height=new GridLength(0);Grid.SetColumnSpan(CandidateListPanel,1);Grid.SetColumn(CandidatePreviewPanel,2);Grid.SetColumnSpan(CandidatePreviewPanel,1);Grid.SetRow(CandidatePreviewPanel,0);CandidatePreviewPanel.Margin=new Thickness(0);}
    }

    private void TitleBar_MouseLeftButtonDown(object sender,MouseButtonEventArgs e){if(e.ChangedButton==MouseButton.Left)DragMove();}
    private void MinimizeWindow_Click(object sender,RoutedEventArgs e)=>WindowState=WindowState.Minimized;
    private void Window_PreviewKeyDown(object sender,KeyEventArgs e){if(e.Key==Key.Escape&&ArtworkViewer.Visibility==Visibility.Visible){CloseArtworkViewer();e.Handled=true;}}
    private void ChooseSave_Click(object sender,RoutedEventArgs e)
    {
        if(importedActivation is null){OpenSaveFolderPicker(null);return;}
        using var dialog=new System.Windows.Forms.FolderBrowserDialog{Description="Selecciona la carpeta exclusiva donde este juego guarda sus partidas",RootFolder=Environment.SpecialFolder.MyComputer,AutoUpgradeEnabled=false,ShowNewFolderButton=true};
        if(dialog.ShowDialog()==System.Windows.Forms.DialogResult.OK)SavePathBox.Text=dialog.SelectedPath;
    }
    private void SaveShortcut_Click(object sender,RoutedEventArgs e){if(sender is Button{Tag:string token})OpenSaveFolderPicker(PortableSavePath.Expand(token));}
    private void OpenSaveFolderPicker(string? initialDirectory){var dialog=new OpenFolderDialog{Title="Selecciona la carpeta de partidas",Multiselect=false,InitialDirectory=initialDirectory};if(dialog.ShowDialog(this)==true)SavePathBox.Text=dialog.FolderName;}
    private void SavePathBox_TextChanged(object sender,TextChangedEventArgs e){if(deviceViewModel is not null){if(page==2)UpdateDevicePage();return;}if(importedActivation is not null&&page==2)UpdateImportedSavePathValidation();}
    private bool HasValidImportedSavePath()
    {
        if(importedActivation is null)return true;var value=SavePathBox.Text?.Trim();if(string.IsNullOrWhiteSpace(value)||!Path.IsPathFullyQualified(value)||importedPreview is null||importedFolder is null||importedProtectedFileCount==0)return false;
        try{Path.GetFullPath(value);OldSaveActivationService.SelectFolder(importedPreview.OriginalRoot,importedFolder);return true;}catch(Exception ex)when(ex is ArgumentException or NotSupportedException or PathTooLongException or InvalidDataException or DirectoryNotFoundException){return false;}
    }
    private void UpdateImportedSavePathValidation()
    {
        if(importedActivation is null)return;var valid=HasValidImportedSavePath();NextButton.IsEnabled=valid;
        if(valid){SavePathBox.ClearValue(Control.BorderBrushProperty);TargetText.Text="";TargetText.Visibility=Visibility.Collapsed;}
        else{SavePathBox.SetResourceReference(Control.BorderBrushProperty,"SynCore.Brush.Error");TargetText.Text="Selecciona una carpeta válida para las partidas.";TargetText.SetResourceReference(TextBlock.ForegroundProperty,"SynCore.Brush.Error");TargetText.Visibility=Visibility.Visible;}
    }
    private async Task LoadImportedPreviewAsync()
    {
        if(importedActivation is null)return;ConfigureImportedSavePage();importedProtectedFileCount=0;UpdateImportedSavePathValidation();importedPreviewCancellation?.Cancel();importedPreviewCancellation?.Dispose();importedPreviewCancellation=new();var token=importedPreviewCancellation.Token;var request=++importedPreviewGeneration;ImportedBackupPreview.Text="Leyendo la copia protegida…";
        try
        {
            var preview=await importedActivation.Service.PreviewAsync(importedActivation.GameId,token);if(token.IsCancellationRequested||request!=importedPreviewGeneration)return;
            await Dispatcher.InvokeAsync(()=>{if(token.IsCancellationRequested||request!=importedPreviewGeneration)return;importedPreview=preview;importedFolder=preview.SelectedFolder;if(!string.IsNullOrWhiteSpace(preview.SavePath)&&string.IsNullOrWhiteSpace(SavePathBox.Text))SavePathBox.Text=preview.SavePath;if(importedFolder is null){ImportedBackupFolderText.Text="Selecciona una carpeta de la copia importada";ImportedBackupProtectedCount.Text="";ImportedBackupExcludedCount.Text="";ImportedBackupPreview.Text="";}UpdateImportedSavePathValidation();});
            if(preview.SelectedFolder is not null)await RefreshImportedPreviewAsync();
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){}
        catch(Exception ex){diagnostics?.Write("ImportedPreviewFailed="+ex);await Dispatcher.InvokeAsync(()=>{if(request==importedPreviewGeneration){importedProtectedFileCount=0;ImportedBackupPreview.Text="No se pudo verificar la copia protegida: "+ex.Message;UpdateImportedSavePathValidation();}});}
    }
    private void ConfigureImportedSavePage()
    {
        ImportedSaveActivationPanel.Visibility=Visibility.Visible;ImportedBackupSourceText.Text="Copia importada de "+Game.Name;SavePageExplanation.Text="Comprueba qué parte de la copia se protegerá y dónde espera encontrarla el juego.";SavePathLabel.Text="RUTA DONDE EL JUEGO BUSCA SUS PARTIDAS";ImportedDestinationHint.Visibility=Visibility.Visible;SaveShortcutPanel.Visibility=Visibility.Visible;UpdateImportedSavePathValidation();
    }
    private async void ChooseImportedBackupFolder_Click(object sender,RoutedEventArgs e)
    {
        if(importedPreview is null)return;var dialog=new OpenFolderDialog{Title="Selecciona la carpeta correcta dentro de la copia importada",Multiselect=false,InitialDirectory=importedPreview.OriginalRoot};if(dialog.ShowDialog(this)!=true)return;
        try{var relative=Path.GetRelativePath(importedPreview.OriginalRoot,dialog.FolderName).Replace('\\','/');OldSaveActivationService.SelectFolder(importedPreview.OriginalRoot,relative);importedFolder=relative;importedProtectedFileCount=0;UpdateImportedSavePathValidation();await RefreshImportedPreviewAsync();}
        catch(InvalidDataException){ThemedDialogWindow.Show("Carpeta no válida","Elige una carpeta situada dentro de la copia importada protegida.",owner:DialogOwner);}
    }
    private async Task RefreshImportedPreviewAsync()
    {
        // Esta rutina puede ser llamada después de trabajo de descripción que no conserva el contexto UI.
        // Captura y cancela el estado vinculado exclusivamente desde el Dispatcher propietario.
        if(!Dispatcher.CheckAccess())
        {
            await Dispatcher.InvokeAsync(()=>RefreshImportedPreviewAsync()).Task.Unwrap();
            return;
        }
        if(importedActivation is null||importedPreview is null)return;var preview=importedPreview;var folder=importedFolder??".";var destination=SavePathBox.Text;importedDescriptionCancellation?.Cancel();importedDescriptionCancellation?.Dispose();importedDescriptionCancellation=new();var token=importedDescriptionCancellation.Token;var request=++importedDescriptionGeneration;
        try
        {
            var result=await Task.Run(async ()=>{var selected=OldSaveActivationService.SelectFolder(preview.OriginalRoot,folder);var description=await importedActivation.Service.DescribeAsync(preview,folder,destination,token);var protectedFiles=Directory.EnumerateFiles(selected,"*",SearchOption.AllDirectories).Count();var totalFiles=Directory.EnumerateFiles(preview.OriginalRoot,"*",SearchOption.AllDirectories).Count();return(description,protectedFiles,totalFiles);},token).ConfigureAwait(false);
            if(token.IsCancellationRequested||request!=importedDescriptionGeneration)return;
            await Dispatcher.InvokeAsync(()=>{if(token.IsCancellationRequested||request!=importedDescriptionGeneration)return;importedProtectedFileCount=result.protectedFiles;var rootName=ImportedRootDisplayName();ImportedBackupFolderText.Text=folder=="."?rootName:$"{rootName}\\{folder.Replace('/','\\')}";ImportedBackupProtectedCount.Text=$"{result.protectedFiles} archivos quedarán protegidos";var excluded=Math.Max(0,result.totalFiles-result.protectedFiles);ImportedBackupExcludedCount.Text=excluded>0?$"{excluded} archivos quedan fuera de la protección activa; permanecen conservados en la copia importada.":"Todos los archivos de la copia importada quedarán protegidos.";var verifiedLine=Environment.NewLine+$"{result.protectedFiles} archivos verificados";ImportedBackupPreview.Text=result.description.EndsWith(verifiedLine,StringComparison.Ordinal)?result.description[..^verifiedLine.Length]:result.description;UpdateImportedSavePathValidation();});
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){}
        catch(Exception ex){diagnostics?.Write("ImportedDescriptionFailed="+ex);await Dispatcher.InvokeAsync(()=>{if(request==importedDescriptionGeneration){importedProtectedFileCount=0;ImportedBackupPreview.Text=ex.Message;UpdateImportedSavePathValidation();}});}
    }
    private string ImportedRootDisplayName()
    {
        if(paths is null||importedActivation is null)return "Copia importada";
        try
        {
            var intent=Path.Combine(paths.CloudGamesDirectory,importedActivation.GameId.ToString("N"),"LegacyImport.intent.json");
            using var document=System.Text.Json.JsonDocument.Parse(File.ReadAllText(intent));
            var root=document.RootElement;
            var prefix=root.TryGetProperty("ZipPrefix",out var zipPrefix)?zipPrefix.GetString():null;
            if(!string.IsNullOrWhiteSpace(prefix))return Path.GetFileName(prefix.TrimEnd('/','\\').Replace('/',Path.DirectorySeparatorChar));
            var source=root.GetProperty("SourcePath").GetString();
            if(string.IsNullOrWhiteSpace(source))return "Copia importada";
            var name=Path.GetFileName(Path.TrimEndingDirectorySeparator(source));
            return Path.GetExtension(name) is ".zip" or ".rar"?Path.GetFileNameWithoutExtension(name):name;
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException or InvalidOperationException){return "Copia importada";}
    }
    private async Task<bool> CompleteImportedActivationAsync()
    {
        if(importedActivation is null||!Installation.IsInstalled)return true;
        var folder=importedFolder??".";if(importedPreview is null||string.IsNullOrWhiteSpace(SavePathBox.Text))
        {ThemedDialogWindow.Show("Completa las partidas","Selecciona la carpeta local, la carpeta interna del backup y confirma la estructura.",owner:DialogOwner);return false;}
        try
        {
            var request=new OldSaveActivationRequest(importedActivation.GameId,importedPreview.OperationId,folder,Installation.ResolvedExecutablePath??Installation.ExecutablePath??Installation.LaunchPath??"",SavePathBox.Text,true,true,true);
            if(importedActivationQueued)return false;importedActivationQueued=true;await importedActivation.BeginActivationAsync(Game,Installation,request);return true;
        }
        catch(Exception ex){importedActivationQueued=false;ThemedDialogWindow.Show("Configuración incompleta","Tus copias protegidas se conservan. "+ex.Message,owner:DialogOwner);return false;}
    }
    private void ChooseArtwork(string title,string field,Action<string> assign){var dialog=new OpenFileDialog{Title=title,Filter="Imágenes|*.jpg;*.jpeg;*.png;*.webp;*.bmp;*.ico|Todos los archivos|*.*",CheckFileExists=true};if(dialog.ShowDialog(DialogOwner)==true){assign(dialog.FileName);Game.UserEditedMetadataFields.Add(field);if(field!=nameof(Game.IconPath))EnsureAutomaticIcon();RefreshArtworkPreview();}}
    private void Back_Click(object sender,RoutedEventArgs e){if(deviceViewModel is not null){if(page>0){CancelDeviceInspection();page--;Update();}return;}if(page>0){if(page==2)CancelImportedPreviewWork();if(page==1)ApplyPreview();page--;Update();}}
    private void Cancel_Click(object sender,RoutedEventArgs e){if(deviceConfiguring)return;CancelPending();if(IntegratedCompleted is not null){IntegratedCompleted(false);return;}DialogResult=false;}
    private async void Search_Click(object sender,RoutedEventArgs e)
    {
        if(string.IsNullOrWhiteSpace(SearchBox.Text)){ThemedDialogWindow.Show("Búsqueda requerida","Escribe el nombre del juego.",owner:DialogOwner);return;}
        await SearchCandidatesAsync(SearchBox.Text,false);
    }
    private async void UseDetected_Click(object sender,RoutedEventArgs e){SearchBox.Text=localCandidates.First().SuggestedName;await SearchCandidatesAsync(SearchBox.Text,true);}

    private async Task SearchCandidatesAsync(string query,bool useDetectedMetadata)
    {
        RuntimeLifecycleDiagnostics.Candidate("CandidateSearchStarted");
        lastSearchWasManual=!useDetectedMetadata;
        searchCancellation?.Cancel();searchCancellation?.Dispose();searchCancellation=new CancellationTokenSource();var ct=searchCancellation.Token;var generation=++preloadGeneration;candidatePreloads=new Dictionary<string,Task<CandidatePreloadResult>>();comparison.Cancel();selectedPreview=null;CandidateList.SelectedIndex=-1;CandidateList.ItemsSource=null;SetCandidateSearchBusy(true);ResetCandidatePreview("Buscando candidatos…");
        try
        {
            var partial=new Progress<GameCandidateSearchResult>(value=>{if(ct.IsCancellationRequested||generation!=preloadGeneration)return;var candidates=IncludeExistingCandidate(value.Candidates);RuntimeLifecycleDiagnostics.Candidate("CandidatePartialBeforeBind");CandidateList.ItemsSource=candidates;CandidateCountText.Text=$"{value.OnlineResultCount} coincidencia(s) Steam";CandidateList.SelectedItem=editModel is not null?null:deviceViewModel is not null?analysis:candidates.FirstOrDefault(candidate=>candidate.IsRemoteCandidate)??candidates.FirstOrDefault();});var result=useDetectedMetadata?await assistant.SearchForAnalysisAsync(analysis,partial,ct):await assistant.SearchWithContextAsync(query,analysis,partial,ct);RuntimeLifecycleDiagnostics.Candidate("CandidateSearchResultsReady");var listed=IncludeExistingCandidate(result.Candidates);CandidateList.ItemsSource=listed;CandidateCountText.Text=result.OnlineResultCount>0?$"{result.OnlineResultCount} coincidencia(s) online":"No se encontraron coincidencias online";StartCandidatePreload(result.Candidates,generation,ct);CandidateList.SelectedItem=editModel is not null?null:deviceViewModel is not null?analysis:listed.FirstOrDefault(candidate=>candidate.IsRemoteCandidate)??listed.FirstOrDefault();RuntimeLifecycleDiagnostics.Candidate("CandidateCardsBound");if(editModel is not null)ResetCandidatePreview(CandidateList.Items.Count>0?"Selecciona un resultado para ver sus detalles.":"No hay resultados. Prueba a buscar con otro nombre.");
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){return;}
        catch(Exception ex)
        {
            RuntimeLifecycleDiagnostics.Candidate("CandidateSearchFallback:"+ex.GetType().Name);
            var fallback=IncludeExistingCandidate([assistant.CreateManualCandidate(analysis,useDetectedMetadata?analysis.SuggestedName:query)]);CandidateList.ItemsSource=fallback;CandidateList.SelectedItem=editModel is not null?null:deviceViewModel is not null?analysis:fallback[0];CandidateCountText.Text="No se pudo conectar. Reintentar";CandidatePreviewStatus.Text="No se pudo conectar. Reintentar";
        }
        finally{if(!ct.IsCancellationRequested)SetCandidateSearchBusy(false);}
    }

    // Editing offers only store results: the card itself is already the manual one.
    private IReadOnlyList<GameCandidate> IncludeExistingCandidate(IReadOnlyList<GameCandidate> candidates)=>editModel is not null
        ?candidates.Where(candidate=>!candidate.IsManualConfiguration).ToArray():deviceViewModel is null
        ?candidates:[analysis,..candidates.Where(candidate=>!ReferenceEquals(candidate,analysis))];

    private void StartCandidatePreload(IReadOnlyList<GameCandidate> candidates,long generation,CancellationToken ct)
    {
        candidatePreloads=candidatePreloader.Start(candidates,(candidate,state,metadata)=>Dispatcher.BeginInvoke(() =>
        {
            if(ct.IsCancellationRequested||generation!=preloadGeneration)return;if(metadata is not null)AssociateMetadata(candidate,metadata);candidate.DetailsLoadState=state;CandidateList.Items.Refresh();
        }),ct);_=FinalizeCandidatePreloadAsync(candidates,candidatePreloads.Values.ToArray(),generation,ct);
    }

    private async Task FinalizeCandidatePreloadAsync(IReadOnlyList<GameCandidate> candidates,IReadOnlyList<Task<CandidatePreloadResult>> tasks,long generation,CancellationToken ct)
    {
        try{await Task.WhenAll(tasks);if(ct.IsCancellationRequested||generation!=preloadGeneration)return;await Dispatcher.InvokeAsync(()=>{var selected=CandidateList.SelectedItem as GameCandidate;var filtered=CandidateQualityFilter.Finalize(candidates);assistant.LogFinalCandidates(filtered);var listed=IncludeExistingCandidate(filtered);CandidateList.ItemsSource=listed;CandidateCountText.Text=$"{filtered.Count(candidate=>candidate.IsRemoteCandidate)} coincidencia(s) online";CandidateList.SelectedItem=selected is not null&&listed.Contains(selected)?selected:editModel is not null?null:deviceViewModel is not null?analysis:listed.FirstOrDefault(candidate=>candidate.IsRemoteCandidate)??listed.FirstOrDefault();});}catch(OperationCanceledException) when(ct.IsCancellationRequested){}
    }

    private async void CandidateList_SelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        RuntimeLifecycleDiagnostics.Candidate("CandidateSelectionChanged");
        selectedPreview=null;NextButton.IsEnabled=false;
        if(CandidateList.SelectedItem is not GameCandidate candidate){ResetCandidatePreview("Selecciona un resultado para ver sus detalles.");return;}
        if(candidate.IsNone){comparison.Cancel();ShowCandidate(candidate,null,"Usa la búsqueda manual o el nombre detectado para continuar.");return;}
        SearchBox.Text=candidate.SuggestedName;ShowCandidate(candidate,null,"Buscando información…");SetCandidatePreviewBusy(true);
        try
        {
            var progress=new Progress<MetadataLookupProgress>(value=>{if(value.Stage==MetadataLookupStage.Retrying&&ReferenceEquals(CandidateList.SelectedItem,candidate))CandidatePreviewStatus.Text="Reintentando conexión…";});GameCandidatePreview? preview;
            if(candidate.IsRemoteCandidate&&candidatePreloads.TryGetValue(CandidateMetadataPreloader.Key(candidate),out var preload))
            {
                var result=await preload;if(!ReferenceEquals(CandidateList.SelectedItem,candidate))return;if(result.State==CandidateDetailsLoadState.Failed){selectedPreview=new GameCandidatePreview(candidate,null);ShowCandidate(candidate,null,"No se pudo conectar. Puedes reintentar.");NextButton.IsEnabled=true;return;}preview=new GameCandidatePreview(candidate,result.Metadata);
            }
            else preview=await comparison.SelectAsync(candidate,progress);
            if(preview is null||!ReferenceEquals(CandidateList.SelectedItem,candidate))return;
            selectedPreview=preview;candidate.DetailsLoadState=CandidateDetailsLoadState.Loaded;AssociateMetadata(candidate,preview.Metadata);var status=candidate.IsManualConfiguration?"Ficha manual preparada":preview.Metadata is null?"Steam no devolvió información para este candidato":preview.IsIncomplete?"Información parcial encontrada":"Información completa encontrada";ShowCandidate(candidate,preview.Metadata,status);CandidateList.Items.Refresh();
            // Looking at a result never changes an existing card; "Usar este resultado" does.
            if(editModel is not null||deviceViewModel is not null){Update();return;}
            artworkCancellation?.Cancel();artworkCancellation?.Dispose();artworkCancellation=new CancellationTokenSource();var artworkToken=artworkCancellation.Token;var request=++artworkGeneration;ApplyCandidateBasics(candidate);if(preview.Metadata is not null)GameMetadataMerger.ApplyWithoutVisualAssets(Game,preview.Metadata);await RefreshMultimediaAsync(preview.Metadata,artworkToken);if(!artworkToken.IsCancellationRequested&&request==artworkGeneration&&ReferenceEquals(CandidateList.SelectedItem,candidate)){iconPath=Game.IconPath??analysis.IconPath;coverPath=Game.CoverPath;backgroundPath=Game.FullscreenBackgroundPath??Game.BackgroundPath;RefreshArtworkPreview();ShowCandidate(candidate,preview.Metadata,CandidatePreviewStatus.Text,useDraftArtwork:true);}NextButton.IsEnabled=true;
        }
        catch(MetadataProviderException) when(ReferenceEquals(CandidateList.SelectedItem,candidate))
        {
            candidate.DetailsLoadState=CandidateDetailsLoadState.Failed;selectedPreview=new GameCandidatePreview(candidate,null);ShowCandidate(candidate,null,"No se pudo conectar. Puedes reintentar.");CandidateList.Items.Refresh();NextButton.IsEnabled=true;
        }
        catch(OperationCanceledException){}
        finally{if(ReferenceEquals(CandidateList.SelectedItem,candidate))SetCandidatePreviewBusy(false);}
    }

    private async void Next_Click(object sender,RoutedEventArgs e)
    {
        if(deviceViewModel is not null){await AdvanceDeviceAsync();return;}
        if(editModel is not null){await UseSearchResultAsync();return;}
        if(page==0)
        {
            if(CandidateList.SelectedItem is not GameCandidate selected||selected.IsNone||selectedPreview is null||!ReferenceEquals(selectedPreview.Candidate,selected)){return;}
            if(lastSearchWasManual&&selected.IsRemoteCandidate)await assistant.RememberIdentityAsync(analysis,selected);confirmedCandidate=selected;ApplyCandidateBasics(selected);if(selectedPreview.Metadata is not null)GameMetadataMerger.ApplyWithoutVisualAssets(Game,selectedPreview.Metadata);await RefreshMultimediaAsync(selectedPreview.Metadata);EnsureAutomaticIcon();LoadPreview();page=1;Update();return;
        }
        if(page==1&&string.IsNullOrWhiteSpace(NameBox.Text)){ThemedDialogWindow.Show("Nombre requerido","Escribe un nombre para el juego.",owner:DialogOwner);return;}
        if(page==2&&importedActivation is not null&&!HasValidImportedSavePath()){UpdateImportedSavePathValidation();SavePathBox.Focus();return;}
        if(page<3){ApplyPreview();page++;Update();if(page==2)await LoadImportedPreviewAsync();return;}
        ApplyPreview();if(!await CompleteImportedActivationAsync())return;committed=true;if(IntegratedCompleted is not null){IntegratedCompleted(true);return;}if(importedActivation is not null){Close();return;}DialogResult=true;
        await Task.CompletedTask;
    }
    private async void Retry_Click(object sender,RoutedEventArgs e)
    {
        if(confirmedCandidate is null)return;ApplyPreview();SetEnrichmentBusy(true,"Buscando información…");
        try{var progress=new Progress<MetadataLookupProgress>(value=>{if(value.Stage==MetadataLookupStage.Retrying)enrichmentStatus="Reintentando conexión…";});var preview=await comparison.RetryAsync(confirmedCandidate,progress);if(preview?.Metadata is not null){GameMetadataMerger.ApplyWithoutVisualAssets(Game,preview.Metadata);selectedPreview=preview;enrichmentStatus=preview.IsIncomplete?"Información parcial encontrada":"Información completa encontrada";}else enrichmentStatus="Steam no devolvió información para este candidato";await RefreshMultimediaAsync(preview?.Metadata);EnsureAutomaticIcon();}
        catch(MetadataProviderException){enrichmentStatus="No se pudo conectar. Puedes reintentar.";}
        finally{LoadPreview();SetEnrichmentBusy(false,enrichmentStatus);}
    }

    private static void AssociateMetadata(GameCandidate candidate,GameMetadata? metadata)
    {
        if(metadata is null)return;candidate.SuggestedName=metadata.OfficialTitle??candidate.SuggestedName;candidate.ReleaseYear=metadata.Year;candidate.Developer=metadata.Developer;candidate.Publisher=metadata.Publisher;candidate.Description=metadata.Description;candidate.DescriptionLanguage=metadata.DescriptionLanguage;candidate.CoverPath=metadata.CoverPath;candidate.BackgroundPath=metadata.BackgroundPath;candidate.LogoPath=metadata.LogoPath;candidate.IsAdditionalContent=metadata.IsAdditionalContent;
    }
    private async Task RefreshMultimediaAsync(GameMetadata? steamMetadata,CancellationToken ct=default)
    {
        if(draftMultimedia is null)return;var result=await draftMultimedia.RefreshAsync(steamMetadata,analysis.IconPath,ct);VisualPreviewImageCache.QueueWarmup(Game,result.Rankings,true);enrichmentStatus=result.Message;
    }
    private async void OpenMultimedia_Click(object sender,RoutedEventArgs e)
    {
        if(draftMultimedia is null||visualSelector is null)return;
        // Keep what is typed in the card before the picker reloads it.
        if(page==1)ApplyPreview();
        if(editModel is null&&!draftMultimedia.HasLoaded&&selectedPreview is not null)
        {
            if(deviceViewModel is null)
            {
                if(CandidateList.SelectedItem is GameCandidate candidate){ApplyCandidateBasics(candidate);if(selectedPreview.Metadata is not null)GameMetadataMerger.ApplyWithoutVisualAssets(Game,selectedPreview.Metadata);}
                await RefreshMultimediaAsync(selectedPreview.Metadata);
            }
            else
            {
                var icon=Game.IconPath;var cover=Game.CoverPath;var background=Game.BackgroundPath;
                var fullscreen=Game.FullscreenBackgroundPath;var logo=Game.LogoPath;
                var edited=new HashSet<string>(Game.UserEditedMetadataFields,StringComparer.OrdinalIgnoreCase);
                await RefreshMultimediaAsync(selectedPreview.Metadata);
                Game.IconPath=icon;Game.CoverPath=cover;Game.BackgroundPath=background;
                Game.FullscreenBackgroundPath=fullscreen;Game.LogoPath=logo;
                Game.UserEditedMetadataFields=edited;
                LoadPreview();
            }
        }
        var type=sender is FrameworkElement{Tag:string value}&&Enum.TryParse<VisualAssetLogicalType>(value,out var selected)?selected:VisualAssetLogicalType.Cover;
        var picker=new VisualCandidatePickerWindow(Game,type,draftMultimedia.Rankings,visualSelector,multimediaRefresh,theme){Owner=DialogOwner};
        if(picker.ShowDialog()!=true)return;
        var changes=picker.Changes.ToArray();if(changes.Length==0)return;
        artworkCancellation?.Cancel();artworkGeneration++;await draftMultimedia.ApplyAsync(changes);LoadPreview();
        if(CandidateList.SelectedItem is GameCandidate selectedCandidate)ShowCandidate(selectedCandidate,selectedPreview?.Metadata,CandidatePreviewStatus.Text,useDraftArtwork:true);
    }
    private void ApplyCandidateBasics(GameCandidate selected)
    {
        if(!Game.UserEditedMetadataFields.Contains(nameof(Game.Name))){Game.Name=selected.SuggestedName;Game.SortName=Game.Name;}
        if(!Game.UserEditedMetadataFields.Contains(nameof(Game.Developer))&&!string.IsNullOrWhiteSpace(selected.Developer??analysis.CompanyName))Game.Developer=selected.Developer??analysis.CompanyName;
        if(!Game.UserEditedMetadataFields.Contains(nameof(Game.Publisher))&&!string.IsNullOrWhiteSpace(selected.Publisher))Game.Publisher=selected.Publisher;
        if(!Game.UserEditedMetadataFields.Contains(nameof(Game.ReleaseDate))&&Game.ReleaseDate is null&&selected.ReleaseYear.HasValue)Game.ReleaseDate=new DateTimeOffset(selected.ReleaseYear.Value,1,1,0,0,0,TimeSpan.Zero);
        Game.MetadataProviderId=selected.ProviderId;Game.MetadataExternalId=selected.ExternalId;
    }
    private void ShowCandidate(GameCandidate candidate,GameMetadata? metadata,string status,bool useDraftArtwork=false)
    {
        if(useDraftArtwork)
        {
            candidate.CoverPath=Game.CoverPath;candidate.BackgroundPath=Game.FullscreenBackgroundPath??Game.BackgroundPath;
            if(CandidateList.ItemContainerGenerator.ContainerFromItem(candidate) is DependencyObject container)RefreshCandidateCardBindings(container);
        }
        CandidatePreviewStatus.Text=status;CandidateTitle.Text=metadata?.OfficialTitle??candidate.SuggestedName;var year=metadata?.Year??candidate.ReleaseYear;var studio=metadata?.Developer??candidate.Developer;var publisher=metadata?.Publisher??candidate.Publisher;CandidateBasicData.Text=string.Join(" · ",new[]{year?.ToString(),studio,publisher}.Where(value=>!string.IsNullOrWhiteSpace(value)));CandidateSource.Text=candidate.Provenance;CandidateMatch.Text=string.IsNullOrWhiteSpace(candidate.ProviderId)?candidate.DetectionSource:$"Proveedor: {candidate.ProviderDisplay} · ID: {candidate.ExternalId}";CandidateDescription.Text=metadata?.Description??candidate.Description??"Descripción no disponible; el candidato sigue siendo seleccionable.";var cover=(useDraftArtwork||editModel is null&&Game.UserEditedMetadataFields.Contains(nameof(Game.CoverPath)))?Game.CoverPath:metadata?.CoverPath??candidate.CoverPath??candidate.ThumbnailPath;var background=(useDraftArtwork||editModel is null&&Game.UserEditedMetadataFields.Contains(nameof(Game.BackgroundPath)))?Game.FullscreenBackgroundPath??Game.BackgroundPath:metadata?.BackgroundPath??candidate.BackgroundPath;candidatePreviewCancellation?.Cancel();candidatePreviewCancellation?.Dispose();candidatePreviewCancellation=new();var request=++candidatePreviewGeneration;SetCandidateImage(CandidateCover,CandidateCoverPlaceholder,cover,request,candidatePreviewCancellation.Token,"portada");SetCandidateImage(CandidateBackground,CandidateBackgroundPlaceholder,background,request,candidatePreviewCancellation.Token,"fondo");CandidateMissingData.Text=string.Join("  ·  ",new[]{string.IsNullOrWhiteSpace(cover)?"○ Sin portada":"● Portada",string.IsNullOrWhiteSpace(background)?"○ Sin fondo":"● Fondo",string.IsNullOrWhiteSpace(metadata?.Description??candidate.Description)?"○ Sin descripción":"● Descripción"});
    }
    private static void RefreshCandidateCardBindings(DependencyObject root)
    {
        if(root is Image image)image.GetBindingExpression(Image.SourceProperty)?.UpdateTarget();
        if(root is TextBlock text)text.GetBindingExpression(TextBlock.TextProperty)?.UpdateTarget();
        for(var index=0;index<VisualTreeHelper.GetChildrenCount(root);index++)RefreshCandidateCardBindings(VisualTreeHelper.GetChild(root,index));
    }
    private void CandidateCardImage_Loaded(object sender,RoutedEventArgs e)=>LoadCandidateCardImage(sender);
    private void CandidateCardImage_DataContextChanged(object sender,DependencyPropertyChangedEventArgs e)=>LoadCandidateCardImage(sender);
    private async void LoadCandidateCardImage(object sender)
    {
        if(sender is not Image{DataContext:GameCandidate candidate} image)return;
        var background=Equals(image.Tag,"Background");
        var source=background?candidate.BackgroundPath:candidate.PreviewImagePath;
        if(!Uri.TryCreate(source,UriKind.Absolute,out var uri)||uri.Scheme is not ("http" or "https"))return;
        RuntimeLifecycleDiagnostics.Candidate("CandidateCardOnlineImageStarted");
        var token=searchCancellation?.Token??CancellationToken.None;
        try
        {
            var request=new VisualPreviewCacheRequest(Game.Id,background?VisualAssetLogicalType.FullscreenBackground:VisualAssetLogicalType.Cover,
                source!,source,source);
            var loaded=await VisualPreviewImageCache.LoadAsync(request,VisualPreviewVariant.Thumbnail,token);
            if(!token.IsCancellationRequested&&image.IsLoaded&&ReferenceEquals(image.DataContext,candidate)&&
               string.Equals(background?candidate.BackgroundPath:candidate.PreviewImagePath,source,StringComparison.Ordinal))
                image.SetCurrentValue(Image.SourceProperty,loaded);
            RuntimeLifecycleDiagnostics.Candidate(loaded is null?"CandidateCardOnlineImageUnavailable":"CandidateCardOnlineImageReady");
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception ex){RuntimeLifecycleDiagnostics.Candidate("CandidateCardOnlineImageFailed:"+ex.GetType().Name);diagnostics?.Write($"CandidateCardImageFailed={ex.GetType().Name}");}
    }
    private async void SetCandidateImage(Image image,TextBlock placeholder,string? source,long request,CancellationToken ct,string kind)
    {
        image.Source=LoadLocalImage(source);placeholder.Visibility=image.Source is null?Visibility.Visible:Visibility.Collapsed;if(image.Source is not null||string.IsNullOrWhiteSpace(source))return;
        try{var loaded=await VisualPreviewImageCache.LoadAsync(source,ct);if(ct.IsCancellationRequested||request!=candidatePreviewGeneration)return;if(loaded is null){diagnostics?.Write($"Candidate{kind}PreviewUnavailable={source}");return;}image.Source=loaded;placeholder.Visibility=Visibility.Collapsed;}catch(OperationCanceledException)when(ct.IsCancellationRequested){}catch(Exception ex){diagnostics?.Write($"Candidate{kind}PreviewLoadFailed={ex.GetType().Name}: {ex.Message}");}
    }
    private void ResetCandidatePreview(string status){candidatePreviewCancellation?.Cancel();CandidatePreviewStatus.Text=status;CandidateTitle.Text="Sin selección";CandidateBasicData.Text="";CandidateSource.Text="";CandidateMatch.Text="";CandidateMissingData.Text="";CandidateDescription.Text="La descripción aparecerá aquí.";CandidateCover.Source=null;CandidateBackground.Source=null;CandidateCoverPlaceholder.Visibility=Visibility.Visible;CandidateBackgroundPlaceholder.Visibility=Visibility.Visible;SetCandidatePreviewBusy(false);}
    private void SetCandidateSearchBusy(bool busy){SearchBox.IsEnabled=!busy;SearchButton.IsEnabled=!busy;UseDetectedButton.IsEnabled=!busy;CandidateList.IsEnabled=!busy;if(busy)NextButton.IsEnabled=false;CandidateCountText.Text=busy?"Buscando candidatos…":CandidateCountText.Text;}
    private void SetCandidatePreviewBusy(bool busy){CandidatePreviewProgress.Visibility=busy?Visibility.Visible:Visibility.Collapsed;}

    private void CandidateCoverMedia_Click(object sender,MouseButtonEventArgs e)=>OpenArtworkViewer(CandidateCover.Source,"Portada · "+CandidateTitle.Text,nameof(Game.CoverPath));
    private void CandidateBackgroundMedia_Click(object sender,MouseButtonEventArgs e)=>OpenArtworkViewer(CandidateBackground.Source,"Fondo · "+CandidateTitle.Text,nameof(Game.BackgroundPath));
    private void LocalIconMedia_Click(object sender,MouseButtonEventArgs e)=>OpenArtworkViewer(LocalExecutableIcon.Source,"Icono · "+LocalExecutableName.Text,nameof(Game.IconPath));
    private void SummaryIconMedia_Click(object sender,MouseButtonEventArgs e)=>OpenArtworkViewer(PreviewIcon.Source,"Icono · "+NameBox.Text,nameof(Game.IconPath));
    private void SummaryCoverMedia_Click(object sender,MouseButtonEventArgs e)=>OpenArtworkViewer(PreviewCover.Source,"Portada · "+NameBox.Text,nameof(Game.CoverPath));
    private void SummaryLogoMedia_Click(object sender,MouseButtonEventArgs e){if(mediaActivationGuard.CanActivate(draftMultimedia is not null))OpenMultimedia_Click(new Button{Tag=VisualAssetLogicalType.Logo.ToString()},new RoutedEventArgs());}
    private void SummaryBackgroundMedia_Click(object sender,MouseButtonEventArgs e)=>OpenArtworkViewer(PreviewBackground.Source,"Fondo · "+NameBox.Text,nameof(Game.BackgroundPath));
    private void OpenArtworkViewer(ImageSource? source,string title,string field){if(!mediaActivationGuard.CanActivate(source is not null||draftMultimedia is not null))return;// While editing, pressing an image goes straight to choosing it.
        if(source is null||editModel is not null){OpenMultimedia_Click(new Button{Tag=field==nameof(Game.IconPath)?VisualAssetLogicalType.Icon.ToString():field==nameof(Game.CoverPath)?VisualAssetLogicalType.Cover.ToString():VisualAssetLogicalType.FullscreenBackground.ToString()},new RoutedEventArgs());return;}viewerField=field;ArtworkViewerImage.Source=source;ArtworkViewerTitle.Text=title;ViewerChangeButton.Content=field==nameof(Game.IconPath)?"Cambiar icono":field==nameof(Game.CoverPath)?"Cambiar portada":"Cambiar fondo";ViewerChangeButton.IsEnabled=true;ArtworkViewer.Visibility=Visibility.Visible;ArtworkViewer.Focus();}
    private void CloseArtworkViewer_Click(object sender,RoutedEventArgs e)=>CloseArtworkViewer();
    private void CloseArtworkViewer(){ArtworkViewer.Visibility=Visibility.Collapsed;ArtworkViewerImage.Source=null;viewerField=null;if(page==0)CandidateList.Focus();else DescriptionBox.Focus();}
    private void ChangeArtworkFromViewer_Click(object sender,RoutedEventArgs e)
    {
        var field=viewerField;if(field is null)return;CloseArtworkViewer();OpenMultimedia_Click(new Button{Tag=field==nameof(Game.IconPath)?VisualAssetLogicalType.Icon.ToString():field==nameof(Game.CoverPath)?VisualAssetLogicalType.Cover.ToString():VisualAssetLogicalType.FullscreenBackground.ToString()},e);
    }
    private void SetManualArtwork(string field,string value)
    {
        if(field==nameof(Game.IconPath)){iconPath=value;Game.IconPath=value;LocalExecutableIcon.Source=LoadLocalImage(value);}else if(field==nameof(Game.CoverPath)){coverPath=value;Game.CoverPath=value;}else{backgroundPath=value;Game.BackgroundPath=value;Game.FullscreenBackgroundPath=null;}if(CandidateList.SelectedItem is GameCandidate candidate){if(field==nameof(Game.IconPath))candidate.IconPath=value;else if(field==nameof(Game.CoverPath))candidate.CoverPath=value;else candidate.BackgroundPath=value;CandidateList.Items.Refresh();if(page==0)ShowCandidate(candidate,selectedPreview?.Metadata,CandidatePreviewStatus.Text);}RefreshArtworkPreview();
    }
    private void DescriptionBox_TextChanged(object sender,TextChangedEventArgs e){if(DescriptionPlaceholder is not null)DescriptionPlaceholder.Visibility=string.IsNullOrWhiteSpace(DescriptionBox.Text)?Visibility.Visible:Visibility.Collapsed;}

    private void EnsureAutomaticIcon()
    {
        if(confirmedCandidate is null||Game.UserEditedMetadataFields.Contains(nameof(Game.IconPath))||!string.IsNullOrWhiteSpace(Game.IconPath))return;var result=automaticIcons.Resolve(confirmedCandidate,selectedPreview?.Metadata,coverPath??Game.CoverPath,backgroundPath??Game.BackgroundPath,analysis.IconPath);if(result is not null){Game.IconPath=result.Path;iconPath=result.Path;}
    }

    private void ApplyPreview()
    {
        static string? Normalized(string? value)=>string.IsNullOrWhiteSpace(value)?null:value.Trim();
        void Edited(string field,string? before,string? after){if(!string.Equals(Normalized(before),Normalized(after),StringComparison.Ordinal))Game.UserEditedMetadataFields.Add(field);}
        var releaseText=Game.ReleaseDate?.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);var genres=string.Join(", ",Game.Genres);var platforms=string.Join(", ",Game.Platforms);
        Edited(nameof(Game.Name),Game.Name,NameBox.Text);Edited(nameof(Game.Developer),Game.Developer,DeveloperBox.Text);Edited(nameof(Game.Publisher),Game.Publisher,PublisherBox.Text);Edited(nameof(Game.Description),Game.Description,DescriptionBox.Text);Edited(nameof(Game.ReleaseDate),releaseText,ReleaseDateBox.Text);Edited(nameof(Game.Genres),genres,GenresBox.Text);Edited(nameof(Game.Platforms),platforms,PlatformsBox.Text);if(editModel is null){Edited(nameof(Game.IconPath),Game.IconPath,iconPath);Edited(nameof(Game.CoverPath),Game.CoverPath,coverPath);Edited(nameof(Game.BackgroundPath),Game.BackgroundPath,backgroundPath);}
        var customSort=editModel is not null&&!string.IsNullOrWhiteSpace(Game.SortName)&&Game.SortName!=Game.Name;Game.Name=NameBox.Text.Trim();if(!customSort)Game.SortName=Game.Name;Game.Developer=NullIfEmpty(DeveloperBox.Text);Game.Publisher=NullIfEmpty(PublisherBox.Text);Game.Description=NullIfEmpty(DescriptionBox.Text);Game.ReleaseDate=DateTimeOffset.TryParse(ReleaseDateBox.Text,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var release)?release:null;Game.Genres=SplitValues(GenresBox.Text);Game.Platforms=SplitValues(PlatformsBox.Text);
        // An existing card keeps its image paths exactly; the picker is what changes them.
        if(editModel is null){Game.IconPath=NullIfEmpty(iconPath);Game.CoverPath=NullIfEmpty(coverPath);Game.BackgroundPath=NullIfEmpty(backgroundPath);}
    }
    private void LoadPreview(){NameBox.Text=Game.Name;DeveloperBox.Text=Game.Developer??"";PublisherBox.Text=Game.Publisher??"";ReleaseDateBox.Text=Game.ReleaseDate?.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)??"";GenresBox.Text=string.Join(", ",Game.Genres);PlatformsBox.Text=string.Join(", ",Game.Platforms);ProviderBox.Text=confirmedCandidate?.ProviderDisplay??Game.MetadataProviderId??"Detectado localmente";ExternalIdBox.Text=confirmedCandidate?.ExternalId??Game.MetadataExternalId??"";DescriptionBox.Text=Game.Description??(editModel is null?Game.LocalFileDescription:null)??"";iconPath=Game.IconPath??analysis.IconPath;coverPath=Game.CoverPath;backgroundPath=Game.FullscreenBackgroundPath??Game.BackgroundPath;RefreshArtworkPreview();}
    private void RefreshArtworkPreview(){var icon=LoadLocalImage(iconPath);LocalExecutableIcon.Source=icon;PreviewIcon.Source=icon;PreviewCover.Source=LoadLocalImage(coverPath);PreviewBackground.Source=LoadLocalImage(backgroundPath);PreviewLogo.Source=LoadLocalImage(Game.LogoPath);LogoPlaceholder.Visibility=PreviewLogo.Source is null?Visibility.Visible:Visibility.Collapsed;IconPlaceholder.Visibility=PreviewIcon.Source is null?Visibility.Visible:Visibility.Collapsed;CoverPlaceholder.Visibility=PreviewCover.Source is null?Visibility.Visible:Visibility.Collapsed;BackgroundPlaceholder.Visibility=PreviewBackground.Source is null?Visibility.Visible:Visibility.Collapsed;DescriptionPlaceholder.Visibility=string.IsNullOrWhiteSpace(DescriptionBox.Text)?Visibility.Visible:Visibility.Collapsed;}
    private static string? ValidResolvedExecutable(string? path)=>!string.IsNullOrWhiteSpace(path)&&Path.IsPathFullyQualified(path)&&Path.GetExtension(path).Equals(".exe",StringComparison.OrdinalIgnoreCase)&&File.Exists(path)?Path.GetFullPath(path):null;
    private static BitmapImage? LoadLocalImage(string? path)
    {
        if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return null;
        return new FileImageSourceConverter().Convert(path,typeof(BitmapImage),null!,CultureInfo.InvariantCulture) as BitmapImage;
    }
    private void SetEnrichmentBusy(bool busy,string message){enrichmentStatus=message;NextButton.IsEnabled=!busy;BackButton.IsEnabled=!busy;}
    private void CancelImportedPreviewWork(){importedPreviewGeneration++;importedDescriptionGeneration++;importedPreviewCancellation?.Cancel();importedPreviewCancellation?.Dispose();importedPreviewCancellation=null;importedDescriptionCancellation?.Cancel();importedDescriptionCancellation?.Dispose();importedDescriptionCancellation=null;}
    private void CancelPending(){CancelDeviceInspection();searchCancellation?.Cancel();searchCancellation?.Dispose();searchCancellation=null;artworkCancellation?.Cancel();artworkCancellation?.Dispose();artworkCancellation=null;candidatePreviewCancellation?.Cancel();candidatePreviewCancellation?.Dispose();candidatePreviewCancellation=null;CancelImportedPreviewWork();comparison.Dispose();}
    private void Update()
    {
        if(editModel is not null){UpdateEditPage();return;}
        CandidatePage.Visibility=page==0?Visibility.Visible:Visibility.Collapsed;PreviewPage.Visibility=page==1?Visibility.Visible:Visibility.Collapsed;SavePage.Visibility=page==2?Visibility.Visible:Visibility.Collapsed;ReviewPage.Visibility=page==3?Visibility.Visible:Visibility.Collapsed;SummaryHeaderTitle.Visibility=page==1?Visibility.Visible:Visibility.Collapsed;BackButton.Visibility=page>0?Visibility.Visible:Visibility.Collapsed;NextButton.IsEnabled=page>0;if(page==2&&importedActivation is not null)UpdateImportedSavePathValidation();if(page==2)_=RefreshRememberedSetupAsync();NextButton.Content=page==3?(importedActivation is null?"Confirmar juego":"Actualizar ficha"):"Siguiente";StepText.Text=$"Paso {page+2} de 5 · "+(page==0?"Candidatos · Elige tus iconos y multimedia":page==1?"Ficha enriquecida":page==2?"Partidas":"Confirmación");if(page==3){ReviewText.Text=$"{(importedActivation is null?"Juego":"Ficha importada que se actualizará")}: {NameBox.Text.Trim()}\nPortada: {(string.IsNullOrWhiteSpace(coverPath)?"Pendiente":"Lista")}\nFondo: {(string.IsNullOrWhiteSpace(backgroundPath)?"Pendiente":"Listo")}\nDescripción: {(string.IsNullOrWhiteSpace(DescriptionBox.Text)?"Pendiente":"Lista")}\n{ReviewLaunchText(Installation)}\nPartidas: {(string.IsNullOrWhiteSpace(SavePathBox.Text)?"Se configurarán más adelante":SavePathBox.Text)}";ReviewNoticeText.Text=importedActivation is null?ReviewNoticeFor(Installation):"Al actualizar, SYNCORE conservará los datos locales actuales, preparará la copia importada y creará el enlace solo después de verificar destino y correspondencia.";}
        DeviceInspectionPanel.Visibility=deviceViewModel is not null&&page==3?Visibility.Visible:Visibility.Collapsed;
        if(deviceViewModel is not null)
        {
            StepText.Text=$"Paso {page+2} de 5 · "+(page==0?"Candidatos · Elige tus iconos y multimedia":page==1?"Ficha enriquecida":page==2?"Partidas":"Confirmación");
            NextButton.Content=page==3?deviceInspection is null?"Comprobando…":deviceInspection.Save.State==LocalSaveInspectionState.RecoverableBrokenJunction?"Restaurar la partida de Google Drive y reparar su ubicación":"Continuar":"Siguiente";
            NextButton.IsEnabled=page==0?IsSelectedExecutable(deviceExecutablePath)&&CandidateList.SelectedItem is GameCandidate candidate&&!candidate.IsNone&&selectedPreview is not null&&ReferenceEquals(selectedPreview.Candidate,candidate):page==1?!string.IsNullOrWhiteSpace(NameBox.Text):page==2?IsSelectedSavePath(SavePathBox.Text):deviceInspection is not null&&DeviceInspectionAllowsContinue(deviceInspection)&&(!deviceInspection.RequiresConflictChoice||DeviceCloudChoice.IsChecked==true||DeviceLocalChoice.IsChecked==true||DeviceBothChoice.IsChecked==true);
            if(page==3)
            {
                ReviewText.Text=$"Juego existente: {Game.Name}\nEjecutable de este equipo: {deviceExecutablePath}\nPartidas de este equipo: {SavePathBox.Text.Trim()}";
                ReviewNoticeText.Text="Se conservarán GameId, SaveSetId, Current, Previous y la ficha remota salvo los datos que cambies expresamente.";
            }
        }
    }
    private static string? NullIfEmpty(string? value)=>string.IsNullOrWhiteSpace(value)?null:value.Trim();
    private static List<string> SplitValues(string value)=>value.Split([',',';'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}
