using SynCore.Core;
using SynCore.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class AntiUacLaunchV0514Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"GameSyncHubAntiUac",Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact] public async Task GlobalSettingIsOffByDefaultAndNormalGamesNeedNoRule()
    {
        var context=await CreateAsync(false);Assert.False(await context.Service.InitializeAsync());var pair=await AddAsync(context);Assert.False(await context.Service.IsEnabledAsync());Assert.False((await context.Service.PrepareAsync(pair.Installation,pair.Launch)).RequiresSetup);Assert.Empty(context.Platform.Tasks);await context.Service.SetEnabledAsync(true);Assert.False((await context.Service.PrepareAsync(pair.Installation,pair.Launch)).RequiresSetup);Assert.Empty(context.Platform.Tasks);pair.Installation.ForceAntiUac=true;Assert.True((await context.Service.PrepareAsync(pair.Installation,pair.Launch)).RequiresSetup);
    }

    [Fact] public async Task ElevatedOrForcedGameIsConfiguredOnceAndPersistsByGameId()
    {
        var context=await CreateAsync(true);await context.Service.SetEnabledAsync(true);var pair=await AddAsync(context);var initial=await context.Service.PrepareAsync(pair.Installation,pair.Launch);Assert.True(initial.RequiresSetup);Assert.True((await context.Service.ConfigureAsync(pair.Installation,pair.Launch)).Success);Assert.Single(context.Platform.Tasks);Assert.Equal(1,context.Platform.CreateCalls);var stored=Assert.Single(await context.Installations.GetAllAsync());Assert.Equal(TaskName(pair.Installation.GameId),stored.AntiUacTaskName);Assert.NotNull(stored.AntiUacRuleSignature);var reopened=new AntiUacService(context.Settings,context.Installations,context.Platform,new FixedElevation(true));Assert.True((await reopened.PrepareAsync(stored,pair.Launch)).UseRule);await reopened.LaunchAsync(stored,pair.Launch);Assert.Equal(1,context.Platform.RunCalls);Assert.Equal(1,context.Platform.CreateCalls);
    }

    [Fact] public async Task ConfigurationEnablesOnlyRequiredRuleAndReusesItsExactLaunchDefinition()
    {
        var normal=await CreateAsync(false);var ordinary=await AddAsync(normal,"ordinary.exe");
        Assert.Null(await normal.Service.ConfigureRequiredAsync(ordinary.Installation,ordinary.Launch));
        Assert.Empty(normal.Platform.Tasks);
        var elevated=await CreateAsync(true);var required=await AddAsync(elevated,"elevated.exe");
        Assert.True((await elevated.Service.ConfigureRequiredAsync(required.Installation,required.Launch))!.Success);
        Assert.True(await elevated.Service.IsEnabledAsync());Assert.Equal(1,elevated.Platform.CreateCalls);
        Assert.True((await elevated.Service.ConfigureRequiredAsync(required.Installation,required.Launch))!.Success);
        Assert.Equal(1,elevated.Platform.CreateCalls);
        var changed=required.Launch with{Arguments="--other",TrustSignature="changed"};
        Assert.True((await elevated.Service.ConfigureRequiredAsync(required.Installation,changed))!.Success);
        Assert.Equal(2,elevated.Platform.CreateCalls);
        Assert.Equal("--other",Assert.Single(elevated.Platform.Tasks).Arguments);
    }

    [Fact] public async Task ExistingLibraryWithoutPreferenceMigratesAntiUacOnAndUsesRootTaskName()
    {
        var context=await CreateAsync(true);var pair=await AddAsync(context);Assert.True(await context.Service.InitializeAsync());Assert.True(await context.Service.IsEnabledAsync());Assert.True((await context.Service.PrepareAsync(pair.Installation,pair.Launch)).RequiresSetup);Assert.True((await context.Service.ConfigureAsync(pair.Installation,pair.Launch)).Success);var task=Assert.Single(context.Platform.Tasks);Assert.Equal(TaskName(pair.Installation.GameId),task.TaskName);Assert.DoesNotContain("\\AntiUAC\\",task.TaskName,StringComparison.OrdinalIgnoreCase);await context.Service.LaunchAsync(pair.Installation,pair.Launch);Assert.Equal(1,context.Platform.RunCalls);Assert.Equal(0,context.Platform.UacRunCalls);
    }

    [Fact] public async Task EmptyLibraryKeepsAntiUacOffByDefault()
    {
        var context=await CreateAsync(true);Assert.False(await context.Service.InitializeAsync());Assert.False(await context.Service.IsEnabledAsync());
    }

    [Fact] public async Task RulesAreIsolatedAndTamperingCannotLaunchAnotherExecutable()
    {
        var context=await CreateAsync(true);await context.Service.SetEnabledAsync(true);var first=await AddAsync(context,"one.exe");var second=await AddAsync(context,"two.exe");await context.Service.ConfigureAsync(first.Installation,first.Launch);await context.Service.ConfigureAsync(second.Installation,second.Launch);Assert.Equal(2,context.Platform.Tasks.Count);Assert.NotEqual(TaskName(first.Installation.GameId),TaskName(second.Installation.GameId));var authorized=context.Platform.Tasks.Single(value=>value.GameId==first.Installation.GameId);var hostile=authorized with{Command=second.Launch.ResolvedExecutable!};await context.Platform.CreateAsync(hostile);await Assert.ThrowsAsync<InvalidOperationException>(()=>context.Service.LaunchAsync(first.Installation,first.Launch));Assert.Equal(0,context.Platform.RunCalls);
    }

    [Fact] public async Task LauncherChangeInvalidatesAndDefinitiveRemovalLeavesNoResidue()
    {
        var context=await CreateAsync(true);await context.Service.SetEnabledAsync(true);var pair=await AddAsync(context);await context.Service.ConfigureAsync(pair.Installation,pair.Launch);var changed=pair.Launch with{Arguments="--changed",TrustSignature="signature-changed"};await context.Service.InvalidateIfChangedAsync(pair.Installation,changed);Assert.Empty(context.Platform.Tasks);var stored=Assert.Single(await context.Installations.GetAllAsync());Assert.Null(stored.AntiUacTaskName);stored.ForceAntiUac=true;await context.Service.ConfigureAsync(stored,changed);await context.Service.RemoveAsync(stored.GameId);Assert.Empty(context.Platform.Tasks);Assert.Null(Assert.Single(await context.Installations.GetAllAsync()).AntiUacRuleSignature);
    }

    [Fact] public async Task RepeatedCreateChangeDeleteCyclesDoNotAccumulateRules()
    {
        var context=await CreateAsync(true);await context.Service.SetEnabledAsync(true);var pair=await AddAsync(context);for(var index=0;index<20;index++){var launch=pair.Launch with{TrustSignature=$"signature-{index}"};await context.Service.ConfigureAsync(pair.Installation,launch);Assert.Single(context.Platform.Tasks);await context.Service.RemoveAsync(pair.Installation.GameId);Assert.Empty(context.Platform.Tasks);pair.Installation=(await context.Installations.GetAllAsync()).Single();}
    }

    [Theory] [InlineData(".exe")] [InlineData(".lnk")] [InlineData(".bat")] [InlineData(".cmd")]
    public async Task SupportedLaunchersProduceFixedDefinitions(string extension)
    {
        var context=await CreateAsync(true);await context.Service.SetEnabledAsync(true);var pair=await AddAsync(context,"launcher"+extension);Assert.True((await context.Service.ConfigureAsync(pair.Installation,pair.Launch)).Success);var definition=Assert.Single(context.Platform.Tasks);Assert.Equal(TaskName(pair.Installation.GameId),definition.TaskName);Assert.Contains(pair.Installation.GameId.ToString("D"),definition.Description);if(extension is ".bat" or ".cmd")Assert.EndsWith("cmd.exe",definition.Command,StringComparison.OrdinalIgnoreCase);else if(extension==".lnk"){Assert.Equal(Path.GetFullPath(pair.Launch.ResolvedExecutable!),definition.Command);Assert.Equal(pair.Launch.Arguments,definition.Arguments);}else Assert.Equal(Path.GetFullPath(pair.Launch.SourcePath!),definition.Command);
    }

    [Fact] public async Task ScriptArgumentsCannotInjectAnotherCommandAndFallbackUsesOnlyCurrentDefinition()
    {
        var context=await CreateAsync(true);await context.Service.SetEnabledAsync(true);var pair=await AddAsync(context,"game.cmd");var unsafeLaunch=pair.Launch with{Arguments="--ok & other.exe"};await Assert.ThrowsAsync<InvalidDataException>(()=>context.Service.ConfigureAsync(pair.Installation,unsafeLaunch));context.Service.BypassOnce(pair.Installation.GameId);var bypass=await context.Service.PrepareAsync(pair.Installation,pair.Launch);Assert.True(bypass.UseNormalUac);await context.Service.LaunchNormallyWithUacAsync(pair.Installation,pair.Launch);Assert.Equal(1,context.Platform.UacRunCalls);
    }

    [Fact] public void UserInterfaceExposesGlobalAndPerGameOptionsAndSharedControllerDialog()
    {
        var codigo=FindCodigo();var main=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","MainWindow.xaml"));var editor=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","GameEditorWindow.xaml"));var code=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","MainWindow.xaml.cs"));Assert.Contains("Evitar automáticamente las ventanas UAC al iniciar juegos",main);Assert.Contains("ForceAntiUacCheckBox",editor);Assert.Contains("Forzar Anti-UAC si Windows no lo detecta",editor);Assert.Contains("consoleOwner",code);Assert.Contains("ThemedDialogWindow.Show(\"Configurar Anti-UAC\"",code);Assert.Contains("BypassAntiUacOnce",code);
    }

    private async Task<Context> CreateAsync(bool elevated)
    {
        var paths=new AppPaths(false,root);var database=new SqliteDatabase(paths);await database.InitializeAsync();var settings=new SettingsRepository(database);var games=new GameRepository(database);var installations=new GameInstallationRepository(database);var platform=new FakeAntiUacTaskPlatform();return new(settings,games,installations,platform,new AntiUacService(settings,installations,platform,new FixedElevation(elevated)));
    }
    private async Task<(GameInstallation Installation,GameLaunchPreparation Launch)> AddAsync(Context context,string file="game.exe")
    {
        Directory.CreateDirectory(root);var source=Path.Combine(root,file);await File.WriteAllBytesAsync(source,[0x4d,0x5a]);var executable=Path.GetExtension(file) is ".bat" or ".cmd"?Path.Combine(Environment.SystemDirectory,"cmd.exe"):source;var game=new Game{Name=Path.GetFileNameWithoutExtension(file)};await context.Games.UpsertAsync(game);var installation=new GameInstallation{GameId=game.Id,DeviceId=Guid.NewGuid(),IsInstalled=true,ExecutablePath=source,ForceAntiUac=false};await context.Installations.UpsertAsync(installation);var launch=new GameLaunchPreparation(true,GameLaunchErrorCode.None,"OK",source,executable,"--safe",root,"game","signature",false,[]);return(installation,launch);
    }
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}
    private static string TaskName(Guid gameId)=>$@"\GameSyncHub_AntiUAC_{gameId:N}";
    private sealed record Context(SettingsRepository Settings,GameRepository Games,GameInstallationRepository Installations,FakeAntiUacTaskPlatform Platform,AntiUacService Service);
    private sealed class FixedElevation(bool value):IAntiUacElevationDetector{public bool RequiresElevation(string executable)=>value;}
}
