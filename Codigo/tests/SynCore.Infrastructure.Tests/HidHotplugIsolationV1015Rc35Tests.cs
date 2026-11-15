using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class HidHotplugIsolationV1015Rc35Tests
{
    [Fact]
    public async Task RemovalClearsPublishedSnapshotBeforeAnyDeferredEnumeration()
    {
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var api=new FakeWinMmApi(Device(0));using var cache=new WinMmHidSnapshotCache(api,(_,ct)=>release.Task.WaitAsync(ct));
        Assert.Single(cache.Snapshot);cache.NotifyTopologyChanged(HidTopologyChangeKind.Removal);Assert.Empty(cache.Snapshot);Assert.Equal(1,api.EnumerationCalls);
        for(var index=0;index<500;index++)Assert.False(WindowsGamepadInputProvider.TryReadHid(cache.Snapshot,api,cache,out _,out _,out _,out _));
        Assert.Equal(0,api.PositionCalls);release.SetResult();await cache.WaitForIdleAsync(TimeSpan.FromSeconds(2));Assert.Equal(2,api.EnumerationCalls);
    }

    [Fact]
    public async Task ConcurrentHotplugAndPollingNeverEnumerateInlineOrPublishPartialSnapshot()
    {
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var api=new FakeWinMmApi(Device(0));using var cache=new WinMmHidSnapshotCache(api,(_,ct)=>release.Task.WaitAsync(ct));
        var polling=Task.Run(()=>{for(var index=0;index<2_000;index++)WindowsGamepadInputProvider.TryReadHid(cache.Snapshot,api,cache,out _,out _,out _,out _);});
        for(var index=0;index<100;index++)cache.NotifyTopologyChanged(index%2==0?HidTopologyChangeKind.Removal:HidTopologyChangeKind.Arrival);
        await polling;Assert.Equal(1,api.EnumerationCalls);release.SetResult();await cache.WaitForIdleAsync(TimeSpan.FromSeconds(2));Assert.Equal(2,api.EnumerationCalls);Assert.Equal(1,api.MaxConcurrentEnumerations);
    }

    [Fact]
    public void JoyGetDevCapsExistsOnlyInsideIsolatedProbeEntryPoint()
    {
        var source=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App","Services","GamepadInputProvider.cs"));var publicEnumeration=source[source.IndexOf("public IReadOnlyList<WinMmHidDevice> EnumerateDevices()",StringComparison.Ordinal)..source.IndexOf("internal static IReadOnlyList<WinMmHidDevice> EnumerateDevicesInProbeProcess()",StringComparison.Ordinal)];
        Assert.Contains("WinMmCapabilityProbe.RunIsolated",publicEnumeration);Assert.DoesNotContain("joyGetDevCaps",publicEnumeration);Assert.Contains("if(WinMmCapabilityProbe.IsHelper",File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App","App.xaml.cs")));
    }

    private static WinMmHidDevice Device(uint id)=>new(id,ConsoleControllerFamily.GenericHid,1,2,"Synthetic HID",12,2,0,ushort.MaxValue,0,ushort.MaxValue);
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory!.FullName;}
    private sealed class FakeWinMmApi(params WinMmHidDevice[] devices):IWinMmGamepadApi
    {
        private int enumerationCalls,positionCalls,activeEnumerations,maxConcurrent;
        public int EnumerationCalls=>Volatile.Read(ref enumerationCalls);public int PositionCalls=>Volatile.Read(ref positionCalls);public int MaxConcurrentEnumerations=>Volatile.Read(ref maxConcurrent);
        public IReadOnlyList<WinMmHidDevice> EnumerateDevices(){Interlocked.Increment(ref enumerationCalls);var active=Interlocked.Increment(ref activeEnumerations);Interlocked.Exchange(ref maxConcurrent,Math.Max(maxConcurrent,active));try{return devices.ToArray();}finally{Interlocked.Decrement(ref activeEnumerations);}}
        public uint ReadPosition(uint deviceId,ref WinMmJoyInfoEx info){Interlocked.Increment(ref positionCalls);info.Pov=0xFFFF;return 0;}
    }
}
