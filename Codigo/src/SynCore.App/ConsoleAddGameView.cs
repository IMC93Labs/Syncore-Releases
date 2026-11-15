using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;

namespace SynCore.App;
internal sealed partial class ConsoleAddGameView:Grid,IDisposable
{
    private static readonly System.Net.Http.HttpClient MetadataHttp=new();
    private readonly IConsoleAddGameLibrary source;private readonly AppPaths paths;private readonly GameMetadataAssistant assistant;
    private readonly ILibraryAssetService? assets;private readonly IUnifiedVisualAssetSelector? selector;private readonly IGameMultimediaRefreshService? multimedia;
    private readonly ConsoleFileBrowserView browser;
    private readonly Grid review=new();private readonly TextBlock heading=new(){Foreground=Brushes.White,FontSize=32,FontWeight=FontWeights.Bold};
    private readonly TextBlock message=new(){Foreground=Brushes.LightGray,FontSize=19,MaxHeight=145,TextWrapping=TextWrapping.Wrap};
    private readonly ConsoleCommandBar controlHint=new();
    private readonly StackPanel buttons=new();private readonly System.Windows.Controls.Primitives.UniformGrid actionRows=new(){Columns=2};private readonly Image artwork=new(){Width=230,Height=330,Stretch=Stretch.Uniform};
    private readonly ListBox candidates=new(){FontSize=20,DisplayMemberPath="SuggestedName",Height=62};
    private readonly List<Button> actions=[];private int focus,wizardPage;private bool candidateNavigation,busy,saving,searchingMetadata,final,choosingMetadata,closed;private string? savePath;private GameCandidate? analysis,chosen;
    private Game? game;private GameInstallation? installation;private AddGameDraftMultimediaSession? draftMedia;private CancellationTokenSource cancellation=new();
    private Action<string>? folderSelected;
    internal event Action? Closed;internal event Action<Guid>? Added;
    internal event Action<string,string,Action<string>,Action>? KeyboardRequested;
    internal event Action<LibraryGameItem,Func<Game,GameInstallation,Task>>? EditRequested;
    internal bool IsOpen=>Visibility==Visibility.Visible;
    internal bool ReducedMotion {get=>browser.ReducedMotion;set=>browser.ReducedMotion=value;}
    internal ConsoleAddGameView(MainViewModel source,AppPaths paths,IEnumerable<IGameMetadataProvider> providers,ILibraryAssetService? assets,IUnifiedVisualAssetSelector? selector,IGameMultimediaRefreshService? multimedia)
        :this(new ConsoleAddGameLibrary(source),paths,providers,assets,selector,multimedia){}
    internal ConsoleAddGameView(IConsoleAddGameLibrary source,AppPaths paths,IEnumerable<IGameMetadataProvider> providers,ILibraryAssetService? assets,IUnifiedVisualAssetSelector? selector,IGameMultimediaRefreshService? multimedia,GameMetadataAssistant? metadataAssistant=null)
    {
        this.source=source;this.paths=paths;this.assets=assets;this.selector=selector;this.multimedia=multimedia;assistant=metadataAssistant??new(providers,new SteamInstallationIdentityResolver(),new SteamIdentityCorrectionStore(paths),wikidataResolver:new WikidataGameIdentityResolver(MetadataHttp,paths));
        Background=new SolidColorBrush(Color.FromRgb(7,16,23));Visibility=Visibility.Collapsed;Focusable=true;
        var content=new Grid{Width=1600,Height=900,Margin=new(0),Background=Background};
        var inset=new Grid{Margin=new(36)};inset.RowDefinitions.Add(new(){Height=GridLength.Auto});inset.RowDefinitions.Add(new(){Height=new(1,GridUnitType.Star)});inset.RowDefinitions.Add(new(){Height=GridLength.Auto});content.Children.Add(inset);
        inset.Children.Add(heading);buttons.Margin=new(0,14,0,8);SetRow(buttons,1);inset.Children.Add(buttons);
        var footer=new StackPanel();footer.Children.Add(message);footer.Children.Add(controlHint);SetRow(footer,2);inset.Children.Add(footer);
        review.Children.Add(new Viewbox{Stretch=Stretch.Uniform,Child=content});Children.Add(review);
        InitializeCandidateRow();InitializeMediaGallery();candidates.PreviewMouseLeftButtonDown+=(_,_)=>candidateNavigation=true;
        browser=new(paths.ConfigDirectory);browser.SelectedPath+=BrowserSelected;browser.Cancelled+=()=>{var selectingFolder=folderSelected is not null;folderSelected=null;browser.Close();if(!selectingFolder)Close();else if(wizardPage==2)ShowSavePage();else ShowReview();};browser.KeyboardRequested+=(a,b,c,d)=>KeyboardRequested?.Invoke(a,b,c,d);Children.Add(browser);
    }
    internal async Task OpenAsync(){if(busy)return;closed=false;cancellation.Dispose();cancellation=new();Visibility=Visibility.Visible;review.Visibility=Visibility.Collapsed;await browser.OpenAsync();}
    private async void BrowserSelected(string path)
    {
        if(!IsOpen||closed)return;
        if(folderSelected is{} callback){folderSelected=null;browser.Close();callback(path);if(wizardPage==2)ShowSavePage();else ShowReview();return;}
        if(busy)return;cancellation.Cancel();cancellation.Dispose();cancellation=new();var token=cancellation.Token;browser.Close();review.Visibility=Visibility.Visible;busy=true;message.Text="Analizando el ejecutable…";heading.Text="VERIFICANDO ARCHIVO";
        try
        {
            previewCancellation?.Cancel();previewRequested=null;await previewTask;
            analysis=await Task.Run(()=>source.InspectManualAsync(path));if(closed||token.IsCancellationRequested)return;
            if(analysis.IsIgnored||analysis.Warnings.Any(x=>x.Contains("Windows",StringComparison.OrdinalIgnoreCase)))throw new InvalidOperationException(string.Join("\n",analysis.Warnings));
            draftMedia?.Cleanup();draftMedia=null;chosen=null;savePath=null;
            var draft=source.CreateDraft(analysis);game=draft.Game;installation=draft.Installation;
            if(assets is not null&&selector is not null&&multimedia is not null)draftMedia=new(game,multimedia,selector,assets,paths);
            busy=false;await SearchMetadataAsync(analysis.SuggestedName);
        }
        catch(Exception e)when(e is not OutOfMemoryException){if(!closed){message.Text="No se pudo seleccionar el archivo: "+e.Message;ShowError();}}
        finally{busy=false;}
    }
    private void ResetButtons(){actions.Clear();actionRows.Children.Clear();buttons.Children.Clear();focus=0;actionRows.Columns=wizardPage==0?4:2;RefreshCommandHints();}
    private void RefreshCommandHints()
    {
        var commands=new List<(ConsoleAction,string)>{(ConsoleAction.Accept,"Elegir / continuar"),(ConsoleAction.Back,"Volver"),(ConsoleAction.None,"Mover")};
        if(wizardPage==0){commands.Add((ConsoleAction.PreviousPage,"Coincidencias"));commands.Add((ConsoleAction.Copies,"Buscar juego"));}controlHint.SetContextHints(commands.ToArray());
    }
    private Button Action(string text,Action action,bool inline=false)
    {
        var b=new Button{Content=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,MaxHeight=46},ToolTip=text,HorizontalContentAlignment=HorizontalAlignment.Left,FontSize=22,Padding=new(14,6,14,6),Margin=new(4),Height=60,Foreground=Brushes.White,Background=new SolidColorBrush(Color.FromRgb(18,34,41)),BorderBrush=new SolidColorBrush(Color.FromRgb(40,65,70)),BorderThickness=new(2)};
        b.GotKeyboardFocus+=(_,_)=>{focus=actions.IndexOf(b);candidateNavigation=false;b.BorderBrush=new SolidColorBrush(Color.FromRgb(187,250,24));b.Background=new SolidColorBrush(Color.FromRgb(40,65,42));};b.LostKeyboardFocus+=(_,_)=>{b.BorderBrush=new SolidColorBrush(Color.FromRgb(40,65,70));b.Background=new SolidColorBrush(Color.FromRgb(18,34,41));};b.Click+=(_,_)=>{if(!busy)action();};actions.Add(b);if(!inline){if(!buttons.Children.Contains(actionRows))buttons.Children.Add(actionRows);actionRows.Children.Add(b);}return b;
    }
    private void FocusAction(){candidateNavigation=false;if(actions.Count>0){focus=Math.Clamp(focus,0,actions.Count-1);var target=actions[focus];target.Focus();
        Dispatcher.BeginInvoke(()=>{if(!closed&&!candidateNavigation&&actions.ElementAtOrDefault(focus)==target&&gallery.Visibility!=Visibility.Visible&&!browser.IsOpen)target.Focus();},System.Windows.Threading.DispatcherPriority.Loaded);}}
    private void ShowError(){busy=false;ResetButtons();Action("Elegir otro archivo",()=>_=OpenBrowserAsync(false));Action("Cancelar",Close);FocusAction();}
    private async Task OpenBrowserAsync(bool folder){if(!folder){searchingMetadata=false;choosingMetadata=false;cancellation.Cancel();previewCancellation?.Cancel();previewRequested=null;}review.Visibility=Visibility.Collapsed;await browser.OpenAsync(folder);}
    private void ShowReview()
    {
        if(game is null||installation is null)return;searchingMetadata=false;cancellation.Cancel();wizardPage=1;final=false;choosingMetadata=false;review.Visibility=Visibility.Visible;ResetButtons();heading.Text="PASO 2 DE 4 · FICHA Y MULTIMEDIA";
        message.Text=game.Name+" · Selecciona una imagen para cambiarla. No se guarda nada hasta la confirmación final.";
        artwork.Source=null;
        AddMediaCards();var next=actions.Count;
        Action("Siguiente · Carpeta de partidas",ShowSavePage);
        Action("Nombre: "+game.Name,()=>KeyboardRequested?.Invoke("Nombre del juego",game.Name,text=>{if(!string.IsNullOrWhiteSpace(text)){game.Name=text.Trim();game.SortName=game.Name;game.UserEditedMetadataFields.Add(nameof(Game.Name));}ShowReview();},FocusAction));
        Action("Argumentos: "+(installation.Arguments??"Sin argumentos"),()=>KeyboardRequested?.Invoke("Argumentos de lanzamiento",installation.Arguments??"",text=>{installation.Arguments=text;ShowReview();},FocusAction));
        Action("Carpeta de trabajo: "+(installation.WorkingDirectory??"Automática"),()=>{folderSelected=path=>installation.WorkingDirectory=path;_=OpenBrowserAsync(true);});
        if(assets is not null&&selector is not null&&multimedia is not null)Action("Más información y opciones",()=>EditRequested?.Invoke(new LibraryGameItem(game,installation),(g,i)=>{game=g;installation=i;if(assets is not null&&selector is not null&&multimedia is not null)draftMedia=new(game,multimedia,selector,assets,paths);return Task.CompletedTask;}));
        Action("Volver · Identificación",()=>_=SearchMetadataAsync(game.Name));Action("Cancelar",Close);focus=next;FocusAction();
    }
    private void ShowSavePage()
    {
        if(game is null)return;wizardPage=2;final=false;choosingMetadata=false;review.Visibility=Visibility.Visible;ResetButtons();heading.Text="PASO 3 DE 4 · PARTIDAS (OPCIONAL)";
        message.Text="Si conoces dónde guarda el juego, selecciona esa carpeta. Si no, puedes añadirlo ahora y configurar la protección más adelante.";
        Action("Elegir carpeta de partidas"+(savePath is null?"":" · "+savePath),()=>{folderSelected=path=>savePath=path;_=OpenBrowserAsync(true);});
        if(savePath is not null)Action("Continuar con esta carpeta",ShowSummary);
        Action("No conozco la ruta · Añadir sin asociar partidas",()=>{savePath=null;ShowSummary();});
        Action("Volver · Ficha y multimedia",ShowReview);Action("Cancelar",Close);FocusAction();
    }
    internal void ReturnFromEditor(){ShowReview();}
    private async Task SearchMetadataAsync(string query)
    {
        if(analysis is null||game is null||busy)return;
        cancellation.Cancel();cancellation.Dispose();cancellation=new();var token=cancellation.Token;searchingMetadata=true;
        review.Visibility=Visibility.Visible;wizardPage=0;candidateNavigation=false;choosingMetadata=true;ResetButtons();heading.Text="PASO 1 DE 4 · IDENTIFICACIÓN E IMÁGENES";
        var initial=assistant.BuildLocalCandidates(analysis).Where(x=>!x.IsNone).ToArray();SetCandidates(initial,null);AddMediaCards();buttons.Children.Add(candidateHeading);buttons.Children.Add(candidates);
        Action("Siguiente",()=>{if(candidates.SelectedItem is GameCandidate value)_=ApplyMetadataAsync(value);});
        Action("Usar identificación local",()=>_=ContinueLocalAsync());Action("Elegir otro ejecutable",()=>_=OpenBrowserAsync(false));Action("Cancelar",Close);
        message.Text="Buscando por nombre… Puedes navegar o continuar con la identificación local.";
        focus=0;FocusAction();if(initial.Length>0)BeginCandidatePreview();
        void Publish(GameCandidateSearchResult result)
        {
            if(closed||token.IsCancellationRequested||!choosingMetadata||!searchingMetadata)return;
            var selected=candidates.SelectedItem as GameCandidate;
            var values=result.Candidates.Where(x=>!x.IsNone).ToArray();SetCandidates(values,selected);
            message.Text=$"{values.Length} coincidencias · Puedes navegar sin esperar al scraper";
            if(!ReferenceEquals(selected,candidates.SelectedItem))BeginCandidatePreview();
        }
        try
        {
            var result=await assistant.SearchWithContextAsync(query,analysis,new Progress<GameCandidateSearchResult>(Publish),token);
            if(closed||token.IsCancellationRequested)return;
            Publish(result);message.Text="Elige una coincidencia. Se conservarán los datos locales si no hay una edición correcta.";
        }
        catch(OperationCanceledException){}
        catch(Exception e)when(e is not OutOfMemoryException){if(!closed&&!token.IsCancellationRequested)message.Text="Búsqueda no disponible; puedes continuar localmente: "+e.Message;}
        finally{if(!token.IsCancellationRequested)searchingMetadata=false;}
    }
    private async Task ApplyMetadataAsync(GameCandidate value)
    {
        if(game is null||busy)return;
        if(!ReferenceEquals(previewRequested,value))BeginCandidatePreview(value);
        searchingMetadata=false;cancellation.Cancel();busy=true;message.Text="Preparando la ficha seleccionada… Puedes volver sin guardar";
        try{await previewTask;if(!closed&&ReferenceEquals(chosen,value))ShowReview();else if(!closed)message.Text="No se pudo preparar esta coincidencia; elige otra o continúa localmente.";}
        finally{busy=false;}
    }
    private async Task ContinueLocalAsync()
    {
        if(game is null||analysis is null||busy)return;
        var local=assistant.BuildLocalCandidates(analysis).First(x=>!x.IsNone);await ApplyMetadataAsync(local);
    }
    private void ShowSummary()
    {
        if(game is null||installation is null)return;wizardPage=3;final=true;choosingMetadata=false;ResetButtons();heading.Text="PASO 4 DE 4 · CONFIRMAR JUEGO";
        message.Text=$"{game.Name}\n{installation.LaunchPath}\nArgumentos: {installation.Arguments??"—"}\nPartidas: {savePath??"Sin asociar"}\nSe reutilizan la biblioteca y las protecciones actuales. No se ejecutará el juego.";
        Action("Confirmar y añadir a la biblioteca",()=>_=CommitAsync());Action("Volver · Carpeta de partidas",ShowSavePage);Action("Cancelar",Close);FocusAction();
    }
    private async Task CommitAsync()
    {
        if(game is null||installation is null||busy)return;busy=true;saving=true;message.Text="Comprobando duplicados y guardando…";
        try
        {
            var targetPath=installation.LaunchPath??installation.ExecutablePath!;
            var fresh=await Task.Run(()=>source.InspectManualAsync(targetPath));
            Game? matched=chosen?.IsRemoteCandidate==true?await source.FindGameByExternalIdentityAsync(chosen.ProviderId!,chosen.ExternalId!):null;
            matched??=fresh.DuplicateGameId is{} id?await source.GetMatchedGameAsync(id):null;
            matched??=await source.FindRestorableGameAsync(game);
            if(matched is not null)
            {
                if(!matched.IsRemovedFromLibrary&&await source.IsInstalledOnThisDeviceAsync(matched.Id)){busy=false;message.Text="Este juego ya está instalado en la biblioteca. No se creará un duplicado.";return;}
                busy=false;ResetButtons();heading.Text="JUEGO EXISTENTE";message.Text="Esta identidad conserva datos anteriores. ¿Vincular/restaurar la instalación sin crear un duplicado?";
                Action("Vincular / restaurar conservando sus datos",()=>_=SaveAsync(matched));Action("Volver",ShowReview);Action("Cancelar",Close);FocusAction();return;
            }
            await SaveAsync(null);
        }
        catch(Exception e)when(e is not OutOfMemoryException){message.Text="No se pudo añadir: "+e.Message;}
        finally{busy=false;saving=false;}
    }
    private async Task SaveAsync(Game? matched)
    {
        if(game is null||installation is null)return;busy=true;saving=true;
        try
        {
            if(matched is not null){game.Id=matched.Id;installation.GameId=matched.Id;if(matched.IsRemovedFromLibrary)await source.RestoreGameAsync(game,installation);else await source.LinkRecoveredGameAsync(matched,installation);}
            else await source.SaveGameAsync(game,installation);
            draftMedia=null;
            // Associate using the existing safety checks; no unconfirmed migration or junction is created.
            await source.RefreshAsync();
            var savedId=source.LibraryGames.FirstOrDefault(x=>string.Equals(x.Installation?.LaunchPath,installation.LaunchPath,StringComparison.OrdinalIgnoreCase))?.Game.Id??game.Id;
            if(savePath is not null)
            {
                var association=await source.AssociateSaveAsync(savedId,savePath,false);
                if(association.Status!=SaveProfileAssociationStatus.Associated)
                {
                    message.Text="Juego añadido. Carpeta de partidas pendiente: "+association.Message;busy=false;ResetButtons();
                    if(association.Status==SaveProfileAssociationStatus.ConfirmationRequired)Action("Autorizar la protección de esta carpeta",()=>_=ProtectAsync(savedId));
                    Action("Terminar · conservar protección pendiente",()=>Finish(savedId));FocusAction();return;
                }
                if(association.Profile is not null){var protection=await source.PrepareJunctionAsync(association.Profile);if(!protection.Success){message.Text="Juego añadido; protección pendiente: "+protection.Message;busy=false;ResetButtons();Action("Terminar",()=>Finish(savedId));FocusAction();return;}}
            }
            Finish(savedId);
        }
        catch(Exception e)when(e is not OutOfMemoryException){message.Text="Guardado no completado: "+e.Message;}
        finally{busy=false;saving=false;}
    }
    private async Task ProtectAsync(Guid id)
    {
        if(busy||savePath is null)return;busy=true;saving=true;
        try
        {
            var result=await source.AssociateSaveAsync(id,savePath,true);
            if(result.Status==SaveProfileAssociationStatus.Associated&&result.Profile is not null)
            {
                var protection=await source.PrepareJunctionAsync(result.Profile);
                if(protection.Success){Finish(id);return;}
                message.Text="Juego añadido; protección pendiente: "+protection.Message;
            }
            else message.Text="Juego añadido; protección pendiente: "+result.Message;
            ResetButtons();Action("Terminar sin cambiar esta carpeta",()=>Finish(id));FocusAction();
        }
        catch(Exception e)when(e is not OutOfMemoryException){message.Text="Protección pendiente: "+e.Message;}
        finally{busy=false;saving=false;}
    }
    private void Finish(Guid id){draftMedia=null;game=null;installation=null;busy=false;saving=false;Close();Added?.Invoke(id);}
    internal void HandleAction(ConsoleAction action)
    {
        if(browser.IsOpen){browser.HandleAction(action);return;}
        if(gallery.IsVisible){HandleGallery(action);return;}
        if(busy){if(action==ConsoleAction.Back&&!saving)Close();return;}
        if(action==ConsoleAction.Back){if(wizardPage==3)ShowSavePage();else if(wizardPage==2)ShowReview();else if(wizardPage==1&&game is not null)_=SearchMetadataAsync(game.Name);else Close();return;}
        if(action==ConsoleAction.Copies&&!final&&game is not null){KeyboardRequested?.Invoke("Buscar juego",game.Name,text=>_=SearchMetadataAsync(text),FocusAction);return;}
        if(choosingMetadata&&action is ConsoleAction.PreviousPage or ConsoleAction.NextPage){MoveCandidate(action==ConsoleAction.PreviousPage?-3:3);return;}
        if(choosingMetadata&&candidateNavigation)
        {
            if(action is ConsoleAction.Left or ConsoleAction.Right){MoveCandidate(action==ConsoleAction.Left?-1:1);return;}
            if(action is ConsoleAction.PreviousPage or ConsoleAction.NextPage){MoveCandidate(action==ConsoleAction.PreviousPage?-3:3);return;}
            if(action==ConsoleAction.Up){focus=lastMediaColumn;FocusAction();return;}
            if(action==ConsoleAction.Down){focus=4;FocusAction();return;}
            if(action==ConsoleAction.Accept){if(candidates.SelectedItem is GameCandidate value)_=ApplyMetadataAsync(value);return;}
        }
        if(action is ConsoleAction.Up or ConsoleAction.Down or ConsoleAction.Left or ConsoleAction.Right)
        {
            NavigateWizard(action);return;
        }
        if(action==ConsoleAction.Accept&&actions.Count>0)actions[focus].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    }
    internal void Close(){if(busy&&saving)return;closed=true;previewCancellation?.Cancel();galleryCancellation?.Cancel();cancellation.Cancel();browser.Close();Visibility=Visibility.Collapsed;draftMedia?.Cleanup();draftMedia=null;game=null;installation=null;chosen=null;savePath=null;Closed?.Invoke();}
    public void Dispose(){busy=false;Close();browser.Dispose();cancellation.Dispose();}
}
