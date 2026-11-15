using SynCore.Core;
using SynCore.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class CoverAutomaticScoringV1014Rc14Tests
{
    [Fact]
    public void GoodOfficialSteamCoverBeatsEquivalentMaterialGrid()
    {
        var official=Candidate("steam","cover",600,900,0,[]);var material=Candidate("steamgriddb","Grid",600,900,1,["style:material"]);var ranked=UnifiedVisualAssetScorer.Rank(VisualAssetLogicalType.Cover,[material,official]);
        Assert.Same(official,ranked[0].Candidate);Assert.Equal(2,ranked.Count);Assert.Contains("provider=steam",ranked[0].Reason);Assert.Contains("style=material",ranked[1].Reason);Assert.Contains("600x900",ranked[0].Reason);
    }

    [Fact]
    public void HighQualityAlternateGridCanBeatOfficialSteamCover()
    {
        var official=Candidate("steam","cover",600,900,0,[]);var alternate=Candidate("steamgriddb","Grid",1200,1800,1,["style:alternate","official"]);var ranked=UnifiedVisualAssetScorer.Rank(VisualAssetLogicalType.Cover,[official,alternate]);
        Assert.Same(alternate,ranked[0].Candidate);Assert.Contains("style=alternate",ranked[0].Reason);
    }

    [Fact]
    public void PenalizedStylesRemainAvailableInTheManualTopEight()
    {
        var values=new[]{Candidate("steam","cover",600,900,0,[]),Candidate("steamgriddb","Grid",600,900,.9,["style:material"]),Candidate("steamgriddb","Grid",600,900,.8,["style:blurred"]),Candidate("steamgriddb","Grid",600,900,.7,["style:no_logo"])};var ranked=UnifiedVisualAssetScorer.Rank(VisualAssetLogicalType.Cover,values).Take(8).ToArray();
        Assert.Equal(4,ranked.Length);Assert.All(values,value=>Assert.Contains(ranked,item=>ReferenceEquals(item.Candidate,value)));
    }

    [Fact]
    public async Task TheGamesDbWithoutFanartCreatesNoFalseBackgroundCandidateAndManualOverrideSurvives()
    {
        using var root=new TemporaryDirectory();var paths=new AppPaths(false,root.Path);paths.EnsureDirectories();var selector=new UnifiedVisualAssetSelector(new HttpClient(new RejectingHandler()),paths,new AutomaticVisualSelectionCatalog(paths),NullLogger<UnifiedVisualAssetSelector>.Instance);var manual="manual-cover.png";var game=new Game{Name="Sin Fanart",CoverPath=manual,UserEditedMetadataFields=new(StringComparer.OrdinalIgnoreCase){nameof(Game.CoverPath)}};var gamesDb=new TheGamesDbCandidateSet(7,game.Name,DateTimeOffset.UtcNow,[new("thegamesdb",1,TheGamesDbAssetType.Cover,"https://cdn.example/cover.jpg",null,600,900,"image/jpeg","boxart",false)]);
        var result=await selector.SelectAndApplyAsync(game,null,null,gamesDb,null);
        Assert.Empty(result.Rankings[VisualAssetLogicalType.FullscreenBackground]);Assert.Equal(manual,game.CoverPath);Assert.Single(result.Rankings[VisualAssetLogicalType.Cover]);
    }

    private static UnifiedVisualCandidate Candidate(string provider,string source,int width,int height,double providerScore,IReadOnlyList<string> tags)=>new(VisualAssetLogicalType.Cover,provider,Guid.NewGuid().ToString("N"),source,"https://cdn.example/cover.png",null,width,height,"image/png",false,providerScore,tags);
    private sealed class RejectingHandler:HttpMessageHandler{protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>throw new InvalidOperationException("No debe descargar candidatos no seleccionados.");}
    private sealed class TemporaryDirectory:IDisposable{public TemporaryDirectory(){Path=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"gsh-cover-rc14-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path);}public string Path{get;}public void Dispose(){try{Directory.Delete(Path,true);}catch{}}}
}
