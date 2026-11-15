using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleUpdaterV1015Rc8Tests
{
    [Fact]
    public void AutomaticPromptWaitsForReadyConsoleAndEndOfTransition()
    {
        var manifest=new UpdateManifest(1,"1.0.16","stable","GameSyncHub.exe",new string('A',64),DateTimeOffset.UtcNow,"1.0.0");
        var update=UpdateCheckResult.Available(manifest,new("https://example.test/GameSyncHub.exe"),new("https://example.test/v1.0.16"),"- Mejora");var coordinator=new StartupUpdatePromptCoordinator();coordinator.Queue(update);
        Assert.False(coordinator.TryTakeForConsole(false,false,out _));Assert.False(coordinator.TryTakeForConsole(true,true,out _));Assert.True(coordinator.TryTakeForConsole(true,false,out var ready));Assert.Same(update,ready);Assert.False(coordinator.TryTakeForConsole(true,false,out _));
    }

    [Fact]
    public void UpdaterStatusHasPriorityBelowSaveErrorsAndAboveTransfers()
    {
        var uploading=Snapshot(TransferStage.Uploading);var clean=new[]{Status("Todo sincronizado")};
        Assert.Equal("Buscando actualización…",ConsoleSyncStatusPresentation.Create(uploading,clean,true,false,true,"Buscando actualizaciones…").Text);
        Assert.Equal("Descargando actualización…",ConsoleSyncStatusPresentation.Create(uploading,clean,true,false,true,"Descargando actualización…").Text);
        Assert.Equal("Actualizando GSH…",ConsoleSyncStatusPresentation.Create(uploading,clean,true,false,true,"Verificando descarga…").Text);
        Assert.Equal("Conflicto de partidas",ConsoleSyncStatusPresentation.Create(uploading,[Status("Conflicto de partidas")],true,false,true,"Descargando actualización…").Text);
        Assert.Equal("1 error de sincronización",ConsoleSyncStatusPresentation.Create(Snapshot(TransferStage.Error,"fallo"),clean,true,false,true,"Descargando actualización…").Text);
    }

    [Fact]
    public void ConsoleUsesNativeModalForAutomaticManualAndProgressStates()
    {
        var xaml=AppFile("ConsoleShellWindow.xaml");var code=AppFile("ConsoleShellWindow.xaml.cs");var top=AppFile("ConsoleTopBar.xaml");var vm=AppFile("ConsoleShellViewModel.cs");
        foreach(var expected in new[]{"ConsoleUpdateOverlay","FlowDocumentScrollViewer","Más tarde","Actualizar ahora","KeyboardNavigation.TabNavigation=\"Cycle\"","ConsoleUpdateProgress"})Assert.Contains(expected,xaml);
        Assert.Contains("PresentStartupUpdate",code);Assert.Contains("ShowUpdateInformation",code);Assert.Contains("ShowUpdateProgress",code);Assert.Contains("HandleUpdateOverlayAction",code);Assert.Contains("UpdateAvailableDialog.ParseNotes",code);
        var check=Slice(code,"private async void CheckConsoleUpdates()","private async Task ExitConsoleToTrayAsync");Assert.DoesNotContain("ThemedDialogWindow",check);
        Assert.Contains("Command=\"{Binding TopStatusCommand}\"",top);Assert.Contains("if(source.IsUpdateBusy)UpdateOverlayRequested",vm);Assert.Contains("private void OpenTopStatus()=>OpenCopies(ConsoleCopiesFilter.Copies)",vm);Assert.Contains("Actualización disponible",vm);
    }

    private static TransferCenterSnapshot Snapshot(TransferStage stage,string? error=null){var operation=new TransferOperationSnapshot(Guid.NewGuid(),Guid.NewGuid(),"Juego","Current",stage,Error:error);return new([operation],operation.StageText,true,true,stage==TransferStage.Error,1);}
    private static GameCloudStatus Status(string overall)=>new(Guid.NewGuid(),"Juego","Instalado","Protección correcta","Google Drive","Automático",overall,true,false,false,false,null,null,RemoteProtocolVersion.ResilientPackageV2,LegacyMigrationState.ResilientActive);
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",name));
    private static string Slice(string value,string start,string end){var begin=value.IndexOf(start,StringComparison.Ordinal);var finish=value.IndexOf(end,begin,StringComparison.Ordinal);Assert.True(begin>=0&&finish>begin);return value[begin..finish];}
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
