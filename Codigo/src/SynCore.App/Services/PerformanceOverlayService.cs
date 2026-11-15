using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Diagnostics;

namespace SynCore.App.Services;

internal sealed record PerformanceHotkey(byte VirtualKey,bool Control=false,bool Shift=false,bool Alt=false)
{
    public string Display=>string.Join("+",new[]{Control?"Ctrl":null,Shift?"Shift":null,Alt?"Alt":null,VirtualKey is >=0x70 and <=0x87?$"F{VirtualKey-0x6F}":((char)VirtualKey).ToString()}.Where(value=>value is not null));
}
internal sealed record PerformanceOverlayStatus(bool Available,bool Configured,PerformanceHotkey? Hotkey,string Message,string? RawConfiguration=null,string? RtssRoot=null);
internal sealed record PerformanceOverlayToggleResult(bool Sent,string Message);
internal sealed record RtssOsdToggleResult(bool ApiAvailable,bool Sent,uint? FlagsBefore,uint? FlagsAfter,string? DllPath,string Message);

internal interface IPerformanceHotkeySender { Task<bool> SendAsync(PerformanceHotkey hotkey,CancellationToken ct=default); }
internal interface IRtssOsdController { Task<RtssOsdToggleResult> ToggleAsync(string rtssRoot,CancellationToken ct=default);Task<RtssOsdToggleResult> SetVisibleAsync(string rtssRoot,bool visible,CancellationToken ct=default); }
internal interface IPerformanceOverlayService
{
    PerformanceOverlayStatus Inspect(string configuredHotkey);
    Task<PerformanceOverlayToggleResult> ToggleAsync(bool enabled,bool gameRunning,string configuredHotkey,CancellationToken ct=default);
    Task<PerformanceOverlayToggleResult> SetVisibleAsync(bool visible,string configuredHotkey,CancellationToken ct=default);
}

internal sealed class PerformanceOverlayService(IPerformanceHotkeySender sender,IReadOnlyList<string>? afterburnerRoots=null,IReadOnlyList<string>? rtssRoots=null,Func<string,bool>? isProcessRunning=null,IRtssOsdController? rtssOsdController=null):IPerformanceOverlayService
{
    internal const string Automatic="Automático";
    private readonly IReadOnlyList<string> afterburner=afterburnerRoots??[Environment.ExpandEnvironmentVariables(@"%ProgramFiles(x86)%\MSI Afterburner"),Environment.ExpandEnvironmentVariables(@"%ProgramFiles%\MSI Afterburner")];
    private readonly IReadOnlyList<string> rtss=rtssRoots??[Environment.ExpandEnvironmentVariables(@"%ProgramFiles(x86)%\RivaTuner Statistics Server"),Environment.ExpandEnvironmentVariables(@"%ProgramFiles%\RivaTuner Statistics Server")];
    private readonly Func<string,bool> processRunning=isProcessRunning??IsProcessRunning;
    private readonly IRtssOsdController directRtss=rtssOsdController??new WindowsRtssOsdController();
    internal static PerformanceOverlayStatus InspectLocal(string configuredHotkey)=>new PerformanceOverlayService(new WindowsPerformanceHotkeySender()).Inspect(configuredHotkey);
    public PerformanceOverlayStatus Inspect(string configuredHotkey)
    {
        var abRoot=afterburner.FirstOrDefault(path=>File.Exists(Path.Combine(path,"MSIAfterburner.exe")));var rtssRoot=rtss.FirstOrDefault(path=>File.Exists(Path.Combine(path,"RTSS.exe")));
        if(abRoot is null||rtssRoot is null)return new(false,false,null,"MSI Afterburner y RTSS no están disponibles en este equipo.");
        if(!processRunning("MSIAfterburner")||!processRunning("RTSS"))return new(true,false,null,"MSI Afterburner y RTSS deben estar en ejecución para usar el overlay.");
        PerformanceHotkey? hotkey=null;string? rawConfiguration=null;var automatic=string.IsNullOrWhiteSpace(configuredHotkey)||configuredHotkey.Equals(Automatic,StringComparison.OrdinalIgnoreCase);
        if(automatic)
        {
            foreach(var file in new[]{Path.Combine(abRoot,"Profiles","MSIAfterburner.cfg"),Path.Combine(abRoot,"MSIAfterburner.cfg")})
                if(File.Exists(file)&&(hotkey=ReadAfterburnerHotkey(file,out rawConfiguration)) is not null)break;
        }
        else hotkey=ParseDisplayHotkey(configuredHotkey);
        return hotkey is null?new(true,false,null,"Afterburner y RTSS detectados. El mando controla el OSD directamente cuando la API de RTSS está disponible.",rawConfiguration,rtssRoot):new(true,true,hotkey,"Afterburner y RTSS detectados. La tecla configurada solo se usará como compatibilidad si la API directa no está disponible.",rawConfiguration,rtssRoot);
    }
    public async Task<PerformanceOverlayToggleResult> ToggleAsync(bool enabled,bool gameRunning,string configuredHotkey,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();if(!enabled){ControllerRuntimeDiagnostics.Write("RTSS","gate=disabled");return new PerformanceOverlayToggleResult(false,"Integración desactivada.");}if(!gameRunning){ControllerRuntimeDiagnostics.Write("RTSS","gate=no-active-game");return new PerformanceOverlayToggleResult(false,"No hay un juego en ejecución.");}
        var status=Inspect(configuredHotkey);ControllerRuntimeDiagnostics.Write("RTSS",$"toggleAttempt; available={status.Available}; directApiPreferred={status.RtssRoot is not null}; fallbackConfigured={status.Configured}");if(!status.Available)return new PerformanceOverlayToggleResult(false,status.Message);
        if(status.RtssRoot is not null)
        {
            var direct=await directRtss.ToggleAsync(status.RtssRoot,ct).ConfigureAwait(false);ControllerRuntimeDiagnostics.Write("RTSS",$"directToggle; apiAvailable={direct.ApiAvailable}; success={direct.Sent}; visibleBefore={(direct.FlagsBefore is uint visibleBefore&&(visibleBefore&WindowsRtssOsdController.OsdVisibleFlag)!=0)}; visibleAfter={(direct.FlagsAfter is uint visibleAfter&&(visibleAfter&WindowsRtssOsdController.OsdVisibleFlag)!=0)}; message={direct.Message}");
            if(direct.Sent)return new PerformanceOverlayToggleResult(true,"Overlay de RTSS alternado directamente.");
            if(direct.ApiAvailable)return new PerformanceOverlayToggleResult(false,direct.Message);
        }
        if(!status.Configured||status.Hotkey is null)return new PerformanceOverlayToggleResult(false,status.Message);
        var sent=await sender.SendAsync(status.Hotkey,ct).ConfigureAwait(false);ControllerRuntimeDiagnostics.Write("RTSS",$"hotkeyFallback; success={sent}");return sent?new PerformanceOverlayToggleResult(true,"Compatibilidad de RTSS activada mediante la tecla configurada."):new PerformanceOverlayToggleResult(false,"Windows no pudo enviar la tecla de compatibilidad de RTSS.");
    }
    public async Task<PerformanceOverlayToggleResult> SetVisibleAsync(bool visible,string configuredHotkey,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();var status=Inspect(configuredHotkey);if(status.RtssRoot is null)return new(false,status.Message);
        var result=await directRtss.SetVisibleAsync(status.RtssRoot,visible,ct).ConfigureAwait(false);ControllerRuntimeDiagnostics.Write("RTSS",$"visibilitySet; desired={visible}; success={result.Sent}; before={result.FlagsBefore}; after={result.FlagsAfter}");
        return new(result.Sent,result.Message);
    }
    internal static PerformanceHotkey? ReadAfterburnerHotkey(string file)=>ReadAfterburnerHotkey(file,out _);
    internal static PerformanceHotkey? ReadAfterburnerHotkey(string file,out string? rawConfiguration)
    {
        rawConfiguration=null;
        try
        {
            var line=File.ReadLines(file).FirstOrDefault(value=>value.TrimStart().StartsWith("OSDToggleHotkey",StringComparison.OrdinalIgnoreCase));if(line is null)return null;rawConfiguration=line.Trim();
            var raw=line[(line.IndexOf('=')+1)..].Trim().TrimEnd('h','H');if(!uint.TryParse(raw,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out var value)||value==0)return null;
            var key=(byte)(value&0xFF);var modifiers=(byte)((value>>8)&0xFF);return key==0?null:new(key,(modifiers&2)!=0,(modifiers&1)!=0,(modifiers&4)!=0);
        }
        catch(IOException){return null;}catch(UnauthorizedAccessException){return null;}
    }
    internal static PerformanceHotkey? ParseDisplayHotkey(string value)
    {
        var parts=value.Split('+',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);if(parts.Length==0)return null;var keyText=parts[^1];byte key;
        if(keyText.Length>1&&keyText[0] is 'F' or 'f'&&int.TryParse(keyText[1..],out var function)&&function is >=1 and <=24)key=(byte)(0x6F+function);
        else if(keyText.Length==1&&char.IsLetterOrDigit(keyText[0]))key=(byte)char.ToUpperInvariant(keyText[0]);else return null;
        return new(key,parts[..^1].Any(part=>part.Equals("Ctrl",StringComparison.OrdinalIgnoreCase)||part.Equals("Control",StringComparison.OrdinalIgnoreCase)),parts[..^1].Any(part=>part.Equals("Shift",StringComparison.OrdinalIgnoreCase)),parts[..^1].Any(part=>part.Equals("Alt",StringComparison.OrdinalIgnoreCase)));
    }
    private static bool IsProcessRunning(string name)
    {
        foreach(var process in Process.GetProcessesByName(name)){process.Dispose();return true;}
        return false;
    }
}

internal sealed class WindowsRtssOsdController:IRtssOsdController
{
    internal const uint OsdVisibleFlag=0x00000001;
    public Task<RtssOsdToggleResult> ToggleAsync(string rtssRoot,CancellationToken ct=default)=>ChangeAsync(rtssRoot,null,ct);
    public Task<RtssOsdToggleResult> SetVisibleAsync(string rtssRoot,bool visible,CancellationToken ct=default)=>ChangeAsync(rtssRoot,visible,ct);
    private Task<RtssOsdToggleResult> ChangeAsync(string rtssRoot,bool? visible,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(!OperatingSystem.IsWindows())return Task.FromResult(new RtssOsdToggleResult(false,false,null,null,null,"El control directo de RTSS solo está disponible en Windows."));
        var dllPath=Path.Combine(rtssRoot,Environment.Is64BitProcess?"RTSSHooks64.dll":"RTSSHooks.dll");
        if(!File.Exists(dllPath))return Task.FromResult(new RtssOsdToggleResult(false,false,null,null,dllPath,"La DLL de control directo de RTSS no está disponible para esta arquitectura."));
        var module=LoadLibrary(dllPath);
        if(module==IntPtr.Zero)return Task.FromResult(new RtssOsdToggleResult(false,false,null,null,dllPath,$"No se pudo cargar RTSSHooks ({Marshal.GetLastWin32Error()})."));
        try
        {
            var getFlagsAddress=GetProcAddress(module,"GetFlags");var setFlagsAddress=GetProcAddress(module,"SetFlags");
            ControllerRuntimeDiagnostics.Write("RTSS",$"directApi; architecture={(Environment.Is64BitProcess?"x64":"x86")}; exportsAvailable={getFlagsAddress!=IntPtr.Zero&&setFlagsAddress!=IntPtr.Zero}");
            if(getFlagsAddress==IntPtr.Zero||setFlagsAddress==IntPtr.Zero)return Task.FromResult(new RtssOsdToggleResult(false,false,null,null,dllPath,"RTSS no expone la API directa de visibilidad del OSD."));
            var getFlags=Marshal.GetDelegateForFunctionPointer<GetFlagsDelegate>(getFlagsAddress);var setFlags=Marshal.GetDelegateForFunctionPointer<SetFlagsDelegate>(setFlagsAddress);
            var before=getFlags();var currentlyVisible=(before&OsdVisibleFlag)!=0;var desired=visible??!currentlyVisible;
            if(desired!=currentlyVisible)_ = setFlags(desired?uint.MaxValue:~OsdVisibleFlag,desired?OsdVisibleFlag:0);var after=getFlags();var confirmed=((after&OsdVisibleFlag)!=0)==desired;
            return Task.FromResult(new RtssOsdToggleResult(true,confirmed,before,after,dllPath,confirmed?"Visibilidad del OSD de RTSS actualizada directamente.":"RTSS no confirmó el estado solicitado del OSD."));
        }
        catch(Exception ex) when(ex is SEHException or MarshalDirectiveException or BadImageFormatException)
        {
            return Task.FromResult(new RtssOsdToggleResult(true,false,null,null,dllPath,$"La API directa de RTSS no pudo ejecutarse ({ex.GetType().Name})."));
        }
        finally{_ = FreeLibrary(module);}
    }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate uint GetFlagsDelegate();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]private delegate uint SetFlagsDelegate(uint andMask,uint xorMask);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]private static extern IntPtr LoadLibrary(string fileName);
    [DllImport("kernel32.dll",CharSet=CharSet.Ansi)]private static extern IntPtr GetProcAddress(IntPtr module,string procedureName);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool FreeLibrary(IntPtr module);
}

internal sealed class WindowsPerformanceHotkeySender:IPerformanceHotkeySender
{
    internal static readonly TimeSpan PhysicalKeyHoldDuration=TimeSpan.FromMilliseconds(75);
    internal readonly record struct NativeInputDescriptor(uint Type,ushort VirtualKey,ushort ScanCode,uint Flags);
    internal static int NativeInputSize=>Marshal.SizeOf<Input>();
    internal static int NativeKeyboardInputSize=>Marshal.SizeOf<KeyboardInput>();
    internal static IReadOnlyList<NativeInputDescriptor> DescribeKeyStroke(PerformanceHotkey hotkey)=>DescribeKeyStroke(hotkey,0);
    internal static IReadOnlyList<NativeInputDescriptor> DescribeKeyStroke(PerformanceHotkey hotkey,ushort scanCode)
    {
        var keys=new List<ushort>();if(hotkey.Control)keys.Add(0x11);if(hotkey.Shift)keys.Add(0x10);if(hotkey.Alt)keys.Add(0x12);keys.Add(hotkey.VirtualKey);
        return keys.Select(key=>new NativeInputDescriptor(1,key,key==hotkey.VirtualKey?scanCode:(ushort)0,0)).Concat(keys.AsEnumerable().Reverse().Select(key=>new NativeInputDescriptor(1,key,key==hotkey.VirtualKey?scanCode:(ushort)0,2))).ToArray();
    }
    public async Task<bool> SendAsync(PerformanceHotkey hotkey,CancellationToken ct=default)
    {
        if(!OperatingSystem.IsWindows())return false;var scanCode=(ushort)MapVirtualKey(hotkey.VirtualKey,0);var descriptors=DescribeKeyStroke(hotkey,scanCode);var down=descriptors.Where(value=>value.Flags==0).ToArray();var up=descriptors.Where(value=>value.Flags==2).ToArray();var cbSize=NativeInputSize;
        var downInputs=down.Select(KeyEvent).ToArray();var downSent=SendInput((uint)downInputs.Length,downInputs,cbSize);var downError=Marshal.GetLastWin32Error();
        if(downSent!=(uint)downInputs.Length){ControllerRuntimeDiagnostics.Write("RTSS",$"hotkeyFallbackFailed; phase=down; error={downError}");SendKeyUpBestEffort(up,cbSize);return false;}
        await Task.Delay(PhysicalKeyHoldDuration,ct).ConfigureAwait(false);
        var upInputs=up.Select(KeyEvent).ToArray();var upSent=SendInput((uint)upInputs.Length,upInputs,cbSize);var upError=Marshal.GetLastWin32Error();if(upSent!=(uint)upInputs.Length)ControllerRuntimeDiagnostics.Write("RTSS",$"hotkeyFallbackFailed; phase=up; error={upError}");return upSent==(uint)upInputs.Length;
    }
    private static void SendKeyUpBestEffort(IReadOnlyList<NativeInputDescriptor> up,int cbSize){try{var inputs=up.Select(KeyEvent).ToArray();_ = SendInput((uint)inputs.Length,inputs,cbSize);}catch{}}
    private static Input KeyEvent(NativeInputDescriptor value)
    {
        var scanCode=value.ScanCode;var scanCodeMode=scanCode!=0;return new(){Type=value.Type,Union=new(){Keyboard=new(){VirtualKey=scanCodeMode?(ushort)0:value.VirtualKey,ScanCode=scanCode,Flags=value.Flags|(scanCodeMode?0x0008u:0)}}};
    }
    [StructLayout(LayoutKind.Sequential)]private struct Input{public uint Type;public InputUnion Union;}
    [StructLayout(LayoutKind.Explicit)]private struct InputUnion{[FieldOffset(0)]public MouseInput Mouse;[FieldOffset(0)]public KeyboardInput Keyboard;[FieldOffset(0)]public HardwareInput Hardware;}
    [StructLayout(LayoutKind.Sequential)]private struct MouseInput{public int X,Y;public uint MouseData,Flags,Time;public nuint ExtraInfo;}
    [StructLayout(LayoutKind.Sequential)]private struct KeyboardInput{public ushort VirtualKey,ScanCode;public uint Flags,Time;public nint ExtraInfo;}
    [StructLayout(LayoutKind.Sequential)]private struct HardwareInput{public uint Message;public ushort ParameterL,ParameterH;}
    [DllImport("user32.dll",SetLastError=true)]private static extern uint SendInput(uint count,Input[] inputs,int size);
    [DllImport("user32.dll",EntryPoint="MapVirtualKeyW")]private static extern uint MapVirtualKey(uint code,uint mapType);
}
