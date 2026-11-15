using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Runtime.Versioning;
using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed class ExecutableInspectionService(AppPaths paths) : IExecutableInspectionService
{
    private static readonly string[] SuspiciousNames = ["uninstall", "unins", "setup", "installer", "crashreporter", "updater", "update", "helper", "redistributable", "vc_redist", "dxsetup"];
    public Task<ExecutableInspectionResult> InspectAsync(string path, Guid? gameId = null, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested(); var warnings = new List<string>(); string full;
        try { full = Path.GetFullPath(path); } catch (Exception ex) { return Task.FromResult(new ExecutableInspectionResult(false, path, Path.GetFileNameWithoutExtension(path), null, null, null, null, null, null, null, false, true, [ex.Message])); }
        if (!full.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return Task.FromResult(new ExecutableInspectionResult(false, full, Path.GetFileNameWithoutExtension(full), null, null, null, null, null, null, null, false, true, ["El archivo no es .exe."]));
        if (!File.Exists(full)) return Task.FromResult(new ExecutableInspectionResult(false, full, Path.GetFileNameWithoutExtension(full), null, null, null, null, Path.GetDirectoryName(full), Path.GetFileNameWithoutExtension(full), null, false, true, ["El ejecutable no existe."]));
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows); var blocked = !string.IsNullOrWhiteSpace(windows) && IsContainedBy(full, windows); if (blocked) warnings.Add("Los ejecutables dentro de Windows no se pueden registrar.");
        var fileName = Path.GetFileNameWithoutExtension(full); var info = FileVersionInfo.GetVersionInfo(full); var combined = string.Join(' ', fileName, info.ProductName, info.FileDescription).ToLowerInvariant(); var suspicious = SuspiciousNames.Any(value => combined.Contains(value, StringComparison.OrdinalIgnoreCase)); if (suspicious) warnings.Add("El archivo parece un instalador, actualizador, helper o desinstalador; requiere revisión explícita.");
        var suggested = FirstNonEmpty(info.ProductName, info.FileDescription, fileName)!; string? iconPath = null;
        if (gameId.HasValue && OperatingSystem.IsWindowsVersionAtLeast(6, 1))
        {
            try { iconPath = ExtractIcon(full, gameId.Value); }
            catch (Exception ex) when (ex is ExternalException or IOException or UnauthorizedAccessException) { warnings.Add("No se pudo extraer el icono; se usará el placeholder."); }
        }
        return Task.FromResult(new ExecutableInspectionResult(!blocked, full, suggested, NullIfEmpty(info.ProductName), NullIfEmpty(info.FileDescription), NullIfEmpty(info.CompanyName), NullIfEmpty(info.ProductVersion), Path.GetDirectoryName(full), fileName, iconPath, suspicious, blocked, warnings));
    }
    private static bool IsContainedBy(string path,string parent){var basePath=Path.TrimEndingDirectorySeparator(Path.GetFullPath(parent));return path.StartsWith(basePath+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);}
    private static string? FirstNonEmpty(params string?[] values)=>values.FirstOrDefault(value=>!string.IsNullOrWhiteSpace(value));
    private static string? NullIfEmpty(string? value)=>string.IsNullOrWhiteSpace(value)?null:value;
    [SupportedOSPlatform("windows6.1")]
    private string? ExtractIcon(string executable,Guid gameId){using var icon=System.Drawing.Icon.ExtractAssociatedIcon(executable);if(icon is null)return null;var directory=Path.Combine(paths.LibraryAssetsDirectory,gameId.ToString("N"));Directory.CreateDirectory(directory);var destination=Path.Combine(directory,"icon.ico");using var stream=new FileStream(destination,FileMode.Create,FileAccess.Write,FileShare.None);icon.Save(stream);return destination;}
}

public sealed class WindowsShortcutInspectionService : IShortcutInspectionService
{
    private const uint ConservativeResolveFlags=0x00000001|0x00000008|0x00000010|0x00000020;
    public Task<ShortcutInspectionResult> InspectAsync(string path, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested(); var warnings = new List<string>(); string full;
        try { full = Path.GetFullPath(path); } catch (Exception ex) { return Task.FromResult(new ShortcutInspectionResult(false, path, null, null, null, null, null, LaunchTargetKind.Shortcut, true, [ex.Message])); }
        if (!full.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return Task.FromResult(new ShortcutInspectionResult(false, full, null, null, null, null, null, LaunchTargetKind.Shortcut, true, ["El archivo no es .lnk."]));
        if (!File.Exists(full)) return Task.FromResult(new ShortcutInspectionResult(false, full, null, null, null, null, null, LaunchTargetKind.Shortcut, true, ["El acceso directo no existe."]));
        if (!OperatingSystem.IsWindows()) return Task.FromResult(new ShortcutInspectionResult(false, full, null, null, null, null, null, LaunchTargetKind.Shortcut, true, ["La lectura de .lnk requiere Windows."]));
        object? shellObject = null;
        try
        {
            shellObject = new ShellLinkComObject(); var shell = (IShellLinkW)shellObject; ((IPersistFile)shell).Load(full, 0);
            var target = new StringBuilder(32768); var arguments = new StringBuilder(4096); var working = new StringBuilder(32768); var icon = new StringBuilder(32768); var description = new StringBuilder(1024);
            shell.GetPath(target, target.Capacity, out _, 0);if(target.Length==0)shell.GetPath(target,target.Capacity,out _,4);if(target.Length==0){var storedRelative=ReadStoredRelativePath(full);if(!string.IsNullOrWhiteSpace(storedRelative))target.Append(storedRelative);}if(target.Length==0){try{shell.Resolve(IntPtr.Zero,ConservativeResolveFlags);shell.GetPath(target,target.Capacity,out _,0);if(target.Length==0)shell.GetPath(target,target.Capacity,out _,4);}catch(COMException ex){warnings.Add("No se pudo resolver el destino relativo sin búsqueda ni cambios: "+ex.Message);}}shell.GetArguments(arguments, arguments.Capacity); shell.GetWorkingDirectory(working, working.Capacity); shell.GetIconLocation(icon, icon.Capacity, out _); shell.GetDescription(description, description.Capacity);
            var baseDirectory=Path.GetDirectoryName(full)!;var targetValue=NormalizeShortcutPath(EmptyToNull(target.ToString()),baseDirectory);var workingValue=NormalizeShortcutPath(EmptyToNull(working.ToString()),baseDirectory);var argumentValue = EmptyToNull(arguments.ToString()); var kind = ClassifyTarget(targetValue, argumentValue); var broken = kind==LaunchTargetKind.Shortcut||kind == LaunchTargetKind.Executable && (string.IsNullOrWhiteSpace(targetValue) || !File.Exists(targetValue)); if (broken) warnings.Add("El acceso directo no contiene un destino EXE existente y permitido."); if (string.IsNullOrWhiteSpace(icon.ToString())) warnings.Add("El acceso directo no define icono propio.");
            return Task.FromResult(new ShortcutInspectionResult(!broken, full, targetValue, argumentValue, workingValue, EmptyToNull(icon.ToString()), EmptyToNull(description.ToString()), kind, broken, warnings));
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException) { warnings.Add("No se pudo leer el acceso directo: " + ex.Message); return Task.FromResult(new ShortcutInspectionResult(false, full, null, null, null, null, null, LaunchTargetKind.Shortcut, true, warnings)); }
        finally { if (shellObject is not null && Marshal.IsComObject(shellObject)) Marshal.FinalReleaseComObject(shellObject); }
    }
    private static LaunchTargetKind ClassifyTarget(string? target,string? arguments){if(IsUri(target)||IsUri(arguments))return LaunchTargetKind.Uri;if(target?.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)==true)return LaunchTargetKind.Executable;return LaunchTargetKind.Shortcut;}
    private static bool IsUri(string? value)=>!string.IsNullOrWhiteSpace(value)&&Uri.TryCreate(value.Trim(' ','"'),UriKind.Absolute,out var uri)&&!uri.IsFile;
    private static string? EmptyToNull(string value)=>string.IsNullOrWhiteSpace(value)?null:value;
    private static string? NormalizeShortcutPath(string? value,string baseDirectory){if(string.IsNullOrWhiteSpace(value))return null;try{return Path.GetFullPath(Path.IsPathFullyQualified(value)?value:Path.Combine(baseDirectory,value));}catch(Exception ex)when(ex is ArgumentException or NotSupportedException or PathTooLongException){return value;}}
    private static string? ReadStoredRelativePath(string path)
    {
        try
        {
            var data=File.ReadAllBytes(path);if(data.Length<76||data.Length>1024*1024||BitConverter.ToUInt32(data,0)!=0x4C)return null;var flags=BitConverter.ToUInt32(data,20);var unicode=(flags&0x80)!=0;var offset=76;
            if((flags&0x1)!=0){if(offset+2>data.Length)return null;offset+=2+BitConverter.ToUInt16(data,offset);}
            if((flags&0x2)!=0){if(offset+4>data.Length)return null;var size=BitConverter.ToUInt32(data,offset);if(size<4||size>int.MaxValue-offset)return null;offset+=(int)size;}
            if((flags&0x4)!=0&&ReadStringData(data,ref offset,unicode) is null)return null;
            return (flags&0x8)!=0?ReadStringData(data,ref offset,unicode):null;
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentException){return null;}
    }
    private static string? ReadStringData(byte[] data,ref int offset,bool unicode){if(offset<0||offset+2>data.Length)return null;var count=BitConverter.ToUInt16(data,offset);offset+=2;var byteCount=unicode?count*2:count;if(offset+byteCount>data.Length)return null;var value=(unicode?Encoding.Unicode:Encoding.Default).GetString(data,offset,byteCount);offset+=byteCount;return value;}

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] private sealed class ShellLinkComObject { }
    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path,int maxPath,out Win32FindData data,uint flags);void GetIDList(out IntPtr idList);void SetIDList(IntPtr idList);void GetDescription([Out,MarshalAs(UnmanagedType.LPWStr)]StringBuilder name,int maxName);void SetDescription([MarshalAs(UnmanagedType.LPWStr)]string name);void GetWorkingDirectory([Out,MarshalAs(UnmanagedType.LPWStr)]StringBuilder directory,int maxPath);void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)]string directory);void GetArguments([Out,MarshalAs(UnmanagedType.LPWStr)]StringBuilder arguments,int maxPath);void SetArguments([MarshalAs(UnmanagedType.LPWStr)]string arguments);void GetHotkey(out short hotkey);void SetHotkey(short hotkey);void GetShowCmd(out int showCommand);void SetShowCmd(int showCommand);void GetIconLocation([Out,MarshalAs(UnmanagedType.LPWStr)]StringBuilder iconPath,int maxPath,out int iconIndex);void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)]string iconPath,int iconIndex);void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)]string path,uint reserved);void Resolve(IntPtr hwnd,uint flags);void SetPath([MarshalAs(UnmanagedType.LPWStr)]string path);
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] private struct Win32FindData { public uint Attributes; public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime,LastAccessTime,LastWriteTime; public uint FileSizeHigh,FileSizeLow,Reserved0,Reserved1; [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)]public string FileName;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=14)]public string AlternateFileName; }
}
