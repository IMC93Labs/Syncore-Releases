using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed record SavePackageValidation(SavePackageManifest Manifest,string PackageHash,long PackageSize);

public sealed class SavePackageCodec
{
    internal Func<CancellationToken,Task>? BeforeExtraction {get;set;}
    private const long MaxExtractedBytes=64L*1024*1024*1024;private const int MaxEntries=100_000;
    private static readonly DateTimeOffset ZipEpoch=new(1980,1,1,0,0,0,TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions=new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase};
    private static readonly HashSet<string> StoredExtensions=new(StringComparer.OrdinalIgnoreCase){".zip",".7z",".rar",".gz",".jpg",".jpeg",".png",".gif",".mp3",".ogg",".mp4",".webm",".gshpack"};
    private static readonly HashSet<string> Reserved=new(StringComparer.OrdinalIgnoreCase){"CON","PRN","AUX","NUL","COM1","COM2","COM3","COM4","COM5","COM6","COM7","COM8","COM9","LPT1","LPT2","LPT3","LPT4","LPT5","LPT6","LPT7","LPT8","LPT9"};

    public async Task<SavePackageRecord> CreateAsync(string snapshotRoot,string destination,Guid gameId,Guid saveSetId,Guid deviceId,string? parentCommitId,Guid operationId,DateTimeOffset? createdUtc=null,string? packageId=null,string? commitId=null,CancellationToken ct=default,Func<CancellationToken,Task>? duringWrite=null)
    {
        snapshotRoot=Path.TrimEndingDirectorySeparator(Path.GetFullPath(snapshotRoot));if(!Directory.Exists(snapshotRoot))throw new DirectoryNotFoundException(snapshotRoot);EnsureNoReparsePoints(snapshotRoot);
        var created=createdUtc??DateTimeOffset.UtcNow;packageId??=DeterministicId("package",operationId);commitId??=DeterministicId("commit",operationId);var entries=new List<SavePackageEntry>();var fullDestination=Path.GetFullPath(destination);Directory.CreateDirectory(Path.GetDirectoryName(fullDestination)!);if(File.Exists(fullDestination)){var existing=await ValidateAsync(fullDestination,gameId,saveSetId,ct);if(existing.Manifest.OperationId!=operationId)throw new IOException("El destino pertenece a otra operación.");return new SavePackageRecord{PackageId=existing.Manifest.PackageId,SaveSetId=saveSetId,GameId=gameId,DeviceId=deviceId,OperationId=existing.Manifest.OperationId,CommitId=existing.Manifest.CommitId,LocalPath=fullDestination,PackageHash=existing.PackageHash,ManifestHash=existing.Manifest.ManifestHash,Size=existing.PackageSize,Verified=true,CreatedUtc=existing.Manifest.CreatedUtc};}var temp=fullDestination+"."+operationId.ToString("N")+".tmp";if(File.Exists(temp))File.Delete(temp);
        try
        {
            await using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,131072,FileOptions.Asynchronous|FileOptions.SequentialScan|FileOptions.WriteThrough))
            {
                using(var archive=new ZipArchive(output,ZipArchiveMode.Create,true,Encoding.UTF8))
                {
                    foreach(var directory in Directory.EnumerateDirectories(snapshotRoot,"*",SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
                    {
                        ct.ThrowIfCancellationRequested();EnsureNotReparse(directory);var relative=NormalizeRelative(snapshotRoot,directory);if(!Directory.EnumerateFileSystemEntries(directory).Any()){archive.CreateEntry("data/"+relative+"/",CompressionLevel.NoCompression).LastWriteTime=ZipEpoch;entries.Add(new(relative,0,Convert.ToHexString(SHA256.HashData([])),true));}
                    }
                    var injected=false;foreach(var file in Directory.EnumerateFiles(snapshotRoot,"*",SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
                    {
                        ct.ThrowIfCancellationRequested();EnsureNotReparse(file);var relative=NormalizeRelative(snapshotRoot,file);ValidateRelativePath(relative);var info=new FileInfo(file);if(info.Length<0||entries.Count>=MaxEntries)throw new InvalidDataException("El snapshot excede los límites seguros del paquete.");var compression=StoredExtensions.Contains(info.Extension)?CompressionLevel.NoCompression:CompressionLevel.Fastest;var zipEntry=archive.CreateEntry("data/"+relative,compression);zipEntry.LastWriteTime=PackageTimestamp(info.LastWriteTimeUtc);using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);await using var source=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,131072,FileOptions.Asynchronous|FileOptions.SequentialScan);await using var target=zipEntry.Open();var buffer=new byte[131072];long copied=0;int read;while((read=await source.ReadAsync(buffer,ct))>0){hash.AppendData(buffer,0,read);await target.WriteAsync(buffer.AsMemory(0,read),ct);copied+=read;}if(copied!=info.Length)throw new IOException("El archivo cambió durante el empaquetado.");entries.Add(new(relative,copied,Convert.ToHexString(hash.GetHashAndReset())));if(!injected&&duringWrite is not null){injected=true;await duringWrite(ct);}
                    }
                    var manifest=new SavePackageManifest{GameId=gameId,SaveSetId=saveSetId,DeviceId=deviceId,PackageId=packageId,CommitId=commitId,ParentCommitId=parentCommitId,OperationId=operationId,CreatedUtc=created,Entries=entries.OrderBy(value=>value.RelativePath,StringComparer.Ordinal).ToList(),FileCount=entries.Count(value=>!value.IsDirectory),TotalBytes=entries.Where(value=>!value.IsDirectory).Sum(value=>value.Size)};manifest.ManifestHash=CalculateManifestHash(manifest);var manifestEntry=archive.CreateEntry("manifest.json",CompressionLevel.Fastest);manifestEntry.LastWriteTime=ZipEpoch;await using var manifestStream=manifestEntry.Open();await JsonSerializer.SerializeAsync(manifestStream,manifest,JsonOptions,ct);
                }
                await output.FlushAsync(ct);output.Flush(true);
            }
            File.Move(temp,fullDestination,true);var validation=await ValidateAsync(fullDestination,gameId,saveSetId,ct);return new SavePackageRecord{PackageId=validation.Manifest.PackageId,SaveSetId=saveSetId,GameId=gameId,DeviceId=deviceId,OperationId=validation.Manifest.OperationId,CommitId=validation.Manifest.CommitId,LocalPath=fullDestination,PackageHash=validation.PackageHash,ManifestHash=validation.Manifest.ManifestHash,Size=validation.PackageSize,Verified=true,CreatedUtc=created};
        }
        catch{try{if(File.Exists(temp))File.Delete(temp);}catch{}throw;}
    }

    public async Task<SavePackageValidation> ValidateAsync(string packagePath,Guid? expectedGameId=null,Guid? expectedSaveSetId=null,CancellationToken ct=default)
    {
        packagePath=Path.GetFullPath(packagePath);if(!File.Exists(packagePath))throw new FileNotFoundException("Paquete ausente.",packagePath);
        await using var stream=new FileStream(packagePath,FileMode.Open,FileAccess.Read,FileShare.Read,131072,FileOptions.Asynchronous|FileOptions.SequentialScan);
        return await ValidateStreamAsync(stream,expectedGameId,expectedSaveSetId,ct);
    }

    private static async Task<SavePackageValidation> ValidateStreamAsync(FileStream stream,Guid? expectedGameId,Guid? expectedSaveSetId,CancellationToken ct)
    {
        var packageHash=Convert.ToHexString(await SHA256.HashDataAsync(stream,ct));stream.Position=0;using var archive=new ZipArchive(stream,ZipArchiveMode.Read,true,Encoding.UTF8);if(archive.Entries.Count>MaxEntries+1)throw new InvalidDataException("El paquete contiene demasiadas entradas.");var manifests=archive.Entries.Where(value=>value.FullName=="manifest.json").ToArray();if(manifests.Length!=1)throw new InvalidDataException("El paquete debe contener un único manifest.");SavePackageManifest manifest;await using(var manifestStream=manifests[0].Open())manifest=await JsonSerializer.DeserializeAsync<SavePackageManifest>(manifestStream,JsonOptions,ct)??throw new InvalidDataException("Manifest vacío.");ValidateManifest(manifest,expectedGameId,expectedSaveSetId);
        var data=archive.Entries.Where(value=>value.FullName.StartsWith("data/",StringComparison.Ordinal)&&value.FullName!="data/").ToArray();var byPath=new Dictionary<string,ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);foreach(var entry in data)if(!byPath.TryAdd(entry.FullName[5..].TrimEnd('/'),entry))throw new InvalidDataException("Entradas duplicadas en el paquete.");if(byPath.Count!=manifest.Entries.Count)throw new InvalidDataException("Entradas adicionales o ausentes.");long total=0;foreach(var declared in manifest.Entries){ct.ThrowIfCancellationRequested();if(!byPath.TryGetValue(declared.RelativePath,out var entry))throw new InvalidDataException("Falta una entrada declarada.");if(entry.FullName!="data/"+declared.RelativePath+(declared.IsDirectory?"/":""))throw new InvalidDataException("Ruta de entrada inconsistente con el manifest.");if(declared.IsDirectory){if(entry.Length!=0)throw new InvalidDataException("Directorio con contenido inesperado.");continue;}if(entry.Length!=declared.Size)throw new InvalidDataException("Tamaño de entrada incorrecto.");total=checked(total+entry.Length);if(total>MaxExtractedBytes)throw new InvalidDataException("El paquete excede el límite de extracción.");await using var content=entry.Open();var hash=Convert.ToHexString(await SHA256.HashDataAsync(content,ct));if(!hash.Equals(declared.Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Hash de archivo incorrecto.");}if(total!=manifest.TotalBytes)throw new InvalidDataException("Tamaño total incorrecto.");return new(manifest,packageHash,stream.Length);
    }

    public async Task<SavePackageManifest> ExtractVerifiedAsync(string packagePath,string destination,Guid gameId,Guid saveSetId,CancellationToken ct=default)
    {
        // Keep the validated package immutable until every extracted file is closed.
        await using var stream=new FileStream(packagePath,FileMode.Open,FileAccess.Read,FileShare.Read,131072,FileOptions.Asynchronous|FileOptions.SequentialScan);
        var validation=await ValidateStreamAsync(stream,gameId,saveSetId,ct);stream.Position=0;
        destination=Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if(Directory.Exists(destination)){EnsureNotReparse(destination);if(Directory.EnumerateFileSystemEntries(destination).Any())throw new IOException("El staging de extracción no está vacío.");}
        Directory.CreateDirectory(destination);var prefix=destination+Path.DirectorySeparatorChar;
        try
        {
            if(BeforeExtraction is not null)await BeforeExtraction(ct);
            EnsureNotReparse(destination);
            using var archive=new ZipArchive(stream,ZipArchiveMode.Read,true,Encoding.UTF8);
            foreach(var declared in validation.Manifest.Entries)
            {
                ct.ThrowIfCancellationRequested();ValidateRelativePath(declared.RelativePath);
                var target=Path.GetFullPath(Path.Combine(destination,declared.RelativePath.Replace('/',Path.DirectorySeparatorChar)));
                if(!target.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Path traversal bloqueado.");
                EnsurePlainExtractionPath(destination,target);
                if(declared.IsDirectory){Directory.CreateDirectory(target);EnsurePlainExtractionPath(destination,target);continue;}
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);EnsurePlainExtractionPath(destination,target);
                var entry=archive.GetEntry("data/"+declared.RelativePath)??throw new InvalidDataException("Entrada ausente.");
                await using(var source=entry.Open())await using(var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,FileOptions.Asynchronous|FileOptions.WriteThrough))
                {await source.CopyToAsync(output,ct);await output.FlushAsync(ct);output.Flush(true);}
                RestoreTimestamp(target,entry.LastWriteTime);
            }
            return validation.Manifest;
        }
        catch{try{if(Directory.Exists(destination))Directory.Delete(destination,true);}catch{}throw;}
    }

    // Entries keep the file's modification time (ZIP resolution: 2 s). Content hashes and the manifest ignore it, so
    // verification is unaffected; older packages carry the 1980 epoch and are restored without a timestamp.
    private static DateTimeOffset PackageTimestamp(DateTime lastWriteUtc)
    {
        var value=new DateTimeOffset(DateTime.SpecifyKind(lastWriteUtc,DateTimeKind.Utc));
        return value<ZipEpoch?ZipEpoch:value>new DateTimeOffset(2107,12,31,0,0,0,TimeSpan.Zero)?new DateTimeOffset(2107,12,31,0,0,0,TimeSpan.Zero):value;
    }
    private static void RestoreTimestamp(string path,DateTimeOffset stamp)
    {
        // The writer stores UTC clock fields (independent of the PC's time zone), so read the fields back as UTC.
        var utc=DateTime.SpecifyKind(stamp.DateTime,DateTimeKind.Utc);if(utc<new DateTime(1981,1,1,0,0,0,DateTimeKind.Utc))return;
        try{File.SetLastWriteTimeUtc(path,utc);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException){}
    }

    private static void EnsurePlainExtractionPath(string root,string target)
    {
        for(var current=target;;current=Path.GetDirectoryName(current)??throw new InvalidDataException("Ruta de extracción inválida."))
        {
            if(File.Exists(current)||Directory.Exists(current))EnsureNotReparse(current);
            if(current.Equals(root,StringComparison.OrdinalIgnoreCase))return;
        }
    }

    public static string CalculateManifestHash(SavePackageManifest value)
    {
        var canonical=JsonSerializer.Serialize(new{value.SchemaVersion,value.GameId,value.SaveSetId,value.DeviceId,value.PackageId,value.CommitId,value.ParentCommitId,value.OperationId,value.CreatedUtc,value.FileCount,value.TotalBytes,Entries=value.Entries.Select(item=>new{item.RelativePath,item.Size,item.Sha256,item.IsDirectory})},JsonOptions);return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }
    public static void ValidateManifest(SavePackageManifest value,Guid? gameId=null,Guid? saveSetId=null)
    {
        if(value is null||value.SchemaVersion!=1||value.GameId==Guid.Empty||value.SaveSetId==Guid.Empty||value.DeviceId==Guid.Empty||value.OperationId==Guid.Empty||!Guid.TryParseExact(value.PackageId,"N",out _)||!Guid.TryParseExact(value.CommitId,"N",out _))throw new InvalidDataException("Identidad de paquete inválida.");
        if(gameId.HasValue&&value.GameId!=gameId||saveSetId.HasValue&&value.SaveSetId!=saveSetId)throw new InvalidDataException("El paquete pertenece a otro juego o conjunto.");
        if(value.Entries is null||value.Entries.Count>MaxEntries||value.FileCount<0||value.TotalBytes<0||value.TotalBytes>MaxExtractedBytes||!IsHash(value.ManifestHash))throw new InvalidDataException("Manifest incompleto o fuera de los límites seguros.");
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);var files=new HashSet<string>(StringComparer.OrdinalIgnoreCase);long total=0;
        foreach(var entry in value.Entries)
        {
            if(entry is null)throw new InvalidDataException("Entrada de manifest vacía.");
            ValidateRelativePath(entry.RelativePath);
            if(!paths.Add(entry.RelativePath)||!IsHash(entry.Sha256)||entry.Size<0||entry.Size>MaxExtractedBytes-total||entry.IsDirectory&&entry.Size!=0)throw new InvalidDataException("Entrada de manifest inválida o duplicada.");
            if(!entry.IsDirectory){files.Add(entry.RelativePath);total+=entry.Size;}
        }
        foreach(var path in paths)
            for(var separator=path.IndexOf('/');separator>=0;separator=path.IndexOf('/',separator+1))
                if(files.Contains(path[..separator]))throw new InvalidDataException("Un archivo del manifest se usa como directorio.");
        if(value.FileCount!=files.Count||value.TotalBytes!=total||!CalculateManifestHash(value).Equals(value.ManifestHash,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Manifest inconsistente.");
    }
    private static bool IsHash(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    public static void ValidateRelativePath(string value){if(string.IsNullOrWhiteSpace(value)||value.Length>1024||Path.IsPathFullyQualified(value)||value.StartsWith('/')||value.Contains('\\')||value.Split('/').Any(segment=>segment is "" or "." or ".."||segment.EndsWith(' ')||segment.EndsWith('.')||segment.IndexOfAny(Path.GetInvalidFileNameChars())>=0||Reserved.Contains(segment.Split('.')[0])))throw new InvalidDataException("Ruta de paquete insegura (nombre no admitido por Windows, reservado o demasiado largo): "+value);}
    private static string NormalizeRelative(string root,string path){var value=Path.GetRelativePath(root,path).Replace('\\','/');ValidateRelativePath(value.TrimEnd('/'));return value;}
    private static void EnsureNoReparsePoints(string root){EnsureNotReparse(root);foreach(var path in Directory.EnumerateFileSystemEntries(root,"*",SearchOption.AllDirectories))EnsureNotReparse(path);}
    private static void EnsureNotReparse(string path){if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("El snapshot contiene un reparse point inesperado.");}
    private static string DeterministicId(string purpose,Guid operationId)=>new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(purpose+":"+operationId.ToString("N"))).AsSpan(0,16)).ToString("N");
}
