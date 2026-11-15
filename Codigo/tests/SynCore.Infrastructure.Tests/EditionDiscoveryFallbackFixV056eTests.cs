using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class EditionDiscoveryFallbackFixV056eTests
{
    [Fact] public async Task EmptySteamSearchResolvesEditionBaseThroughWikidataAndDirectAppId()
    {
        var steam=new EditionSteam();var wiki=new EditionWiki();var assistant=new GameMetadataAssistant([steam],wikidataResolver:wiki);
        var result=await assistant.SearchWithContextAsync("Grand Theft Auto V Legacy",Context());var legacy=Assert.Single(result.Candidates,value=>value.ExternalId=="271590");
        Assert.Contains("Grand Theft Auto V",wiki.Queries,StringComparer.OrdinalIgnoreCase);Assert.Equal("Grand Theft Auto V",legacy.SuggestedName);Assert.Equal("steam-public",legacy.ProviderId);Assert.Equal(1,result.OnlineResultCount);var details=Assert.IsType<GameMetadata>(await assistant.GetDetailsAsync(legacy));Assert.Contains("271590",steam.DetailIds);Assert.Equal("Grand Theft Auto V Legacy",details.OfficialTitle);
    }

    [Fact] public async Task EditionOnlyManualQueryUsesStrongLocalTitleAsContext()
    {
        var steam=new EditionSteam();var wiki=new EditionWiki();var result=await new GameMetadataAssistant([steam],wikidataResolver:wiki).SearchWithContextAsync("Legacy",Context());
        Assert.Contains(result.Candidates,value=>value.ExternalId=="271590");Assert.Contains(wiki.Queries,value=>value.Equals("Grand Theft Auto V",StringComparison.OrdinalIgnoreCase));
    }

    [Fact] public async Task EnhancedAndLegacyRemainIndependentWhenSteamReturnsOnlyEnhanced()
    {
        var steam=new EditionSteam(returnEnhanced:true);var result=await new GameMetadataAssistant([steam],wikidataResolver:new EditionWiki()).SearchWithContextAsync("Grand Theft Auto V Legacy",Context());var remote=result.Candidates.Where(value=>value.IsRemoteCandidate).ToArray();
        Assert.Contains(remote,value=>value.ExternalId=="271590");Assert.Contains(remote,value=>value.ExternalId=="3240220");Assert.Equal(2,remote.Select(value=>$"{value.ProviderId}|{value.ExternalId}").Distinct(StringComparer.OrdinalIgnoreCase).Count());Assert.Equal("271590",remote[0].ExternalId);
    }

    [Fact] public async Task IrrelevantSteamCandidateDoesNotPreventExactWikidataIdentity()
    {
        var steam=new EditionSteam(returnIrrelevant:true);var result=await new GameMetadataAssistant([steam],wikidataResolver:new EditionWiki()).SearchWithContextAsync("Grand Theft Auto V Legacy",Context());
        Assert.Equal("271590",result.Candidates.First(value=>value.IsRemoteCandidate).ExternalId);Assert.Contains(result.Candidates,value=>value.ExternalId=="999");
    }

    [Fact] public async Task AutomaticAnalysisAlsoAddsBetterEditionIdentity()
    {
        var steam=new EditionSteam(returnEnhanced:true);var result=await new GameMetadataAssistant([steam],wikidataResolver:new EditionWiki()).SearchForAnalysisAsync(Context());
        Assert.Equal("271590",result.Candidates.First(value=>value.IsRemoteCandidate).ExternalId);Assert.Contains(result.Candidates,value=>value.ExternalId=="3240220");
    }

    [Fact] public async Task TransientWikidataFailureIsNotRememberedAsAbsence()
    {
        var wiki=new FlakyWiki();var assistant=new GameMetadataAssistant([new EditionSteam()],wikidataResolver:wiki);await Assert.ThrowsAsync<MetadataProviderException>(()=>assistant.SearchWithContextAsync("Grand Theft Auto V Legacy",Context()));var retry=await assistant.SearchWithContextAsync("Grand Theft Auto V Legacy",Context());Assert.Contains(retry.Candidates,value=>value.ExternalId=="271590");Assert.Equal(2,wiki.Calls);
    }

    [Theory][InlineData("Project CARS 3","958400")][InlineData("MGSDelta","2417610")]
    public async Task ExistingIdentityFallbacksRemainAvailable(string query,string appId)
    {
        var result=await new GameMetadataAssistant([new RegressionSteam()]).SearchWithStatusAsync(query);Assert.Contains(result.Candidates,value=>value.ExternalId==appId);
    }

    [Fact] public void EditionSuffixesProduceGenericBaseVariants()
    {
        foreach(var value in new[]{"Legacy","Enhanced","Remastered","Definitive Edition","Complete Edition","GOTY","Game of the Year","Original","Classic"})Assert.Contains("Example Game",GameMetadataAssistant.BuildEditionIdentityQueries($"Example Game {value}"),StringComparer.OrdinalIgnoreCase);
    }

    private static GameCandidate Context()=>new(){SuggestedName="GTA V Legacy",ProductName="Grand Theft Auto V Legacy",FileDescription="Grand Theft Auto V Legacy",CompanyName="Rockstar Games",SourcePath=@"C:\Games\GTA V\GTA V.lnk",ResolvedTarget=@"C:\Games\GTA V\GTA5.exe",Kind=LaunchTargetKind.Shortcut};
    private static WikidataGameIdentity Identity()=>new("QGTA5","271590","Grand Theft Auto V",["GTA V"],"Rockstar North","Rockstar Games",new DateTimeOffset(2013,9,17,0,0,0,TimeSpan.Zero),["Windows"],null,null,120);

    private sealed class EditionWiki:IWikidataGameIdentityResolver
    {
        public IReadOnlyList<string> Queries{get;private set;}=[];public Task<WikidataGameIdentity?> ResolveAsync(IReadOnlyList<string> queries,string? companyName,int? year,CancellationToken ct=default){Queries=queries.ToArray();return Task.FromResult<WikidataGameIdentity?>(Identity());}
    }
    private sealed class FlakyWiki:IWikidataGameIdentityResolver
    {
        public int Calls{get;private set;}public Task<WikidataGameIdentity?> ResolveAsync(IReadOnlyList<string> queries,string? companyName,int? year,CancellationToken ct=default){Calls++;if(Calls==1)throw new MetadataProviderException(MetadataFailureKind.Network,"Temporal");return Task.FromResult<WikidataGameIdentity?>(Identity());}
    }
    private sealed class EditionSteam(bool returnEnhanced=false,bool returnIrrelevant=false):IGameMetadataProvider
    {
        public string ProviderId=>"steam-public";public List<string> DetailIds{get;}=[];
        public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default){if(returnIrrelevant)return Task.FromResult<IReadOnlyList<GameCandidate>>([new(){SuggestedName="Unrelated Cars Pack",ProviderId=ProviderId,ExternalId="999",MatchScore=.55}]);if(returnEnhanced)return Task.FromResult<IReadOnlyList<GameCandidate>>([new(){SuggestedName="Grand Theft Auto V Enhanced",ProviderId=ProviderId,ExternalId="3240220",MatchScore=.72,Developer="Rockstar Games"}]);return Task.FromResult<IReadOnlyList<GameCandidate>>([]);}
        public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default){DetailIds.Add(externalId);var title=externalId switch{"271590"=>"Grand Theft Auto V Legacy","3240220"=>"Grand Theft Auto V Enhanced","999"=>"Unrelated Cars Pack",_=>null};return Task.FromResult<GameMetadata?>(title is null?null:new(){OfficialTitle=title,ProviderId=ProviderId,ExternalId=externalId,Developer=externalId=="999"?"Other":"Rockstar Games",CoverPath="cover-"+externalId,BackgroundPath="hero-"+externalId,Description="description-"+externalId});}
    }
    private sealed class RegressionSteam:IGameMetadataProvider
    {
        public string ProviderId=>"steam-public";public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default){var normalized=GameMetadataAssistant.NormalizeSearchText(query);var id=normalized.Contains("PROJECT CARS",StringComparison.OrdinalIgnoreCase)?"958400":normalized.Contains("MGS",StringComparison.OrdinalIgnoreCase)||normalized.Contains("METAL GEAR",StringComparison.OrdinalIgnoreCase)?"2417610":null;return Task.FromResult<IReadOnlyList<GameCandidate>>(id is null?[]:[new(){SuggestedName=query,ProviderId=ProviderId,ExternalId=id,MatchScore=.98}]);}public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default)=>Task.FromResult<GameMetadata?>(null);
    }
}
