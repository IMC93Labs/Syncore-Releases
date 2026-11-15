using System.IO;
using System.Runtime.InteropServices;

namespace SynCore.App.Services;

internal interface IPhysicalControllerPresence : IDisposable
{
    bool IsAvailable { get; }
    bool IsConnected { get; }
    IReadOnlyList<ushort> ConnectedProductIds { get; }
    event EventHandler? Changed;
    Task PlayStartupHapticAsync(CancellationToken ct);
}

// Presence and the intro cue only. Reading/forwarding, Guide and gameplay output
// remain owned by their existing providers/helper. ABI: Microsoft GameInput v2.
internal sealed class GameInputPhysicalPresence : IPhysicalControllerPresence
{
    internal const string RuntimePath=@"C:\Program Files\Microsoft GameInput\x64\GameInputRedist.dll";
    private readonly object gate=new();
    private readonly Dictionary<nint,PhysicalControllerIdentity> devices=[];
    private readonly Dictionary<nint,BluetoothControllerLink> bluetoothLinks=[];
    private readonly BluetoothLinkPresence bluetoothPresence=new();
    private readonly DeviceCallback callback;
    private readonly Task initialization;
    private readonly bool xboxOnly;
    private nint module,instance;
    private ulong token;
    private bool disposed;
    private volatile bool available,connected;
    public bool IsAvailable=>available;
    public bool IsConnected=>connected;
    public IReadOnlyList<ushort> ConnectedProductIds { get { lock(gate)return devices.Values.Where(value=>bluetoothPresence.IsPresent(value.Identity)).Select(value=>value.Product).ToArray(); } }
    internal IReadOnlyList<PhysicalControllerIdentity> ConnectedControllers { get { lock(gate)return devices.Values.Where(value=>bluetoothPresence.IsPresent(value.Identity)).ToArray(); } }
    internal sealed record PhysicalControllerIdentity(string Identity,string Path,ushort Vendor,ushort Product);
    internal unsafe string? FindControllerIdentity(string platformString)
    {
        lock(gate)
        {
            if(disposed||!available||instance==0)return null;
            nint device=0;
            fixed(char* text=platformString)
            {
                if(((delegate* unmanaged[Stdcall]<nint,char*,nint*,int>)Method(instance,15))(instance,text,&device)<0||device==0)return null;
            }
            try
            {
                nint info=0;
                if(((delegate* unmanaged[Stdcall]<nint,nint*,int>)Method(device,3))(device,&info)<0||info==0)return null;
                var identity=Marshal.PtrToStructure<DeviceInfoPrefix>(info);
                return Convert.ToHexString(new ReadOnlySpan<byte>(identity.DeviceIds,32));
            }
            finally{Release(device);}
        }
    }
    public event EventHandler? Changed;

    internal GameInputPhysicalPresence(bool xboxOnly=true){this.xboxOnly=xboxOnly;callback=OnDevice;initialization=Task.Run(Initialize);}
    private unsafe void Initialize()
    {
        try
        {
            if(!File.Exists(RuntimePath))return;
            module=NativeLibrary.Load(RuntimePath);
            var create=(delegate* unmanaged[Stdcall]<Guid*,nint*,int>)NativeLibrary.GetExport(module,"GameInputInitialize");
            var iid=new Guid("20EFC1C7-5D9A-43BA-B26F-B807FA48609C");nint created=0;
            Marshal.ThrowExceptionForHR(create(&iid,&created));instance=created;
            if(instance==0)throw new InvalidOperationException("GameInput no devolvió instancia.");
            ((delegate* unmanaged[Stdcall]<nint,uint,void>)Method(instance,16))(instance,0x40);
            available=true;
            ulong registered=0;
            // Keep the registration alive; blocking enumeration includes devices already on.
            int hr=((delegate* unmanaged[Stdcall]<nint,nint,uint,uint,int,nint,nint,ulong*,int>)Method(instance,8))
                (instance,0,0x40000,1,2,0,Marshal.GetFunctionPointerForDelegate(callback),&registered);
            token=registered;Marshal.ThrowExceptionForHR(hr);
            ControllerRuntimeDiagnostics.Write("Presence","GameInput callback registered; initial enumeration complete");
            Changed?.Invoke(this,EventArgs.Empty);
        }
        catch(Exception ex)
        {
            available=false;ControllerRuntimeDiagnostics.Write("Presence",$"GameInput unavailable; fallback retained; error={ex.GetType().Name}");
            Changed?.Invoke(this,EventArgs.Empty);
        }
    }

    internal static bool IsPhysicalXbox(ushort vendor,int family,string name,string path)
        =>vendor==0x045E&&family is 1 or 2 or 3
        &&!new[]{"HIDMaestro","ViGEm","Virtual"}.Any(value=>name.Contains(value,StringComparison.OrdinalIgnoreCase)||path.Contains(value,StringComparison.OrdinalIgnoreCase));

    private unsafe void OnDevice(ulong registration,nint context,nint device,ulong timestamp,uint current,uint previous)
    {
        try
        {
            if(device==0)return;
            lock(gate)
            {
                if(disposed)return;
                if((current&1)!=0)
                {
                    if(devices.ContainsKey(device))return;
                    nint info=0;
                    if(((delegate* unmanaged[Stdcall]<nint,nint*,int>)Method(device,3))(device,&info)<0||info==0)return;
                    var identity=Marshal.PtrToStructure<DeviceInfoPrefix>(info);
                    var name=Marshal.PtrToStringUTF8(identity.DisplayName)??"";var path=Marshal.PtrToStringUTF8(identity.PnpPath)??"";
                    if(xboxOnly)
                    {
                        if(!IsPhysicalXbox(identity.Vendor,identity.Family,name,path))return;
                    }
                    else if(identity.Family is not (1 or 2 or 3)||new[]{"HIDMaestro","ViGEm","Virtual"}.Any(value=>name.Contains(value,StringComparison.OrdinalIgnoreCase)||path.Contains(value,StringComparison.OrdinalIgnoreCase)))return;
                    var deviceId=Convert.ToHexString(new ReadOnlySpan<byte>(identity.DeviceIds,32));
                    AddRef(device);var physical=new PhysicalControllerIdentity(deviceId,path,identity.Vendor,identity.Product);devices.Add(device,physical);
                    _=Task.Run(()=>ObserveBluetoothAsync(device,physical));
                    ControllerRuntimeDiagnostics.Write("Presence",$"physical connected; source=GameInput; device=0x{device:X}; vid=045E; pid={identity.Product:X4}; family={identity.Family}; nativeTimestampUs={timestamp}; callbackLagMs={(((delegate* unmanaged[Stdcall]<nint,ulong>)Method(instance,3))(instance)-timestamp)/1000d:0.000}");
                }
                else
                {
                    if(!devices.Remove(device,out var removed))return;
                    bluetoothPresence.Remove(removed.Identity);
                    if(bluetoothLinks.Remove(device,out var link))_=Task.Run(link.Dispose);
                    Release(device);
                    ControllerRuntimeDiagnostics.Write("Presence",$"physical disconnected; source=GameInput; device=0x{device:X}; nativeTimestampUs={timestamp}");
                }
                connected=devices.Values.Any(value=>bluetoothPresence.IsPresent(value.Identity));
                Changed?.Invoke(this,EventArgs.Empty);
            }
        }
        catch(Exception ex){ControllerRuntimeDiagnostics.Write("Presence",$"callback error={ex.GetType().Name}");}
    }

    private async Task ObserveBluetoothAsync(nint device,PhysicalControllerIdentity identity)
    {
        BluetoothControllerLink? link=null;
        try
        {
            link=await BluetoothControllerLink.OpenAsync(identity.Path);if(link is null)return;
            lock(gate)
            {
                if(disposed||!devices.TryGetValue(device,out var current)||!ReferenceEquals(current,identity)){link.Dispose();return;}
                bluetoothLinks[device]=link;var observed=link;
                void Update()
                {
                    lock(gate)
                    {
                        if(disposed||!bluetoothLinks.TryGetValue(device,out var active)||!ReferenceEquals(active,observed))return;
                        bluetoothPresence.Observe(identity.Identity,observed.IsConnected);
                        var next=devices.Values.Any(value=>bluetoothPresence.IsPresent(value.Identity));
                        ControllerRuntimeDiagnostics.Write("Presence",$"Bluetooth link confirmed; connected={observed.IsConnected}; remainingPhysicalControllers={devices.Values.Count(value=>bluetoothPresence.IsPresent(value.Identity))}");
                        if(next==connected)return;connected=next;Changed?.Invoke(this,EventArgs.Empty);
                    }
                }
                link.Changed+=(_,_)=>Update();Update();
            }
        }
        catch(Exception error){link?.Dispose();ControllerRuntimeDiagnostics.Write("Presence",$"Bluetooth link observer unavailable; GameInput retained; error={error.GetType().Name}");}
    }

    public async Task PlayStartupHapticAsync(CancellationToken ct)
    {
        RumbleTarget? target;
        lock(gate)
        {
            if(disposed||devices.Count==0)return;
            target=new RumbleTarget(instance,devices.Keys.First());
        }
        using(target)
        {
            ControllerRuntimeDiagnostics.Write("Haptics","intro cue started; source=GameInput; pattern=400/60/850ms; gameplay=false");
            await new XInputStartupVibrationPattern((_,left,right)=>target.Write(left,right)).PlayAsync(0,ct);
        }
    }

    public void Dispose()
    {
        lock(gate){if(disposed)return;disposed=true;}
        // Unregister outside gate: it drains an in-flight native callback.
        if(initialization.IsCompleted)ReleaseResources();
        else _=initialization.ContinueWith(_=>ReleaseResources(),CancellationToken.None,TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
    }
    private unsafe void ReleaseResources()
    {
        if(instance!=0&&token!=0)_=((delegate* unmanaged[Stdcall]<nint,ulong,byte>)Method(instance,12))(instance,token);
        BluetoothControllerLink[] links;
        lock(gate){links=bluetoothLinks.Values.ToArray();bluetoothLinks.Clear();foreach(var device in devices.Keys)Release(device);devices.Clear();connected=false;available=false;}
        foreach(var link in links)link.Dispose();
        Release(instance);if(module!=0)NativeLibrary.Free(module);GC.KeepAlive(callback);
    }
    private sealed class RumbleTarget : IDisposable
    {
        private readonly nint instance,device,module;
        internal RumbleTarget(nint instance,nint device){module=NativeLibrary.Load(RuntimePath);this.instance=instance;this.device=device;AddRef(instance);AddRef(device);}
        internal unsafe uint Write(ushort left,ushort right)
        {
            if((((delegate* unmanaged[Stdcall]<nint,uint>)Method(device,5))(device)&1)==0)return 1167;
            var motors=new Rumble{Low=left/(float)ushort.MaxValue,High=right/(float)ushort.MaxValue};
            ((delegate* unmanaged[Stdcall]<nint,Rumble*,void>)Method(device,9))(device,&motors);
            return 0;
        }
        public void Dispose(){Release(device);Release(instance);NativeLibrary.Free(module);}
    }
    private static nint Method(nint value,int index)=>Marshal.ReadIntPtr(Marshal.ReadIntPtr(value),index*IntPtr.Size);
    private static unsafe void AddRef(nint value)=>_ = ((delegate* unmanaged[Stdcall]<nint,uint>)Method(value,1))(value);
    private static unsafe void Release(nint value){if(value!=0)_=((delegate* unmanaged[Stdcall]<nint,uint>)Method(value,2))(value);}
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]private delegate void DeviceCallback(ulong token,nint context,nint device,ulong timestamp,uint current,uint previous);
    [StructLayout(LayoutKind.Sequential)]private struct Rumble{public float Low,High,LeftTrigger,RightTrigger;}
    [StructLayout(LayoutKind.Sequential)]internal unsafe struct DeviceInfoPrefix
    {
        public ushort Vendor,Product,Revision,UsagePage,UsageId;
        public fixed ushort Versions[8];public fixed byte DeviceIds[64];
        public int Family;public uint SupportedInput,SupportedRumble,SupportedButtons;
        public Guid Container;public nint DisplayName,PnpPath;
    }
}
