using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using HIDMaestro;
using HMController = SynCore.ControllerVirtualization.RuntimeController;
using SynCore.ControllerVirtualization.Shared;

namespace SynCore.ControllerVirtualization;

internal readonly record struct ControllerState(uint Buttons,float LeftTrigger,float RightTrigger,float LeftX,float LeftY,float RightX,float RightY)
{
    public bool IsNeutral=>Buttons==0&&LeftTrigger<=.01f&&RightTrigger<=.01f&&Math.Abs(LeftX)<=.05f&&Math.Abs(LeftY)<=.05f&&Math.Abs(RightX)<=.05f&&Math.Abs(RightY)<=.05f;
}
internal readonly record struct ControllerSample(ControllerState State,ulong Timestamp);

internal readonly record struct ForwardingMetrics(long Samples,double Mean,double P50,double P95,double P99,double Max,double Jitter,double CpuPercent,long Missed)
{
    public override string ToString()=>$"samples={Samples}; mean={Mean:F3} ms; p50={P50:F3} ms; p95={P95:F3} ms; p99={P99:F3} ms; max={Max:F3} ms; jitter={Jitter:F3} ms; CPU={CpuPercent:F3} %; missed={Missed}";
}

internal interface IVirtualControllerSink:IDisposable
{
    string Id{get;}
    int XInputSlot{get;}
    void Submit(ControllerState state);
    void SubmitNeutral();
}

internal sealed class ControllerForwardingEngine:IDisposable
{
    private readonly IVirtualControllerSink sink;
    private readonly Func<uint>? capturePacket;
    private readonly Func<uint,ulong,double>? observe;
    private readonly Action<string>? log;
    private readonly ControllerSample[] samples=new ControllerSample[2];
    private readonly AutoResetEvent wake=new(false);
    private readonly CancellationTokenSource cancellation=new();
    private readonly ManualResetEventSlim transitionApplied=new(true);
    private readonly Thread thread;
    private readonly LatencyAccumulator latency=new(1_000_000);
    private readonly Stopwatch lifetime=Stopwatch.StartNew();
    private readonly TimeSpan cpuStart=Process.GetCurrentProcess().TotalProcessorTime;
    private int currentSample,publishedSequence,consumedSequence,requestedEpoch,appliedEpoch,neutralized,faulted;
    private Exception? injectedFailure;
    private long forwarded,missed;
    private uint suppressedButtons;
    private bool disposed;

    public ControllerForwardingEngine(IVirtualControllerSink sink,Func<uint>? capturePacket=null,Func<uint,ulong,double>? observe=null,Action<string>? log=null)
    {
        this.sink=sink;this.capturePacket=capturePacket;this.observe=observe;this.log=log;sink.SubmitNeutral();
        thread=new Thread(Run){IsBackground=true,Name="GSH controller virtualization forwarding",Priority=ThreadPriority.AboveNormal};thread.Start();
    }

    public bool IsNeutralized=>Volatile.Read(ref neutralized)!=0;
    public bool IsAlive=>!disposed&&Volatile.Read(ref faulted)==0&&thread.IsAlive;
    public long ForwardedSamples=>Interlocked.Read(ref forwarded);
    public void Publish(ControllerSample sample)
    {
        int next=1-Volatile.Read(ref currentSample);samples[next]=sample;Volatile.Write(ref currentSample,next);Interlocked.Increment(ref publishedSequence);wake.Set();
    }

    public bool SetNeutralized(bool value,TimeSpan? timeout=null)
    {
        transitionApplied.Reset();Volatile.Write(ref neutralized,value?1:0);int epoch=Interlocked.Increment(ref requestedEpoch);wake.Set();
        return SpinWait.SpinUntil(()=>Volatile.Read(ref appliedEpoch)>=epoch,timeout??TimeSpan.FromSeconds(1));
    }

    public void SuppressHeldButtonsUntilRelease()=>Volatile.Write(ref suppressedButtons,samples[Volatile.Read(ref currentSample)].State.Buttons);
    private ControllerState ForGame(ControllerState state)
    {
        uint suppressed=Volatile.Read(ref suppressedButtons)&state.Buttons;
        Volatile.Write(ref suppressedButtons,suppressed);
        return state with {Buttons=state.Buttons&~suppressed};
    }

    public ForwardingMetrics Snapshot()
    {
        var values=latency.Snapshot();double seconds=Math.Max(.001,lifetime.Elapsed.TotalSeconds);double cpu=(Process.GetCurrentProcess().TotalProcessorTime-cpuStart).TotalSeconds/seconds/Environment.ProcessorCount*100;
        return new(Interlocked.Read(ref forwarded),values.Mean,values.P50,values.P95,values.P99,values.Max,values.Jitter,cpu,Interlocked.Read(ref missed));
    }

    private void Run()
    {
        log?.Invoke("ForwardingStarted");try
        {
            while(!cancellation.IsCancellationRequested)
            {
                wake.WaitOne(1000);if(cancellation.IsCancellationRequested)break;Exception? failure=Interlocked.Exchange(ref injectedFailure,null);if(failure is not null)throw failure;
                ApplyTransition();
                int available=Volatile.Read(ref publishedSequence);if(available==consumedSequence)continue;consumedSequence=available;
                ControllerSample sample=samples[Volatile.Read(ref currentSample)];
                if(Volatile.Read(ref neutralized)!=0){sink.SubmitNeutral();continue;}
                uint before=capturePacket?.Invoke()??0;sink.Submit(ForGame(sample.State));Interlocked.Increment(ref forwarded);
                if(observe is not null){double measured=observe(before,sample.Timestamp);if(double.IsFinite(measured))latency.Add(measured);else Interlocked.Increment(ref missed);}
            }
        }
        catch(Exception ex){Volatile.Write(ref faulted,1);log?.Invoke($"ForwardingFailed {ex.GetType().Name}: {ex.Message}");}
        finally{try{sink.SubmitNeutral();}catch(Exception ex){log?.Invoke($"ForwardingFinalNeutralFailed {ex.GetType().Name}: {ex.Message}");}log?.Invoke("ForwardingStopped "+Snapshot());}
    }

    internal void InjectFailureForTest(Exception exception){injectedFailure=exception;wake.Set();}

    private void ApplyTransition()
    {
        int requested=Volatile.Read(ref requestedEpoch);if(requested==Volatile.Read(ref appliedEpoch))return;
        sink.SubmitNeutral();
        if(Volatile.Read(ref neutralized)==0)
        {
            int available=Volatile.Read(ref publishedSequence);
            if(available!=0)
            {
                ControllerSample latest=samples[Volatile.Read(ref currentSample)];sink.Submit(ForGame(latest.State));Interlocked.Increment(ref forwarded);consumedSequence=available;
            }
        }
        Volatile.Write(ref appliedEpoch,requested);transitionApplied.Set();
    }

    public void Dispose()
    {
        if(disposed)return;disposed=true;cancellation.Cancel();wake.Set();thread.Join(TimeSpan.FromSeconds(3));sink.SubmitNeutral();transitionApplied.Dispose();wake.Dispose();cancellation.Dispose();
    }
}

internal sealed class HidMaestroControllerSink:IVirtualControllerSink
{
    private readonly HMController controller;
    private readonly Dictionary<HMAxis,float> axes;
    public HidMaestroControllerSink(HMController controller,int slot){this.controller=controller;XInputSlot=slot;Id=$"HIDMaestro:XInput:{slot}";axes=HMGamepadStateHelpers.StandardAxes(controller.Profile);}
    public string Id{get;}public int XInputSlot{get;}
    public void Submit(ControllerState input)
    {
        var sticks=controller.Profile.Sticks;var triggers=controller.Profile.Triggers;
        if(sticks.Count>=1){axes[sticks[0].XAxis]=Normalize(input.LeftX);if(sticks[0].YAxis!=HMAxis.None)axes[sticks[0].YAxis]=Normalize(-input.LeftY);}
        if(sticks.Count>=2){axes[sticks[1].XAxis]=Normalize(input.RightX);if(sticks[1].YAxis!=HMAxis.None)axes[sticks[1].YAxis]=Normalize(-input.RightY);}
        if(triggers.Count>=1)axes[triggers[0].Axis]=Math.Clamp(input.LeftTrigger,0,1);if(triggers.Count>=2)axes[triggers[1].Axis]=Math.Clamp(input.RightTrigger,0,1);
        var output=new HMGamepadState{Axes=axes,Buttons=MapButtons(input.Buttons),Hat=MapHat(input.Buttons)};controller.SubmitState(in output);
    }
    public void SubmitNeutral()
    {
        var neutral=HMGamepadStateHelpers.StandardAxes(controller.Profile);
        foreach(var stick in controller.Profile.Sticks){neutral[stick.XAxis]=ControllerVirtualizationInputPolicy.HidMaestroExactXCenter;if(stick.YAxis!=HMAxis.None)neutral[stick.YAxis]=ControllerVirtualizationInputPolicy.HidMaestroExactYCenter;}
        var state=new HMGamepadState{Axes=neutral,Buttons=HMButton.None,Hat=HMHat.None};controller.SubmitState(in state);
    }
    public void Dispose()=>controller.Dispose();
    private static float Normalize(float value)=>Math.Clamp((value+1f)*.5f,0,1);
    private static HMButton MapButtons(uint value)
    {
        HMButton result=HMButton.None;if((value&0x4)!=0)result|=HMButton.A;if((value&0x8)!=0)result|=HMButton.B;if((value&0x10)!=0)result|=HMButton.X;if((value&0x20)!=0)result|=HMButton.Y;
        if((value&0x400)!=0)result|=HMButton.LeftBumper;if((value&0x800)!=0)result|=HMButton.RightBumper;if((value&0x2)!=0)result|=HMButton.Back;if((value&0x1)!=0)result|=HMButton.Start;
        if((value&0x1000)!=0)result|=HMButton.LeftStick;if((value&0x2000)!=0)result|=HMButton.RightStick;return result;
    }
    private static HMHat MapHat(uint value)
    {
        bool up=(value&0x40)!=0,down=(value&0x80)!=0,left=(value&0x100)!=0,right=(value&0x200)!=0;
        if(up&&right)return HMHat.NorthEast;if(down&&right)return HMHat.SouthEast;if(down&&left)return HMHat.SouthWest;if(up&&left)return HMHat.NorthWest;
        if(up)return HMHat.North;if(right)return HMHat.East;if(down)return HMHat.South;if(left)return HMHat.West;return HMHat.None;
    }
}

internal sealed class LatencyAccumulator(int capacity)
{
    private readonly double[] values=new double[capacity];private readonly object gate=new();private int count;
    public void Add(double value){lock(gate){if(count<values.Length)values[count++]=value;}}
    public (double Mean,double P50,double P95,double P99,double Max,double Jitter) Snapshot()
    {
        double[] copy;lock(gate)copy=values.AsSpan(0,count).ToArray();if(copy.Length==0)return default;Array.Sort(copy);double mean=copy.Average();double jitter=Math.Sqrt(copy.Sum(v=>(v-mean)*(v-mean))/copy.Length);
        return(mean,At(copy,.5),At(copy,.95),At(copy,.99),copy[^1],jitter);
    }
    private static double At(double[] values,double percentile)=>values[(int)Math.Round((values.Length-1)*percentile)];
}

internal sealed unsafe class GameInputController:IDisposable
{
    internal const string RedistPath=@"C:\Program Files\Microsoft GameInput\x64\GameInputRedist.dll";
    private const uint KindGamepad=0x00040000,SystemGuide=1,Connected=1,BackgroundInput=0x40,BackgroundGuide=0x80;private const int BlockingEnumeration=2;
    private static readonly Guid InterfaceId=new("20EFC1C7-5D9A-43BA-B26F-B807FA48609C");
    private readonly nint module,instance,device;private readonly ReadingCallback readingCallback;private readonly SystemButtonCallback guideCallback;private readonly Action<string>? log;private ulong readingToken,guideToken;private int guideRegistrationHResult;private Action<ControllerSample>? sink;private bool disposed;
    private GameInputController(nint module,nint instance,nint device,ushort vid,ushort pid,Action<string>? log){this.module=module;this.instance=instance;this.device=device;this.log=log;VendorId=vid;ProductId=pid;readingCallback=OnReading;guideCallback=OnGuide;}
    public ushort VendorId{get;}public ushort ProductId{get;}public string PhysicalDeviceHandle=>$"0x{device:X}";public bool IsGuideCallbackRegistered=>guideRegistrationHResult>=0&&guideToken!=0;public int GuideRegistrationHResult=>guideRegistrationHResult;public ulong GuideRegistrationToken=>guideToken;public event Action<ulong>? GuidePressed;public event Action<bool,ulong>? GuideChanged;public string Identity {get;private init;}="";

    public static GameInputController Open(Action<string>? log=null,string? expectedIdentity=null)
    {
        if(!File.Exists(RedistPath))throw new FileNotFoundException("Microsoft GameInput no está instalado.",RedistPath);
        var runtime=FileVersionInfo.GetVersionInfo(RedistPath);nint module=NativeLibrary.Load(RedistPath);nint export=NativeLibrary.GetExport(module,"GameInputInitialize");var initialize=(delegate* unmanaged[Stdcall]<Guid*,nint*,int>)export;Guid iid=InterfaceId;nint instance=0;int hr=initialize(&iid,&instance);log?.Invoke($"GameInputCreate RESULT={(hr>=0&&instance!=0?"PASS":"FAIL")} HRESULT=0x{hr:X8} Runtime={runtime.FileVersion} Interface={InterfaceId} Instance=0x{instance:X}");if(hr<0||instance==0){NativeLibrary.Free(module);if(hr<0)Marshal.ThrowExceptionForHR(hr);throw new InvalidOperationException("GameInputCreate no devolvió una instancia.");}
        uint focusPolicy=BackgroundInput|BackgroundGuide;((delegate* unmanaged[Stdcall]<nint,uint,void>)Method(instance,16))(instance,focusPolicy);log?.Invoke($"GameInputFocusPolicy BackgroundInput+Guide=0x{focusPolicy:X8}");
        nint device=Enumerate(instance,log,expectedIdentity);if(device==0){Release(instance);NativeLibrary.Free(module);throw new InvalidOperationException("No hay un mando físico GameInput conectado con la identidad requerida.");}
        nint info=0;hr=((delegate* unmanaged[Stdcall]<nint,nint*,int>)Method(device,3))(device,&info);if(hr<0||info==0){Release(device);Release(instance);NativeLibrary.Free(module);throw new InvalidOperationException("GameInput no devolvió identidad del mando físico.");}
        ushort vid=(ushort)Marshal.ReadInt16(info,0),pid=(ushort)Marshal.ReadInt16(info,2);log?.Invoke($"PhysicalGameInput Device=0x{device:X} VID=0x{vid:X4} PID=0x{pid:X4}");var ids=new byte[32];Marshal.Copy(info+20,ids,0,ids.Length);return new(module,instance,device,vid,pid,log){Identity=Convert.ToHexString(ids)};
    }
    public void Start(Action<ControllerSample> target)
    {
        sink=target;nint callback=Marshal.GetFunctionPointerForDelegate(readingCallback);fixed(ulong* token=&readingToken){int hr=((delegate* unmanaged[Stdcall]<nint,nint,uint,nint,nint,ulong*,int>)Method(instance,7))(instance,device,KindGamepad,0,callback,token);Marshal.ThrowExceptionForHR(hr);}log?.Invoke($"PHYSICAL FORWARDING REGISTRATION: PASS Token={readingToken} Device=0x{device:X}");
        nint guide=Marshal.GetFunctionPointerForDelegate(guideCallback);fixed(ulong* token=&guideToken){guideRegistrationHResult=((delegate* unmanaged[Stdcall]<nint,nint,uint,nint,nint,ulong*,int>)Method(instance,9))(instance,device,SystemGuide,0,guide,token);log?.Invoke($"GUIDE REGISTRATION: {(guideRegistrationHResult>=0&&guideToken!=0?"PASS":"FAIL")} HRESULT=0x{guideRegistrationHResult:X8} Token={guideToken} Device=0x{device:X}");Marshal.ThrowExceptionForHR(guideRegistrationHResult);}if(guideToken==0)throw new InvalidOperationException("RegisterSystemButtonCallback no devolvió token Guide.");
    }
    public bool IsConnected=>(ReadDeviceStatus()&1)!=0;
    private uint ReadDeviceStatus()=>((delegate* unmanaged[Stdcall]<nint,uint>)Method(device,5))(device);
    public ulong Timestamp()=>((delegate* unmanaged[Stdcall]<nint,ulong>)Method(instance,3))(instance);
    public double ObserveXInput(int slot,uint before,ulong physicalTimestamp)
    {
        ulong deadline=Timestamp()+3000;
        do{if(XInputApi.TryGetState((uint)slot,out var state)&&state.PacketNumber!=before){ulong observed=Timestamp();return observed>=physicalTimestamp?(observed-physicalTimestamp)/1000d:double.NaN;}Thread.SpinWait(8);}while(Timestamp()<deadline);return double.NaN;
    }
    private void OnReading(ulong token,nint context,nint reading)
    {
        try{ulong timestamp=((delegate* unmanaged[Stdcall]<nint,ulong>)Method(reading,4))(reading);ControllerState state=default;if(((delegate* unmanaged[Stdcall]<nint,ControllerState*,byte>)Method(reading,18))(reading,&state)!=0)sink?.Invoke(new(state,timestamp));}catch{ }
    }
    private void OnGuide(ulong token,nint context,nint callbackDevice,ulong timestamp,uint current,uint previous)
    {
        if(callbackDevice!=device)return;bool pressed=(current&SystemGuide)!=0,wasPressed=(previous&SystemGuide)!=0;
        if(pressed!=wasPressed)GuideChanged?.Invoke(pressed,timestamp);
        if(pressed&&!wasPressed){log?.Invoke($"GUIDE PRESS RECEIVED Device=0x{callbackDevice:X} PhysicalDeviceMatch={callbackDevice==device}");GuidePressed?.Invoke(timestamp);}
        else if(!pressed&&wasPressed)log?.Invoke($"GUIDE RELEASE RECEIVED Device=0x{callbackDevice:X} PhysicalDeviceMatch={callbackDevice==device}");
    }
    private static nint Enumerate(nint instance,Action<string>? log,string? expectedIdentity)
    {
        nint selected=0;DeviceCallback callback=(_,_,candidate,_,current,_)=>{if(selected!=0||candidate==0||(current&Connected)==0)return;nint info=0;int hr=((delegate* unmanaged[Stdcall]<nint,nint*,int>)Method(candidate,3))(candidate,&info);if(hr<0||info==0)return;var ids=new byte[32];Marshal.Copy(info+20,ids,0,ids.Length);if(!ControllerInputRecovery.MatchesIdentity(ids,expectedIdentity))return;_ = ((delegate* unmanaged[Stdcall]<nint,uint>)Method(candidate,1))(candidate);selected=candidate;};
        ulong token=0;nint pointer=Marshal.GetFunctionPointerForDelegate(callback);int result=((delegate* unmanaged[Stdcall]<nint,nint,uint,uint,int,nint,nint,ulong*,int>)Method(instance,8))(instance,0,KindGamepad,Connected,BlockingEnumeration,0,pointer,&token);
        if(token!=0)_=((delegate* unmanaged[Stdcall]<nint,ulong,byte>)Method(instance,12))(instance,token);GC.KeepAlive(callback);if(result<0)log?.Invoke($"GameInput enumeration HRESULT=0x{result:X8}");return selected;
    }
    public void Dispose(){if(disposed)return;disposed=true;nint unregister=Method(instance,12);if(readingToken!=0)_=((delegate* unmanaged[Stdcall]<nint,ulong,byte>)unregister)(instance,readingToken);if(guideToken!=0){_ = ((delegate* unmanaged[Stdcall]<nint,ulong,byte>)unregister)(instance,guideToken);log?.Invoke($"GUIDE UNREGISTERED Token={guideToken}");}Release(device);Release(instance);NativeLibrary.Free(module);GC.KeepAlive(readingCallback);GC.KeepAlive(guideCallback);}
    private static nint Method(nint value,int index)=>Marshal.ReadIntPtr(Marshal.ReadIntPtr(value),index*IntPtr.Size);
    private static void Release(nint value){if(value!=0)_=((delegate* unmanaged[Stdcall]<nint,uint>)Method(value,2))(value);}
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate void ReadingCallback(ulong token,nint context,nint reading);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate void DeviceCallback(ulong token,nint context,nint device,ulong timestamp,uint current,uint previous);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate void SystemButtonCallback(ulong token,nint context,nint device,ulong timestamp,uint current,uint previous);
}

internal static class XInputApi
{
    [DllImport("xinput1_4.dll",EntryPoint="XInputGetState")]private static extern uint GetState(uint index,out XInputState state);
    public static bool TryGetState(uint index,out XInputState state)=>GetState(index,out state)==0;
    public static int[] ConnectedSlots()=>Enumerable.Range(0,4).Where(index=>TryGetState((uint)index,out _)).ToArray();
    public static int WaitForNewSlot(IReadOnlyCollection<int> before,TimeSpan timeout){var watch=Stopwatch.StartNew();do{int slot=ConnectedSlots().FirstOrDefault(value=>!before.Contains(value),-1);if(slot>=0)return slot;Thread.Sleep(20);}while(watch.Elapsed<timeout);throw new InvalidOperationException("HIDMaestro no expuso un nuevo slot XInput.");}
    public static bool IsNeutral(XInputGamepad value)=>value.Buttons==0&&value.LeftTrigger==0&&value.RightTrigger==0&&value.LeftThumbX==0&&value.LeftThumbY==0&&value.RightThumbX==0&&value.RightThumbY==0;
}
[StructLayout(LayoutKind.Sequential)]internal struct XInputState{public uint PacketNumber;public XInputGamepad Gamepad;}
[StructLayout(LayoutKind.Sequential)]internal struct XInputGamepad{public ushort Buttons;public byte LeftTrigger,RightTrigger;public short LeftThumbX,LeftThumbY,RightThumbX,RightThumbY;}
