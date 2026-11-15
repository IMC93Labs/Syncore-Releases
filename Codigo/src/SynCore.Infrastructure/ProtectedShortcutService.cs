using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed record ProtectedShortcutResult(bool Success,string Message,string? ShortcutPath=null);

/// <summary>Creates a shortcut that always enters the same protected launch path as the library.</summary>
public sealed class ProtectedShortcutService
{
    public Task<ProtectedShortcutResult> CreateAsync(Game game,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(!OperatingSystem.IsWindows())return Task.FromResult(new ProtectedShortcutResult(false,"Los accesos directos protegidos solo están disponibles en Windows."));
        return CreateWindowsAsync(game);
    }
    [SupportedOSPlatform("windows")]
    private static Task<ProtectedShortcutResult> CreateWindowsAsync(Game game)
    {
        try
        {
            var executable=Environment.ProcessPath;
            if(string.IsNullOrWhiteSpace(executable)||!File.Exists(executable))return Task.FromResult(new ProtectedShortcutResult(false,"No se pudo localizar el ejecutable actual de SYNCORE."));
            var desktop=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if(string.IsNullOrWhiteSpace(desktop))return Task.FromResult(new ProtectedShortcutResult(false,"Windows no proporcionó una ubicación válida para el Escritorio."));
            var invalid=Path.GetInvalidFileNameChars();var name=new string(game.Name.Select(character=>invalid.Contains(character)?'_':character).ToArray()).Trim();if(string.IsNullOrWhiteSpace(name))name="Juego";
            var shortcut=Path.Combine(desktop,$"{name} — protegido por SYNCORE.lnk");
            var shellType=Type.GetTypeFromProgID("WScript.Shell")??throw new PlatformNotSupportedException("El servicio de accesos directos de Windows no está disponible.");
            dynamic shell=Activator.CreateInstance(shellType)!;dynamic link=shell.CreateShortcut(shortcut);
            try
            {
                link.TargetPath=executable;link.Arguments=$"--launch-game {game.Id:D}";link.WorkingDirectory=Path.GetDirectoryName(executable)!;link.Description=$"Lanzamiento protegido de {game.Name} mediante SYNCORE";
                link.IconLocation=ResolveShortcutIcon(game.IconPath,executable)+",0";link.Save();
            }
            finally{if(Marshal.IsComObject(link))Marshal.FinalReleaseComObject(link);if(Marshal.IsComObject(shell))Marshal.FinalReleaseComObject(shell);}
            return Task.FromResult(new ProtectedShortcutResult(true,"Acceso directo protegido creado. Antes de iniciar el juego, SYNCORE comprobará y reparará la protección solo cuando sea seguro.",shortcut));
        }
        catch(Exception ex) when(ex is COMException or IOException or UnauthorizedAccessException or PlatformNotSupportedException){return Task.FromResult(new ProtectedShortcutResult(false,"No se pudo crear el acceso directo protegido: "+ex.Message));}
    }

    [SupportedOSPlatform("windows")]
    internal static string ResolveShortcutIcon(string? selectedIcon,string fallbackExecutable)
    {
        if(string.IsNullOrWhiteSpace(selectedIcon)||!File.Exists(selectedIcon))return fallbackExecutable;
        var extension=Path.GetExtension(selectedIcon);if(extension.Equals(".ico",StringComparison.OrdinalIgnoreCase)||extension.Equals(".exe",StringComparison.OrdinalIgnoreCase)||extension.Equals(".dll",StringComparison.OrdinalIgnoreCase))return selectedIcon;
        try
        {
            var target=Path.Combine(Path.GetDirectoryName(selectedIcon)!,Path.GetFileNameWithoutExtension(selectedIcon)+".shortcut.ico");var sourceStamp=File.GetLastWriteTimeUtc(selectedIcon);if(File.Exists(target)&&File.GetLastWriteTimeUtc(target)>=sourceStamp)return target;
            using var source=Image.FromFile(selectedIcon);using var square=new Bitmap(256,256,PixelFormat.Format32bppArgb);using(var graphics=Graphics.FromImage(square)){graphics.Clear(Color.Transparent);graphics.CompositingQuality=CompositingQuality.HighQuality;graphics.InterpolationMode=InterpolationMode.HighQualityBicubic;graphics.SmoothingMode=SmoothingMode.HighQuality;var scale=Math.Min(256d/source.Width,256d/source.Height);var width=Math.Max(1,(int)Math.Round(source.Width*scale));var height=Math.Max(1,(int)Math.Round(source.Height*scale));graphics.DrawImage(source,(256-width)/2,(256-height)/2,width,height);}using var png=new MemoryStream();square.Save(png,ImageFormat.Png);var bytes=png.ToArray();var temporary=target+".tmp-"+Guid.NewGuid().ToString("N");using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None)){using var writer=new BinaryWriter(stream);writer.Write((ushort)0);writer.Write((ushort)1);writer.Write((ushort)1);writer.Write((byte)0);writer.Write((byte)0);writer.Write((byte)0);writer.Write((byte)0);writer.Write((ushort)1);writer.Write((ushort)32);writer.Write(bytes.Length);writer.Write(22);writer.Write(bytes);}File.Move(temporary,target,true);return target;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or ExternalException){return fallbackExecutable;}
    }
}
