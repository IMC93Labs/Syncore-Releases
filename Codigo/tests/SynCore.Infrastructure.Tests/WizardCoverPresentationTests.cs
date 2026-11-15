using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class WizardCoverPresentationTests
{
    [Fact] public void AutomaticCoverFromVisualSearchReplacesMissingMetadataAndManualChoicePersists()=>WpfTestHost.Run(async()=>
    {
        using var context=new Context();var game=new Game{Name="Juego ficticio sin portada en metadatos"};var wizard=context.Wizard(game);var candidate=new GameCandidate{SuggestedName=game.Name};
        Show(wizard,candidate,false);Assert.Null(((Image)wizard.FindName("CandidateCover")).Source);
        var source=context.Image("automatic.png",System.Drawing.Color.DarkGreen);
        await context.Selector.SelectAndApplyAsync(game,new GameMetadata{CoverPath=source},null,null,null);
        Assert.NotNull(game.CoverPath);Show(wizard,candidate,true);Assert.Equal(game.CoverPath,candidate.PreviewImagePath);
        Assert.NotNull(((Image)wizard.FindName("CandidateCover")).Source);Assert.Equal(Visibility.Collapsed,((TextBlock)wizard.FindName("CandidateCoverPlaceholder")).Visibility);Assert.DoesNotContain(nameof(Game.CoverPath),game.UserEditedMetadataFields);
        var manual=context.Image("manual.png",System.Drawing.Color.DarkBlue);
        await GameMultimediaSelectionService.ApplyAsync(game,[new(VisualAssetLogicalType.Cover,LocalSourcePath:manual)],context.Selector,new LibraryAssetService(context.Paths));
        Call(wizard,"LoadPreview");Show(wizard,candidate,true);Assert.NotNull(((Image)wizard.FindName("PreviewCover")).Source);Call(wizard,"ApplyPreview");
        var db=new SqliteDatabase(context.Paths);await db.InitializeAsync();var repository=new GameRepository(db);await repository.UpsertAsync(game);var stored=await repository.GetAsync(game.Id);
        Assert.Equal(game.CoverPath,stored!.CoverPath);Assert.Contains(nameof(Game.CoverPath),stored.UserEditedMetadataFields);Assert.Equal(File.ReadAllBytes(manual),File.ReadAllBytes(stored.CoverPath!));
        typeof(AddGameWizardWindow).GetField("committed",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(wizard,true);wizard.Close();
    });
    [Fact] public void MissingCoverOpensCoverPickerWithAlternativesAndEveryTabKeepsDarkText()=>WpfTestHost.Run(async()=>
    {
        using var context=new Context();var game=new Game{Name="Juego ficticio con alternativas"};var source=context.Image("candidate.png",System.Drawing.Color.DarkRed);
        var ranks=Enumerable.Range(0,23).Select(n=>new RankedVisualCandidate(new(VisualAssetLogicalType.Cover,"fixture",n.ToString(),"cover",null,source,600,900,"image/png",false,0,[]),1,"fixture")).ToArray();
        context.Catalog.SetRankings(game.Id,new Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>{{VisualAssetLogicalType.Cover,ranks}});
        var main=new MainWindow(new MainViewModel(true),true){ShowActivated=false,Left=-10000};main.Show();var wizard=context.Wizard(game);wizard.Owner=main;wizard.Show();await wizard.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        var session=(AddGameDraftMultimediaSession)typeof(AddGameWizardWindow).GetField("draftMultimedia",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(wizard)!;await session.RefreshAsync(null,null);
        var guard=typeof(AddGameWizardWindow).GetField("mediaActivationGuard",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(wizard)!;guard.GetType().GetMethod("Arm")!.Invoke(guard,[TimeSpan.Zero]);
        bool opened=false;Exception? failure=null;
        _=wizard.Dispatcher.BeginInvoke(()=>
        {
            var picker=Application.Current.Windows.OfType<VisualCandidatePickerWindow>().Single();
            try
            {
                opened=true;Assert.Equal("Portada",((TextBlock)picker.FindName("CurrentTypeText")).Text);Assert.True(picker.Candidates.Count>=23);
                foreach(var name in new[]{"BackgroundTypeButton","CoverTypeButton","LogoTypeButton","IconTypeButton","CoverTypeButton"})
                {
                    var button=(Button)picker.FindName(name);button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));picker.UpdateLayout();Assert.Same(picker.FindResource("Pc.DialogPrimary"),button.Style);
                    var label=Descendants<TextBlock>(button).Single();Assert.Equal(Color.FromRgb(7,16,8),((SolidColorBrush)label.Foreground).Color);
                }
            }
            catch(Exception ex){failure=ex;}
            finally{picker.Close();}
        },DispatcherPriority.Background);
        Call(wizard,"OpenArtworkViewer",null,"Portada",nameof(Game.CoverPath));Assert.True(opened);Assert.Null(failure);Assert.Null(game.CoverPath);wizard.Close();main.Close();
    });
    [Fact] public void SelectingCandidateRefreshesItsCoverAfterVisualProviderFinishes()=>WpfTestHost.Run(async()=>
    {
        using var context=new Context();var game=new Game{Name="Juego ficticio con proveedor visual"};var source=context.Image("provider.png",System.Drawing.Color.DarkGoldenrod);var wizard=context.Wizard(game,source);wizard.Show();
        var candidate=new GameCandidate{SuggestedName=game.Name,IsManualConfiguration=true};var list=(ListBox)wizard.FindName("CandidateList");list.ItemsSource=new[]{candidate};list.SelectedItem=candidate;
        await wizard.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        Assert.Equal(source,game.CoverPath);Assert.NotNull(((Image)wizard.FindName("CandidateCover")).Source);Assert.Equal(source,candidate.PreviewImagePath);Assert.Equal(Visibility.Collapsed,((TextBlock)wizard.FindName("CandidateCoverPlaceholder")).Visibility);wizard.Close();
    });
    private static void Show(AddGameWizardWindow window,GameCandidate candidate,bool draft)=>Call(window,"ShowCandidate",candidate,new GameMetadata(),"Ficha ficticia",draft);
    private static object? Call(object target,string name,params object?[] args)=>target.GetType().GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(target,args);
    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject{for(var n=0;n<VisualTreeHelper.GetChildrenCount(root);n++){var child=VisualTreeHelper.GetChild(root,n);if(child is T match)yield return match;foreach(var nested in Descendants<T>(child))yield return nested;}}
    private sealed class Context:IDisposable
    {
        internal AppPaths Paths{get;}internal AutomaticVisualSelectionCatalog Catalog{get;}internal UnifiedVisualAssetSelector Selector{get;}
        internal Context(){Paths=new(false,Path.Combine(Path.GetTempPath(),"syncore-cover-"+Guid.NewGuid().ToString("N")));Paths.EnsureDirectories();Catalog=new(Paths);Selector=new(new HttpClient(),Paths,Catalog,NullLogger<UnifiedVisualAssetSelector>.Instance);}
        internal AddGameWizardWindow Wizard(Game game,string? automaticCover=null)=>new(game,new GameInstallation(),new GameCandidate{SuggestedName=game.Name},[],new Theme(),Paths,new Refresh(Selector,automaticCover),Selector,new LibraryAssetService(Paths));
        internal string Image(string name,System.Drawing.Color color){var file=Path.Combine(Paths.Root,name);using var bitmap=new System.Drawing.Bitmap(600,900);using(var graphics=System.Drawing.Graphics.FromImage(bitmap))graphics.Clear(color);bitmap.Save(file,System.Drawing.Imaging.ImageFormat.Png);return file;}
        public void Dispose(){try{Directory.Delete(Paths.Root,true);}catch{}}
    }
    private sealed class Refresh(IUnifiedVisualAssetSelector selector,string? automaticCover=null):IGameMultimediaRefreshService{public Task<GameMultimediaRefreshResult> RefreshAsync(Game game,GameMetadata? steamMetadata=null,string? executableIcon=null,CancellationToken ct=default){if(automaticCover is not null)game.CoverPath=automaticCover;var ranks=selector.GetRankings(game.Id);return Task.FromResult(new GameMultimediaRefreshResult(false,false,ranks.Values.Sum(r=>r.Count),ranks));}}
    private sealed class Theme:IWindowThemeService{public void Attach(Window window)=>PcDialogPresentation.Attach(window);}
}
