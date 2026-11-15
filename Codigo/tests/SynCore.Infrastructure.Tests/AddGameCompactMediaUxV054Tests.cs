using SynCore.Core;
using SynCore.Infrastructure;
using System.Collections.Concurrent;
using System.Xml.Linq;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class AddGameCompactMediaUxV054Tests
{
    [Fact]
    public async Task PreloadShowsLoadingLimitsConcurrencyAndKeepsCandidateDataSeparated()
    {
        var provider=new PreloadProvider();var assistant=new GameMetadataAssistant([provider]);var candidates=Enumerable.Range(1,5).Select(Id).ToArray();var updates=new ConcurrentDictionary<string,CandidatePreloadResult>();var preloader=new CandidateMetadataPreloader(assistant,2,6);
        var tasks=preloader.Start(candidates,(candidate,state,metadata)=>{if(metadata is not null){candidate.CoverPath=metadata.CoverPath;candidate.BackgroundPath=metadata.BackgroundPath;candidate.Description=metadata.Description;candidate.Developer=metadata.Developer;candidate.ReleaseYear=metadata.Year;}updates[candidate.ExternalId!]=new(candidate,metadata,state);});
        Assert.All(candidates,value=>{Assert.Equal(CandidateDetailsLoadState.Loading,value.DetailsLoadState);Assert.Equal("Cargando información…",value.DescriptionPreview);Assert.DoesNotContain("Sin fondo",value.BackgroundAvailability);});
        await Task.WhenAll(tasks.Values);Assert.InRange(provider.MaxActive,1,2);Assert.All(candidates,value=>{Assert.Equal($"cover-{value.ExternalId}.png",value.CoverPath);Assert.Equal($"hero-{value.ExternalId}.png",value.BackgroundPath);Assert.Equal($"Descripción {value.ExternalId}",value.Description);Assert.Equal($"Estudio {value.ExternalId}",value.Developer);});
    }

    [Fact]
    public async Task ObsoletePreloadCancelsWithoutReportingMissingData()
    {
        var provider=new PreloadProvider(300);var candidate=Id(9);using var cancellation=new CancellationTokenSource();var tasks=new CandidateMetadataPreloader(new GameMetadataAssistant([provider]),1,6).Start([candidate],(_,_,_)=>{},cancellation.Token);cancellation.CancelAfter(20);var result=await Assert.Single(tasks).Value;
        Assert.Equal(CandidateDetailsLoadState.NotStarted,result.State);Assert.Equal("Cargando información…",candidate.DescriptionPreview);Assert.DoesNotContain("Sin descripción",candidate.DescriptionPreview);
    }

    [Fact]
    public async Task FailedPreloadIsConnectionFailureAndValidCacheIsReused()
    {
        var failing=Id(10);var failedTasks=new CandidateMetadataPreloader(new GameMetadataAssistant([new FailingProvider()])).Start([failing],(_,_,_)=>{});var failed=await Assert.Single(failedTasks).Value;Assert.Equal(CandidateDetailsLoadState.Failed,failed.State);Assert.DoesNotContain("Sin fondo",failing.BackgroundAvailability);Assert.DoesNotContain("Sin descripción",failing.DescriptionPreview);
        var provider=new PreloadProvider();var assistant=new GameMetadataAssistant([provider]);var valid=Id(11);await Assert.Single(new CandidateMetadataPreloader(assistant).Start([valid],(_,_,_)=>{})).Value;await assistant.GetDetailsAsync(valid);Assert.Equal(1,provider.Calls["11"]);
    }

    [Fact]
    public void MediaIsDirectlyClickableAndOnlyViewerContainsChangeAction()
    {
        var xaml=AppFile("AddGameWizardWindow.xaml");var code=AppFile("AddGameWizardWindow.xaml.cs");var document=XDocument.Parse(xaml);XNamespace ns="http://schemas.microsoft.com/winfx/2006/xaml/presentation";XNamespace x="http://schemas.microsoft.com/winfx/2006/xaml";
        foreach(var name in new[]{"LocalIconMedia","CandidateCoverMedia","CandidateBackgroundMedia","SummaryIconMedia","SummaryCoverMedia","SummaryBackgroundMedia"}){var element=Assert.Single(document.Descendants(ns+"Border"),value=>(string?)value.Attribute(x+"Name")==name);Assert.Equal("{StaticResource ClickableMediaStyle}",(string?)element.Attribute("Style"));Assert.NotNull(element.Attribute("MouseLeftButtonUp"));}
        Assert.DoesNotContain("Content=\"Ampliar",xaml);Assert.DoesNotContain("Cambiar icono",xaml);Assert.DoesNotContain("Cambiar portada",xaml);Assert.DoesNotContain("Cambiar fondo",xaml);Assert.Contains("ViewerChangeButton",xaml);Assert.Contains("ChangeArtworkFromViewer_Click",code);Assert.Contains("UserEditedMetadataFields.Add(field)",code);Assert.Contains("CandidateMetadataPreloader.Key(candidate)",code);
    }

    [Fact]
    public void SummaryHasNoGeneralScrollAndFooterRemainsOutsideCentralContent()
    {
        var xaml=AppFile("AddGameWizardWindow.xaml");var document=XDocument.Parse(xaml);XNamespace ns="http://schemas.microsoft.com/winfx/2006/xaml/presentation";XNamespace x="http://schemas.microsoft.com/winfx/2006/xaml";var preview=Assert.Single(document.Descendants(ns+"Grid"),value=>(string?)value.Attribute(x+"Name")=="PreviewPage");Assert.Empty(preview.Ancestors(ns+"ScrollViewer"));var description=Assert.Single(document.Descendants(ns+"TextBox"),value=>(string?)value.Attribute(x+"Name")=="DescriptionBox");Assert.Equal("Auto",(string?)description.Attribute("VerticalScrollBarVisibility"));var next=Assert.Single(document.Descendants(ns+"Button"),value=>(string?)value.Attribute(x+"Name")=="NextButton");Assert.Equal("2",(string?)next.Parent!.Attribute("Grid.Row"));Assert.DoesNotContain("Reintentar información",xaml);Assert.DoesNotContain("Ver descripción completa",xaml);
    }

    private static GameCandidate Id(int id)=>new(){SuggestedName=$"Juego {id}",ProviderId="fake",ExternalId=id.ToString(),MatchScore=.9};
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",name));
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}

    private sealed class PreloadProvider(int delayMs=35):IGameMetadataProvider
    {
        private int active,maxActive;public string ProviderId=>"fake";public int MaxActive=>maxActive;public ConcurrentDictionary<string,int> Calls { get; }=[];
        public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameCandidate>>([]);
        public async Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default){Calls.AddOrUpdate(externalId,1,(_,value)=>value+1);var now=Interlocked.Increment(ref active);int seen;do{seen=maxActive;if(seen>=now)break;}while(Interlocked.CompareExchange(ref maxActive,now,seen)!=seen);try{await Task.Delay(delayMs,ct);return new(){OfficialTitle=$"Juego {externalId}",ProviderId=ProviderId,ExternalId=externalId,CoverPath=$"cover-{externalId}.png",BackgroundPath=$"hero-{externalId}.png",Description=$"Descripción {externalId}",Developer=$"Estudio {externalId}",ReleaseDate=new DateTimeOffset(2020+int.Parse(externalId)%5,1,1,0,0,0,TimeSpan.Zero)};}finally{Interlocked.Decrement(ref active);}}
    }
    private sealed class FailingProvider:IGameMetadataProvider
    {
        public string ProviderId=>"fake";public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameCandidate>>([]);public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default)=>throw new MetadataProviderException(MetadataFailureKind.Network,"offline");
    }
}
