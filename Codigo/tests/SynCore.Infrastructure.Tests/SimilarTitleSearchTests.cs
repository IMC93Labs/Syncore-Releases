using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SimilarTitleSearchTests
{
    private static GameCandidate Result(string name,string id)=>new(){SuggestedName=name,ExternalId=id,ProviderId="steam-public"};

    private sealed class Store(IReadOnlyList<GameCandidate> similar,bool fails=false):IGameMetadataProvider,IFallbackGameMetadataSearchProvider
    {
        public int Fallbacks{get;private set;}
        public string ProviderId=>"steam-public";
        public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameCandidate>>([]);
        public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default)=>Task.FromResult<GameMetadata?>(null);
        public Task<IReadOnlyList<GameCandidate>> SearchFallbackAsync(string query,CancellationToken ct=default)
        {Fallbacks++;return fails?Task.FromException<IReadOnlyList<GameCandidate>>(new HttpRequestException("sin red")):Task.FromResult(similar);}
    }

    [Fact] public async Task MisspeltOrUnrelatedMainResultsAreCompletedWithSuggestions()
    {
        var store=new Store([Result("Tavern Keeper \U0001F37B","436780")]);
        Assert.Equal("436780",Assert.Single(await SimilarTitleSearch.CompleteAsync(store,"Tavern Keper",[])).ExternalId);
        var merged=await SimilarTitleSearch.CompleteAsync(store,"Tavern Keper",[Result("Otra cosa","1"),Result("Repetido","436780")]);
        Assert.Equal(new[]{"1","436780"},merged.Select(value=>value.ExternalId));
    }
    [Fact] public async Task TheMainResultIsEnoughWhenItCarriesTheTitleAndFailuresDoNotHideIt()
    {
        var store=new Store([Result("Ajeno","9")]);
        Assert.Single(await SimilarTitleSearch.CompleteAsync(store,"Juego",[Result("Juego\u2122","1")]));Assert.Equal(0,store.Fallbacks);
        Assert.Equal("1",Assert.Single(await SimilarTitleSearch.CompleteAsync(new Store([],fails:true),"Jueg",[Result("Juego","1")])).ExternalId);
    }

    private sealed class NoTheme:IWindowThemeService{public void Attach(Window window){}}
    private sealed class Media(IReadOnlyList<GameCandidate> results):IGameMultimediaRefreshService
    {
        public List<string> Searches{get;}=[];
        public List<string?> Refreshed{get;}=[];
        public Task<IReadOnlyList<GameCandidate>> SearchSimilarAsync(string query,CancellationToken ct=default){Searches.Add(query);return Task.FromResult(results);}
        public Task<GameMultimediaRefreshResult> RefreshAsync(Game game,GameMetadata? steamMetadata=null,string? executableIcon=null,CancellationToken ct=default)
        {Refreshed.Add(game.MetadataExternalId);return Task.FromResult(new GameMultimediaRefreshResult(false,false,0,new Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>()));}
    }

    [Fact] public void EditorSearchesWithTheTypedTextAndKeepsTheCardName()=>WpfTestHost.Run(()=>
    {
        var media=new Media([Result("Tavern Keeper \U0001F37B","436780"),Result("Tavern Keeper Demo","2")]);
        var window=new GameEditorWindow(new Game{Name="Mi taberna"},new GameInstallation(),null!,new NoTheme(),null,null,media);
        try
        {
            var box=(TextBox)window.FindName("MultimediaSearchBox");Assert.Equal("Mi taberna",box.Text);
            var offered=0;window.CandidateChooser=(_,results)=>{offered=results.Count;return null;};
            box.Text="Tavern Keeper";window.SearchByTextAsync().GetAwaiter().GetResult();
            Assert.Equal(2,offered);Assert.Null(window.Game.MetadataExternalId);Assert.Empty(media.Refreshed);
            window.CandidateChooser=(_,results)=>results[0];window.SearchByTextAsync().GetAwaiter().GetResult();
            Assert.Equal("436780",window.Game.MetadataExternalId);Assert.Equal("steam-public",window.Game.MetadataProviderId);
            Assert.Equal("Mi taberna",window.Game.Name);Assert.Equal(new[]{"436780"},media.Refreshed);Assert.Equal("Tavern Keeper",media.Searches[^1]);
        }
        finally{window.Close();}
    });
    [Fact] public void UpdatingAsksOnlyWhenNoResultCarriesTheCardName()=>WpfTestHost.Run(()=>
    {
        var media=new Media([Result("Tavern Keeper \U0001F37B","436780")]);
        var asked=0;
        var same=new GameEditorWindow(new Game{Name="Tavern Keeper"},new GameInstallation(),null!,new NoTheme(),null,null,media){CandidateChooser=(_,_)=>{asked++;return null;}};
        var misspelt=new GameEditorWindow(new Game{Name="Tavern Keper"},new GameInstallation(),null!,new NoTheme(),null,null,media){CandidateChooser=(_,_)=>{asked++;return null;}};
        try
        {
            Assert.True(same.EnsureStoreIdentityAsync(default).GetAwaiter().GetResult());Assert.Equal("436780",same.Game.MetadataExternalId);Assert.Equal(0,asked);
            Assert.False(misspelt.EnsureStoreIdentityAsync(default).GetAwaiter().GetResult());Assert.Equal(1,asked);Assert.Null(misspelt.Game.MetadataExternalId);
            var output=Environment.GetEnvironmentVariable("SYNCORE_EDITOR_SEARCH_OUTPUT");
            if(!string.IsNullOrWhiteSpace(output))
            {
                Directory.CreateDirectory(output);misspelt.Left=-10000;misspelt.ShowActivated=false;misspelt.Show();
                ((Button)misspelt.FindName("MultimediaTabButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));misspelt.UpdateLayout();
                var surface=(FrameworkElement)VisualTreeHelper.GetChild(misspelt,0);var bitmap=new RenderTargetBitmap((int)surface.ActualWidth,(int)surface.ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(surface);
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(Path.Combine(output,"editor-buscar.png"));png.Save(file);
            }
        }
        finally{same.Close();misspelt.Close();}
    });
}
