using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using SynCore.Core;
using SynCore.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
#pragma warning disable CA1416

namespace SynCore.Infrastructure.Tests;

public sealed class VisualCandidatePickerV1014Rc9Tests
{
    [Fact]
    public void ExpandedRankingRemainsOrderedAndSurvivesApplicationRestart()
    {
        using var root=new TemporaryDirectory();var paths=Paths(root.Path);var gameId=Guid.NewGuid();var values=Enumerable.Range(0,30).Select(index=>Ranked(VisualAssetLogicalType.Cover,index,100-index)).ToArray();new AutomaticVisualSelectionCatalog(paths).SetRankings(gameId,new Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>{{VisualAssetLogicalType.Cover,values}});var restored=new AutomaticVisualSelectionCatalog(paths).GetRankings(gameId)[VisualAssetLogicalType.Cover];Assert.Equal(UnifiedVisualAssetScorer.MaximumRankedCandidates,restored.Count);Assert.Equal(Enumerable.Range(0,UnifiedVisualAssetScorer.MaximumRankedCandidates).Select(value=>value.ToString()),restored.Select(value=>value.Candidate.ProviderAssetId));
    }

    [Theory]
    [InlineData(VisualAssetLogicalType.Cover)]
    [InlineData(VisualAssetLogicalType.FullscreenBackground)]
    [InlineData(VisualAssetLogicalType.Logo)]
    public async Task ConfirmedCandidateAppliesOnlyItsTypeAndPersistsManualOverride(VisualAssetLogicalType type)
    {
        using var root=new TemporaryDirectory();var selector=Selector(root.Path);var game=new Game{Name="Fixture",CoverPath="old-cover",BackgroundPath="old-background",LogoPath="old-logo"};var before=(game.CoverPath,game.BackgroundPath,game.LogoPath);var prepared=Assert.IsType<AutomaticVisualAssetSelection>(await selector.PrepareCandidateAsync(game.Id,type,Ranked(type,1,100)));Assert.Equal(before,(game.CoverPath,game.BackgroundPath,game.LogoPath));await selector.ApplyPreparedManualAsync(game,type,prepared);Assert.Contains(Field(type),game.UserEditedMetadataFields);Assert.Equal(prepared.AssetPath,Value(game,type));if(type!=VisualAssetLogicalType.Cover)Assert.Equal(before.CoverPath,game.CoverPath);if(type!=VisualAssetLogicalType.FullscreenBackground)Assert.Equal(before.BackgroundPath,game.BackgroundPath);if(type!=VisualAssetLogicalType.Logo)Assert.Equal(before.LogoPath,game.LogoPath);
    }

    [Fact]
    public async Task RestoreAutomaticRemovesOverrideAndReappliesBestRankedCandidate()
    {
        using var root=new TemporaryDirectory();var paths=Paths(root.Path);var catalog=new AutomaticVisualSelectionCatalog(paths);var selector=Selector(paths,catalog);var game=new Game{Name="Fixture",BackgroundPath="manual",UserEditedMetadataFields=new(StringComparer.OrdinalIgnoreCase){nameof(Game.BackgroundPath)}};catalog.SetRankings(game.Id,new Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>{{VisualAssetLogicalType.FullscreenBackground,[Ranked(VisualAssetLogicalType.FullscreenBackground,1,95),Ranked(VisualAssetLogicalType.FullscreenBackground,2,90)]}});Assert.True(await selector.RestoreAutomaticAsync(game,VisualAssetLogicalType.FullscreenBackground));Assert.DoesNotContain(nameof(Game.BackgroundPath),game.UserEditedMetadataFields);Assert.NotEqual("manual",game.BackgroundPath);
    }

    [Fact]
    public async Task LogicalTypesCannotBeMixedByManualPicker()
    {
        using var root=new TemporaryDirectory();var selector=Selector(root.Path);Assert.Null(await selector.PrepareCandidateAsync(Guid.NewGuid(),VisualAssetLogicalType.Cover,Ranked(VisualAssetLogicalType.Logo,1,100)));Assert.Null(await selector.PrepareCandidateAsync(Guid.NewGuid(),VisualAssetLogicalType.Logo,Ranked(VisualAssetLogicalType.Cover,2,100)));
    }

    [Fact]
    public void PickerUsesThumbnailsAndDoesNotExposeTechnicalScores()
    {
        var root=FindCodigo();var model=File.ReadAllText(Path.Combine(root,"src","SynCore.App","VisualCandidatePickerWindow.xaml.cs"));var view=File.ReadAllText(Path.Combine(root,"src","SynCore.App","VisualCandidatePickerWindow.xaml"));Assert.Contains("value.ThumbnailUrl",model);Assert.Contains("PrepareCandidateAsync",model);Assert.DoesNotContain("InternalScore",view);Assert.DoesNotContain("ProviderScore",view);
    }

    [Fact]
    public void LegacyProfileWithoutRankingRemainsCompatible()
    {
        using var root=new TemporaryDirectory();Assert.Empty(new AutomaticVisualSelectionCatalog(Paths(root.Path)).GetRankings(Guid.NewGuid()));
    }

    [Fact]
    public void IconRankingsRemainAvailableToThePickerAfterRestart()
    {
        using var root=new TemporaryDirectory();var paths=Paths(root.Path);var gameId=Guid.NewGuid();var icon=Ranked(VisualAssetLogicalType.Icon,7,90);new AutomaticVisualSelectionCatalog(paths).SetRankings(gameId,new Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>{{VisualAssetLogicalType.Icon,[icon]}});var restored=new AutomaticVisualSelectionCatalog(paths).GetRankings(gameId);Assert.Equal("7",Assert.Single(restored[VisualAssetLogicalType.Icon]).Candidate.ProviderAssetId);
    }

    private static UnifiedVisualAssetSelector Selector(string root){var paths=Paths(root);return Selector(paths,new AutomaticVisualSelectionCatalog(paths));}
    private static UnifiedVisualAssetSelector Selector(AppPaths paths,AutomaticVisualSelectionCatalog catalog)=>new(new HttpClient(new ImageHandler()),paths,catalog,NullLogger<UnifiedVisualAssetSelector>.Instance);
    private static RankedVisualCandidate Ranked(VisualAssetLogicalType type,int id,double score)
    {
        var (width,height,source)=type switch{VisualAssetLogicalType.Cover=>(600,900,"Grid"),VisualAssetLogicalType.Logo=>(1200,400,"ClearLogo"),_=>(1920,1080,"fanart")};var candidate=new UnifiedVisualCandidate(type,"thegamesdb",id.ToString(),source,$"https://cdn.example/{type}-{id}.png",null,width,height,"image/png",type==VisualAssetLogicalType.Logo,1,[],true,$"https://cdn.example/thumb-{id}.png");return new(candidate,score,$"score {score}");
    }
    private static string Field(VisualAssetLogicalType type)=>type switch{VisualAssetLogicalType.Cover=>nameof(Game.CoverPath),VisualAssetLogicalType.FullscreenBackground=>nameof(Game.BackgroundPath),_=>nameof(Game.LogoPath)};
    private static string? Value(Game game,VisualAssetLogicalType type)=>type switch{VisualAssetLogicalType.Cover=>game.CoverPath,VisualAssetLogicalType.FullscreenBackground=>game.BackgroundPath,_=>game.LogoPath};
    private static AppPaths Paths(string root){var paths=new AppPaths(false,root);paths.EnsureDirectories();return paths;}
    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}
    private sealed class ImageHandler:HttpMessageHandler{protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){var logo=request.RequestUri!.AbsolutePath.Contains("Logo",StringComparison.OrdinalIgnoreCase);var cover=request.RequestUri.AbsolutePath.Contains("Cover",StringComparison.OrdinalIgnoreCase);using var bitmap=new Bitmap(cover?600:logo?1200:1920,cover?900:logo?400:1080,PixelFormat.Format32bppArgb);using(var graphics=Graphics.FromImage(bitmap))graphics.Clear(logo?Color.Transparent:Color.DarkBlue);using var stream=new MemoryStream();bitmap.Save(stream,ImageFormat.Png);return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new ByteArrayContent(stream.ToArray())});}}
    private sealed class TemporaryDirectory:IDisposable{public TemporaryDirectory(){Path=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"gsh-picker-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path);}public string Path{get;}public void Dispose(){try{Directory.Delete(Path,true);}catch{}}}
}
