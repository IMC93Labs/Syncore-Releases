using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SteamIdentityResolutionV055aTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v055a-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task MgsDeltaSteamAppIdResolvesBeforeTextSearch()
    {
        var exe=CreateExecutable("Standalone","MGSDelta.exe");await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(exe)!,"steam_appid.txt"),"2417610");var provider=new SteamFixtureProvider();var assistant=Assistant(provider,new([],false));var result=await assistant.SearchForAnalysisAsync(Analysis(exe,"MGSDelta"));
        Assert.Equal("2417610",result.Candidates[0].ExternalId);Assert.Equal("METAL GEAR SOLID Δ: SNAKE EATER",result.Candidates[0].SuggestedName);Assert.Equal("Detectado mediante instalación de Steam",result.Candidates[0].DetectionSource);Assert.Empty(provider.Searches);Assert.Equal(["2417610"],provider.Details);
    }

    [Fact]
    public async Task ProjectCarsManifestMatchesInstallationDirectory()
    {
        var library=Path.Combine(root,"SteamLibrary");var exe=CreateExecutable(Path.Combine("SteamLibrary","steamapps","common","Project CARS 3"),"ProjectCARS3.exe");WriteManifest(library,"958400","Project CARS 3");var resolution=await new SteamInstallationIdentityResolver([library],false).ResolveAsync(Analysis(exe,"Project CARS 3"));Assert.Equal("958400",resolution!.AppId);
        var result=await Assistant(new SteamFixtureProvider(),new([library],false)).SearchForAnalysisAsync(Analysis(exe,"Project CARS 3"));Assert.Equal("958400",result.Candidates[0].ExternalId);
    }

    [Fact]
    public async Task LibraryFoldersFindsGameInSecondaryLibrary()
    {
        var primary=Path.Combine(root,"Primary");var secondary=Path.Combine(root,"Secondary");Directory.CreateDirectory(Path.Combine(primary,"steamapps"));var encoded=secondary.Replace("\\","\\\\");await File.WriteAllTextAsync(Path.Combine(primary,"steamapps","libraryfolders.vdf"),$"\"libraryfolders\" {{ \"1\" {{ \"path\" \"{encoded}\" }} }}");var exe=CreateExecutable(Path.Combine("Secondary","steamapps","common","Project CARS 3"),"ProjectCARS3.exe");WriteManifest(secondary,"958400","Project CARS 3");var result=await new SteamInstallationIdentityResolver([primary],false).ResolveAsync(Analysis(exe,"Project CARS 3"));Assert.Equal("958400",result!.AppId);
    }

    [Theory]
    [InlineData("2417610","2417610")]
    [InlineData("https://store.steampowered.com/app/958400/Project_CARS_3/","958400")]
    public async Task ManualAppIdAndStoreUrlLoadDirectly(string input,string expected)
    {
        var provider=new SteamFixtureProvider();var result=await Assistant(provider).SearchWithStatusAsync(input);Assert.Equal(expected,result.Candidates[0].ExternalId);Assert.Empty(provider.Searches);Assert.Equal([expected],provider.Details);Assert.True(result.Candidates[^1].IsManualConfiguration);
    }

    [Fact]
    public async Task RememberedCorrectionIsProfileLocalReusableAndReplaceable()
    {
        var exe=CreateExecutable("Remembered","MGSDelta.exe");var analysis=Analysis(exe,"MGSDelta");var profile=new AppPaths(false,Path.Combine(root,"ProfileA"));var otherProfile=new AppPaths(false,Path.Combine(root,"ProfileB"));var store=new SteamIdentityCorrectionStore(profile);await store.RememberAsync(analysis,"2417610");var provider=new SteamFixtureProvider();var first=await new GameMetadataAssistant([provider],null,store).SearchForAnalysisAsync(analysis);Assert.Equal("2417610",first.Candidates[0].ExternalId);Assert.NotEmpty(provider.Searches);
        await store.RememberAsync(analysis,"958400");provider=new();var replaced=await new GameMetadataAssistant([provider],null,store).SearchForAnalysisAsync(analysis);Assert.Equal("958400",replaced.Candidates[0].ExternalId);Assert.False(File.Exists(Path.Combine(otherProfile.ConfigDirectory,"steam-identity-corrections.json")));Assert.StartsWith(profile.ConfigDirectory,Path.GetFullPath(Path.Combine(profile.ConfigDirectory,"steam-identity-corrections.json")),StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task IncorrectManifestIsRejectedAndInstallationRemainsReadOnly()
    {
        var library=Path.Combine(root,"BadLibrary");var exe=CreateExecutable(Path.Combine("BadLibrary","steamapps","common","Wrong Folder"),"game.exe");WriteManifest(library,"958400","Different Folder",contentAppId:"2417610");var before=Inventory(Path.Combine(root,"BadLibrary"));var result=await new SteamInstallationIdentityResolver([library],false).ResolveAsync(Analysis(exe,"Unknown"));var after=Inventory(Path.Combine(root,"BadLibrary"));Assert.Null(result);Assert.Equal(before,after);
    }

    [Fact]
    public async Task AliasesAndTextSearchKeepRdrAceAndProjectCarsWorking()
    {
        var assistant=Assistant(new SteamFixtureProvider());var mgs=assistant.BuildSearchQueries(Analysis(Path.Combine("C:\\Games","MGSDelta.exe"),"MGSDelta"));var pcars=assistant.BuildSearchQueries(Analysis(Path.Combine("C:\\Games","PCARS3.exe"),"PCARS3"));Assert.Contains("Metal Gear Solid Delta Snake Eater",mgs,StringComparer.OrdinalIgnoreCase);Assert.Contains("Project CARS 3",pcars,StringComparer.OrdinalIgnoreCase);
        var mgsResult=await assistant.SearchForAnalysisAsync(Analysis(Path.Combine("C:\\Games","MGSDelta.exe"),"MGSDelta"));Assert.Equal("2417610",mgsResult.Candidates[0].ExternalId);
        foreach(var title in new[]{"Project CARS 3","Red Dead Redemption 2","ACE COMBAT 7 SKIES UNKNOWN"}){var result=await assistant.SearchWithStatusAsync(title);Assert.True(result.Candidates[0].IsRemoteCandidate,title);}
    }

    [Fact]
    public void WizardPersistsOnlyConfirmedManualRemoteSelection()
    {
        var code=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App","AddGameWizardWindow.xaml.cs"));Assert.Contains("lastSearchWasManual=!useDetectedMetadata",code);Assert.Contains("lastSearchWasManual&&selected.IsRemoteCandidate",code);Assert.Contains("assistant.RememberIdentityAsync(analysis,selected)",code);
    }

    [Fact]
    public void VerifiedAppIdCandidateIsNotDiscardedWhenRetiredGameHasNoArtwork()
    {
        var direct=new GameCandidate{SuggestedName="Retirado",ProviderId="steam-public",ExternalId="958400",MatchScore=.999,DetailsLoadState=CandidateDetailsLoadState.Loaded};Assert.Contains(direct,CandidateQualityFilter.Finalize([direct,new(){SuggestedName="Manual",IsManualConfiguration=true}]));
    }

    private GameMetadataAssistant Assistant(SteamFixtureProvider provider,SteamInstallationIdentityResolver? resolver=null)=>new([provider],resolver);
    private string CreateExecutable(string relative,string name){var directory=Path.Combine(root,relative);Directory.CreateDirectory(directory);var path=Path.Combine(directory,name);File.WriteAllBytes(path,[0x4D,0x5A]);return path;}
    private static GameCandidate Analysis(string exe,string name)=>new(){SuggestedName=name,ResolvedTarget=exe,SourcePath=exe,Kind=LaunchTargetKind.Executable};
    private static void WriteManifest(string library,string fileAppId,string installDir,string? contentAppId=null){var steamApps=Path.Combine(library,"steamapps");Directory.CreateDirectory(steamApps);File.WriteAllText(Path.Combine(steamApps,$"appmanifest_{fileAppId}.acf"),$"\"AppState\" {{ \"appid\" \"{contentAppId??fileAppId}\" \"installdir\" \"{installDir}\" }}");}
    private static string[] Inventory(string directory)=>Directory.EnumerateFiles(directory,"*",SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase).Select(path=>$"{Path.GetRelativePath(directory,path)}|{File.GetLastWriteTimeUtc(path).Ticks}|{Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)))}").ToArray();
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    private sealed class SteamFixtureProvider:IGameMetadataProvider
    {
        public string ProviderId=>"steam-public";public List<string> Searches { get; }=[];public List<string> Details { get; }=[];
        public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default){Searches.Add(query);var item=query.Contains("Metal Gear Solid Delta Snake Eater",StringComparison.OrdinalIgnoreCase)?Candidate("2417610","METAL GEAR SOLID Δ: SNAKE EATER"):query.Contains("Project CARS 3",StringComparison.OrdinalIgnoreCase)?Candidate("958400","Project CARS 3"):query.Contains("Red Dead Redemption 2",StringComparison.OrdinalIgnoreCase)?Candidate("1174180","Red Dead Redemption 2"):query.Contains("ACE COMBAT 7",StringComparison.OrdinalIgnoreCase)?Candidate("502500","ACE COMBAT 7: SKIES UNKNOWN"):null;return Task.FromResult<IReadOnlyList<GameCandidate>>(item is null?[]:[item]);}
        public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default){Details.Add(externalId);var title=externalId switch{"2417610"=>"METAL GEAR SOLID Δ: SNAKE EATER","958400"=>"Project CARS 3","1174180"=>"Red Dead Redemption 2","502500"=>"ACE COMBAT 7: SKIES UNKNOWN",_=>null};return Task.FromResult<GameMetadata?>(title is null?null:new(){OfficialTitle=title,ProviderId=ProviderId,ExternalId=externalId});}
        private GameCandidate Candidate(string id,string title)=>new(){SuggestedName=title,ProviderId=ProviderId,ExternalId=id,MatchScore=.98};
    }
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}
}
