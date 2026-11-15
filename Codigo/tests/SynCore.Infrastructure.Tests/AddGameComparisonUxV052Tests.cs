using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class AddGameComparisonUxV052Tests
{
    [Fact]
    public void CandidateCardsExposeIndependentMediaProvenanceAndMissingData()
    {
        var xaml=AppFile("AddGameWizardWindow.xaml");
        foreach(var binding in new[]{"PreviewImagePath","BackgroundPath","DescriptionPreview","Provenance","ReleaseYear","Developer","CoverAvailability","BackgroundAvailability","DescriptionAvailability"})Assert.Contains($"Binding {binding}",xaml);
        Assert.Contains("Icono del juego",xaml);Assert.Contains("LocalExecutableIcon",xaml);Assert.DoesNotContain("IconPath}"+" Stretch=\"UniformToFill\"",xaml);
        var first=new GameCandidate{SuggestedName="Uno",ProviderId="steam-public",ExternalId="1",CoverPath="cover-1",BackgroundPath="hero-1",Description="Descripción 1",MatchScore=.91};
        var second=new GameCandidate{SuggestedName="Dos",ProviderId="steam-public",ExternalId="2",CoverPath="cover-2",BackgroundPath="hero-2",Description="Descripción 2",MatchScore=.62};
        Assert.Equal("Steam · Coincidencia alta",first.Provenance);Assert.NotEqual(first.PreviewImagePath,second.PreviewImagePath);Assert.NotEqual(first.BackgroundPath,second.BackgroundPath);Assert.Equal("○ Sin portada",new GameCandidate().CoverAvailability);
    }

    [Fact]
    public void DarkIntegratedViewerReturnsWithoutChangingCandidateSelection()
    {
        var xaml=AppFile("AddGameWizardWindow.xaml");var code=AppFile("AddGameWizardWindow.xaml.cs");
        foreach(var value in new[]{"ArtworkViewer","CandidateCoverMedia","CandidateBackgroundMedia","Cerrar  (Esc)","WindowStyle=\"None\"","DarkTitleBar","WizardScrollBarStyle"})Assert.Contains(value,xaml);
        Assert.Contains("e.Key==Key.Escape&&ArtworkViewer.Visibility==Visibility.Visible",code);Assert.Contains("CloseArtworkViewer()",code);Assert.Contains("CandidateList.Focus()",code);Assert.DoesNotContain("CandidateList.SelectedItem=null",code);Assert.DoesNotContain("Background=\"White\"",xaml,StringComparison.OrdinalIgnoreCase);Assert.DoesNotContain("#FFFFFF",xaml,StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CompleteEditableCardProtectsEveryManualMetadataField()
    {
        var xaml=AppFile("AddGameWizardWindow.xaml");var code=AppFile("AddGameWizardWindow.xaml.cs");
        foreach(var control in new[]{"NameBox","PreviewIcon","DescriptionBox","DeveloperBox","PublisherBox","ReleaseDateBox","GenresBox","PlatformsBox","ProviderBox","ExternalIdBox"})Assert.Contains($"x:Name=\"{control}\"",xaml);
        foreach(var field in new[]{"Game.Name","Game.Developer","Game.Publisher","Game.Description","Game.ReleaseDate","Game.Genres","Game.Platforms","Game.IconPath","Game.CoverPath","Game.BackgroundPath"})Assert.Contains($"nameof({field})",code);
        var game=new Game{Name="Manual",Developer="Dev",Publisher="Pub",Description="Texto",ReleaseDate=new DateTimeOffset(2024,1,2,0,0,0,TimeSpan.Zero),Genres=["Acción"],Platforms=["Windows"],IconPath="icon",CoverPath="cover",BackgroundPath="hero"};
        foreach(var field in new[]{nameof(Game.Name),nameof(Game.Developer),nameof(Game.Publisher),nameof(Game.Description),nameof(Game.ReleaseDate),nameof(Game.Genres),nameof(Game.Platforms),nameof(Game.IconPath),nameof(Game.CoverPath),nameof(Game.BackgroundPath)})game.UserEditedMetadataFields.Add(field);
        GameMetadataMerger.Apply(game,new GameMetadata{OfficialTitle="Remoto",Developer="Remote",Publisher="Remote",Description="Remota",ReleaseDate=DateTimeOffset.UtcNow,Genres=["RPG"],Platforms=["Linux"],IconPath="remote-icon",CoverPath="remote-cover",BackgroundPath="remote-hero",ProviderId="fixture",ExternalId="42"});
        Assert.Equal("Manual",game.Name);Assert.Equal("Texto",game.Description);Assert.Equal(["Acción"],game.Genres);Assert.Equal("icon",game.IconPath);Assert.Equal("cover",game.CoverPath);Assert.Equal("hero",game.BackgroundPath);Assert.Equal("42",game.MetadataExternalId);
    }

    [Fact]
    public async Task StableAppIdAndCacheFlowRemainUnchanged()
    {
        var provider=new FakeProvider();var assistant=new GameMetadataAssistant([provider]);var candidate=new GameCandidate{SuggestedName="Correcto",ProviderId="fake",ExternalId="77"};using var comparison=new GameCandidateComparisonService(assistant);
        var first=await comparison.SelectAsync(candidate);var second=await comparison.SelectAsync(candidate);
        Assert.Equal("77",first!.Metadata!.ExternalId);Assert.Equal("cover-77",first.Metadata.CoverPath);Assert.Equal("hero-77",first.Metadata.BackgroundPath);Assert.Equal("Descripción 77",first.Metadata.Description);Assert.Equal("77",second!.Candidate.ExternalId);Assert.Equal(1,provider.DetailCalls);
    }

    [Fact]
    public void CancelStillCannotPersistAGame()
    {
        var code=AppFile("AddGameWizardWindow.xaml.cs");var main=AppFile("MainWindow.xaml.cs");Assert.Contains("DialogResult=false",code);var dialog=main.IndexOf("wizard.ShowDialog()!=true",StringComparison.Ordinal);var save=main.IndexOf("SaveGameAsync(wizard.Game",StringComparison.Ordinal);Assert.True(dialog>=0&&save>dialog);
    }

    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",name));
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}

    private sealed class FakeProvider:IGameMetadataProvider
    {
        public string ProviderId=>"fake";public int DetailCalls { get; private set; }
        public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameCandidate>>([]);
        public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default){DetailCalls++;return Task.FromResult<GameMetadata?>(new(){OfficialTitle="Correcto",ProviderId=ProviderId,ExternalId=externalId,CoverPath=$"cover-{externalId}",BackgroundPath=$"hero-{externalId}",Description=$"Descripción {externalId}"});}
    }
}
