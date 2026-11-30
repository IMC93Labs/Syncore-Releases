using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;

namespace SynCore.App;

public partial class ConsoleGameEditorOverlay:UserControl
{
    private static readonly VisualAssetLogicalType[] MediaTypes=[VisualAssetLogicalType.Cover,VisualAssetLogicalType.FullscreenBackground,VisualAssetLogicalType.Logo];
    private readonly Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> rankings=[];
    private readonly Dictionary<VisualAssetLogicalType,VisualAssetPickerChange> mediaChanges=[];
    private GameEditorModel? model;private ILibraryAssetService? assets;private IUnifiedVisualAssetSelector? selector;private IGameMultimediaRefreshService? multimediaRefresh;private Func<Game,GameInstallation,Task>? save;private string initialState="",keyboardOriginal="";private Action<string>? keyboardCommit;private bool uppercase=true,symbols,searching,saving;private VisualAssetLogicalType mediaType=VisualAssetLogicalType.Cover;private ConsoleVisualCandidateChoice? previewCandidate;private CancellationTokenSource? previewLoadCancellation,warmupCancellation,mediaSelectionCancellation,searchCancellation;private int editorTab,informationFocusIndex,multimediaFocusIndex,optionsFocusIndex,previewRequest;
    public ObservableCollection<ConsoleVisualCandidateChoice> Candidates{get;}=[];
    public event Action<Guid,bool>? Closed;
    public bool IsOpen=>Visibility==Visibility.Visible&&IsHitTestVisible;
    public bool IsKeyboardOpen=>KeyboardOverlay.Visibility==Visibility.Visible&&KeyboardOverlay.IsHitTestVisible;
    public bool IsNativeTextInputFocused=>IsKeyboardOpen&&KeyboardText.IsKeyboardFocusWithin;
    public bool IsMediaOpen=>MediaOverlay.Visibility==Visibility.Visible&&MediaOverlay.IsHitTestVisible;
    public bool IsDiscardOpen=>DiscardOverlay.Visibility==Visibility.Visible&&DiscardOverlay.IsHitTestVisible;
    public void NotifyKeyboardInput()=>ConsoleTabInputHint.Text="←  → / Tab · Pestaña   ↓ · Entrar";
    public void NotifyGamepadInput()=>ConsoleTabInputHint.Text="LB  RB · Cambiar pestaña";
    public void CompleteMotion(){ConsoleUiMotion.Complete(this,EditorPanel);ConsoleUiMotion.Complete(KeyboardOverlay,KeyboardPanel);ConsoleUiMotion.Complete(MediaOverlay,MediaPanel);ConsoleUiMotion.Complete(DiscardOverlay,DiscardPanel);}

    public ConsoleGameEditorOverlay(){InitializeComponent();MediaCandidates.ItemsSource=Candidates;KeepWholeRows();AllowMouseTyping();}

    public void Open(LibraryGameItem item,Guid deviceId,ILibraryAssetService assets,IUnifiedVisualAssetSelector selector,IGameMultimediaRefreshService multimediaRefresh,Func<Game,GameInstallation,Task> save)
    {
        this.assets=assets;this.selector=selector;this.multimediaRefresh=multimediaRefresh;this.save=save;SaveFolderButton.Visibility=Visibility.Collapsed;changeSaveFolder=null;var game=GameEditorWorkflow.Clone(item.Game);var installation=item.Installation is null?new GameInstallation{GameId=game.Id,DeviceId=deviceId}:GameEditorWorkflow.Clone(item.Installation);model=new(game,installation);model.SetAlternatives(selector.GetRankings(game.Id));rankings.Clear();foreach(var value in selector.GetRankings(game.Id))rankings[value.Key]=value.Value;mediaChanges.Clear();initialState=State();EditorSubtitle.Text=game.Name;ValidationMessage.Text="";SearchStatus.Text="";RefreshValues();informationFocusIndex=0;multimediaFocusIndex=0;optionsFocusIndex=0;lastMediaColumn=0;SearchImagesButton.Content=SearchImagesLabel;ShowEditorTab(0,false);ConsoleUiMotion.Show(this,EditorPanel,ReduceMotion);FocusRoot();
    }

    public bool HandlePhysicalKey(KeyEventArgs e)
    {
        if(!IsOpen)return false;
        if(IsKeyboardOpen)
        {
            if(e.Key==Key.Escape){CloseKeyboard(false);return true;}
            // Enter presses the highlighted key. It only accepts the text for someone who is typing it.
            if(e.Key==Key.Enter&&!Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)){if(IsNativeTextInputFocused||typedOnPhysicalKeyboard){CloseKeyboard(true);return true;}return false;}
            if(IsNativeTextInputFocused)return false;
            if(e.Key==Key.Back){typedOnPhysicalKeyboard=true;DeleteKeyboardText();return true;}if(e.Key==Key.Space){typedOnPhysicalKeyboard=true;InsertKeyboardText(" ");return true;}
            if(e.Key is>=Key.A and<=Key.Z){typedOnPhysicalKeyboard=true;var value=e.Key.ToString();InsertKeyboardText(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)?value:value.ToLowerInvariant());return true;}if(e.Key is>=Key.D0 and<=Key.D9){typedOnPhysicalKeyboard=true;InsertKeyboardText(((char)('0'+e.Key-Key.D0)).ToString());return true;}
        }
        if(saveFolderBrowser?.IsOpen==true&&!IsKeyboardOpen)return false;
        if(!IsKeyboardOpen&&!IsMediaOpen&&!IsDiscardOpen)
        {
            if(IsTabButton(Keyboard.FocusedElement))
            {
                if(e.Key==Key.Down){FocusRoot();return true;}
                var delta=e.Key switch{Key.Right or Key.Tab when !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)=>1,Key.Left=>-1,Key.Tab when Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)=>-1,_=>0};if(delta!=0){NotifyKeyboardInput();ShowEditorTab((editorTab+delta+3)%3,false);ActiveTabButton().Focus();return true;}
            }
            if(e.Key==Key.Up&&Keyboard.FocusedElement is Button first&&FocusRows()[0].Contains(first)){ActiveTabButton().Focus();return true;}
            if(editorTab==1&&Keyboard.FocusedElement is Button media&&Array.IndexOf(MediaButtons(),media)>=0&&e.Key is Key.Left or Key.Right){var buttons=MediaButtons();var index=Array.IndexOf(buttons,media);CurrentFocusIndex=Array.IndexOf(RootButtons(),buttons[Math.Clamp(index+(e.Key==Key.Right?1:-1),0,buttons.Length-1)]);FocusRoot();return true;}
        }
        return false;
    }

    public void HandleAction(ConsoleAction action)
    {
        if(!IsOpen)return;if(IsDiscardOpen){HandleDiscard(action);return;}if(IsKeyboardOpen){HandleKeyboard(action);return;}if(saveFolderBrowser?.IsOpen==true){saveFolderBrowser.HandleAction(action);return;}if(IsMediaOpen){HandleMedia(action);return;}
        if(action==ConsoleAction.Back){RequestCancel();return;}if(action is ConsoleAction.NextPage or ConsoleAction.PreviousPage){ShowEditorTab((editorTab+(action==ConsoleAction.NextPage?1:2))%3);return;}if(action==ConsoleAction.Accept){var buttons=RootButtons();Activate(Keyboard.FocusedElement as Button??buttons[Math.Clamp(CurrentFocusIndex,0,buttons.Length-1)]);return;}
        if(action is ConsoleAction.Up or ConsoleAction.Down or ConsoleAction.Left or ConsoleAction.Right)MoveRootFocus(action);
    }

    private int CurrentFocusIndex{get=>editorTab switch{1=>multimediaFocusIndex,2=>optionsFocusIndex,_=>informationFocusIndex};set{if(editorTab==1)multimediaFocusIndex=value;else if(editorTab==2)optionsFocusIndex=value;else informationFocusIndex=value;}}
    private Button[] RootButtons()=>editorTab switch{1=>[CoverButton,BackgroundButton,LogoButton,SearchImagesButton,CancelButton,SaveButton],2=>SaveFolderButton.Visibility==Visibility.Visible?[SaveFolderButton,FavoriteButton,AntiUacButton,CancelButton,SaveButton]:[FavoriteButton,AntiUacButton,CancelButton,SaveButton],_=>[NameButton,SortNameButton,ShortDescriptionButton,DescriptionButton,DeveloperButton,PublisherButton,CategoriesButton,GenresButton,PlatformsButton,ReleaseYearButton,CancelButton,SaveButton]};
    private Button[] MediaButtons()=>[CoverButton,BackgroundButton,LogoButton];
    private Button ActiveTabButton()=>editorTab switch{1=>MultimediaTabButton,2=>OptionsTabButton,_=>InformationTabButton};
    private bool IsTabButton(IInputElement? element)=>ReferenceEquals(element,InformationTabButton)||ReferenceEquals(element,MultimediaTabButton)||ReferenceEquals(element,OptionsTabButton);
    private static void Activate(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private void FocusRoot(){Dispatcher.BeginInvoke(()=>{var buttons=RootButtons();CurrentFocusIndex=Math.Clamp(CurrentFocusIndex,0,buttons.Length-1);buttons[CurrentFocusIndex].Focus();Reveal(buttons[CurrentFocusIndex]);},System.Windows.Threading.DispatcherPriority.Input);}
    private void Editor_GotKeyboardFocus(object sender,KeyboardFocusChangedEventArgs e){if(e.NewFocus is ListBoxItem{DataContext:ConsoleVisualCandidateChoice candidate}){PreviewCandidate(candidate);return;}if(e.NewFocus is not Button button)return;var index=Array.IndexOf(RootButtons(),button);if(index>=0)CurrentFocusIndex=index;var column=Array.IndexOf(MediaButtons(),button);if(column>=0)lastMediaColumn=column;}
    private void EditorTab_Click(object sender,RoutedEventArgs e){ShowEditorTab(ReferenceEquals(sender,MultimediaTabButton)?1:ReferenceEquals(sender,OptionsTabButton)?2:0,false);if(sender is Button button)button.Focus();}
    private void ShowEditorTab(int tab,bool focus=true){var previous=editorTab;editorTab=Math.Clamp(tab,0,2);EditorScroll.Visibility=editorTab==0?Visibility.Visible:Visibility.Collapsed;MultimediaScroll.Visibility=editorTab==1?Visibility.Visible:Visibility.Collapsed;OptionsScroll.Visibility=editorTab==2?Visibility.Visible:Visibility.Collapsed;InformationTabButton.Tag=(editorTab==0).ToString();MultimediaTabButton.Tag=(editorTab==1).ToString();OptionsTabButton.Tag=(editorTab==2).ToString();ConsoleUiMotion.Crossfade(EditorContent(),ReduceMotion,Math.Sign(editorTab-previous));if(focus)FocusRoot();}
    private FrameworkElement EditorContent()=>editorTab switch{1=>MultimediaScroll,2=>OptionsScroll,_=>EditorScroll};
    private bool ReduceMotion=>DataContext is ConsoleShellViewModel{ReducedAnimations:true};

    private void TextField_Click(object sender,RoutedEventArgs e)
    {
        if(model is null||sender is not Button button)return;switch(button.Name)
        {
            case nameof(NameButton):OpenKeyboard("Nombre del juego",model.Game.Name,value=>model.Game.Name=value);break;
            case nameof(SortNameButton):OpenKeyboard("Nombre de ordenación",model.Game.SortName??"",value=>model.Game.SortName=value);break;
            case nameof(ShortDescriptionButton):OpenKeyboard("Descripción breve",model.Game.ShortDescription??"",value=>model.Game.ShortDescription=value);break;
            case nameof(DescriptionButton):OpenKeyboard("Descripción",model.Game.Description??"",value=>model.Game.Description=value);break;
            case nameof(DeveloperButton):OpenKeyboard("Desarrollador",model.Game.Developer??"",value=>model.Game.Developer=value);break;
            case nameof(PublisherButton):OpenKeyboard("Editor",model.Game.Publisher??"",value=>model.Game.Publisher=value);break;
            case nameof(CategoriesButton):OpenKeyboard("Categorías separadas por comas",model.CategoriesText,value=>model.CategoriesText=value);break;
            case nameof(GenresButton):OpenKeyboard("Géneros separados por comas",model.GenresText,value=>model.GenresText=value);break;
            case nameof(PlatformsButton):OpenKeyboard("Plataformas separadas por comas",model.PlatformsText,value=>model.PlatformsText=value);break;
            case nameof(ReleaseYearButton):OpenKeyboard("Año de lanzamiento",model.ReleaseYearText,value=>model.ReleaseYearText=value);break;
        }
    }
    private Action? externalKeyboardClosed;
    public void OpenTextKeyboard(string title,string value,Action<string> commit,Action closed)
    { externalKeyboardClosed=closed;EditorPanel.Visibility=Visibility.Collapsed;Visibility=Visibility.Visible;IsHitTestVisible=true;Opacity=1;OpenKeyboard(title,value,commit); }
    private void OpenKeyboard(string title,string value,Action<string> commit){typedOnPhysicalKeyboard=false;keyboardOriginal=value;keyboardCommit=commit;KeyboardTitle.Text=title;KeyboardText.Text=value;KeyboardText.Select(value.Length,0);uppercase=true;symbols=false;BuildKeyboard();KeyboardKeys.SelectedIndex=0;ConsoleUiMotion.Show(KeyboardOverlay,KeyboardPanel,ReduceMotion);FocusKeyboard();}
    private void BuildKeyboard(){KeyboardKeys.ItemsSource=(symbols?"! ? . , : ; - _ @ # + = ( ) [ ] / \\ ' \" € % & *".Split(' ',StringSplitOptions.RemoveEmptyEntries):Enumerable.Range('A',26).Select(value=>uppercase?((char)value).ToString():char.ToLowerInvariant((char)value).ToString()).Concat(Enumerable.Range(0,10).Select(value=>value.ToString())).Concat(["ESPACIO","BORRAR","MAYÚS","SÍMBOLOS","ACEPTAR","CANCELAR"])).ToArray();}
    private void FocusKeyboard()=>Dispatcher.BeginInvoke(()=>{if(!IsKeyboardOpen)return;KeyboardKeys.Focus();var item=KeyboardKeys.ItemContainerGenerator.ContainerFromIndex(Math.Max(0,KeyboardKeys.SelectedIndex)) as ListBoxItem;item?.Focus();},System.Windows.Threading.DispatcherPriority.Input);
    private void KeyboardKeys_SelectionChanged(object sender,SelectionChangedEventArgs e){if(KeyboardKeys.SelectedItem is not null)Dispatcher.BeginInvoke(()=>KeyboardKeys.ScrollIntoView(KeyboardKeys.SelectedItem));}
    private void HandleKeyboard(ConsoleAction action)
    {
        if(action==ConsoleAction.Back){CloseKeyboard(false);return;}if(action==ConsoleAction.Accept){PressKeyboardKey(KeyboardKeys.SelectedItem?.ToString());return;}var count=KeyboardKeys.Items.Count;if(count==0)return;var index=Math.Max(0,KeyboardKeys.SelectedIndex);if(action==ConsoleAction.Left)index--;else if(action==ConsoleAction.Right)index++;else if(action==ConsoleAction.Up)index-=10;else if(action==ConsoleAction.Down)index+=10;else return;typedOnPhysicalKeyboard=false;KeyboardKeys.SelectedIndex=Math.Clamp(index,0,count-1);FocusKeyboard();
    }
    private void PressKeyboardKey(string? key){switch(key){case null:return;case "ESPACIO":InsertKeyboardText(" ");break;case "BORRAR":DeleteKeyboardText();break;case "MAYÚS":uppercase=!uppercase;BuildKeyboard();KeyboardKeys.SelectedIndex=0;break;case "SÍMBOLOS":symbols=!symbols;BuildKeyboard();KeyboardKeys.SelectedIndex=0;break;case "ACEPTAR":CloseKeyboard(true);break;case "CANCELAR":CloseKeyboard(false);break;default:InsertKeyboardText(key);break;}}
    private void InsertKeyboardText(string value)=>ApplyTextEdit(ConsoleTextEditing.Insert(KeyboardText.Text,KeyboardText.SelectionStart,KeyboardText.SelectionLength,value));
    private void DeleteKeyboardText()=>ApplyTextEdit(ConsoleTextEditing.DeletePrevious(KeyboardText.Text,KeyboardText.SelectionStart,KeyboardText.SelectionLength));
    private void ApplyTextEdit(ConsoleTextEditResult edit){KeyboardText.Text=edit.Text;KeyboardText.Select(edit.SelectionStart,edit.SelectionLength);}
    private void CloseKeyboard(bool accept){if(accept)keyboardCommit?.Invoke(KeyboardText.Text);else KeyboardText.Text=keyboardOriginal;keyboardCommit=null;if(externalKeyboardClosed is {} closed){externalKeyboardClosed=null;ConsoleUiMotion.Collapse(KeyboardOverlay,KeyboardPanel);Visibility=Visibility.Collapsed;IsHitTestVisible=false;EditorPanel.Visibility=Visibility.Visible;closed();return;}ConsoleUiMotion.Hide(KeyboardOverlay,KeyboardPanel,ReduceMotion);if(pickerKeyboardClosed is {} restorePicker){pickerKeyboardClosed=null;restorePicker();return;}RefreshValues();FocusRoot();}

    private void Favorite_Click(object sender,RoutedEventArgs e){if(model is null)return;model.Game.IsFavorite=!model.Game.IsFavorite;RefreshValues();}
    private void AntiUac_Click(object sender,RoutedEventArgs e){if(model is null)return;model.Installation.ForceAntiUac=!model.Installation.ForceAntiUac;RefreshValues();}
    private void Media_Click(object sender,RoutedEventArgs e){if(sender is Button{Tag:string tag}&&Enum.TryParse(tag,out VisualAssetLogicalType type))OpenMedia(type);}
    private void OpenMedia(VisualAssetLogicalType type){mediaType=MediaTypes.Contains(type)?type:VisualAssetLogicalType.Cover;LoadMediaType();ConsoleUiMotion.Show(MediaOverlay,MediaPanel,ReduceMotion);FocusMedia();}
    private void LoadMediaType()
    {
        CancelMediaLoads();var values=CandidatesFor(mediaType,rankings);mediaChanges.TryGetValue(mediaType,out var pending);var preferred=pending?.RestoreAutomatic==true?values.FirstOrDefault():null;var currentPath=pending?.RemoteSelection?.AssetPath??(preferred?.Candidate.LocalPath)??KnownPath(mediaType);var applied=pending?.RemoteSelection??(!IsManual(mediaType)&&pending?.RestoreAutomatic!=true?selector?.GetAppliedSelection(model?.Game.Id??Guid.Empty,mediaType):null);
        Candidates.Clear();foreach(var value in VisualCandidateDisplayList.Build(mediaType,values,currentPath,applied,preferred))Candidates.Add(new(value,model?.Game.Id??Guid.Empty,mediaType));MediaTitle.Text=TypeName(mediaType);MediaCandidates.SelectedIndex=Candidates.Count>0?0:-1;previewCandidate=null;warmupCancellation=new();_=WarmCandidatesAsync(Candidates.ToArray(),warmupCancellation.Token);var current=Candidates.FirstOrDefault(value=>value.IsCurrent)??Candidates.FirstOrDefault();if(current is not null)PreviewCandidate(current,current.IsCurrent?$"✓ EN USO · {current.Label}":current.Label);else ClearPreview("Sin alternativas disponibles");if(addGameFitLayout)ShowAddGameMediaPage(0);
    }
    internal static IReadOnlyList<RankedVisualCandidate> CandidatesFor(VisualAssetLogicalType type,IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> values)=>values.TryGetValue(type,out var candidates)?candidates.Where(value=>UnifiedVisualAssetScorer.Score(type,value.Candidate) is not null).Take(UnifiedVisualAssetScorer.CandidateLimit(type)).ToArray():[];
    private void FocusMedia()
    {
        if(!IsMediaOpen)return;
        if(MediaCandidates.Items.Count==0){AutomaticButton.Focus();return;}
        var index=Math.Max(0,MediaCandidates.SelectedIndex);MediaCandidates.ScrollIntoView(MediaCandidates.Items[index]);MediaCandidates.UpdateLayout();
        bool FocusCandidate(){if(!IsMediaOpen||MediaCandidates.SelectedIndex!=index)return false;if(MediaCandidates.ItemContainerGenerator.ContainerFromIndex(index) is not ListBoxItem item)return false;var focused=item.Focus();item.BringIntoView();return focused;}
        if(!FocusCandidate())Dispatcher.BeginInvoke(()=>FocusCandidate(),System.Windows.Threading.DispatcherPriority.Loaded);
        if(Candidates.ElementAtOrDefault(index) is{} choice)PreviewCandidate(choice);
    }
    private void MediaCandidates_SelectionChanged(object sender,SelectionChangedEventArgs e){if(MediaCandidates.SelectedItem is ConsoleVisualCandidateChoice choice)PreviewCandidate(choice);}
    private async void PreviewCandidate(ConsoleVisualCandidateChoice choice,string? status=null)
    {
        CancelDispose(ref previewLoadCancellation);previewLoadCancellation=new();var token=previewLoadCancellation.Token;previewCandidate=choice;var request=++previewRequest;var message=status??choice.Label+(mediaType==VisualAssetLogicalType.FullscreenBackground?$" · {Presentation(choice.Ranked.Candidate.AspectRatio)}":"");MediaStatus.Text=message;
        if(VisualPreviewImageCache.TryGet(choice.CacheRequest) is{} cached){SetPreview(cached);return;}if(VisualPreviewImageCache.TryGet(choice.CacheRequest,VisualPreviewVariant.Thumbnail) is{} thumbnail)SetPreview(thumbnail);else{MediaPreview.Source=null;MediaPreviewEmpty.Text="Cargando vista previa…";MediaPreviewEmpty.Visibility=Visibility.Visible;}try{var image=await VisualPreviewImageCache.LoadAsync(choice.CacheRequest,VisualPreviewVariant.Preview,token);if(request!=previewRequest||!ReferenceEquals(previewCandidate,choice))return;if(image is not null)SetPreview(image);else if(MediaPreview.Source is null){MediaPreviewEmpty.Text="Vista previa no disponible";MediaPreviewEmpty.Visibility=Visibility.Visible;}}catch(OperationCanceledException)when(token.IsCancellationRequested){}
    }
    private async Task WarmCandidatesAsync(IReadOnlyList<ConsoleVisualCandidateChoice> choices,CancellationToken token){var preload=VisualPreviewImageCache.PreloadAsync(choices.Select(value=>value.CacheRequest),token);try{foreach(var choice in choices){token.ThrowIfCancellationRequested();var image=VisualPreviewImageCache.TryGet(choice.CacheRequest,VisualPreviewVariant.Thumbnail)??await VisualPreviewImageCache.LoadAsync(choice.CacheRequest,VisualPreviewVariant.Thumbnail,token);if(image is not null)choice.ThumbnailImage=image;}await preload;}catch(OperationCanceledException)when(token.IsCancellationRequested){}catch{}finally{try{await preload;}catch{}}}
    private void SetPreview(System.Windows.Media.ImageSource image){ConsoleUiMotion.SwapImage(MediaPreview,image,ReduceMotion);MediaPreviewEmpty.Visibility=Visibility.Collapsed;}
    private void ClearPreview(string status){previewRequest++;previewCandidate=null;MediaPreview.Source=null;MediaPreviewEmpty.Text=status;MediaPreviewEmpty.Visibility=Visibility.Visible;MediaStatus.Text=status;}
    private async Task SelectMediaAsync(){if(model is null||selector is null||previewCandidate is not{} choice)return;if(choice.IsCurrent){CancelMediaLoads();ConsoleUiMotion.Hide(MediaOverlay,MediaPanel,ReduceMotion);FocusRoot();return;}CancelDispose(ref mediaSelectionCancellation);mediaSelectionCancellation=new();var token=mediaSelectionCancellation.Token;MediaStatus.Text="Preparando original…";try{var prepared=await selector.PrepareCandidateAsync(model.Game.Id,mediaType,choice.Ranked,token);if(prepared is null){MediaStatus.Text="No se pudo obtener el original; elige otra alternativa.";return;}mediaChanges[mediaType]=new(mediaType,RemoteSelection:prepared);SetMediaPreview(mediaType,prepared.AssetPath);CancelMediaLoads();ConsoleUiMotion.Hide(MediaOverlay,MediaPanel,ReduceMotion);RefreshValues();FocusRoot();}catch(OperationCanceledException)when(token.IsCancellationRequested){}}
    private void Automatic_Click(object sender,RoutedEventArgs e){mediaChanges[mediaType]=new(mediaType,RestoreAutomatic:true);LoadMediaType();RefreshValues();FocusMedia();}
    private void HandleMedia(ConsoleAction action)
    {
        if(action==ConsoleAction.Back){CancelMediaLoads();ConsoleUiMotion.Hide(MediaOverlay,MediaPanel,ReduceMotion);FocusRoot();return;}if(action==ConsoleAction.Accept){if(ReferenceEquals(Keyboard.FocusedElement,AutomaticButton))Activate(AutomaticButton);else _=SelectMediaAsync();return;}if(action is ConsoleAction.NextPage or ConsoleAction.PreviousPage){var index=Array.IndexOf(MediaTypes,mediaType);OpenMedia(MediaTypes[(index+(action==ConsoleAction.NextPage?1:MediaTypes.Length-1))%MediaTypes.Length]);return;}
        if(action is not (ConsoleAction.Left or ConsoleAction.Right or ConsoleAction.Up or ConsoleAction.Down))return;if(ReferenceEquals(Keyboard.FocusedElement,AutomaticButton)){if(action==ConsoleAction.Down)FocusMedia();return;}var count=MediaCandidates.Items.Count;if(count==0){AutomaticButton.Focus();return;}var direction=action is ConsoleAction.Right or ConsoleAction.Down?1:-1;if(addGameFitLayout&&Candidates.Count>0){ShowAddGameMediaPage((addGameMediaIndex+direction+Candidates.Count)%Candidates.Count);FocusMedia();return;}var selectedIndex=Math.Max(0,MediaCandidates.SelectedIndex);if(direction<0&&selectedIndex==0){AutomaticButton.Focus();return;}MediaCandidates.SelectedIndex=Math.Clamp(selectedIndex+direction,0,count-1);if(Candidates.ElementAtOrDefault(MediaCandidates.SelectedIndex) is{} choice)PreviewCandidate(choice);FocusMedia();
    }

    private async void SearchImages_Click(object sender,RoutedEventArgs e)
    {
        if(model is null||multimediaRefresh is null||selector is null||searching)return;CancelDispose(ref searchCancellation);searchCancellation=new();var token=searchCancellation.Token;searching=true;SearchImagesButton.Content="Buscando…";SearchStatus.Text="Buscando nuevas imágenes…";var draft=GameEditorWorkflow.Clone(model.Game);var temporaryId=Guid.NewGuid();draft.Id=temporaryId;
        try{var result=await multimediaRefresh.RefreshAsync(draft,ct:token);token.ThrowIfCancellationRequested();rankings.Clear();foreach(var value in result.Rankings)rankings[value.Key]=value.Value;VisualPreviewImageCache.QueueWarmup(model.Game,result.Rankings,true);model.SetAlternatives(result.Rankings);SearchStatus.Text=result.Message;RefreshValues();OpenMedia(VisualAssetLogicalType.Cover);}
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        catch(Exception ex){SearchStatus.Text="No se pudo actualizar la multimedia: "+ex.Message;}
        finally{selector.CleanupUncommitted(temporaryId);if(!token.IsCancellationRequested){searching=false;SearchImagesButton.Content=SearchImagesLabel;}}
    }

    private async void Save_Click(object sender,RoutedEventArgs e)
    {
        if(model is null||selector is null||assets is null||save is null||saving)return;var validation=GameEditorWorkflow.ValidateAndPrepare(model);if(!validation.Success){ValidationMessage.Text=validation.Message;return;}saving=true;SaveButton.IsEnabled=false;ValidationMessage.Text="Guardando…";
        try{await GameMultimediaSelectionService.ApplyAsync(model.Game,mediaChanges.Values,selector,assets);await save(model.Game,model.Installation);var id=model.Game.Id;CloseEditor(true);Closed?.Invoke(id,true);}
        catch(Exception ex){ValidationMessage.Text="No se pudieron guardar los cambios: "+ex.Message;}
        finally{saving=false;SaveButton.IsEnabled=true;}
    }
    private void Cancel_Click(object sender,RoutedEventArgs e)=>RequestCancel();
    private void RequestCancel(){if(HasChanges()){ConsoleUiMotion.Show(DiscardOverlay,DiscardPanel,ReduceMotion);KeepEditingButton.Focus();}else CloseCancelled();}
    private void KeepEditing_Click(object sender,RoutedEventArgs e){ConsoleUiMotion.Hide(DiscardOverlay,DiscardPanel,ReduceMotion);FocusRoot();}
    private void Discard_Click(object sender,RoutedEventArgs e)=>CloseCancelled();
    private void HandleDiscard(ConsoleAction action){if(action==ConsoleAction.Back){KeepEditingButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));return;}if(action==ConsoleAction.Accept){Activate(Keyboard.FocusedElement as Button??KeepEditingButton);return;}if(action is ConsoleAction.Left or ConsoleAction.Right or ConsoleAction.Up or ConsoleAction.Down)(ReferenceEquals(Keyboard.FocusedElement,KeepEditingButton)?DiscardButton:KeepEditingButton).Focus();}
    private void CloseCancelled(){var id=model?.Game.Id??Guid.Empty;CloseEditor(false);Closed?.Invoke(id,false);}
    private void CloseEditor(bool saved){CancelDispose(ref searchCancellation);searching=false;CancelMediaLoads();ConsoleUiMotion.Collapse(KeyboardOverlay,KeyboardPanel);ConsoleUiMotion.Collapse(MediaOverlay,MediaPanel);ConsoleUiMotion.Collapse(DiscardOverlay,DiscardPanel);ConsoleUiMotion.Hide(this,EditorPanel,ReduceMotion,()=>{Candidates.Clear();rankings.Clear();mediaChanges.Clear();model=null;MediaPreview.Source=null;});}
    internal void ReleaseResources(){saveFolderCompletion?.TrySetResult(null);saveFolderBrowser?.Dispose();pickerKeyboardClosed=null;CancelDispose(ref searchCancellation);searching=false;CancelMediaLoads();Candidates.Clear();rankings.Clear();mediaChanges.Clear();previewCandidate=null;model=null;MediaPreview.Source=null;CoverPreview.Source=null;BackgroundPreview.Source=null;LogoPreview.Source=null;}
    private void CancelMediaLoads(){previewRequest++;CancelDispose(ref previewLoadCancellation);CancelDispose(ref warmupCancellation);CancelDispose(ref mediaSelectionCancellation);}
    private static void CancelDispose(ref CancellationTokenSource? source){var current=Interlocked.Exchange(ref source,null);if(current is null)return;current.Cancel();current.Dispose();}
    private bool HasChanges()=>model is not null&&(mediaChanges.Count>0||!string.Equals(initialState,State(),StringComparison.Ordinal));
    private string State()=>model is null?"":JsonSerializer.Serialize(new{model.Game.Name,model.Game.SortName,model.Game.ShortDescription,model.Game.Description,model.Game.Developer,model.Game.Publisher,model.Game.IsFavorite,model.Game.Categories,model.Game.Genres,model.Game.Platforms,model.Game.ReleaseDate,model.CategoriesText,model.GenresText,model.PlatformsText,model.ReleaseYearText,model.Installation.ForceAntiUac});
    private void RefreshValues(){if(model is null)return;NameValue.Text=model.Game.Name;SortNameValue.Text=model.Game.SortName;ShortDescriptionValue.Text=model.Game.ShortDescription;DescriptionValue.Text=model.Game.Description;DeveloperValue.Text=model.Game.Developer;PublisherValue.Text=model.Game.Publisher;CategoriesValue.Text=model.CategoriesText;GenresValue.Text=model.GenresText;PlatformsValue.Text=model.PlatformsText;ReleaseYearValue.Text=model.ReleaseYearText;FavoriteValue.Text=model.Game.IsFavorite?"Sí":"No";AntiUacValue.Text=model.Installation.ForceAntiUac?"Sí":"No";CoverPreview.Source=PendingImage(VisualAssetLogicalType.Cover)??KnownImage(VisualAssetLogicalType.Cover);BackgroundPreview.Source=PendingImage(VisualAssetLogicalType.FullscreenBackground)??KnownImage(VisualAssetLogicalType.FullscreenBackground);LogoPreview.Source=PendingImage(VisualAssetLogicalType.Logo)??KnownImage(VisualAssetLogicalType.Logo);CoverStatus.Text=Status(VisualAssetLogicalType.Cover);BackgroundStatus.Text=Status(VisualAssetLogicalType.FullscreenBackground);LogoStatus.Text=Status(VisualAssetLogicalType.Logo);}
    private BitmapImage? KnownImage(VisualAssetLogicalType type)=>LoadImage(KnownPath(type));
    private string? KnownPath(VisualAssetLogicalType type)
    {
        var path=CurrentPath(type);if(!string.IsNullOrWhiteSpace(path)&&File.Exists(path))return path;
        if(!IsManual(type)&&model is not null&&selector?.GetAppliedSelection(model.Game.Id,type) is{} applied&&File.Exists(applied.AssetPath))return applied.AssetPath;
        return path;
    }    private BitmapImage? PendingImage(VisualAssetLogicalType type){if(!mediaChanges.TryGetValue(type,out var change))return null;if(change.RemoteSelection is not null)return LoadImage(change.RemoteSelection.AssetPath);if(change.RestoreAutomatic&&CandidatesFor(type,rankings).FirstOrDefault() is{} winner)return LoadImage(winner.Candidate.ThumbnailUrl??winner.Candidate.LocalPath);return null;}
    private string Status(VisualAssetLogicalType type)=>mediaChanges.TryGetValue(type,out var change)?change.RestoreAutomatic?"Automático al guardar":"Selección manual preparada":$"{(File.Exists(KnownPath(type))?"Actual guardado · ":"")}{(rankings.TryGetValue(type,out var values)?values.Count:0)} alternativa(s)";
    private void SetMediaStatus(VisualAssetLogicalType type,string value){if(type==VisualAssetLogicalType.Cover)CoverStatus.Text=value;else if(type==VisualAssetLogicalType.FullscreenBackground)BackgroundStatus.Text=value;else LogoStatus.Text=value;}
    private void SetMediaPreview(VisualAssetLogicalType type,string path){var image=LoadImage(path);if(type==VisualAssetLogicalType.Cover)CoverPreview.Source=image;else if(type==VisualAssetLogicalType.FullscreenBackground)BackgroundPreview.Source=image;else LogoPreview.Source=image;}
    private string? CurrentPath(VisualAssetLogicalType type)=>type switch{VisualAssetLogicalType.Cover=>model?.Game.CoverPath,VisualAssetLogicalType.FullscreenBackground=>model?.Game.FullscreenBackgroundPath??model?.Game.BackgroundPath,_=>model?.Game.LogoPath};
    private bool IsManual(VisualAssetLogicalType type)=>model?.Game.UserEditedMetadataFields.Contains(type switch{VisualAssetLogicalType.Cover=>nameof(Game.CoverPath),VisualAssetLogicalType.FullscreenBackground=>nameof(Game.BackgroundPath),_=>nameof(Game.LogoPath)})==true;
    private static BitmapImage? LoadImage(string? value)=>new FileImageSourceConverter().Convert(value!,typeof(BitmapImage),null!,System.Globalization.CultureInfo.InvariantCulture) as BitmapImage;
    private static string TypeName(VisualAssetLogicalType type)=>type switch{VisualAssetLogicalType.Cover=>"Portada",VisualAssetLogicalType.FullscreenBackground=>"Fondo",_=>"Logo"};
    private static string Presentation(double ratio)=>Math.Abs(ratio-16d/9d)<.22?"FullscreenCover":"AmbientFit";
}

public sealed class ConsoleVisualCandidateChoice:INotifyPropertyChanged
{
    private System.Windows.Media.ImageSource? thumbnailImage;
    public ConsoleVisualCandidateChoice(VisualCandidateDisplayEntry entry,Guid gameId,VisualAssetLogicalType type){Ranked=entry.Ranked;PreviewSource=entry.PreviewSource;ThumbnailSource=entry.PreviewSource;IsCurrent=entry.IsCurrent;CacheRequest=VisualPreviewImageCache.Request(gameId,type,Ranked,entry.IsCurrent?entry.AppliedPath:null,3);var value=entry.Ranked.Candidate;Label=$"{Provider(value.Provider)} · {value.SourceKind} · {value.Width}x{value.Height}";}
    public RankedVisualCandidate Ranked{get;}public string? PreviewSource{get;}public string? ThumbnailSource{get;}internal VisualPreviewCacheRequest CacheRequest{get;}public string Label{get;}public bool IsCurrent{get;}public System.Windows.Media.ImageSource? ThumbnailImage{get=>thumbnailImage;set{thumbnailImage=value;PropertyChanged?.Invoke(this,new(nameof(ThumbnailImage)));}}public event PropertyChangedEventHandler? PropertyChanged;
    private static string Provider(string value)=>value.ToLowerInvariant() switch{"thegamesdb"=>"TheGamesDB","steamgriddb"=>"SteamGridDB","steam"=>"Steam","actual"=>"Actual",_=>value};
}
