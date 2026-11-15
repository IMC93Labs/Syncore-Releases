using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
namespace SynCore.App.Services;
// Preparation primitive only: no runtime deployment is enabled without a validated package.
internal sealed record ExperimentalFileChange(string RelativePath,string? OriginalHash,string PreparedHash);
internal sealed record ExperimentalGameManifest(string Root,ExperimentalFileChange[] Files);
internal static class ExperimentalGameFileTransaction
{
    private static string Hash(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    private static string Inside(string root,string relative)
    {
        if(Path.IsPathRooted(relative))throw new InvalidOperationException("Ruta absoluta no permitida.");
        var path=Path.GetFullPath(Path.Combine(root,relative));var prefix=Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
        if(!path.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("El archivo está fuera del juego.");
        for(var node=path;node is not null&&node.StartsWith(prefix,StringComparison.OrdinalIgnoreCase);node=Path.GetDirectoryName(node))if((File.Exists(node)||Directory.Exists(node))&&(File.GetAttributes(node)&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("No se modifican enlaces del juego.");
        if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)throw new InvalidOperationException("No se modifica una carpeta enlazada.");
        return path;
    }
    internal static void Prepare(string root,string backup,IReadOnlyDictionary<string,string> payload,bool validatedOfflineGame)
    {
        if(!validatedOfflineGame)throw new InvalidOperationException("Juego o protección sin validar.");
        if(Directory.Exists(backup))throw new InvalidOperationException("Ya existe una preparación pendiente.");
        root=Path.GetFullPath(root);var files=payload.Select(pair=>{var path=Inside(root,pair.Key);return new ExperimentalFileChange(pair.Key,File.Exists(path)?Hash(path):null,Hash(pair.Value));}).ToArray();
        if(files.Select(x=>x.RelativePath).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=files.Length)throw new InvalidOperationException("Archivos duplicados.");
        Directory.CreateDirectory(backup);
        foreach(var file in files)if(file.OriginalHash is not null){var copy=Path.Combine(backup,"original",file.RelativePath);Directory.CreateDirectory(Path.GetDirectoryName(copy)!);File.Copy(Inside(root,file.RelativePath),copy);if(Hash(copy)!=file.OriginalHash)throw new IOException("La copia no coincide con el original.");}
        File.WriteAllText(Path.Combine(backup,"manifest.json"),JsonSerializer.Serialize(new ExperimentalGameManifest(root,files)));
        foreach(var file in files){var target=Inside(root,file.RelativePath);if((File.Exists(target)?Hash(target):null)!=file.OriginalHash)throw new IOException("El original cambió durante la preparación.");Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(payload[file.RelativePath],target,true);if(Hash(target)!=file.PreparedHash)throw new IOException("La preparación no coincide con el paquete.");}
    }
    internal static void Restore(string backup)
    {
        var manifest=JsonSerializer.Deserialize<ExperimentalGameManifest>(File.ReadAllText(Path.Combine(backup,"manifest.json")))??throw new IOException("Registro inválido.");
        // Validate every file before restoring any, including a partly completed preparation.
        foreach(var file in manifest.Files){var target=Inside(manifest.Root,file.RelativePath);var actual=File.Exists(target)?Hash(target):null;if(actual!=file.PreparedHash&&actual!=file.OriginalHash)throw new IOException("Hay cambios desconocidos: "+file.RelativePath);if(file.OriginalHash is not null&&Hash(Inside(Path.Combine(backup,"original"),file.RelativePath))!=file.OriginalHash)throw new IOException("La copia original no es íntegra.");}
        foreach(var file in manifest.Files){var target=Inside(manifest.Root,file.RelativePath);if(file.OriginalHash is null)File.Delete(target);else File.Copy(Inside(Path.Combine(backup,"original"),file.RelativePath),target,true);}
        File.WriteAllText(Path.Combine(backup,"restored.json"),JsonSerializer.Serialize(DateTimeOffset.UtcNow));
    }
}
