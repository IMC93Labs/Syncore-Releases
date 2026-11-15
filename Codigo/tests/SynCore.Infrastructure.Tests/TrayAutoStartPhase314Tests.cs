using System.Windows;
using SynCore.App;
using Microsoft.Data.Sqlite;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class TrayAutoStartPhase314Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v0314-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact] public async Task DefaultsDisableOwnedLegacyEntryWithoutTouchingSimilarEntries()
    {
        var fixture=await CreateAsync("defaults");fixture.AutoStart.CurrentCommand="\"C:\\Old\\GameSyncHub.exe\" --agent";fixture.AutoStart.OtherEntries["GameSyncHubHelper"]="other-app";var value=await fixture.Background.InitializeAsync(fixture.Executable);Assert.False(value.StartWithWindows);Assert.True(value.StartMinimized);Assert.True(value.MinimizeToTray);Assert.Null(fixture.AutoStart.CurrentCommand);Assert.Equal("other-app",fixture.AutoStart.OtherEntries["GameSyncHubHelper"]);
    }

    [Fact] public async Task EnableDisableAndStartVisibilityAreIdempotentWithQuotedPortablePath()
    {
        var fixture=await CreateAsync("path with spaces");await fixture.Background.InitializeAsync(fixture.Executable);await fixture.Background.SaveAsync(new(true,true,true,true));var first=fixture.AutoStart.CurrentCommand;Assert.Contains($"\"{fixture.Executable}\"",first);Assert.Contains("--agent --start-minimized",first);await fixture.Background.SaveAsync(new(true,true,true,true));Assert.Equal(first,fixture.AutoStart.CurrentCommand);await fixture.Background.SaveAsync(new(true,false,true,true));Assert.Contains("--agent --start-visible",fixture.AutoStart.CurrentCommand);await fixture.Background.SaveAsync(new(false,false,true,true));await fixture.Background.SaveAsync(new(false,false,true,true));Assert.Null(fixture.AutoStart.CurrentCommand);
    }

    [Fact] public async Task MovedOrCorruptEntryRepairsAutomaticallyOnInitialize()
    {
        var fixture=await CreateAsync("repair");await fixture.Settings.SetAsync("background.schema","1");await fixture.Settings.SetAsync("background.startWithWindows","true");await fixture.Settings.SetAsync("background.startMinimized","true");await fixture.Settings.SetAsync("background.minimizeToTray","true");await fixture.Settings.SetAsync("background.showTrayNotice","false");fixture.AutoStart.CurrentCommand="corrupt old version";var value=await fixture.Background.InitializeAsync(fixture.Executable);Assert.True(value.StartWithWindows);Assert.False(fixture.Background.AutoStartStatus.NeedsRepair);Assert.Contains(fixture.Executable,fixture.AutoStart.CurrentCommand);Assert.Contains("--agent --start-minimized",fixture.AutoStart.CurrentCommand);
    }

    [Fact] public async Task MissingEnabledEntryIsCreatedAndDisabledEntryIsNotCreated()
    {
        var enabled=await CreateAsync("missing-enabled");await enabled.Settings.SetAsync("background.schema","1");await enabled.Settings.SetAsync("background.startWithWindows","true");await enabled.Settings.SetAsync("background.startMinimized","false");await enabled.Background.InitializeAsync(enabled.Executable);Assert.False(enabled.Background.AutoStartStatus.NeedsRepair);Assert.Contains($"\"{enabled.Executable}\"",enabled.AutoStart.CurrentCommand);Assert.Contains("--agent --start-visible",enabled.AutoStart.CurrentCommand);
        var disabled=await CreateAsync("missing-disabled");await disabled.Settings.SetAsync("background.schema","1");await disabled.Settings.SetAsync("background.startWithWindows","false");disabled.AutoStart.CurrentCommand="\"C:\\Old\\GameSyncHub.exe\" --agent";await disabled.Background.InitializeAsync(disabled.Executable);Assert.Null(disabled.AutoStart.CurrentCommand);
    }

    [Fact] public async Task UpdateRepairUsesRenamedExecutableAndLeavesOneOwnedEntry()
    {
        var fixture=await CreateAsync("renamed");var renamed=Path.Combine(root,"renamed","portable folder","GameSyncHub_prueba.exe");await File.WriteAllBytesAsync(renamed,[0x4D,0x5A]);await fixture.Settings.SetAsync("background.schema","1");await fixture.Settings.SetAsync("background.startWithWindows","true");await fixture.Settings.SetAsync("background.startMinimized","true");fixture.AutoStart.CurrentCommand="\"C:\\Old\\GameSyncHub.exe\" --agent --start-minimized";fixture.AutoStart.OtherEntries["OtherApplication"]="untouched";await fixture.Background.InitializeAsync(renamed);Assert.Equal(1,fixture.AutoStart.CurrentCommand!.Split("--agent",StringSplitOptions.None).Length-1);Assert.Contains($"\"{renamed}\"",fixture.AutoStart.CurrentCommand);Assert.Contains("--start-minimized",fixture.AutoStart.CurrentCommand);Assert.Equal("untouched",fixture.AutoStart.OtherEntries["OtherApplication"]);
    }

    [Fact] public async Task AutomaticRepairFailureIsReportedOnceWithoutRetryLoop()
    {
        var fixture=await CreateAsync("repair-failure");await fixture.Settings.SetAsync("background.schema","1");await fixture.Settings.SetAsync("background.startWithWindows","true");var manager=new FailingAutoStartManager();var service=new BackgroundPreferencesService(fixture.Settings,manager);await service.InitializeAsync(fixture.Executable);Assert.Equal(1,manager.EnableCalls);Assert.True(service.AutoStartStatus.NeedsRepair);Assert.Contains("No se pudo reparar automáticamente",service.AutoStartStatus.Message);
    }

    [Fact] public async Task CorruptPreferencesRecoverAndNormalDemoRemainSeparate()
    {
        var normal=await CreateAsync("modes",false);await normal.Settings.SetAsync("background.schema","1");await normal.Settings.SetAsync("background.startWithWindows","invalid");var normalValue=await normal.Background.InitializeAsync(normal.Executable);Assert.False(normalValue.StartWithWindows);Assert.True(normalValue.MinimizeToTray);var demo=await CreateAsync("modes",true);await demo.Background.InitializeAsync(demo.Executable);await demo.Background.SaveAsync(new(true,true,true,false));Assert.Contains("--demo",demo.AutoStart.CurrentCommand);Assert.Null(normal.AutoStart.CurrentCommand);
    }

    [Fact] public async Task TwentySimultaneousAutoStartUpdatesConvergeToOneEntry()
    {
        var fixture=await CreateAsync("parallel-start");await fixture.Background.InitializeAsync(fixture.Executable);await Task.WhenAll(Enumerable.Range(0,20).Select(_=>fixture.Background.SaveAsync(new(true,true,true,true))));Assert.NotNull(fixture.AutoStart.CurrentCommand);Assert.Equal(1,fixture.AutoStart.CurrentCommand!.Split("SynCore.exe",StringSplitOptions.None).Length-1);Assert.Contains("--start-minimized",fixture.AutoStart.CurrentCommand);
    }

    [Fact] public async Task PreferencesAndFirstHideNoticePersistAcrossServiceRestart()
    {
        var fixture=await CreateAsync("restart");await fixture.Background.InitializeAsync(fixture.Executable);await fixture.Background.SaveAsync(new(false,true,false,true));await fixture.Background.MarkTrayNoticeShownAsync();var restarted=new BackgroundPreferencesService(fixture.Settings,fixture.AutoStart);var value=await restarted.InitializeAsync(fixture.Executable);Assert.False(value.StartWithWindows);Assert.True(value.StartMinimized);Assert.False(value.MinimizeToTray);Assert.False(value.ShowTrayNotice);
    }

    [Theory][InlineData(false,false,WindowState.Normal,false)][InlineData(true,false,WindowState.Normal,false)][InlineData(true,true,WindowState.Minimized,false)][InlineData(true,true,WindowState.Normal,true)][InlineData(true,true,WindowState.Maximized,true)]
    public void ToggleDecisionMatchesTrayContract(bool created,bool visible,WindowState state,bool hide)=>Assert.Equal(hide,TrayWindowBehavior.ShouldHideOnToggle(created,visible,state));

    [Theory][InlineData(false,false,WindowState.Normal,false,false,false)][InlineData(true,false,WindowState.Normal,false,true,false)][InlineData(true,true,WindowState.Minimized,false,true,false)][InlineData(true,true,WindowState.Normal,false,false,false)][InlineData(true,true,WindowState.Normal,false,true,true)][InlineData(true,true,WindowState.Normal,true,false,true)][InlineData(true,true,WindowState.Maximized,true,false,true)]
    public void SingleClickUsesTheForegroundStateImmediatelyBeforeWindowsDeactivatesIt(bool created,bool visible,WindowState state,bool active,bool wasJustActive,bool hide)=>Assert.Equal(hide,TrayWindowBehavior.ShouldHideOnTrayClick(created,visible,state,active,wasJustActive));

    [Fact] public void RecentDeactivationIsBoundedAndCannotHideAWindowThatWasAlreadyBehind()
    {
        Assert.True(TrayWindowBehavior.WasJustActive(10_500,10_100,550));Assert.False(TrayWindowBehavior.WasJustActive(20_000,10_100,550));Assert.False(TrayWindowBehavior.WasJustActive(100,0,550));
    }

    [Fact] public void OneHundredTogglesRemainOneLogicalWindow()
    {
        var visible=true;var created=true;for(var i=0;i<100;i++){if(TrayWindowBehavior.ShouldHideOnToggle(created,visible,WindowState.Normal))visible=false;else{created=true;visible=true;}}Assert.True(created);Assert.True(visible);
    }

    [Fact] public void DisconnectedMonitorPlacementIsMovedBackOnScreenAndNeverMinimized()
    {
        var saved=new SavedWindowPlacement(999999,999999,1200,800,true,"DISCONNECTED",1.75);var result=WindowPlacementService.EnsureVisible(saved);Assert.True(result.Maximized);Assert.True(result.Left<SystemParameters.VirtualScreenLeft+SystemParameters.VirtualScreenWidth);Assert.True(result.Top<SystemParameters.VirtualScreenTop+SystemParameters.VirtualScreenHeight);Assert.Equal(1.75,result.DpiScale);
    }

    [Fact] public void TrayUsesOneLeftClickWithDoubleClickSuppressionAndKeepsContextMenu()
    {
        var appRoot=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","SynCore.App"));var tray=File.ReadAllText(Path.Combine(appRoot,"AgentUiHost.cs"));var coordinator=File.ReadAllText(Path.Combine(appRoot,"MainWindowCoordinator.cs"));Assert.Contains("MouseClick+=TrayMouseClick",tray);Assert.DoesNotContain("MouseDoubleClick+=",tray);Assert.Contains("SystemInformation.DoubleClickTime",tray);Assert.Contains("ContextMenuStrip=menu",tray);Assert.Contains("HandleTrayLeftClickAsync",tray);Assert.Equal(1,coordinator.Split("GetRequiredService<MainWindow>").Length-1);Assert.Contains("current==ShellSessionState.DesktopVisible",coordinator);Assert.Contains("shellState.TryBegin(target)",coordinator);Assert.Contains("ShowInTaskbar=false",coordinator);Assert.Contains("WindowState.Minimized",coordinator);
    }

    private async Task<Fixture> CreateAsync(string name,bool demo=false){var paths=new AppPaths(demo,Path.Combine(root,name));var database=new SqliteDatabase(paths);await database.InitializeAsync();var settings=new SettingsRepository(database);var autoStart=new FakeAutoStartManager(paths);var executable=Path.Combine(root,name,"portable folder","SynCore.exe");Directory.CreateDirectory(Path.GetDirectoryName(executable)!);await File.WriteAllBytesAsync(executable,[0x4D,0x5A]);return new(settings,autoStart,new BackgroundPreferencesService(settings,autoStart),executable);}
    private sealed record Fixture(SettingsRepository Settings,FakeAutoStartManager AutoStart,BackgroundPreferencesService Background,string Executable);
    private sealed class FailingAutoStartManager:IAutoStartManager
    {
        public int EnableCalls{get;private set;}public Task<AutoStartStatus> GetStatusAsync(string executable,bool startMinimized,CancellationToken ct=default)=>Task.FromResult(new AutoStartStatus(true,true,"El inicio con Windows necesita repararse.","old"));public Task<AutoStartStatus> EnableAsync(string executable,bool startMinimized,CancellationToken ct=default){EnableCalls++;throw new UnauthorizedAccessException("Acceso denegado.");}public Task<AutoStartStatus> DisableAsync(CancellationToken ct=default)=>Task.FromResult(new AutoStartStatus(false,false,"Inicio con Windows desactivado."));
    }
}
