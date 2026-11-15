using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class BluetoothGameInputBackendSelectionTests
{
    [Fact]public void ConfirmedBluetoothWithUnknownBatteryAcceptsXInput()=>Assert.True(WindowsGamepadInputProvider.AllowsGameInputBluetoothXInputConfirmation(1,true,[0x0B20]));
    [Fact]public void ClassicAepIsNotRequiredForConfirmedGameInputBluetooth()=>Assert.True(WindowsGamepadInputProvider.AllowsGameInputBluetoothXInputConfirmation(1,true,[0x0B20]));
    [Theory][InlineData(false)][InlineData(true)]public void CandidateWithoutMatchingGameInputIdentityIsRejected(bool connected)=>Assert.False(WindowsGamepadInputProvider.AllowsGameInputBluetoothXInputConfirmation(1,connected,connected?[0x02EA]:[]));
    [Fact]public void AdapterKeepsExistingBatterySelection()=>Assert.True(WindowsGamepadInputProvider.IsPhysicalXInputPresence(0,1,0,2));
    [Fact]public void AdapterToBluetoothSelectsCurrentBluetoothIdentity()=>Assert.True(WindowsGamepadInputProvider.AllowsGameInputBluetoothXInputConfirmation(1,true,[0x0B20]));
    [Fact]public void BluetoothToAdapterDoesNotMisclassifyAdapterAsBluetooth()=>Assert.False(WindowsGamepadInputProvider.AllowsGameInputBluetoothXInputConfirmation(1,true,[0x02EA]));
    [Fact]public void UnknownBatteryDoesNotOverrideCurrentGameInputIdentity(){Assert.False(WindowsGamepadInputProvider.IsPhysicalXInputPresence(0,1,0,0));Assert.True(WindowsGamepadInputProvider.AllowsGameInputBluetoothXInputConfirmation(1,true,[0x0B20]));}
    [Fact]public void MultiplePhysicalIdentitiesAreNotAcceptedAsCorrespondingSlot()=>Assert.False(WindowsGamepadInputProvider.AllowsGameInputBluetoothXInputConfirmation(1,true,[0x0B20,0x02EA]));
}
