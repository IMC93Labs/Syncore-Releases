using SynCore.Core;
using SynCore.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class EditionCandidateIdentityFixV056dTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"GameSyncHubV056d",Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact] public async Task RememberedEditionRanksFirstWithoutHidingOtherEditionsOrRealDeduplication()
    {
        var analysis=Analysis();var paths=new AppPaths(false,Path.Combine(root,"profile"));var store=new SteamIdentityCorrectionStore(paths);await store.RememberAsync(analysis,"200");var provider=new EditionProvider();var assistant=new GameMetadataAssistant([provider],correctionStore:store);
        var initial=await assistant.SearchForAnalysisAsync(analysis);var remote=initial.Candidates.Where(value=>value.IsRemoteCandidate).ToArray();
        Assert.Equal(["200","100"],remote.Select(value=>value.ExternalId));Assert.Equal(2,remote.Length);Assert.NotEmpty(provider.Searches);
        await assistant.RememberIdentityAsync(analysis,remote[0]);var repeated=await assistant.SearchForAnalysisAsync(analysis);
        Assert.Contains(repeated.Candidates,value=>value.ExternalId=="100");Assert.Single(repeated.Candidates,value=>value.ProviderId=="steam-public"&&value.ExternalId=="100");Assert.Single(repeated.Candidates,value=>value.ProviderId=="steam-public"&&value.ExternalId=="200");
    }

    [Fact] public async Task ManualSearchIgnoresRememberedIdentityAndCanFindLegacyAgain()
    {
        var paths=new AppPaths(false,Path.Combine(root,"manual"));var store=new SteamIdentityCorrectionStore(paths);await store.RememberAsync(Analysis(),"200");var provider=new EditionProvider();var assistant=new GameMetadataAssistant([provider],correctionStore:store);
        var result=await assistant.SearchWithStatusAsync("Legacy");
        Assert.Contains(result.Candidates,value=>value.ExternalId=="100"&&value.SuggestedName.Contains("Legacy",StringComparison.OrdinalIgnoreCase));Assert.Contains("Legacy",provider.Searches,StringComparer.OrdinalIgnoreCase);
    }

    [Fact] public async Task RemovedEnhancedDoesNotTombstoneLegacyAndBothChoicesRemainIndependent()
    {
        var context=await ContextAsync("removed");var enhanced=new Game{Name="GTA V Enhanced",MetadataProviderId="steam-public",MetadataExternalId="200"};await context.Library.SaveAsync(enhanced,null);await context.Library.RemoveFromLibraryAsync(enhanced.Id);
        var store=new SteamIdentityCorrectionStore(new AppPaths(false,Path.Combine(root,"removed-search")));await store.RememberAsync(Analysis(),"200");var afterRemoval=await new GameMetadataAssistant([new EditionProvider()],correctionStore:store).SearchForAnalysisAsync(Analysis());Assert.Contains(afterRemoval.Candidates,value=>value.ExternalId=="100");
        Assert.Equal(enhanced.Id,(await context.Library.FindRestorableAsync(new Game{Name="GTA V Enhanced",MetadataProviderId="steam-public",MetadataExternalId="200"}))!.Id);
        Assert.Null(await context.Library.FindRestorableAsync(new Game{Name="GTA V Legacy",MetadataProviderId="steam-public",MetadataExternalId="100"}));
        var legacy=await context.Library.SaveAsync(new Game{Name="GTA V Legacy",MetadataProviderId="steam-public",MetadataExternalId="100"},null);Assert.NotEqual(enhanced.Id,legacy.Id);
        var restored=await context.Library.SaveAsync(new Game{Name="GTA V Enhanced",MetadataProviderId="steam-public",MetadataExternalId="200"},null);Assert.Equal(enhanced.Id,restored.Id);
    }

    [Fact] public async Task ExactActiveIdentityIsDuplicateButDifferentEditionIsNot()
    {
        var context=await ContextAsync("active");var enhanced=await context.Library.SaveAsync(new Game{Name="GTA V Enhanced",MetadataProviderId="steam-public",MetadataExternalId="200"},null);
        Assert.Equal(enhanced.Id,(await context.Library.FindByExternalIdentityAsync("steam-public","200"))!.Id);Assert.Null(await context.Library.FindByExternalIdentityAsync("steam-public","100"));
    }

    [Theory]
    [InlineData("Project CARS 3","958400")][InlineData("MGSDelta","2417610")][InlineData("RDR2","1174180")][InlineData("Ace Combat 7","502500")]
    public async Task ExistingIdentityRegressionsRemainAvailable(string query,string appId)
    {
        var result=await new GameMetadataAssistant([new RegressionProvider()]).SearchWithStatusAsync(query);Assert.Contains(result.Candidates,value=>value.ExternalId==appId);
    }

    [Fact] public void WizardDefersDuplicateDecisionUntilAfterEditionSelection()
    {
        var code=Source("src","SynCore.App","MainWindow.xaml.cs");Assert.Contains("wizard.ConfirmedCandidate?.IsRemoteCandidate",code);Assert.Contains("FindGameByExternalIdentityAsync",code);Assert.Contains("Elegir otra edición",code);Assert.DoesNotContain("candidate.IsExecutableDuplicate||candidate.HasStableDuplicateIdentity",code);
    }

    private GameCandidate Analysis()=>new(){SuggestedName="GTA V",ProductName="Grand Theft Auto V",FileDescription="Grand Theft Auto V",CompanyName="Rockstar Games",SourcePath=Path.Combine(root,"GTA V.lnk"),ResolvedTarget=Path.Combine(root,"GTA5.exe"),Kind=LaunchTargetKind.Shortcut};
    private async Task<(LibraryService Library,GameRepository Games)> ContextAsync(string name){var paths=new AppPaths(false,Path.Combine(root,name));var db=new SqliteDatabase(paths);await db.InitializeAsync();var games=new GameRepository(db);var library=new LibraryService(games,new GameInstallationRepository(db),new CategoryRepository(db),new SaveProfileRepository(db),new PathSafetyService(),new AuditTrailService(paths,db),db,paths);return(library,games);}
    private static string Source(params string[] parts){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!Directory.Exists(Path.Combine(directory.FullName,"src")))directory=directory.Parent;return File.ReadAllText(Path.Combine(directory!.FullName,Path.Combine(parts)));}

    private sealed class EditionProvider:IGameMetadataProvider
    {
        public string ProviderId=>"steam-public";public List<string> Searches{get;}=[];
        public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default){Searches.Add(query);return Task.FromResult<IReadOnlyList<GameCandidate>>([Candidate("100","GTA V Legacy",.93),Candidate("200","GTA V Enhanced",.94),Candidate("100","Grand Theft Auto V Legacy",.70)]);}
        public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default)=>Task.FromResult<GameMetadata?>(new(){OfficialTitle=externalId=="200"?"GTA V Enhanced":"GTA V Legacy",ProviderId=ProviderId,ExternalId=externalId});
        private GameCandidate Candidate(string id,string title,double score)=>new(){SuggestedName=title,ProviderId=ProviderId,ExternalId=id,MatchScore=score,Developer="Rockstar Games",Platforms=["Windows"]};
    }
    private sealed class RegressionProvider:IGameMetadataProvider
    {
        public string ProviderId=>"steam-public";
        public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default){var normalized=GameMetadataAssistant.NormalizeSearchText(query);var id=normalized.Contains("PROJECT CARS",StringComparison.OrdinalIgnoreCase)?"958400":normalized.Contains("METAL GEAR SOLID",StringComparison.OrdinalIgnoreCase)||normalized.Contains("MGS",StringComparison.OrdinalIgnoreCase)?"2417610":normalized.Contains("RED DEAD REDEMPTION",StringComparison.OrdinalIgnoreCase)||normalized.Contains("RDR",StringComparison.OrdinalIgnoreCase)?"1174180":normalized.Contains("ACE COMBAT",StringComparison.OrdinalIgnoreCase)?"502500":null;return Task.FromResult<IReadOnlyList<GameCandidate>>(id is null?[]:[new(){SuggestedName=query,ProviderId=ProviderId,ExternalId=id,MatchScore=.98}]);}
        public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default)=>Task.FromResult<GameMetadata?>(null);
    }
}
