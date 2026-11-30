using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SynCoreGameEditorV3B4Tests
{
    [Fact] public void AddAndEditPreserveFieldsBrowseSaveCancelMediaAndSavePaths()
    {
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","SynCore.App"));
        var add=File.ReadAllText(Path.Combine(root,"AddGameWizardWindow.xaml"));
        var edit=File.ReadAllText(Path.Combine(root,"GameEditorWindow.xaml"));
        foreach(var value in new[]{"NameBox","DeveloperBox","PublisherBox","ReleaseDateBox","PlatformsBox","GenresBox","DescriptionBox","SavePathBox"})Assert.Contains($"x:Name=\"{value}\"",add);
        foreach(var value in new[]{"ChooseSave_Click","SaveShortcut_Click","%APPDATA%","%LOCALAPPDATA%","%LOCALLOW%","%DOCUMENTS%","OpenMultimedia_Click","Cancel_Click","Next_Click"})Assert.Contains(value,add);
        foreach(var binding in new[]{"Game.Name","Installation.LaunchPath","Installation.ResolvedExecutablePath","Game.LaunchUri","Game.Arguments","Game.WorkingDirectory","Game.MainProcessName","CategoriesText","Game.CoverPath","Game.BackgroundPath","Game.LogoPath","Game.IconPath","Installation.ForceAntiUac"})Assert.Contains(binding,edit);
        foreach(var value in new[]{"BrowseLauncher_Click","BrowseResolvedExecutable_Click","OpenMultimedia_Click","RestoreAutomaticAsset_Click","Tag=\"Icon\"","Save_Click","IsCancel=\"True\""})Assert.Contains(value,edit);
        Assert.Contains("SynCore.Input.TextBox",edit);
        Assert.Contains("SynCore.Card.Elevated",add+edit);
    }

    [Fact] public void EditorValidationKeepsGameIdentityAndCurrentSavePreparation()
    {
        var id=Guid.NewGuid();var game=new Game{Id=id,Name="Juego sintético",Categories=["Acción"]};var installation=new GameInstallation{GameId=id,IsInstalled=true};var model=new GameEditorModel(game,installation){CategoriesText="Acción, Aventura"};
        var result=GameEditorWorkflow.ValidateAndPrepare(model);
        Assert.True(result.Success);Assert.Equal(id,game.Id);Assert.Equal(id,installation.GameId);Assert.Equal(["Acción","Aventura"],game.Categories);
        Assert.False(GameEditorWorkflow.ValidateAndPrepare(new GameEditorModel(new Game{Id=Guid.NewGuid(),Name=" "},new GameInstallation())).Success);
    }

    [Fact] public void DraftCancellationAndPickerBoundaryRemainUntouched()
    {
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","SynCore.App"));
        var addCode=File.ReadAllText(Path.Combine(root,"AddGameWizardWindow.xaml.cs"));var editorCode=File.ReadAllText(Path.Combine(root,"GameEditorWindow.xaml.cs"));
        Assert.Contains("FinishDraftMultimedia()",addCode);Assert.Contains("if(mediaSnapshot is null){if(!committed)draftMultimedia?.Cleanup();return;}",File.ReadAllText(Path.Combine(root,"AddGameWizardWindow.Edit.cs")));Assert.Contains("CancelPending();if(IntegratedCompleted",addCode);Assert.Contains("draftMultimedia.ApplyAsync",addCode);Assert.Contains("VisualCandidatePickerWindow",addCode);Assert.Contains("VisualCandidatePickerWindow",editorCode);Assert.Contains("GameMultimediaSelectionService.ApplyAsync",editorCode);
    }
}
