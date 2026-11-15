using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace SynCore.App.Services;

internal interface IConsoleFilePagingState { int FileBrowserPageDirection {get;} }

internal interface IArcadeDirectionalState { double ArcadeHorizontalAxis { get; } }

public interface IGamepadInputProvider
{
    bool IsConnected { get; }
    bool IsPhysicalDevice { get; }
    ConsoleControllerFamily ControllerFamily { get; }
    int? BatteryPercent { get; }
    event EventHandler<bool>? ConnectionChanged;
    event EventHandler<ConsoleControllerFamily>? ControllerFamilyChanged;
    event EventHandler<int?>? BatteryChanged;
    event EventHandler<ConsoleAction>? ActionPressed;
    void Poll();
    void Configure(int deadZonePercent,string repeatSpeed);
    Task<bool> TryPowerOffAsync(CancellationToken ct=default);
}

public interface IConsoleStartupVibrationProvider
{
    Task PlayConsoleStartupVibrationAsync(CancellationToken ct=default);
}

public enum ConsoleHapticCue { Navigate,Confirm,Back,Success,WarningError }

public interface IConsoleFeedbackVibrationProvider
{
    Task PlayConsoleFeedbackVibrationAsync(ConsoleHapticCue cue,int intensity,CancellationToken ct=default);
    void StopConsoleVibration();
}

internal interface IHidHotplugAwareGamepadInputProvider
{
    void NotifyHidTopologyChanged(HidTopologyChangeKind change);
}

internal enum HidTopologyChangeKind { Unknown,Arrival,Removal }

internal sealed class XInputStartupVibrationPattern
{
    internal static readonly TimeSpan FirstPulse=TimeSpan.FromMilliseconds(400),Pause=TimeSpan.FromMilliseconds(60),SecondPulse=TimeSpan.FromMilliseconds(850);
    internal static readonly TimeSpan CommandRetry=TimeSpan.FromMilliseconds(25);
    internal const int MaxCommandAttempts=9;
    private const uint ErrorDeviceNotConnected=1167;
    internal static readonly ushort FirstLeft=MotorSpeed(55),FirstRight=MotorSpeed(20),SecondLeft=MotorSpeed(70),SecondRight=MotorSpeed(30);
    private readonly Func<uint,ushort,ushort,uint> setState;
    private readonly Func<TimeSpan,CancellationToken,bool> wait;
    internal XInputStartupVibrationPattern(Func<uint,ushort,ushort,uint> setState,Func<TimeSpan,CancellationToken,bool>? wait=null){this.setState=setState;this.wait=wait??WaitPrecisely;}
    internal Task PlayAsync(uint userIndex,CancellationToken ct)=>Task.Factory.StartNew(()=>Play(userIndex,ct),CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
    private void Play(uint userIndex,CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();if(!Apply(userIndex,FirstLeft,FirstRight,ct)||wait(FirstPulse,ct))return;
            if(!Apply(userIndex,0,0,ct)||wait(Pause,ct))return;
            if(!Apply(userIndex,SecondLeft,SecondRight,ct)||wait(SecondPulse,ct))return;
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        finally{setState(userIndex,0,0);}
    }
    private bool Apply(uint userIndex,ushort left,ushort right,CancellationToken ct)
    {
        for(var attempt=1;attempt<=MaxCommandAttempts;attempt++)
        {
            ct.ThrowIfCancellationRequested();var result=setState(userIndex,left,right);if(result==0)return true;
            if(result!=ErrorDeviceNotConnected||attempt==MaxCommandAttempts)return false;
            if(wait(CommandRetry,ct))return false;
        }
        return false;
    }
    private static bool WaitPrecisely(TimeSpan duration,CancellationToken ct)=>ct.WaitHandle.WaitOne(duration);
    private static ushort MotorSpeed(int percent)=>(ushort)Math.Round(ushort.MaxValue*percent/100d,MidpointRounding.AwayFromZero);
}

internal sealed class XInputFeedbackVibrationPattern
{
    private readonly Func<uint,ushort,ushort,uint> setState;
    private readonly Func<TimeSpan,CancellationToken,bool> wait;
    internal XInputFeedbackVibrationPattern(Func<uint,ushort,ushort,uint> setState,Func<TimeSpan,CancellationToken,bool>? wait=null){this.setState=setState;this.wait=wait??((duration,ct)=>ct.WaitHandle.WaitOne(duration));}
    internal Task PlayAsync(uint userIndex,ConsoleHapticCue cue,int intensity,CancellationToken ct)=>Task.Factory.StartNew(()=>Play(userIndex,cue,intensity,ct),CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default);
    private void Play(uint userIndex,ConsoleHapticCue cue,int intensity,CancellationToken ct)
    {
        try
        {
            foreach(var pulse in Profile(cue))
            {
                ct.ThrowIfCancellationRequested();setState(userIndex,Scale(pulse.Left,intensity),Scale(pulse.Right,intensity));if(wait(pulse.Duration,ct))return;
                setState(userIndex,0,0);if(pulse.Pause>TimeSpan.Zero&&wait(pulse.Pause,ct))return;
            }
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){}
        finally{setState(userIndex,0,0);}
    }
    internal static IReadOnlyList<(int Left,int Right,TimeSpan Duration,TimeSpan Pause)> Profile(ConsoleHapticCue cue)=>cue switch
    {
        ConsoleHapticCue.Navigate=>[(28,18,TimeSpan.FromMilliseconds(38),TimeSpan.Zero)],
        ConsoleHapticCue.Confirm=>[(52,32,TimeSpan.FromMilliseconds(58),TimeSpan.Zero)],
        ConsoleHapticCue.Back=>[(38,22,TimeSpan.FromMilliseconds(48),TimeSpan.Zero)],
        ConsoleHapticCue.Success=>[(42,25,TimeSpan.FromMilliseconds(45),TimeSpan.FromMilliseconds(32)),(58,35,TimeSpan.FromMilliseconds(68),TimeSpan.Zero)],
        _=>[(68,28,TimeSpan.FromMilliseconds(55),TimeSpan.FromMilliseconds(40)),(36,65,TimeSpan.FromMilliseconds(62),TimeSpan.Zero)]
    };
    private static ushort Scale(int percent,int intensity)=>(ushort)Math.Round(ushort.MaxValue*Math.Clamp(Math.Clamp(percent,0,100)*Math.Clamp(intensity,0,200)/10000d,0,1),MidpointRounding.AwayFromZero);
}

internal interface IMonotonicGamepadClock { TimeSpan Now { get; } }
internal sealed class StopwatchGamepadClock : IMonotonicGamepadClock
{
    private readonly Stopwatch stopwatch=Stopwatch.StartNew();
    public TimeSpan Now=>stopwatch.Elapsed;
}

internal readonly record struct GamepadReading(ushort Buttons,short LeftX,short LeftY,int Pov=-1);

internal sealed class ControllerPresenceGate
{
    internal const int XInputNeutralSamples=2,HidNeutralSamples=6,NeutralAxisLimit=9000;
    private string? candidate;private int neutralSamples;private bool armed;
    public bool Observe(string key,GamepadReading reading,bool hid)
    {
        if(!string.Equals(candidate,key,StringComparison.Ordinal)){candidate=key;neutralSamples=0;armed=false;}
        if(!armed)
        {
            if(!IsNeutral(reading)){neutralSamples=0;return false;}
            neutralSamples++;armed=neutralSamples>=(hid?HidNeutralSamples:XInputNeutralSamples);
            if(armed&&!hid)return true;
            return false;
        }
        if(IsNeutral(reading))return false;
        return reading.Buttons!=0||reading.Pov>=0;
    }
    public void Reset(){candidate=null;neutralSamples=0;armed=false;}
    internal static bool IsNeutral(GamepadReading value)=>value.Buttons==0&&value.Pov<0&&Math.Abs((int)value.LeftX)<=NeutralAxisLimit&&Math.Abs((int)value.LeftY)<=NeutralAxisLimit;
}

internal sealed class GamepadStateProcessor
{
    internal const ushort DPadUp=0x0001,DPadDown=0x0002,DPadLeft=0x0004,DPadRight=0x0008;
    internal const ushort XInputGamepadStart=0x0010,XInputGamepadBack=0x0020;
    private const ushort PerformanceOverlayMask=XInputGamepadStart|XInputGamepadBack;
    internal static readonly TimeSpan PerformanceOverlayChordWindow=TimeSpan.FromMilliseconds(300);
    private readonly IMonotonicGamepadClock clock;
    private ushort previousButtons;
    private ushort overlaySequenceButtons;
    private bool overlayChordArmed=true;
    private TimeSpan overlaySequenceStarted;
    private ConsoleAction direction;
    private bool directionFromStick;
    private TimeSpan nextRepeat;
    private int activationThreshold=16000,releaseThreshold=12000;
    private TimeSpan initialRepeat=TimeSpan.FromMilliseconds(240),repeatInterval=TimeSpan.FromMilliseconds(50);

    public GamepadStateProcessor(IMonotonicGamepadClock clock)=>this.clock=clock;

    public IReadOnlyList<ConsoleAction> Process(GamepadReading reading)
    {
        var actions=new List<ConsoleAction>(2);
        var overlayChord=(reading.Buttons&PerformanceOverlayMask)==PerformanceOverlayMask;var overlayAction=TryAddPerformanceOverlayAction(reading.Buttons,actions);
        foreach(var binding in ConsoleInputBindings.CommandBindings)if(binding.XInputMask!=0&&(!(overlayChord||overlayAction)||binding.Action is not (ConsoleAction.Menu or ConsoleAction.Search)))AddButton(actions,reading.Buttons,binding.XInputMask,binding.Action);
        var resolved=ResolveDirection(reading);ProcessDirection(resolved.Action,resolved.FromStick,actions);
        previousButtons=reading.Buttons;
        return actions;
    }

    public void Reset(){previousButtons=0;overlaySequenceButtons=0;overlayChordArmed=true;overlaySequenceStarted=TimeSpan.Zero;direction=ConsoleAction.None;directionFromStick=false;nextRepeat=TimeSpan.Zero;}

    public void Configure(int deadZonePercent,string repeatSpeed)
    {
        activationThreshold=(int)(short.MaxValue*Math.Clamp(deadZonePercent,5,50)/100d);
        releaseThreshold=Math.Max(1,(int)(activationThreshold*.72));
        (initialRepeat,repeatInterval)=repeatSpeed switch
        {
            "Lenta"=>(TimeSpan.FromMilliseconds(330),TimeSpan.FromMilliseconds(90)),
            "Rápida"=>(TimeSpan.FromMilliseconds(180),TimeSpan.FromMilliseconds(35)),
            _=>(TimeSpan.FromMilliseconds(240),TimeSpan.FromMilliseconds(50))
        };
    }

    private void AddButton(List<ConsoleAction> actions,ushort buttons,ushort mask,ConsoleAction action)
    {if((buttons&mask)!=0&&(previousButtons&mask)==0)actions.Add(action);}

    private bool TryAddPerformanceOverlayAction(ushort buttons,List<ConsoleAction> actions)
    {
        var current=(ushort)(buttons&PerformanceOverlayMask);var previous=(ushort)(previousButtons&PerformanceOverlayMask);var now=clock.Now;
        if(current==0){overlayChordArmed=true;overlaySequenceButtons=0;return false;}
        if(!overlayChordArmed)return false;
        var pressed=(ushort)(current&~previous);if(pressed==0)return false;
        if(overlaySequenceButtons==0||now-overlaySequenceStarted>PerformanceOverlayChordWindow){overlaySequenceButtons=pressed;overlaySequenceStarted=now;}
        else overlaySequenceButtons|=pressed;
        if(overlaySequenceButtons!=PerformanceOverlayMask)return false;
        actions.Add(ConsoleAction.PerformanceOverlay);overlayChordArmed=false;return true;
    }

    private void ProcessDirection(ConsoleAction next,bool fromStick,List<ConsoleAction> actions)
    {
        var now=clock.Now;
        if(next!=direction)
        {
            direction=next;directionFromStick=fromStick;
            if(next!=ConsoleAction.None){actions.Add(next);nextRepeat=now+initialRepeat;}
            return;
        }
        directionFromStick=fromStick;
        if(next!=ConsoleAction.None&&now>=nextRepeat){actions.Add(next);nextRepeat=now+repeatInterval;}
    }

    private (ConsoleAction Action,bool FromStick) ResolveDirection(GamepadReading reading)
    {
        var digital=ResolveDigital(reading.Buttons,reading.Pov);
        if(digital!=ConsoleAction.None)return(digital,false);
        var x=Math.Abs((int)reading.LeftX);var y=Math.Abs((int)reading.LeftY);
        var xLimit=directionFromStick&&direction is ConsoleAction.Left or ConsoleAction.Right?releaseThreshold:activationThreshold;
        var yLimit=directionFromStick&&direction is ConsoleAction.Up or ConsoleAction.Down?releaseThreshold:activationThreshold;
        var horizontal=x>=xLimit;var vertical=y>=yLimit;
        if(!horizontal&&!vertical)return(ConsoleAction.None,false);
        if(horizontal&&vertical)
        {
            if(directionFromStick&&direction is ConsoleAction.Left or ConsoleAction.Right&&x*10>=y*9)return(reading.LeftX<0?ConsoleAction.Left:ConsoleAction.Right,true);
            if(directionFromStick&&direction is ConsoleAction.Up or ConsoleAction.Down&&y*10>=x*9)return(reading.LeftY<0?ConsoleAction.Down:ConsoleAction.Up,true);
            if(x>y)return(reading.LeftX<0?ConsoleAction.Left:ConsoleAction.Right,true);
        }
        return(vertical?(reading.LeftY<0?ConsoleAction.Down:ConsoleAction.Up):(reading.LeftX<0?ConsoleAction.Left:ConsoleAction.Right),true);
    }

    private ConsoleAction ResolveDigital(ushort buttons,int pov)
    {
        var up=(buttons&DPadUp)!=0||pov is >=31500 and <=35999||pov is >=0 and <=4500;
        var right=(buttons&DPadRight)!=0||pov is >=4500 and <=13500;
        var down=(buttons&DPadDown)!=0||pov is >=13500 and <=22500;
        var left=(buttons&DPadLeft)!=0||pov is >=22500 and <=31500;
        if(direction==ConsoleAction.Up&&up)return direction;if(direction==ConsoleAction.Down&&down)return direction;
        if(direction==ConsoleAction.Left&&left)return direction;if(direction==ConsoleAction.Right&&right)return direction;
        if(up!=down)return up?ConsoleAction.Up:ConsoleAction.Down;
        if(left!=right)return left?ConsoleAction.Left:ConsoleAction.Right;
        return ConsoleAction.None;
    }
}

public sealed class WindowsGamepadInputProvider : IGamepadInputProvider,IConsoleStartupVibrationProvider,IConsoleFeedbackVibrationProvider,IHidHotplugAwareGamepadInputProvider,IControllerPowerLifecycleTarget,IArcadeDirectionalState,IConsoleFilePagingState,IDisposable
{
    private readonly IMonotonicGamepadClock clock;
    private readonly GamepadStateProcessor processor;
    private int arcadeHorizontal;
    double IArcadeDirectionalState.ArcadeHorizontalAxis=>connected?System.Threading.Volatile.Read(ref arcadeHorizontal)/32767d:0;
    private readonly IXboxBluetoothPresenceProbe xboxBluetoothPresence;
    private readonly IWinMmGamepadApi winMm;
    private readonly WinMmHidSnapshotCache hidDevices;
    private readonly ControllerPresenceGate presence=new();
    private uint activeController;private string? activeCandidate;
    private TimeSpan nextBatteryRead;
    private bool connected;
    private readonly IPhysicalControllerPresence? physicalPresence;
    private readonly object connectionGate=new();
    private bool logicalConnected,legacyXbox,disposed;
    private uint? pendingXInputCandidate;private TimeSpan pendingXInputCandidateAt;private bool batteryConfirmedLogged,physicalConfirmationLogged;
    private string xinputProbeState="unavailable";
    private bool winmmFallbackActive;
    private uint? lastWinmmDevice;
    private ConsoleControllerFamily controllerFamily=ConsoleControllerFamily.XboxXInput;
    private int browserPageDirection;
    int IConsoleFilePagingState.FileBrowserPageDirection=>System.Threading.Volatile.Read(ref browserPageDirection);
    public bool IsConnected{get{lock(connectionGate)return logicalConnected;}}
    public bool IsPhysicalDevice=>IsConnected;
    public ConsoleControllerFamily ControllerFamily=>controllerFamily;
    public int? BatteryPercent { get; private set; }
    public event EventHandler<bool>? ConnectionChanged;
    public event EventHandler<ConsoleControllerFamily>? ControllerFamilyChanged;
    public event EventHandler<int?>? BatteryChanged;
    public event EventHandler<ConsoleAction>? ActionPressed;

    public WindowsGamepadInputProvider():this(new StopwatchGamepadClock(),new WindowsXboxBluetoothPresenceProbe(),new WindowsWinMmGamepadApi(),physicalPresence:new GameInputPhysicalPresence()){}
    internal WindowsGamepadInputProvider(IMonotonicGamepadClock clock):this(clock,new FixedXboxBluetoothPresenceProbe(XboxBluetoothPresence.Unavailable),new WindowsWinMmGamepadApi()){}
    internal WindowsGamepadInputProvider(IMonotonicGamepadClock clock,IXboxBluetoothPresenceProbe xboxBluetoothPresence):this(clock,xboxBluetoothPresence,new WindowsWinMmGamepadApi()){}
    internal WindowsGamepadInputProvider(IMonotonicGamepadClock clock,IXboxBluetoothPresenceProbe xboxBluetoothPresence,IWinMmGamepadApi winMm,Func<TimeSpan,CancellationToken,Task>? rebuildDelay=null,IPhysicalControllerPresence? physicalPresence=null)
    {
        this.clock=clock;this.xboxBluetoothPresence=xboxBluetoothPresence;this.winMm=winMm;processor=new(clock);hidDevices=new(winMm,rebuildDelay);
        this.physicalPresence=physicalPresence;
        if(physicalPresence is not null){physicalPresence.Changed+=PhysicalPresenceChanged;PublishConnection();}
    }
    private void PhysicalPresenceChanged(object? sender,EventArgs e)=>PublishConnection();
    private void PublishConnection()
    {
        lock(connectionGate)
        {
            if(disposed)return;
            var next=physicalPresence?.IsConnected==true||(connected&&(!legacyXbox||physicalPresence?.IsAvailable!=true));
            if(next==logicalConnected)return;
            logicalConnected=next;
            ControllerRuntimeDiagnostics.Write("Presence",$"logical detected; connected={next}; source={(physicalPresence?.IsAvailable==true?"GameInput":"fallback")}");
            ConnectionChanged?.Invoke(this,next);
        }
    }

    public void Poll()
    {
        XInputState state=default;var xinput=false;
        try
        {
            if(connected&&XInputGetState(activeController,out state)==0)xinput=true;
            else for(uint index=0;index<4&&!xinput;index++)if(XInputGetState(index,out state)==0){xinput=true;activeController=index;}
        }
        catch(DllNotFoundException){}
        catch(EntryPointNotFoundException){}
        GamepadReading reading=default;var detected=ConsoleControllerFamily.Unknown;var candidate="";var hid=false;
        TrackXInputStateCandidate(xinput,activeController);XInputCapabilities xinputCapabilities=default;XInputBattery xinputBattery=default;uint xinputBatteryResult=uint.MaxValue;var xinputCandidate=xinput&&TryReadXInputCandidate(activeController,out xinputCapabilities,out xinputBatteryResult,out xinputBattery);if(xinputCandidate)TrackXInputCandidate(activeController,xinputBattery);var physicalByBattery=xinputCandidate&&IsPhysicalXInputPresence(0,xinputCapabilities.Type,xinputBatteryResult,xinputBattery.Type);var physicalByGameInputBluetooth=xinputCandidate&&AllowsGameInputBluetoothXInputConfirmation(xinputCapabilities.Type,physicalPresence?.IsConnected==true,physicalPresence?.ConnectedProductIds??[]);var physicalByAep=false;if(xinputCandidate&&!physicalByBattery&&!physicalByGameInputBluetooth&&xinputBatteryResult==0&&xinputBattery.Type==0){xboxBluetoothPresence.RefreshIfNeeded();physicalByAep=AllowsEarlyBluetoothXInputConfirmation(xinputCapabilities.Type,xboxBluetoothPresence.Current);}var xinputUsable=physicalByBattery||physicalByGameInputBluetooth||physicalByAep;if(xinputUsable&&!physicalConfirmationLogged){physicalConfirmationLogged=true;ControllerRuntimeDiagnostics.Write("NativeProbe",$"XInput physical confirmed; slot={activeController}; source={(physicalByGameInputBluetooth?"GameInput-Bluetooth":physicalByAep?"AEP":"battery")}; candidateToPhysicalMs={(clock.Now-pendingXInputCandidateAt).TotalMilliseconds:0}");}
        var hidProbe="not-checked";uint? hidDeviceId=null;
        if(xinputUsable){reading=new(state.Gamepad.Buttons,state.Gamepad.ThumbLX,state.Gamepad.ThumbLY);detected=ConsoleControllerFamily.XboxXInput;candidate="xinput:"+activeController;}
        else if(TryReadHid(hidDevices.Snapshot,winMm,hidDevices,out reading,out var hidFamily,out var hidId,out hidProbe)){detected=hidFamily;candidate="winmm:"+hidId;hid=true;hidDeviceId=hidId;}
        System.Threading.Volatile.Write(ref browserPageDirection,xinputUsable?(state.Gamepad.RightTrigger>100?1:0)-(state.Gamepad.LeftTrigger>100?1:0):0);
        RecordNativeProbeTransition(xinput,xinputUsable,xinputCapabilities,xinputBatteryResult,hid,hidDeviceId,hidProbe);
        legacyXbox=detected==ConsoleControllerFamily.XboxXInput||(hidDeviceId.HasValue&&hidDevices.Snapshot.Any(device=>device.Id==hidDeviceId.Value&&device.Mid==0x045E));
        var available=detected!=ConsoleControllerFamily.Unknown;
        if(!available){presence.Reset();activeCandidate=null;if(connected){connected=false;ControllerRuntimeDiagnostics.Write("Controller","ControllerDisconnected; reason=no-usable-controller-backend");PublishConnection();}SetFamily(ConsoleControllerFamily.Unknown);processor.Reset();SetBattery(null);return;}
        if(connected&&!string.Equals(candidate,activeCandidate,StringComparison.Ordinal)){connected=false;activeCandidate=null;presence.Reset();processor.Reset();SetBattery(null);PublishConnection();}
        if(!connected)
        {
            System.Threading.Volatile.Write(ref arcadeHorizontal,0);
            if(!presence.Observe(candidate,reading,hid)){processor.Reset();SetBattery(null);return;}
            connected=true;activeCandidate=candidate;processor.Reset();SetFamily(detected);var elapsed=pendingXInputCandidate==activeController?(clock.Now-pendingXInputCandidateAt).TotalMilliseconds:0;ControllerRuntimeDiagnostics.Write("Controller",$"ControllerConnected; backend={candidate.Split(':')[0]}; candidate={candidate}; family={detected}; reason=usable-backend-plus-presence-gate; candidateToConnectedMs={elapsed:0}");PublishConnection();return;
        }
        SetFamily(detected);
        System.Threading.Volatile.Write(ref arcadeHorizontal,ReadArcadeHorizontal(reading));
        if(!xinput){SetBattery(null);foreach(var action in processor.Process(reading))ActionPressed?.Invoke(this,action);return;}
        if(clock.Now>=nextBatteryRead){SetBattery(ReadBattery(activeController));nextBatteryRead=clock.Now+TimeSpan.FromSeconds(2);}
        foreach(var action in processor.Process(reading))ActionPressed?.Invoke(this,action);
    }

    internal static int ReadArcadeHorizontal(GamepadReading reading)
    {
        // WinMM Bluetooth d-pads can arrive as POV rather than XInput button bits.
        var left=(reading.Buttons&GamepadStateProcessor.DPadLeft)!=0||reading.Pov is >=22500 and <=31500;
        var right=(reading.Buttons&GamepadStateProcessor.DPadRight)!=0||reading.Pov is >=4500 and <=13500;
        if(left!=right)return left?-32767:32767;
        return Math.Abs((int)reading.LeftX)<9000?0:reading.LeftX;
    }
    public void Configure(int deadZonePercent,string repeatSpeed)=>processor.Configure(deadZonePercent,repeatSpeed);
    void IHidHotplugAwareGamepadInputProvider.NotifyHidTopologyChanged(HidTopologyChangeKind change)=>hidDevices.NotifyTopologyChanged(change);
    void IControllerPowerLifecycleTarget.PrepareForSystemSuspend(){StopConsoleVibration();hidDevices.InvalidateForSuspend();}
    void IControllerPowerLifecycleTarget.RevalidateAfterSystemResume()=>hidDevices.ResumeAfterSuspend();
    public void Dispose(){lock(connectionGate){if(disposed)return;disposed=true;}if(physicalPresence is not null){physicalPresence.Changed-=PhysicalPresenceChanged;physicalPresence.Dispose();}hidDevices.Dispose();}
    public Task<bool> TryPowerOffAsync(CancellationToken ct=default)=>Task.FromResult(false);
    private int startupHapticActive;
    public async Task PlayConsoleStartupVibrationAsync(CancellationToken ct=default)
    {
        if(Interlocked.CompareExchange(ref startupHapticActive,1,0)!=0)return;
        try
        {
        if(physicalPresence?.IsConnected==true){await physicalPresence.PlayStartupHapticAsync(ct).ConfigureAwait(false);return;}
        if(physicalPresence?.IsAvailable==true)return;
        if(!connected||controllerFamily!=ConsoleControllerFamily.XboxXInput||!string.Equals(activeCandidate,"xinput:"+activeController,StringComparison.Ordinal))return;
        var slot=activeController;await new XInputStartupVibrationPattern(SetVibration).PlayAsync(slot,ct).ConfigureAwait(false);
        }
        finally{Volatile.Write(ref startupHapticActive,0);}
    }
    public Task PlayConsoleFeedbackVibrationAsync(ConsoleHapticCue cue,int intensity,CancellationToken ct=default)
    {
        if(Volatile.Read(ref startupHapticActive)!=0||!connected||controllerFamily!=ConsoleControllerFamily.XboxXInput||!string.Equals(activeCandidate,"xinput:"+activeController,StringComparison.Ordinal)||intensity<=0)return Task.CompletedTask;
        var slot=activeController;return new XInputFeedbackVibrationPattern(SetUiVibration).PlayAsync(slot,cue,intensity,ct);
    }
    public void StopConsoleVibration()
    {
        if(Volatile.Read(ref startupHapticActive)!=0)return;
        if(controllerFamily==ConsoleControllerFamily.XboxXInput&&string.Equals(activeCandidate,"xinput:"+activeController,StringComparison.Ordinal))SetUiVibration(activeController,0,0);
    }
    private static uint SetVibration(uint userIndex,ushort left,ushort right)=>SetVibrationCore(userIndex,left,right,true);
    private uint SetUiVibration(uint userIndex,ushort left,ushort right)=>Volatile.Read(ref startupHapticActive)!=0?0:SetVibrationCore(userIndex,left,right,false);
    private static uint SetVibrationCore(uint userIndex,ushort left,ushort right,bool diagnostic)
    {
        try{var vibration=new XInputVibration{LeftMotorSpeed=left,RightMotorSpeed=right};var result=XInputSetState(userIndex,ref vibration);if(diagnostic)ControllerRuntimeDiagnostics.Write("Haptics",$"XInputSetState; slot={userIndex}; left={left}; right={right}; result={result}");return result;}
        catch(DllNotFoundException){return uint.MaxValue;}catch(EntryPointNotFoundException){return uint.MaxValue;}
    }
    private void SetBattery(int? value){if(value==BatteryPercent)return;BatteryPercent=value;BatteryChanged?.Invoke(this,value);}
    private void SetFamily(ConsoleControllerFamily value){if(controllerFamily==value)return;controllerFamily=value;ControllerFamilyChanged?.Invoke(this,value);}

    internal static bool TryReadHid(IReadOnlyList<WinMmHidDevice> snapshot,IWinMmGamepadApi api,WinMmHidSnapshotCache cache,out GamepadReading reading,out ConsoleControllerFamily family,out uint deviceId,out string probe)
    {
        reading=default;family=ConsoleControllerFamily.Unknown;deviceId=uint.MaxValue;var details=new List<string>();foreach(var device in snapshot)
        {
            var info=new WinMmJoyInfoEx{Size=(uint)Marshal.SizeOf<WinMmJoyInfoEx>(),Flags=0x000000FF};var position=api.ReadPosition(device.Id,ref info);details.Add($"slot={device.Id}:position={position};cachedCaps=True;vid=0x{device.Mid:X4};pid=0x{device.Pid:X4};name={device.ProductName};buttons={device.NumButtons};axes={device.NumAxes};usable={position==0}");if(position!=0){if(position is WindowsWinMmGamepadApi.MmSysErrBadDeviceId or WindowsWinMmGamepadApi.JoyErrUnplugged)cache.MarkStale(device.Id,position);continue;}family=device.Family;var x=NormalizeAxis(info.X,device.XMin,device.XMax,false);var y=NormalizeAxis(info.Y,device.YMin,device.YMax,true);reading=new(ControllerProfiles.MapButtons(info.Buttons,family),x,y,info.Pov==0xFFFF?-1:(int)info.Pov);deviceId=device.Id;probe=string.Join(" | ",details);return true;
        }probe=details.Count==0?"no-winmm-slots":string.Join(" | ",details);return false;
    }
    internal static bool ShouldPollWinMmPosition(uint capabilitiesResult,string? name,uint buttons,uint axes,uint xMin,uint xMax,uint yMin,uint yMax)
        =>capabilitiesResult==0&&ControllerProfiles.IsUsableHidDevice(name,buttons,axes,xMin,xMax,yMin,yMax);
    private static bool TryReadXInputCandidate(uint index,out XInputCapabilities capabilities,out uint batteryResult,out XInputBattery battery)
    {
        capabilities=default;battery=default;batteryResult=uint.MaxValue;
        try
        {
            var capabilitiesResult=XInputGetCapabilities(index,0,out capabilities);
            batteryResult=XInputGetBatteryInformation(index,0,out battery);
            return capabilitiesResult==0&&capabilities.Type==1;
        }
        catch(DllNotFoundException){return false;}catch(EntryPointNotFoundException){return false;}
    }
    internal static bool IsPhysicalXInputPresence(uint capabilitiesResult,byte capabilitiesType,uint batteryResult,byte batteryType)
        =>capabilitiesResult==0&&capabilitiesType==1&&batteryResult==0&&batteryType!=0;
    internal static bool AllowsEarlyBluetoothXInputConfirmation(byte capabilitiesType,XboxBluetoothPresence presence)=>capabilitiesType==1&&presence==XboxBluetoothPresence.ConnectedUnique;
    internal static bool AllowsGameInputBluetoothXInputConfirmation(byte capabilitiesType,bool connected,IReadOnlyList<ushort> physicalProductIds)
        =>capabilitiesType==1&&connected&&physicalProductIds.Count==1&&physicalProductIds[0]==0x0B20;
    private void TrackXInputStateCandidate(bool succeeded,uint slot)
    {
        if(!succeeded){ResetXInputCandidate();return;}
        if(pendingXInputCandidate==slot)return;
        pendingXInputCandidate=slot;pendingXInputCandidateAt=clock.Now;batteryConfirmedLogged=false;physicalConfirmationLogged=false;
        ControllerRuntimeDiagnostics.Write("NativeProbe",$"XInputGetState first-success; slot={slot}");
    }
    private void TrackXInputCandidate(uint slot,XInputBattery battery)
    {
        if(pendingXInputCandidate!=slot)TrackXInputStateCandidate(true,slot);
        if(!batteryConfirmedLogged&&battery.Type!=0){batteryConfirmedLogged=true;ControllerRuntimeDiagnostics.Write("NativeProbe",$"XInput battery confirmed; slot={slot}; candidateToBatteryMs={(clock.Now-pendingXInputCandidateAt).TotalMilliseconds:0}");}
    }
    private void ResetXInputCandidate(){pendingXInputCandidate=null;batteryConfirmedLogged=false;physicalConfirmationLogged=false;}
    internal static NativeGamepadInteropLayout GetNativeInteropLayout()=>new(Marshal.SizeOf<XInputState>(),Marshal.SizeOf<XInputGamepad>(),Marshal.SizeOf<XInputCapabilities>(),Marshal.SizeOf<XInputBattery>(),Marshal.SizeOf<XInputVibration>(),Marshal.SizeOf<WinMmJoyInfoEx>(),Marshal.SizeOf<WinMmJoyCaps>());
    internal static bool IsJoyCapsBlittable()=>!System.Runtime.CompilerServices.RuntimeHelpers.IsReferenceOrContainsReferences<WinMmJoyCaps>();
    private void RecordNativeProbeTransition(bool xinputCandidate,bool xinputUsable,XInputCapabilities capabilities,uint batteryResult,bool hid,uint? hidId,string hidProbe)
    {
        var next=xinputUsable?"usable":xinputCandidate?"candidate":"unavailable";
        if(!string.Equals(next,xinputProbeState,StringComparison.Ordinal))
        {
            ControllerRuntimeDiagnostics.Write("NativeProbe",$"XInput {xinputProbeState}->{next}; slot={(xinputCandidate?activeController.ToString():"none")}; capabilitiesType={capabilities.Type}; batteryResult=0x{batteryResult:X8}");
            xinputProbeState=next;
        }
        var fallback=!xinputUsable;
        if(fallback!=winmmFallbackActive)
        {
            winmmFallbackActive=fallback;
            ControllerRuntimeDiagnostics.Write("NativeProbe",$"WinMM fallback {(fallback?"entered":"exited")}; reason=xinput-{next}");
            if(!fallback)lastWinmmDevice=null;
        }
        if(fallback&&hid&&lastWinmmDevice!=hidId)
        {
            ControllerRuntimeDiagnostics.Write("NativeProbe",$"WinMM new-device; joyGetPosEx/joyGetDevCaps completed; slot={hidId}; result={hidProbe}");
            lastWinmmDevice=hidId;
        }
        if(fallback&&!hid&&lastWinmmDevice.HasValue)
        {
            ControllerRuntimeDiagnostics.Write("NativeProbe",$"WinMM device-unavailable; previousSlot={lastWinmmDevice}; result={hidProbe}");
            lastWinmmDevice=null;
        }
    }
    private static short NormalizeAxis(uint value,uint minimum,uint maximum,bool invert){if(maximum<=minimum)return 0;var normalized=((long)value-minimum)*ushort.MaxValue/(maximum-minimum)-short.MaxValue;var result=(short)Math.Clamp(normalized,short.MinValue,short.MaxValue);return invert?(short)-Math.Clamp((int)result,short.MinValue+1,short.MaxValue):result;}

    [StructLayout(LayoutKind.Sequential)] private struct XInputState { public uint PacketNumber;public XInputGamepad Gamepad; }
    [StructLayout(LayoutKind.Sequential)] private struct XInputGamepad { public ushort Buttons;public byte LeftTrigger;public byte RightTrigger;public short ThumbLX;public short ThumbLY;public short ThumbRX;public short ThumbRY; }
    [StructLayout(LayoutKind.Sequential)] private struct XInputBattery { public byte Type;public byte Level; }
    [StructLayout(LayoutKind.Sequential)] private struct XInputCapabilities { public byte Type,SubType;public ushort Flags;public XInputGamepad Gamepad;public XInputVibration Vibration; }
    [StructLayout(LayoutKind.Sequential)] private struct XInputVibration { public ushort LeftMotorSpeed,RightMotorSpeed; }
    [DllImport("xinput1_4.dll",EntryPoint="XInputGetState")] private static extern uint XInputGetState(uint userIndex,out XInputState state);
    [DllImport("xinput1_4.dll",EntryPoint="XInputGetCapabilities")] private static extern uint XInputGetCapabilities(uint userIndex,uint flags,out XInputCapabilities capabilities);
    [DllImport("xinput1_4.dll",EntryPoint="XInputGetBatteryInformation")] private static extern uint XInputGetBatteryInformation(uint userIndex,byte deviceType,out XInputBattery battery);
    [DllImport("xinput1_4.dll",EntryPoint="XInputSetState")] private static extern uint XInputSetState(uint userIndex,ref XInputVibration vibration);
    private static int? ReadBattery(uint index){try{if(XInputGetBatteryInformation(index,0,out var battery)!=0||battery.Type is 0 or 1)return null;return battery.Level switch{0=>0,1=>33,2=>67,3=>100,_=>null};}catch(DllNotFoundException){return null;}catch(EntryPointNotFoundException){return null;}}
}

internal interface IWinMmGamepadApi
{
    IReadOnlyList<WinMmHidDevice> EnumerateDevices();
    uint ReadPosition(uint deviceId,ref WinMmJoyInfoEx info);
}

internal sealed class WindowsWinMmGamepadApi : IWinMmGamepadApi
{
    internal const uint MmSysErrBadDeviceId=2,JoyErrUnplugged=167;
    public IReadOnlyList<WinMmHidDevice> EnumerateDevices()=>WinMmCapabilityProbe.RunIsolated();
    internal static IReadOnlyList<WinMmHidDevice> EnumerateDevicesInProbeProcess()
    {
        var devices=new List<WinMmHidDevice>();
        for(uint id=0;id<joyGetNumDevs();id++)
        {
            var caps=new WinMmJoyCaps();var result=joyGetDevCaps((nuint)id,ref caps,(uint)Marshal.SizeOf<WinMmJoyCaps>());
            if(!WindowsGamepadInputProvider.ShouldPollWinMmPosition(result,caps.ProductName,caps.NumButtons,caps.NumAxes,caps.XMin,caps.XMax,caps.YMin,caps.YMax))continue;
            devices.Add(new(id,ControllerProfiles.Detect(caps.ProductName),caps.Mid,caps.Pid,caps.ProductName,caps.NumButtons,caps.NumAxes,caps.XMin,caps.XMax,caps.YMin,caps.YMax));
        }
        return devices;
    }
    public uint ReadPosition(uint deviceId,ref WinMmJoyInfoEx info)=>joyGetPosEx((nuint)deviceId,ref info);
    [DllImport("winmm.dll")]private static extern uint joyGetNumDevs();
    [DllImport("winmm.dll",CharSet=CharSet.Unicode,EntryPoint="joyGetDevCapsW")]private static extern uint joyGetDevCaps(nuint id,ref WinMmJoyCaps caps,uint size);
    [DllImport("winmm.dll")]private static extern uint joyGetPosEx(nuint id,ref WinMmJoyInfoEx info);
}

internal static class WinMmCapabilityProbe
{
    internal const string Argument="--winmm-capability-probe";
    private const string OutputArgument="--winmm-capability-output";
    private static readonly JsonSerializerOptions JsonOptions=new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase};
    internal static bool IsHelper(IReadOnlyList<string> args)=>args.Any(value=>value.Equals(Argument,StringComparison.OrdinalIgnoreCase));
    internal static int RunHelper(IReadOnlyList<string> args)
    {
        try
        {
            var index=args.ToList().FindIndex(value=>value.Equals(OutputArgument,StringComparison.OrdinalIgnoreCase));if(index<0||index+1>=args.Count)return 2;var output=Path.GetFullPath(args[index+1]);var temp=Path.GetFullPath(Path.GetTempPath());if(!output.StartsWith(temp,StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(output).StartsWith("gsh-winmm-probe-",StringComparison.OrdinalIgnoreCase))return 3;
            var devices=WindowsWinMmGamepadApi.EnumerateDevicesInProbeProcess();File.WriteAllText(output,JsonSerializer.Serialize(devices,JsonOptions));return 0;
        }
        catch(Exception ex){ControllerRuntimeDiagnostics.Write("NativeProbe",$"WinMM isolated helper failed; error={ex.GetType().Name}");return 4;}
    }
    internal static IReadOnlyList<WinMmHidDevice> RunIsolated()
    {
        var executable=Environment.ProcessPath??throw new InvalidOperationException("No se pudo resolver el ejecutable para sondear WinMM.");var output=Path.Combine(Path.GetTempPath(),$"gsh-winmm-probe-{Guid.NewGuid():N}.json");
        try
        {
            var start=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};start.ArgumentList.Add(Argument);start.ArgumentList.Add(OutputArgument);start.ArgumentList.Add(output);using var process=Process.Start(start)??throw new InvalidOperationException("No se pudo iniciar el sondeo WinMM aislado.");
            if(!process.WaitForExit(8000)){try{process.Kill(true);}catch{}throw new TimeoutException("El sondeo WinMM aislado no terminó a tiempo.");}
            if(process.ExitCode!=0||!File.Exists(output))throw new InvalidOperationException($"El sondeo WinMM aislado terminó con código {process.ExitCode}.");
            return JsonSerializer.Deserialize<WinMmHidDevice[]>(File.ReadAllText(output),JsonOptions)??[];
        }
        finally{try{if(File.Exists(output))File.Delete(output);}catch{}}
    }
}

internal sealed class WinMmHidSnapshotCache : IDisposable
{
    internal static readonly TimeSpan HotplugDebounce=TimeSpan.FromMilliseconds(300);
    private readonly IWinMmGamepadApi api;
    private readonly Func<TimeSpan,CancellationToken,Task> delay;
    private readonly CancellationTokenSource shutdown=new();
    private readonly SemaphoreSlim rebuildSignal=new(0,1);
    private readonly Task rebuildWorker;
    private WinMmHidDevice[] snapshot=[];
    private int requestVersion,completedVersion,signalPending,suspended,disposed;
    internal WinMmHidSnapshotCache(IWinMmGamepadApi api,Func<TimeSpan,CancellationToken,Task>? delay=null)
    {
        this.api=api;this.delay=delay??Task.Delay;Rebuild("startup");rebuildWorker=Task.Run(RebuildWorkerAsync);
    }
    internal IReadOnlyList<WinMmHidDevice> Snapshot=>Volatile.Read(ref snapshot);
    internal int RebuildCount { get; private set; }
    internal void InvalidateForSuspend()
    {
        Volatile.Write(ref suspended,1);var removed=Interlocked.Exchange(ref snapshot,[]).Length;ControllerRuntimeDiagnostics.Write("NativeProbe",$"WinMM snapshot invalidated for suspend; removed={removed}");
    }
    internal void ResumeAfterSuspend(){Volatile.Write(ref suspended,0);RequestRebuild("system-resume");}
    internal void RequestRebuild(string reason)
    {
        if(Volatile.Read(ref disposed)!=0)return;
        Interlocked.Increment(ref requestVersion);
        if(Volatile.Read(ref suspended)!=0)return;
        if(Interlocked.Exchange(ref signalPending,1)==0){try{rebuildSignal.Release();ControllerRuntimeDiagnostics.Write("NativeProbe",$"WinMM snapshot rebuild requested; reason={reason}");}catch(ObjectDisposedException){}}
    }
    internal void NotifyTopologyChanged(HidTopologyChangeKind change)
    {
        if(change==HidTopologyChangeKind.Removal)
        {
            var removed=Interlocked.Exchange(ref snapshot,[]).Length;
            ControllerRuntimeDiagnostics.Write("NativeProbe",$"WinMM snapshot cleared before removal rebuild; removed={removed}");
        }
        RequestRebuild($"WM_DEVICECHANGE-{change}");
    }
    internal void MarkStale(uint deviceId,uint result)
    {
        while(true)
        {
            var current=Volatile.Read(ref snapshot);var next=current.Where(value=>value.Id!=deviceId).ToArray();
            if(next.Length==current.Length||ReferenceEquals(Interlocked.CompareExchange(ref snapshot,next,current),current))break;
        }
        RequestRebuild($"joyGetPosEx-{result}");
    }
    internal async Task WaitForIdleAsync(TimeSpan timeout)
    {
        var started=Stopwatch.StartNew();
        while(started.Elapsed<timeout)
        {
            if(Volatile.Read(ref completedVersion)>=Volatile.Read(ref requestVersion)&&Volatile.Read(ref signalPending)==0)return;
            await Task.Delay(5).ConfigureAwait(false);
        }
        throw new TimeoutException("La reconstrucción WinMM no quedó inactiva dentro del tiempo esperado.");
    }
    private async Task RebuildWorkerAsync()
    {
        try
        {
            while(!shutdown.IsCancellationRequested)
            {
                await rebuildSignal.WaitAsync(shutdown.Token).ConfigureAwait(false);Interlocked.Exchange(ref signalPending,0);
                while(!shutdown.IsCancellationRequested)
                {
                    await delay(HotplugDebounce,shutdown.Token).ConfigureAwait(false);
                    while(rebuildSignal.Wait(0)){}Interlocked.Exchange(ref signalPending,0);
                    var target=Volatile.Read(ref requestVersion);Rebuild("hotplug");Volatile.Write(ref completedVersion,target);
                    if(Volatile.Read(ref requestVersion)==target)break;
                }
            }
        }
        catch(OperationCanceledException)when(shutdown.IsCancellationRequested){}
    }
    private void Rebuild(string reason)
    {
        try
        {
            var next=api.EnumerateDevices().ToArray();Volatile.Write(ref snapshot,Volatile.Read(ref suspended)==0?next:[]);RebuildCount++;
            ControllerRuntimeDiagnostics.Write("NativeProbe",$"WinMM snapshot rebuilt; reason={reason}; devices={next.Length}; rebuild={RebuildCount}");
        }
        catch(Exception ex)when(ex is not AccessViolationException)
        {
            ControllerRuntimeDiagnostics.Write("NativeProbe",$"WinMM snapshot rebuild failed; reason={reason}; error={ex.GetType().Name}");
        }
    }
    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;shutdown.Cancel();if(Interlocked.Exchange(ref signalPending,1)==0)try{rebuildSignal.Release();}catch(ObjectDisposedException){}
        try{if(rebuildWorker.Wait(TimeSpan.FromSeconds(1)))ReleaseResources();else _=rebuildWorker.ContinueWith(_=>ReleaseResources(),CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);}catch(AggregateException ex)when(ex.InnerExceptions.All(value=>value is OperationCanceledException)){ReleaseResources();}
    }
    private void ReleaseResources(){rebuildSignal.Dispose();shutdown.Dispose();}
}

[StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]internal unsafe struct WinMmJoyCaps
{
    public ushort Mid,Pid;private fixed char productName[32];public uint XMin,XMax,YMin,YMax,ZMin,ZMax,NumButtons,PeriodMin,PeriodMax,RMin,RMax,UMin,UMax,VMin,VMax,Caps,MaxAxes,NumAxes,MaxButtons;private fixed char regKey[32];private fixed char oemVxD[260];
    public string ProductName{get{fixed(char* value=productName){var length=0;while(length<32&&value[length]!='\0')length++;return new string(value,0,length);}}}
}
[StructLayout(LayoutKind.Sequential)]internal struct WinMmJoyInfoEx{public uint Size,Flags,X,Y,Z,R,U,V,Buttons,ButtonNumber,Pov,Reserved1,Reserved2;}
internal readonly record struct WinMmHidDevice(uint Id,ConsoleControllerFamily Family,ushort Mid,ushort Pid,string ProductName,uint NumButtons,uint NumAxes,uint XMin,uint XMax,uint YMin,uint YMax);

internal readonly record struct NativeGamepadInteropLayout(int XInputState,int XInputGamepad,int XInputCapabilities,int XInputBattery,int XInputVibration,int JoyInfoEx,int JoyCaps);

internal sealed class GamepadPollingLoop : IDisposable
{
    internal static readonly TimeSpan DefaultInterval=TimeSpan.FromMilliseconds(50);
    private readonly CancellationTokenSource cancellation=new();
    private readonly Task worker;
    public bool IsStopped=>cancellation.IsCancellationRequested;
    internal Task Completion=>worker;
    public GamepadPollingLoop(IGamepadInputProvider provider,TimeSpan? interval=null)
    {
        worker=RunAsync(provider,interval??DefaultInterval,cancellation.Token);
    }
    private static async Task RunAsync(IGamepadInputProvider provider,TimeSpan interval,CancellationToken ct)
    {
        using var timer=new PeriodicTimer(interval);
        while(!ct.IsCancellationRequested)
        {
            try{provider.Poll();}catch(Exception){}
            try{if(!await timer.WaitForNextTickAsync(ct))break;}catch(OperationCanceledException){break;}
        }
    }
    public void Dispose(){if(cancellation.IsCancellationRequested)return;cancellation.Cancel();cancellation.Dispose();}
}

internal sealed class ControllerAutoModeCoordinator : IDisposable
{
    internal static bool HasConfirmedGameExit(SynCore.Core.GameSession session)
    {
        if(session.EndUtc is null||session.TrackedProcessId is not >0||session.TrackedProcessStartUtc is not {} started)return false;
        try{using var process=System.Diagnostics.Process.GetProcessById(session.TrackedProcessId.Value);return process.HasExited||Math.Abs((process.StartTime.ToUniversalTime()-started.UtcDateTime).TotalMilliseconds)>=1;}
        catch(ArgumentException){return true;}
        catch(System.ComponentModel.Win32Exception){return false;}
        catch(InvalidOperationException){return false;}
    }
    internal static bool IsGameOrHandoffActive(SynCore.Core.GameSession? session,SynCore.Infrastructure.ControllerVirtualizationState state,bool returnedAfterConfirmedExit=false)
        =>session is {EndUtc:null,Status:SynCore.Core.GameSessionStatus.Starting or SynCore.Core.GameSessionStatus.Running or SynCore.Core.GameSessionStatus.Recovered}
          ||!returnedAfterConfirmedExit&&state is SynCore.Infrastructure.ControllerVirtualizationState.Preparing or SynCore.Infrastructure.ControllerVirtualizationState.Forwarding or SynCore.Infrastructure.ControllerVirtualizationState.Neutralized or SynCore.Infrastructure.ControllerVirtualizationState.Restoring;
    internal static readonly TimeSpan DisconnectDebounce=TimeSpan.FromMilliseconds(250);
    private readonly Func<bool> canEnter,isConsoleOpen,gameActive;
    private readonly Action enterConsole,exitConsole;
    private readonly Func<TimeSpan,CancellationToken,Task> delay;
    private CancellationTokenSource? pendingExit;
    private bool connected,enterRequested,exitRequested,exitInProgress,disposed;
    private bool pairingActive;

    public ControllerAutoModeCoordinator(Func<bool> canEnter,Func<bool> isConsoleOpen,Action enterConsole,Action exitConsole,Func<TimeSpan,CancellationToken,Task>? delay=null,Func<bool>? gameActive=null)
    {this.canEnter=canEnter;this.isConsoleOpen=isConsoleOpen;this.enterConsole=enterConsole;this.exitConsole=exitConsole;this.delay=delay??Task.Delay;this.gameActive=gameActive??(()=>false);}

    public void HandleConnectionChanged(bool value)
    {
        if(disposed)return;connected=value;
        if(pairingActive){pendingExit?.Cancel();pendingExit?.Dispose();pendingExit=null;return;}
        if(value)
        {
            pendingExit?.Cancel();pendingExit?.Dispose();pendingExit=null;exitRequested=false;
            if(!gameActive()&&!exitInProgress&&!enterRequested&&canEnter()&&!isConsoleOpen()){enterRequested=true;enterConsole();}
            return;
        }
        enterRequested=false;if(gameActive()||exitInProgress||!isConsoleOpen()||pendingExit is not null)return;
        pendingExit=new CancellationTokenSource();_ = ConfirmExitAsync(pendingExit);
    }

    public void SetPairingActive(bool active)
    {
        if(disposed||pairingActive==active)return;
        pairingActive=active;
        if(active){pendingExit?.Cancel();pendingExit?.Dispose();pendingExit=null;}
        else if(!connected)HandleConnectionChanged(false);
    }

    internal void CompleteExit(bool currentConnection)
    {
        if(disposed||!exitInProgress)return;
        exitInProgress=false;
        connected=currentConnection;
        if(currentConnection)HandleConnectionChanged(true);
    }

    private async Task ConfirmExitAsync(CancellationTokenSource request)
    {
        try
        {
            await delay(DisconnectDebounce,request.Token);
            if(!request.IsCancellationRequested&&!gameActive()&&!connected&&!exitRequested&&isConsoleOpen()){exitRequested=true;exitInProgress=true;pendingExit=null;request.Dispose();exitConsole();}
        }
        catch(OperationCanceledException){}
        finally{if(ReferenceEquals(pendingExit,request)){pendingExit=null;request.Dispose();}}
    }

    public void Dispose(){if(disposed)return;disposed=true;pendingExit?.Cancel();pendingExit?.Dispose();pendingExit=null;}
}

public sealed class SimulatedGamepadInputProvider : IGamepadInputProvider
{
    private int connectedControllers;
    public bool IsConnected { get; private set; }
    public bool IsPhysicalDevice { get; set; }
    private ConsoleControllerFamily controllerFamily=ConsoleControllerFamily.Unknown;public ConsoleControllerFamily ControllerFamily{get=>controllerFamily;set{if(controllerFamily==value)return;controllerFamily=value;ControllerFamilyChanged?.Invoke(this,value);}}
    public int? BatteryPercent { get; private set; }
    public event EventHandler<bool>? ConnectionChanged;
    public event EventHandler<ConsoleControllerFamily>? ControllerFamilyChanged;
    public event EventHandler<int?>? BatteryChanged;
    public event EventHandler<ConsoleAction>? ActionPressed;
    public int ConfiguredDeadZone { get; private set; }=20;public string ConfiguredRepeat { get; private set; }="Normal";
    public bool PowerOffResult { get; set; }
    public int PowerOffRequests { get; private set; }
    public void Poll() { }
    public void Configure(int deadZonePercent,string repeatSpeed){ConfiguredDeadZone=deadZonePercent;ConfiguredRepeat=repeatSpeed;}
    public Task<bool> TryPowerOffAsync(CancellationToken ct=default){PowerOffRequests++;return Task.FromResult(PowerOffResult);}
    public void SetConnected(bool connected)=>SetConnectedControllers(connected?1:0);
    public void SetConnectedControllers(int count){connectedControllers=Math.Max(0,count);var connected=connectedControllers>0;if(connected==IsConnected)return;IsConnected=connected;ConnectionChanged?.Invoke(this,connected);}
    public void SetBattery(int? percent){BatteryPercent=percent;BatteryChanged?.Invoke(this,percent);}
    public void Press(ConsoleAction action){if(IsConnected)ActionPressed?.Invoke(this,action);}
}

internal static class ControllerProfiles
{
    public static ConsoleControllerFamily Detect(string? name){var value=name??"";if(value.Contains("Xbox",StringComparison.OrdinalIgnoreCase)||value.Contains("XInput",StringComparison.OrdinalIgnoreCase))return ConsoleControllerFamily.XboxXInput;if(value.Contains("DualSense",StringComparison.OrdinalIgnoreCase)||value.Contains("DualShock",StringComparison.OrdinalIgnoreCase)||value.Equals("Wireless Controller",StringComparison.OrdinalIgnoreCase)||value.Contains("Sony",StringComparison.OrdinalIgnoreCase))return ConsoleControllerFamily.PlayStation;if(value.Contains("Nintendo",StringComparison.OrdinalIgnoreCase)||value.Contains("Joy-Con",StringComparison.OrdinalIgnoreCase)||value.Contains("Pro Controller",StringComparison.OrdinalIgnoreCase))return ConsoleControllerFamily.Nintendo;return ConsoleControllerFamily.GenericHid;}
    public static ushort MapButtons(uint buttons,ConsoleControllerFamily family)
    {
        bool Down(int oneBased)=>(buttons&(1u<<(oneBased-1)))!=0;ushort result=0;void Map(int button,ushort logical){if(Down(button))result|=logical;}
        switch(family){case ConsoleControllerFamily.PlayStation:Map(2,0x1000);Map(3,0x2000);Map(1,0x4000);Map(4,0x8000);Map(9,0x0020);Map(10,0x0010);break;case ConsoleControllerFamily.Nintendo:Map(2,0x1000);Map(1,0x2000);Map(3,0x4000);Map(4,0x8000);Map(9,0x0020);Map(10,0x0010);break;default:Map(1,0x1000);Map(2,0x2000);Map(3,0x4000);Map(4,0x8000);Map(7,0x0020);Map(8,0x0010);break;}Map(5,0x0100);Map(6,0x0200);return result;
    }
    public static bool IsUsableHidDevice(string? name,uint buttons,uint axes,uint xMin,uint xMax,uint yMin,uint yMax)
    {
        if(buttons==0||axes<2||xMax<=xMin||yMax<=yMin)return false;
        var value=(name??"").Trim();if(value.Length==0)return false;
        return !(value.Contains("Bluetooth",StringComparison.OrdinalIgnoreCase)&&new[]{"adapter","radio","receiver","transceiver","enumerator"}.Any(token=>value.Contains(token,StringComparison.OrdinalIgnoreCase)));
    }
}
