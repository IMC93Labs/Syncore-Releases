using SynCore.Core;
using SynCore.Infrastructure;
using System.Net;
using System.Text;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class WikidataIdentityFallbackV055bTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v055b-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ProjectCarsRetiredTitleResolvesThroughWikidataToStableSteamAppId()
    {
        var steam=new SteamFixture(searchProject:false);var wikidata=new FakeWikidata(Good());var assistant=new GameMetadataAssistant([steam],wikidataResolver:wikidata);var analysis=new GameCandidate{SuggestedName="p CARS 3",ProductName="Project CARS 3",FileDescription="Project CARS 3",CompanyName="Slightly Mad Studios Ltd",ResolvedTarget=Path.Combine("C:\\Games","Project CARS 3","pCARS3.exe")};var result=await assistant.SearchForAnalysisAsync(analysis);var candidate=result.Candidates[0];
        Assert.Equal("958400",candidate.ExternalId);Assert.Equal("Project CARS 3",candidate.SuggestedName);Assert.Equal("Slightly Mad Studios",candidate.Developer);Assert.Equal("Identificado mediante Wikidata · Steam AppID",candidate.DetectionSource);Assert.True(wikidata.Calls>0);
        var metadata=Assert.IsType<GameMetadata>(await assistant.GetDetailsAsync(candidate));Assert.Contains("958400",steam.Details);Assert.Equal("Resumen español de Project CARS 3.",metadata.Description);Assert.Equal("es",metadata.DescriptionLanguage);Assert.Contains("wikidata.org/wiki/QPCARS3",metadata.DeveloperSourceUrl);Assert.Contains("es.wikipedia.org",metadata.DescriptionSourceUrl);
    }

    [Fact]
    public async Task NonVideoGameAndInvalidAppIdAreDiscarded()
    {
        var nonGame=Resolver(new WikidataHandler(Entity("QPERSON","Q5","958400","Project CARS 3")));Assert.Null(await nonGame.ResolveAsync(["Project CARS 3"],null,null));
        var invalid=Resolver(new WikidataHandler(Entity("QBAD","Q7889","not-an-id","Project CARS 3")));Assert.Null(await invalid.ResolveAsync(["Project CARS 3"],null,null));
    }

    [Fact]
    public async Task DeveloperDisambiguatesEqualTitlesAndWikipediaProvidesSpanishDescription()
    {
        var handler=new WikidataHandler(AmbiguousEntities());var identity=Assert.IsType<WikidataGameIdentity>(await Resolver(handler).ResolveAsync(["Project CARS 3"],"Slightly Mad Studios Ltd",2020));Assert.Equal("QPCARS3",identity.EntityId);Assert.Equal("958400",identity.AppId);Assert.Equal("Slightly Mad Studios",identity.Developer);Assert.Equal("Resumen español de Project CARS 3.",identity.Description);Assert.Equal(2020,identity.ReleaseDate?.Year);Assert.Contains("Microsoft Windows",identity.Platforms);
    }

    [Fact]
    public async Task TransientFailureIsNotCachedAndSuccessfulResolutionIsCached()
    {
        var paths=new AppPaths(false,Path.Combine(root,"cache-profile"));var handler=new WikidataHandler(Entity("QPCARS3","Q7889","958400","Project CARS 3")){Fail=true};var resolver=new WikidataGameIdentityResolver(new HttpClient(handler),paths,TimeSpan.FromSeconds(1),TimeSpan.Zero,1,(_,_)=>Task.CompletedTask);await Assert.ThrowsAsync<MetadataProviderException>(()=>resolver.ResolveAsync(["Project CARS 3"],null,null));Assert.Empty(Directory.Exists(Path.Combine(paths.MetadataCacheDirectory,"WikidataIdentity"))?Directory.EnumerateFiles(Path.Combine(paths.MetadataCacheDirectory,"WikidataIdentity")):[]);
        handler.Fail=false;Assert.NotNull(await resolver.ResolveAsync(["Project CARS 3"],null,null));var calls=handler.Calls;var offline=new WikidataHandler(""){Fail=true};var cached=new WikidataGameIdentityResolver(new HttpClient(offline),paths,TimeSpan.FromSeconds(1),TimeSpan.Zero,1,(_,_)=>Task.CompletedTask);Assert.NotNull(await cached.ResolveAsync(["Project CARS 3"],null,null));Assert.Equal(0,offline.Calls);Assert.True(calls>0);
    }

    [Fact]
    public async Task ExistingMgsRdrAceAndManualAppIdDoNotInvokeWikidata()
    {
        var steam=new SteamFixture(searchProject:true);var wiki=new FakeWikidata(Good());var assistant=new GameMetadataAssistant([steam],wikidataResolver:wiki);
        foreach(var query in new[]{"Metal Gear Solid Delta Snake Eater","Red Dead Redemption 2","ACE COMBAT 7 SKIES UNKNOWN","2417610"})Assert.True((await assistant.SearchWithStatusAsync(query)).Candidates[0].IsRemoteCandidate);Assert.Equal(0,wiki.Calls);
    }

    [Fact]
    public async Task ContradictorySteamDetailsDoNotReplaceConfirmedWikidataIdentity()
    {
        var assistant=new GameMetadataAssistant([new WrongTitleSteam()],wikidataResolver:new FakeWikidata(Good()));var result=await assistant.SearchWithStatusAsync("Project CARS 3");Assert.Equal(1,result.OnlineResultCount);var candidate=Assert.Single(result.Candidates,value=>value.IsRemoteCandidate);var metadata=Assert.IsType<GameMetadata>(await assistant.GetDetailsAsync(candidate));Assert.Equal("Project CARS 3",metadata.OfficialTitle);Assert.Equal("958400",metadata.ExternalId);
    }

    private WikidataGameIdentityResolver Resolver(HttpMessageHandler handler)=>new(new HttpClient(handler),new AppPaths(false,Path.Combine(root,Guid.NewGuid().ToString("N"))),TimeSpan.FromSeconds(1),TimeSpan.Zero,1,(_,_)=>Task.CompletedTask);
    private static WikidataGameIdentity Good()=>new("QPCARS3","958400","Project CARS 3",[],"Slightly Mad Studios","Bandai Namco Entertainment",new DateTimeOffset(2020,8,28,0,0,0,TimeSpan.Zero),["Microsoft Windows"],"Resumen español de Project CARS 3.","https://es.wikipedia.org/wiki/Project_CARS_3",120);
    private static string Entity(string id,string instance,string appId,string title)=>$"{{\"entities\":{{\"{id}\":{{\"labels\":{{\"es\":{{\"value\":\"{title}\"}}}},\"claims\":{{\"P31\":[{{\"mainsnak\":{{\"datavalue\":{{\"value\":{{\"id\":\"{instance}\"}}}}}}}}],\"P1733\":[{{\"mainsnak\":{{\"datavalue\":{{\"value\":\"{appId}\"}}}}}}]}}}}}}}}";
    private static string AmbiguousEntities()=>"{\"entities\":{"+
        "\"QOTHER\":{"+GameBody("111","QOTHERDEV")+"},"+
        "\"QPCARS3\":{"+GameBody("958400","QSMS",true)+"}"+
        "}}";
    private static string GameBody(string appId,string developer,bool full=false)=>$"\"labels\":{{\"es\":{{\"value\":\"Project CARS 3\"}}}},\"claims\":{{\"P31\":[{{\"mainsnak\":{{\"datavalue\":{{\"value\":{{\"id\":\"Q7889\"}}}}}}}}],\"P1733\":[{{\"mainsnak\":{{\"datavalue\":{{\"value\":\"{appId}\"}}}}}}],\"P178\":[{{\"mainsnak\":{{\"datavalue\":{{\"value\":{{\"id\":\"{developer}\"}}}}}}}}]"+(full?",\"P400\":[{\"mainsnak\":{\"datavalue\":{\"value\":{\"id\":\"QWINDOWS\"}}}}],\"P577\":[{\"mainsnak\":{\"datavalue\":{\"value\":{\"time\":\"+2020-08-28T00:00:00Z\"}}}}]":"")+"},\"sitelinks\":{\"eswiki\":{\"title\":\"Project CARS 3\"}}";
    private static string Labels()=>"{\"entities\":{\"QSMS\":{\"labels\":{\"es\":{\"value\":\"Slightly Mad Studios\"}}},\"QOTHERDEV\":{\"labels\":{\"es\":{\"value\":\"Otro estudio\"}}},\"QWINDOWS\":{\"labels\":{\"es\":{\"value\":\"Microsoft Windows\"}}}}}";
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    private sealed class FakeWikidata(WikidataGameIdentity? value):IWikidataGameIdentityResolver
    {
        public int Calls { get; private set; }public Task<WikidataGameIdentity?> ResolveAsync(IReadOnlyList<string> queries,string? companyName,int? year,CancellationToken ct=default){Calls++;return Task.FromResult(value);}
    }
    private sealed class SteamFixture(bool searchProject):IGameMetadataProvider
    {
        public string ProviderId=>"steam-public";public List<string> Details { get; }=[];
        public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default){string? id=query.Contains("Metal Gear Solid",StringComparison.OrdinalIgnoreCase)?"2417610":query.Contains("Red Dead Redemption",StringComparison.OrdinalIgnoreCase)?"1174180":query.Contains("ACE COMBAT",StringComparison.OrdinalIgnoreCase)?"502500":searchProject&&query.Contains("Project CARS",StringComparison.OrdinalIgnoreCase)?"958400":null;return Task.FromResult<IReadOnlyList<GameCandidate>>(id is null?[]:[new(){SuggestedName=Title(id),ProviderId=ProviderId,ExternalId=id,MatchScore=.98}]);}
        public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default){Details.Add(externalId);return Task.FromResult<GameMetadata?>(new(){OfficialTitle=Title(externalId),ProviderId=ProviderId,ExternalId=externalId,CoverPath="cover-"+externalId});}
        private static string Title(string id)=>id switch{"2417610"=>"METAL GEAR SOLID Δ: SNAKE EATER","1174180"=>"Red Dead Redemption 2","502500"=>"ACE COMBAT 7: SKIES UNKNOWN","958400"=>"Project CARS 3",_=>"Unknown"};
    }
    private sealed class WrongTitleSteam:IGameMetadataProvider
    {
        public string ProviderId=>"steam-public";public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameCandidate>>([]);public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default)=>Task.FromResult<GameMetadata?>(new(){OfficialTitle="Completely Different Game",ProviderId=ProviderId,ExternalId=externalId});
    }
    private sealed class WikidataHandler(string entities):HttpMessageHandler
    {
        public bool Fail { get; set; }public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Calls++;if(Fail)return Response(HttpStatusCode.ServiceUnavailable,"{}");var url=request.RequestUri!.AbsoluteUri;if(url.Contains("wbsearchentities",StringComparison.Ordinal))return Response(HttpStatusCode.OK,"{\"search\":[{\"id\":\"QOTHER\"},{\"id\":\"QPCARS3\"},{\"id\":\"QBAD\"},{\"id\":\"QPERSON\"}]}" );if(url.Contains("wbgetentities",StringComparison.Ordinal)&&url.Contains("QSMS",StringComparison.Ordinal))return Response(HttpStatusCode.OK,Labels());if(url.Contains("wbgetentities",StringComparison.Ordinal))return Response(HttpStatusCode.OK,entities);if(url.Contains("es.wikipedia.org",StringComparison.Ordinal))return Response(HttpStatusCode.OK,"{\"query\":{\"pages\":{\"1\":{\"extract\":\"Resumen español de Project CARS 3.\"}}}}" );return Response(HttpStatusCode.NotFound,"{}");
        }
        private static Task<HttpResponseMessage> Response(HttpStatusCode status,string json)=>Task.FromResult(new HttpResponseMessage(status){Content=new StringContent(json,Encoding.UTF8,"application/json")});
    }
}
