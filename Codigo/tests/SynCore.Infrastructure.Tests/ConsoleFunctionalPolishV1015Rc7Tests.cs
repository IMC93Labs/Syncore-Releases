using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleFunctionalPolishV1015Rc7Tests
{
    [Fact]
    public void RealSyncPresentationUsesTransferAndCloudStateWithStablePriority()
    {
        var clean=ConsoleSyncStatusPresentation.Create(TransferCenterSnapshot.Empty,[Status("Todo sincronizado")],true,false);Assert.Equal("Todo sincronizado",clean.Text);
        var upload=Snapshot(TransferStage.Uploading);Assert.Equal("Subiendo partidas…",ConsoleSyncStatusPresentation.Create(upload,[Status("Todo sincronizado")],true,false).Text);
        var error=Snapshot(TransferStage.Error,"fallo");Assert.Equal("1 error de sincronización",ConsoleSyncStatusPresentation.Create(error,[Status("Todo sincronizado")],true,false).Text);
        Assert.Equal("Sin conexión",ConsoleSyncStatusPresentation.Create(TransferCenterSnapshot.Empty,[Status("Todo sincronizado")],false,false).Text);
        Assert.Equal("Conflicto de partidas",ConsoleSyncStatusPresentation.Create(upload,[Status("Conflicto de partidas")],true,false).Text);
        Assert.Equal("Todo sincronizado",ConsoleSyncStatusPresentation.Create(TransferCenterSnapshot.Empty,[Status("Todo sincronizado")],true,false).Text);
        var fourUnverified=Enumerable.Range(0,4).Select(_=>Status("Nube resiliente activa")).ToArray();
        Assert.Equal("4 juegos sin sincronización verificada",ConsoleSyncStatusPresentation.Create(TransferCenterSnapshot.Empty,fourUnverified,true,false).Text);
        Assert.Equal("1 operación pendiente",ConsoleSyncStatusPresentation.Create(Snapshot(TransferStage.Queued),fourUnverified,true,false).Text);
    }

    [Fact]
    public void CopiesAndErrorsUseExclusiveViewsOverTheSameStatusModel()
    {
        Assert.False(ConsoleShellViewModel.IsCloudProblem(Status("Todo sincronizado")));
        Assert.True(ConsoleShellViewModel.IsCloudProblem(Status("Conflicto de partidas")));
        Assert.True(ConsoleShellViewModel.IsCloudProblem(Status("Copia incompleta")));
        Assert.True(ConsoleShellViewModel.IsCloudCopyAvailable(Status("Todo sincronizado")));
        Assert.False(ConsoleShellViewModel.IsCloudCopyAvailable(Status("Preparado para migrar") with{Cloud="Sistema anterior detectado"}));
        var xaml=AppFile("ConsoleShellView.xaml");var vm=AppFile("ConsoleShellViewModel.cs");
        Assert.Contains("ItemsSource=\"{Binding VisibleSaveCloudItems}\"",xaml);Assert.Contains("No hay problemas con tus partidas.",vm);Assert.Contains("No hay copias disponibles.",vm);
        Assert.DoesNotContain("TRABAJAR SIN CONEXIÓN",xaml);Assert.DoesNotContain("x:Name=\"CloudCloseButton\"",xaml);
    }

    [Fact]
    public void SystemAboutOnlyKeepsIdleUpdatesAndReset()
    {
        var vm=AppFile("ConsoleShellViewModel.cs");var section=Slice(vm,"case \"SystemAbout\":","break;",vm.IndexOf("case \"SystemAbout\":",StringComparison.Ordinal));
        foreach(var expected in new[]{"Inactividad","Comprobar actualizaciones","Restablecer preferencias"})Assert.Contains(expected,section);
        foreach(var removed in new[]{"Salir del Modo consola","Minimizar","Reiniciar interfaz","Cerrar Game Sync Hub"})Assert.DoesNotContain(removed,section);
        Assert.Contains("API keys protegidas",section);
    }

    [Fact]
    public void ConsoleUpdaterReusesTheExistingUpdaterAndControllerDialog()
    {
        var main=AppFile("MainViewModel.cs");var window=AppFile("ConsoleShellWindow.xaml.cs");var xaml=AppFile("ConsoleShellWindow.xaml");
        Assert.Contains("await updater.CheckAsync(true)",main);Assert.Contains("ApplyUpdateCheck(result,true)",main);Assert.Contains("StartPreparedUpdateFromConsoleAsync()=>UpdateNowAsync()",main);
        Assert.Contains("PresentStartupUpdate",window);Assert.Contains("Actualizar ahora",window+xaml);Assert.Contains("Más tarde",xaml);Assert.Contains("BuildUpdateNotes(update.Notes)",window);Assert.Contains("ConsoleUpdateOverlay",window+xaml);
    }

    [Fact]
    public void SettingsNavigationRequiresEngagementBeforeChangingValues()
    {
        var window=AppFile("ConsoleShellWindow.xaml.cs");var view=AppFile("ConsoleShellView.xaml.cs");var navigation=AppFile(Path.Combine("Services","ConsoleNavigationService.cs"));
        Assert.Contains("ChangeSettingsCategory",window);Assert.Contains("ConsoleAction.PreviousPage?-1:1",window);Assert.DoesNotContain("viewModel.AdjustSetting(secondaryNavigation.Index",window);
        Assert.Contains("item.IsRange&&action is ConsoleAction.Left or ConsoleAction.Right",view);Assert.Contains("item.IsChoice&&action is ConsoleAction.Up or ConsoleAction.Down",view);Assert.Contains("editingChoiceOriginal",view);
        Assert.Contains("\"RB\"",navigation);Assert.Contains("\"LB\"",navigation);
    }

    [Fact]
    public void CopiesFiltersAreReachableWithControllerWithoutAClosingButton()
    {
        var navigation=new ConsoleFullNavigation();navigation.Reset(ConsoleView.Copies);Assert.Equal(ConsoleNavigationSurface.CopiesFilters,navigation.Surface);
        Assert.True(navigation.Move(ConsoleAction.Right,2,1));Assert.Equal(1,navigation.Index);
        Assert.True(navigation.Move(ConsoleAction.Down,2,1));Assert.Equal(ConsoleNavigationSurface.CopiesList,navigation.Surface);
        Assert.True(navigation.Move(ConsoleAction.Up,2,1));Assert.Equal(ConsoleNavigationSurface.CopiesFilters,navigation.Surface);
    }

    private static TransferCenterSnapshot Snapshot(TransferStage stage,string? error=null)
    {
        var operation=new TransferOperationSnapshot(Guid.NewGuid(),Guid.NewGuid(),"Juego","Current",stage,Error:error);return new([operation],operation.StageText,true,true,stage==TransferStage.Error,1);
    }
    private static GameCloudStatus Status(string overall)=>new(Guid.NewGuid(),"Juego","Instalado","Protección correcta","Google Drive","Automático",overall,true,false,false,false,null,null,RemoteProtocolVersion.ResilientPackageV2,LegacyMigrationState.ResilientActive);
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",name));
    private static string Slice(string value,string start,string end,int from){var begin=value.IndexOf(start,from,StringComparison.Ordinal);var finish=value.IndexOf(end,begin,StringComparison.Ordinal);Assert.True(begin>=0&&finish>begin);return value[begin..finish];}
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
