using System.Security.Cryptography;
using System.Text;
using SynCore.Core;

namespace SynCore.Infrastructure;

public static class CloudStateMachine
{
    private static readonly IReadOnlyDictionary<CloudEngineState,HashSet<CloudEngineState>> Allowed=new Dictionary<CloudEngineState,HashSet<CloudEngineState>>
    {
        [CloudEngineState.Uninitialized]=[CloudEngineState.LocalReady,CloudEngineState.NeedsAttention,CloudEngineState.RecoveryRequired],
        [CloudEngineState.LocalReady]=[CloudEngineState.PreflightChecking,CloudEngineState.Playing,CloudEngineState.PackagePending,CloudEngineState.OfflinePending,CloudEngineState.NeedsAttention],
        [CloudEngineState.Synced]=[CloudEngineState.PreflightChecking,CloudEngineState.Playing,CloudEngineState.DownloadPending,CloudEngineState.InterruptedSession,CloudEngineState.OfflinePending],
        [CloudEngineState.PreflightChecking]=[CloudEngineState.ReadyToPlay,CloudEngineState.DownloadPending,CloudEngineState.PackagePending,CloudEngineState.Conflict,CloudEngineState.OfflinePending,CloudEngineState.NeedsAttention],
        [CloudEngineState.DownloadPending]=[CloudEngineState.Downloading,CloudEngineState.Conflict,CloudEngineState.OfflinePending],
        [CloudEngineState.Downloading]=[CloudEngineState.ApplyingDownload,CloudEngineState.DownloadPending,CloudEngineState.NeedsAttention],
        [CloudEngineState.ApplyingDownload]=[CloudEngineState.ReadyToPlay,CloudEngineState.RecoveryRequired],
        [CloudEngineState.ReadyToPlay]=[CloudEngineState.Playing,CloudEngineState.LocalReady],
        [CloudEngineState.Playing]=[CloudEngineState.WaitingForStability,CloudEngineState.InterruptedSession],
        [CloudEngineState.WaitingForStability]=[CloudEngineState.CreatingSnapshot,CloudEngineState.OfflinePending,CloudEngineState.NeedsAttention],
        [CloudEngineState.CreatingSnapshot]=[CloudEngineState.ProtectedLocally,CloudEngineState.Synced,CloudEngineState.NeedsAttention],
        [CloudEngineState.ProtectedLocally]=[CloudEngineState.PackagePending,CloudEngineState.LocalReady],
        [CloudEngineState.PackagePending]=[CloudEngineState.Uploading,CloudEngineState.OfflinePending,CloudEngineState.Conflict],
        [CloudEngineState.Uploading]=[CloudEngineState.VerifyingRemote,CloudEngineState.PackagePending,CloudEngineState.OfflinePending],
        [CloudEngineState.VerifyingRemote]=[CloudEngineState.Publishing,CloudEngineState.PackagePending,CloudEngineState.NeedsAttention],
        [CloudEngineState.Publishing]=[CloudEngineState.CleanupPending,CloudEngineState.Conflict,CloudEngineState.PackagePending],
        [CloudEngineState.CleanupPending]=[CloudEngineState.Synced,CloudEngineState.NeedsAttention],
        [CloudEngineState.OfflinePending]=[CloudEngineState.PackagePending,CloudEngineState.PreflightChecking,CloudEngineState.Playing],
        [CloudEngineState.InterruptedSession]=[CloudEngineState.WaitingForStability,CloudEngineState.RecoveryRequired],
        [CloudEngineState.Conflict]=[CloudEngineState.LocalReady,CloudEngineState.Synced,CloudEngineState.NeedsAttention],
        [CloudEngineState.NeedsAttention]=[CloudEngineState.RecoveryRequired,CloudEngineState.LocalReady],
        [CloudEngineState.RecoveryRequired]=[CloudEngineState.LocalReady,CloudEngineState.NeedsAttention]
    };
    public static bool CanTransition(CloudEngineState from,CloudEngineState to)=>from==to||Allowed.GetValueOrDefault(from)?.Contains(to)==true;
    public static void Transition(GameSaveSet saveSet,CloudEngineState next){if(!CanTransition(saveSet.State,next))throw new InvalidOperationException($"Transición de nube inválida: {saveSet.State} → {next}.");saveSet.State=next;saveSet.UpdatedUtc=DateTimeOffset.UtcNow;}
}

public sealed record StableSnapshotResult(string Path,string ContentHash,long FileCount,long TotalBytes);

public sealed class StableSnapshotService
{
    public async Task<string> CalculateContentHashAsync(string source,CancellationToken ct=default)=>(await FingerprintAsync(Path.TrimEndingDirectorySeparator(Path.GetFullPath(source)),ct)).Hash;
    public static string CalculateManifestContentHash(SavePackageManifest manifest)
    {
        var values=manifest.Entries.Where(value=>!value.IsDirectory).OrderBy(value=>value.RelativePath,StringComparer.OrdinalIgnoreCase).Select(value=>value.RelativePath+"|"+value.Size+"|"+value.Sha256)
            .Concat(manifest.Entries.Where(value=>value.IsDirectory).OrderBy(value=>value.RelativePath,StringComparer.OrdinalIgnoreCase).Select(value=>value.RelativePath+"/|0|"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",values))));
    }

    public async Task<StableSnapshotResult> CreateAsync(string source,string destination,int stableObservations=3,TimeSpan? interval=null,CancellationToken ct=default,TimeSpan? timeout=null,Func<CancellationToken,Task>? duringCopy=null)
    {
        source=Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));destination=Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));if(!Directory.Exists(source))throw new DirectoryNotFoundException(source);EnsureSafeTree(source);stableObservations=Math.Max(2,stableObservations);interval??=TimeSpan.FromMilliseconds(150);
        // Quiescence is detected from cheap metadata (path, size, last write). The expensive SHA-256 passes only run once the
        // tree is quiet, so large saves no longer exhaust the stability window just by being hashed repeatedly.
        string? stable=null;var consecutive=0;var started=DateTimeOffset.UtcNow;timeout??=TimeSpan.FromSeconds(30);
        while(consecutive<stableObservations){if(DateTimeOffset.UtcNow-started>timeout.Value)throw new TimeoutException("La partida no alcanzó un estado estable dentro del límite seguro: algún archivo seguía cambiando.");var current=MetadataFingerprint(source,ct);consecutive=stable is not null&&stable==current?consecutive+1:1;stable=current;if(consecutive<stableObservations)await Task.Delay(interval.Value,ct);}
        if(Directory.Exists(destination))throw new IOException("El destino del snapshot ya existe.");Directory.CreateDirectory(destination);
        try
        {
            await CopySafeAsync(source,destination,ct,duringCopy);
            var sourceAfter=await FingerprintAsync(source,ct);var target=await FingerprintAsync(destination,ct);
            if(stable!=MetadataFingerprint(source,ct)||sourceAfter.Hash!=target.Hash)throw new IOException("El guardado cambió durante el snapshot.");
            await FlushTreeAsync(destination,ct);return new(destination,target.Hash,target.Files,target.Bytes);
        }
        catch{try{if(Directory.Exists(destination))Directory.Delete(destination,true);}catch{}throw;}
    }
    private static void EnsureSafeTree(string root)
    {
        if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("La raíz del guardado es un reparse point inesperado: "+root);
        foreach(var path in Directory.EnumerateFileSystemEntries(root,"*",SearchOption.AllDirectories))if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("El guardado contiene un reparse point (enlace o marcador de nube) que no puede protegerse: "+Path.GetRelativePath(root,path));
    }
    private static async Task CopySafeAsync(string source,string destination,CancellationToken ct,Func<CancellationToken,Task>? duringCopy)
    {
        foreach(var directory in Directory.EnumerateDirectories(source,"*",SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase)){ct.ThrowIfCancellationRequested();Directory.CreateDirectory(Path.Combine(destination,Path.GetRelativePath(source,directory)));}
        var injected=false;
        foreach(var file in Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();var target=Path.Combine(destination,Path.GetRelativePath(source,file));Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            await using(var input=await OpenReadAsync(file,ct))using(var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,FileOptions.WriteThrough)){await input.CopyToAsync(output,ct);output.Flush(true);}
            // Keep the original modification time: some games pick "the newest" slot by timestamp. Content hashes ignore it.
            try{File.SetLastWriteTimeUtc(target,File.GetLastWriteTimeUtc(file));}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException){}
            if(!injected&&duringCopy is not null){injected=true;await duringCopy(ct);}
        }
    }

    // A file briefly held open by another process (launcher, anti-cheat, cloud client) must not abort the whole snapshot.
    private static async Task<FileStream> OpenReadAsync(string path,CancellationToken ct)
    {
        for(var attempt=1;;attempt++)
        {
            try{return new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,131072,FileOptions.Asynchronous|FileOptions.SequentialScan);}
            catch(IOException ex)when(ex is not FileNotFoundException and not DirectoryNotFoundException&&attempt<6){await Task.Delay(TimeSpan.FromMilliseconds(150*attempt),ct);}
            catch(IOException ex)when(ex is not FileNotFoundException and not DirectoryNotFoundException){throw new IOException("No se pudo leer un archivo de la partida porque otro programa lo mantiene bloqueado: "+path,ex);}
        }
    }

    private static string MetadataFingerprint(string root,CancellationToken ct)
    {
        var values=new List<string>();
        foreach(var file in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();var relative=Path.GetRelativePath(root,file).Replace('\\','/');
            try{var info=new FileInfo(file);values.Add(relative+"|"+info.Length+"|"+info.LastWriteTimeUtc.Ticks);}catch(IOException){values.Add(relative+"|gone");}
        }
        foreach(var directory in Directory.EnumerateDirectories(root,"*",SearchOption.AllDirectories).Where(value=>!Directory.EnumerateFileSystemEntries(value).Any()).Order(StringComparer.OrdinalIgnoreCase))values.Add(Path.GetRelativePath(root,directory).Replace('\\','/')+"/|0|");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",values))));
    }
    private static async Task<TreeState> FingerprintAsync(string root,CancellationToken ct){var values=new List<string>();long bytes=0,files=0;foreach(var file in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase)){ct.ThrowIfCancellationRequested();var relative=Path.GetRelativePath(root,file).Replace('\\','/');SavePackageCodec.ValidateRelativePath(relative);await using var stream=await OpenReadAsync(file,ct);var hash=Convert.ToHexString(await SHA256.HashDataAsync(stream,ct));var length=new FileInfo(file).Length;values.Add(relative+"|"+length+"|"+hash);bytes+=length;files++;}foreach(var directory in Directory.EnumerateDirectories(root,"*",SearchOption.AllDirectories).Where(value=>!Directory.EnumerateFileSystemEntries(value).Any()).Order(StringComparer.OrdinalIgnoreCase))values.Add(Path.GetRelativePath(root,directory).Replace('\\','/')+"/|0|");var canonical=string.Join("\n",values);return new(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))),files,bytes);}
    private static async Task FlushTreeAsync(string root,CancellationToken ct){foreach(var file in Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories)){await using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,1,FileOptions.Asynchronous);await stream.FlushAsync(ct);}}
    private sealed record TreeState(string Hash,long Files,long Bytes);
}
