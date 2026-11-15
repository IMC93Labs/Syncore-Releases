using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed record ProtectedSaveVersion(string Id, Guid GameId, Guid SaveSetId, Guid DeviceId, string DeviceName, DateTimeOffset CreatedUtc, string CommitId, string PackageId, string PackageHash, string ContentHash, long Size, string Reason, string BlobPath);

/// <summary>Permanent local versions. No automatic deletion or dependence on Drive revisions.</summary>
public sealed class ProtectedSaveHistoryStore(string root, SavePackageCodec codec)
{
    internal Func<string,CancellationToken,Task>? RecoveryCheckpoint {get;set;}
    internal sealed record CorruptReference(string Id,string? PackageId,string? PackageHash);
    private string GameRoot(Guid game) => Path.Combine(Path.GetFullPath(root),game.ToString("N"));
    private static void Plain(string path) { if((File.Exists(path)||Directory.Exists(path))&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("Historial protegido con enlace inesperado."); }
    private async Task<ProtectedSaveVersion> ReadAsync(string file,Guid game,CancellationToken ct)
    {
        Plain(file);var v=JsonSerializer.Deserialize<ProtectedSaveVersion>(await File.ReadAllTextAsync(file,ct))??throw new InvalidDataException("Versión vacía.");
        var blob=Path.Combine(GameRoot(game),v.PackageHash+".gshpack");
        if(v.GameId!=game||v.Id!=Path.GetFileNameWithoutExtension(file)||v.BlobPath!=blob||!IsHash(v.PackageHash))throw new InvalidDataException("Identidad del historial inválida.");
        Plain(blob);var validated=await codec.ValidateAsync(blob,game,v.SaveSetId,ct);
        if(validated.PackageHash!=v.PackageHash||StableSnapshotService.CalculateManifestContentHash(validated.Manifest)!=v.ContentHash||validated.PackageSize!=v.Size||validated.Manifest.DeviceId!=v.DeviceId||validated.Manifest.PackageId!=v.PackageId||validated.Manifest.CommitId!=v.CommitId||validated.Manifest.CreatedUtc!=v.CreatedUtc)throw new InvalidDataException("Historial alterado; restauración bloqueada.");return v;
    }
    public async Task<IReadOnlyList<ProtectedSaveVersion>> ListAsync(Guid game,CancellationToken ct=default)
    {
        Plain(root);var dir=GameRoot(game);Plain(dir);if(!Directory.Exists(dir))return [];
        var result=new List<ProtectedSaveVersion>();foreach(var file in Directory.GetFiles(dir,"*.json"))result.Add(await ReadAsync(file,game,ct));return result.OrderByDescending(v=>v.CreatedUtc).ToArray();
    }
    public async Task<SavePackageRecord?> FindVerifiedPackageAsync(Guid game,Guid set,string hash,CancellationToken ct=default)
    {
        if(hash.Length!=64||hash.Any(c=>!Uri.IsHexDigit(c)))throw new InvalidDataException("Hash de paquete inválido.");
        Plain(root);var dir=GameRoot(game);Plain(dir);var blob=Path.Combine(dir,hash+".gshpack");Plain(blob);
        if(!File.Exists(blob))return null;
        var v=await codec.ValidateAsync(blob,game,set,ct);if(v.PackageHash!=hash)throw new InvalidDataException("Copia local alterada.");
        var m=v.Manifest;
        return new(){GameId=game,SaveSetId=set,DeviceId=m.DeviceId,PackageId=m.PackageId,CommitId=m.CommitId,OperationId=m.OperationId,LocalPath=blob,PackageHash=v.PackageHash,ManifestHash=m.ManifestHash,Size=v.PackageSize,Verified=true,CreatedUtc=m.CreatedUtc};
    }
    private static bool IsHash(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
    internal async Task<IReadOnlyList<CorruptReference>> InspectCorruptionAsync(Guid game,Guid set,CancellationToken ct)
    {
        Plain(root);var dir=GameRoot(game);Plain(dir);if(!Directory.Exists(dir))return [];
        var result=new List<CorruptReference>();
        foreach(var file in Directory.GetFiles(dir,"*.json"))
        {
            Plain(file);ct.ThrowIfCancellationRequested();
            try{await ReadAsync(file,game,ct);}
            catch(Exception ex)when(ex is InvalidDataException or JsonException or FileNotFoundException)
            {
                ProtectedSaveVersion? value=null;
                try{value=JsonSerializer.Deserialize<ProtectedSaveVersion>(await File.ReadAllTextAsync(file,ct));}catch(JsonException){}
                if(value is null)
                {
                    var matches=new List<SavePackageRecord>();
                    foreach(var candidate in Directory.GetFiles(dir,"*.gshpack"))
                    {
                        Plain(candidate);
                        try
                        {
                            var checkedPackage=await codec.ValidateAsync(candidate,game,set,ct);var m=checkedPackage.Manifest;
                            var id=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(set+"|"+m.DeviceId+"|"+StableSnapshotService.CalculateManifestContentHash(m))));
                            if(id==Path.GetFileNameWithoutExtension(file))matches.Add(new(){PackageId=m.PackageId,PackageHash=checkedPackage.PackageHash});
                        }
                        catch(Exception invalid)when(invalid is InvalidDataException or JsonException){}
                    }
                    if(matches.DistinctBy(p=>p.PackageHash).Count()==1){var match=matches[0];result.Add(new(Path.GetFileNameWithoutExtension(file),match.PackageId,match.PackageHash));continue;}
                }
                result.Add(new(Path.GetFileNameWithoutExtension(file),value?.PackageId,IsHash(value?.PackageHash)?value!.PackageHash:null));
            }
        }
        return result;
    }
    internal async Task<string?> VerifiedRecoverySourceAsync(Guid game,Guid set,string hash,CancellationToken ct)
    {
        if(!IsHash(hash))throw new InvalidDataException("Hash de recuperación inválido.");
        Plain(root);var dir=GameRoot(game);Plain(dir);
        foreach(var file in new[]{Path.Combine(dir,hash+".gshpack"),Path.Combine(dir,hash+".gshpack.repair.tmp")})
        {
            Plain(file);if(!File.Exists(file))continue;
            try{if((await codec.ValidateAsync(file,game,set,ct)).PackageHash==hash)return file;}
            catch(Exception ex)when(ex is InvalidDataException or JsonException or FileNotFoundException){}
        }
        return null;
    }
    // Same verified immutable package only. Atomic replacements keep the displaced bytes,
    // while deterministic staging and content-addressed diagnostics make restart idempotent.
    internal async Task RepairPackageAsync(string source,Guid game,Guid set,string expectedHash,CancellationToken ct)
    {
        Plain(source);
        var verified=await codec.ValidateAsync(source,game,set,ct);
        if(verified.PackageHash!=expectedHash)throw new InvalidDataException("La fuente no coincide con el historial que se pretende recuperar.");
        Plain(root);Directory.CreateDirectory(root);var dir=GameRoot(game);Plain(dir);Directory.CreateDirectory(dir);
        var lockPath=Path.Combine(dir,"history.lock");Plain(lockPath);await using var lease=new FileStream(lockPath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var blob=Path.Combine(dir,expectedHash+".gshpack");Plain(blob);
        var healthy=false;
        if(File.Exists(blob))try{healthy=(await codec.ValidateAsync(blob,game,set,ct)).PackageHash==expectedHash;}catch(Exception ex)when(ex is InvalidDataException or JsonException){}
        if(!healthy)
        {
            var temp=blob+".repair.tmp";Plain(temp);
            if(Path.GetFullPath(source)!=temp)
            {
                if(File.Exists(temp))
                {
                    var usable=false;try{usable=(await codec.ValidateAsync(temp,game,set,ct)).PackageHash==expectedHash;}catch(Exception ex)when(ex is InvalidDataException or JsonException){}
                    if(!usable){await PreserveDiagnosticAsync(temp,dir,ct);File.Delete(temp);}
                }
                if(!File.Exists(temp))
                {
                    await using var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read);
                    await using var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,FileOptions.WriteThrough);
                    await input.CopyToAsync(output,ct);output.Flush(true);
                }
            }
            if((await codec.ValidateAsync(temp,game,set,ct)).PackageHash!=expectedHash)throw new InvalidDataException("Staging de historial sin verificar.");
            if(File.Exists(blob))await PreserveDiagnosticAsync(blob,dir,ct);
            if(RecoveryCheckpoint is not null)await RecoveryCheckpoint("BackupVerified",ct);
            ct.ThrowIfCancellationRequested();await ReplacePreservingAsync(temp,blob,dir,ct);
            if((await codec.ValidateAsync(blob,game,set,ct)).PackageHash!=expectedHash)throw new InvalidDataException("Historial recuperado sin readback válido.");
            if(RecoveryCheckpoint is not null)await RecoveryCheckpoint("BlobReplaced",ct);
        }
        var m=verified.Manifest;var content=StableSnapshotService.CalculateManifestContentHash(m);
        var id=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(set+"|"+m.DeviceId+"|"+content)));
        foreach(var record in Directory.GetFiles(dir,"*.json"))
        {
            Plain(record);
            try{await ReadAsync(record,game,ct);continue;}
            catch(Exception ex)when(ex is InvalidDataException or JsonException or FileNotFoundException){}
            ProtectedSaveVersion? declared=null;try{declared=JsonSerializer.Deserialize<ProtectedSaveVersion>(await File.ReadAllTextAsync(record,ct));}catch(JsonException){}
            var recordId=Path.GetFileNameWithoutExtension(record);
            if(recordId!=id&&(declared is null||declared.Id!=recordId||declared.GameId!=game||declared.SaveSetId!=set||declared.PackageHash!=expectedHash||declared.PackageId!=m.PackageId))continue;
            await PreserveDiagnosticAsync(record,dir,ct);
            var recovered=new ProtectedSaveVersion(recordId,game,set,m.DeviceId,m.DeviceId.ToString(),m.CreatedUtc,m.CommitId,m.PackageId,expectedHash,content,verified.PackageSize,"Historial recuperado desde copia exacta",blob);
            var pending=record+".repair.tmp";Plain(pending);
            await using(var file=new FileStream(pending,FileMode.Create,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough)){await file.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(recovered),ct);file.Flush(true);}
            ct.ThrowIfCancellationRequested();await ReplacePreservingAsync(pending,record,dir,ct);
            await ReadAsync(record,game,ct);
            if(RecoveryCheckpoint is not null)await RecoveryCheckpoint("IndexReplaced",ct);
        }
    }
    private static async Task PreserveDiagnosticAsync(string file,string dir,CancellationToken ct,string? logicalName=null)
    {
        Plain(file);var bytes=await File.ReadAllBytesAsync(file,ct);var hash=Convert.ToHexString(SHA256.HashData(bytes));
        var diagnostics=Path.Combine(dir,"CorruptHistory");Plain(diagnostics);Directory.CreateDirectory(diagnostics);
        var destination=Path.Combine(diagnostics,(logicalName??Path.GetFileName(file))+"."+hash+".bak");Plain(destination);
        if(!File.Exists(destination))
        {
            await using var output=new FileStream(destination,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,FileOptions.WriteThrough);
            await output.WriteAsync(bytes,ct);output.Flush(true);
        }
        if(Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(destination,ct)))!=hash)throw new InvalidDataException("El respaldo diagnóstico no coincide; recuperación detenida.");
    }
    private static async Task ReplacePreservingAsync(string temp,string target,string dir,CancellationToken ct)
    {
        if(!File.Exists(target)){File.Move(temp,target,false);return;}
        // File.Replace preserves the actual displaced file even if an external writer raced
        // with the earlier backup. Never discard such a variant or overwrite its diagnostics.
        var displaced=target+".displaced-"+Guid.NewGuid().ToString("N");File.Replace(temp,target,displaced);
        await PreserveDiagnosticAsync(displaced,dir,CancellationToken.None,Path.GetFileName(target));File.Delete(displaced);
    }
    public async Task<ProtectedSaveVersion> PreservePackageAsync(string package,Guid game,Guid set,string deviceName,string reason,CancellationToken ct=default)
    {
        var checkedPackage=await codec.ValidateAsync(package,game,set,ct);var m=checkedPackage.Manifest;
        Plain(root);Directory.CreateDirectory(root);var dir=GameRoot(game);Plain(dir);Directory.CreateDirectory(dir);
        var lockPath=Path.Combine(dir,"history.lock");Plain(lockPath);await using var lease=new FileStream(lockPath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var content=StableSnapshotService.CalculateManifestContentHash(m);
        // Same content is retained once per origin; distinct source identities remain in the index.
        var id=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(set+"|"+m.DeviceId+"|"+content)));
        var record=Path.Combine(dir,id+".json");if(File.Exists(record))return await ReadAsync(record,game,ct);
        var blob=Path.Combine(dir,checkedPackage.PackageHash+".gshpack");Plain(blob);
        if(!File.Exists(blob))
        {
            var temp=blob+".tmp-"+Guid.NewGuid().ToString("N");
            try { await using(var input=File.OpenRead(package))await using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,FileOptions.Asynchronous|FileOptions.WriteThrough)){await input.CopyToAsync(output,ct);await output.FlushAsync(ct);output.Flush(true);}
                if((await codec.ValidateAsync(temp,game,set,ct)).PackageHash!=checkedPackage.PackageHash)throw new InvalidDataException("La copia no coincide.");File.Move(temp,blob,false);
            } finally {if(File.Exists(temp))File.Delete(temp);}
        }
        if((await codec.ValidateAsync(blob,game,set,ct)).PackageHash!=checkedPackage.PackageHash)throw new InvalidDataException("Copia previa alterada.");
        var v=new ProtectedSaveVersion(id,game,set,m.DeviceId,deviceName,m.CreatedUtc,m.CommitId,m.PackageId,checkedPackage.PackageHash,content,checkedPackage.PackageSize,reason,blob);
        var pending=record+".tmp-"+Guid.NewGuid().ToString("N");
        try {var bytes=JsonSerializer.SerializeToUtf8Bytes(v);await using(var file=new FileStream(pending,FileMode.CreateNew,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough)){await file.WriteAsync(bytes,ct);file.Flush(true);}File.Move(pending,record,false);}
        finally {if(File.Exists(pending))File.Delete(pending);}
        return await ReadAsync(record,game,ct);
    }
    public async Task<ProtectedSaveVersion> PreserveCurrentAsync(GameSaveSet set,Guid device,string source,StableSnapshotService snapshots,CancellationToken ct=default)
    {
        var hash=await snapshots.CalculateContentHashAsync(source,ct);
        var prior=(await ListAsync(set.GameId,ct)).FirstOrDefault(v=>v.SaveSetId==set.Id&&v.DeviceId==device&&v.ContentHash==hash);
        if(prior is not null)return prior;
        var work=Path.Combine(GameRoot(set.GameId),"staging-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(work);
        try {var snapshot=await snapshots.CreateAsync(source,Path.Combine(work,"save"),ct:ct);var p=await codec.CreateAsync(snapshot.Path,Path.Combine(work,"save.gshpack"),set.GameId,set.Id,device,set.CurrentCommitId,Guid.NewGuid(),ct:ct);return await PreservePackageAsync(p.LocalPath,set.GameId,set.Id,Environment.MachineName,"Partida actual antes de restaurar",ct);}
        finally {if(Directory.Exists(work))Directory.Delete(work,true);}
    }
    public async Task<long> UsedBytesAsync(Guid game,CancellationToken ct=default)=> (await ListAsync(game,ct)).DistinctBy(v=>v.PackageHash).Sum(v=>v.Size);
}
