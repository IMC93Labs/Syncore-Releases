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
    private readonly StackPanel buttons=new();private readonly List<List<Button>> rows=[];private readonly Image artwork=new(){Width=230,Height=330,Stretch=Stretch.Uniform};
    private readonly ListBox candidates=new(){FontSize=20,DisplayMemberPath="SuggestedName",Height=62};
    private readonly List<Button> actions=[];private int focus,wizardPage;private bool candidateNavigation,busy,saving,searchingMetadata,final,choosingMetadata,closed;private string? savePath;private GameCandidate? analysis,chosen;
    private bool advancedOptions,userPickedCandidate;private RememberedGameSetup? remembered;private string? rememberedFor;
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
            draftMedia?.Cleanup();draftMedia=null;chosen=null;savePath=null;advancedOptions=false;remembered=null;rememberedFor=null;
            var draft=source.CreateDraft(analysis);game=draft.Game;installation=draft.Installation;
            if(assets is not null&&selector is not null&&multimedia is not null)draftMedia=new(game,multimedia,selector,assets,paths);
            busy=false;await SearchMetadataAsync(analysis.SuggestedName);
        }
        catch(Exception e)when(e is not OutOfMemoryException){if(!closed){message.Text="No se pudo seleccionar el archivo: "+e.Message;ShowError();}}
        finally{busy=false;}
    }
    private void ResetButtons(){actions.Clear();rows.Clear();buttons.Children.Clear();focus=0;RefreshCommandHints();}
    private void RefreshCommandHints()
    {
        var commands=new List<(ConsoleAction,string)>{(ConsoleAction.Accept,"Elegir / continuar"),(ConsoleAction.Back,"Volver"),(ConsoleAction.None,"Mover")};
        if(wizardPage==0){commands.Add((ConsoleAction.PreviousPage,"Coincidencias"));commands.Add((ConsoleAction.Copies,"Buscar juego"));}controlHint.SetContextHints(commands.ToArray());
    }
    private Button CreateButton(string text,Action action)
    {
        var b=new Button{Content=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,MaxHeight=46},ToolTip=text,HorizontalContentAlignment=HorizontalAlignment.Left,FontSize=22,Padding=new(14,6,14,6),Margin=new(4),Height=60,Foreground=Brushes.White,Background=new SolidColorBrush(Color.FromRgb(18,34,41)),BorderBrush=new SolidColorBrush(Color.FromRgb(40,65,70)),BorderThickness=new(2)};
        b.GotKeyboardFocus+=(_,_)=>{focus=actions.IndexOf(b);candidateNavigation=false;b.BorderBrush=new SolidColorBrush(Color.FromRgb(187,250,24));b.Background=new SolidColorBrush(Color.FromRgb(40,65,42));};b.LostKeyboardFocus+=(_,_)=>{b.BorderBrush=new SolidColorBrush(Color.FromRgb(40,65,70));b.Background=new SolidColorBrush(Color.FromRgb(18,34,41));};b.Click+=(_,_)=>{if(!busy)action();};actions.Add(b);return b;
    }
    /// <summary>One row of the screen. A single action takes the whole width.</summary>
    private void Row(params (string Text,Action Action)[] values)
    {
        var panel=new System.Windows.Controls.Primitives.UniformGrid{Rows=1,Columns=values.Length};var row=new List<Button>();
        foreach(var (text,action) in values){var button=CreateButton(text,action);row.Add(button);panel.Children.Add(button);}
        rows.Add(row);buttons.Children.Add(panel);
    }
    private void Action(string text,Action action)=>Row((text,action));
    private void FocusAction(){candidateNavigation=false;if(actions.Count>0){focus=Math.Clamp(focus,0,actions.Count-1);var target=actions[focus];target.Focus();
        Dispatcher.BeginInvoke(()=>{if(!closed&&!candidateNavigation&&actions.ElementAtOrDefault(focus)==target&&gallery.Visibility!=Visibility.Visible&&!browser.IsOpen)target.Focus();},System.Windows.Threading.DispatcherPriority.Loaded);}}
    private void ShowError(){busy=false;ResetButtons();Action("Elegir otro archivo",()=>_=OpenBrowserAsync(false));Action("Cancelar",Close);FocusAction();}
    private async Task OpenBrowserAsync(bool folder){if(!folder){searchingMetadata=false;choosingMetadata=false;cancellation.Cancel();previewCancellation?.Cancel();previewRequested=null;}review.Visibility=Visibility.Collapsed;await browser.OpenAsync(folder);}
    private void ShowReview()
    {
        if(game is null||installation is null)return;searchingMetadata=false;cancellation.Cancel();wizardPage=1;final=false;choosingMetadata=false;review.Visibility=Visibility.Visible;ResetButtons();heading.Text="PASO 2 DE 4 · REVISAR";
        message.Text=game.Name+" · Pulsa «Continuar». Las imágenes se pueden cambiar; no se guarda nada hasta la confirmación final.";
        artwork.Source=null;
        AddMediaCards();var next=actions.Count;
        Action("Continuar",ShowSavePage);
        Action("Nombre: "+game.Name,()=>KeyboardRequested?.Invoke("Nombre del juego",game.Name,text=>{if(!string.IsNullOrWhiteSpace(text)){game.Name=text.Trim();game.SortName=game.Name;game.UserEditedMetadataFields.Add(nameof(Game.Name));}ShowReview();},FocusAction));
        var toggle=actions.Count;
        Action(advancedOptions?"Ocultar opciones avanzadas":"Opciones avanzadas",()=>{advancedOptions=!advancedOptions;ShowReview();focus=toggle;FocusAction();});
        if(advancedOptions)
        {
            var advanced=new List<(string,Action)>
            {
                ("Argumentos: "+(string.IsNullOrWhiteSpace(installation.Arguments)?"Ninguno":installation.Arguments),()=>KeyboardRequested?.Invoke("Argumentos de lanzamiento",installation.Arguments??"",text=>{installation.Arguments=text;ShowReview();},FocusAction)),
                ("Carpeta de trabajo: "+(installation.WorkingDirectory??"Automática"),()=>{folderSelected=path=>installation.WorkingDirectory=path;_=OpenBrowserAsync(true);})
            };
            if(assets is not null&&selector is not null&&multimedia is not null)advanced.Add(("Más datos de la ficha",()=>EditRequested?.Invoke(new LibraryGameItem(game,installation),(g,i)=>{game=g;installation=i;if(assets is not null&&selector is not null&&multimedia is not null)draftMedia=new(game,multimedia,selector,assets,paths);return Task.CompletedTask;})));
            Row(advanced.ToArray());
        }
        Row(("Volver",()=>_=SearchMetadataAsync(game.Name)),("Cancelar",Close));focus=next;FocusAction();
    }
    private void ShowSavePage()
    {
        if(game is null)return;wizardPage=2;final=false;choosingMetadata=false;review.Visibility=Visibility.Visible;RenderSavePage();focus=0;FocusAction();
        _=SuggestRememberedSaveAsync();
    }
    private void RenderSavePage()
    {
        ResetButtons();heading.Text="PASO 3 DE 4 · PARTIDAS (OPCIONAL)";
        // The remembered folder is only offered: it is used when the player chooses it.
        var suggestion=savePath is null&&remembered?.SavePath is {} known&&rememberedFor==RememberedKey()?known:null;
        message.Text=suggestion is not null
            ?$"Ya configuraste «{remembered!.GameName}». "+(Directory.Exists(suggestion)?"La carpeta recordada existe en este equipo.":"La carpeta recordada todavía no existe en este equipo; compruébala antes de usarla.")
            :"Si conoces dónde guarda el juego, selecciona esa carpeta. Si no, puedes añadirlo ahora y configurar la protección más adelante.";
        if(savePath is not null)Action("Continuar con esta carpeta · "+savePath,ShowSummary);
        if(suggestion is not null)Action("Usar la carpeta recordada · "+suggestion,()=>{savePath=suggestion;ShowSummary();});
        Action(savePath is null?"Elegir carpeta de partidas":"Elegir otra carpeta",()=>{folderSelected=path=>savePath=path;_=OpenBrowserAsync(true);});
        Action("No conozco la ruta · Añadir sin asociar partidas",()=>{savePath=null;ShowSummary();});
        Row(("Volver",ShowReview),("Cancelar",Close));
    }
    private string RememberedKey()=>string.Join("|",game?.Name,game?.MetadataProviderId,game?.MetadataExternalId);
    private async Task SuggestRememberedSaveAsync()
    {
        if(game is null)return;var key=RememberedKey();if(rememberedFor==key)return;
        RememberedGameSetup? found;
        try{found=await source.FindRememberedSetupAsync(game);}
        // The suggestion is optional; choosing the folder by hand keeps working.
        catch(Exception e)when(e is not OutOfMemoryException){System.Diagnostics.Debug.WriteLine("Remembered setup unavailable: "+e.Message);return;}
        if(closed||game is null||key!=RememberedKey())return;
        remembered=found;rememberedFor=key;
        if(wizardPage!=2||final||browser.IsOpen||savePath is not null||found?.SavePath is null)return;
        // Redraws with the suggestion first; a player who already moved stays on the same action.
        var untouched=focus==0;var current=actions.ElementAtOrDefault(focus)?.ToolTip as string;
        RenderSavePage();focus=untouched?0:Math.Max(0,actions.FindIndex(button=>button.ToolTip as string==current));FocusAction();
    }
    internal void ReturnFromEditor(){ShowReview();}
    private async Task SearchMetadataAsync(string query)
    {
        if(analysis is null||game is null||busy)return;
        cancellation.Cancel();cancellation.Dispose();cancellation=new();var token=cancellation.Token;searchingMetadata=true;userPickedCandidate=false;
        review.Visibility=Visibility.Visible;wizardPage=0;final=false;choosingMetadata=true;candidateNavigation=true;ResetButtons();heading.Text="PASO 1 DE 4 · ¿QUÉ JUEGO ES?";
        var initial=assistant.BuildLocalCandidates(analysis).Where(x=>!x.IsNone).ToArray();SetCandidates(initial,PreferredCandidate(initial));buttons.Children.Add(candidateHeading);buttons.Children.Add(candidates);
        Row(("Elegir esta coincidencia",()=>{if(candidates.SelectedItem is GameCandidate value)_=ApplyMetadataAsync(value);}),("Buscar con otro nombre",SearchWithAnotherName),("Usar solo los datos del archivo",()=>_=ContinueLocalAsync()));
        Row(("Elegir otro ejecutable",()=>_=OpenBrowserAsync(false)),("Cancelar",Close));
        message.Text="Buscando por nombre… Puedes elegir sin esperar a que termine.";
        focus=0;FocusCandidates();if(initial.Length>0)BeginCandidatePreview();
        void Publish(GameCandidateSearchResult result)
        {
            if(closed||token.IsCancellationRequested||!choosingMetadata||!searchingMetadata)return;
            var selected=candidates.SelectedItem as GameCandidate;
            var values=result.Candidates.Where(x=>!x.IsNone).ToArray();SetCandidates(values,userPickedCandidate?selected:PreferredCandidate(values));
            message.Text=$"{values.Length} coincidencias · Puedes elegir sin esperar a que termine la búsqueda";
            if(!ReferenceEquals(selected,candidates.SelectedItem))BeginCandidatePreview();
        }
        try
        {
            var result=await assistant.SearchWithContextAsync(query,analysis,new Progress<GameCandidateSearchResult>(Publish),token);
            if(closed||token.IsCancellationRequested)return;
            Publish(result);message.Text="Pulsa A sobre tu juego. Si no aparece, busca con otro nombre.";
        }
        catch(OperationCanceledException){}
        catch(Exception e)when(e is not OutOfMemoryException){if(!closed&&!token.IsCancellationRequested)message.Text="Búsqueda no disponible; puedes continuar con los datos del archivo: "+e.Message;}
        finally{if(!token.IsCancellationRequested)searchingMetadata=false;}
    }
    // A chosen match stays chosen; otherwise the first store result, which is what A will confirm.
    private GameCandidate? PreferredCandidate(GameCandidate[] values)=>
        values.FirstOrDefault(x=>chosen?.IsRemoteCandidate==true&&x.ProviderId==chosen.ProviderId&&x.ExternalId==chosen.ExternalId)??values.FirstOrDefault(x=>x.IsRemoteCandidate);
    private void SearchWithAnotherName(){if(game is not null)KeyboardRequested?.Invoke("Buscar juego",game.Name,text=>_=SearchMetadataAsync(text),FocusAction);}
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
        Action("Confirmar y añadir a la biblioteca",()=>_=CommitAsync());Row(("Volver",ShowSavePage),("Cancelar",Close));FocusAction();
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
        if(action==ConsoleAction.Copies&&!final&&game is not null){SearchWithAnotherName();return;}
        if(choosingMetadata&&action is ConsoleAction.PreviousPage or ConsoleAction.NextPage){MoveCandidate(action==ConsoleAction.PreviousPage?-3:3);return;}
        if(choosingMetadata&&candidateNavigation)
        {
            if(action is ConsoleAction.Left or ConsoleAction.Right){MoveCandidate(action==ConsoleAction.Left?-1:1);return;}
            if(action is ConsoleAction.PreviousPage or ConsoleAction.NextPage){MoveCandidate(action==ConsoleAction.PreviousPage?-3:3);return;}
            if(action==ConsoleAction.Up)return;
            if(action==ConsoleAction.Down){focus=0;FocusAction();return;}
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
