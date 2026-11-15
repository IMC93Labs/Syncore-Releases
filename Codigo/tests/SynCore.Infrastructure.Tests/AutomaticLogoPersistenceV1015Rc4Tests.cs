using System.Drawing;
using System.Drawing.Imaging;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
#pragma warning disable CA1416

namespace SynCore.Infrastructure.Tests;

public sealed class AutomaticLogoPersistenceV1015Rc4Tests
{
    [Theory]
    [InlineData("ACE COMBAT™ 7: SKIES UNKNOWN",91006)]
    [InlineData("Red Dead Redemption 2",21765)]
    public async Task AutomaticWinnerIsMaterializedAndPersistedForExistingGames(string name,long assetId)
    {
        using var root=new TemporaryDirectory();var bytes=LogoBytes();var paths=Paths(root.Path);var game=new Game{Name=name};var games=new MemoryGames(game);var selector=Selector(paths,games,bytes);var service=new GameMultimediaRefreshService([],new LogoProvider(assetId),new EmptyTheGamesDb(),selector);

        await service.RefreshAsync(game);

        var stored=await games.GetAsync(game.Id);Assert.NotNull(stored);Assert.False(string.IsNullOrWhiteSpace(stored!.LogoPath));Assert.Equal(game.LogoPath,stored.LogoPath);Assert.True(File.Exists(stored.LogoPath));Assert.Equal(bytes,await File.ReadAllBytesAsync(stored.LogoPath!));Assert.DoesNotContain(nameof(Game.LogoPath),stored.UserEditedMetadataFields);
    }

    [Fact]
    public async Task ManualLogoIsNeverReplacedByRescrape()
    {
        using var root=new TemporaryDirectory();var paths=Paths(root.Path);var manual=Path.Combine(root.Path,"manual.png");await File.WriteAllBytesAsync(manual,LogoBytes(Color.Cyan));var game=new Game{Name="Manual",LogoPath=manual,UserEditedMetadataFields=new(StringComparer.OrdinalIgnoreCase){nameof(Game.LogoPath)}};var games=new MemoryGames(game);var selector=Selector(paths,games,LogoBytes(Color.Magenta));var service=new GameMultimediaRefreshService([],new LogoProvider(7),new EmptyTheGamesDb(),selector);

        await service.RefreshAsync(game);

        var stored=await games.GetAsync(game.Id);Assert.Equal(manual,game.LogoPath);Assert.Equal(manual,stored!.LogoPath);Assert.Contains(nameof(Game.LogoPath),stored.UserEditedMetadataFields);
    }

    [Fact]
    public async Task RestoreAutomaticPersistsCurrentWinnerAndRemovesOverrideImmediately()
    {
        using var root=new TemporaryDirectory();var bytes=LogoBytes(Color.White);var paths=Paths(root.Path);var manual=Path.Combine(root.Path,"manual.png");await File.WriteAllBytesAsync(manual,LogoBytes(Color.Red));var game=new Game{Name="Restore",LogoPath=manual,UserEditedMetadataFields=new(StringComparer.OrdinalIgnoreCase){nameof(Game.LogoPath)}};var games=new MemoryGames(game);var selector=Selector(paths,games,bytes);
        await selector.SelectAndApplyAsync(game,null,new LogoProvider(99).Candidates,null,null);

        Assert.True(await selector.RestoreAutomaticAsync(game,VisualAssetLogicalType.Logo));

        var stored=await games.GetAsync(game.Id);Assert.NotNull(stored);Assert.Equal(game.LogoPath,stored!.LogoPath);Assert.NotEqual(manual,stored.LogoPath);Assert.DoesNotContain(nameof(Game.LogoPath),stored.UserEditedMetadataFields);Assert.Equal(bytes,await File.ReadAllBytesAsync(stored.LogoPath!));
    }

    [Fact]
    public async Task DraftGameIsNotInsertedBeforeTheAddWizardSavesIt()
    {
        using var root=new TemporaryDirectory();var paths=Paths(root.Path);var games=new MemoryGames();var selector=Selector(paths,games,LogoBytes());var draft=new Game{Name="Draft"};

        await selector.SelectAndApplyAsync(draft,null,new LogoProvider(123).Candidates,null,null);

        Assert.NotNull(draft.LogoPath);Assert.Null(await games.GetAsync(draft.Id));
    }

    private static UnifiedVisualAssetSelector Selector(AppPaths paths,IGameRepository games,byte[] bytes)=>new(new HttpClient(new ImageHandler(bytes)),paths,new AutomaticVisualSelectionCatalog(paths),NullLogger<UnifiedVisualAssetSelector>.Instance,games);
    private static AppPaths Paths(string root){var paths=new AppPaths(false,root);paths.EnsureDirectories();return paths;}
    private static byte[] LogoBytes(Color? color=null){using var bitmap=new Bitmap(800,320,PixelFormat.Format32bppArgb);using(var graphics=Graphics.FromImage(bitmap)){graphics.Clear(Color.Transparent);using var brush=new SolidBrush(color??Color.FromArgb(190,255,255,255));graphics.FillRectangle(brush,80,70,640,180);}using var stream=new MemoryStream();bitmap.Save(stream,ImageFormat.Png);return stream.ToArray();}

    private sealed class LogoProvider(long assetId):ISteamGridDbVisualProvider
    {
        public SteamGridDbCandidateSet Candidates { get; }=new(null,"Fixture",DateTimeOffset.UtcNow,[new("steamgriddb",assetId,SteamGridDbAssetType.Logo,$"https://cdn.example/{assetId}.png",null,800,320,"image/png",9,["official"])]);
        public Task<bool> IsConfiguredAsync(CancellationToken ct=default)=>Task.FromResult(true);
        public Task<SteamGridDbCandidateSet?> DiscoverAsync(string? steamAppId,string gameName,CancellationToken ct=default)=>Task.FromResult<SteamGridDbCandidateSet?>(Candidates);
    }
    private sealed class EmptyTheGamesDb:ITheGamesDbVisualProvider{public Task<bool> IsConfiguredAsync(CancellationToken ct=default)=>Task.FromResult(false);public Task<TheGamesDbCandidateSet?> DiscoverAsync(string gameName,CancellationToken ct=default)=>Task.FromResult<TheGamesDbCandidateSet?>(null);}
    private sealed class ImageHandler(byte[] bytes):HttpMessageHandler{protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new ByteArrayContent(bytes)});}
    private sealed class MemoryGames:IGameRepository
    {
        private readonly Dictionary<Guid,Game> values=[];public MemoryGames(params Game[] games){foreach(var game in games)values[game.Id]=Clone(game);}
        public Task<IReadOnlyList<Game>> GetAllAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<Game>>(values.Values.Select(Clone).ToArray());
        public Task<IReadOnlyList<Game>> QueryAsync(GameQuery query,CancellationToken ct=default)=>GetAllAsync(ct);
        public Task<Game?> GetAsync(Guid id,CancellationToken ct=default)=>Task.FromResult(values.TryGetValue(id,out var value)?Clone(value):null);
        public Task UpsertAsync(Game value,CancellationToken ct=default){values[value.Id]=Clone(value);return Task.CompletedTask;}
        public Task DeleteRecordAsync(Guid id,CancellationToken ct=default){values.Remove(id);return Task.CompletedTask;}
        public Task<int> CountAsync(CancellationToken ct=default)=>Task.FromResult(values.Count);
        private static Game Clone(Game game)=>JsonSerializer.Deserialize<Game>(JsonSerializer.Serialize(game))!;
    }
    private sealed class TemporaryDirectory:IDisposable{public TemporaryDirectory(){Path=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"gsh-logo-persist-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path);}public string Path{get;}public void Dispose(){try{Directory.Delete(Path,true);}catch{}}}
}
