using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SynCore.App.Services;

// Recovery only: no approval flag, GPU bypass, downloads, runtime selection or preparation.
internal static class LegacyDlss5Recovery
{
    internal static async Task RestorePendingAsync(string? cacheRoot=null)
    {
        var cache=Path.GetFullPath(cacheRoot??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SynCore","ExperimentalDlss5"));
        var preparations=Path.Combine(cache,"preparations");if(!Directory.Exists(preparations))return;
        foreach(var backup in Directory.GetDirectories(preparations).Where(p=>!Path.GetFileName(p).Contains("-restored-")))
        {
            var manifestFile=Path.Combine(backup,"manifest.json");if(!File.Exists(manifestFile))continue;
            var manifest=JsonSerializer.Deserialize<ExperimentalGameManifest>(await File.ReadAllTextAsync(manifestFile))??throw new IOException("Registro de recuperación inválido");
            if(Path.GetFileName(backup)!=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(manifest.Root.ToUpperInvariant()))))throw new IOException("Carpeta de recuperación distinta del manifiesto");
            var mapFile=Path.Combine(backup,"payload.json");if(!File.Exists(mapFile))throw new IOException("Se conserva la preparación incompleta para recuperación");
            var map=JsonSerializer.Deserialize<Dictionary<string,string>>(await File.ReadAllTextAsync(mapFile))!;
            if(!map.TryGetValue(".syncore-dlss5.json",out var metadata))throw new IOException("Preparación sin identidad");
            var metadataChange=manifest.Files.Single(f=>f.RelativePath==".syncore-dlss5.json");
            if(!InsideCache(cache,metadata)||Hash(metadata)!=metadataChange.PreparedHash)throw new IOException("Identidad de preparación no íntegra");
            using var document=JsonDocument.Parse(await File.ReadAllTextAsync(metadata));var executable=document.RootElement.GetProperty("Executable").GetString();
            if(executable is not ("RDR2.exe" or "Yet Another Zombie Survivors.exe"))throw new IOException("Juego de investigación desconocido");
            var path=Inside(manifest.Root,executable);if(Hash(path)!=document.RootElement.GetProperty("ExecutableHash").GetString()!.ToUpperInvariant())throw new IOException("El ejecutable original ha cambiado");
            // If the same process name is alive but inaccessible, preserve the journal and all files.
            if(Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)).Any(p=>{using(p){try{return !p.HasExited&&string.Equals(Path.GetDirectoryName(p.MainModule!.FileName),manifest.Root,StringComparison.OrdinalIgnoreCase);}catch{return true;}}}))continue;
            foreach(var change in manifest.Files)
            {
                var target=Inside(manifest.Root,change.RelativePath);if(!File.Exists(target)||Hash(target)==change.PreparedHash)continue;
                if(change.OriginalHash is not null||change.RelativePath is not ("ReShade.ini" or "ReShadePreset.ini" or "dlss5-feed.cfg")||
                    !map.TryGetValue(change.RelativePath,out var source)||!InsideCache(cache,source)||Hash(source)!=change.PreparedHash)throw new IOException("Se conservan cambios desconocidos: "+change.RelativePath);
                File.Copy(target,Path.Combine(backup,Path.GetFileName(target)+".runtime-evidence"),true);File.Copy(source,target,true);
            }
            ExperimentalGameFileTransaction.Restore(backup);
            foreach(var file in Directory.GetFiles(manifest.Root).Where(p=>Regex.IsMatch(Path.GetFileName(p),@"^ReShade\.log\d*$")||Path.GetFileName(p) is "dlss5-feed.log" or "RenoDX-DLSS5-crash.log"||Path.GetFileName(p).StartsWith("ReShade.ini.renodx-dlss5-pre-",StringComparison.Ordinal)))
                File.Move(file,Path.Combine(backup,Path.GetFileName(file)+".runtime-evidence"),true);
            Directory.Move(backup,backup+"-restored-"+Guid.NewGuid().ToString("N"));
        }
    }
    private static bool InsideCache(string cache,string path)=>Path.GetFullPath(path).StartsWith(cache+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint);
    private static string Inside(string root,string relative)
    {
        var path=Path.GetFullPath(Path.Combine(root,relative));var prefix=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
        if(Path.IsPathRooted(relative)||!path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))throw new IOException("Ruta de recuperación inválida");
        for(string? node=path;node is not null&&(node.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)||node==Path.GetFullPath(root));node=Path.GetDirectoryName(node))
            if((File.Exists(node)||Directory.Exists(node))&&File.GetAttributes(node).HasFlag(FileAttributes.ReparsePoint))throw new IOException("Se conserva el enlace sin modificarlo");
        return path;
    }
    private static string Hash(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
