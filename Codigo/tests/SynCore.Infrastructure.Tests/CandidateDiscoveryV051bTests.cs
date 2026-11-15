using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class CandidateDiscoveryV051bTests
{
    [Fact]
    public void AceMetadataProducesPrioritizedQueriesWithExeLast()
    {
        var queries=new GameMetadataAssistant([]).BuildSearchQueries(Ace());
        Assert.Equal("ACE COMBAT™7: SKIES UNKNOWN",queries[0]);var ordered=queries.ToList();Assert.True(ordered.IndexOf("ACE COMBAT 7")<ordered.IndexOf("ACE COMBAT 7 SKIES UNKNOWN"));Assert.Contains("Ace 7 Game",queries);Assert.Equal(5,queries.Count);
    }

    [Fact]
    public async Task AceSearchCombinesDeduplicatesAndRanksRemoteAboveManual()
    {
        var provider=new FixtureProvider();var result=await new GameMetadataAssistant([provider]).SearchForAnalysisAsync(Ace());
        Assert.Equal(new[]{"ACE COMBAT™7: SKIES UNKNOWN","ACE COMBAT 7","Ace 7 Game","ACE COMBAT 7 SKIES UNKNOWN","Ace 7"},provider.Queries);Assert.Equal(2,result.OnlineResultCount);Assert.Equal("502500",result.Candidates[0].ExternalId);Assert.Equal("ACE COMBAT 7: SKIES UNKNOWN",result.Candidates[0].SuggestedName);Assert.Equal(1,result.Candidates.Count(value=>value.ExternalId=="502500"));var candidates=result.Candidates.ToList();Assert.True(candidates.IndexOf(candidates.Single(value=>value.ExternalId=="502500"))<candidates.IndexOf(candidates.Single(value=>value.DetectionSource=="Nombre manual")));
    }

    [Fact]
    public async Task Rdr2UsesProductNameBeforeExecutableFallback()
    {
        var analysis=new GameCandidate{SuggestedName="RDR 2",ProductName="Red Dead Redemption 2",FileDescription="Red Dead Redemption 2",CompanyName="Rockstar Games",ResolvedTarget=Path.Combine("C:\\Games","Red Dead Redemption 2","RDR2.exe")};var provider=new FixtureProvider();var result=await new GameMetadataAssistant([provider]).SearchForAnalysisAsync(analysis);
        Assert.Equal("Red Dead Redemption 2",provider.Queries[0]);Assert.Contains("RDR 2",provider.Queries);Assert.Equal("1174180",result.Candidates[0].ExternalId);
    }

    [Fact]
    public async Task FilenameIsFinalFallbackWhenExecutableHasNoMetadata()
    {
        var analysis=new GameCandidate{SuggestedName="Yet Another Zombie Survivors",ResolvedTarget=Path.Combine("C:\\Games","Unknown","Yet Another Zombie Survivors.exe")};var provider=new FixtureProvider();var result=await new GameMetadataAssistant([provider]).SearchForAnalysisAsync(analysis);
        Assert.Equal("Yet Another Zombie Survivors",provider.Queries[^1]);Assert.Equal(0,result.OnlineResultCount);Assert.Equal("Yet Another Zombie Survivors",result.Candidates[0].SuggestedName);Assert.Equal("Nombre manual",result.Candidates[0].DetectionSource);
    }

    [Fact]
    public async Task SelectedRemoteKeepsAppIdAndLoadsItsOwnMetadata()
    {
        var provider=new FixtureProvider();var assistant=new GameMetadataAssistant([provider]);var search=await assistant.SearchForAnalysisAsync(Ace());var selected=search.Candidates.Single(value=>value.ExternalId=="502500");var queriesBeforeSelection=provider.Queries.ToArray();using var comparison=new GameCandidateComparisonService(assistant);var preview=await comparison.SelectAsync(selected);
        Assert.Equal("502500",provider.LastDetailsId);Assert.Equal("502500",preview!.Metadata!.ExternalId);Assert.Equal("ace-cover.jpg",preview.Metadata.CoverPath);Assert.Equal("ace-background.jpg",preview.Metadata.BackgroundPath);Assert.Equal("Descripción correcta",preview.Metadata.Description);Assert.Equal(queriesBeforeSelection,provider.Queries);
    }

    [Fact]
    public async Task NetworkFailureIsNotReportedAsSuccessfulEmptySearch()
    {
        var assistant=new GameMetadataAssistant([new FailingProvider()]);await Assert.ThrowsAsync<HttpRequestException>(()=>assistant.SearchForAnalysisAsync(Ace()));
        var code=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App","AddGameWizardWindow.xaml.cs"));Assert.Contains("No se pudo conectar. Reintentar",code);Assert.Contains("No se encontraron coincidencias online",code);Assert.Contains("finally{if(!ct.IsCancellationRequested)SetCandidateSearchBusy(false);}",code);
    }

    private static GameCandidate Ace()=>new(){SuggestedName="Ace 7 Game",ProductName="ACE COMBAT™7: SKIES UNKNOWN",FileDescription="ACE COMBAT™7: SKIES UNKNOWN",CompanyName="BANDAI NAMCO Entertainment Inc.",ResolvedTarget=Path.Combine("C:\\Games","ACE COMBAT 7","Ace7Game.exe")};
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}

    private sealed class FixtureProvider:IGameMetadataProvider
    {
        public string ProviderId=>"fixture";public List<string> Queries { get; }=[];public string? LastDetailsId { get; private set; }
        public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default)
        {
            Queries.Add(query);
            if(query.Equals("ACE COMBAT™7: SKIES UNKNOWN",StringComparison.OrdinalIgnoreCase))return Results([AceCandidate(.82),new(){SuggestedName="Ace Combat Legacy",ProviderId=ProviderId,ExternalId="wrong",Developer="Otro estudio",MatchScore=.94,Platforms=["Windows"]}]);
            if(query.Equals("ACE COMBAT 7 SKIES UNKNOWN",StringComparison.OrdinalIgnoreCase)||query.Equals("ACE COMBAT 7",StringComparison.OrdinalIgnoreCase))return Results([AceCandidate(.9)]);
            if(query.Equals("Red Dead Redemption 2",StringComparison.OrdinalIgnoreCase))return Results([new(){SuggestedName="Red Dead Redemption 2",ProviderId=ProviderId,ExternalId="1174180",Developer="Rockstar Games",MatchScore=.98,Platforms=["Windows"]}]);
            return Results([]);
        }
        public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default){LastDetailsId=externalId;return Task.FromResult<GameMetadata?>(new(){OfficialTitle="ACE COMBAT 7: SKIES UNKNOWN",ProviderId=ProviderId,ExternalId=externalId,CoverPath="ace-cover.jpg",BackgroundPath="ace-background.jpg",Description="Descripción correcta"});}
        private GameCandidate AceCandidate(double score)=>new(){SuggestedName="ACE COMBAT 7: SKIES UNKNOWN",ProviderId=ProviderId,ExternalId="502500",Developer="BANDAI NAMCO Entertainment",ReleaseYear=2019,MatchScore=score,Platforms=["Windows"]};
        private static Task<IReadOnlyList<GameCandidate>> Results(IReadOnlyList<GameCandidate> values)=>Task.FromResult(values);
    }
    private sealed class FailingProvider:IGameMetadataProvider
    {
        public string ProviderId=>"failing";public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default)=>throw new HttpRequestException("offline");public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default)=>Task.FromResult<GameMetadata?>(null);
    }
}
