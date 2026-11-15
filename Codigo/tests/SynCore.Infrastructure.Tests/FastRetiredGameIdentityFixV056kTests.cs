using SynCore.Core;
using SynCore.Infrastructure;
using System.Diagnostics;
using System.Net;
using System.Text;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class FastRetiredGameIdentityFixV056kTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v056k-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task ProjectCarsDirectIdentityReturnsAppIdBeforeRelatedMetadata()
    {
        var handler=new DirectIdentityHandler("Project Cars 3","958400");var resolver=Resolver(handler,"project");
        var result=Assert.Single(await resolver.ResolveDirectAsync("Project CARS 3","Slightly Mad Studios Ltd",2020));
        Assert.Equal("958400",result.AppId);Assert.Equal("Project Cars 3",result.Title);Assert.Equal(1,handler.Calls);Assert.Equal(0,handler.RelatedLabelCalls);
    }

    [Fact]
    public async Task RetiredGameWithoutSteamSearchResultBecomesCandidateWithoutSlowFallback()
    {
        var handler=new DirectIdentityHandler("Project Cars 3","958400",TimeSpan.FromMilliseconds(80));var assistant=new GameMetadataAssistant([new EmptySteam()],wikidataResolver:Resolver(handler,"assistant"));var watch=Stopwatch.StartNew();
        var result=await assistant.SearchWithContextAsync("Project CARS 3",new(){SuggestedName="pCARS3",ProductName="Project CARS 3",FileDescription="Project CARS 3",CompanyName="Slightly Mad Studios Ltd"});
        var candidate=Assert.Single(result.Candidates,value=>value.IsRemoteCandidate);Assert.Equal("958400",candidate.ExternalId);Assert.Equal("steam-public",candidate.ProviderId);Assert.True(watch.Elapsed<TimeSpan.FromSeconds(2));Assert.Equal(0,handler.SearchCalls);Assert.Equal(0,handler.RelatedLabelCalls);
    }

    [Fact]
    public async Task LightweightEntitySearchRecoversWhenExactSitelinkLookupMisses()
    {
        var handler=new DirectIdentityHandler("Project Cars 3","958400",TimeSpan.FromMilliseconds(40),true);var resolver=Resolver(handler,"search-fallback");var watch=Stopwatch.StartNew();
        var result=Assert.Single(await resolver.ResolveDirectAsync("Project CARS 3","Slightly Mad Studios Ltd",2020));
        Assert.Equal("958400",result.AppId);Assert.True(watch.Elapsed<TimeSpan.FromSeconds(2));Assert.Equal(1,handler.SearchCalls);Assert.Equal(1,handler.EntityIdCalls);Assert.Equal(0,handler.RelatedLabelCalls);
    }

    [Fact]
    public void CandidateListOwnsItsDarkTemplate()
    {
        var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;Assert.NotNull(directory);var xaml=File.ReadAllText(Path.Combine(directory!.FullName,"src","SynCore.App","AddGameWizardWindow.xaml"));
        Assert.Contains("x:Key=\"CandidateListStyle\"",xaml);Assert.Contains("Background=\"{TemplateBinding Background}\"",xaml);Assert.Contains("Style=\"{StaticResource CandidateListStyle}\"",xaml);
    }

    [Fact]
    public async Task FastIdentityRuleIsGenericAndDoesNotContainProjectCarsMapping()
    {
        var handler=new DirectIdentityHandler("Retired Racing Title","7654321");var assistant=new GameMetadataAssistant([new EmptySteam()],wikidataResolver:Resolver(handler,"generic"));
        var result=await assistant.SearchWithStatusAsync("Retired Racing Title");
        Assert.Equal("7654321",result.Candidates.First(value=>value.IsRemoteCandidate).ExternalId);Assert.Equal(1,handler.Calls);Assert.Equal(0,handler.SearchCalls);Assert.Equal(0,handler.RelatedLabelCalls);
    }

    private WikidataGameIdentityResolver Resolver(HttpMessageHandler handler,string profile)=>new(new HttpClient(handler),new AppPaths(false,Path.Combine(root,profile)),TimeSpan.FromSeconds(2),TimeSpan.Zero,1,(_,ct)=>{ct.ThrowIfCancellationRequested();return Task.CompletedTask;});
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    private sealed class EmptySteam:IGameMetadataProvider
    {
        public string ProviderId=>"steam-public";
        public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameCandidate>>([]);
        public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default)=>Task.FromResult<GameMetadata?>(null);
    }

    private sealed class DirectIdentityHandler(string title,string appId,TimeSpan? latency=null,bool exactMiss=false):HttpMessageHandler
    {
        public int Calls{get;private set;}public int RelatedLabelCalls{get;private set;}public int SearchCalls{get;private set;}public int EntityIdCalls{get;private set;}
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Calls++;if(latency is { } wait)await Task.Delay(wait,ct);var url=request.RequestUri!.AbsoluteUri;if(url.Contains("wbsearchentities",StringComparison.OrdinalIgnoreCase)){SearchCalls++;return Json(exactMiss?"{\"search\":[{\"id\":\"QGAME\"}]}":"{\"search\":[]}");}if(url.Contains("ids=",StringComparison.OrdinalIgnoreCase)){if(exactMiss){EntityIdCalls++;return Json(Entity(title,appId));}RelatedLabelCalls++;return new(HttpStatusCode.ServiceUnavailable){Content=new StringContent("{}",Encoding.UTF8,"application/json")};}return Json(exactMiss?"{\"entities\":{\"-1\":{\"missing\":\"\"}}}":Entity(title,appId));
        }
        private static HttpResponseMessage Json(string value)=>new(HttpStatusCode.OK){Content=new StringContent(value,Encoding.UTF8,"application/json")};
        private static string Entity(string title,string appId)=>"{\"entities\":{\"QGAME\":{\"labels\":{\"en\":{\"value\":\""+title+"\"}},\"aliases\":{},\"claims\":{\"P31\":[{\"mainsnak\":{\"datavalue\":{\"value\":{\"id\":\"Q7889\"}}}}],\"P1733\":[{\"mainsnak\":{\"datavalue\":{\"value\":\""+appId+"\"}}}],\"P178\":[{\"mainsnak\":{\"datavalue\":{\"value\":{\"id\":\"QDEVELOPER\"}}}}],\"P123\":[{\"mainsnak\":{\"datavalue\":{\"value\":{\"id\":\"QPUBLISHER\"}}}}],\"P400\":[{\"mainsnak\":{\"datavalue\":{\"value\":{\"id\":\"QWINDOWS\"}}}}]},\"sitelinks\":{\"enwiki\":{\"title\":\""+title+"\"}}}}}";
    }
}
