using SynCore.ControllerVirtualization.Shared;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class HidHidePhysicalControllerResolverTests
{
    [Fact] public void AdapterSelectsMappedEndpointInSameContainer() => Assert.Equal(Adapter.InstancePath, Resolve(Adapter with { ContainerPath = @"USB\VID_045E&PID_02E6\RADIO" }).InstancePath);

    [Fact] public void OtherGamingDevicesDoNotDisplaceAdapter() => Assert.Equal(Adapter.InstancePath, Resolve(Adapter, Endpoint(@"HID\VID_054C&PID_0CE6\PAD")).InstancePath);

    [Fact] public void AdapterEndpointIsNotAcceptedWithoutConfirmedMicrosoftIdentity() => Assert.Throws<InvalidOperationException>(() => HidHidePhysicalControllerResolver.Resolve(0x1234, 0x02E6, [Adapter]));

    [Fact] public void EquallyValidAdapterEndpointsAbortSafely() => Assert.Throws<InvalidOperationException>(() => Resolve(Adapter, Adapter with { InstancePath = @"HID\VID_045E&PID_02EA&IG_00\SECOND" }));

    [Fact] public void BluetoothExactIdentityRemainsUnchanged()
    {
        var bluetooth = Endpoint(@"HID\VID_045E&PID_0B20\BT");
        Assert.Equal(bluetooth, HidHidePhysicalControllerResolver.Resolve(0x045E, 0x0B20, [Adapter, bluetooth]));
    }

    [Fact] public void TransportChangesDoNotRetainPreviousIdentity()
    {
        var bluetooth = Endpoint(@"HID\VID_045E&PID_0B20\BT");
        Assert.Equal(0x02EA, Resolve(Adapter).ProductId);
        Assert.Equal(0x0B20, HidHidePhysicalControllerResolver.Resolve(0x045E, 0x0B20, [bluetooth]).ProductId);
        Assert.Equal(0x02EA, Resolve(Adapter).ProductId);
    }

    [Fact] public void SuccessfulResolutionKeepsVirtualizationPreflightAvailable() => Assert.True(ControllerVirtualizationPreflight.Evaluate(true, true, true, Resolve(Adapter).InstancePath.Length > 0 ? 1 : 0).Available);

    private static readonly HidHidePhysicalEndpoint Adapter = Endpoint(@"HID\VID_045E&PID_02EA&IG_00\ADAPTER", @"USB\VID_045E&PID_02EA\CONTAINER");
    private static HidHidePhysicalEndpoint Resolve(params HidHidePhysicalEndpoint[] endpoints) => HidHidePhysicalControllerResolver.Resolve(0x045E, 0x02E6, endpoints);
    private static HidHidePhysicalEndpoint Endpoint(string instance, string container = "")
    {
        Assert.True(HidHidePhysicalControllerResolver.TryReadVidPid(instance, container, out ushort vendor, out ushort product));
        return new(instance, container, vendor, product);
    }
}
