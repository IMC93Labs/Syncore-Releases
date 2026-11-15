using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace SynCore.App.Services;

internal sealed record GameDisplayMode(string Device, int Width, int Height, int Bits, int Orientation, int Flags, int X, int Y, int Hz);
internal sealed record RateTarget(int Pid, long StartTicks, string Executable);
internal interface IGameRateBackend
{
    bool Alive(RateTarget target);
    GameDisplayMode? Display(RateTarget target);
    int[] Frequencies(GameDisplayMode current);
    GameDisplayMode Current(string device);
    void SetDisplay(GameDisplayMode mode);
    int ReadFps(string executable);
    void SetFps(string executable, int limit);
    string? ProfileHash(string executable)=>null;
    void RemoveCreatedProfile(string executable,string hash){}
}

// Uses the installed RTSS SDK; no RTSS binaries or SDK source are redistributed.
internal sealed class WindowsGameRateBackend : IGameRateBackend
{
    [StructLayout(LayoutKind.Explicit, Size=220)] private struct DevMode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(72)] public uint Fields;
        [FieldOffset(76)] public int X;
        [FieldOffset(80)] public int Y;
        [FieldOffset(84)] public int Orientation;
        [FieldOffset(168)] public int Bits;
        [FieldOffset(172)] public int Width;
        [FieldOffset(176)] public int Height;
        [FieldOffset(180)] public int Flags;
        [FieldOffset(184)] public int Hz;
    }
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)] private struct MonitorInfo
    {
        public int Size, Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom, Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst=32)] public string Device;
    }
    private delegate bool EnumWindow(nint hwnd,nint data);
    [StructLayout(LayoutKind.Sequential)]private struct WindowRect{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")]private static extern bool GetWindowRect(nint hwnd,out WindowRect rect);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindow callback,nint data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd,out int pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd,int command);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint hwnd,uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor,ref MonitorInfo info);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="EnumDisplaySettingsW")] private static extern bool EnumDisplaySettings(string device,int index,ref DevMode mode);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,EntryPoint="ChangeDisplaySettingsExW")] private static extern int ChangeDisplaySettingsEx(string device,ref DevMode mode,nint hwnd,uint flags,nint parameter);
    [DllImport("kernel32.dll",SetLastError=true)] private static extern nint OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(nint process,out long creation,out long exit,out long kernel,out long user);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] private static extern bool QueryFullProcessImageName(nint process,int flags,System.Text.StringBuilder name,ref int size);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    internal static RateTarget? Resolve(int pid,DateTimeOffset started)
    {
        var handle=OpenProcess(0x1000,false,pid);if(handle==0)return null;
        try
        {
            if(!GetProcessTimes(handle,out var creation,out var exit,out _,out _)||exit!=0||Math.Abs((DateTime.FromFileTimeUtc(creation)-started.UtcDateTime).TotalSeconds)>=1)return null;
            var name=new System.Text.StringBuilder(32768);var size=name.Capacity;
            return QueryFullProcessImageName(handle,0,name,ref size)?new(pid,creation,name.ToString()):null;
        }finally{CloseHandle(handle);}
    }
    public bool Alive(RateTarget target)
    {
        var handle=OpenProcess(0x1000,false,target.Pid);if(handle==0)return false;
        try{return GetProcessTimes(handle,out var creation,out var exit,out _,out _)&&creation==target.StartTicks&&exit==0;}finally{CloseHandle(handle);}
    }
    public GameDisplayMode? Display(RateTarget target)
    {
        nint window=0;long area=0;
        EnumWindows((hwnd,_)=>{GetWindowThreadProcessId(hwnd,out var pid);if(pid==target.Pid&&IsWindowVisible(hwnd)&&GetWindow(hwnd,4)==0&&GetWindowRect(hwnd,out var rect)){var candidate=(long)Math.Max(0,rect.Right-rect.Left)*Math.Max(0,rect.Bottom-rect.Top);if(candidate>area){window=hwnd;area=candidate;}}return true;},0);
        if(window==0)return null;
        var monitor=MonitorFromWindow(window,0);var info=new MonitorInfo{Size=Marshal.SizeOf<MonitorInfo>(),Device=""};
        return monitor!=0&&GetMonitorInfo(monitor,ref info)?Current(info.Device):null;
    }
    private static GameDisplayMode Convert(string device,DevMode m)=>new(device,m.Width,m.Height,m.Bits,m.Orientation,m.Flags,m.X,m.Y,m.Hz);
    public GameDisplayMode Current(string device)
    {
        var mode=new DevMode{Size=220};if(!EnumDisplaySettings(device,-1,ref mode))throw new Win32Exception("No se puede consultar el monitor del juego.");return Convert(device,mode);
    }
    internal static bool SameGeometry(GameDisplayMode a,GameDisplayMode b)=>a.Device==b.Device&&a.Width==b.Width&&a.Height==b.Height&&a.Bits==b.Bits&&a.Orientation==b.Orientation&&a.Flags==b.Flags&&a.X==b.X&&a.Y==b.Y;
    public int[] Frequencies(GameDisplayMode current)
    {
        var result=new SortedSet<int>();
        for(int i=0;i<4096;i++){var mode=new DevMode{Size=220};if(!EnumDisplaySettings(current.Device,i,ref mode))break;var candidate=Convert(current.Device,mode) with{X=current.X,Y=current.Y};if(SameGeometry(current,candidate)&&candidate.Hz>1)result.Add(candidate.Hz);}
        return result.ToArray();
    }
    public void SetDisplay(GameDisplayMode desired)
    {
        var current=Current(desired.Device);
        if(!SameGeometry(current,desired)||!Frequencies(current).Contains(desired.Hz))throw new InvalidOperationException("El monitor o su resolución han cambiado; no se aplica el modo.");
        var mode=new DevMode{Size=220};if(!EnumDisplaySettings(desired.Device,-1,ref mode))throw new InvalidOperationException("Monitor desconectado.");
        mode.Hz=desired.Hz;mode.Fields=0x400000; // Only DM_DISPLAYFREQUENCY, no registry writes.
        var error=ChangeDisplaySettingsEx(desired.Device,ref mode,0,2,0);if(error!=0)throw new InvalidOperationException($"Windows rechaza esta frecuencia ({error}).");
        error=ChangeDisplaySettingsEx(desired.Device,ref mode,0,4,0);if(error!=0)throw new InvalidOperationException($"Windows no aplicó la frecuencia ({error}).");
        if(Current(desired.Device)!=desired)throw new InvalidOperationException("La frecuencia aplicada no coincide con el readback.");
    }
    #if SYNCORE_RATE_PROBE
    internal static string RtssRoot=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"RivaTuner Statistics Server");
    private static string ProfilePath(string executable)=>Path.Combine(RtssRoot,"Profiles",Path.GetFileName(executable)+".cfg");
    public string? ProfileHash(string executable)=>File.Exists(ProfilePath(executable))?System.Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(ProfilePath(executable)))):null;
    public void RemoveCreatedProfile(string executable,string hash)
    {
        if(ProfileHash(executable)!=hash)throw new InvalidOperationException("El perfil RTSS cambió externamente; se conserva para revisión.");
        using var mutex=new Mutex(false,@"Local\SYNCORE.RTSS.ProfileAccess");var held=false;nint module=0;
        try
        {
            try{held=mutex.WaitOne(TimeSpan.FromSeconds(3));}catch(AbandonedMutexException){held=true;}
            if(!held)throw new TimeoutException("RTSS ocupado.");
            if(ProfileHash(executable)!=hash)throw new InvalidOperationException("El perfil RTSS cambió externamente.");
            module=NativeLibrary.Load(Path.Combine(RtssRoot,"RTSSHooks64.dll"));Export<Profile>(module,"DeleteProfile")(Path.GetFileName(executable));Export<Update>(module,"UpdateProfiles")();
            if(ProfileHash(executable)!=null)throw new IOException("RTSS no retiró el perfil temporal.");
        }finally{if(module!=0)NativeLibrary.Free(module);if(held)mutex.ReleaseMutex();}
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl,CharSet=CharSet.Ansi)] private delegate void Profile(string name);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl,CharSet=CharSet.Ansi)] private delegate bool Property(string name,ref uint value,uint size);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void Update();
    private static T Export<T>(nint module,string name)where T:Delegate=>Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(module,name));
    private static int ProfileOperation(string executable,int? limit)
    {
        var name=Path.GetFileName(executable);
        if(!Path.IsPathFullyQualified(executable)||!name.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||name.Any(c=>c>127)||name.Contains(','))throw new InvalidOperationException("RTSS no admite esta identidad de ejecutable.");
        if(!Process.GetProcessesByName("RTSS").Any())throw new InvalidOperationException("Inicia RTSS para usar el limitador; no se instala ni inicia automáticamente.");
        using var mutex=new Mutex(false,@"Local\SYNCORE.RTSS.ProfileAccess");bool held=false;nint module=0;
        try
        {
            try{held=mutex.WaitOne(TimeSpan.FromSeconds(3));}catch(AbandonedMutexException){held=true;}if(!held)throw new TimeoutException("RTSS ocupado.");
            module=NativeLibrary.Load(Path.Combine(RtssRoot,"RTSSHooks64.dll"));
            var load=Export<Profile>(module,"LoadProfile");var save=Export<Profile>(module,"SaveProfile");var get=Export<Property>(module,"GetProfileProperty");var set=Export<Property>(module,"SetProfileProperty");var update=Export<Update>(module,"UpdateProfiles");
            load(name);uint denominator=1,value=0;
            if(!get("FramerateLimit",ref value,4))throw new InvalidOperationException("RTSS no ofrece FramerateLimit.");
            if(get("FramerateLimitDenominator",ref denominator,4)&&denominator>1)throw new InvalidOperationException("Perfil RTSS fraccional: se conserva sin modificar.");
            if(limit is {} requested)
            {
                if(requested is <0 or >1000)throw new ArgumentOutOfRangeException(nameof(limit));value=(uint)requested;
                if(!set("FramerateLimit",ref value,4))throw new InvalidOperationException("RTSS rechazó el límite.");save(name);update();if(!File.Exists(ProfilePath(executable)))throw new IOException("RTSS no guardó el perfil por juego.");load(name);value=uint.MaxValue;
                if(!get("FramerateLimit",ref value,4)||value!=requested)throw new InvalidOperationException("RTSS no confirmó el perfil guardado.");
            }
            return checked((int)value);
        }
        finally{if(module!=0)NativeLibrary.Free(module);if(held)mutex.ReleaseMutex();}
    }
    public int ReadFps(string executable)=>ProfileOperation(executable,null);
    public void SetFps(string executable,int limit)=>ProfileOperation(executable,limit);
    #else
    public int ReadFps(string executable)=>throw new InvalidOperationException("Limitador FPS no disponible: backend sin validación de aplicación real.");
    public void SetFps(string executable,int limit)=>throw new InvalidOperationException("Limitador FPS no disponible: no se modifican perfiles RTSS.");
    #endif
}

internal sealed record GameRateLease(RateTarget Target,int OwnerPid,long OwnerStart, int? OriginalFps=null,int? AppliedFps=null,GameDisplayMode? OriginalDisplay=null,GameDisplayMode? AppliedDisplay=null,DateTimeOffset? ConfirmBefore=null,bool CreatedProfile=false,string? AppliedProfileHash=null);

// Shared with the independent recovery process. Writes are journaled before touching Windows/RTSS.
internal sealed class GameRateTransaction(string journal,IGameRateBackend backend)
{
    private string MutexName=>@"Local\SYNCORE.Rates."+Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(journal).ToUpperInvariant())));
    internal T Locked<T>(Func<T> action)
    {
        using var mutex=new Mutex(false,MutexName);bool held=false;
        try{try{held=mutex.WaitOne(TimeSpan.FromSeconds(5));}catch(AbandonedMutexException){held=true;}if(!held)throw new TimeoutException("Recuperación de rendimiento ocupada.");return action();}finally{if(held)mutex.ReleaseMutex();}
    }
    internal GameRateLease? Read()=>File.Exists(journal)?JsonSerializer.Deserialize<GameRateLease>(File.ReadAllText(journal)):null;
    internal void Save(GameRateLease value){Directory.CreateDirectory(Path.GetDirectoryName(journal)!);File.WriteAllText(journal+".tmp",JsonSerializer.Serialize(value));File.Move(journal+".tmp",journal,true);}
    internal void ApplyFps(GameRateLease seed,int value)=>Locked(()=>
    {
        var lease=Existing(seed);if(!backend.Alive(seed.Target))throw new InvalidOperationException("El renderer ya no está activo.");
        var original=lease.OriginalFps??backend.ReadFps(seed.Target.Executable);lease=lease with{OriginalFps=original,AppliedFps=value,CreatedProfile=lease.OriginalFps is null?backend.ProfileHash(seed.Target.Executable) is null:lease.CreatedProfile};Save(lease);
        try{backend.SetFps(seed.Target.Executable,value);lease=lease with{AppliedProfileHash=backend.ProfileHash(seed.Target.Executable)};Save(lease);}catch{RestoreCore(lease);throw;}return true;
    });
    internal void ApplyHz(GameRateLease seed,int hz)=>Locked(()=>
    {
        var lease=Existing(seed);if(!backend.Alive(seed.Target))throw new InvalidOperationException("El renderer ya no está activo.");
        var current=backend.Display(seed.Target)??throw new InvalidOperationException("No se identifica el monitor del juego.");
        if(lease.OriginalDisplay is {} previous&&!WindowsGameRateBackend.SameGeometry(previous,current))throw new InvalidOperationException("El juego ha cambiado de monitor o resolución.");
        if(!backend.Frequencies(current).Contains(hz))throw new InvalidOperationException("Frecuencia no soportada.");
        lease=lease with{OriginalDisplay=lease.OriginalDisplay??current,AppliedDisplay=current with{Hz=hz},ConfirmBefore=DateTimeOffset.UtcNow.AddSeconds(15)};Save(lease);
        try{backend.SetDisplay(lease.AppliedDisplay!);}catch{RestoreCore(lease);throw;}return true;
    });
    private GameRateLease Existing(GameRateLease seed){var existing=Read();if(existing is not null&&existing.Target!=seed.Target)throw new InvalidOperationException("Otra sesión conserva cambios pendientes de restauración.");return existing??seed;}
    internal void ConfirmHz()=>Locked(()=>{var lease=Read()??throw new InvalidOperationException("Sin cambio pendiente.");if(lease.ConfirmBefore is not {} deadline||DateTimeOffset.UtcNow>=deadline||lease.AppliedDisplay is null||backend.Current(lease.AppliedDisplay.Device)!=lease.AppliedDisplay)throw new InvalidOperationException("El cambio de Hz ya no se puede confirmar.");Save(lease with{ConfirmBefore=null});return true;});
    internal void Restore()=>Locked(()=>{if(Read() is {} lease)RestoreCore(lease);return true;});
    internal void RevertHz()=>Locked(()=>{if(Read() is {} lease&&lease.ConfirmBefore is not null)RevertHzCore(lease);return true;});
    private bool RevertHzCore(GameRateLease lease)
    {
        if(lease.OriginalDisplay is {} original&&lease.AppliedDisplay is {} applied&&backend.Current(applied.Device)==applied)backend.SetDisplay(original);
        lease=lease with{OriginalDisplay=null,AppliedDisplay=null,ConfirmBefore=null};
        if(lease.OriginalFps is null){File.Delete(journal);return false;}Save(lease);return true;
    }
    private void RestoreCore(GameRateLease lease)
    {
        // External changes are preserved. An unsuccessful rollback retains the journal for retry.
        if(lease.OriginalDisplay is {} original&&lease.AppliedDisplay is {} applied&&backend.Current(applied.Device)==applied)backend.SetDisplay(original);
        if(lease.OriginalFps is {} fps&&lease.AppliedFps is {} limit&&backend.ReadFps(lease.Target.Executable)==limit)
        {
            if(lease.CreatedProfile&&lease.AppliedProfileHash is {} hash)backend.RemoveCreatedProfile(lease.Target.Executable,hash);
            else backend.SetFps(lease.Target.Executable,fps);
        }
        File.Delete(journal);
    }
    internal bool RecoverIfNeeded(DateTimeOffset now)=>Locked(()=>
    {
        if(Read() is not {} lease)return false;
        if(!backend.Alive(lease.Target)||!OwnerAlive(lease)){RestoreCore(lease);return false;}
        if(lease.ConfirmBefore is {} deadline&&now>=deadline)
        {
            return RevertHzCore(lease);
        }
        return true;
    });
    private static bool OwnerAlive(GameRateLease lease){try{using var process=Process.GetProcessById(lease.OwnerPid);return !process.HasExited&&process.StartTime.ToUniversalTime().Ticks==lease.OwnerStart;}catch{return false;}}
}
