using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class HidHotplugCacheV1015Rc34Tests
{
    [Fact]
    public void OneThousandNormalPollsUseCachedCapabilitiesAndNeverReenumerate()
    {
        var api=new FakeWinMmApi(Device(0));using var cache=new WinMmHidSnapshotCache(api);
        for(var index=0;index<1000;index++)Assert.True(WindowsGamepadInputProvider.TryReadHid(cache.Snapshot,api,cache,out _,out _,out _,out _));
        Assert.Equal(1,api.EnumerationCalls);Assert.Equal(1000,api.PositionCalls);Assert.Equal(1,cache.RebuildCount);
    }

    [Fact]
    public async Task RepeatedHotplugSignalsAreDebouncedIntoOneSerializedRebuild()
    {
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var api=new FakeWinMmApi(Device(0));
        using var cache=new WinMmHidSnapshotCache(api,(_,ct)=>release.Task.WaitAsync(ct));
        for(var index=0;index<100;index++)cache.RequestRebuild("test-hotplug");
        release.SetResult();await cache.WaitForIdleAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(2,api.EnumerationCalls);Assert.Equal(1,api.MaxConcurrentEnumerations);Assert.Equal(2,cache.RebuildCount);
    }

    [Fact]
    public async Task UnpluggedPositionMarksSnapshotStaleAndSchedulesRebuildWithoutInlineEnumeration()
    {
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var api=new FakeWinMmApi(Device(2)){PositionResult=WindowsWinMmGamepadApi.JoyErrUnplugged};
        using var cache=new WinMmHidSnapshotCache(api,(_,ct)=>release.Task.WaitAsync(ct));
        Assert.False(WindowsGamepadInputProvider.TryReadHid(cache.Snapshot,api,cache,out _,out _,out _,out _));
        Assert.Empty(cache.Snapshot);Assert.Equal(1,api.EnumerationCalls);
        release.SetResult();await cache.WaitForIdleAsync(TimeSpan.FromSeconds(2));Assert.Equal(2,api.EnumerationCalls);
    }

    [Fact]
    public async Task EventsArrivingDuringRebuildProduceAtMostOneAdditionalSerializedRebuild()
    {
        var api=new FakeWinMmApi([Device(0)],2);using var cache=new WinMmHidSnapshotCache(api,(_,_)=>Task.CompletedTask);
        cache.RequestRebuild("first");await api.BlockedEnumerationEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        for(var index=0;index<100;index++)cache.RequestRebuild("during-rebuild");
        api.ReleaseBlockedEnumeration.SetResult();await cache.WaitForIdleAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(3,api.EnumerationCalls);Assert.Equal(1,api.MaxConcurrentEnumerations);
    }

    [Fact]
    public void MainWindowUsesPnpDeviceChangeOnlyToRequestDeferredRebuild()
    {
        var root=FindCodigo();var main=File.ReadAllText(Path.Combine(root,"src","SynCore.App","MainWindow.xaml.cs"));var provider=File.ReadAllText(Path.Combine(root,"src","SynCore.App","Services","GamepadInputProvider.cs"));
        Assert.Contains("WmDeviceChange=0x0219",main);Assert.Contains("hotplug.NotifyHidTopologyChanged(kind)",main);Assert.Contains("nativeWindowSource?.RemoveHook(NativeWindowProc)",main);
        var pollStart=provider.IndexOf("public void Poll()",provider.IndexOf("public sealed class WindowsGamepadInputProvider",StringComparison.Ordinal),StringComparison.Ordinal);var pollEnd=provider.IndexOf("public void Configure",pollStart,StringComparison.Ordinal);var poll=provider[pollStart..pollEnd];Assert.DoesNotContain("joyGetDevCaps",poll);Assert.DoesNotContain("EnumerateDevices",poll);Assert.Contains("hidDevices.Snapshot",poll);
    }

    private static WinMmHidDevice Device(uint id)
    {
        return new(id,ConsoleControllerFamily.GenericHid,1,2,"Synthetic HID",12,2,0,ushort.MaxValue,0,ushort.MaxValue);
    }
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory!.FullName;}

    private sealed class FakeWinMmApi:IWinMmGamepadApi
    {
        private readonly WinMmHidDevice[] devices;private readonly int blockEnumerationCall;private int activeEnumerations,enumerationCalls;
        public FakeWinMmApi(params WinMmHidDevice[] devices):this(devices,0){}
        public FakeWinMmApi(WinMmHidDevice[] devices,int blockEnumerationCall){this.devices=devices;this.blockEnumerationCall=blockEnumerationCall;}
        public int EnumerationCalls=>Volatile.Read(ref enumerationCalls);
        public int PositionCalls { get; private set; }
        public int MaxConcurrentEnumerations { get; private set; }
        public uint PositionResult { get; set; }
        public TaskCompletionSource BlockedEnumerationEntered { get; }=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseBlockedEnumeration { get; }=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IReadOnlyList<WinMmHidDevice> EnumerateDevices()
        {
            var call=Interlocked.Increment(ref enumerationCalls);var active=Interlocked.Increment(ref activeEnumerations);MaxConcurrentEnumerations=Math.Max(MaxConcurrentEnumerations,active);try{if(call==blockEnumerationCall){BlockedEnumerationEntered.TrySetResult();ReleaseBlockedEnumeration.Task.GetAwaiter().GetResult();}return devices.ToArray();}finally{Interlocked.Decrement(ref activeEnumerations);}
        }
        public uint ReadPosition(uint deviceId,ref WinMmJoyInfoEx info){PositionCalls++;info.Pov=0xFFFF;return PositionResult;}
    }
}
