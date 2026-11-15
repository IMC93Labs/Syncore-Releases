using System.Security.Cryptography;
using System.Text;

namespace SynCore.Infrastructure;

public static class ForeignJunctionMigration
{
    public static async Task MigrateAsync(string source,string oldTarget,string managed,StableSnapshotService snapshots,CancellationToken ct=default)
    {
        source=Full(source);oldTarget=Full(oldTarget);managed=Full(managed);var link=WindowsJunctionApi.Read(source);if(link.Tag!=WindowsJunctionService.MountPointReparseTag||!Same(link.Target,oldTarget))throw new InvalidDataException("El junction cambió durante la revisión; no se modificó nada.");
        if(ContainsReparse(oldTarget)||Directory.Exists(managed)&&Directory.EnumerateFileSystemEntries(managed).Any())throw new InvalidDataException("La migración es ambigua y se ha detenido sin modificar datos.");
        await snapshots.CreateAsync(oldTarget,managed,2,TimeSpan.FromMilliseconds(10),ct);var original=await TreeHashAsync(oldTarget,ct);var copy=await TreeHashAsync(managed,ct);if(original!=copy)throw new InvalidDataException("La copia al SaveCache no supera la verificación de hashes.");
        try{WindowsJunctionApi.DeleteExpected(source,oldTarget);WindowsJunctionApi.Create(source,managed);var verified=WindowsJunctionApi.Read(source);if(!Same(verified.Target,managed)||await TreeHashAsync(source,ct)!=copy||await TreeHashAsync(oldTarget,ct)!=original)throw new InvalidDataException("La verificación final del junction migrado falló.");}
        catch{try{if(!Directory.Exists(source))WindowsJunctionApi.Create(source,oldTarget);}catch{}throw;}
    }
    public static async Task<string> TreeHashAsync(string root,CancellationToken ct=default){using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);foreach(var file in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories).OrderBy(value=>Path.GetRelativePath(root,value),StringComparer.Ordinal)){hash.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(root,file).Replace('\\','/')));await using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,81920,FileOptions.Asynchronous|FileOptions.SequentialScan);var buffer=new byte[81920];int read;while((read=await stream.ReadAsync(buffer,ct))>0)hash.AppendData(buffer.AsSpan(0,read));}return Convert.ToHexString(hash.GetHashAndReset());}
    private static bool ContainsReparse(string root)=>Directory.EnumerateFileSystemEntries(root,"*",SearchOption.AllDirectories).Any(value=>(File.GetAttributes(value)&FileAttributes.ReparsePoint)!=0);
    private static bool Same(string left,string right)=>string.Equals(Full(left),Full(right),StringComparison.OrdinalIgnoreCase);
    private static string Full(string value)=>Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
}
