using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class AddGameCandidateComparisonV051Tests
{
    [Fact]
    public async Task RealCandidatesRemainDifferentiatedAndLimited()
    {
        var provider=new ComparisonProvider();var results=await new GameMetadataAssistant([provider]).SearchAsync("Nebula");
        Assert.Equal(3,results.Count);Assert.Equal("Nebula Prime",results[0].SuggestedName);Assert.Equal("Nebula Classic",results[1].SuggestedName);Assert.NotEqual(results[0].ThumbnailPath,results[1].ThumbnailPath);Assert.True(results[2].IsManualConfiguration);Assert.Equal("Configurar manualmente",results[2].DisplayName);
    }

    [Fact]
    public async Task SelectionAssociatesTheCorrectArtworkAndDescription()
    {
        var service=new GameCandidateComparisonService(new GameMetadataAssistant([new ComparisonProvider()]));
        var candidate=new GameCandidate{SuggestedName="Nebula Classic",ProviderId="comparison",ExternalId="2"};var preview=Assert.IsType<GameCandidatePreview>(await service.SelectAsync(candidate));
        Assert.Same(candidate,preview.Candidate);Assert.Equal("cover-2.jpg",preview.Metadata!.CoverPath);Assert.Equal("background-2.jpg",preview.Metadata.BackgroundPath);Assert.Equal("Descripción 2",preview.Metadata.Description);
    }

    [Fact]
    public async Task RapidSelectionCancelsThePreviousResult()
    {
        var service=new GameCandidateComparisonService(new GameMetadataAssistant([new ComparisonProvider()]));
        var oldTask=service.SelectAsync(new GameCandidate{ProviderId="comparison",ExternalId="slow",SuggestedName="Antiguo"});await Task.Delay(20);var currentTask=service.SelectAsync(new GameCandidate{ProviderId="comparison",ExternalId="2",SuggestedName="Actual"});
        Assert.Null(await oldTask);Assert.Equal("2",(await currentTask)!.Candidate.ExternalId);
    }

    [Fact]
    public async Task MemoryCacheAvoidsRepeatedProviderLoads()
    {
        var provider=new ComparisonProvider();var assistant=new GameMetadataAssistant([provider]);var candidate=new GameCandidate{ProviderId="comparison",ExternalId="1",SuggestedName="Nebula Prime"};
        await assistant.GetDetailsAsync(candidate);await assistant.GetDetailsAsync(candidate);Assert.Equal(1,provider.DetailCalls["1"]);
    }

    [Fact]
    public async Task IncompleteCandidateIsStillSelectable()
    {
        var service=new GameCandidateComparisonService(new GameMetadataAssistant([new ComparisonProvider()]));var preview=await service.SelectAsync(new GameCandidate{ProviderId="comparison",ExternalId="incomplete",SuggestedName="Parcial"});
        Assert.NotNull(preview);Assert.True(preview.IsIncomplete);Assert.Equal("Parcial",preview.Metadata!.OfficialTitle);
    }

    [Fact]
    public void WizardContainsComparisonResponsiveDarkUiAndSafeConfirmation()
    {
        var codigo=FindCodigo();var xaml=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","AddGameWizardWindow.xaml"));var code=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","AddGameWizardWindow.xaml.cs"));var main=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","MainWindow.xaml.cs"));
        Assert.Contains("CandidateListPanel",xaml);Assert.Contains("CandidatePreviewPanel",xaml);Assert.Contains("CandidateCover",xaml);Assert.Contains("CandidateBackground",xaml);Assert.Contains("CandidateDescription",xaml);Assert.Contains("LocalExecutableIcon",xaml);Assert.Contains("Buscando información…",code);Assert.Contains("ApplyResponsiveLayout",code);Assert.Contains("Background=\"{DynamicResource BackgroundPrimaryBrush}\"",xaml);Assert.Contains("WizardScrollBarStyle",xaml);Assert.DoesNotContain("Background=\"White\"",xaml,StringComparison.OrdinalIgnoreCase);Assert.Contains("NextButton.IsEnabled=false",code);Assert.Contains("comparison.SelectAsync(candidate,progress)",code);Assert.Contains("No es ninguno",File.ReadAllText(Path.Combine(codigo,"src","SynCore.Infrastructure","GameMetadataAssistant.cs")));Assert.Contains("Búsqueda manual editable",xaml);Assert.Contains("Usar el nombre detectado",xaml);
        var dialog=main.IndexOf("wizard.ShowDialog()!=true",StringComparison.Ordinal);var save=main.IndexOf("SaveGameAsync(wizard.Game",dialog,StringComparison.Ordinal);Assert.True(dialog>=0&&save>dialog);
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}

    private sealed class ComparisonProvider:IGameMetadataProvider
    {
        public string ProviderId=>"comparison";public Dictionary<string,int> DetailCalls { get; }=[];
        public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameCandidate>>([new(){SuggestedName="Nebula Prime",ProviderId=ProviderId,ExternalId="1",ThumbnailPath="thumb-1.jpg",MatchScore=.96},new(){SuggestedName="Nebula Classic",ProviderId=ProviderId,ExternalId="2",ThumbnailPath="thumb-2.jpg",MatchScore=.88}]);
        public async Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default)
        {
            DetailCalls[externalId]=DetailCalls.GetValueOrDefault(externalId)+1;if(externalId=="slow")await Task.Delay(300,ct);else await Task.Delay(2,ct);
            if(externalId=="incomplete")return new GameMetadata{OfficialTitle="Parcial",ProviderId=ProviderId,ExternalId=externalId};
            return new GameMetadata{OfficialTitle=externalId=="1"?"Nebula Prime":"Nebula Classic",ProviderId=ProviderId,ExternalId=externalId,CoverPath=$"cover-{externalId}.jpg",BackgroundPath=$"background-{externalId}.jpg",Description=$"Descripción {externalId}",Developer=$"Estudio {externalId}",Publisher=$"Editor {externalId}",ReleaseDate=new DateTimeOffset(2020+int.Parse(externalId),1,1,0,0,0,TimeSpan.Zero)};
        }
    }
}
