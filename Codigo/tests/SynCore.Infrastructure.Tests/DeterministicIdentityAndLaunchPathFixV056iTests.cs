using SynCore.Core;
using SynCore.Infrastructure;
using System.Diagnostics;
using System.Net;
using System.Text;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DeterministicIdentityAndLaunchPathFixV056iTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v056i-"+Guid.NewGuid().ToString("N"));

    [Fact] public async Task DirectWikipediaTitleResolutionReturnsSteamIdentityWithoutSlowSearch()
    {
        var handler=new DirectHandler();var resolver=new WikidataGameIdentityResolver(new HttpClient(handler),new AppPaths(false,Path.Combine(root,"direct")),TimeSpan.FromSeconds(1),TimeSpan.Zero,1,(_,_)=>Task.CompletedTask);var identity=Assert.Single(await resolver.ResolveDirectAsync("Grand Theft Auto V",null,null));Assert.Equal("QGTA5",identity.EntityId);Assert.Equal("271590",identity.AppId);Assert.Contains(handler.Urls,value=>value.Contains("sites=enwiki",StringComparison.Ordinal)&&value.Contains("titles=Grand%20Theft%20Auto%20V",StringComparison.Ordinal));Assert.DoesNotContain(handler.Urls,value=>value.Contains("wbsearchentities",StringComparison.Ordinal));
    }

    [Fact] public async Task EnhancedSteamAndDirectBaseIdentityBothReachFinalCandidates()
    {
        var wiki=new FastWiki();var log=new List<string>();var result=await new GameMetadataAssistant([new EnhancedSteam()],wikidataResolver:wiki,diagnosticLog:log.Add).SearchWithContextAsync("Grand Theft Auto V",Context());var ids=result.Candidates.Where(value=>value.IsRemoteCandidate).Select(value=>value.ExternalId).ToArray();Assert.Contains("271590",ids);Assert.Contains("3240220",ids);Assert.Equal(1,wiki.DirectQueries.Count(value=>value=="Grand Theft Auto V"));Assert.Equal(0,wiki.SlowCalls);foreach(var key in new[]{"Query=","CanonicalTitle=","SteamCandidates=","DirectWikidataStarted=","DirectWikidataEntity=","BaseAppIds=","CandidatesBeforeFilter=","FinalCandidates=","ElapsedMs="})Assert.Contains(log,value=>value.StartsWith(key,StringComparison.Ordinal));Assert.Contains(log,value=>value.StartsWith("FinalCandidates=",StringComparison.Ordinal)&&value.Contains("271590",StringComparison.Ordinal)&&value.Contains("3240220",StringComparison.Ordinal));
    }

    [Fact] public async Task SteamCandidateDerivesCanonicalTitleForAliasWithoutRepeatingQueries()
    {
        var wiki=new FastWiki(aliasMiss:true);var result=await new GameMetadataAssistant([new EnhancedSteam()],wikidataResolver:wiki).SearchWithStatusAsync("GTA V");Assert.Contains(result.Candidates,value=>value.ExternalId=="271590");Assert.Contains(result.Candidates,value=>value.ExternalId=="3240220");Assert.Equal(["GTA V","Grand Theft Auto V"],wiki.DirectQueries);Assert.Equal(wiki.DirectQueries.Count,wiki.DirectQueries.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact] public async Task DirectTimeoutKeepsSteamResultAndDoesNotWaitForSlowResolver()
    {
        var wiki=new TimeoutWiki();var watch=Stopwatch.StartNew();var result=await new GameMetadataAssistant([new EnhancedSteam()],wikidataResolver:wiki).SearchWithStatusAsync("Grand Theft Auto V");watch.Stop();Assert.Contains(result.Candidates,value=>value.ExternalId=="3240220");Assert.True(watch.Elapsed<TimeSpan.FromSeconds(5));Assert.Equal(0,wiki.SlowCalls);
    }

    [Fact] public async Task SteamPartialResultIsReportedBeforeDirectIdentityCompletes()
    {
        var wiki=new GatedWiki();var partial=new TaskCompletionSource<GameCandidateSearchResult>(TaskCreationOptions.RunContinuationsAsynchronously);var search=new GameMetadataAssistant([new EnhancedSteam()],wikidataResolver:wiki).SearchWithContextAsync("Grand Theft Auto V",null,new Progress<GameCandidateSearchResult>(value=>partial.TrySetResult(value)));var first=await partial.Task.WaitAsync(TimeSpan.FromSeconds(1));Assert.Contains(first.Candidates,value=>value.ExternalId=="3240220");Assert.False(search.IsCompleted);wiki.Release();Assert.Contains((await search).Candidates,value=>value.ExternalId=="271590");
    }

    [Fact] public async Task CancellingPreviousSearchStopsDirectResolutionImmediately()
    {
        var wiki=new TimeoutWiki();using var cancellation=new CancellationTokenSource();var search=new GameMetadataAssistant([new EnhancedSteam()],wikidataResolver:wiki).SearchWithStatusAsync("Grand Theft Auto V",cancellation.Token);cancellation.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>search);
    }

    [Fact] public void WizardReferenceUsesOnlySelectedLaunchPathAndResolvedExeIsStrictlyValidated()
    {
        var wizard=Source("src","SynCore.App","AddGameWizardWindow.xaml.cs");var xaml=Source("src","SynCore.App","AddGameWizardWindow.xaml");var discovery=Source("src","SynCore.Infrastructure","GameDiscoveryService.cs");Assert.Contains("LocalExecutableName.Text=Path.GetFileName(launch??analysis.SourcePath)",wizard);Assert.DoesNotContain("LocalExecutableName.Text=Path.GetFileName(resolved??launch",wizard);Assert.Contains("Path.IsPathFullyQualified(path)",wizard);Assert.Contains("Path.IsPathFullyQualified(path)",discovery);Assert.Contains("Text=\"Icono del juego\"",xaml);Assert.Contains("x:Name=\"LocalReferencePanel\"",xaml);Assert.Contains("SelectedLaunchPath=",wizard);Assert.Contains("ResolvedExists=",wizard);
    }

    [Fact] public async Task RelativeOrMissingExeIsNeverResolvedAndLnkRemainsLaunchPath()
    {
        var shortcut=File("GTA V.lnk");var result=await new LaunchTargetResolver(new Shortcut(new(true,shortcut,"PlayGTAV.exe",null,root,null,null,LaunchTargetKind.Executable,false,[]))).ResolveAsync(shortcut);Assert.Equal(shortcut,result.LaunchPath);Assert.Null(result.ResolvedExecutablePath);Assert.False(result.Success);
    }

    private static GameCandidate Context()=>new(){SuggestedName="GTA V",ProductName="Grand Theft Auto V",FileDescription="Grand Theft Auto V",SourcePath=@"C:\Games\GTA V\GTA V.lnk",LaunchPath=@"C:\Games\GTA V\GTA V.lnk",Kind=LaunchTargetKind.Shortcut};
    private string File(string name){Directory.CreateDirectory(root);var path=Path.Combine(root,name);System.IO.File.WriteAllBytes(path,[]);return Path.GetFullPath(path);}
    private static string Source(params string[] parts){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!Directory.Exists(Path.Combine(directory.FullName,"src")))directory=directory.Parent;return System.IO.File.ReadAllText(Path.Combine(directory!.FullName,Path.Combine(parts)));}
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    private sealed class EnhancedSteam:IGameMetadataProvider
    {
        public string ProviderId=>"steam-public";public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameCandidate>>([new(){SuggestedName="Grand Theft Auto V Enhanced",ProviderId=ProviderId,ExternalId="3240220",MatchScore=.95}]);public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default)=>Task.FromResult<GameMetadata?>(null);
    }
    private sealed class FastWiki(bool aliasMiss=false):IWikidataGameIdentityResolver
    {
        public List<string> DirectQueries{get;}=[];public int SlowCalls{get;private set;}public Task<WikidataGameIdentity?> ResolveAsync(IReadOnlyList<string> queries,string? companyName,int? year,CancellationToken ct=default){SlowCalls++;return Task.FromResult<WikidataGameIdentity?>(null);}public Task<IReadOnlyList<WikidataGameIdentity>> ResolveAllAsync(IReadOnlyList<string> queries,string? companyName,int? year,CancellationToken ct=default){SlowCalls++;return Task.FromResult<IReadOnlyList<WikidataGameIdentity>>([]);}public Task<IReadOnlyList<WikidataGameIdentity>> ResolveDirectAsync(string title,string? companyName,int? year,CancellationToken ct=default){DirectQueries.Add(title);if(aliasMiss&&title.Equals("GTA V",StringComparison.OrdinalIgnoreCase))return Task.FromResult<IReadOnlyList<WikidataGameIdentity>>([]);return Task.FromResult<IReadOnlyList<WikidataGameIdentity>>([Legacy]);}
    }
    private sealed class TimeoutWiki:IWikidataGameIdentityResolver
    {
        public int SlowCalls{get;private set;}public Task<WikidataGameIdentity?> ResolveAsync(IReadOnlyList<string> queries,string? companyName,int? year,CancellationToken ct=default){SlowCalls++;return Task.FromResult<WikidataGameIdentity?>(null);}public Task<IReadOnlyList<WikidataGameIdentity>> ResolveAllAsync(IReadOnlyList<string> queries,string? companyName,int? year,CancellationToken ct=default){SlowCalls++;return Task.FromResult<IReadOnlyList<WikidataGameIdentity>>([]);}public async Task<IReadOnlyList<WikidataGameIdentity>> ResolveDirectAsync(string title,string? companyName,int? year,CancellationToken ct=default){await Task.Delay(Timeout.InfiniteTimeSpan,ct);return [];}
    }
    private sealed class GatedWiki:IWikidataGameIdentityResolver
    {
        private readonly TaskCompletionSource gate=new(TaskCreationOptions.RunContinuationsAsynchronously);public void Release()=>gate.TrySetResult();public Task<WikidataGameIdentity?> ResolveAsync(IReadOnlyList<string> queries,string? companyName,int? year,CancellationToken ct=default)=>Task.FromResult<WikidataGameIdentity?>(null);public async Task<IReadOnlyList<WikidataGameIdentity>> ResolveDirectAsync(string title,string? companyName,int? year,CancellationToken ct=default){await gate.Task.WaitAsync(ct);return [Legacy];}
    }
    private sealed class DirectHandler:HttpMessageHandler
    {
        public List<string> Urls{get;}=[];protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){Urls.Add(request.RequestUri!.AbsoluteUri);var json="""{"entities":{"QGTA5":{"labels":{"en":{"value":"Grand Theft Auto V"}},"aliases":{"en":[{"value":"GTA V"}]},"claims":{"P31":[{"mainsnak":{"datavalue":{"value":{"id":"Q7889"}}}}],"P1733":[{"mainsnak":{"datavalue":{"value":"271590"}}}]}}}}""";return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(json,Encoding.UTF8,"application/json")});}
    }
    private sealed class Shortcut(ShortcutInspectionResult value):IShortcutInspectionService{public Task<ShortcutInspectionResult> InspectAsync(string path,CancellationToken ct=default)=>Task.FromResult(value);}
    private static readonly WikidataGameIdentity Legacy=new("QGTA5","271590","Grand Theft Auto V Legacy",["Grand Theft Auto V"],"Rockstar North","Rockstar Games",null,["Windows"],null,null,120);
}
