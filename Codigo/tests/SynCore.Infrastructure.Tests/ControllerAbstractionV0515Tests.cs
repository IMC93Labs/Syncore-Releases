using SynCore.App.Services;
using System.Windows.Input;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ControllerAbstractionV0515Tests
{
    [Theory]
    [InlineData("DualSense Wireless Controller",ConsoleControllerFamily.PlayStation)]
    [InlineData("Sony DualShock 4",ConsoleControllerFamily.PlayStation)]
    [InlineData("Nintendo Switch Pro Controller",ConsoleControllerFamily.Nintendo)]
    [InlineData("Joy-Con (L)",ConsoleControllerFamily.Nintendo)]
    [InlineData("Xbox Wireless Controller",ConsoleControllerFamily.XboxXInput)]
    [InlineData("USB Gamepad",ConsoleControllerFamily.GenericHid)]
    public void HidNamesSelectSafeProfiles(string name,ConsoleControllerFamily expected)=>Assert.Equal(expected,ControllerProfiles.Detect(name));

    [Fact] public void PhysicalButtonsMapToLogicalActionsByControllerLayout()
    {
        Assert.Equal(0x1000,ControllerProfiles.MapButtons(1,ConsoleControllerFamily.XboxXInput));
        Assert.Equal(0x1000,ControllerProfiles.MapButtons(2,ConsoleControllerFamily.PlayStation));
        Assert.Equal(0x2000,ControllerProfiles.MapButtons(4,ConsoleControllerFamily.PlayStation));
        Assert.Equal(0x1000,ControllerProfiles.MapButtons(2,ConsoleControllerFamily.Nintendo));
        Assert.Equal(0x2000,ControllerProfiles.MapButtons(1,ConsoleControllerFamily.Nintendo));
        Assert.Equal(0x1000,ControllerProfiles.MapButtons(1,ConsoleControllerFamily.GenericHid));
        Assert.Equal(0x0010,ControllerProfiles.MapButtons(1u<<9,ConsoleControllerFamily.PlayStation));
        Assert.Equal(0x0010,ControllerProfiles.MapButtons(1u<<7,ConsoleControllerFamily.GenericHid));
    }

    [Theory]
    [InlineData(ConsoleControllerFamily.XboxXInput,"A","B","X","VIEW")]
    [InlineData(ConsoleControllerFamily.PlayStation,"✕","○","□","CREATE")]
    [InlineData(ConsoleControllerFamily.Nintendo,"A","B","Y","−")]
    [InlineData(ConsoleControllerFamily.GenericHid,"1","2","3","SELECT")]
    [InlineData(ConsoleControllerFamily.Unknown,"1","2","3","SELECT")]
    public void GlyphsFollowDetectedFamily(ConsoleControllerFamily family,string accept,string cancel,string copies,string search)
    {
        Assert.Equal(accept,ConsoleInputBindings.ControllerGlyph(ConsoleAction.Accept,family));Assert.Equal(cancel,ConsoleInputBindings.ControllerGlyph(ConsoleAction.Back,family));Assert.Equal(copies,ConsoleInputBindings.ControllerGlyph(ConsoleAction.Copies,family));Assert.Equal(search,ConsoleInputBindings.ControllerGlyph(ConsoleAction.Search,family));
    }

    [Fact] public void SimulatedProfilesReconnectAndStillEmitOnlyLogicalActions()
    {
        var provider=new SimulatedGamepadInputProvider{ControllerFamily=ConsoleControllerFamily.PlayStation};var connections=new List<bool>();var families=new List<ConsoleControllerFamily>();var actions=new List<ConsoleAction>();provider.ConnectionChanged+=(_,value)=>connections.Add(value);provider.ControllerFamilyChanged+=(_,value)=>families.Add(value);provider.ActionPressed+=(_,value)=>actions.Add(value);provider.SetConnected(true);provider.Press(ConsoleAction.Accept);provider.ControllerFamily=ConsoleControllerFamily.Nintendo;provider.Press(ConsoleAction.Copies);provider.SetConnected(false);provider.Press(ConsoleAction.Search);provider.SetConnected(true);Assert.Equal([true,false,true],connections);Assert.Equal([ConsoleControllerFamily.Nintendo],families);Assert.Equal([ConsoleAction.Accept,ConsoleAction.Copies],actions);
    }

    [Fact] public void XboxRegressionAndKeyboardKeepExistingActions()
    {
        var input=new ConsoleInputService();Assert.Equal(ConsoleAction.Accept,input.FromSimulatedGamepad("A"));Assert.Equal(ConsoleAction.Back,input.FromSimulatedGamepad("B"));Assert.Equal(ConsoleAction.Copies,input.FromSimulatedGamepad("X"));Assert.Equal(ConsoleAction.Details,input.FromSimulatedGamepad("Y"));Assert.Equal(ConsoleAction.Search,input.FromSimulatedGamepad("VIEW"));Assert.Equal(ConsoleAction.Search,input.FromKeyboard(Key.Tab));Assert.Equal(ConsoleAction.Menu,input.FromSimulatedGamepad("START"));Assert.Equal(ConsoleAction.Accept,input.FromKeyboard(Key.Enter));Assert.Equal(ConsoleAction.Back,input.FromKeyboard(Key.Escape));Assert.Equal(ConsoleAction.Up,input.FromKeyboard(Key.Up));
    }

    [Fact] public void ConsoleDialogsAndNavigationConsumeLogicalActions()
    {
        var root=FindCodigo();var window=File.ReadAllText(Path.Combine(root,"src","SynCore.App","ConsoleShellWindow.xaml.cs"));var dialog=File.ReadAllText(Path.Combine(root,"src","SynCore.App","ThemedDialogWindow.xaml.cs"));Assert.Contains("HandleAction(ConsoleAction action)",window);Assert.Contains("dialog.HandleConsoleAction(action)",window);Assert.Contains("HandleConsoleAction(ConsoleAction action)",dialog);Assert.DoesNotContain("XInputMask",window);
    }

    [Fact] public void PhantomOrHeldInputNeverQualifiesAsConnectedController()
    {
        var gate=new ControllerPresenceGate();for(var sample=0;sample<30;sample++)Assert.False(gate.Observe("hid:0",new(0,short.MaxValue,0),true));for(var sample=0;sample<30;sample++)Assert.False(gate.Observe("hid:0",new(0x1000,0,0),true));Assert.False(ControllerPresenceGate.IsNeutral(new(0,0,0,9000)));Assert.False(ControllerPresenceGate.IsNeutral(new(0,0,0,0)));
    }

    [Fact] public void BluetoothAdapterAndIncompleteHidAreNeverAcceptedAsControllers()
    {
        Assert.False(ControllerProfiles.IsUsableHidDevice("Bluetooth Adapter",8,4,0,65535,0,65535));
        Assert.False(ControllerProfiles.IsUsableHidDevice("Bluetooth Radio",8,4,0,65535,0,65535));
        Assert.False(ControllerProfiles.IsUsableHidDevice("Unknown HID",0,4,0,65535,0,65535));
        Assert.False(ControllerProfiles.IsUsableHidDevice("Unknown HID",8,1,0,65535,0,65535));
        Assert.True(ControllerProfiles.IsUsableHidDevice("Bluetooth Gamepad",8,4,0,65535,0,65535));
        Assert.True(ControllerProfiles.IsUsableHidDevice("USB Gamepad",8,4,0,65535,0,65535));
    }

    [Fact] public async Task TransientAndRepeatedFalseConnectionSignalsNeverEnterOrExitConsole()
    {
        var open=false;var enters=0;var exits=0;
        using var coordinator=new ControllerAutoModeCoordinator(()=>true,()=>open,()=>{enters++;open=true;},()=>{exits++;open=false;});
        for(var index=0;index<20;index++)Assert.False(ControllerProfiles.IsUsableHidDevice("Bluetooth Adapter",8,4,0,65535,0,65535));
        await Task.Delay(ControllerAutoModeCoordinator.DisconnectDebounce+TimeSpan.FromMilliseconds(50));
        Assert.False(open);Assert.Equal(0,enters);Assert.Equal(0,exits);
    }

    [Fact] public void RealCandidateRequiresStableNeutralReadingsAndDeviceChangesRestartQualification()
    {
        var gate=new ControllerPresenceGate();for(var sample=0;sample<ControllerPresenceGate.HidNeutralSamples;sample++)Assert.False(gate.Observe("hid:0",new(0,300,-250),true));Assert.False(gate.Observe("hid:0",new(0,short.MaxValue,0),true));Assert.True(gate.Observe("hid:0",new(0x1000,0,0),true));Assert.False(gate.Observe("hid:1",new(0,0,0),true));gate.Reset();for(var sample=1;sample<ControllerPresenceGate.XInputNeutralSamples;sample++)Assert.False(gate.Observe("xinput:0",new(0,0,0),false));Assert.True(gate.Observe("xinput:0",new(0,0,0),false));
    }

    [Fact] public void XInputConnectsAfterStableNeutralSamplesWithoutWaitingForAButton()
    {
        var gate=new ControllerPresenceGate();for(var sample=1;sample<ControllerPresenceGate.XInputNeutralSamples;sample++)Assert.False(gate.Observe("xinput:0",new(0,0,0),false));
        Assert.True(gate.Observe("xinput:0",new(0,0,0),false));
    }

    [Fact] public void XInputRememberedBluetoothSlotWithDisconnectedBatteryIsNeverPhysical()
    {
        Assert.False(WindowsGamepadInputProvider.IsPhysicalXInputPresence(0,1,0,0));
        Assert.True(WindowsGamepadInputProvider.IsPhysicalXInputPresence(0,1,0,1));
        Assert.True(WindowsGamepadInputProvider.IsPhysicalXInputPresence(0,1,0,0xFF));
        Assert.False(WindowsGamepadInputProvider.IsPhysicalXInputPresence(0,1,1167,0));
        Assert.False(WindowsGamepadInputProvider.IsPhysicalXInputPresence(0,0,0,2));
    }

    [Fact] public void BluetoothXInputGhostWithoutConnectedAepNeverReceivesEarlyConfirmation()
    {
        Assert.False(WindowsGamepadInputProvider.AllowsEarlyBluetoothXInputConfirmation(1,XboxBluetoothPresence.Unavailable));
        Assert.False(WindowsGamepadInputProvider.AllowsEarlyBluetoothXInputConfirmation(1,XboxBluetoothPresence.NotConnected));
        Assert.False(WindowsGamepadInputProvider.AllowsEarlyBluetoothXInputConfirmation(1,XboxBluetoothPresence.Ambiguous));
    }

    [Fact] public void ExactlyOneAssociatedXboxGamingAepAllowsEarlyConfirmationOnlyForGamepads()
    {
        Assert.True(WindowsGamepadInputProvider.AllowsEarlyBluetoothXInputConfirmation(1,XboxBluetoothPresence.ConnectedUnique));
        Assert.False(WindowsGamepadInputProvider.AllowsEarlyBluetoothXInputConfirmation(0,XboxBluetoothPresence.ConnectedUnique));
    }

    [Fact] public void NativeControllerInteropLayoutsMatchTheWindowsAbi()
    {
        var layout=WindowsGamepadInputProvider.GetNativeInteropLayout();
        Assert.Equal(16,layout.XInputState);Assert.Equal(12,layout.XInputGamepad);Assert.Equal(20,layout.XInputCapabilities);Assert.Equal(2,layout.XInputBattery);Assert.Equal(4,layout.XInputVibration);
        Assert.Equal(52,layout.JoyInfoEx);Assert.Equal(728,layout.JoyCaps);
        Assert.True(WindowsGamepadInputProvider.IsJoyCapsBlittable());
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}
}
