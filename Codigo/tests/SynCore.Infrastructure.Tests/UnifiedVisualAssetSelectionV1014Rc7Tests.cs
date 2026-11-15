using System.Net;
using SynCore.Core;
using SynCore.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class UnifiedVisualAssetSelectionV1014Rc7Tests
{
    [Fact]
    public void Fanart1080BeatsUltraWideHeroAndFourKScreenShot()
    {
        var fanart=Candidate(VisualAssetLogicalType.FullscreenBackground,"thegamesdb","fanart",1920,1080);
        var hero=Candidate(VisualAssetLogicalType.Hero,"steamgriddb","Hero",3840,1240,1);
        var screenshot=Candidate(VisualAssetLogicalType.FullscreenBackground,"thegamesdb","screenshot",3840,2160);
        var ranked=UnifiedVisualAssetScorer.Rank(VisualAssetLogicalType.FullscreenBackground,[hero,screenshot,fanart]);
        Assert.Same(fanart,ranked[0].Candidate);Assert.True(ranked[0].InternalScore>ranked[1].InternalScore);Assert.Contains("1920x1080",ranked[0].Reason);
    }

    [Fact]
    public void EquivalentFourKFanartBeats1080FanartWithoutMakingResolutionPrimary()
    {
        var fullHd=Candidate(VisualAssetLogicalType.FullscreenBackground,"thegamesdb","fanart",1920,1080);
        var fourK=Candidate(VisualAssetLogicalType.FullscreenBackground,"thegamesdb","fanart",3840,2160);
        var ranked=UnifiedVisualAssetScorer.Rank(VisualAssetLogicalType.FullscreenBackground,[fullHd,fourK]);Assert.Same(fourK,ranked[0].Candidate);
    }

    [Fact]
    public void CoverRequiresVerticalTypeAndRanksCorrectGrid()
    {
        var vertical=Candidate(VisualAssetLogicalType.Cover,"steamgriddb","Grid",600,900,.8);
        var horizontal=Candidate(VisualAssetLogicalType.Cover,"steamgriddb","Grid",1920,1080,1);
        var hero=Candidate(VisualAssetLogicalType.Hero,"steamgriddb","Hero",600,900,1);
        var ranked=UnifiedVisualAssetScorer.Rank(VisualAssetLogicalType.Cover,[horizontal,hero,vertical]);Assert.Single(ranked);Assert.Same(vertical,ranked[0].Candidate);
    }

    [Fact]
    public void LogoAndIconNeverMixWithOtherLogicalTypesAndExecutableWins()
    {
        var clearLogo=Candidate(VisualAssetLogicalType.Logo,"thegamesdb","clearlogo",1200,400);
        var cover=Candidate(VisualAssetLogicalType.Cover,"thegamesdb","boxart",1200,1800);
        Assert.Equal([clearLogo],UnifiedVisualAssetScorer.Rank(VisualAssetLogicalType.Logo,[cover,clearLogo]).Select(value=>value.Candidate));
        var executable=Candidate(VisualAssetLogicalType.Icon,"executable","icon",256,256);var external=Candidate(VisualAssetLogicalType.Icon,"steamgriddb","Icon",512,512,1);Assert.Same(executable,UnifiedVisualAssetScorer.Rank(VisualAssetLogicalType.Icon,[external,executable])[0].Candidate);
    }

    [Fact]
    public void UnwantedTagsAreRejectedAndSteamRemainsFallbackWhenExternalProvidersFail()
    {
        var unsafeAsset=Candidate(VisualAssetLogicalType.FullscreenBackground,"steamgriddb","Hero",3840,2160,1,["nsfw"]);var steam=Candidate(VisualAssetLogicalType.Hero,"steam","hero",1920,1080);
        var ranked=UnifiedVisualAssetScorer.Rank(VisualAssetLogicalType.FullscreenBackground,[unsafeAsset,steam]);Assert.Single(ranked);Assert.Same(steam,ranked[0].Candidate);
    }

    [Fact]
    public void BothExternalProvidersContributeToOneDeterministicRanking()
    {
        var tgdb=Candidate(VisualAssetLogicalType.FullscreenBackground,"thegamesdb","fanart",2560,1440);var sgdb=Candidate(VisualAssetLogicalType.Hero,"steamgriddb","Hero",3840,1240,1);var steam=Candidate(VisualAssetLogicalType.Hero,"steam","hero",1920,620);
        var ranked=UnifiedVisualAssetScorer.Rank(VisualAssetLogicalType.FullscreenBackground,[steam,sgdb,tgdb]);Assert.Equal(3,ranked.Count);Assert.Same(tgdb,ranked[0].Candidate);
    }

    [Fact]
    public async Task ManualOverridesAreNeverDownloadedOrReplaced()
    {
        using var root=new TemporaryDirectory();var paths=Paths(root.Path);var calls=0;var selector=new UnifiedVisualAssetSelector(new HttpClient(new Handler(_=>{calls++;throw new InvalidOperationException("No debe descargar.");})),paths,new AutomaticVisualSelectionCatalog(paths),NullLogger<UnifiedVisualAssetSelector>.Instance);var game=new Game{Name="Manual",CoverPath="manual-cover",BackgroundPath="manual-background",LogoPath="manual-logo",IconPath="manual-icon",UserEditedMetadataFields=new(StringComparer.OrdinalIgnoreCase){nameof(Game.CoverPath),nameof(Game.BackgroundPath),nameof(Game.LogoPath),nameof(Game.IconPath)}};
        var external=new SteamGridDbCandidateSet("1","Manual",DateTimeOffset.UtcNow,[new("steamgriddb",1,SteamGridDbAssetType.Grid,"https://cdn.example/cover.png",null,600,900,"image/png",10,[])]);await selector.SelectAndApplyAsync(game,null,external,null,null);
        Assert.Equal(0,calls);Assert.Equal("manual-cover",game.CoverPath);Assert.Equal("manual-background",game.BackgroundPath);Assert.Equal("manual-logo",game.LogoPath);Assert.Equal("manual-icon",game.IconPath);
    }

    [Fact]
    public async Task LegacyProfileWithoutSelectionMetadataLoadsWithoutMigrationOrFailure()
    {
        using var root=new TemporaryDirectory();var catalog=new AutomaticVisualSelectionCatalog(Paths(root.Path));Assert.Null(await catalog.TryReadAsync(Guid.NewGuid(),VisualAssetLogicalType.FullscreenBackground));
    }

    private static UnifiedVisualCandidate Candidate(VisualAssetLogicalType type,string provider,string source,int width,int height,double providerScore=0,IReadOnlyList<string>? tags=null)=>new(type,provider,Guid.NewGuid().ToString("N"),source,"https://cdn.example/asset.png",null,width,height,"image/png",null,providerScore,tags??[]);
    private static AppPaths Paths(string root){var paths=new AppPaths(false,explicitDataRoot:root);paths.EnsureDirectories();return paths;}
    private sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> response):HttpMessageHandler{protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>Task.FromResult(response(request));}
    private sealed class TemporaryDirectory:IDisposable{public TemporaryDirectory(){Path=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"gsh-visual-selection-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path);}public string Path{get;}public void Dispose(){try{Directory.Delete(Path,true);}catch{}}}
}
