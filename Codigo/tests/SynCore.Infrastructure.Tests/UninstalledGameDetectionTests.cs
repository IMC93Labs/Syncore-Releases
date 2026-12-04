using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class UninstalledGameDetectionTests:IAsyncLifetime
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-uninstall-"+Guid.NewGuid().ToString("N"));
    private AppPaths paths=null!;private GameInstallationRepository installations=null!;private LibraryService library=null!;

    public async Task InitializeAsync()
    {
        paths=new(false,Path.Combine(root,"data"));var database=new SqliteDatabase(paths);await database.InitializeAsync();
        installations=new(database);
        library=new(new GameRepository(database),installations,new CategoryRepository(database),new SaveProfileRepository(database),new PathSafetyService(),new AuditTrailService(paths,database),database,paths);
    }
    public Task DisposeAsync(){Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(root,true);return Task.CompletedTask;}

    private string File_(string name){var path=Path.Combine(root,"Game",name);Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllText(path,name);return path;}
    private async Task<(Game Game,GameInstallation Stored)> Add(string launch,string executable)
    {
        var game=await library.SaveAsync(new Game{Name="Prueba",SortName="Prueba"},new GameInstallation{LaunchPath=launch,ResolvedExecutablePath=executable,ExecutablePath=executable});
        return (game,(await Read(game))!);
    }
    private Task<GameInstallation?> Read(Game game)=>installations.GetAsync(game.Id,paths.CurrentDeviceId);

    [Fact]
    public async Task DeletingTheChosenExecutableMarksTheGameAsNotInstalledAndReinstallingRestoresIt()
    {
        var exe=File_("Game.exe");var (game,stored)=await Add(exe,exe);Assert.True(stored.IsInstalled);
        File.Delete(exe);Assert.False((await Read(game))!.IsInstalled);
        File_("Game.exe");Assert.True((await Read(game))!.IsInstalled);
    }

    [Theory][InlineData("Game.lnk")][InlineData("Launch.bat")]
    public async Task ALeftoverShortcutDoesNotKeepADeletedGameInstalledEvenAfterSavingItAgain(string launcher)
    {
        var shortcut=File_(launcher);var exe=File_("Game.exe");var (game,stored)=await Add(shortcut,exe);Assert.True(stored.IsInstalled);
        File.Delete(exe);var deleted=(await Read(game))!;Assert.False(deleted.IsInstalled);
        await library.SaveAsync(game,deleted);await library.SaveAsync(game,(await Read(game))!);
        var saved=(await Read(game))!;Assert.False(saved.IsInstalled);Assert.Null(saved.ResolvedExecutablePath);
        File_("Game.exe");Assert.True((await Read(game))!.IsInstalled);
    }
}
