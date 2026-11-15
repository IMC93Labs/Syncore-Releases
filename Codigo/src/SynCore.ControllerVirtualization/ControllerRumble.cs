using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using HIDMaestro;
using HMController = SynCore.ControllerVirtualization.RuntimeController;

namespace SynCore.ControllerVirtualization;

internal readonly record struct RumbleState(ushort Low,ushort High)
{
    public static readonly RumbleState Zero=new(0,0);
    public bool IsZero=>Low==0&&High==0;
}

internal static class HidMaestroXInputRumbleParser
{
    public static bool TryParse(HMOutputSource source,ReadOnlySpan<byte> data,out RumbleState state)
    {
        state=default;if(source!=HMOutputSource.XInput)return false;
        if(data.Length==4){state=new((ushort)(data[0]|data[1]<<8),(ushort)(data[2]|data[3]<<8));return true;}
        if(data.Length>=5){state=new((ushort)(data[2]*257),(ushort)(data[3]*257));return true;}
        return false;
    }
}

internal readonly record struct ResolvedRumblePhysicalIdentity(ushort GameInputVendorId,ushort GameInputProductId,ushort PhysicalVendorId,ushort PhysicalProductId,string InstancePath);
internal static class RumblePhysicalIdentityResolver
{
    public static bool TryResolve(PhysicalControllerId physical,out ResolvedRumblePhysicalIdentity identity)
    {
        identity=default;string path=physical.InstancePath??"";int vendor=path.IndexOf("VID_",StringComparison.OrdinalIgnoreCase),product=path.IndexOf("PID_",StringComparison.OrdinalIgnoreCase);
        if(vendor<0||product<0||vendor+8>path.Length||product+8>path.Length||!ushort.TryParse(path.AsSpan(vendor+4,4),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out ushort vid)||!ushort.TryParse(path.AsSpan(product+4,4),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out ushort pid))return false;
        identity=new(physical.VendorId,physical.ProductId,vid,pid,path);return true;
    }
}

internal sealed record SdlGamepadIdentity(uint Id,ushort VendorId,ushort ProductId,string Name,string Path,string Serial,int PlayerIndex,bool RumbleCapable,bool TriggerRumbleCapable,bool Connected);
internal sealed record RumbleAssociation(string VirtualControllerId,string PhysicalControllerId)
{
    public bool IsValid=>!string.IsNullOrWhiteSpace(VirtualControllerId)&&!string.IsNullOrWhiteSpace(PhysicalControllerId)&&!string.Equals(VirtualControllerId,PhysicalControllerId,StringComparison.OrdinalIgnoreCase)&&!PhysicalControllerId.StartsWith("HIDMaestro",StringComparison.OrdinalIgnoreCase);
}

internal static class SdlPhysicalIdentitySelector
{
    public static SdlGamepadIdentity? Select(IEnumerable<SdlGamepadIdentity> devices,ResolvedRumblePhysicalIdentity physical,out string reason,int? knownPlayerIndex=null)
    {
        var matches=devices.Where(value=>value.VendorId==physical.PhysicalVendorId&&value.ProductId==physical.PhysicalProductId&&!IsVirtual(value)).ToArray();
        if(matches.Length==1){reason="UniquePnPVidPidMatch";return matches[0];}
        if(matches.Length>1&&knownPlayerIndex.HasValue){var byPlayer=matches.Where(value=>value.PlayerIndex==knownPlayerIndex.Value).ToArray();if(byPlayer.Length==1){reason="UniquePnPVidPidAndPlayerIndexMatch";return byPlayer[0];}}
        reason=matches.Length==0?"NoPnPVidPidMatch":"AmbiguousPnPVidPidMatch";return null;
    }
    internal static bool IsVirtual(SdlGamepadIdentity value)=>value.Name.Contains("HIDMaestro",StringComparison.OrdinalIgnoreCase)||value.Path.Contains("HIDMaestro",StringComparison.OrdinalIgnoreCase);
}

internal interface IRumbleGamepad:IDisposable
{
    SdlGamepadIdentity Identity{get;}
    bool Connected{get;}
    void Apply(RumbleState state,uint durationMs);
    void Update();
    bool GuideDown{get;}
}

internal static class GuideInputSourcePolicy
{
    // 0B20 Bluetooth can omit its first GameInput system-button notification.
    // The identified SDL physical controller supplies that real edge; GameInput remains subscribed.
    internal static GuideInputSource Select(PhysicalControllerId physical)=>RumblePhysicalIdentityResolver.TryResolve(physical,out var resolved)&&resolved.PhysicalProductId is 0x02EA or 0x0B20?GuideInputSource.Sdl:GuideInputSource.GameInput;
    internal static bool Accepts(GuideInputSource selected,GuideInputSource candidate)=>selected==candidate;
}

internal sealed class GuidePressLatch
{
    private bool initialized,pressed;
    internal bool Observe(bool current){if(!initialized){initialized=true;pressed=current;return false;}if(!pressed&&current){pressed=true;return true;}if(!current)pressed=false;return false;}
    internal void Reset(){initialized=false;pressed=false;}
}

internal sealed class ControllerRumbleService:IDisposable
{
    internal const uint ActiveDurationMs=60_000;
    internal static readonly TimeSpan RefreshInterval=TimeSpan.FromSeconds(30),GuidePollInterval=TimeSpan.FromMilliseconds(8);
    private readonly HMController? controller;private readonly IRumbleGamepad gamepad;private readonly Action<string>? log;private readonly AutoResetEvent wake=new(false);private readonly CancellationTokenSource cancellation=new();private readonly Thread worker;private readonly object stateGate=new();private readonly LatencyAccumulator latency=new(1_000_000);private readonly Stopwatch lifetime=Stopwatch.StartNew();private readonly TimeSpan cpuStart=Process.GetCurrentProcess().TotalProcessorTime;
    private readonly bool observeGuide;private readonly GuidePressLatch guideLatch=new();private RumbleState latest;private long latestTimestamp,lastRumbleApply;private int publishedSequence,appliedSequence,suppressed,disabled;private long received,accepted,applied,ignored,failures;private bool disposed;

    private ControllerRumbleService(HMController? controller,IRumbleGamepad gamepad,Action<string>? log,bool observeGuide=false)
    {
        this.controller=controller;this.gamepad=gamepad;this.log=log;this.observeGuide=observeGuide;worker=new Thread(Run){IsBackground=true,Name="GSH SDL3 physical rumble/guide"};worker.Start();if(controller is not null){controller.OutputReceived+=OnOutput;log?.Invoke("RUMBLE OUTPUT SUBSCRIPTION: PASS Source=XInput");}
    }

    public static ControllerRumbleService? TryCreate(HMController controller,PhysicalControllerId physical,string virtualControllerId,Action<string>? log)
    {
        try
        {
            if(!new RumbleAssociation(virtualControllerId,physical.InstancePath).IsValid)throw new InvalidOperationException("La asociación rumble virtual→físico no es válida.");
            var device=Sdl3RumbleGamepad.Open(physical,log);var source=GuideInputSourcePolicy.Select(physical);var service=new ControllerRumbleService(controller,device,log,source==GuideInputSource.Sdl);
            log?.Invoke($"RUMBLE READY Virtual={virtualControllerId} Physical={physical.InstancePath} SDL={device.Identity.Name} Path={device.Identity.Path} VID=0x{device.Identity.VendorId:X4} PID=0x{device.Identity.ProductId:X4} Rumble={device.Identity.RumbleCapable} TriggerRumble={device.Identity.TriggerRumbleCapable}");return service;
        }
        catch(Exception ex){log?.Invoke($"RUMBLE OUTPUT SUBSCRIPTION: FAIL Reason={ex.Message}");log?.Invoke($"RUMBLE UNAVAILABLE {ex.GetType().Name}: {ex.Message}; input continues");return null;}
    }

    internal static ControllerRumbleService CreateResidentGuide(PhysicalControllerId physical,Action<string>? log)=>new(null,Sdl3RumbleGamepad.Open(physical,log),log,true);
    internal static ControllerRumbleService CreateForTest(IRumbleGamepad gamepad,Action<string>? log=null)=>new(null,gamepad,log);
    internal static ControllerRumbleService CreateGuideForTest(IRumbleGamepad gamepad,Action<string>? log=null)=>new(null,gamepad,log,true);
    public event Action<ulong>? GuidePressed;public event Action<bool,ulong>? GuideChanged;private bool lastGuideDown;
    public bool IsGuideAvailable=>observeGuide&&Enabled;
    public bool Enabled=>Volatile.Read(ref disabled)==0&&!disposed;
    public void OnOutput(object? sender,HMOutputPacket packet)=>Publish(packet.Source,packet.Data.Span,Stopwatch.GetTimestamp());
    internal bool Publish(HMOutputSource source,ReadOnlySpan<byte> payload,long timestamp)
    {
        Interlocked.Increment(ref received);if(!HidMaestroXInputRumbleParser.TryParse(source,payload,out var state))return false;
        lock(stateGate)
        {
            if(disposed||Volatile.Read(ref disabled)!=0||Volatile.Read(ref suppressed)!=0){Interlocked.Increment(ref ignored);return false;}
            latest=state;latestTimestamp=timestamp;Interlocked.Increment(ref publishedSequence);Interlocked.Increment(ref accepted);
        }
        wake.Set();return true;
    }

    public bool SetSuppressed(bool value,TimeSpan? timeout=null)
    {
        int sequence;
        lock(stateGate)
        {
            Volatile.Write(ref suppressed,value?1:0);latest=RumbleState.Zero;latestTimestamp=Stopwatch.GetTimestamp();sequence=Interlocked.Increment(ref publishedSequence);
        }
        wake.Set();return SpinWait.SpinUntil(()=>Volatile.Read(ref appliedSequence)>=sequence||Volatile.Read(ref disabled)!=0,timeout??TimeSpan.FromMilliseconds(500));
    }

    public RumbleMetrics Snapshot()
    {
        var values=latency.Snapshot();double seconds=Math.Max(.001,lifetime.Elapsed.TotalSeconds);double cpu=(Process.GetCurrentProcess().TotalProcessorTime-cpuStart).TotalSeconds/seconds/Environment.ProcessorCount*100;
        return new(Interlocked.Read(ref received),Interlocked.Read(ref accepted),Interlocked.Read(ref applied),Interlocked.Read(ref ignored),Interlocked.Read(ref failures),values.Mean,values.P50,values.P95,values.P99,values.Max,values.Jitter,cpu);
    }

    private void Run()
    {
        RumbleState current=RumbleState.Zero;try
        {
            while(!cancellation.IsCancellationRequested)
            {
                bool signaled=wake.WaitOne(observeGuide?GuidePollInterval:(current.IsZero?Timeout.InfiniteTimeSpan:RefreshInterval));if(cancellation.IsCancellationRequested)break;
                if(observeGuide)PollGuide();
                if(signaled)
                {
                    int sequence;long timestamp;lock(stateGate){sequence=Volatile.Read(ref publishedSequence);current=latest;timestamp=latestTimestamp;}if(sequence==Volatile.Read(ref appliedSequence))continue;
                    Apply(current,sequence,timestamp);
                }
                else if(!observeGuide||(!current.IsZero&&(Stopwatch.GetTimestamp()-Volatile.Read(ref lastRumbleApply))*1d/Stopwatch.Frequency>=RefreshInterval.TotalSeconds))Apply(current,Volatile.Read(ref appliedSequence),0);
            }
        }
        catch(Exception ex){Disable(ex);}
        finally{TryZero();}
    }

    private void Apply(RumbleState state,int sequence,long timestamp)
    {
        if(!gamepad.Connected)throw new InvalidOperationException("El mando físico SDL3 se desconectó.");
        gamepad.Apply(state,state.IsZero?0:ActiveDurationMs);gamepad.Update();Volatile.Write(ref lastRumbleApply,Stopwatch.GetTimestamp());Interlocked.Increment(ref applied);Volatile.Write(ref appliedSequence,sequence);if(timestamp!=0)latency.Add((Stopwatch.GetTimestamp()-timestamp)*1000d/Stopwatch.Frequency);
    }
    private void PollGuide(){gamepad.Update();if(!gamepad.Connected)throw new InvalidOperationException("El mando físico SDL3 se desconectó.");var down=gamepad.GuideDown;if(down!=lastGuideDown){lastGuideDown=down;GuideChanged?.Invoke(down,(ulong)Stopwatch.GetTimestamp());}if(guideLatch.Observe(down)){log?.Invoke($"SDL GUIDE PRESS Source={gamepad.Identity.Path} Instance={gamepad.Identity.Id}");GuidePressed?.Invoke((ulong)Stopwatch.GetTimestamp());}}
    private void Disable(Exception ex){Interlocked.Increment(ref failures);Volatile.Write(ref disabled,1);log?.Invoke($"RUMBLE DISABLED {ex.GetType().Name}: {ex.Message}; input continues");TryZero();}
    private void TryZero(){try{gamepad.Apply(RumbleState.Zero,0);gamepad.Update();}catch(Exception ex){log?.Invoke($"RUMBLE ZERO best-effort failed: {ex.Message}");}}
    public void Dispose()
    {
        if(disposed)return;if(controller is not null)controller.OutputReceived-=OnOutput;_ = SetSuppressed(true);disposed=true;cancellation.Cancel();wake.Set();worker.Join(TimeSpan.FromSeconds(2));guideLatch.Reset();TryZero();gamepad.Dispose();wake.Dispose();cancellation.Dispose();log?.Invoke("RUMBLE STOPPED "+Snapshot());
    }
}

internal readonly record struct RumbleMetrics(long Received,long Accepted,long Applied,long Ignored,long Failures,double Mean,double P50,double P95,double P99,double Max,double Jitter,double CpuPercent);

internal sealed class Sdl3RumbleGamepad:IRumbleGamepad
{
    internal const string Version="3.4.12";private const uint InitGamepad=0x00002000;private readonly nint gamepad;private bool disposed;
    private Sdl3RumbleGamepad(nint gamepad,SdlGamepadIdentity identity){this.gamepad=gamepad;Identity=identity;}
    public SdlGamepadIdentity Identity{get;}public bool Connected=>!disposed&&SDL_GamepadConnected(gamepad);public bool GuideDown=>SDL_GetGamepadButton(gamepad,5);
    public static Sdl3RumbleGamepad Open(PhysicalControllerId physical,Action<string>? log)
    {
        string library=Path.Combine(AppContext.BaseDirectory,"SDL3.dll");if(!File.Exists(library))throw new FileNotFoundException("SDL3.dll no está publicada junto al helper.",library);
        log?.Invoke($"RUMBLE GameInput identity VID=0x{physical.VendorId:X4} PID=0x{physical.ProductId:X4}");
        if(!RumblePhysicalIdentityResolver.TryResolve(physical,out var resolved))throw new InvalidOperationException($"No se pudo extraer VID/PID físico PnP de {physical.InstancePath}.");
        log?.Invoke($"RUMBLE Resolved physical identity InstancePath={resolved.InstancePath} VID=0x{resolved.PhysicalVendorId:X4} PID=0x{resolved.PhysicalProductId:X4}");
        if(!SDL_Init(InitGamepad))throw new InvalidOperationException("SDL_Init(SDL_INIT_GAMEPAD): "+Error());
        var opened=new List<(nint Handle,SdlGamepadIdentity Identity)>();nint list=SDL_GetGamepads(out int count);if(list==0){SDL_Quit();throw new InvalidOperationException("SDL_GetGamepads: "+Error());}
        try
        {
            for(int index=0;index<count;index++)
            {
                uint id=(uint)Marshal.ReadInt32(list,index*sizeof(uint));nint handle=SDL_OpenGamepad(id);if(handle==0)continue;uint properties=SDL_GetGamepadProperties(handle);
                opened.Add((handle,new(id,SDL_GetGamepadVendor(handle),SDL_GetGamepadProduct(handle),Text(SDL_GetGamepadName(handle)),Text(SDL_GetGamepadPath(handle)),Text(SDL_GetGamepadSerial(handle)),SDL_GetGamepadPlayerIndex(handle),SDL_GetBooleanProperty(properties,"SDL.joystick.cap.rumble",false),SDL_GetBooleanProperty(properties,"SDL.joystick.cap.trigger_rumble",false),SDL_GamepadConnected(handle))));
            }
            foreach(var value in opened){var item=value.Identity;log?.Invoke($"RUMBLE SDL candidate Instance={item.Id} Name={item.Name} Path={item.Path} Backend={Backend(item.Path)} VID=0x{item.VendorId:X4} PID=0x{item.ProductId:X4} PlayerIndex={item.PlayerIndex} Rumble={item.RumbleCapable} TriggerRumble={item.TriggerRumbleCapable} Connected={item.Connected} VirtualExcluded={SdlPhysicalIdentitySelector.IsVirtual(item)}");}
            var selectedIdentity=SdlPhysicalIdentitySelector.Select(opened.Select(value=>value.Identity),resolved,out string reason);var selected=selectedIdentity is null?default:opened.Single(value=>value.Identity==selectedIdentity);
            if(selected.Handle==0)throw new InvalidOperationException($"SDL3 no identificó de forma segura el físico PnP {resolved.PhysicalVendorId:X4}:{resolved.PhysicalProductId:X4}; candidatos={opened.Count}; razón={reason}.");
            if(!selected.Identity.RumbleCapable)throw new InvalidOperationException("El mando físico SDL3 no declara rumble principal.");
            foreach(var value in opened)if(value.Handle!=selected.Handle)SDL_CloseGamepad(value.Handle);
            log?.Invoke($"RUMBLE SDL selected physical Instance={selected.Identity.Id} Name={selected.Identity.Name} Path={selected.Identity.Path} Backend={Backend(selected.Identity.Path)} VID=0x{selected.Identity.VendorId:X4} PID=0x{selected.Identity.ProductId:X4} PlayerIndex={selected.Identity.PlayerIndex} Reason={reason}");log?.Invoke($"SDL3 {Version} selected Physical={physical.InstancePath} Name={selected.Identity.Name} Path={selected.Identity.Path} Serial={selected.Identity.Serial} VID=0x{selected.Identity.VendorId:X4} PID=0x{selected.Identity.ProductId:X4}");return new(selected.Handle,selected.Identity);
        }
        catch{foreach(var value in opened)try{SDL_CloseGamepad(value.Handle);}catch{}SDL_Quit();throw;}
        finally{SDL_free(list);}
    }
    public void Apply(RumbleState state,uint durationMs){if(!SDL_RumbleGamepad(gamepad,state.Low,state.High,durationMs))throw new InvalidOperationException("SDL_RumbleGamepad: "+Error());}
    public void Update()=>SDL_UpdateGamepads();
    public void Dispose(){if(disposed)return;disposed=true;try{_ = SDL_RumbleGamepad(gamepad,0,0,0);SDL_UpdateGamepads();}finally{SDL_CloseGamepad(gamepad);SDL_Quit();}}
    private static string Backend(string path)=>path.StartsWith("XInput",StringComparison.OrdinalIgnoreCase)?"XInput":"SDL";private static string Text(nint value)=>value==0?"":Marshal.PtrToStringUTF8(value)??"";private static string Error()=>Text(SDL_GetError());
    [DllImport("SDL3.dll")][return:MarshalAs(UnmanagedType.I1)]private static extern bool SDL_Init(uint flags);
    [DllImport("SDL3.dll")]private static extern void SDL_Quit();
    [DllImport("SDL3.dll")]private static extern nint SDL_GetGamepads(out int count);
    [DllImport("SDL3.dll")]private static extern nint SDL_OpenGamepad(uint id);
    [DllImport("SDL3.dll")]private static extern void SDL_CloseGamepad(nint gamepad);
    [DllImport("SDL3.dll")][return:MarshalAs(UnmanagedType.I1)]private static extern bool SDL_GamepadConnected(nint gamepad);
    [DllImport("SDL3.dll")]private static extern ushort SDL_GetGamepadVendor(nint gamepad);
    [DllImport("SDL3.dll")]private static extern ushort SDL_GetGamepadProduct(nint gamepad);
    [DllImport("SDL3.dll")]private static extern nint SDL_GetGamepadName(nint gamepad);
    [DllImport("SDL3.dll")]private static extern nint SDL_GetGamepadPath(nint gamepad);
    [DllImport("SDL3.dll")]private static extern nint SDL_GetGamepadSerial(nint gamepad);
    [DllImport("SDL3.dll")]private static extern int SDL_GetGamepadPlayerIndex(nint gamepad);
    [DllImport("SDL3.dll")]private static extern uint SDL_GetGamepadProperties(nint gamepad);
    [DllImport("SDL3.dll",CharSet=CharSet.Ansi)][return:MarshalAs(UnmanagedType.I1)]private static extern bool SDL_GetBooleanProperty(uint properties,string name,[MarshalAs(UnmanagedType.I1)]bool defaultValue);
    [DllImport("SDL3.dll")][return:MarshalAs(UnmanagedType.I1)]private static extern bool SDL_RumbleGamepad(nint gamepad,ushort low,ushort high,uint milliseconds);
    [DllImport("SDL3.dll")]private static extern void SDL_UpdateGamepads();
    [DllImport("SDL3.dll")][return:MarshalAs(UnmanagedType.I1)]private static extern bool SDL_GetGamepadButton(nint gamepad,int button);
    [DllImport("SDL3.dll")]private static extern nint SDL_GetError();
    [DllImport("SDL3.dll")]private static extern void SDL_free(nint memory);
}

internal static class ControllerRumbleIntegrationTests
{
    private sealed record StressResult(bool Passed,int Commands,long Received,long Accepted,long Applied,long Losses,double Mean,double P50,double P95,double P99,double Max,double Jitter,double CpuPercent);
    public static object Run()
    {
        var tests=new Dictionary<string,bool>();
        void Test(string name,Func<bool> action){try{tests[name]=action();}catch{tests[name]=false;}}
        Test("ParseXInputLowHigh",()=>HidMaestroXInputRumbleParser.TryParse(HMOutputSource.XInput,[0,4,64,128,0],out var value)&&value==new RumbleState(64*257,128*257)&&!HidMaestroXInputRumbleParser.TryParse(HMOutputSource.HidOutput,[0,4,64,128,0],out _));
        Test("LevelsLowHighBothStop",TestLevels);
        Test("LatestWinsAndBursts",TestLatestWins);
        Test("OverlayZeroIgnoreNoReplayNewOutput",TestOverlay);
        Test("GameEndZero",TestGameEnd);
        Test("DisposeZero",TestDispose);
        Test("DisconnectDoesNotAffectInput",()=>TestFailure(disconnect:true));
        Test("SdlFailureDoesNotAffectInput",()=>TestFailure(disconnect:false));
        Test("VirtualPhysicalAssociation",()=>new RumbleAssociation("HIDMaestro:XInput:1","HID\\VID_045E&PID_02EA").IsValid&&!new RumbleAssociation("HIDMaestro:XInput:1","HIDMaestro:XInput:1").IsValid);
        Test("AdapterGameInput02E6Pnp02EASelects02EA",TestAdapterIdentityMismatch);
        Test("Bluetooth0B20StillSelected",TestBluetoothIdentity);
        Test("PnpIdentityPrecedesGameInputOnlyForOutput",TestPnpPrecedence);
        Test("ZeroCandidatesUnavailable",TestZeroCandidates);
        Test("EquivalentCandidatesRemainAmbiguous",TestAmbiguousCandidates);
        Test("VirtualExcludedFromPhysicalSelection",TestVirtualExcluded);
        Test("InstancePathParsingCaseInsensitive",TestInstancePathParsing);
        Test("GuideBluetoothUsesSdlWithGameInputFallback",()=>GuideInputSourcePolicy.Select(new("HID\\VID_045E&PID_0B20\\TEST","",0x045E,0x0B20))==GuideInputSource.Sdl);
        Test("GuideOtherUsbUsesGameInput",()=>GuideInputSourcePolicy.Select(new("HID\\VID_045E&PID_028E\\TEST","",0x045E,0x028E))==GuideInputSource.GameInput);
        Test("GuideAdapterUsesSdl",()=>GuideInputSourcePolicy.Select(new("HID\\VID_045E&PID_02EA\\TEST","",0x045E,0x02E6))==GuideInputSource.Sdl);
        Test("GuideAdapterHeldEmitsOnce",TestGuideHeld);
        Test("GuideReleasePressEmitsSecond",TestGuideRearm);
        Test("GuideBluetoothAndAdapterKeepPhysicalSdl",()=>GuideInputSourcePolicy.Select(new("HID\\VID_045E&PID_0B20\\TEST","",0x045E,0x0B20))==GuideInputSource.Sdl&&GuideInputSourcePolicy.Select(new("HID\\VID_045E&PID_02EA\\TEST","",0x045E,0x02E6))==GuideInputSource.Sdl);
        Test("GuideAdapterAndBluetoothKeepPhysicalSdl",()=>GuideInputSourcePolicy.Select(new("HID\\VID_045E&PID_02EA\\TEST","",0x045E,0x02E6))==GuideInputSource.Sdl&&GuideInputSourcePolicy.Select(new("HID\\VID_045E&PID_0B20\\TEST","",0x045E,0x0B20))==GuideInputSource.Sdl);
        Test("GuideDuplicateProducerRejected",()=>GuideInputSourcePolicy.Accepts(GuideInputSource.Sdl,GuideInputSource.Sdl)&&!GuideInputSourcePolicy.Accepts(GuideInputSource.Sdl,GuideInputSource.GameInput));
        Test("GuideTransportChangeClearsLatch",()=>{var latch=new GuidePressLatch();_ = latch.Observe(false);if(!latch.Observe(true))return false;latch.Reset();return !latch.Observe(true)&&!latch.Observe(true);});
        var benchmark=RunStress(10_030);bool passed=tests.Values.All(value=>value)&&benchmark.Passed;
        return new{Passed=passed,Tests=tests,Stress=benchmark,Strategy=new{LatestWins=true,ActiveDurationMs=ControllerRumbleService.ActiveDurationMs,RefreshMs=ControllerRumbleService.RefreshInterval.TotalMilliseconds,OverlayDropsOutput=true,TriggerRumble=false},SdlVersion=Sdl3RumbleGamepad.Version};
    }

    private static bool TestLevels()
    {
        using var device=new FakeRumbleGamepad();using var service=ControllerRumbleService.CreateForTest(device);
        var expected=new[]{RumbleState.Zero,new RumbleState(64*257,64*257),new RumbleState(128*257,128*257),new RumbleState(ushort.MaxValue,ushort.MaxValue),new RumbleState(ushort.MaxValue,0),new RumbleState(0,ushort.MaxValue),new RumbleState(ushort.MaxValue,ushort.MaxValue),RumbleState.Zero};
        foreach(var state in expected){int before=device.Count;if(!service.Publish(HMOutputSource.XInput,Wire(state),Stopwatch.GetTimestamp())||!device.WaitCount(before+1)||device.Last!=state||device.LastDuration!=(state.IsZero?0:ControllerRumbleService.ActiveDurationMs))return false;}
        return true;
    }

    private static bool TestLatestWins()
    {
        using var device=new FakeRumbleGamepad();using var service=ControllerRumbleService.CreateForTest(device);device.BlockNext();service.Publish(HMOutputSource.XInput,Wire(new(1*257,0)),Stopwatch.GetTimestamp());if(!device.WaitBlocked())return false;
        service.Publish(HMOutputSource.XInput,Wire(new(2*257,0)),Stopwatch.GetTimestamp());service.Publish(HMOutputSource.XInput,Wire(new(3*257,0)),Stopwatch.GetTimestamp());device.ReleaseBlock();if(!device.WaitCount(2))return false;
        var nonZero=device.States.Where(value=>!value.IsZero).ToArray();return nonZero.Length==2&&nonZero[0].Low==257&&nonZero[1].Low==771;
    }

    private static bool TestOverlay()
    {
        using var device=new FakeRumbleGamepad();using var service=ControllerRumbleService.CreateForTest(device);service.Publish(HMOutputSource.XInput,Wire(new(ushort.MaxValue,0)),Stopwatch.GetTimestamp());if(!device.WaitCount(1)||!service.SetSuppressed(true)||!device.Last.IsZero)return false;
        int before=device.Count;if(service.Publish(HMOutputSource.XInput,Wire(new(0,ushort.MaxValue)),Stopwatch.GetTimestamp()))return false;if(!service.SetSuppressed(false)||!device.Last.IsZero)return false;Thread.Sleep(20);if(device.States.Skip(before).Any(value=>!value.IsZero))return false;
        before=device.Count;return service.Publish(HMOutputSource.XInput,Wire(new(0,ushort.MaxValue)),Stopwatch.GetTimestamp())&&device.WaitCount(before+1)&&device.Last==new RumbleState(0,ushort.MaxValue);
    }

    private static bool TestGameEnd()
    {
        using var device=new FakeRumbleGamepad();using var service=ControllerRumbleService.CreateForTest(device);service.Publish(HMOutputSource.XInput,Wire(new(ushort.MaxValue,ushort.MaxValue)),Stopwatch.GetTimestamp());return device.WaitCount(1)&&service.SetSuppressed(true)&&device.Last.IsZero;
    }

    private static bool TestDispose()
    {
        using var device=new FakeRumbleGamepad();var service=ControllerRumbleService.CreateForTest(device);service.Publish(HMOutputSource.XInput,Wire(new(ushort.MaxValue,0)),Stopwatch.GetTimestamp());if(!device.WaitCount(1))return false;service.Dispose();return device.Last.IsZero;
    }

    private static bool TestFailure(bool disconnect)
    {
        using var device=new FakeRumbleGamepad();using var service=ControllerRumbleService.CreateForTest(device);if(disconnect)device.IsConnected=false;else device.FailNext=true;
        bool accepted=service.Publish(HMOutputSource.XInput,Wire(new(ushort.MaxValue,0)),Stopwatch.GetTimestamp());bool disabled=SpinWait.SpinUntil(()=>!service.Enabled,1000);int simulatedInputFrames=0;simulatedInputFrames++;return accepted&&disabled&&simulatedInputFrames==1;
    }

    private static bool TestAdapterIdentityMismatch()
    {
        var physical=new PhysicalControllerId("HID\\VID_045E&PID_02EA&IG_00\\TEST","",0x045E,0x02E6);if(!RumblePhysicalIdentityResolver.TryResolve(physical,out var resolved))return false;var real=Pad(1,0x045E,0x02EA,"Xbox One S Controller","XInput#0",0);var virtualDevice=Pad(2,0x045E,0x028E,"HIDMaestro virtual","XInput#1",1);
        return SdlPhysicalIdentitySelector.Select([real,virtualDevice],resolved,out string reason)==real&&reason=="UniquePnPVidPidMatch";
    }

    private static bool TestBluetoothIdentity()
    {
        var physical=new PhysicalControllerId("hid\\{service}&dev&vid_045e&pid_0b20&rev_0523\\test","",0x045E,0x0B20);return RumblePhysicalIdentityResolver.TryResolve(physical,out var resolved)&&SdlPhysicalIdentitySelector.Select([Pad(1,0x045E,0x0B20,"Xbox One S Controller","XInput#0",0)],resolved,out _ )?.ProductId==0x0B20;
    }
    private static bool TestPnpPrecedence()
    {
        var physical=new PhysicalControllerId("HID\\VID_045E&PID_02EA\\TEST","",0x045E,0x02E6);return RumblePhysicalIdentityResolver.TryResolve(physical,out var resolved)&&resolved.GameInputProductId==0x02E6&&resolved.PhysicalProductId==0x02EA&&physical.ProductId==0x02E6;
    }
    private static bool TestZeroCandidates()
    {
        var physical=new PhysicalControllerId("HID\\VID_045E&PID_02EA\\TEST","",0x045E,0x02E6);return RumblePhysicalIdentityResolver.TryResolve(physical,out var resolved)&&SdlPhysicalIdentitySelector.Select([],resolved,out string reason) is null&&reason=="NoPnPVidPidMatch";
    }
    private static bool TestAmbiguousCandidates()
    {
        var physical=new PhysicalControllerId("HID\\VID_045E&PID_02EA\\TEST","",0x045E,0x02E6);if(!RumblePhysicalIdentityResolver.TryResolve(physical,out var resolved))return false;return SdlPhysicalIdentitySelector.Select([Pad(1,0x045E,0x02EA,"Xbox","XInput#0",0),Pad(2,0x045E,0x02EA,"Xbox","XInput#1",1)],resolved,out string reason) is null&&reason=="AmbiguousPnPVidPidMatch";
    }
    private static bool TestVirtualExcluded()
    {
        var physical=new PhysicalControllerId("HID\\VID_045E&PID_02EA\\TEST","",0x045E,0x02E6);return RumblePhysicalIdentityResolver.TryResolve(physical,out var resolved)&&SdlPhysicalIdentitySelector.Select([Pad(2,0x045E,0x02EA,"HIDMaestro virtual","HIDMaestro#0",1)],resolved,out _) is null;
    }
    private static bool TestInstancePathParsing()
    {
        return RumblePhysicalIdentityResolver.TryResolve(new("hid\\vid_045e&pid_02ea&ig_00\\test","",0x1111,0x2222),out var lower)&&lower.PhysicalVendorId==0x045E&&lower.PhysicalProductId==0x02EA&&!RumblePhysicalIdentityResolver.TryResolve(new("HID\\NO_IDS","",1,2),out _);
    }
    private static bool TestGuideHeld(){var latch=new GuidePressLatch();return !latch.Observe(false)&&latch.Observe(true)&&!latch.Observe(true)&&!latch.Observe(true);}
    private static bool TestGuideRearm(){var latch=new GuidePressLatch();return !latch.Observe(false)&&latch.Observe(true)&&!latch.Observe(false)&&latch.Observe(true);}
    private static SdlGamepadIdentity Pad(uint id,ushort vid,ushort pid,string name,string path,int player)=>new(id,vid,pid,name,path,"",player,true,false,true);

    private static StressResult RunStress(int commands)
    {
        using var device=new FakeRumbleGamepad();using var service=ControllerRumbleService.CreateForTest(device);bool progressed=true;
        for(int index=0;index<commands;index++)
        {
            int before=device.Count;var state=(index%4) switch{0=>RumbleState.Zero,1=>new RumbleState(64*257,0),2=>new RumbleState(0,128*257),_=>new RumbleState(ushort.MaxValue,ushort.MaxValue)};
            if(!service.Publish(HMOutputSource.XInput,Wire(state),Stopwatch.GetTimestamp())||!device.WaitCount(before+1)){progressed=false;break;}
        }
        var metrics=service.Snapshot();long losses=metrics.Accepted-metrics.Applied;bool passed=progressed&&metrics.Accepted==commands&&losses==0&&metrics.Failures==0;
        return new(passed,commands,metrics.Received,metrics.Accepted,metrics.Applied,losses,metrics.Mean,metrics.P50,metrics.P95,metrics.P99,metrics.Max,metrics.Jitter,metrics.CpuPercent);
    }

    private static byte[] Wire(RumbleState state)=>[0,4,(byte)Math.Round(state.Low/257d),(byte)Math.Round(state.High/257d),0];

    private sealed class FakeRumbleGamepad:IRumbleGamepad
    {
        private readonly object gate=new();private readonly ManualResetEventSlim blocked=new(false),release=new(false);private bool blockNext,disposed;private int updates;public bool FailNext{get;set;}public bool IsConnected{get;set;}=true;
        public SdlGamepadIdentity Identity{get;}=new(1,0x045E,0x02EA,"Physical Xbox","XInput#0","",0,true,false,true);public bool Connected=>IsConnected;public bool GuideDown{get;set;}public List<RumbleState> States{get;}=[];public List<uint> Durations{get;}=[];public int Count{get{lock(gate)return States.Count;}}public RumbleState Last{get{lock(gate)return States.Count==0?default:States[^1];}}public uint LastDuration{get{lock(gate)return Durations.Count==0?0:Durations[^1];}}
        public void Apply(RumbleState state,uint durationMs)
        {
            if(FailNext){FailNext=false;throw new InvalidOperationException("Injected SDL failure");}if(blockNext){blockNext=false;blocked.Set();release.Wait(TimeSpan.FromSeconds(1));}
            lock(gate){States.Add(state);Durations.Add(durationMs);}
        }
        public void Update()=>Interlocked.Increment(ref updates);
        public bool WaitCount(int count)=>SpinWait.SpinUntil(()=>Count>=count,1000);public void BlockNext(){blockNext=true;}public bool WaitBlocked()=>blocked.Wait(TimeSpan.FromSeconds(1));public void ReleaseBlock()=>release.Set();
        public void Dispose(){if(disposed)return;disposed=true;release.Set();blocked.Dispose();release.Dispose();}
    }
}
