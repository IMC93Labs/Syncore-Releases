using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class ConsoleAddGameFlowTests
{
    [Theory][InlineData(false,false)][InlineData(true,false)][InlineData(false,true)]
    public void ControllerOnlyFlowConfirmsOnceCancelsWithoutSavingAndRejectsDuplicate(bool cancel,bool duplicate)=>WpfTestHost.Run(async()=>
    {
        var root=Path.Combine(Path.GetTempPath(),"SynCore-ConsoleAdd",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);var path=Path.Combine(root,"Ficticio.exe");await File.WriteAllTextAsync(path,"never execute");
        var paths=new AppPaths(false,explicitDataRoot:Path.Combine(root,"profile"));var library=new FakeLibrary(duplicate);
        using var view=new ConsoleAddGameView(library,paths,[],null,null,null,new GameMetadataAssistant([]));var host=new Window{Content=view,Width=1280,Height=720,Left=-10000,ShowActivated=false,ShowInTaskbar=false};host.Show();Guid? added=null;view.Added+=id=>added=id;
        await view.OpenAsync();var browser=Walk<ConsoleFileBrowserView>(view).Single();await browser.NavigateAsync(root);view.KeyboardRequested+=(_,_,commit,closed)=>{commit("Ficticio");closed();};view.HandleAction(ConsoleAction.Copies);await Until(()=>browser.VisibleCount==1);view.HandleAction(ConsoleAction.Accept);
        await Until(()=>!Field<bool>(view,"busy")&&Field<bool>(view,"choosingMetadata"));Assert.True(Field<bool>(view,"candidateNavigation"));view.HandleAction(ConsoleAction.Accept);
        await Until(()=>!Field<bool>(view,"busy")&&Field<int>(view,"wizardPage")==1);
        Assert.Equal(0,library.Saves);Assert.True(view.IsOpen);
        // The review page starts on Continue; saving remains a separate, optional step.
        view.HandleAction(ConsoleAction.Accept);Assert.Equal(2,Field<int>(view,"wizardPage"));Assert.Equal(0,library.Saves);
        view.HandleAction(ConsoleAction.Down);view.HandleAction(ConsoleAction.Accept);Assert.True(Field<bool>(view,"final"));Assert.Equal(0,library.Saves);
        if(cancel){view.HandleAction(ConsoleAction.Back);Assert.Equal(2,Field<int>(view,"wizardPage"));view.HandleAction(ConsoleAction.Down);view.HandleAction(ConsoleAction.Down);view.HandleAction(ConsoleAction.Right);view.HandleAction(ConsoleAction.Accept);Assert.False(view.IsOpen);Assert.Equal(0,library.Saves);}
        else
        {
            view.HandleAction(ConsoleAction.Accept);await Until(()=>!Field<bool>(view,"busy"));
            if(duplicate){Assert.True(view.IsOpen);Assert.Null(added);Assert.Equal(0,library.Saves);}
            else{Assert.False(view.IsOpen);Assert.NotNull(added);Assert.Equal(1,library.Saves);Assert.Single(library.LibraryGames);}
        }
        Assert.Equal("never execute",await File.ReadAllTextAsync(path));host.Close();
    });
    [Fact] public void FourProposedImagesAndIconGalleryUseExistingSelectionPipeline()=>WpfTestHost.Run(async()=>
    {
        var root=Path.Combine(Path.GetTempPath(),"SynCore-Wizard-Media",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);var a=Path.Combine(root,"automatic.png");var b=Path.Combine(root,"alternative.png");
        foreach(var path in new[]{a,b}){var image=new System.Windows.Media.Imaging.RenderTargetBitmap(600,900,96,96,System.Windows.Media.PixelFormats.Pbgra32);var drawing=new DrawingVisual();using(var dc=drawing.RenderOpen()){dc.DrawRectangle(path==a?Brushes.SeaGreen:Brushes.SteelBlue,null,new Rect(0,0,600,900));dc.DrawText(new FormattedText("FICTICIO",System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface("Segoe UI"),60,Brushes.White,1),new Point(60,380));}image.Render(drawing);var png=new System.Windows.Media.Imaging.PngBitmapEncoder();png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));using var stream=File.Create(path);png.Save(stream);}
        var paths=new AppPaths(false,explicitDataRoot:Path.Combine(root,"profile"));var game=new Game{Name="Ficticio",CoverPath=a,BackgroundPath=a,LogoPath=a,IconPath=a};
        var ranks=Enum.GetValues<VisualAssetLogicalType>().ToDictionary(t=>t,t=>(IReadOnlyList<RankedVisualCandidate>)new[]{new RankedVisualCandidate(new(t,"fake","alternative","test",null,b,t==VisualAssetLogicalType.Cover?600:900,t==VisualAssetLogicalType.Cover?900:900,"image/png",false,0,[]),1,"fixture")});
        foreach(var type in ranks.Keys.ToArray())
        {
            var values=ranks[type].ToList();for(var i=1;i<14;i++){var path=b+"."+i+".png";File.Copy(b,path,true);values.Add(new RankedVisualCandidate(new(type,"fake","alternative-"+i,"test",null,path,type==VisualAssetLogicalType.Cover?600:900,900,"image/png",false,0,[]),1,"fixture"));}ranks[type]=values;
        }
        var selector=new MediaSelector(ranks);var assets=new MediaAssets();var refresh=new MediaRefresh(ranks);using var view=new ConsoleAddGameView(new FakeLibrary(false),paths,[],assets,selector,refresh,new GameMetadataAssistant([]));
        var host=new Window{Content=view,Width=1280,Height=720,Left=-10000,ShowActivated=false,ShowInTaskbar=false};host.Show();await view.OpenAsync();
        Field<ConsoleFileBrowserView>(view,"browser").Close();
        Set(view,"game",game);Set(view,"installation",new GameInstallation{GameId=game.Id});Set(view,"draftMedia",new AddGameDraftMultimediaSession(game,refresh,selector,assets,paths));
        typeof(ConsoleAddGameView).GetMethod("ShowReview",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(view,null);
        var images=Field<Dictionary<VisualAssetLogicalType,Image>>(view,"mediaImages");await Until(()=>images.Count==4&&images.Values.All(x=>x.Source is not null));
        foreach(var size in new[]{(1280d,720d),(1920d,1080d),(2560d,1440d)})
        {
            host.Width=size.Item1;host.Height=size.Item2;await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);host.UpdateLayout();
            var cards=images.Values.ToArray();Assert.All(cards,image=>Assert.True(image.Height>=180&&image.Height<=340));
            var mediaButtons=Field<List<Button>>(view,"actions");Assert.True(mediaButtons[1].ActualWidth>mediaButtons[0].ActualWidth);
            var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap((int)size.Item1,(int)size.Item2,96,96,PixelFormats.Pbgra32);bitmap.Render(view);
            var output=Environment.GetEnvironmentVariable("SYNCORE_WIZARD_SCREENSHOTS");
            if(!string.IsNullOrEmpty(output)){Directory.CreateDirectory(output);var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));using var file=File.Create(Path.Combine(output,$"wizard-{size.Item1}x{size.Item2}.png"));encoder.Save(file);}
        }
        // Move from Next to the remembered media column, then across to Icon.
        view.HandleAction(ConsoleAction.Up);view.HandleAction(ConsoleAction.Left);view.HandleAction(ConsoleAction.Accept);Assert.True(Field<Grid>(view,"gallery").IsVisible);Assert.InRange(Field<ListBox>(view,"galleryItems").Items.Count,1,8);view.HandleAction(ConsoleAction.End);Assert.Equal(1,Field<int>(view,"galleryPage"));Assert.InRange(Field<ListBox>(view,"galleryItems").Items.Count,1,8);view.HandleAction(ConsoleAction.Back);Assert.Equal(a,game.IconPath);Assert.Equal(0,selector.Applied);
        view.HandleAction(ConsoleAction.Accept);var list=Field<ListBox>(view,"galleryItems");list.SelectedIndex=list.Items.Cast<ConsoleVisualCandidateChoice>().ToList().FindIndex(x=>!x.IsCurrent);Assert.True(list.SelectedIndex>=0);view.HandleAction(ConsoleAction.Accept);
        await Until(()=>!Field<Grid>(view,"gallery").IsVisible);Assert.Equal(b,game.IconPath);Assert.Equal(1,selector.Applied);Assert.Contains(nameof(Game.IconPath),game.UserEditedMetadataFields);host.Close();
    });
    [Fact] public void ScraperResultsReachConsolePreviewAndImagesNavigateAsOneRow()=>WpfTestHost.Run(async()=>
    {
        var root=Path.Combine(Path.GetTempPath(),"SynCore-Console-Scraper",Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        var paths=new AppPaths(false,explicitDataRoot:root);var provider=new WizardProvider();
        using var view=new ConsoleAddGameView(new FakeLibrary(false),paths,[provider],null,null,null,new GameMetadataAssistant([provider]));
        var host=new Window{Content=view,Width=1280,Height=720,Left=-10000,ShowActivated=false,ShowInTaskbar=false};host.Show();await view.OpenAsync();
        Field<ConsoleFileBrowserView>(view,"browser").Close();Set(view,"game",new Game{Name="Ficticio"});Set(view,"installation",new GameInstallation());Set(view,"analysis",new GameCandidate{SuggestedName="Ficticio",SourcePath=Path.Combine(root,"Ficticio.exe")});
        var search=(Task)typeof(ConsoleAddGameView).GetMethod("SearchMetadataAsync",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(view,["Ficticio"])!;await search;
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);host.UpdateLayout();
        // The first store result is preselected and focused: A confirms it without moving.
        var list=Field<ListBox>(view,"candidates");Assert.True(Field<bool>(view,"candidateNavigation"));Assert.Equal("fixture",((GameCandidate)list.SelectedItem).ProviderId);
        Assert.IsType<ListBoxItem>(System.Windows.Input.FocusManager.GetFocusedElement(host));
        await Until(()=>Field<GameCandidate?>(view,"chosen")?.ExternalId=="remote-1");Assert.True(provider.Searches>0);Assert.True(provider.Details>0);Assert.Equal("Descripción verificada del proveedor",Field<Game>(view,"game").Description);
        Assert.Empty(Field<Dictionary<VisualAssetLogicalType,Image>>(view,"mediaImages"));
        view.HandleAction(ConsoleAction.Down);Assert.False(Field<bool>(view,"candidateNavigation"));Assert.Equal(0,Field<int>(view,"focus"));
        view.HandleAction(ConsoleAction.Right);Assert.Equal(1,Field<int>(view,"focus"));view.HandleAction(ConsoleAction.Down);Assert.Equal(3,Field<int>(view,"focus"));
        view.HandleAction(ConsoleAction.Down);Assert.Equal(3,Field<int>(view,"focus"));view.HandleAction(ConsoleAction.Up);Assert.Equal(0,Field<int>(view,"focus"));
        view.HandleAction(ConsoleAction.Up);Assert.True(Field<bool>(view,"candidateNavigation"));
        view.HandleAction(ConsoleAction.Accept);await Until(()=>!Field<bool>(view,"busy")&&Field<int>(view,"wizardPage")==1);
        var actionButtons=Field<List<Button>>(view,"actions");Assert.Equal("Continuar",actionButtons[Field<int>(view,"focus")].ToolTip);
        host.Close();
    });
    [Theory][InlineData(1280,720)][InlineData(1024,576)][InlineData(853,480)][InlineData(1920,1080)][InlineData(2560,1440)][InlineData(3840,2160)]
    public void EveryWizardStepFitsWithoutScrollAndUsesSpatialRows(int width,int height)=>WpfTestHost.Run(async()=>
    {
        var root=Path.Combine(Path.GetTempPath(),"SynCore-Wizard-Fit",Guid.NewGuid().ToString("N"));var paths=new AppPaths(false,explicitDataRoot:root);
        using var view=new ConsoleAddGameView(new FakeLibrary(false),paths,[],null,null,null,new GameMetadataAssistant([]));
        var host=new Window{Content=view,Width=width,Height=height,WindowStyle=WindowStyle.None,Left=-10000,ShowActivated=false,ShowInTaskbar=false};host.Show();await view.OpenAsync();Field<ConsoleFileBrowserView>(view,"browser").Close();
        Set(view,"game",new Game{Name="Juego ficticio · edición de prueba"});Set(view,"installation",new GameInstallation{LaunchPath=Path.Combine(root,"Game.exe")});Set(view,"analysis",new GameCandidate{SuggestedName="Juego ficticio",SourcePath=Path.Combine(root,"Game.exe")});
        foreach(var method in new[]{"SearchMetadataAsync","ShowReview","ShowSavePage","ShowSummary"})
        {
            var result=typeof(ConsoleAddGameView).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(view,method=="SearchMetadataAsync"?["Juego ficticio"]:null);if(result is Task task)await task;
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);host.UpdateLayout();
            var footer=Field<TextBlock>(view,"message").TranslatePoint(new Point(),view).Y;
            foreach(var button in Field<List<Button>>(view,"actions"))
            {
                var box=button.TransformToAncestor(view).TransformBounds(new Rect(button.RenderSize));Assert.True(box.Top>=0&&box.Bottom<=footer+1,$"{method}: {box.Bottom} > {footer}");Assert.True(box.Left>=0&&box.Right<=view.ActualWidth+1);
            }
            var output=Environment.GetEnvironmentVariable("SYNCORE_WIZARD_SCREENSHOTS");if(!string.IsNullOrEmpty(output))
            {
                Directory.CreateDirectory(output);var bitmap=new System.Windows.Media.Imaging.RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);bitmap.Render(view);var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));using var file=File.Create(Path.Combine(output,$"{method}-{width}x{height}.png"));encoder.Save(file);
            }
        }
        host.Close();
    });
    [Fact] public void CandidatePagesRemainReachableWithoutScrolling()=>WpfTestHost.Run(async()=>
    {
        var paths=new AppPaths(false,explicitDataRoot:Path.Combine(Path.GetTempPath(),"SynCore-Wizard-Pages",Guid.NewGuid().ToString("N")));
        using var view=new ConsoleAddGameView(new FakeLibrary(false),paths,[],null,null,null,new GameMetadataAssistant([]));
        var host=new Window{Content=view,Width=1280,Height=720,Left=-10000,ShowActivated=false,ShowInTaskbar=false};host.Show();await view.OpenAsync();Field<ConsoleFileBrowserView>(view,"browser").Close();
        Set(view,"game",new Game{Name="Ficticio"});Set(view,"installation",new GameInstallation());Set(view,"analysis",new GameCandidate{SuggestedName="Ficticio",SourcePath=Path.Combine(paths.Root,"Ficticio.exe")});await (Task)typeof(ConsoleAddGameView).GetMethod("SearchMetadataAsync",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(view,["Ficticio"])!;
        var values=Enumerable.Range(0,10).Select(i=>new GameCandidate{SuggestedName="Ficticio "+i}).ToArray();typeof(ConsoleAddGameView).GetMethod("SetCandidates",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(view,[values,null]);
        var list=Field<ListBox>(view,"candidates");
        Assert.True(Field<bool>(view,"candidateNavigation"));
        for(var i=1;i<=10;i++){view.HandleAction(ConsoleAction.Right);Assert.Same(values[i%10],list.SelectedItem);Assert.InRange(list.Items.Count,1,3);}
        view.HandleAction(ConsoleAction.NextPage);Assert.Same(values[3],list.SelectedItem);view.HandleAction(ConsoleAction.Down);Assert.Equal(0,Field<int>(view,"focus"));Assert.False(Field<bool>(view,"candidateNavigation"));
        host.Close();
    });
    [Fact] public void AdditionalEditorAndKeyboardFitOnlyDuringAddGame()=>WpfTestHost.Run(async()=>
    {
        var paths=new AppPaths(false,explicitDataRoot:Path.Combine(Path.GetTempPath(),"SynCore-Wizard-Editor",Guid.NewGuid().ToString("N")));
        var ranks=new Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>();var editor=new ConsoleGameEditorOverlay();var game=new Game{Name="Ficticio"};var host=new Window{Content=editor,Width=1280,Height=720,WindowStyle=WindowStyle.None,Left=-10000,ShowActivated=false,ShowInTaskbar=false};host.Show();
        var inputContext=new{IsControllerInput=true,ControllerAcceptGlyph="A",ControllerBackGlyph="B"};editor.SetAddGameLayout(true,inputContext);Assert.Same(inputContext,Field<ConsoleCommandBar>(editor,"addGameHints").DataContext);editor.Open(new LibraryGameItem(game,new GameInstallation{GameId=game.Id}),Guid.NewGuid(),new MediaAssets(),new MediaSelector(ranks),new MediaRefresh(ranks),(_,_)=>Task.CompletedTask);editor.CompleteMotion();
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);host.UpdateLayout();
        var scroll=(ScrollViewer)editor.FindName("EditorScroll");Assert.Equal(ScrollBarVisibility.Disabled,scroll.VerticalScrollBarVisibility);
        foreach(var name in new[]{"NameButton","SortNameButton","ShortDescriptionButton","DescriptionButton","DeveloperButton","PublisherButton","CategoriesButton","GenresButton","PlatformsButton","ReleaseYearButton"})
        {
            var control=(Button)editor.FindName(name);var box=control.TransformToAncestor(scroll).TransformBounds(new Rect(control.RenderSize));Assert.True(box.Top>=0&&box.Bottom<=scroll.ActualHeight+1,$"{name}: {box.Bottom} > {scroll.ActualHeight}");
        }
        editor.OpenTextKeyboard("Nombre","Ficticio",_=>{},()=>{});editor.CompleteMotion();host.UpdateLayout();var keys=(ListBox)editor.FindName("KeyboardKeys");Assert.Equal(ScrollBarVisibility.Disabled,ScrollViewer.GetVerticalScrollBarVisibility(keys));
        editor.HandleAction(ConsoleAction.Back);editor.SetAddGameLayout(false);Assert.IsType<Grid>(editor.Content);Assert.Equal(ScrollBarVisibility.Auto,scroll.VerticalScrollBarVisibility);Assert.Equal(940,((Border)editor.FindName("EditorPanel")).MaxHeight);host.Close();
    });
    [Theory][InlineData(false)][InlineData(true)]
    public void BackOrEscapeLeavesDraftAndExecutablePickerWithoutSaving(bool keyboard)=>WpfTestHost.Run(async()=>
    {
        var paths=new AppPaths(false,explicitDataRoot:Path.Combine(Path.GetTempPath(),"SynCore-Wizard-Back",Guid.NewGuid().ToString("N")));var library=new FakeLibrary(false);
        using var view=new ConsoleAddGameView(library,paths,[],null,null,null,new GameMetadataAssistant([]));var host=new Window{Content=view,Width=1280,Height=720,Left=-10000,ShowActivated=false,ShowInTaskbar=false};host.Show();
        var returned=0;view.Closed+=()=>returned++;var back=keyboard?ConsoleInputBindings.FromKeyboard(System.Windows.Input.Key.Escape):ConsoleAction.Back;
        await view.OpenAsync();Field<ConsoleFileBrowserView>(view,"browser").Close();Set(view,"game",new Game{Name="Draft"});Set(view,"installation",new GameInstallation());Set(view,"analysis",new GameCandidate{SuggestedName="Draft",SourcePath=Path.Combine(paths.Root,"Draft.exe")});
        await (Task)typeof(ConsoleAddGameView).GetMethod("SearchMetadataAsync",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(view,["Draft"])!;
        view.HandleAction(back);Assert.False(view.IsOpen);Assert.Equal(1,returned);Assert.Equal(0,library.Saves);
        await view.OpenAsync();Field<ConsoleFileBrowserView>(view,"browser").Close();Set(view,"game",new Game{Name="Another draft"});Set(view,"installation",new GameInstallation());
        await (Task)typeof(ConsoleAddGameView).GetMethod("OpenBrowserAsync",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(view,[false])!;
        view.HandleAction(back);Assert.False(view.IsOpen);Assert.Equal(2,returned);Assert.Equal(0,library.Saves);host.Close();
    });
    [Theory][InlineData(1,false)][InlineData(2,false)][InlineData(3,false)][InlineData(2,true)]
    public void BackChainFromLaterStepsAndFolderPickerAlwaysReachesLibrary(int page,bool folder)=>WpfTestHost.Run(async()=>
    {
        var paths=new AppPaths(false,explicitDataRoot:Path.Combine(Path.GetTempPath(),"SynCore-Wizard-Back-Steps",Guid.NewGuid().ToString("N")));var library=new FakeLibrary(false);
        using var view=new ConsoleAddGameView(library,paths,[],null,null,null,new GameMetadataAssistant([]));var host=new Window{Content=view,Width=1280,Height=720,Left=-10000,ShowActivated=false,ShowInTaskbar=false};host.Show();await view.OpenAsync();Field<ConsoleFileBrowserView>(view,"browser").Close();
        Set(view,"game",new Game{Name="Draft"});Set(view,"installation",new GameInstallation());Set(view,"analysis",new GameCandidate{SuggestedName="Draft",SourcePath=Path.Combine(paths.Root,"Draft.exe")});
        var method=page==3?"ShowSummary":page==2?"ShowSavePage":"ShowReview";typeof(ConsoleAddGameView).GetMethod(method,BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(view,null);var closed=0;view.Closed+=()=>closed++;
        if(folder){Set(view,"folderSelected",(Action<string>)(_=>{}));await (Task)typeof(ConsoleAddGameView).GetMethod("OpenBrowserAsync",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(view,[true])!;}
        for(var i=0;i<6&&view.IsOpen;i++){view.HandleAction(ConsoleInputBindings.FromKeyboard(System.Windows.Input.Key.Escape));await Task.Delay(10);}
        Assert.False(view.IsOpen);Assert.Equal(1,closed);Assert.Equal(0,library.Saves);host.Close();
    });
    [Fact] public void EmptyLibraryNoticeUpdatesWhenRecoveredItemsArePublished()=>WpfTestHost.Run(()=>
    {
        var view=new MainViewModel(true,validationPaths:new AppPaths(false,explicitDataRoot:Path.Combine(Path.GetTempPath(),"SynCore-Empty-Notice",Guid.NewGuid().ToString("N"))));var notifications=new List<string>();view.PropertyChanged+=(_,e)=>notifications.Add(e.PropertyName!);
        typeof(MainViewModel).GetProperty(nameof(MainViewModel.IsLibraryLoading))!.SetValue(view,false);Assert.True(view.IsLibraryEmpty);var publish=typeof(MainViewModel).GetMethod("PublishLibraryItems",BindingFlags.Instance|BindingFlags.NonPublic)!;
        publish.Invoke(view,[new[]{new LibraryGameItem(new Game{Name="Recovered"},null)},null]);Assert.False(view.IsLibraryEmpty);Assert.Contains(nameof(MainViewModel.IsLibraryEmpty),notifications);
        notifications.Clear();publish.Invoke(view,[Array.Empty<LibraryGameItem>(),null]);Assert.True(view.IsLibraryEmpty);Assert.Contains(nameof(MainViewModel.IsLibraryEmpty),notifications);return Task.CompletedTask;
    });
    [Fact] public void ContextHintsReuseConsoleCapsulesForKeyboardAndController()=>WpfTestHost.Run(()=>
    {
        var bar=new ConsoleCommandBar();bar.SetContextHints((ConsoleAction.Accept,"Elegir"),(ConsoleAction.Back,"Volver"),(ConsoleAction.None,"Mover"));bar.DataContext=new{IsControllerInput=false,ControllerAcceptGlyph="A",ControllerBackGlyph="B"};
        var host=new Window{Content=bar,Width=1280,Height=160,Left=-10000,ShowActivated=false,ShowInTaskbar=false};host.Show();host.UpdateLayout();
        Assert.Contains(Walk<TextBlock>(bar),x=>x.IsVisible&&x.Text=="ENTER");Assert.DoesNotContain(Walk<TextBlock>(bar),x=>x.IsVisible&&x.Text=="A");
        bar.DataContext=new{IsControllerInput=true,ControllerAcceptGlyph="✕",ControllerBackGlyph="○"};host.UpdateLayout();Assert.Contains(Walk<TextBlock>(bar),x=>x.IsVisible&&x.Text=="✕");Assert.Contains(Walk<TextBlock>(bar),x=>x.IsVisible&&x.Text=="○");Assert.DoesNotContain(Walk<TextBlock>(bar),x=>x.IsVisible&&x.Text=="ENTER");Assert.Equal(HorizontalAlignment.Center,((Border)bar.Content).HorizontalAlignment);host.Close();return Task.CompletedTask;
    });
    private sealed class WizardProvider:IGameMetadataProvider
    {
        public string ProviderId=>"fixture";public int Searches,Details;
        public async Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default){Searches++;await Task.Delay(20,ct);return [new GameCandidate{SuggestedName="Ficticio",ProviderId=ProviderId,ExternalId="remote-1",MatchScore=1}];}
        public Task<GameMetadata?> GetDetailsAsync(string id,CancellationToken ct=default){Details++;return Task.FromResult<GameMetadata?>(new(){OfficialTitle="Ficticio",ProviderId=ProviderId,ExternalId=id,Description="Descripción verificada del proveedor"});}
    }
    private static void Set(object value,string name,object data)=>value.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(value,data);
    private sealed class MediaAssets:ILibraryAssetService{public Task<string> CopyAsync(Guid id,string source,string kind,CancellationToken ct=default)=>Task.FromResult(source);}
    private sealed class MediaRefresh(IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> values):IGameMultimediaRefreshService
    {public Task<GameMultimediaRefreshResult> RefreshAsync(Game game,GameMetadata? metadata=null,string? icon=null,CancellationToken ct=default)=>Task.FromResult(new GameMultimediaRefreshResult(false,true,values.Sum(x=>x.Value.Count),values));}
    private sealed class MediaSelector(IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> values):IUnifiedVisualAssetSelector
    {
        public int Applied;
        public IReadOnlyDictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>> GetRankings(Guid id)=>values;
        public AutomaticVisualAssetSelection? GetAppliedSelection(Guid id,VisualAssetLogicalType type)=>null;
        public Task<UnifiedVisualSelectionResult> SelectAndApplyAsync(Game game,GameMetadata? steam,SteamGridDbCandidateSet? grid,TheGamesDbCandidateSet? db,string? icon,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<AutomaticVisualAssetSelection?> PrepareCandidateAsync(Guid id,VisualAssetLogicalType type,RankedVisualCandidate ranked,CancellationToken ct=default)=>Task.FromResult<AutomaticVisualAssetSelection?>(new(type.ToString(),type.ToString(),"fake","alt",null,ranked.Candidate.LocalPath!,900,900,1,"image/png","png",new string('A',64),null,1,"test",DateTimeOffset.UtcNow));
        public Task ApplyPreparedManualAsync(Game game,VisualAssetLogicalType type,AutomaticVisualAssetSelection selection,CancellationToken ct=default){Applied++;if(type==VisualAssetLogicalType.Icon)game.IconPath=selection.AssetPath;game.UserEditedMetadataFields.Add(GameMultimediaSelectionService.Field(type));return Task.CompletedTask;}
        public Task<bool> RestoreAutomaticAsync(Game game,VisualAssetLogicalType type,CancellationToken ct=default)=>Task.FromResult(false);
        public void CleanupUncommitted(Guid id){}
    }
    private static T Field<T>(object value,string name)=>(T)value.GetType().GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(value)!;
    private static async Task Until(Func<bool> condition){var deadline=DateTime.UtcNow.AddSeconds(8);while(!condition()&&DateTime.UtcNow<deadline)await Task.Delay(10);Assert.True(condition());}
    private static IEnumerable<T> Walk<T>(DependencyObject parent)where T:DependencyObject{for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){var c=VisualTreeHelper.GetChild(parent,i);if(c is T v)yield return v;foreach(var child in Walk<T>(c))yield return child;}}
    private static async Task<(ConsoleAddGameView View,Window Host)> OpenOnGame(FakeLibrary library,string root)
    {
        var paths=new AppPaths(false,explicitDataRoot:Path.Combine(root,"profile"));
        var view=new ConsoleAddGameView(library,paths,[],null,null,null,new GameMetadataAssistant([]));
        var host=new Window{Content=view,Width=1280,Height=720,Left=-10000,ShowActivated=false,ShowInTaskbar=false};host.Show();await view.OpenAsync();Field<ConsoleFileBrowserView>(view,"browser").Close();
        Set(view,"game",new Game{Name="Ficticio"});Set(view,"installation",new GameInstallation{LaunchPath=Path.Combine(root,"Ficticio.exe")});Set(view,"analysis",new GameCandidate{SuggestedName="Ficticio",SourcePath=Path.Combine(root,"Ficticio.exe")});
        return (view,host);
    }
    private static void Show(ConsoleAddGameView view,string method)=>typeof(ConsoleAddGameView).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(view,null);
    private static string Focused(ConsoleAddGameView view)=>(string)Field<List<Button>>(view,"actions")[Field<int>(view,"focus")].ToolTip;
    private static string FreshRoot(string name){var root=Path.Combine(Path.GetTempPath(),name,Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);return root;}

    [Fact] public void ARememberedSaveFolderIsSuggestedFirstAndOnlyUsedWhenChosen()
    {
        var root=FreshRoot("SynCore-Wizard-Remembered");
        WpfTestHost.Run(async()=>
        {
            var library=new FakeLibrary(false){Remembered=new RememberedGameSetup("Ficticio",root,null,null)};
            var (view,host)=await OpenOnGame(library,root);using var owned=view;
            Show(view,"ShowSavePage");await Until(()=>Field<List<Button>>(view,"actions").Any(button=>((string)button.ToolTip).StartsWith("Usar la carpeta recordada")));
            Assert.StartsWith("Usar la carpeta recordada · "+root,Focused(view));Assert.Null(Field<string?>(view,"savePath"));Assert.Contains("existe en este equipo",Field<TextBlock>(view,"message").Text);
            view.HandleAction(ConsoleAction.Down);Assert.Equal("Elegir carpeta de partidas",Focused(view));view.HandleAction(ConsoleAction.Down);Assert.StartsWith("No conozco la ruta",Focused(view));
            view.HandleAction(ConsoleAction.Up);view.HandleAction(ConsoleAction.Up);view.HandleAction(ConsoleAction.Accept);
            Assert.True(Field<bool>(view,"final"));Assert.Equal(root,Field<string?>(view,"savePath"));Assert.Equal(0,library.Saves);
            view.HandleAction(ConsoleAction.Back);Assert.Equal(2,Field<int>(view,"wizardPage"));Assert.StartsWith("Continuar con esta carpeta",Focused(view));
            host.Close();
        });
    }

    [Fact] public void TechnicalSettingsStayBehindAdvancedAndContinueComesFirst()
    {
        var root=FreshRoot("SynCore-Wizard-Advanced");
        WpfTestHost.Run(async()=>
        {
            var (view,host)=await OpenOnGame(new FakeLibrary(false),root);using var owned=view;
            Show(view,"ShowReview");await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
            var actions=Field<List<Button>>(view,"actions");
            Assert.Equal("Continuar",Focused(view));Assert.DoesNotContain(actions,button=>((string)button.ToolTip).StartsWith("Argumentos"));
            view.HandleAction(ConsoleAction.Down);Assert.StartsWith("Nombre:",Focused(view));view.HandleAction(ConsoleAction.Down);Assert.Equal("Opciones avanzadas",Focused(view));
            view.HandleAction(ConsoleAction.Accept);
            Assert.Equal("Ocultar opciones avanzadas",Focused(view));Assert.Contains(actions,button=>((string)button.ToolTip).StartsWith("Argumentos"));
            view.HandleAction(ConsoleAction.Down);Assert.StartsWith("Argumentos",Focused(view));view.HandleAction(ConsoleAction.Right);Assert.StartsWith("Carpeta de trabajo",Focused(view));
            view.HandleAction(ConsoleAction.Down);Assert.Equal("Volver",Focused(view));view.HandleAction(ConsoleAction.Right);Assert.Equal("Cancelar",Focused(view));
            host.UpdateLayout();var footer=Field<TextBlock>(view,"message").TranslatePoint(new Point(),view).Y;
            foreach(var button in actions)Assert.True(button.TransformToAncestor(view).TransformBounds(new Rect(button.RenderSize)).Bottom<=footer+1,(string)button.ToolTip);
            host.Close();
        });
    }

    [Theory]
    [InlineData("setup.exe",true)][InlineData("Setup_Game.exe",true)][InlineData("unins000.exe",true)][InlineData("UnityCrashHandler64.exe",true)]
    [InlineData("CrashReportClient.exe",true)][InlineData("vc_redist.x64.exe",true)][InlineData("DXSETUP.exe",true)]
    [InlineData("Launcher.exe",false)][InlineData("GameUpdater.exe",false)][InlineData("SetupShop.exe",false)][InlineData("Aviassembly.exe",false)]
    public void OnlyKnownInstallersAndToolsAreTreatedAsHelpers(string name,bool helper)=>Assert.Equal(helper,ConsoleFileBrowser.IsHelperProgram(@"C:\Juegos\"+name));

    [Fact] public void TheBrowserHidesHelpersAndCanShowEverything()
    {
        var root=FreshRoot("SynCore-Browser-Helpers");var games=Directory.CreateDirectory(Path.Combine(root,"juegos")).FullName;
        foreach(var name in new[]{"Aviassembly.exe","setup.exe","unins000.exe"})File.WriteAllText(Path.Combine(games,name),"never execute");
        WpfTestHost.Run(async()=>
        {
            var (view,host)=await OpenOnGame(new FakeLibrary(false),root);using var owned=view;
            var browser=Field<ConsoleFileBrowserView>(view,"browser");await browser.OpenAsync();await browser.NavigateAsync(games);
            await Until(()=>browser.VisibleCount==1);Assert.Contains("2 instaladores o herramientas ocultos",Field<TextBlock>(browser,"status").Text);
            typeof(ConsoleFileBrowserView).GetMethod("ToggleHelpers",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(browser,null);
            await Until(()=>browser.VisibleCount==3);Assert.DoesNotContain("ocultos",Field<TextBlock>(browser,"status").Text);
            Assert.Contains(Field<Button[]>(browser,"optionButtons"),button=>(string)button.ToolTip=="Ocultar instaladores y herramientas");
            host.Close();
        });
    }

    [Theory][InlineData(3,false)][InlineData(80,true)]
    public void TheBrowserShowsAScrollBarOnlyWhenThereIsMoreContent(int files,bool expected)
    {
        var root=FreshRoot("SynCore-Browser-Scroll");var games=Directory.CreateDirectory(Path.Combine(root,"juegos")).FullName;
        for(var i=0;i<files;i++)File.WriteAllText(Path.Combine(games,$"Juego{i:000}.exe"),"never execute");
        WpfTestHost.Run(async()=>
        {
            var (view,host)=await OpenOnGame(new FakeLibrary(false),root);using var owned=view;
            var browser=Field<ConsoleFileBrowserView>(view,"browser");await browser.OpenAsync();await browser.NavigateAsync(games);
            await Until(()=>browser.VisibleCount==files);host.UpdateLayout();
            var bar=Field<ConsolePageIndicator>(browser,"pageIndicator");Assert.Equal(expected?Visibility.Visible:Visibility.Collapsed,bar.Visibility);
            if(expected)
            {
                Assert.Equal(0,bar.Page);browser.HandleAction(ConsoleAction.End);Assert.Equal(1,bar.Page);
                Assert.True(bar.ActualHeight>100,$"Barra: {bar.ActualHeight}");
            }
            host.Close();
        });
    }

    private sealed class FakeLibrary(bool duplicate):IConsoleAddGameLibrary
    {
        private readonly List<LibraryGameItem> games=[];private readonly Game existing=new(){Name="Existing"};public int Saves;
        public IReadOnlyList<LibraryGameItem> LibraryGames=>games;
        public Task<GameCandidate> InspectManualAsync(string path)=>Task.FromResult(new GameCandidate{SuggestedName="Ficticio",SourcePath=path,LaunchPath=path,ResolvedExecutablePath=path,Kind=LaunchTargetKind.Executable,DuplicateGameId=duplicate?existing.Id:null});
        public (Game Game,GameInstallation Installation) CreateDraft(GameCandidate candidate){var g=new Game{Name=candidate.SuggestedName};return(g,new GameInstallation{GameId=g.Id,LaunchPath=candidate.SourcePath,ExecutablePath=candidate.SourcePath});}
        public Task<Game?> FindGameByExternalIdentityAsync(string provider,string id)=>Task.FromResult<Game?>(null);
        public Task<Game?> GetMatchedGameAsync(Guid id)=>Task.FromResult<Game?>(duplicate?existing:null);
        public Task<Game?> FindRestorableGameAsync(Game game)=>Task.FromResult<Game?>(null);
        public Task<bool> IsInstalledOnThisDeviceAsync(Guid id)=>Task.FromResult(duplicate);
        public Task RestoreGameAsync(Game game,GameInstallation installation)=>throw new InvalidOperationException("Not expected");
        public Task LinkRecoveredGameAsync(Game game,GameInstallation installation)=>throw new InvalidOperationException("Not expected");
        public Task SaveGameAsync(Game game,GameInstallation installation){Saves++;games.Add(new(game,installation));return Task.CompletedTask;}
        public Task RefreshAsync()=>Task.CompletedTask;
        public Task<SaveProfileAssociationResult> AssociateSaveAsync(Guid id,string path,bool confirm)=>throw new InvalidOperationException("No real saves");
        public Task<JunctionResult> PrepareJunctionAsync(SaveProfile profile)=>throw new InvalidOperationException("No real junctions");
        public RememberedGameSetup? Remembered;
        public Task<RememberedGameSetup?> FindRememberedSetupAsync(Game game)=>Task.FromResult(Remembered);
    }
}
