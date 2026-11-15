using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class BackgroundSemanticScoringV1014Rc10Tests
{
    [Fact]
    public void SteamLibraryHeroBeatsPageBackgroundAndScreenshotDespiteTheirSixteenByNineRatio()
    {
        var hero=Candidate(VisualAssetLogicalType.Hero,"steam","library_hero",3840,1240);
        var page=Candidate(VisualAssetLogicalType.FullscreenBackground,"steam","page_background",1438,810);
        var screenshot=Candidate(VisualAssetLogicalType.FullscreenBackground,"steam","screenshot",1920,1080);
        var ranked=UnifiedVisualAssetScorer.Rank(VisualAssetLogicalType.FullscreenBackground,[page,screenshot,hero]);
        Assert.Same(hero,ranked[0].Candidate);Assert.True(ranked[0].InternalScore>ranked[1].InternalScore);
    }

    [Fact]
    public void RelevantFanartCanBeatLibraryHeroButResolutionAloneCannot()
    {
        var hero=Candidate(VisualAssetLogicalType.Hero,"steam","library_hero",3840,1240);
        var fanart=Candidate(VisualAssetLogicalType.FullscreenBackground,"thegamesdb","fanart",1920,1080);
        var generic4K=Candidate(VisualAssetLogicalType.FullscreenBackground,"steam","page_background",3840,2160);
        var ranked=UnifiedVisualAssetScorer.Rank(VisualAssetLogicalType.FullscreenBackground,[generic4K,hero,fanart]);
        Assert.Same(fanart,ranked[0].Candidate);Assert.Same(hero,ranked[1].Candidate);Assert.Same(generic4K,ranked[2].Candidate);
    }

    [Fact]
    public void HighRankedSteamGridDbHeroCanCompeteWithoutAspectRatioDominating()
    {
        var hero=Candidate(VisualAssetLogicalType.Hero,"steam","library_hero",3840,1240);
        var external=Candidate(VisualAssetLogicalType.Hero,"steamgriddb","Hero",3840,1240,1);
        var generic=Candidate(VisualAssetLogicalType.FullscreenBackground,"steam","page_background",3840,2160);
        var ranked=UnifiedVisualAssetScorer.Rank(VisualAssetLogicalType.FullscreenBackground,[generic,hero,external]);
        Assert.Same(external,ranked[0].Candidate);Assert.Same(hero,ranked[1].Candidate);
    }

    [Fact]
    public void TopEightRemainsSortedAfterSemanticScoring()
    {
        var values=Enumerable.Range(0,10).Select(index=>Candidate(VisualAssetLogicalType.FullscreenBackground,"thegamesdb",index==9?"fanart":"screenshot",1920+index,1080,index/10d)).ToArray();
        var ranked=UnifiedVisualAssetScorer.Rank(VisualAssetLogicalType.FullscreenBackground,values).Take(8).ToArray();
        Assert.Equal(8,ranked.Length);Assert.Equal(ranked.OrderByDescending(value=>value.InternalScore).Select(value=>value.InternalScore),ranked.Select(value=>value.InternalScore));Assert.Same(values[9],ranked[0].Candidate);
    }

    private static UnifiedVisualCandidate Candidate(VisualAssetLogicalType type,string provider,string source,int width,int height,double providerScore=0)=>new(type,provider,Guid.NewGuid().ToString("N"),source,"https://cdn.example/asset.jpg",null,width,height,"image/jpeg",false,providerScore,[]);
}
