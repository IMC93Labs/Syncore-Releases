using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class AutomaticIdentityFinalFixV055cTests
{
    [Fact]
    public async Task MediocreSteamCandidateActivatesWikidataAndProjectCarsBecomesFirstWithoutMixingResources()
    {
        var steam=new SteamFixture(mediocreProjectResult:true);var wiki=new WikiFixture(ProjectCarsIdentity());var assistant=new GameMetadataAssistant([steam],wikidataResolver:wiki);
        var result=await assistant.SearchForAnalysisAsync(Analysis("pCARS3.exe","Project CARS 3","Slightly Mad Studios Ltd"));

        var selected=result.Candidates[0];Assert.Equal(1,wiki.Calls);Assert.Equal("958400",selected.ExternalId);Assert.Equal("Project CARS 3",selected.SuggestedName);Assert.Equal(CandidateConfidence.High,selected.Confidence);Assert.Equal("wrong-pack",result.Candidates[1].ExternalId);
        var details=Assert.IsType<GameMetadata>(await assistant.GetDetailsAsync(selected));Assert.Equal("958400",details.ExternalId);Assert.Equal("cover-958400",details.CoverPath);Assert.Equal("hero-958400",details.BackgroundPath);Assert.Equal("description-958400",details.Description);Assert.DoesNotContain("wrong-pack",steam.DetailIds);
    }

    [Theory]
    [InlineData("MGSDelta.exe","METAL GEAR SOLID Δ: SNAKE EATER","2417610")]
    [InlineData("RDR2.exe","Red Dead Redemption 2","1174180")]
    [InlineData("Ace7Game.exe","ACE COMBAT 7: SKIES UNKNOWN","502500")]
    public async Task HighCoherentSteamMatchKeepsFastPath(string executable,string productName,string appId)
    {
        var steam=new SteamFixture();var wiki=new WikiFixture(ProjectCarsIdentity());var result=await new GameMetadataAssistant([steam],wikidataResolver:wiki).SearchForAnalysisAsync(Analysis(executable,productName,null));
        Assert.Equal(0,wiki.Calls);Assert.Equal(appId,result.Candidates[0].ExternalId);
    }

    [Fact]
    public void AddGameSpanishStringsRemainUtf8WithoutMojibake()
    {
        var candidate=new GameCandidate{Description="Texto",DescriptionLanguage="es"};Assert.Equal("Descripción en español",candidate.DescriptionLanguageLabel);
        var root=FindCodigo();var files=new[]{Path.Combine(root,"src","SynCore.App","AddGameWizardWindow.xaml"),Path.Combine(root,"src","SynCore.App","AddGameWizardWindow.xaml.cs"),Path.Combine(root,"src","SynCore.Core","Domain.cs"),Path.Combine(root,"src","SynCore.Infrastructure","SteamPublicMetadataProvider.cs")};var text=string.Join('\n',files.Select(File.ReadAllText));
        Assert.Contains("Descripción",text);Assert.Contains("Información",text);Assert.DoesNotContain("Ã",text);Assert.DoesNotContain("Â",text);Assert.DoesNotContain("â",text);
    }

    private static GameCandidate Analysis(string executable,string productName,string? company)=>new(){SuggestedName=Path.GetFileNameWithoutExtension(executable),ProductName=productName,FileDescription=productName,CompanyName=company,ResolvedTarget=Path.Combine("C:\\Games",productName,executable)};
    private static WikidataGameIdentity ProjectCarsIdentity()=>new("QPCARS3","958400","Project CARS 3",[],"Slightly Mad Studios",null,null,["Microsoft Windows"],null,null,100);
    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(path is not null&&!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName;return path??throw new DirectoryNotFoundException();}

    private sealed class WikiFixture(WikidataGameIdentity identity):IWikidataGameIdentityResolver
    {
        public int Calls { get; private set; }
        public Task<WikidataGameIdentity?> ResolveAsync(IReadOnlyList<string> queries,string? companyName,int? year,CancellationToken ct=default){Calls++;return Task.FromResult<WikidataGameIdentity?>(identity);}
    }

    private sealed class SteamFixture(bool mediocreProjectResult=false):IGameMetadataProvider
    {
        public string ProviderId=>"steam-public";public List<string> DetailIds { get; }=[];
        public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default)
        {
            if(mediocreProjectResult)return Task.FromResult<IReadOnlyList<GameCandidate>>([new(){SuggestedName="OverDrift Festival - Premium Cars Pack#3",ProviderId=ProviderId,ExternalId="wrong-pack",Developer="OverDrift",MatchScore=.62}]);
            var normalized=GameMetadataAssistant.NormalizeSearchText(query);var (id,title)=normalized.Contains("METAL GEAR SOLID",StringComparison.OrdinalIgnoreCase)?("2417610","METAL GEAR SOLID Δ: SNAKE EATER"):normalized.Contains("RED DEAD REDEMPTION",StringComparison.OrdinalIgnoreCase)?("1174180","Red Dead Redemption 2"):normalized.Contains("ACE COMBAT",StringComparison.OrdinalIgnoreCase)?("502500","ACE COMBAT 7: SKIES UNKNOWN"):(null,null);return Task.FromResult<IReadOnlyList<GameCandidate>>(id is null?[]:[new(){SuggestedName=title!,ProviderId=ProviderId,ExternalId=id,MatchScore=.98,Platforms=["Windows"]}]);
        }
        public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default){DetailIds.Add(externalId);return Task.FromResult<GameMetadata?>(new(){OfficialTitle=externalId=="958400"?"Project CARS 3":"Wrong",ProviderId=ProviderId,ExternalId=externalId,CoverPath="cover-"+externalId,BackgroundPath="hero-"+externalId,Description="description-"+externalId,Developer=externalId=="958400"?"Slightly Mad Studios":null});}
    }
}
