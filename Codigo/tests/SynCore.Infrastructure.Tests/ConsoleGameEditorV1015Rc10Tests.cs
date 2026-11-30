using System.Text.Json;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleGameEditorV1015Rc10Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",name));

    [Fact]
    public void EditStaysInsideConsoleAndFocusIsCapturedBeforeLibraryNavigation()
    {
        var window=AppFile("ConsoleShellWindow.xaml.cs");var edit=Slice(window,"case ConsoleGameContextAction.Edit:","case ConsoleGameContextAction.ToggleHidden:");
        Assert.Contains("ConsoleEditor.Open",edit);Assert.DoesNotContain("source.CurrentPage",edit);Assert.DoesNotContain("ExitConsole",edit);Assert.DoesNotContain("GameEditorWindow",edit);
        Assert.True(window.IndexOf("if(ConsoleEditor.IsOpen)",StringComparison.Ordinal)<window.IndexOf("if(isUpdateOverlayOpen)",StringComparison.Ordinal));Assert.Contains("ConsoleEditor.HandleAction(action)",window);
    }

    [Fact]
    public void DesktopAndConsoleUseTheSameValidationAndNormalizationWorkflow()
    {
        var game=new Game{Id=Guid.NewGuid(),Name="Juego",MainProcessName="game.exe",Categories=["Acción"]};var installation=new GameInstallation{GameId=game.Id,Arguments="-x",WorkingDirectory="C:\\Games"};var desktop=new GameEditorModel(GameEditorWorkflow.Clone(game),GameEditorWorkflow.Clone(installation));var console=new GameEditorModel(GameEditorWorkflow.Clone(game),GameEditorWorkflow.Clone(installation));
        desktop.CategoriesText=console.CategoriesText="Acción, Arcade";desktop.GenresText=console.GenresText="Simulación";desktop.ReleaseYearText=console.ReleaseYearText="2026";
        Assert.True(GameEditorWorkflow.ValidateAndPrepare(desktop).Success);Assert.True(GameEditorWorkflow.ValidateAndPrepare(console).Success);
        Assert.Equal(JsonSerializer.Serialize(desktop.Game),JsonSerializer.Serialize(console.Game));Assert.Equal(JsonSerializer.Serialize(desktop.Installation),JsonSerializer.Serialize(console.Installation));
        var desktopSource=AppFile("GameEditorWindow.xaml.cs");Assert.Contains("GameEditorWorkflow.ValidateAndPrepare(model)",desktopSource);Assert.Contains("GameEditorWorkflow.ValidateAndPrepare(model)",AppFile("ConsoleGameEditorOverlay.xaml.cs"));
    }

    [Fact]
    public void SharedWorkflowRejectsTheSameInvalidNameAndProcess()
    {
        var blank=new GameEditorModel(new Game{Name=" "},new GameInstallation());Assert.False(GameEditorWorkflow.ValidateAndPrepare(blank).Success);
        var invalid=new GameEditorModel(new Game{Name="Juego",MainProcessName="bad process"},new GameInstallation());Assert.False(GameEditorWorkflow.ValidateAndPrepare(invalid).Success);
    }

    [Fact]
    public void VirtualKeyboardSupportsControllerNavigationAcceptAndCancelWithoutDesktopWindow()
    {
        var code=AppFile("ConsoleGameEditorOverlay.xaml.cs");var xaml=AppFile("ConsoleGameEditorOverlay.xaml");
        foreach(var token in new[]{"ESPACIO","BORRAR","MAYÚS","SÍMBOLOS","ACEPTAR","CANCELAR","HandleKeyboard","CloseKeyboard(true)","CloseKeyboard(false)"})Assert.Contains(token,code+xaml);
        Assert.Contains("KeyboardKeys.SelectedIndex",code);Assert.Contains("HandlePhysicalKey",code);Assert.DoesNotContain("OpenFileDialog",code);Assert.DoesNotContain("GameEditorWindow",code);
    }

    [Fact]
    public void MultimediaTopEightNeverMixesLogicalTypes()
    {
        var cover=Rank(VisualAssetLogicalType.Cover,"cover",600,900);var background=Rank(VisualAssetLogicalType.FullscreenBackground,"fanart",1920,1080);var logo=Rank(VisualAssetLogicalType.Logo,"clearlogo",900,240,true);var mixed=new Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>{{VisualAssetLogicalType.Cover,[cover,background]},{VisualAssetLogicalType.FullscreenBackground,[background,cover]},{VisualAssetLogicalType.Logo,[logo,cover]}};
        Assert.Single(ConsoleGameEditorOverlay.CandidatesFor(VisualAssetLogicalType.Cover,mixed));Assert.Single(ConsoleGameEditorOverlay.CandidatesFor(VisualAssetLogicalType.FullscreenBackground,mixed));Assert.Single(ConsoleGameEditorOverlay.CandidatesFor(VisualAssetLogicalType.Logo,mixed));
    }

    [Fact]
    public void MultimediaSelectionIsDeferredUntilSaveAndUsesExistingServices()
    {
        var code=AppFile("ConsoleGameEditorOverlay.xaml.cs");
        Assert.Contains("PrepareCandidateAsync",code);Assert.Contains("mediaChanges[mediaType]",code);Assert.Contains("GameMultimediaSelectionService.ApplyAsync",code);Assert.Contains("await save(model.Game,model.Installation)",code);Assert.Contains("IGameMultimediaRefreshService",code);Assert.Contains("multimediaRefresh.RefreshAsync(draft,ct:token)",code);Assert.Contains("RestoreAutomatic:true",code);Assert.Contains("Presentation(choice.Ranked.Candidate.AspectRatio)",code);
    }

    [Fact]
    public void CancelAndDirtyConfirmationAreConsoleNativeAndRestoreFocus()
    {
        var xaml=AppFile("ConsoleGameEditorOverlay.xaml");var code=AppFile("ConsoleGameEditorOverlay.xaml.cs");var window=AppFile("ConsoleShellWindow.xaml.cs");
        Assert.Contains("¿Descartar los cambios?",xaml);Assert.Contains("Seguir editando",xaml);Assert.Contains("Descartar",xaml);Assert.Contains("KeepEditingButton.Focus()",code);Assert.Contains("if(HasChanges())",code);Assert.Contains("FocusedConsoleElement.ActionMore",Slice(window,"private async void ConsoleEditor_Closed","private void ShowRemoveGameConfirmation"));
    }

    [Fact]
    public void LayoutFitsTelevisionResolutionsAndSupportsScrolling()
    {
        var xaml=AppFile("ConsoleGameEditorOverlay.xaml");Assert.Contains("MaxWidth=\"1420\" MaxHeight=\"940\"",xaml);Assert.Contains("VerticalScrollBarVisibility=\"Auto\"",xaml);Assert.Contains("MaxWidth=\"1480\" MaxHeight=\"920\" Width=\"Auto\"",xaml);Assert.Contains("UniformGrid Columns=\"10\"",xaml);Assert.Contains("BringIntoView",AppFile("ConsoleGameEditorOverlay.xaml.cs"));
    }

    [Fact]
    public void ExistingGameIdentityAndNonConsolePathsRemainUntouched()
    {
        var workflow=AppFile(Path.Combine("Services","GameEditorWorkflow.cs"));var overlay=AppFile("ConsoleGameEditorOverlay.xaml");Assert.DoesNotContain("Game.Id=",workflow);Assert.DoesNotContain("SavePath",overlay);Assert.DoesNotContain("Localizar ejecutable",overlay);Assert.DoesNotContain("Launcher",overlay);Assert.DoesNotContain("Elegir desde el PC",overlay);
    }

    private static RankedVisualCandidate Rank(VisualAssetLogicalType type,string source,int width,int height,bool alpha=false){var candidate=new UnifiedVisualCandidate(type,"test",Guid.NewGuid().ToString("N"),source,"https://example.test/image.png",null,width,height,"image/png",alpha,1,[],true,"https://example.test/thumb.png");return UnifiedVisualAssetScorer.Score(type,candidate)??new(candidate,1,"test");}
    private static string Slice(string value,string start,string end){var a=value.IndexOf(start,StringComparison.Ordinal);var b=value.IndexOf(end,a+start.Length,StringComparison.Ordinal);Assert.True(a>=0&&b>a);return value[a..b];}
    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}
}
