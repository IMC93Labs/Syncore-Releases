using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using SynCore.App;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ControllerPresenceRc7Tests
{
    [Theory]
    [InlineData(3,"Xbox Wireless Controller","BTHLEDEVICE")]
    [InlineData(1,"Xbox Wireless Controller","USB Wireless Adapter")]
    public void BothTransportsEnterOnCallbackWithoutAnyPoll(int family,string name,string path)
    {
        Assert.True(GameInputPhysicalPresence.IsPhysicalXbox(0x045E,family,name,path));
        var source=new FakePresence();var api=new EmptyWinMm();using var provider=Create(source,api);
        var enters=0;using var auto=new ControllerAutoModeCoordinator(()=>provider.IsPhysicalDevice,()=>false,()=>enters++,()=>{});
        provider.ConnectionChanged+=(_,connected)=>auto.HandleConnectionChanged(connected);
        source.Set(true);source.Set(true);
        Assert.True(provider.IsConnected);Assert.Equal(1,enters);Assert.Equal(0,api.PositionCalls);
        source.Set(false);source.Set(true);Assert.Equal(2,enters);
    }

    [Fact]
    public async Task IntroDoesNotRestartWhileItsPhysicalPatternIsActive()
    {
        var source=new FakePresence{HapticGate=new TaskCompletionSource()};source.Set(true);using var provider=Create(source);
        var first=provider.PlayConsoleStartupVibrationAsync();await provider.PlayConsoleStartupVibrationAsync();
        await provider.PlayConsoleFeedbackVibrationAsync(ConsoleHapticCue.Navigate,100);provider.StopConsoleVibration();
        Assert.Equal(1,source.Haptics);source.HapticGate.SetResult();await first;
        await provider.PlayConsoleStartupVibrationAsync();Assert.Equal(2,source.Haptics);
    }

    [Fact]
    public void AlreadyConnectedAndConnectionDuringInitializationAreReplayedOnce()
    {
        foreach(var initiallyConnected in new[]{false,true})
        {
            var source=new FakePresence();source.Set(initiallyConnected);using var provider=Create(source);
            var ready=false;var enters=0;using var auto=new ControllerAutoModeCoordinator(()=>ready&&provider.IsPhysicalDevice,()=>false,()=>enters++,()=>{});
            provider.ConnectionChanged+=(_,connected)=>auto.HandleConnectionChanged(connected);
            auto.HandleConnectionChanged(provider.IsConnected);source.Set(true);Assert.Equal(0,enters);
            ready=true;auto.HandleConnectionChanged(provider.IsConnected);auto.HandleConnectionChanged(provider.IsConnected);Assert.Equal(1,enters);
        }
    }

    [Fact]
    public async Task IntroUsesPhysicalTargetBeforeXInputBatteryOrWinMmGateAndDoesNotUseGameplayFeedback()
    {
        var source=new FakePresence();source.Set(true);using var provider=Create(source);
        await provider.PlayConsoleStartupVibrationAsync();Assert.Equal(1,source.Haptics);
        await provider.PlayConsoleFeedbackVibrationAsync(ConsoleHapticCue.Navigate,100);
        provider.StopConsoleVibration();Assert.Equal(1,source.Haptics);
        source.Set(false);await provider.PlayConsoleStartupVibrationAsync();Assert.Equal(1,source.Haptics);
    }

    [Fact]
    public void RepeatedReconnectsDoNotAccumulateSubscriptionsAndDisposeDetaches()
    {
        var source=new FakePresence();var provider=Create(source);var notifications=0;
        provider.ConnectionChanged+=(_,_)=>notifications++;
        for(var i=0;i<100;i++){source.Set(true);source.Set(true);source.Set(false);source.Set(false);}
        Assert.Equal(200,notifications);Assert.Equal(1,source.Subscribers);
        provider.Dispose();provider.Dispose();Assert.Equal(0,source.Subscribers);Assert.Equal(1,source.Disposals);
        source.Set(true);Assert.Equal(200,notifications);
    }

    [Fact]
    public async Task ReconnectCancelsEveryPendingExitWithoutAccumulatingTimers()
    {
        var cancellations=new List<Task>();var exits=0;
        Task Delay(TimeSpan _,CancellationToken ct){var task=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);ct.Register(()=>task.TrySetCanceled(ct));cancellations.Add(task.Task);return task.Task;}
        using var auto=new ControllerAutoModeCoordinator(()=>true,()=>true,()=>{},()=>exits++,Delay);
        for(var i=0;i<100;i++){auto.HandleConnectionChanged(false);auto.HandleConnectionChanged(false);auto.HandleConnectionChanged(true);}
        Assert.Equal(100,cancellations.Count);
        foreach(var task in cancellations)await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>task);
        Assert.Equal(0,exits);
    }

    [Theory]
    [InlineData(-1,"Xbox Controller","USB")]
    [InlineData(0,"Xbox Controller","USB")]
    [InlineData(2,"HIDMaestro Xbox Controller","USB")]
    [InlineData(2,"Xbox Controller","ROOT\\ViGEm")]
    public void VirtualAndAggregateDevicesCannotTriggerAutoEntry(int family,string name,string path)
        =>Assert.False(GameInputPhysicalPresence.IsPhysicalXbox(0x045E,family,name,path));

    [Fact]
    public void DeviceInfoLayoutMatchesInstalledGameInputV2Abi()
    {
        Assert.Equal(92,Marshal.OffsetOf<GameInputPhysicalPresence.DeviceInfoPrefix>("Family").ToInt32());
        Assert.Equal(128,Marshal.OffsetOf<GameInputPhysicalPresence.DeviceInfoPrefix>("DisplayName").ToInt32());
        Assert.Equal(136,Marshal.OffsetOf<GameInputPhysicalPresence.DeviceInfoPrefix>("PnpPath").ToInt32());
    }

    // Called by the suite's single WPF Application. Gates hold actual async entry/haptic work.
    internal static async Task VerifyWindowEntryAsync()
    {
        var window=new MainWindow(new MainViewModel(true),true);
        var source=new FakePresence{HapticGate=new(TaskCreationOptions.RunContinuationsAsynchronously)};source.Set(true);
        using var provider=Create(source);var shell=new GatedShell();
        Set("gamepad",provider);Set("consoleShell",shell);Set("consoleNavigation",new ConsoleNavigationService());Set("startupIntroRequiresController",true);
        try
        {
            Call("OpenConsoleShell");Call("OpenConsoleShell");Assert.Equal(1,shell.Initializations);Assert.True((bool)Get("consoleOpening")!);
            Call("StartConsoleStartupVibration");Call("StartConsoleStartupVibration");Assert.Equal(1,source.Haptics);
            source.Set(false);shell.Ready.SetResult();source.HapticGate.SetResult();
            await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            Assert.False((bool)Get("consoleOpening")!);Assert.Null(Get("consoleWindow"));Assert.Null(Get("startupVibrationCancellation"));
        }
        finally{shell.Ready.TrySetResult();source.HapticGate.TrySetResult();window.Close();}
        void Set(string name,object value)=>typeof(MainWindow).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(window,value);
        object? Get(string name)=>typeof(MainWindow).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(window);
        void Call(string name)=>typeof(MainWindow).GetMethod(name,BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(window,null);
    }

    private static WindowsGamepadInputProvider Create(FakePresence source,EmptyWinMm? api=null)
        =>new(new StopwatchGamepadClock(),new FixedXboxBluetoothPresenceProbe(XboxBluetoothPresence.Unavailable),api??new(),physicalPresence:source);
    private sealed class FakePresence:IPhysicalControllerPresence
    {
        public bool IsAvailable=>true;public bool IsConnected{get;private set;}public IReadOnlyList<ushort> ConnectedProductIds=>IsConnected?[0x0B20]:[];public int Haptics,Disposals;
        private EventHandler? changed;public int Subscribers=>changed?.GetInvocationList().Length??0;
        public TaskCompletionSource? HapticGate;
        public event EventHandler? Changed{add=>changed+=value;remove=>changed-=value;}
        public void Set(bool value){IsConnected=value;changed?.Invoke(this,EventArgs.Empty);}
        public Task PlayStartupHapticAsync(CancellationToken ct){Haptics++;return HapticGate?.Task.WaitAsync(ct)??Task.CompletedTask;}
        public void Dispose()=>Disposals++;
    }
    private sealed class EmptyWinMm:IWinMmGamepadApi
    {
        public int PositionCalls;public IReadOnlyList<WinMmHidDevice> EnumerateDevices()=>[];
        public uint ReadPosition(uint id,ref WinMmJoyInfoEx info){PositionCalls++;return 1;}
    }
    private sealed class GatedShell:IConsoleShellService
    {
        public event EventHandler? PreferencesChanged { add{} remove{} }
        public TaskCompletionSource Ready{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);public int Initializations;
        public ConsoleView View=>ConsoleView.Library;public Guid? SelectedGameId=>null;public ConsolePreferences Preferences{get;}=new();public IReadOnlyList<ConsoleNotification> Notifications=>[];
        public Task InitializeAsync(CancellationToken ct=default){Initializations++;return Ready.Task;}
        public Task EnterAsync(CancellationToken ct=default)=>Task.CompletedTask;public Task SelectGameAsync(Guid id,CancellationToken ct=default)=>Task.CompletedTask;
        public Task SavePreferencesAsync(CancellationToken ct=default)=>Task.CompletedTask;public Task ResetPreferencesAsync(CancellationToken ct=default)=>Task.CompletedTask;
        public void Open(ConsoleView view){}public void Back(){}public void Notify(string message,string kind="Info",Guid? gameId=null){}
    }
}
