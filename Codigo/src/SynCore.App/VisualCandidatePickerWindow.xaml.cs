using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Microsoft.Win32;

namespace SynCore.App;

public partial class VisualCandidatePickerWindow:Window
{
    private static readonly VisualAssetLogicalType[] SupportedTypes=[VisualAssetLogicalType.Cover,VisualAssetLogicalType.FullscreenBackground,VisualAssetLogicalType.Logo,VisualAssetLogicalType.Icon];
    private readonly Game game;private readonly IUnifiedVisualAssetSelector selector;private readonly IGameMultimediaRefreshService? multimediaRefresh;private readonly Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> rankings;private readonly Dictionary<VisualAssetLogicalType,VisualAssetPickerChange> changes=[];private CancellationTokenSource? previewCancellation,previewLoadCancellation,warmupCancellation,searchCancellation;private VisualCandidateChoice? previewCandidate;private VisualAssetLogicalType type;private bool searchInProgress,loadingType;private int previewRequest;
    public VisualCandidatePickerWindow(Game game,VisualAssetLogicalType initialType,IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> rankings,IUnifiedVisualAssetSelector selector,IGameMultimediaRefreshService? multimediaRefresh,IWindowThemeService theme)
    {
        InitializeComponent();this.game=game;type=SupportedTypes.Contains(initialType)?initialType:VisualAssetLogicalType.Cover;this.selector=selector;this.multimediaRefresh=multimediaRefresh;this.rankings=rankings.ToDictionary(value=>value.Key,value=>value.Value);Candidates=[];CandidateList.ItemsSource=Candidates;SearchNewImagesButton.IsEnabled=multimediaRefresh is not null;theme.Attach(this);LoadType();Loaded+=Window_Loaded;
    }
    public ObservableCollection<VisualCandidateChoice> Candidates{get;}public IReadOnlyCollection<VisualAssetPickerChange> Changes=>changes.Values;

    private void Type_Click(object sender,RoutedEventArgs e){if(sender is Button{Tag:string value}&&Enum.TryParse<VisualAssetLogicalType>(value,out var selected)&&SupportedTypes.Contains(selected)){type=selected;LoadType();}}
    private void LoadType()
    {
        previewCancellation?.Cancel();CancelPreviewLoads();var values=rankings.TryGetValue(type,out var found)?found:[];changes.TryGetValue(type,out var pending);var preferred=pending?.RestoreAutomatic==true?values.FirstOrDefault():null;var currentPath=pending?.LocalSourcePath??pending?.RemoteSelection?.AssetPath??preferred?.Candidate.LocalPath??CurrentPath(type);var applied=pending?.RemoteSelection??(!IsManual(type)&&pending?.RestoreAutomatic!=true?selector.GetAppliedSelection(game.Id,type):null);var display=VisualCandidateDisplayList.Build(type,values,currentPath,applied,preferred);
        loadingType=true;CandidateList.SelectedItem=null;Candidates.Clear();foreach(var value in display)Candidates.Add(new(value,game.Id,type));CandidateList.SelectedIndex=Candidates.Count>0?0:-1;loadingType=false;TitleText.Text="Multimedia del juego";CurrentTypeText.Text=TypeName(type);CandidateCountText.Text=$"{Candidates.Count(value=>!value.IsCurrent)} alternativa(s)"+(Candidates.Any(value=>value.IsCurrent)?" además de la actual":" disponibles");EmptyResults.Visibility=Candidates.Count==0?Visibility.Visible:Visibility.Collapsed;UpdateTypeButtons();previewCandidate=null;warmupCancellation=new();_=WarmCandidatesAsync(Candidates.ToArray(),warmupCancellation.Token);
        if((Candidates.FirstOrDefault(value=>value.IsCurrent)??Candidates.FirstOrDefault()) is{} current)Preview(current,current.IsCurrent?"✓ EN USO · "+current.Label:current.Label);else{PreviewImage.Source=null;PreviewPlaceholder.Visibility=Visibility.Visible;PreviewStatus.Text="Sin asset actual; se utilizará el fallback visual correspondiente.";}
    }
    private void CandidateList_SelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(loadingType||CandidateList.SelectedItem is not VisualCandidateChoice choice)return;Preview(choice);
    }
    private void Window_PreviewGotKeyboardFocus(object sender,KeyboardFocusChangedEventArgs e){if(e.NewFocus is ListBoxItem{DataContext:VisualCandidateChoice choice})Preview(choice);}
    private void CandidateCard_MouseEnter(object sender,MouseEventArgs e){if(sender is FrameworkElement{DataContext:VisualCandidateChoice choice})Preview(choice);}
    private async void CandidateList_PreviewMouseLeftButtonUp(object sender,MouseButtonEventArgs e)=>await ConfirmSelectedCandidateAsync();
    private async void CandidateList_PreviewKeyDown(object sender,KeyEventArgs e){if(e.Key is not (Key.Enter or Key.Space))return;e.Handled=true;await ConfirmSelectedCandidateAsync();}
    private async Task ConfirmSelectedCandidateAsync()
    {
        CancelDispose(ref previewCancellation);previewCancellation=new();var token=previewCancellation.Token;if(previewCandidate is not{} choice)return;if(choice.IsCurrent){Preview(choice,"✓ EN USO · Selección actual");return;}var selectedType=type;Preview(choice,"Preparando original…");
        try{var prepared=await selector.PrepareCandidateAsync(game.Id,selectedType,choice.Ranked,token);token.ThrowIfCancellationRequested();if(prepared is null){PreviewStatus.Text="No se pudo obtener el original; puedes elegir otra alternativa.";return;}if(selectedType!=type)return;changes[selectedType]=new(selectedType,RemoteSelection:prepared);LoadType();PreviewStatus.Text="✓ EN USO · "+choice.Label;}
        catch(OperationCanceledException){}
        catch(Exception ex){if(!token.IsCancellationRequested)PreviewStatus.Text="No se pudo obtener el original; puedes elegir otra alternativa. "+ex.Message;}
    }
    private void UploadLocal_Click(object sender,RoutedEventArgs e)
    {
        var dialog=new OpenFileDialog{Title=$"Subir {TypeName(type).ToLowerInvariant()} desde mi equipo",Filter="Imágenes|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|Todos los archivos|*.*",CheckFileExists=true};if(dialog.ShowDialog(this)!=true)return;if(!GameMultimediaSelectionService.TryValidateLocal(dialog.FileName,type,out var info,out var warning)){ThemedDialogWindow.Show("Imagen no válida",warning??"No se pudo validar la imagen.",owner:this);return;}if(!string.IsNullOrWhiteSpace(warning)&&!ThemedDialogWindow.Show("Proporción no recomendada",warning+"\n\n¿Quieres utilizarla igualmente?",true,this))return;changes[type]=new(type,LocalSourcePath:dialog.FileName);LoadType();PreviewStatus.Text=$"✓ EN USO · Archivo local · {info!.Width}x{info.Height} · {info.Format}"+(info.HasAlpha?" · transparencia":"");
    }
    private void RestoreAutomatic_Click(object sender,RoutedEventArgs e){changes[type]=new(type,RestoreAutomatic:true);LoadType();PreviewStatus.Text="Selección automática actual · se aplicará al guardar.";}
    private async void Window_Loaded(object sender,RoutedEventArgs e){Loaded-=Window_Loaded;ConsoleUiMotion.Show(this,null,false);await RefreshRankingsAsync();}
    private async void SearchNewImages_Click(object sender,RoutedEventArgs e){await RefreshRankingsAsync();}
    private async Task RefreshRankingsAsync()
    {
        if(multimediaRefresh is null||searchInProgress)return;CancelDispose(ref searchCancellation);searchCancellation=new();var token=searchCancellation.Token;searchInProgress=true;SearchNewImagesButton.IsEnabled=false;SearchStatus.Text="Buscando nuevas imágenes…";try{var result=await multimediaRefresh.RefreshAsync(game,ct:token);token.ThrowIfCancellationRequested();rankings.Clear();foreach(var value in result.Rankings)rankings[value.Key]=value.Value;VisualPreviewImageCache.QueueWarmup(game,result.Rankings,true);SearchStatus.Text=result.Message;LoadType();}catch(OperationCanceledException)when(token.IsCancellationRequested){}catch(Exception ex){SearchStatus.Text="No se pudo actualizar la multimedia: "+ex.Message;}finally{if(!token.IsCancellationRequested){searchInProgress=false;SearchNewImagesButton.IsEnabled=true;}}
    }
    private void Apply_Click(object sender,RoutedEventArgs e){DialogResult=true;}
    protected override void OnClosed(EventArgs e){CancelDispose(ref previewCancellation);CancelDispose(ref searchCancellation);CancelPreviewLoads();PreviewImage.Source=null;Candidates.Clear();base.OnClosed(e);}
    private async void Preview(VisualCandidateChoice choice,string? status=null)
    {
        CancelDispose(ref previewLoadCancellation);previewLoadCancellation=new();var token=previewLoadCancellation.Token;previewCandidate=choice;var request=++previewRequest;PreviewStatus.Text=status??choice.Label;if(VisualPreviewImageCache.TryGet(choice.CacheRequest) is{} cached){SetPreview(cached);return;}if(VisualPreviewImageCache.TryGet(choice.CacheRequest,VisualPreviewVariant.Thumbnail) is{} thumbnail)SetPreview(thumbnail);else{PreviewImage.Source=null;PreviewPlaceholder.Text="Cargando vista previa…";PreviewPlaceholder.Visibility=Visibility.Visible;}try{var image=await VisualPreviewImageCache.LoadAsync(choice.CacheRequest,VisualPreviewVariant.Preview,token);if(request!=previewRequest||!ReferenceEquals(previewCandidate,choice))return;if(image is not null)SetPreview(image);else if(PreviewImage.Source is null){PreviewPlaceholder.Text="Vista previa no disponible";PreviewPlaceholder.Visibility=Visibility.Visible;}}catch(OperationCanceledException)when(token.IsCancellationRequested){}
    }
    private async Task WarmCandidatesAsync(IReadOnlyList<VisualCandidateChoice> choices,CancellationToken token){var preload=VisualPreviewImageCache.PreloadAsync(choices.Select(value=>value.CacheRequest),token);try{foreach(var choice in choices){token.ThrowIfCancellationRequested();var image=VisualPreviewImageCache.TryGet(choice.CacheRequest,VisualPreviewVariant.Thumbnail)??await VisualPreviewImageCache.LoadAsync(choice.CacheRequest,VisualPreviewVariant.Thumbnail,token);if(image is not null)choice.ThumbnailImage=image;}await preload;}catch(OperationCanceledException)when(token.IsCancellationRequested){}catch{}finally{try{await preload;}catch{}}}
    private void CancelPreviewLoads(){previewRequest++;CancelDispose(ref previewLoadCancellation);CancelDispose(ref warmupCancellation);}
    private static void CancelDispose(ref CancellationTokenSource? source){var current=Interlocked.Exchange(ref source,null);if(current is null)return;current.Cancel();current.Dispose();}
    private void SetPreview(System.Windows.Media.ImageSource image){ConsoleUiMotion.SwapImage(PreviewImage,image,false);PreviewPlaceholder.Visibility=Visibility.Collapsed;}
    private void UpdateTypeButtons(){var primary=TryFindResource("Pc.DialogPrimary") as Style??(Style)FindResource("SynCore.Button.Primary");CoverTypeButton.Style=type==VisualAssetLogicalType.Cover?primary:(Style)FindResource("PickerTypeButton");BackgroundTypeButton.Style=type==VisualAssetLogicalType.FullscreenBackground?primary:(Style)FindResource("PickerTypeButton");LogoTypeButton.Style=type==VisualAssetLogicalType.Logo?primary:(Style)FindResource("PickerTypeButton");IconTypeButton.Style=type==VisualAssetLogicalType.Icon?primary:(Style)FindResource("PickerTypeButton");}
    private string? CurrentPath(VisualAssetLogicalType value)=>value switch{VisualAssetLogicalType.Cover=>game.CoverPath,VisualAssetLogicalType.FullscreenBackground=>game.FullscreenBackgroundPath??game.BackgroundPath,VisualAssetLogicalType.Logo=>game.LogoPath,VisualAssetLogicalType.Icon=>game.IconPath,_=>null};
    private bool IsManual(VisualAssetLogicalType value)=>game.UserEditedMetadataFields.Contains(GameMultimediaSelectionService.Field(value));
    private static string TypeName(VisualAssetLogicalType value)=>value switch{VisualAssetLogicalType.Cover=>"Portada",VisualAssetLogicalType.FullscreenBackground=>"Fondo",VisualAssetLogicalType.Logo=>"Logo",VisualAssetLogicalType.Icon=>"Icono",_=>value.ToString()};
}

public sealed class VisualCandidateChoice:INotifyPropertyChanged
{
    private System.Windows.Media.ImageSource? thumbnailImage;
    public VisualCandidateChoice(VisualCandidateDisplayEntry entry,Guid gameId,VisualAssetLogicalType type){Ranked=entry.Ranked;PreviewSource=entry.PreviewSource;IsCurrent=entry.IsCurrent;var value=entry.Ranked.Candidate;ThumbnailSource=entry.IsCurrent?entry.PreviewSource:!string.IsNullOrWhiteSpace(value.ThumbnailUrl)?value.ThumbnailUrl:value.LocalPath;CacheRequest=VisualPreviewImageCache.Request(gameId,type,Ranked,entry.IsCurrent?entry.AppliedPath:null,3);Label=$"{Provider(value.Provider)} · {value.SourceKind} · {value.Width}x{value.Height}";(CardWidth,CardHeight,ArtworkHeight)=type switch{VisualAssetLogicalType.Cover=>(210d,326d,280d),VisualAssetLogicalType.FullscreenBackground=>(330d,232d,186d),VisualAssetLogicalType.Logo=>(310d,194d,148d),_=>(230d,230d,184d)};}
    public RankedVisualCandidate Ranked{get;}public string? PreviewSource{get;}public string? ThumbnailSource{get;}internal VisualPreviewCacheRequest CacheRequest{get;}public string Label{get;}public bool IsCurrent{get;}public double CardWidth{get;}public double CardHeight{get;}public double ArtworkHeight{get;}public System.Windows.Media.ImageSource? ThumbnailImage{get=>thumbnailImage;set{thumbnailImage=value;PropertyChanged?.Invoke(this,new(nameof(ThumbnailImage)));}}public event PropertyChangedEventHandler? PropertyChanged;
    private static string Provider(string value)=>value.ToLowerInvariant() switch{"thegamesdb"=>"TheGamesDB","steamgriddb"=>"SteamGridDB","steam"=>"Steam","actual"=>"Actual",_=>value};
}
