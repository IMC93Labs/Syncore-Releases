using SynCore.Core;
using SynCore.Infrastructure;
using SynCore.App;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class AddGameAssistantV050Tests : IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v050-"+Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("Cyberpunk2077-Win64-Shipping.exe","Cyberpunk 2077")]
    [InlineData("THE_WITCHER_3_x64.exe","The Witcher 3")]
    public void ComplexExecutableNamesBecomeUsefulSearches(string source,string expected)=>Assert.Equal(expected,GameNameNormalizer.Normalize(source));

    [Fact]
    public async Task ExecutableFixtureIsReadOnlyAndExposesLocalMetadata()
    {
        Directory.CreateDirectory(root);var fixture=Path.Combine(root,"FixtureGame.exe");File.Copy(Environment.ProcessPath!,fixture);
        var before=File.GetLastWriteTimeUtc(fixture);var result=await new ExecutableInspectionService(new AppPaths(false,Path.Combine(root,"data"))).InspectAsync(fixture);
        Assert.True(result.Success);Assert.Equal(Path.GetFullPath(fixture),result.Path);Assert.Equal(root,result.WorkingDirectory);Assert.NotNull(result.ProductVersion);Assert.Equal(before,File.GetLastWriteTimeUtc(fixture));
    }

    [Fact]
    public async Task LocalCandidatesManualSearchAndFakeProviderAreExplicit()
    {
        var analysis=new GameCandidate{SuggestedName="Cyberpunk2077-Win64-Shipping",ResolvedTarget=Path.Combine(root,"Cyberpunk2077-Win64-Shipping.exe"),SourcePath=root,Kind=LaunchTargetKind.Executable,ProductName="Cyberpunk 2077",CompanyName="CD Projekt"};
        var local=new GameMetadataAssistant([]).BuildLocalCandidates(analysis);Assert.Contains(local,value=>value.SuggestedName=="Cyberpunk 2077");Assert.Contains(local,value=>value.IsNone);
        var manual=await new GameMetadataAssistant([]).SearchAsync("Mi juego manual");Assert.Contains(manual,value=>value.SuggestedName=="Mi juego manual");
        var remote=await new GameMetadataAssistant([new FakeProvider()]).SearchAsync("Nebula");Assert.Contains(remote,value=>value.ExternalId=="fake-1"&&value.ReleaseYear==2026&&value.CoverPath is not null);
    }

    [Fact]
    public async Task NormalizedExecutableAlreadyInLibraryIsRejectedAsDuplicate()
    {
        Directory.CreateDirectory(root);var fixture=Path.Combine(root,"DuplicateGame.exe");File.Copy(Environment.ProcessPath!,fixture);
        var paths=new AppPaths(false,Path.Combine(root,"duplicate-data"));var database=new SqliteDatabase(paths);await database.InitializeAsync();var games=new GameRepository(database);var installations=new GameInstallationRepository(database);var game=new Game{Name="Duplicate Game",ExecutablePath=fixture};await games.UpsertAsync(game);await installations.UpsertAsync(new GameInstallation{GameId=game.Id,DeviceId=paths.CurrentDeviceId,ExecutablePath=Path.GetFullPath(fixture),IsInstalled=true});
        var audit=new AuditTrailService(paths,database);var discovery=new GameDiscoveryService(new ExecutableInspectionService(paths),new WindowsShortcutInspectionService(),games,installations,audit,paths);var candidate=await discovery.InspectManualAsync(Path.Combine(root,".","DuplicateGame.exe"));
        Assert.True(candidate.IsExecutableDuplicate);Assert.Equal(game.Id,candidate.DuplicateGameId);
    }

    [Fact]
    public void ProviderMetadataNeverOverwritesUserEditedFields()
    {
        var game=new Game{Name="Nombre original",Description="Texto original",Developer="Local"};var editor=new GameEditorModel(game,new GameInstallation());game.Name="Nombre manual";game.Description="Texto manual";editor.CaptureManualEdits();
        GameMetadataMerger.Apply(game,new GameMetadata{OfficialTitle="Nombre remoto",Description="Texto remoto",Developer="Estudio",ProviderId="fake",ExternalId="1",Genres=["RPG"],Platforms=["PC"]});
        Assert.Equal("Nombre manual",game.Name);Assert.Equal("Texto manual",game.Description);Assert.Equal("Estudio",game.Developer);Assert.Equal(["RPG"],game.Genres);Assert.Equal(["PC"],game.Platforms);
    }

    [Fact]
    public void WizardRequiresExplicitConfirmationAndPreservesExistingFlowOrder()
    {
        var codigo=FindCodigo();var xaml=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","AddGameWizardWindow.xaml"));var code=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","AddGameWizardWindow.xaml.cs"));var main=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","MainWindow.xaml.cs"));
        Assert.Contains("No es ninguno",File.ReadAllText(Path.Combine(codigo,"src","SynCore.Infrastructure","GameMetadataAssistant.cs")));Assert.Contains("Búsqueda manual editable",xaml);Assert.Contains("Confirmar juego",code);Assert.Contains("Cancelar",xaml);Assert.Contains("DialogResult=false",code);
        var dialog=main.IndexOf("wizard.ShowDialog()!=true",StringComparison.Ordinal);var save=main.IndexOf("SaveGameAsync(wizard.Game",dialog,StringComparison.Ordinal);var savesFlow=main.IndexOf("AssociateSaveAsync(wizard.Game.Id",save,StringComparison.Ordinal);Assert.True(dialog>=0&&save>dialog&&savesFlow>save);Assert.Equal(1,Count(main,"SaveGameAsync(wizard.Game"));
        Assert.Contains("wizard.ConfirmedCandidate?.IsRemoteCandidate",main);Assert.Contains("FindGameByExternalIdentityAsync",main);Assert.DoesNotContain("IGoogleDrive",code);Assert.DoesNotContain("AssociateSave",code);
    }

    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
    private static int Count(string value,string term){int count=0,index=0;while((index=value.IndexOf(term,index,StringComparison.Ordinal))>=0){count++;index+=term.Length;}return count;}
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}

    private sealed class FakeProvider:IGameMetadataProvider
    {
        public string ProviderId=>"fake";
        public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameCandidate>>([new(){SuggestedName="Nebula",ProviderId=ProviderId,ExternalId="fake-1",ReleaseYear=2026,Developer="Fake Studio",CoverPath="fixture-cover.png",MatchScore=.9}]);
        public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default)=>Task.FromResult<GameMetadata?>(new(){OfficialTitle="Nebula",ProviderId=ProviderId,ExternalId=externalId});
    }
}
