using SynCore.Core;
using SynCore.Infrastructure;
using Microsoft.Data.Sqlite;
using System.Net;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DiscoveryPipelineAndLauncherResolutionFixV056hTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v056h-"+Guid.NewGuid().ToString("N"));

    [Theory][InlineData("Grand Theft Auto V")][InlineData("GTA V")][InlineData("Grand Theft Auto")]
    public async Task StrongBaseQueryAlwaysContinuesFromSteamIntoWikidata(string query)
    {
        var wiki=new EditionWiki();var log=new List<string>();var result=await new GameMetadataAssistant([new BroadSteam()],wikidataResolver:wiki,diagnosticLog:log.Add).SearchWithContextAsync(query,Context());var ids=result.Candidates.Where(value=>value.IsRemoteCandidate).Select(value=>value.ExternalId).ToArray();Assert.Contains("271590",ids);Assert.Contains("3240220",ids);Assert.Equal(1,wiki.Calls);Assert.Contains(log,value=>value.StartsWith("WikidataStarted=True",StringComparison.Ordinal));Assert.Contains(log,value=>value.StartsWith("FinalCandidates=",StringComparison.Ordinal)&&value.Contains("271590",StringComparison.Ordinal)&&value.Contains("3240220",StringComparison.Ordinal));var other=Assert.Single(result.Candidates,value=>value.ExternalId=="12210");Assert.Equal("Steam público",other.DetectionSource);Assert.True(other.MatchScore<result.Candidates.First(value=>value.ExternalId=="271590").MatchScore);
    }

    [Fact] public async Task DiagnosticLogAlwaysContainsEveryStageWhenWikidataIsSkipped()
    {
        var log=new List<string>();var wiki=new EditionWiki();await new GameMetadataAssistant([new ExactSteam()],wikidataResolver:wiki,diagnosticLog:log.Add).SearchWithStatusAsync("Red Dead Redemption 2");Assert.Equal(0,wiki.Calls);foreach(var key in Keys)Assert.Contains(log,value=>value.StartsWith(key+"=",StringComparison.Ordinal));Assert.Contains(log,value=>value.StartsWith("WikidataStarted=False",StringComparison.Ordinal));Assert.Contains("WikidataEntity=",log);Assert.Contains("RelatedEditionAppIds=",log);
    }

    [Fact] public async Task NonexistentInferredExecutableFromLauncherIsNeverAccepted()
    {
        var shortcut=File("GTA V.lnk");var missing=Path.Combine(root,"PlayGTAV.exe");var discovery=await DiscoveryAsync(new FakeResolution(new(true,shortcut,missing,"PlayGTAV.exe",root,missing,false,[])));var candidate=await discovery.InspectManualAsync(shortcut);Assert.Equal(shortcut,candidate.LaunchPath);Assert.Null(candidate.ResolvedExecutablePath);Assert.Equal(shortcut,candidate.ResolvedTarget);Assert.Null(candidate.MainProcessName);Assert.DoesNotContain("PlayGTAV.exe",candidate.ResolvedTarget,StringComparison.OrdinalIgnoreCase);
    }

    [Fact] public async Task ShortcutArgumentsAndIconLocationCannotBecomeResolvedExecutable()
    {
        var shortcut=File("GTA V args.lnk");var missing=Path.Combine(root,"PlayGTAV.exe");var inspector=new FakeShortcut(new(false,shortcut,null,$"\"{missing}\"",root,missing,null,LaunchTargetKind.Shortcut,true,[]));var result=await new LaunchTargetResolver(inspector).ResolveAsync(shortcut);Assert.Equal(shortcut,result.LaunchPath);Assert.Null(result.ResolvedExecutablePath);Assert.False(result.Success);
    }

    [Fact] public async Task ExistingExeResolvesButOriginalLnkRemainsLaunchPath()
    {
        var shortcut=File("GTA V valid.lnk");var exe=File("GTA5.exe");var result=await new LaunchTargetResolver(new FakeShortcut(new(true,shortcut,exe,null,root,null,null,LaunchTargetKind.Executable,false,[]))).ResolveAsync(shortcut);Assert.True(result.Success);Assert.Equal(shortcut,result.LaunchPath);Assert.Equal(exe,result.ResolvedExecutablePath);Assert.True(System.IO.File.Exists(result.ResolvedExecutablePath));
    }

    [Fact] public async Task LibraryNeverPersistsNonexistentResolvedExecutableAndKeepsSelectedLauncher()
    {
        var paths=new AppPaths(false,Path.Combine(root,"library"));var db=new SqliteDatabase(paths);await db.InitializeAsync();var games=new GameRepository(db);var installations=new GameInstallationRepository(db);var library=new LibraryService(games,installations,new CategoryRepository(db),new SaveProfileRepository(db),new PathSafetyService(),new AuditTrailService(paths,db),db,paths);var shortcut=File("GTA V saved.lnk");var missing=Path.Combine(root,"PlayGTAV.exe");var game=new Game{Name="Grand Theft Auto V",ExecutablePath=missing};var installation=new GameInstallation{GameId=game.Id,LaunchPath=shortcut,ShortcutPath=shortcut,ResolvedExecutablePath=missing,ExecutablePath=missing,IsInstalled=true};await library.SaveAsync(game,installation);var saved=Assert.IsType<GameInstallation>(await installations.GetAsync(game.Id,paths.CurrentDeviceId));Assert.Equal(shortcut,saved.LaunchPath);Assert.Equal(shortcut,saved.ShortcutPath);Assert.Null(saved.ResolvedExecutablePath);Assert.Null(saved.ExecutablePath);Assert.Null((await games.GetAsync(game.Id))!.ExecutablePath);
    }

    [Fact] public void WizardAndLauncherOnlyDisplayExistingResolvedExeAndPlayUsesLaunchPath()
    {
        var wizard=Source("src","SynCore.App","AddGameWizardWindow.xaml.cs");var launcher=Source("src","SynCore.Infrastructure","GameLauncherService.cs");var draft=Source("src","SynCore.App","MainViewModel.cs");Assert.Contains("ValidResolvedExecutable(proposed)",wizard);Assert.Contains("File.Exists(proposed)",draft);Assert.Contains("runtime.Start(preparation.SourcePath!",launcher);Assert.Contains("installation.LaunchPath??",launcher);
    }

    private async Task<GameDiscoveryService> DiscoveryAsync(ILaunchTargetResolver resolver){var paths=new AppPaths(false,Path.Combine(root,"data-"+Guid.NewGuid().ToString("N")));var db=new SqliteDatabase(paths);await db.InitializeAsync();return new(new RejectExecutables(),new FakeShortcut(new(false,"",null,null,null,null,null,LaunchTargetKind.Shortcut,true,[])),new GameRepository(db),new GameInstallationRepository(db),new AuditTrailService(paths,db),paths,launchTargets:resolver);}
    private string File(string name){var path=Path.Combine(root,name);Directory.CreateDirectory(Path.GetDirectoryName(path)!);System.IO.File.WriteAllBytes(path,[]);return Path.GetFullPath(path);}
    private static GameCandidate Context()=>new(){SuggestedName="Grand Theft Auto V",ProductName="Grand Theft Auto V",FileDescription="Grand Theft Auto V",CompanyName="Rockstar Games",SourcePath=@"C:\Games\GTA V\GTA V.lnk",LaunchPath=@"C:\Games\GTA V\GTA V.lnk",Kind=LaunchTargetKind.Shortcut};
    private static readonly string[] Keys=["Query","SteamCandidates","WikidataStarted","WikidataEntity","BaseAppIds","RelatedEditionAppIds","CandidatesBeforeFilter","CandidatesAfterFilter","FinalCandidates"];
    private static string Source(params string[] parts){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!Directory.Exists(Path.Combine(directory.FullName,"src")))directory=directory.Parent;return System.IO.File.ReadAllText(Path.Combine(directory!.FullName,Path.Combine(parts)));}
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    private sealed class EditionWiki:IWikidataGameIdentityResolver
    {
        public int Calls{get;private set;}private static readonly IReadOnlyList<WikidataGameIdentity> Values=[new("QBASE","271590","Grand Theft Auto V Legacy",[],"Rockstar North","Rockstar Games",null,["Windows"],null,null,120),new("QENH","3240220","Grand Theft Auto V Enhanced",[],"Rockstar North","Rockstar Games",null,["Windows"],null,null,115)];public Task<WikidataGameIdentity?> ResolveAsync(IReadOnlyList<string> queries,string? companyName,int? year,CancellationToken ct=default){Calls++;return Task.FromResult<WikidataGameIdentity?>(Values[0]);}public Task<IReadOnlyList<WikidataGameIdentity>> ResolveAllAsync(IReadOnlyList<string> queries,string? companyName,int? year,CancellationToken ct=default){Calls++;return Task.FromResult(Values);}
    }
    private sealed class BroadSteam:IGameMetadataProvider
    {
        public string ProviderId=>"steam-public";public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameCandidate>>([new(){SuggestedName="Grand Theft Auto V Enhanced",ProviderId=ProviderId,ExternalId="3240220",DetectionSource="Steam público",MatchScore=.94},new(){SuggestedName="Grand Theft Auto IV",ProviderId=ProviderId,ExternalId="12210",DetectionSource="Steam público",MatchScore=.2}]);public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default)=>Task.FromResult<GameMetadata?>(null);
    }
    private sealed class ExactSteam:IGameMetadataProvider
    {
        public string ProviderId=>"steam-public";public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameCandidate>>([new(){SuggestedName=query,ProviderId=ProviderId,ExternalId="1174180",DetectionSource="Steam público",MatchScore=.99}]);public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default)=>Task.FromResult<GameMetadata?>(null);
    }
    private sealed class FakeResolution(LaunchTargetResolution value):ILaunchTargetResolver{public Task<LaunchTargetResolution> ResolveAsync(string launchPath,CancellationToken ct=default)=>Task.FromResult(value);}
    private sealed class FakeShortcut(ShortcutInspectionResult value):IShortcutInspectionService{public Task<ShortcutInspectionResult> InspectAsync(string path,CancellationToken ct=default)=>Task.FromResult(value);}
    private sealed class RejectExecutables:IExecutableInspectionService{public Task<ExecutableInspectionResult> InspectAsync(string path,Guid? gameId=null,CancellationToken ct=default)=>throw new Xunit.Sdk.XunitException("No se debe inspeccionar un EXE inexistente: "+path);}
}
