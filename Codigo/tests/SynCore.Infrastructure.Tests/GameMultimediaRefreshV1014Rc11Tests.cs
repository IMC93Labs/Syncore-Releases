using System.Drawing;
using System.Drawing.Imaging;
using SynCore.Core;
using SynCore.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
#pragma warning disable CA1416

namespace SynCore.Infrastructure.Tests;

public sealed class GameMultimediaRefreshV1014Rc11Tests
{
    [Fact]
    public async Task LegacyAceCombatPageBackgroundIsReevaluatedAndOfficialLibraryHeroWins()
    {
        using var root=new TemporaryDirectory();var paths=Paths(root.Path);var old=Image(root.Path,"page-background.png",1438,810);var hero=Image(root.Path,"library-hero.png",3840,1240);var provider=new SteamProvider(new GameMetadata{ProviderId="steam-public",ExternalId="502500",BackgroundPath=hero,BackgroundSourceUrl="https://cdn.example/library_hero_2x.jpg"});var catalog=new AutomaticVisualSelectionCatalog(paths);var service=Service(paths,catalog,provider);var id=Guid.NewGuid();var game=new Game{Id=id,Name="ACE COMBAT™ 7: SKIES UNKNOWN",MetadataProviderId="steam-public",MetadataExternalId="502500",BackgroundPath=old,FullscreenBackgroundPath=old,TrackedPlayTime=TimeSpan.FromHours(12),TotalSessionCount=9};
        var result=await service.RefreshAsync(game);
        Assert.True(result.AssetsChanged);Assert.Equal(id,game.Id);Assert.Equal(TimeSpan.FromHours(12),game.TrackedPlayTime);Assert.Equal(9,game.TotalSessionCount);Assert.Equal(hero,game.BackgroundPath);Assert.Null(game.FullscreenBackgroundPath);Assert.Equal("library_hero",result.Rankings[VisualAssetLogicalType.FullscreenBackground][0].Candidate.SourceKind);Assert.Equal(1,provider.RefreshCalls);
        var restored=new AutomaticVisualSelectionCatalog(paths).GetRankings(id);Assert.Single(restored[VisualAssetLogicalType.FullscreenBackground]);
    }

    [Fact]
    public async Task ManualOverrideSurvivesRescrapeWhileAlternativesAreUpdated()
    {
        using var root=new TemporaryDirectory();var paths=Paths(root.Path);var manual=Image(root.Path,"manual.png",1920,1080);var hero=Image(root.Path,"hero.png",3840,1240);var catalog=new AutomaticVisualSelectionCatalog(paths);var game=new Game{Name="Manual",MetadataProviderId="steam-public",MetadataExternalId="1",BackgroundPath=manual,UserEditedMetadataFields=new(StringComparer.OrdinalIgnoreCase){nameof(Game.BackgroundPath)}};
        var result=await Service(paths,catalog,new SteamProvider(new GameMetadata{BackgroundPath=hero,BackgroundSourceUrl="https://cdn.example/library_hero.jpg"})).RefreshAsync(game);
        Assert.Equal(manual,game.BackgroundPath);Assert.Contains(nameof(Game.BackgroundPath),game.UserEditedMetadataFields);Assert.Single(result.Rankings[VisualAssetLogicalType.FullscreenBackground]);Assert.True(result.CandidatesChanged);
    }

    [Fact]
    public async Task OfflineOptionalProviderDoesNotBlockSteamRescrape()
    {
        using var root=new TemporaryDirectory();var paths=Paths(root.Path);var hero=Image(root.Path,"hero.png",1920,620);var service=new GameMultimediaRefreshService([new SteamProvider(new GameMetadata{BackgroundPath=hero,BackgroundSourceUrl="https://cdn.example/library_hero.jpg"})],new FailingSteamGridDb(),new EmptyTheGamesDb(),Selector(paths,new AutomaticVisualSelectionCatalog(paths)));var game=new Game{Name="Offline external",MetadataProviderId="steam-public",MetadataExternalId="7"};
        var result=await service.RefreshAsync(game);Assert.Equal(hero,game.BackgroundPath);Assert.True(result.CandidateCount>0);
    }

    [Fact]
    public async Task ConfiguredProvidersAreRequeriedAndContributeToTheNewTopEight()
    {
        using var root=new TemporaryDirectory();var paths=Paths(root.Path);var steam=Image(root.Path,"steam-hero.png",1920,620);var grid=new ConfiguredSteamGridDb();var gamesDb=new ConfiguredTheGamesDb();var selector=new UnifiedVisualAssetSelector(new HttpClient(new ImageHandler()),paths,new AutomaticVisualSelectionCatalog(paths),NullLogger<UnifiedVisualAssetSelector>.Instance);var service=new GameMultimediaRefreshService([new SteamProvider(new GameMetadata{BackgroundPath=steam,BackgroundSourceUrl="https://cdn.example/library_hero.jpg"})],grid,gamesDb,selector);var game=new Game{Name="Providers",MetadataProviderId="steam-public",MetadataExternalId="8"};
        var result=await service.RefreshAsync(game);var providers=result.Rankings[VisualAssetLogicalType.FullscreenBackground].Select(value=>value.Candidate.Provider).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(1,grid.DiscoverCalls);Assert.Equal(1,gamesDb.DiscoverCalls);Assert.Contains("steam",providers);Assert.Contains("steamgriddb",providers);Assert.Contains("thegamesdb",providers);
    }

    [Fact]
    public async Task AddGameAndRescrapeUseTheSamePipelineRankingAndWinner()
    {
        using var root=new TemporaryDirectory();var paths=Paths(root.Path);var hero=Image(root.Path,"official-library-hero.png",3840,1240);var steamMetadata=new GameMetadata{ProviderId="steam-public",ExternalId="502500",OfficialTitle="ACE COMBAT™ 7: SKIES UNKNOWN",BackgroundPath=hero,BackgroundSourceUrl="https://cdn.example/library_hero_2x.jpg"};var provider=new SteamProvider(steamMetadata);var grid=new ConfiguredSteamGridDb();var gamesDb=new ConfiguredTheGamesDb();var addService=new GameMultimediaRefreshService([provider],grid,gamesDb,new UnifiedVisualAssetSelector(new HttpClient(new ImageHandler()),paths,new AutomaticVisualSelectionCatalog(paths),NullLogger<UnifiedVisualAssetSelector>.Instance));var rescrapeService=new GameMultimediaRefreshService([provider],grid,gamesDb,new UnifiedVisualAssetSelector(new HttpClient(new ImageHandler()),paths,new AutomaticVisualSelectionCatalog(paths),NullLogger<UnifiedVisualAssetSelector>.Instance));var added=new Game{Name=steamMetadata.OfficialTitle!,MetadataProviderId="steam-public",MetadataExternalId="502500"};var existing=new Game{Name=steamMetadata.OfficialTitle!,MetadataProviderId="steam-public",MetadataExternalId="502500"};
        var addResult=await addService.RefreshAsync(added,steamMetadata);var rescrapeResult=await rescrapeService.RefreshAsync(existing);
        var addWinner=addResult.Rankings[VisualAssetLogicalType.FullscreenBackground][0].Candidate;var rescrapeWinner=rescrapeResult.Rankings[VisualAssetLogicalType.FullscreenBackground][0].Candidate;
        Assert.Equal((rescrapeWinner.Provider,rescrapeWinner.ProviderAssetId,rescrapeWinner.SourceKind),(addWinner.Provider,addWinner.ProviderAssetId,addWinner.SourceKind));Assert.Equal(rescrapeResult.Rankings[VisualAssetLogicalType.FullscreenBackground].Select(value=>(value.Candidate.Provider,value.Candidate.ProviderAssetId,value.Candidate.SourceKind)),addResult.Rankings[VisualAssetLogicalType.FullscreenBackground].Select(value=>(value.Candidate.Provider,value.Candidate.ProviderAssetId,value.Candidate.SourceKind)));Assert.True(File.Exists(added.BackgroundPath??added.FullscreenBackgroundPath));Assert.True(File.Exists(existing.BackgroundPath??existing.FullscreenBackgroundPath));
    }

    [Fact]
    public void AddGameUsesSharedRefreshServiceWithoutApplyingTheFirstSteamVisualDirectly()
    {
        var codigo=FindCodigo();var wizard=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","AddGameWizardWindow.xaml.cs"));var main=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","MainWindow.xaml.cs"));
        Assert.Contains("IGameMultimediaRefreshService? multimediaRefresh",wizard);Assert.Contains("GameMetadataMerger.ApplyWithoutVisualAssets",wizard);Assert.Contains("draftMultimedia.RefreshAsync(steamMetadata,analysis.IconPath,ct)",wizard);Assert.DoesNotContain("DiscoverOptionalVisualsAsync",wizard,StringComparison.Ordinal);Assert.DoesNotContain("SelectAndApplyAsync(Game",wizard,StringComparison.Ordinal);Assert.Contains("paths,multimediaRefresh",main);
    }

    [Fact]
    public void EditorAndContextMenuUseTheSameRefreshService()
    {
        var codigo=FindCodigo();var editor=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","GameEditorWindow.xaml.cs"));var view=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","GameEditorWindow.xaml"));var main=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","MainWindow.xaml.cs"));
        Assert.Contains("Content=\"Actualizar multimedia\"",view);Assert.Contains("multimediaRefresh.RefreshAsync(model.Game,ct:token)",editor);Assert.DoesNotContain("Add(\"Actualizar multimedia\",UpdateGameMultimedia_Click)",main);Assert.Contains("Buscando nuevas imágenes…",editor);
    }

    [Fact]
    public async Task AGameFoundByItsExactTitleKeepsThatStoreIdentity()
    {
        using var root=new TemporaryDirectory();var paths=Paths(root.Path);var hero=Image(root.Path,"hero.png",1920,620);
        var provider=new SteamProvider(new GameMetadata{ProviderId="steam-public",ExternalId="436780",BackgroundPath=hero,BackgroundSourceUrl="https://cdn.example/library_hero.jpg"}){Results=[new GameCandidate{SuggestedName="Tavern Keeper",ProviderId="steam-public",ExternalId="436780"}]};
        var game=new Game{Name="Tavern Keeper"};
        await Service(paths,new AutomaticVisualSelectionCatalog(paths),provider).RefreshAsync(game);
        Assert.Equal("steam-public",game.MetadataProviderId);Assert.Equal("436780",game.MetadataExternalId);
    }

    private static GameMultimediaRefreshService Service(AppPaths paths,AutomaticVisualSelectionCatalog catalog,IGameMetadataProvider provider)=>new([provider],new EmptySteamGridDb(),new EmptyTheGamesDb(),Selector(paths,catalog));
    private static UnifiedVisualAssetSelector Selector(AppPaths paths,AutomaticVisualSelectionCatalog catalog)=>new(new HttpClient(),paths,catalog,NullLogger<UnifiedVisualAssetSelector>.Instance);
    private static string Image(string root,string name,int width,int height){var path=Path.Combine(root,name);using var bitmap=new Bitmap(width,height,PixelFormat.Format32bppArgb);using(var graphics=Graphics.FromImage(bitmap))graphics.Clear(Color.DarkBlue);bitmap.Save(path,ImageFormat.Png);return path;}
    private static AppPaths Paths(string root){var paths=new AppPaths(false,root);paths.EnsureDirectories();return paths;}
    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}

    private sealed class SteamProvider(GameMetadata metadata):IRefreshableGameMetadataProvider
    {
        public IReadOnlyList<GameCandidate> Results{get;init;}=[];public string ProviderId=>"steam-public";public int RefreshCalls{get;private set;}
        public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default)=>Task.FromResult(Results);
        public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default)=>Task.FromResult<GameMetadata?>(metadata);
        public Task<GameMetadata?> RefreshDetailsAsync(string externalId,IProgress<MetadataLookupProgress>? progress=null,CancellationToken ct=default){RefreshCalls++;return Task.FromResult<GameMetadata?>(metadata);}
    }
    private sealed class EmptySteamGridDb:ISteamGridDbVisualProvider{public Task<bool> IsConfiguredAsync(CancellationToken ct=default)=>Task.FromResult(false);public Task<SteamGridDbCandidateSet?> DiscoverAsync(string? steamAppId,string gameName,CancellationToken ct=default)=>Task.FromResult<SteamGridDbCandidateSet?>(null);}
    private sealed class FailingSteamGridDb:ISteamGridDbVisualProvider{public Task<bool> IsConfiguredAsync(CancellationToken ct=default)=>Task.FromResult(true);public Task<SteamGridDbCandidateSet?> DiscoverAsync(string? steamAppId,string gameName,CancellationToken ct=default)=>Task.FromException<SteamGridDbCandidateSet?>(new HttpRequestException("offline"));}
    private sealed class EmptyTheGamesDb:ITheGamesDbVisualProvider{public Task<bool> IsConfiguredAsync(CancellationToken ct=default)=>Task.FromResult(false);public Task<TheGamesDbCandidateSet?> DiscoverAsync(string gameName,CancellationToken ct=default)=>Task.FromResult<TheGamesDbCandidateSet?>(null);}
    private sealed class ConfiguredSteamGridDb:ISteamGridDbVisualProvider{public int DiscoverCalls{get;private set;}public Task<bool> IsConfiguredAsync(CancellationToken ct=default)=>Task.FromResult(true);public Task<SteamGridDbCandidateSet?> DiscoverAsync(string? steamAppId,string gameName,CancellationToken ct=default){DiscoverCalls++;return Task.FromResult<SteamGridDbCandidateSet?>(new(steamAppId,gameName,DateTimeOffset.UtcNow,[new("steamgriddb",1,SteamGridDbAssetType.Hero,"https://cdn.example/grid-hero.png",null,1920,1080,"image/png",9,[])]));}}
    private sealed class ConfiguredTheGamesDb:ITheGamesDbVisualProvider{public int DiscoverCalls{get;private set;}public Task<bool> IsConfiguredAsync(CancellationToken ct=default)=>Task.FromResult(true);public Task<TheGamesDbCandidateSet?> DiscoverAsync(string gameName,CancellationToken ct=default){DiscoverCalls++;return Task.FromResult<TheGamesDbCandidateSet?>(new(1,gameName,DateTimeOffset.UtcNow,[new("thegamesdb",2,TheGamesDbAssetType.FullscreenBackground,"https://cdn.example/fanart.png",null,1920,1080,"image/png","fanart",false)]));}}
    private sealed class ImageHandler:HttpMessageHandler{protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){using var bitmap=new Bitmap(1920,1080,PixelFormat.Format32bppArgb);using(var graphics=Graphics.FromImage(bitmap))graphics.Clear(Color.DarkBlue);using var stream=new MemoryStream();bitmap.Save(stream,ImageFormat.Png);return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new ByteArrayContent(stream.ToArray())});}}
    private sealed class TemporaryDirectory:IDisposable{public TemporaryDirectory(){Path=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"gsh-rescrape-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path);}public string Path{get;}public void Dispose(){try{Directory.Delete(Path,true);}catch{}}}
}
