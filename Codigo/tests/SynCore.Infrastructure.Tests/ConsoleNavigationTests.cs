using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleNavigationTests
{
    private sealed class MemorySettings : SynCore.Core.ISettingsRepository
    {
        private readonly Dictionary<string,string> values=[];
        public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));
        public Task SetAsync(string key,string value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}
        public void Put(string key,string value)=>values[key]=value;
    }

    [Fact] public void KeyboardAndGamepadActionsShareSafeNavigationRules()
    {
        var navigation=new ConsoleNavigationService();Assert.Equal(4,navigation.Move(0,5,ConsoleAction.Left));Assert.Equal(0,navigation.Move(4,5,ConsoleAction.Right));
        Assert.Equal(4,navigation.Move(0,10,ConsoleAction.Down,4));Assert.Equal(0,navigation.Move(4,10,ConsoleAction.Up,4));Assert.Equal(9,navigation.Move(7,10,ConsoleAction.NextPage,4));Assert.Equal(0,navigation.Move(7,10,ConsoleAction.Home,4));Assert.Equal(9,navigation.Move(2,10,ConsoleAction.End,4));Assert.Equal(-1,navigation.Move(0,0,ConsoleAction.Accept));
    }

    [Theory][InlineData(System.Windows.Input.Key.Left,ConsoleAction.Left)][InlineData(System.Windows.Input.Key.Enter,ConsoleAction.Accept)][InlineData(System.Windows.Input.Key.Escape,ConsoleAction.Back)][InlineData(System.Windows.Input.Key.X,ConsoleAction.Copies)][InlineData(System.Windows.Input.Key.Tab,ConsoleAction.Search)][InlineData(System.Windows.Input.Key.Home,ConsoleAction.Home)][InlineData(System.Windows.Input.Key.End,ConsoleAction.End)]
    public void KeyboardInputUsesTheConsoleActionContract(System.Windows.Input.Key key,ConsoleAction expected)=>Assert.Equal(expected,new ConsoleInputService().FromKeyboard(key));

    [Theory][InlineData("DPAD_DOWN",ConsoleAction.Down)][InlineData("A",ConsoleAction.Accept)][InlineData("B",ConsoleAction.Back)][InlineData("RB",ConsoleAction.NextPage)][InlineData("VIEW",ConsoleAction.Search)]
    public void GamepadMappingUsesTheSameConsoleActionContract(string button,ConsoleAction expected)=>Assert.Equal(expected,new ConsoleInputService().FromSimulatedGamepad(button));

    [Fact] public async Task ConsoleShellRestoresFocusAndKeepsNotificationsNonBlocking()
    {
        var settings=new MemorySettings();var gameId=Guid.NewGuid();var shell=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await shell.EnterAsync();
        await shell.SelectGameAsync(gameId);shell.Open(ConsoleView.QuickMenu);shell.Back();shell.Notify("Guardando en la nube");shell.Preferences.InterfaceVolume=47;shell.Preferences.AmbientMusic=false;await shell.SavePreferencesAsync();
        var restored=new ConsoleShellService(settings,new ConsolePreferencesService(settings));await restored.EnterAsync();
        Assert.Equal(ConsoleView.Library,shell.View);Assert.Single(shell.Notifications);Assert.Equal(gameId,restored.SelectedGameId);Assert.Equal("Aurora y mar",restored.Preferences.Background);Assert.Equal(47,restored.Preferences.InterfaceVolume);Assert.False(restored.Preferences.AmbientMusic);
    }

    [Fact] public async Task ConsolePreferencesRecoverMigrateAndResetSafely()
    {
        var settings=new MemorySettings();settings.Put("console.music","Silencio");var service=new ConsolePreferencesService(settings);
        var migrated=await service.LoadAsync();Assert.False(migrated.AmbientMusic);Assert.Equal("Aurora y mar",migrated.Background);
        migrated.VisibleGames=99;migrated.InterfaceScale="inválida";await service.SaveAsync(migrated);var normalized=await service.LoadAsync();Assert.Equal(6,normalized.VisibleGames);Assert.Equal("Normal",normalized.InterfaceScale);
        settings.Put(ConsolePreferencesService.Key,"{ archivo corrupto");var recovered=await service.LoadAsync();Assert.True(recovered.InterfaceSounds);
        recovered=await service.ResetAsync();Assert.Equal(65,recovered.InterfaceVolume);Assert.True(recovered.RememberLastGame);
    }

    [Fact] public void SimulatedGamepadReportsConnectionChangesOncePerState()
    {
        var gamepad=new SimulatedGamepadInputProvider();Assert.False(gamepad.IsPhysicalDevice);var states=new List<bool>();gamepad.ConnectionChanged+=(_,connected)=>states.Add(connected);
        gamepad.Configure(30,"Rápida");gamepad.SetConnected(true);gamepad.SetConnected(true);var actions=new List<ConsoleAction>();gamepad.ActionPressed+=(_,action)=>actions.Add(action);gamepad.Press(ConsoleAction.Accept);gamepad.SetBattery(67);gamepad.SetConnected(false);gamepad.Press(ConsoleAction.Back);
        Assert.Equal([true,false],states);Assert.Equal([ConsoleAction.Accept],actions);Assert.Equal(67,gamepad.BatteryPercent);Assert.Equal(30,gamepad.ConfiguredDeadZone);Assert.Equal("Rápida",gamepad.ConfiguredRepeat);
    }
}
