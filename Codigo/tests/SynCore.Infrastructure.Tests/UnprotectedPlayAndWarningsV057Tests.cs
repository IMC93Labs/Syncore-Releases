using SynCore.App;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class UnprotectedPlayAndWarningsV057Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v057-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task PerGameWarningPreferencePersistsAndIsRemovedWhenProtectionIsConfigured()
    {
        var database=new SqliteDatabase(new AppPaths(false,root));await database.InitializeAsync();var settings=new SettingsRepository(database);var warnings=new UnprotectedPlayWarningService(settings);var gameId=Guid.NewGuid();
        Assert.True(await warnings.ShouldWarnAsync(gameId));await warnings.SuppressAsync(gameId);Assert.False(await new UnprotectedPlayWarningService(new SettingsRepository(database)).ShouldWarnAsync(gameId));await warnings.ClearAsync(gameId);Assert.True(await warnings.ShouldWarnAsync(gameId));Assert.Null(await settings.GetAsync(UnprotectedPlayWarningService.Key(gameId)));
    }

    [Fact]
    public void InstalledGameWithoutSavePathRemainsPlayableAndUsesAmberUnprotectedStatus()
    {
        var installation=new GameInstallation{IsInstalled=true,LaunchPath=Path.Combine(root,"Game.exe")};var item=new LibraryGameItem(new Game{Name="Juego"},installation,hasSavePath:false,isDriveConnected:false);
        Assert.True(item.HasPlayableInstallation);Assert.Equal("Jugar",item.PrimaryActionText);Assert.Contains("Instalado en este equipo · ⚠ Partidas sin proteger",item.HumanStatus);Assert.True(item.IsProtectionWarning);
    }

    [Fact]
    public void ProtectedGameDistinguishesOfflineLocalOnlyFromNormalConnectedState()
    {
        var installation=new GameInstallation{IsInstalled=true,LaunchPath=Path.Combine(root,"Game.exe")};var game=new Game{Name="Juego"};var offline=new LibraryGameItem(game,installation,hasSavePath:true,isDriveConnected:false);var connected=new LibraryGameItem(game,installation,hasSavePath:true,isDriveConnected:true);
        Assert.Contains("⚠ Guardada solo en este equipo",offline.HumanStatus);Assert.True(offline.IsProtectionWarning);Assert.Equal("Instalado en este equipo",connected.HumanStatus);Assert.False(connected.IsProtectionWarning);Assert.Equal("Jugar",offline.PrimaryActionText);
    }

    [Fact]
    public void DesktopAndConsoleFlowsBypassProtectionOnlyWithoutSaveAndExposeControllerSafeWarning()
    {
        var vm=AppFile("MainViewModel.cs");var main=AppFile("MainWindow.xaml.cs");var console=AppFile("ConsoleShellViewModel.cs");var consoleWindow=AppFile("ConsoleShellWindow.xaml.cs");var desktop=AppFile("MainWindow.xaml");var consoleView=AppFile("ConsoleShellView.xaml");
        Assert.Contains("if(!item.HasSavePath)return await launcher.PrepareAsync",vm);Assert.Contains("if(!item.HasSavePath){result=await launcher.LaunchAsync",vm);Assert.Contains("else{var protectedResult=await protectedLauncher.LaunchAsync",vm);Assert.Contains("unprotectedWarnings.ClearAsync(gameId)",vm);Assert.Contains("if(item.HasSavePath)",main);Assert.Contains("Partidas sin proteger",main);Assert.Contains("Configurar protección",main);Assert.Contains("Jugar igualmente",main);Assert.Contains("No volver a avisar para este juego",main);Assert.Contains("SuppressUnprotectedPlayWarningAsync",main);Assert.Contains("⚠ Sin Google Drive",vm);Assert.Contains("⚠ Partidas sin proteger",console);Assert.Contains("⚠ Guardada solo en este equipo",console);Assert.Contains("DisplayedSyncStatusBrush",consoleView);Assert.Contains("OwnedWindows.OfType<ThemedDialogWindow>()",consoleWindow);Assert.DoesNotContain("!ViewModel.IsGoogleDriveConnected",main);Assert.Contains("SynCore.Brush.Warning",desktop);
    }

    private static string FindCodigo(){var current=new DirectoryInfo(AppContext.BaseDirectory);while(current is not null&&!File.Exists(Path.Combine(current.FullName,"SynCore.sln")))current=current.Parent;return current?.FullName??throw new DirectoryNotFoundException();}
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",name));
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
}
