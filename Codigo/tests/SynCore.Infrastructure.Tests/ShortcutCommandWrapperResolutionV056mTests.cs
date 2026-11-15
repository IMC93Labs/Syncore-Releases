using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ShortcutCommandWrapperResolutionV056mTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v056m-"+Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("Project CARS 3","pCARS3.exe")]
    [InlineData("Ready or Not","ReadyOrNot.exe")]
    [InlineData("Red Dead Redemption 2","Launcher.exe")]
    [InlineData("Metal Gear Solid Snake Eater 2025","MGSDelta.exe")]
    public async Task CommandWrappedShortcutResolvesDeclaredGameExecutable(string folderName,string executableName)
    {
        var folder=Directory.CreateDirectory(Path.Combine(root,folderName)).FullName;var executable=File(folder,executableName);var shortcut=File(root,folderName+".lnk");var arguments=$"/min /C \"set __COMPAT_LAYER=RUNASINVOKER && start \"\" \"{executable}\"\"";var icon=Path.Combine(folder,"game.ico");var resolver=Resolver(shortcut,arguments,folder,icon);
        var result=await resolver.ResolveAsync(shortcut);
        Assert.True(result.Success);Assert.Equal(shortcut,result.LaunchPath);Assert.Equal(executable,result.ResolvedExecutablePath);Assert.Equal(arguments,result.Arguments);Assert.Equal(folder,result.WorkingDirectory);Assert.Equal(icon,result.IconLocation);Assert.Contains(result.Warnings,value=>value.Contains("argumentos",StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CommandWrapperWithoutDeclaredExecutableNeverBecomesTheGame()
    {
        var shortcut=File(root,"unsafe.lnk");var resolver=Resolver(shortcut,"/min /C echo nothing",root,null);var result=await resolver.ResolveAsync(shortcut);
        Assert.False(result.Success);Assert.Null(result.ResolvedExecutablePath);Assert.Contains(result.Warnings,value=>value.Contains("no declara un EXE",StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task DirectExecutableBehaviorIsUnchanged()
    {
        var executable=File(root,"DirectGame.exe");var result=await new LaunchTargetResolver(new FakeShortcuts(new Dictionary<string,ShortcutInspectionResult>())).ResolveAsync(executable);
        Assert.True(result.Success);Assert.Equal(executable,result.LaunchPath);Assert.Equal(executable,result.ResolvedExecutablePath);Assert.Null(result.Arguments);
    }

    [Fact]
    public async Task DiscoveryKeepsShortcutButSearchQueriesUseResolvedGameFolder()
    {
        var paths=new AppPaths(false,Path.Combine(root,"profile"));var database=new SqliteDatabase(paths);await database.InitializeAsync();var shortcuts=new Dictionary<string,ShortcutInspectionResult>(StringComparer.OrdinalIgnoreCase);var executables=new Dictionary<string,ExecutableInspectionResult>(StringComparer.OrdinalIgnoreCase);
        foreach(var item in new[]{("Project CARS 3","pCARS3.exe","Project CARS 3"),("Ready or Not","ReadyOrNot.exe",(string?)null),("Red Dead Redemption 2","Launcher.exe",null),("Metal Gear Solid Snake Eater 2025","MGSDelta.exe",null)})
        {
            var folder=Directory.CreateDirectory(Path.Combine(root,"games",item.Item1)).FullName;var executable=File(folder,item.Item2);var shortcut=File(root,item.Item1+".lnk");var arguments=$"/min /C \"start \"\" \"{executable}\"\"";shortcuts[shortcut]=Shortcut(shortcut,arguments,folder,null);executables[executable]=new(true,executable,item.Item3??Path.GetFileNameWithoutExtension(executable),item.Item3,item.Item3,null,null,folder,Path.GetFileNameWithoutExtension(executable),null,false,false,[]);
        }
        var shortcutService=new FakeShortcuts(shortcuts);var discovery=new GameDiscoveryService(new FakeExecutables(executables),shortcutService,new GameRepository(database),new GameInstallationRepository(database),new AuditTrailService(paths,database),paths,launchTargets:new LaunchTargetResolver(shortcutService));var assistant=new GameMetadataAssistant([]);
        foreach(var item in shortcuts)
        {
            var candidate=await discovery.InspectManualAsync(item.Key);var expected=item.Value.WorkingDirectory!;Assert.Equal(item.Key,candidate.LaunchPath);Assert.Equal(Path.GetFullPath(ExtractExecutable(item.Value.Arguments!)),candidate.ResolvedExecutablePath);Assert.Contains(Path.GetFileName(expected),assistant.BuildSearchQueries(candidate),StringComparer.OrdinalIgnoreCase);
        }
    }

    private LaunchTargetResolver Resolver(string shortcut,string arguments,string working,string? icon)=>new(new FakeShortcuts(new Dictionary<string,ShortcutInspectionResult>(StringComparer.OrdinalIgnoreCase){[shortcut]=Shortcut(shortcut,arguments,working,icon)}));
    private static ShortcutInspectionResult Shortcut(string shortcut,string arguments,string working,string? icon)=>new(true,shortcut,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"cmd.exe"),arguments,working,icon,null,LaunchTargetKind.Executable,false,[]);
    private static string ExtractExecutable(string arguments){var last=arguments.LastIndexOf(".exe",StringComparison.OrdinalIgnoreCase);var first=arguments.LastIndexOf('"',last);return arguments[(first+1)..(last+4)];}
    private static string File(string directory,string name){Directory.CreateDirectory(directory);var path=Path.Combine(directory,name);System.IO.File.WriteAllBytes(path,[0x4d,0x5a]);return Path.GetFullPath(path);}
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    private sealed class FakeShortcuts(IReadOnlyDictionary<string,ShortcutInspectionResult> values):IShortcutInspectionService
    {
        public Task<ShortcutInspectionResult> InspectAsync(string path,CancellationToken ct=default){ct.ThrowIfCancellationRequested();return Task.FromResult(values.TryGetValue(Path.GetFullPath(path),out var value)?value:new(false,path,null,null,null,null,null,LaunchTargetKind.Shortcut,true,["No resuelto"]));}
    }
    private sealed class FakeExecutables(IReadOnlyDictionary<string,ExecutableInspectionResult> values):IExecutableInspectionService
    {
        public Task<ExecutableInspectionResult> InspectAsync(string path,Guid? gameId=null,CancellationToken ct=default){ct.ThrowIfCancellationRequested();return Task.FromResult(values[Path.GetFullPath(path)]);}
    }
}
