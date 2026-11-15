using SynCore.App.Services;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class BluetoothDisconnectRegressionTests
{
    [Fact] public void UnknownQueryCannotDisconnectAndReconnectRestoresPresence()
    {
        var gate=new BluetoothLinkPresence();gate.Observe("first",false);Assert.True(gate.IsPresent("first"));
        gate.Observe("first",true);gate.Observe("first",false);Assert.False(gate.IsPresent("first"));Assert.True(gate.IsPresent("second"));
        gate.Observe("first",true);Assert.True(gate.IsPresent("first"));gate.Remove("first");gate.Observe("first",false);Assert.True(gate.IsPresent("first"));
    }
    [Theory]
    [InlineData("BTHLEDEVICE\\DEV_AABBCCDDEEFF",true)]
    [InlineData("BTHENUM\\DEV_AABBCCDDEEFF",false)]
    public void UsesActualBluetoothAncestor(string ancestor,bool le)
    {
        var result=BluetoothControllerLink.AddressFromAncestry(["USB\\VID_045E",ancestor]);Assert.NotNull(result);Assert.Equal(0xAABBCCDDEEFFUL,result.Value.Address);Assert.Equal(le,result.Value.LowEnergy);
    }
    [Fact] public void AdapterOrUnknownTransportDoesNotBecomeBluetooth()=>Assert.Null(BluetoothControllerLink.AddressFromAncestry(["USB\\VID_045E&PID_02FE","HID\\DEV_AABBCCDDEEFF"]));
}
