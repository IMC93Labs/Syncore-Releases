using SynCore.Core;
using SynCore.Infrastructure;
using System.Net;
using System.Text;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class GameEditionDiscoveryFixV056gTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v056g-"+Guid.NewGuid().ToString("N"));

    [Fact] public async Task BaseManualQueryCombinesSteamAndWikidataEditions()
    {
        var result=await Assistant().SearchWithContextAsync("Grand Theft Auto V",Context());AssertEditions(result);
    }

    [Fact] public async Task ManualAndAutomaticDiscoveryProduceSameLogicalEditionSet()
    {
        var manual=await Assistant().SearchWithContextAsync("Grand Theft Auto V",Context());var automatic=await Assistant().SearchForAnalysisAsync(Context());Assert.Equal(Ids(manual),Ids(automatic));
    }

    [Theory][InlineData("271590")][InlineData("3240220")]
    public async Task StoredPreferenceOnlyChangesRankingAndNeverRemovesOtherEdition(string preferred)
    {
        var paths=new AppPaths(false,Path.Combine(root,preferred));var store=new SteamIdentityCorrectionStore(paths);var analysis=Context();await store.RememberAsync(analysis,preferred);var entries=new List<string>();var assistant=new GameMetadataAssistant([new EditionSteam()],correctionStore:store,wikidataResolver:new EditionWiki(),diagnosticLog:entries.Add);var result=await assistant.SearchForAnalysisAsync(analysis);AssertEditions(result);Assert.Equal(preferred,result.Candidates.First(value=>value.IsRemoteCandidate).ExternalId);Assert.Contains(entries,value=>value.Contains($"StoredPreference=AppID {preferred}",StringComparison.Ordinal));
    }

    [Fact] public async Task FailedEditionDetailsDoNotRemoveItsStableIdentity()
    {
        var result=await Assistant(failLegacy:true).SearchWithContextAsync("Grand Theft Auto V",Context());AssertEditions(result);var legacy=result.Candidates.First(value=>value.ExternalId=="271590");Assert.Equal("Grand Theft Auto V Legacy",legacy.SuggestedName);
    }

    [Fact] public async Task DiagnosticLogReportsEveryDiscoveryStageAndAppId()
    {
        var entries=new List<string>();var result=await new GameMetadataAssistant([new EditionSteam()],wikidataResolver:new EditionWiki(),diagnosticLog:entries.Add).SearchWithContextAsync("Grand Theft Auto V",Context());AssertEditions(result);foreach(var stage in new[]{"Query=","SteamCandidates=","WikidataStarted=","WikidataEntity=","BaseAppIds=","RelatedEditionAppIds=","CandidatesBeforeFilter=","CandidatesAfterFilter=","FinalCandidates="})Assert.Contains(entries,value=>value.StartsWith(stage,StringComparison.Ordinal));Assert.Contains(entries,value=>value.Contains("271590",StringComparison.Ordinal));Assert.Contains(entries,value=>value.Contains("3240220",StringComparison.Ordinal));
    }

    [Fact] public async Task WikidataCacheStoresCandidateSetAndFiltersAccessories()
    {
        var paths=new AppPaths(false,Path.Combine(root,"cache"));var handler=new WikidataSetHandler();var resolver=new WikidataGameIdentityResolver(new HttpClient(handler),paths,TimeSpan.FromSeconds(1),TimeSpan.Zero,1,NoDelay);var first=await resolver.ResolveAllAsync(["Grand Theft Auto V"],"Rockstar Games",2013);Assert.Equal(["271590","3240220"],first.Select(value=>value.AppId).Order().ToArray());Assert.DoesNotContain(first,value=>value.Title.Contains("Soundtrack",StringComparison.OrdinalIgnoreCase));var cache=Assert.Single(Directory.EnumerateFiles(Path.Combine(paths.MetadataCacheDirectory,"WikidataIdentity"),"resolution-set-*.json"));Assert.Contains("271590",await File.ReadAllTextAsync(cache));Assert.Contains("3240220",await File.ReadAllTextAsync(cache));var offline=new WikidataSetHandler{Fail=true};var cached=await new WikidataGameIdentityResolver(new HttpClient(offline),paths,TimeSpan.FromMilliseconds(20),TimeSpan.Zero,1,NoDelay).ResolveAllAsync(["Grand Theft Auto V"],"Rockstar Games",2013);Assert.Equal(2,cached.Count);Assert.Equal(0,offline.Calls);
    }

    [Fact] public void StandardEditionUsesTheSameGenericBaseExpansion()=>Assert.Contains("Example Game",GameMetadataAssistant.BuildEditionIdentityQueries("Example Game Standard Edition"),StringComparer.OrdinalIgnoreCase);

    private GameMetadataAssistant Assistant(bool failLegacy=false)=>new([new EditionSteam(failLegacy)],wikidataResolver:new EditionWiki());
    private static string[] Ids(GameCandidateSearchResult result)=>result.Candidates.Where(value=>value.IsRemoteCandidate).Select(value=>value.ExternalId!).Order().ToArray();
    private static void AssertEditions(GameCandidateSearchResult result){var ids=Ids(result);Assert.Equal(["271590","3240220"],ids);Assert.Equal(2,ids.Distinct().Count());}
    private static GameCandidate Context()=>new(){SuggestedName="Grand Theft Auto V",ProductName="Grand Theft Auto V",FileDescription="Grand Theft Auto V",CompanyName="Rockstar Games",SourcePath=@"C:\Games\GTA V\GTA5.exe",ResolvedTarget=@"C:\Games\GTA V\GTA5.exe",Kind=LaunchTargetKind.Executable};
    private static WikidataGameIdentity Identity(string appId,string title,double score)=>new("Q"+appId,appId,title,[],"Rockstar North","Rockstar Games",new DateTimeOffset(2013,9,17,0,0,0,TimeSpan.Zero),["Windows"],null,null,score);
    private static Task NoDelay(TimeSpan _,CancellationToken ct){ct.ThrowIfCancellationRequested();return Task.CompletedTask;}
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    private sealed class EditionWiki:IWikidataGameIdentityResolver
    {
        private static readonly IReadOnlyList<WikidataGameIdentity> Values=[Identity("271590","Grand Theft Auto V Legacy",120),Identity("3240220","Grand Theft Auto V Enhanced",115)];public Task<WikidataGameIdentity?> ResolveAsync(IReadOnlyList<string> queries,string? companyName,int? year,CancellationToken ct=default)=>Task.FromResult<WikidataGameIdentity?>(Values[0]);public Task<IReadOnlyList<WikidataGameIdentity>> ResolveAllAsync(IReadOnlyList<string> queries,string? companyName,int? year,CancellationToken ct=default)=>Task.FromResult(Values);
    }
    private sealed class EditionSteam(bool failLegacy=false):IGameMetadataProvider
    {
        public string ProviderId=>"steam-public";public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameCandidate>>([new(){SuggestedName="Grand Theft Auto V Enhanced",ProviderId=ProviderId,ExternalId="3240220",MatchScore=.92}]);public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default){if(failLegacy&&externalId=="271590")return Task.FromResult<GameMetadata?>(null);return Task.FromResult<GameMetadata?>(new(){OfficialTitle=externalId=="271590"?"Grand Theft Auto V Legacy":"Grand Theft Auto V Enhanced",ProviderId=ProviderId,ExternalId=externalId,CoverPath="cover-"+externalId});}
    }
    private sealed class WikidataSetHandler:HttpMessageHandler
    {
        public bool Fail{get;set;}public int Calls{get;private set;}protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){Calls++;if(Fail)return Response(HttpStatusCode.ServiceUnavailable,"{}");var url=request.RequestUri!.AbsoluteUri;if(url.Contains("wbsearchentities",StringComparison.Ordinal))return Response(HttpStatusCode.OK,"{\"search\":[{\"id\":\"QBASE\"},{\"id\":\"QENH\"},{\"id\":\"QSOUND\"}]}");if(url.Contains("wbgetentities",StringComparison.Ordinal))return Response(HttpStatusCode.OK,Entities());return Response(HttpStatusCode.NotFound,"{}");}
        private static string Entities()=>"{\"entities\":{"+Game("QBASE","271590","Grand Theft Auto V Legacy",",\"P747\":[{\"mainsnak\":{\"datavalue\":{\"value\":{\"id\":\"QENH\"}}}}]")+","+Game("QENH","3240220","Grand Theft Auto V Enhanced","")+","+Game("QSOUND","999999","Grand Theft Auto V Soundtrack","")+"}}";
        private static string Game(string id,string appId,string title,string relation)=>$"\"{id}\":{{\"labels\":{{\"en\":{{\"value\":\"{title}\"}}}},\"claims\":{{\"P31\":[{{\"mainsnak\":{{\"datavalue\":{{\"value\":{{\"id\":\"Q7889\"}}}}}}}}],\"P1733\":[{{\"mainsnak\":{{\"datavalue\":{{\"value\":\"{appId}\"}}}}}}]{relation}}}}}";
        private static Task<HttpResponseMessage> Response(HttpStatusCode status,string value)=>Task.FromResult(new HttpResponseMessage(status){Content=new StringContent(value,Encoding.UTF8,"application/json")});
    }
}
