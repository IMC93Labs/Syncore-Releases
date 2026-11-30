using System.Windows;
using System.Windows.Controls;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class EditGameWizardTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-edit-"+Guid.NewGuid().ToString("N"));
    private sealed class NoTheme:IWindowThemeService{public void Attach(Window window){}}

    private AppPaths Paths(){var paths=new AppPaths(false,root);paths.EnsureDirectories();return paths;}
    private static string Put(string directory,string name,params byte[] bytes){Directory.CreateDirectory(directory);var path=Path.Combine(directory,name);File.WriteAllBytes(path,bytes);return path;}
    private static (string Assets,string Selected,string Selections) Scopes(AppPaths paths,Guid id)=>
        (Path.Combine(paths.LibraryAssetsDirectory,id.ToString("N")),Path.Combine(paths.LibraryAssetsDirectory,"SelectedVisuals"),Path.Combine(paths.MetadataCacheDirectory,"VisualSelections"));

    [Fact]
    public void RestoringPutsBackReplacedAndDeletedImagesAndRemovesOnlyTheNewOnesOfThatGame()
    {
        var paths=Paths();var id=Guid.NewGuid();var other=Guid.NewGuid();var (assets,selected,selections)=Scopes(paths,id);
        var cover=Put(assets,"cover.jpg",1);var icon=Put(assets,"icon.ico",2);
        var visual=Put(selected,$"{id:N}-cover-a.jpg",3);var choice=Put(selections,$"{id:N}-cover.json",4);
        var foreign=Put(selected,$"{other:N}-cover-b.jpg",5);

        var snapshot=MediaEditSnapshot.Capture(id,paths);
        File.WriteAllBytes(cover,[9]);File.Delete(icon);File.Delete(visual);File.WriteAllBytes(choice,[9]);
        var added=Put(assets,"logo.png",9);var addedVisual=Put(selected,$"{id:N}-logo-c.png",9);
        var foreignAdded=Put(selected,$"{other:N}-logo-d.png",6);

        Assert.True(snapshot.Restore());

        Assert.Equal(new byte[]{1},File.ReadAllBytes(cover));Assert.Equal(new byte[]{2},File.ReadAllBytes(icon));
        Assert.Equal(new byte[]{3},File.ReadAllBytes(visual));Assert.Equal(new byte[]{4},File.ReadAllBytes(choice));
        Assert.False(File.Exists(added));Assert.False(File.Exists(addedVisual));
        Assert.True(File.Exists(foreign));Assert.True(File.Exists(foreignAdded));
    }

    private static Game Card()=>new()
    {
        Name="Mi juego",SortName="Juego, Mi",Description=null,LocalFileDescription="Texto del ejecutable",Developer="Estudio",
        MetadataProviderId="steam-public",MetadataExternalId="10",CoverPath=@"C:\ficticio\cover.jpg",BackgroundPath=@"C:\ficticio\background.jpg",
        FullscreenBackgroundPath=@"C:\ficticio\fullscreen.jpg",Categories=["Carreras"],ReleaseDate=new DateTimeOffset(2020,8,28,0,0,0,TimeSpan.Zero)
    };

    private AddGameWizardWindow Editor(Game game,AppPaths paths)=>
        AddGameWizardWindow.ForEditing(game,new GameInstallation{GameId=game.Id},[],new NoTheme(),paths,null,null,null);

    private static Visibility Shown(AddGameWizardWindow window,string name)=>((FrameworkElement)window.FindName(name)).Visibility;

    [Fact]
    public void EditingOpensOnTheFilledCardWithDirectAccessAndSaveEverywhere()=>WpfTestHost.Run(async()=>
    {
        var window=Editor(Card(),Paths());
        try
        {
            Assert.Equal("Editar juego",window.Title);
            Assert.Equal("Mi juego",((TextBox)window.FindName("NameBox")).Text);
            foreach(var section in new[]{0,2,1})
            {
                // Awaited: the first visit to the search needs this thread to finish.
                await window.ShowEditSectionAsync(section);
                if(section==0)Assert.Equal("No hay resultados. Prueba a buscar con otro nombre.",((TextBlock)window.FindName("CandidatePreviewStatus")).Text);
                Assert.Equal(Visibility.Visible,Shown(window,"SaveEditButton"));Assert.Equal(Visibility.Visible,Shown(window,"EditTabs"));
                Assert.Equal(section==0?Visibility.Visible:Visibility.Collapsed,Shown(window,"CandidatePage"));
                Assert.Equal(section==1?Visibility.Visible:Visibility.Collapsed,Shown(window,"PreviewPage"));
                Assert.Equal(section==2?Visibility.Visible:Visibility.Collapsed,Shown(window,"EditOptionsPage"));
                Assert.Equal(Visibility.Collapsed,Shown(window,"SavePage"));
            }
        }
        finally{window.Close();}
    });

    [Fact]
    public void SavingWithoutChangesLeavesTheCardAsItWas()=>WpfTestHost.Run(()=>
    {
        var game=Card();var window=Editor(game,Paths());
        try
        {
            window.ShowEditSectionAsync(2).GetAwaiter().GetResult();window.ShowEditSectionAsync(1).GetAwaiter().GetResult();
            Assert.True(window.PrepareEditedCard().Success);
            // A game that is not installed is saved as a card only.
            Assert.False(window.LaunchChanged);
            Assert.Empty(game.UserEditedMetadataFields);
            Assert.Equal("Juego, Mi",game.SortName);Assert.Null(game.Description);
            Assert.Equal(@"C:\ficticio\cover.jpg",game.CoverPath);Assert.Equal(@"C:\ficticio\background.jpg",game.BackgroundPath);
            Assert.Equal(@"C:\ficticio\fullscreen.jpg",game.FullscreenBackgroundPath);
            Assert.Equal("10",game.MetadataExternalId);Assert.Equal(new[]{"Carreras"},game.Categories);
            Assert.Equal(new DateTimeOffset(2020,8,28,0,0,0,TimeSpan.Zero),game.ReleaseDate);
        }
        finally{window.Close();}
    });

    [Fact]
    public void TypedChangesSurviveChangingSectionAndAreMarkedAsPersonal()=>WpfTestHost.Run(()=>
    {
        var game=Card();var window=Editor(game,Paths());
        try
        {
            ((TextBox)window.FindName("NameBox")).Text="Nombre nuevo";
            window.ShowEditSectionAsync(2).GetAwaiter().GetResult();
            ((TextBox)window.FindName("EditShortDescriptionBox")).Text="Corta";
            window.ShowEditSectionAsync(1).GetAwaiter().GetResult();
            Assert.Equal("Nombre nuevo",((TextBox)window.FindName("NameBox")).Text);
            Assert.True(window.PrepareEditedCard().Success);
            Assert.Equal("Nombre nuevo",game.Name);Assert.Equal("Juego, Mi",game.SortName);
            Assert.Contains(nameof(Game.Name),game.UserEditedMetadataFields);
            Assert.False(window.LaunchChanged);
            window.Installation.ForceAntiUac=true;
            Assert.True(window.LaunchChanged);
        }
        finally{window.Close();}
    });

    [Fact]
    public void CancellingAnExistingCardKeepsItsImagesAndDiscardsTheNewOnes()=>WpfTestHost.Run(()=>
    {
        var paths=Paths();var game=Card();var (assets,_,_)=Scopes(paths,game.Id);var cover=Put(assets,"cover.jpg",1,2,3);
        var window=Editor(game,paths);
        File.WriteAllBytes(cover,[9]);var added=Put(assets,"background.jpg",9);
        window.Close();
        Assert.Equal(new byte[]{1,2,3},File.ReadAllBytes(cover));Assert.False(File.Exists(added));
    });

    [Fact]
    public void AddOnsAreListedAfterTheBaseGameAndLabelled()
    {
        static GameCandidate Result(string name,bool addOn,double score)=>new(){SuggestedName=name,ProviderId="steam-public",ExternalId=name,IsAdditionalContent=addOn,MatchScore=score,CoverPath="c"};
        var listed=CandidateQualityFilter.Finalize([Result("Juego Expansión",true,1),Result("Juego",false,.9)]);
        Assert.Equal(new[]{"Juego","Juego Expansión"},listed.Select(value=>value.SuggestedName));
        Assert.EndsWith("Contenido adicional",listed[1].Provenance);Assert.DoesNotContain("Contenido adicional",listed[0].Provenance);
    }

    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch(IOException){}}
}
