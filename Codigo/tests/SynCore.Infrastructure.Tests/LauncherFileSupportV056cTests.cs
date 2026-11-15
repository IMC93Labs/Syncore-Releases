using SynCore.Core;
using SynCore.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class LauncherFileSupportV056cTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"GameSyncHubV056c",Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact] public async Task ExeKeepsSameLaunchAndResolvedPath()
    {
        var exe=File("game.exe");var result=await Resolver().ResolveAsync(exe);
        Assert.True(result.Success);Assert.Equal(exe,result.LaunchPath);Assert.Equal(exe,result.ResolvedExecutablePath);
    }

    [Fact] public async Task BatAndCmdResolveQuotedStartRelativeVariablesAndNestedScriptsWithoutExecution()
    {
        var exe=File(Path.Combine("bin","Real Game.exe"));var nested=Text("nested.cmd","start \"\" \"bin\\Real Game.exe\" --fullscreen");var first=Text("play.bat","call nested.cmd");
        var result=await Resolver().ResolveAsync(first);
        Assert.True(result.Success);Assert.Equal(exe,result.ResolvedExecutablePath);Assert.Equal(first,result.LaunchPath);
        var variable=Text("variable.cmd","\"%GAME_ROOT%\\bin\\Real Game.exe\" -safe");
        var expanded=await Resolver(value=>value.Replace("%GAME_ROOT%",root,StringComparison.OrdinalIgnoreCase)).ResolveAsync(variable);
        Assert.Equal(exe,expanded.ResolvedExecutablePath);
    }

    [Fact] public async Task ShortcutCanResolveRecursivelyThroughScriptAndPreservesProperties()
    {
        var exe=File("GTA5.exe");var script=Text("GTA V.bat","start \"\" GTA5.exe");var shortcut=File("GTA V.lnk");var inspector=new FakeShortcuts(new Dictionary<string,ShortcutInspectionResult>(StringComparer.OrdinalIgnoreCase)
        {
            [shortcut]=new(true,shortcut,script,"--from-link",root,"icon.ico",null,LaunchTargetKind.Script,false,[])
        });
        var result=await new LaunchTargetResolver(inspector).ResolveAsync(shortcut);
        Assert.True(result.Success);Assert.Equal(shortcut,result.LaunchPath);Assert.Equal(exe,result.ResolvedExecutablePath);Assert.Equal("--from-link",result.Arguments);Assert.Equal(root,result.WorkingDirectory);Assert.Equal("icon.ico",result.IconLocation);
    }

    [Fact] public async Task CyclesAndComplexScriptsFailSafelyAndCancellationIsHonored()
    {
        var a=Text("a.cmd","call b.cmd");Text("b.cmd","call a.cmd");var cycle=await Resolver().ResolveAsync(a);
        Assert.False(cycle.Success);Assert.True(cycle.IsComplex);Assert.Contains(cycle.Warnings,value=>value.Contains("ciclo",StringComparison.OrdinalIgnoreCase));
        var complex=await Resolver().ResolveAsync(Text("complex.bat","powershell -Command Get-Process"));Assert.False(complex.Success);Assert.True(complex.IsComplex);
        using var cancelled=new CancellationTokenSource();cancelled.Cancel();await Assert.ThrowsAsync<OperationCanceledException>(()=>Resolver().ResolveAsync(a,cancelled.Token));
    }

    [Fact] public async Task RepositoryMigratesLegacyExecutableWithoutLosingCompatibility()
    {
        var paths=new AppPaths(false,Path.Combine(root,"data"));var db=new SqliteDatabase(paths);await db.InitializeAsync();var repository=new GameInstallationRepository(db);var game=new Game{Name="Legacy"};await new GameRepository(db).UpsertAsync(game);var exe=File("legacy.exe");var value=new GameInstallation{GameId=game.Id,DeviceId=paths.CurrentDeviceId,ExecutablePath=exe,IsInstalled=true};
        await repository.UpsertAsync(value);var loaded=await repository.GetAsync(value.GameId,value.DeviceId);
        Assert.Equal(exe,loaded!.LaunchPath);Assert.Equal(exe,loaded.ResolvedExecutablePath);Assert.True(loaded.IsInstalled);
    }

    [Fact] public async Task DiscoveryUsesResolvedExeForIdentityButKeepsOriginalLauncher()
    {
        var paths=new AppPaths(false,Path.Combine(root,"discovery"));var db=new SqliteDatabase(paths);await db.InitializeAsync();var exe=File("identity-game.exe");var launcher=Text("identity.cmd","start \"\" identity-game.exe");var shortcuts=new FakeShortcuts(new Dictionary<string,ShortcutInspectionResult>());var resolver=new LaunchTargetResolver(shortcuts);var discovery=new GameDiscoveryService(new FakeExecutables(exe),shortcuts,new GameRepository(db),new GameInstallationRepository(db),new AuditTrailService(paths,db),paths,launchTargets:resolver);
        var candidate=await discovery.InspectManualAsync(launcher);
        Assert.Equal(launcher,candidate.LaunchPath);Assert.Equal(exe,candidate.ResolvedExecutablePath);Assert.Equal("Identity Product",candidate.ProductName);Assert.Equal("Identity Studio",candidate.CompanyName);Assert.Equal("identity-game",candidate.MainProcessName);
    }

    [Fact] public void WizardAndEditorExposeLauncherAndDetectedExecutableWithoutLegacyPicker()
    {
        var wizard=Source("src","SynCore.App","AddGameWizardWindow.xaml.cs");var editor=Source("src","SynCore.App","GameEditorWindow.xaml");var main=Source("src","SynCore.App","MainWindow.xaml.cs");var launcher=Source("src","SynCore.Infrastructure","GameLauncherService.cs");
        Assert.Contains("Launcher:",wizard);Assert.Contains("Ejecutable detectado:",wizard);Assert.Contains("Installation.LaunchPath",editor);Assert.Contains("Installation.ResolvedExecutablePath",editor);Assert.Contains("*.exe;*.lnk;*.bat;*.cmd",main);Assert.Contains("runtime.Start(preparation.SourcePath!",launcher);
    }

    private LaunchTargetResolver Resolver(Func<string,string>? expand=null)=>new(new FakeShortcuts(new Dictionary<string,ShortcutInspectionResult>()),expand);
    private string File(string relative){var path=Path.Combine(root,relative);Directory.CreateDirectory(Path.GetDirectoryName(path)!);System.IO.File.WriteAllBytes(path,[]);return Path.GetFullPath(path);}
    private string Text(string relative,string contents){var path=Path.Combine(root,relative);Directory.CreateDirectory(Path.GetDirectoryName(path)!);System.IO.File.WriteAllText(path,contents);return Path.GetFullPath(path);}
    private static string Source(params string[] parts){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!Directory.Exists(Path.Combine(directory.FullName,"src")))directory=directory.Parent;return System.IO.File.ReadAllText(Path.Combine(directory!.FullName,Path.Combine(parts))!);}
    private sealed class FakeShortcuts(IReadOnlyDictionary<string,ShortcutInspectionResult> values):IShortcutInspectionService
    {
        public Task<ShortcutInspectionResult> InspectAsync(string path,CancellationToken ct=default){ct.ThrowIfCancellationRequested();return Task.FromResult(values.TryGetValue(Path.GetFullPath(path),out var value)?value:new(false,path,null,null,null,null,null,LaunchTargetKind.Shortcut,true,["No resuelto"]));}
    }
    private sealed class FakeExecutables(string expected):IExecutableInspectionService
    {
        public Task<ExecutableInspectionResult> InspectAsync(string path,Guid? gameId=null,CancellationToken ct=default){Assert.Equal(expected,Path.GetFullPath(path));return Task.FromResult(new ExecutableInspectionResult(true,expected,"Identity Game","Identity Product","Identity Description","Identity Studio","1.0",Path.GetDirectoryName(expected),"identity-game",null,false,false,[]));}
    }
}
