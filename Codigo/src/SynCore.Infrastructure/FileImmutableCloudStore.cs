using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed class FileImmutableCloudStore(string root,SavePackageCodec codec):IImmutableCloudStore,IConditionalSessionLeaseStore
{
    private static readonly JsonSerializerOptions JsonOptions=new(){WriteIndented=true};
    private string GameRoot(Guid gameId)=>Path.Combine(Path.GetFullPath(root),"Games",gameId.ToString("N"));
    public async Task<RemoteCloudState?> ReadStateAsync(Guid gameId,CancellationToken ct=default)=>await ReadAsync<RemoteCloudState>(Path.Combine(GameRoot(gameId),"State","current.json"),ct);
    public async Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid gameId,CancellationToken ct=default){var directory=Path.Combine(GameRoot(gameId),"Commits");if(!Directory.Exists(directory))return[];var values=new List<RemoteCommit>();foreach(var file in Directory.EnumerateFiles(directory,"*.json").Order(StringComparer.OrdinalIgnoreCase)){var value=await ReadAsync<RemoteCommit>(file,ct);if(value is not null&&value.GameId==gameId)values.Add(value);}return values;}
    public async Task PutPackageAsync(SavePackageRecord package,CancellationToken ct=default){var target=Path.Combine(GameRoot(package.GameId),"Packages",package.PackageId+".gshpack");Directory.CreateDirectory(Path.GetDirectoryName(target)!);if(File.Exists(target)){var existing=await codec.ValidateAsync(target,package.GameId,package.SaveSetId,ct);if(!existing.PackageHash.Equals(package.PackageHash,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("PackageId remoto reutilizado con contenido diferente.");return;}var temp=target+".tmp";try{if(File.Exists(temp))File.Delete(temp);await using(var input=new FileStream(package.LocalPath,FileMode.Open,FileAccess.Read,FileShare.Read,131072,FileOptions.Asynchronous|FileOptions.SequentialScan))await using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,FileOptions.Asynchronous|FileOptions.WriteThrough)){await input.CopyToAsync(output,ct);await output.FlushAsync(ct);output.Flush(true);}var verified=await codec.ValidateAsync(temp,package.GameId,package.SaveSetId,ct);if(!verified.PackageHash.Equals(package.PackageHash,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("El paquete remoto no coincide con el local.");File.Move(temp,target);}catch{try{if(File.Exists(temp))File.Delete(temp);}catch{}throw;}}
    public Task<Stream> OpenPackageAsync(Guid gameId,string packageId,CancellationToken ct=default){Stream stream=new FileStream(Path.Combine(GameRoot(gameId),"Packages",packageId+".gshpack"),FileMode.Open,FileAccess.Read,FileShare.Read,131072,FileOptions.Asynchronous|FileOptions.SequentialScan);return Task.FromResult(stream);}
    public async Task PutCommitAsync(RemoteCommit commit,CancellationToken ct=default){var path=Path.Combine(GameRoot(commit.GameId),"Commits",commit.CommitId+".json");if(File.Exists(path)){var existing=await ReadAsync<RemoteCommit>(path,ct)??throw new InvalidDataException("Commit remoto vacío.");if(JsonSerializer.Serialize(existing)!=JsonSerializer.Serialize(commit))throw new InvalidDataException("CommitId reutilizado con contenido diferente.");return;}await WriteNewAsync(path,commit,ct);}
    public Task WriteStateAsync(RemoteCloudState state,CancellationToken ct=default)=>WriteReplaceAsync(Path.Combine(GameRoot(state.GameId),"State","current.json"),state,ct);
    public Task<SessionLease?> ReadLeaseAsync(Guid gameId,CancellationToken ct=default)=>ReadAsync<SessionLease>(Path.Combine(GameRoot(gameId),"State","lease.json"),ct);
    public async Task WriteLeaseAsync(SessionLease lease,CancellationToken ct=default)
    {
        await using var gate=await AcquireLeaseWriteAsync(lease.GameId,ct);
        await WriteReplaceAsync(Path.Combine(GameRoot(lease.GameId),"State","lease.json"),lease,ct);
    }
    public async Task<bool> TryCompleteLeaseAsync(SessionLease expected,string completedCommitId,CancellationToken ct=default)
    {
        await using var gate=await AcquireLeaseWriteAsync(expected.GameId,ct);
        var observed=await ReadLeaseAsync(expected.GameId,ct);
        if(observed is null||JsonSerializer.Serialize(observed,JsonOptions)!=JsonSerializer.Serialize(expected,JsonOptions))return false;
        await WriteReplaceAsync(Path.Combine(GameRoot(expected.GameId),"State","lease.json"),new SessionLease{SessionId=expected.SessionId,GameId=expected.GameId,SaveSetId=expected.SaveSetId,DeviceId=expected.DeviceId,BaseCommitId=completedCommitId,StartedUtc=expected.StartedUtc,ExpiresUtc=DateTimeOffset.UtcNow,State="Completed"},ct);
        return true;
    }
    private async Task<FileStream> AcquireLeaseWriteAsync(Guid gameId,CancellationToken ct)
    {
        var directory=Path.Combine(GameRoot(gameId),"State");Directory.CreateDirectory(directory);
        while(true)
        {
            ct.ThrowIfCancellationRequested();
            try{return new FileStream(Path.Combine(directory,"lease.write.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose);}
            catch(IOException error)when((error.HResult&0xffff) is 32 or 33){await Task.Delay(20,ct);}
        }
    }
    public Task<IReadOnlyList<string>> CollectGarbageAsync(Guid gameId,IReadOnlySet<string> retainedPackageIds,DateTimeOffset olderThan,CancellationToken ct=default){var directory=Path.Combine(GameRoot(gameId),"Packages");var recovery=Path.Combine(GameRoot(gameId),"Recovery");if(!Directory.Exists(directory))return Task.FromResult<IReadOnlyList<string>>([]);Directory.CreateDirectory(recovery);var archived=new List<string>();foreach(var file in Directory.EnumerateFiles(directory,"*.gshpack")){ct.ThrowIfCancellationRequested();var id=Path.GetFileNameWithoutExtension(file);if(retainedPackageIds.Contains(id)||File.GetCreationTimeUtc(file)>=olderThan.UtcDateTime)continue;var target=Path.Combine(recovery,Path.GetFileName(file)+".orphan");if(!File.Exists(target))File.Move(file,target);archived.Add(id);}return Task.FromResult<IReadOnlyList<string>>(archived);}
    public async Task PublishManualRecoveryAsync(ManualRecoverySnapshot snapshot,CancellationToken ct=default){var preparation=await PrepareManualRecoveryAsync(snapshot,ct);if(preparation is not null)await PromoteManualRecoveryAsync(snapshot,preparation,ct);}
    public async Task<ManualRecoveryPreparation?> PrepareManualRecoveryAsync(ManualRecoverySnapshot snapshot,CancellationToken ct=default)
    {
        if(await IsManualRecoveryCurrentAsync(snapshot.GameId,snapshot.CurrentPackageId??"",snapshot.PreviousPackageId,snapshot.PortablePath,ct))return new(null,ManualLayoutFingerprint(snapshot),true);
        var stage=ManualStagePath(snapshot);var intent=stage+".intent.json";if(Directory.Exists(stage))Directory.Delete(stage,true);if(File.Exists(intent))File.Delete(intent);Directory.CreateDirectory(Path.GetDirectoryName(stage)!);
        await ManualRecoveryMaterializer.CreateAsync(snapshot,stage,ct);
        await WriteReplaceAsync(intent,new ManualRecoveryIntent(snapshot.GameId,snapshot.CurrentPackageId,snapshot.PackageHash,snapshot.BaseCommitId,ManualLayoutFingerprint(snapshot)),ct);
        return new(ManualStageId(snapshot),ManualLayoutFingerprint(snapshot));
    }
    public async Task PromoteManualRecoveryAsync(ManualRecoverySnapshot snapshot,ManualRecoveryPreparation preparation,CancellationToken ct=default)
    {
        if(preparation.AlreadyCurrent)return;
        if(string.IsNullOrWhiteSpace(preparation.StagingId))throw new InvalidDataException("Falta el staging durable de recuperación manual.");
        var stage=ManualStagePath(snapshot,preparation.StagingId);var intentPath=stage+".intent.json";var intent=await ReadAsync<ManualRecoveryIntent>(intentPath,ct);
        if(intent is null||intent.GameId!=snapshot.GameId||intent.CurrentPackageId!=snapshot.CurrentPackageId||intent.PackageHash!=snapshot.PackageHash||intent.LayoutFingerprint!=preparation.LayoutFingerprint)throw new InvalidDataException("El staging de recuperación manual no pertenece a este intento durable.");
        var parent=Path.Combine(GameRoot(snapshot.GameId),"ManualRecovery");var target=Path.Combine(GameRoot(snapshot.GameId),"Recuperación manual");var old=target+".old";
        if(!Directory.Exists(stage))throw new FileNotFoundException("Falta el staging durable de recuperación manual.");
        try{if(Directory.Exists(old))Directory.Delete(old,true);if(Directory.Exists(target))Directory.Move(target,old);Directory.Move(stage,target);if(File.Exists(intentPath))File.Delete(intentPath);if(Directory.Exists(old))Directory.Delete(old,true);await File.WriteAllTextAsync(parent+".state",(snapshot.CurrentPackageId??"")+"\n"+(snapshot.PreviousPackageId??"")+"\n"+(snapshot.PortablePath??"")+"\n3",ct);}
        catch{if(!Directory.Exists(target)&&Directory.Exists(old))Directory.Move(old,target);throw;}
        finally{if(Directory.Exists(stage))Directory.Delete(stage,true);if(File.Exists(intentPath))File.Delete(intentPath);}
    }
    public Task AbortManualRecoveryPreparationAsync(ManualRecoverySnapshot snapshot,ManualRecoveryPreparation preparation,CancellationToken ct=default){if(string.IsNullOrWhiteSpace(preparation.StagingId)||preparation.AlreadyCurrent)return Task.CompletedTask;var stage=ManualStagePath(snapshot,preparation.StagingId);if(Directory.Exists(stage))Directory.Delete(stage,true);var intent=stage+".intent.json";if(File.Exists(intent))File.Delete(intent);return Task.CompletedTask;}
    public async Task<bool> IsManualRecoveryCurrentAsync(Guid gameId,string currentPackageId,string? previousPackageId,string? portablePath=null,CancellationToken ct=default){var state=GameRoot(gameId)+Path.DirectorySeparatorChar+"ManualRecovery.state";if(!File.Exists(state))return false;var lines=await File.ReadAllLinesAsync(state,ct);return lines.ElementAtOrDefault(0)==currentPackageId&&lines.ElementAtOrDefault(1)==(previousPackageId??"")&&lines.ElementAtOrDefault(2)==(portablePath??"")&&lines.ElementAtOrDefault(3)=="3"&&Directory.Exists(Path.Combine(GameRoot(gameId),"Recuperación manual"));}
    public async Task<string?> ReadManualRecoveryPortablePathAsync(Guid gameId,Guid saveSetId,string currentPackageId,CancellationToken ct=default)
    {
        var state=await ReadStateAsync(gameId,ct);if(state?.SaveSetId!=saveSetId||state.CurrentPackageId!=currentPackageId)return null;
        var path=Path.Combine(GameRoot(gameId),"ManualRecovery.state");if(!File.Exists(path))return null;
        var lines=await File.ReadAllLinesAsync(path,ct);var portable=lines.ElementAtOrDefault(2);
        return lines.ElementAtOrDefault(0)==currentPackageId&&lines.ElementAtOrDefault(3)=="3"&&Directory.Exists(Path.Combine(GameRoot(gameId),"Recuperación manual"))&&PortableSavePath.IsSafe(portable)?portable:null;
    }
    private static async Task<T?> ReadAsync<T>(string path,CancellationToken ct){if(!File.Exists(path))return default;await using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.Asynchronous|FileOptions.SequentialScan);return await JsonSerializer.DeserializeAsync<T>(stream,JsonOptions,ct);}
    private static async Task WriteNewAsync<T>(string path,T value,CancellationToken ct){Directory.CreateDirectory(Path.GetDirectoryName(path)!);await using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous|FileOptions.WriteThrough);await JsonSerializer.SerializeAsync(stream,value,JsonOptions,ct);await stream.FlushAsync(ct);stream.Flush(true);}
    private static async Task WriteReplaceAsync<T>(string path,T value,CancellationToken ct){Directory.CreateDirectory(Path.GetDirectoryName(path)!);var temp=path+".tmp";await using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None,65536,FileOptions.Asynchronous|FileOptions.WriteThrough)){await JsonSerializer.SerializeAsync(stream,value,JsonOptions,ct);await stream.FlushAsync(ct);stream.Flush(true);}File.Move(temp,path,true);}
    private string ManualStagePath(ManualRecoverySnapshot snapshot,string? id=null)=>Path.Combine(GameRoot(snapshot.GameId),".ManualRecovery.staging",id??ManualStageId(snapshot));
    private static string ManualStageId(ManualRecoverySnapshot snapshot)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{snapshot.GameId:N}|{snapshot.CurrentPackageId}|{snapshot.PackageHash}|{snapshot.PortablePath}"))[..16]).ToLowerInvariant();
    private static string ManualLayoutFingerprint(ManualRecoverySnapshot snapshot)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{snapshot.CurrentPackageId}|{snapshot.PreviousPackageId}|{snapshot.PortablePath}|{snapshot.PackageHash}"))).ToLowerInvariant();
    private sealed record ManualRecoveryIntent(Guid GameId,string? CurrentPackageId,string? PackageHash,string? BaseCommitId,string LayoutFingerprint);
}

// Used only by the isolated visual repair simulation. The same immutable
// cloud operations run against a local backend with a small real async delay,
// so the production Transfer Center can render their actual lifecycle.
public sealed class DelayedImmutableCloudStore(IImmutableCloudStore inner,TimeSpan delay):IImmutableCloudStore
{
    private Task PauseAsync(CancellationToken ct)=>Task.Delay(delay,ct);
    public async Task<RemoteCloudState?> ReadStateAsync(Guid gameId,CancellationToken ct=default){await PauseAsync(ct);return await inner.ReadStateAsync(gameId,ct);}
    public async Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid gameId,CancellationToken ct=default){await PauseAsync(ct);return await inner.ListCommitsAsync(gameId,ct);}
    public async Task PutPackageAsync(SavePackageRecord package,CancellationToken ct=default){await PauseAsync(ct);await inner.PutPackageAsync(package,ct);}
    public async Task<Stream> OpenPackageAsync(Guid gameId,string packageId,CancellationToken ct=default){await PauseAsync(ct);return await inner.OpenPackageAsync(gameId,packageId,ct);}
    public async Task PutCommitAsync(RemoteCommit commit,CancellationToken ct=default){await PauseAsync(ct);await inner.PutCommitAsync(commit,ct);}
    public async Task WriteStateAsync(RemoteCloudState state,CancellationToken ct=default){await PauseAsync(ct);await inner.WriteStateAsync(state,ct);}
    public async Task<SessionLease?> ReadLeaseAsync(Guid gameId,CancellationToken ct=default){await PauseAsync(ct);return await inner.ReadLeaseAsync(gameId,ct);}
    public async Task WriteLeaseAsync(SessionLease lease,CancellationToken ct=default){await PauseAsync(ct);await inner.WriteLeaseAsync(lease,ct);}
    public async Task<IReadOnlyList<string>> CollectGarbageAsync(Guid gameId,IReadOnlySet<string> retainedPackageIds,DateTimeOffset olderThan,CancellationToken ct=default){await PauseAsync(ct);return await inner.CollectGarbageAsync(gameId,retainedPackageIds,olderThan,ct);}
    public async Task RepairReferencesAsync(Guid gameId,CancellationToken ct=default){await PauseAsync(ct);await inner.RepairReferencesAsync(gameId,ct);}
    public async Task PublishManualRecoveryAsync(ManualRecoverySnapshot snapshot,CancellationToken ct=default){await PauseAsync(ct);await inner.PublishManualRecoveryAsync(snapshot,ct);}
    public async Task<ManualRecoveryPreparation?> PrepareManualRecoveryAsync(ManualRecoverySnapshot snapshot,CancellationToken ct=default){await PauseAsync(ct);return await inner.PrepareManualRecoveryAsync(snapshot,ct);}
    public async Task PromoteManualRecoveryAsync(ManualRecoverySnapshot snapshot,ManualRecoveryPreparation preparation,CancellationToken ct=default){await PauseAsync(ct);await inner.PromoteManualRecoveryAsync(snapshot,preparation,ct);}
    public async Task AbortManualRecoveryPreparationAsync(ManualRecoverySnapshot snapshot,ManualRecoveryPreparation preparation,CancellationToken ct=default){await PauseAsync(ct);await inner.AbortManualRecoveryPreparationAsync(snapshot,preparation,ct);}
    public async Task<bool> IsManualRecoveryCurrentAsync(Guid gameId,string currentPackageId,string? previousPackageId,string? portablePath=null,CancellationToken ct=default){await PauseAsync(ct);return await inner.IsManualRecoveryCurrentAsync(gameId,currentPackageId,previousPackageId,portablePath,ct);}
    public async Task<string?> ReadManualRecoveryPortablePathAsync(Guid gameId,Guid saveSetId,string currentPackageId,CancellationToken ct=default){await PauseAsync(ct);return await inner.ReadManualRecoveryPortablePathAsync(gameId,saveSetId,currentPackageId,ct);}
}

public sealed record RemoteGraphResult(RemoteCommit? Current,IReadOnlyList<RemoteCommit> Tips,bool HasConflict)
{
    public static RemoteGraphResult Build(IReadOnlyList<RemoteCommit> commits)
    {
        if(commits.Count==0)return new(null,[],false);if(commits.Select(value=>value.CommitId).Distinct(StringComparer.Ordinal).Count()!=commits.Count)throw new InvalidDataException("CommitId remoto duplicado.");var ids=commits.Select(value=>value.CommitId).ToHashSet(StringComparer.Ordinal);foreach(var commit in commits)if(commit.ParentCommitId is not null&&!ids.Contains(commit.ParentCommitId)&&commits.Count(value=>value.ParentCommitId==commit.ParentCommitId)>1)throw new InvalidDataException("Grafo remoto incompleto y bifurcado.");var parentIds=commits.Where(value=>value.ParentCommitId is not null).Select(value=>value.ParentCommitId!).Concat(commits.SelectMany(value=>value.SupersedesCommitIds)).ToHashSet(StringComparer.Ordinal);var tips=commits.Where(value=>!parentIds.Contains(value.CommitId)).OrderBy(value=>value.CommitId,StringComparer.Ordinal).ToArray();return new(tips.Length==1?tips[0]:null,tips,tips.Length>1);
    }
}
