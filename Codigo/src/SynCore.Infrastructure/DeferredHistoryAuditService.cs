using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Runtime.CompilerServices;
using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed record HistoryAuditRunResult(Guid GameId,HistoryAuditStage State,string? AuditedThrough,bool Repaired,string? Error=null);

public interface IHistoricalCommitRepairStore
{
    Task<bool> RepairHistoricalCommitsAsync(Guid gameId,ICloudStateRepository repository,CancellationToken ct=default);
}

internal sealed class CloudRepairDeferredException(string message):IOException(message);

public sealed class DeferredHistoryAuditService(IImmutableCloudStore remote,ICloudStateRepository repository,string journalDirectory)
{
    internal TimeProvider? RepairClock { get; init; }
    private static readonly ConditionalWeakTable<IImmutableCloudStore,ConcurrentDictionary<Guid,SemaphoreSlim>> gates=new();
    private static readonly ConcurrentDictionary<string,SemaphoreSlim> packageVerificationGates=new(StringComparer.OrdinalIgnoreCase);
    private sealed record VerifiedPackage(Guid GameId,Guid SaveSetId,string PackageId,string ExpectedHash,string FileId,string ETag);

    public async Task<HistoryAuditRunResult> RunAsync(Guid gameId,CancellationToken ct=default,bool force=false,Action<Exception>? failureObserver=null)
    {
        var gate=gates.GetValue(remote,_=>new()).GetOrAdd(gameId,_=>new SemaphoreSlim(1,1));if(!await gate.WaitAsync(0,ct))return new(gameId,HistoryAuditStage.Running,null,false);
        try
        {
            for(var attempt=0;attempt<3;attempt++)
            {
                Exception? failure=null;
                HistoryAuditRunResult result;
                try{result=await RunOnceAsync(gameId,ct,force,ex=>failure=ex);}
                catch(GoogleDriveApiException ex)when(ex.StatusCode==System.Net.HttpStatusCode.PreconditionFailed)
                {failure=ex;result=new(gameId,HistoryAuditStage.Pending,null,false,ex.Message);}
                if(failure is not GoogleDriveApiException{StatusCode:System.Net.HttpStatusCode.PreconditionFailed})
                {if(failure is not null)failureObserver?.Invoke(failure);return result;}
                // Restart from a fresh HEAD and revalidate the whole chain. Never rebase an
                // old write or reuse an old watermark after another publisher wins CAS.
                if(attempt==2)
                {
                    var deferred=new IOException("El historial remoto sigue cambiando; se reintentará con espera limitada.",failure);
                    failureObserver?.Invoke(deferred);return result with{Error=deferred.Message};
                }
            }
            throw new InvalidOperationException("Auditoría sin resultado.");
        }
        finally{gate.Release();}
    }

    private async Task<HistoryAuditRunResult> RunOnceAsync(Guid gameId,CancellationToken ct,bool force,Action<Exception> failureObserver)
    {
            var state=await remote.ReadStateAsync(gameId,ct);if(state?.CurrentCommitId is null)return new(gameId,HistoryAuditStage.Completed,null,false);
            if(!force&&state.HistoryAuditState==HistoryAuditStage.Completed&&state.HistoryAuditedThrough==state.CurrentCommitId)return new(gameId,HistoryAuditStage.Completed,state.HistoryAuditedThrough,false);
            var target=state.CurrentCommitId;state.HistoryAuditTarget=target;state.HistoryAuditState=HistoryAuditStage.Running;state.HistoryAuditAttempts++;state.HistoryAuditError=null;state.UpdatedUtc=DateTimeOffset.UtcNow;await remote.WriteStateAsync(state,ct);
            var repaired=false;
            try
            {
                IReadOnlyList<RemoteCommit> commits;
                try{commits=await remote.ListCommitsAsync(gameId,ct);}
                catch(Exception ex)when(ex is InvalidDataException or System.Text.Json.JsonException)
                {
                    if(remote is not IHistoricalCommitRepairStore repair||!await repair.RepairHistoricalCommitsAsync(gameId,repository,ct))throw;
                    repaired=true;commits=await remote.ListCommitsAsync(gameId,ct);
                }
                var byId=commits.ToDictionary(value=>value.CommitId,StringComparer.Ordinal);if(!byId.TryGetValue(target,out var current))throw new InvalidDataException("HistoryAudit no encuentra Current.");if(current.PackageId!=state.CurrentPackageId)throw new InvalidDataException("HistoryAudit detectó una identidad Current inconsistente.");
                var chain=new List<RemoteCommit>();var seen=new HashSet<string>(StringComparer.Ordinal);for(var cursor=current;;)
                {
                    if(!seen.Add(cursor.CommitId))throw new InvalidDataException("HistoryAudit detectó un ciclo histórico.");
                    if(cursor.GameId!=gameId||cursor.SaveSetId!=state.SaveSetId||string.IsNullOrWhiteSpace(cursor.PackageId)||string.IsNullOrWhiteSpace(cursor.PackageHash))throw new InvalidDataException("HistoryAudit detectó metadata histórica inconsistente.");chain.Add(cursor);if(cursor.ParentCommitId is null)break;if(!byId.TryGetValue(cursor.ParentCommitId,out cursor!))throw new InvalidDataException("HistoryAudit detectó una cadena histórica incompleta.");
                }
                if(state.PreviousCommitId is not null&&(chain.Count<2||chain[1].CommitId!=state.PreviousCommitId||chain[1].PackageId!=state.PreviousPackageId))throw new InvalidDataException("HistoryAudit detectó Previous fuera de la cadena inmediata.");
                foreach(var commit in chain)
                {
                    if(await PackageMatchesAsync(commit,ct))continue;
                    repaired|=await TryRepairExactPackageAsync(state,commit,ct);
                    if(await PackageMatchesAsync(commit,ct))continue;
                    // A package that is truly absent from Drive (HTTP 404 / no managed item) is not corruption:
                    // recreate it from the exact verified local copy instead of failing terminally.
                    if(await TryRestoreMissingPackageAsync(commit,ct)){repaired=true;if(await PackageMatchesAsync(commit,ct))continue;}
                    throw new InvalidDataException($"HistoryAudit rechazó el package histórico {commit.PackageId}.");
                }
                state=await RequireSameCurrentAsync(gameId,state,ct);state.HistoryAuditState=HistoryAuditStage.Verified;state.HistoryAuditTarget=target;state.HistoryAuditError=null;state.UpdatedUtc=DateTimeOffset.UtcNow;await remote.WriteStateAsync(state,ct);
                state=await RequireSameCurrentAsync(gameId,state,ct);state.HistoryAuditedThrough=target;state.HistoryAuditState=HistoryAuditStage.Completed;state.HistoryAuditTarget=target;state.HistoryAuditError=null;state.UpdatedUtc=DateTimeOffset.UtcNow;await remote.WriteStateAsync(state,ct);
                return new(gameId,HistoryAuditStage.Completed,target,repaired);
            }
            catch(Exception ex)when(ex is not OperationCanceledException)
            {
                failureObserver?.Invoke(ex);
                if(ex is not GoogleDriveApiException{StatusCode:System.Net.HttpStatusCode.PreconditionFailed})await PersistPendingAsync(gameId,target,ex,CancellationToken.None);
                return new(gameId,HistoryAuditStage.Pending,state.HistoryAuditedThrough,repaired,ex.Message);
            }
    }

    public async Task<bool> CanRunGcAsync(Guid gameId,CancellationToken ct=default){var state=await remote.ReadStateAsync(gameId,ct);return state?.CurrentCommitId is not null&&state.HistoryAuditState==HistoryAuditStage.Completed&&state.HistoryAuditedThrough==state.CurrentCommitId;}

    // Recheck immutable bytes by strong revision and inspect the live chain without publishing
    // another audit watermark. GC separately rereads Current/references immediately before DELETE.
    public async Task<bool> RevalidateForGcAsync(Guid gameId,CancellationToken ct=default)
    {
        var state=await remote.ReadStateAsync(gameId,ct);
        if(state?.CurrentCommitId is null||state.HistoryAuditState!=HistoryAuditStage.Completed||state.HistoryAuditedThrough!=state.CurrentCommitId||state.HistoryAuditTarget!=state.CurrentCommitId)return false;
        var commits=await remote.ListCommitsAsync(gameId,ct);
        if(commits.Any(value=>value.GameId!=gameId||value.SaveSetId!=state.SaveSetId)||commits.Select(value=>value.CommitId).Distinct(StringComparer.Ordinal).Count()!=commits.Count)return false;
        var byId=commits.ToDictionary(value=>value.CommitId,StringComparer.Ordinal);
        if(!byId.TryGetValue(state.CurrentCommitId,out var current)||current.PackageId!=state.CurrentPackageId)return false;
        var seen=new HashSet<string>(StringComparer.Ordinal);var first=true;
        for(var cursor=current;;)
        {
            if(!seen.Add(cursor.CommitId)||string.IsNullOrWhiteSpace(cursor.PackageId)||string.IsNullOrWhiteSpace(cursor.PackageHash))return false;
            if(first&&state.PreviousCommitId is not null&&(cursor.ParentCommitId!=state.PreviousCommitId||!byId.TryGetValue(state.PreviousCommitId,out var previous)||previous.PackageId!=state.PreviousPackageId))return false;
            if(!await PackageMatchesAsync(cursor,ct))return false;
            if(cursor.ParentCommitId is null)break;
            if(!byId.TryGetValue(cursor.ParentCommitId,out cursor!))return false;
            first=false;
        }
        return true;
    }

    private async Task<bool> PackageMatchesAsync(RemoteCommit commit,CancellationToken ct)
    {
        try
        {
            if(remote is ICloudPackageRepairStore inspector)
            {
                if(remote is ICloudPackageRevisionStore revisions&&OperatingSystem.IsWindows())
                {
                    var packageVerificationProtector=new DpapiFileProtector("history-package-verification");
                    var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{commit.GameId:N}|{commit.SaveSetId:N}|{commit.PackageId}")));
                    var path=Path.Combine(journalDirectory,"verified-packages",key+".dat");
                    var gate=packageVerificationGates.GetOrAdd(path,_=>new SemaphoreSlim(1,1));
                    await gate.WaitAsync(ct);
                    try
                    {
                        VerifiedPackage? cached=null;
                        try{if(File.Exists(path))cached=JsonSerializer.Deserialize<VerifiedPackage>(packageVerificationProtector.Unprotect(await File.ReadAllBytesAsync(path,ct)));}
                        catch(Exception ex)when(ex is not OperationCanceledException){cached=null;}
                        if(cached is not null)
                        {
                            var revision=await revisions.ReadPackageRevisionAsync(commit.GameId,commit.PackageId,ct);
                            if(revision is not null&&cached.GameId==commit.GameId&&cached.SaveSetId==commit.SaveSetId&&cached.PackageId==commit.PackageId&&cached.ExpectedHash==commit.PackageHash&&cached.FileId==revision.FileId&&cached.ETag==revision.ETag&&MetadataMatches(commit,revision.Metadata))return true;
                        }
                        var inspected=await inspector.InspectPackageAsync(commit.GameId,commit.PackageId,ct);
                        if(inspected is null||!inspected.Sha256.Equals(commit.PackageHash,StringComparison.OrdinalIgnoreCase)||!MetadataMatches(commit,inspected.Metadata))return false;
                        var confirmed=await revisions.ReadPackageRevisionAsync(commit.GameId,commit.PackageId,ct);
                        if(confirmed is null||confirmed.FileId!=inspected.FileId||confirmed.ETag!=inspected.ETag||!MetadataMatches(commit,confirmed.Metadata))return false;
                        if(!string.IsNullOrWhiteSpace(inspected.ETag)&&!inspected.ETag.StartsWith("W/",StringComparison.Ordinal))
                        {
                            try
                            {
                                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                                var bytes=packageVerificationProtector.Protect(JsonSerializer.SerializeToUtf8Bytes(new VerifiedPackage(commit.GameId,commit.SaveSetId,commit.PackageId,commit.PackageHash,inspected.FileId,inspected.ETag)));
                                var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                                try{await File.WriteAllBytesAsync(temp,bytes,ct);File.Move(temp,path,true);}finally{if(File.Exists(temp))File.Delete(temp);CryptographicOperations.ZeroMemory(bytes);}
                            }
                            catch(Exception ex)when(ex is not OperationCanceledException){/* Cache failure cannot make an audit pass or block a verified package. */}
                        }
                        return true;
                    }
                    finally{gate.Release();}
                }
                var observed=await inspector.InspectPackageAsync(commit.GameId,commit.PackageId,ct);
                return observed is not null&&observed.Sha256.Equals(commit.PackageHash,StringComparison.OrdinalIgnoreCase)&&MetadataMatches(commit,observed.Metadata);
            }
            await using var stream=await remote.OpenPackageAsync(commit.GameId,commit.PackageId,ct);var hash=Convert.ToHexString(await SHA256.HashDataAsync(stream,ct));return hash.Equals(commit.PackageHash,StringComparison.OrdinalIgnoreCase);
        }
        catch(Exception ex)when(ex is FileNotFoundException or InvalidDataException or IOException or GoogleDriveApiException{StatusCode:System.Net.HttpStatusCode.NotFound}){return false;}
    }

    // Recreates a historical package that no longer exists remotely. Only a verified local copy whose
    // identity and SHA-256 equal the published commit is used; PutPackageAsync is idempotent and
    // verifies the upload by read-back, so nothing existing is ever overwritten.
    private async Task<bool> TryRestoreMissingPackageAsync(RemoteCommit commit,CancellationToken ct)
    {
        if(remote is not ICloudPackageRepairStore inspector)return false;
        var local=await repository.GetPackageAsync(commit.PackageId,ct);
        if(local is not{Verified:true}||local.GameId!=commit.GameId||local.SaveSetId!=commit.SaveSetId||!local.PackageHash.Equals(commit.PackageHash,StringComparison.OrdinalIgnoreCase)||!File.Exists(local.LocalPath))return false;
        try
        {
            CloudPackageObservation? observed;
            try{observed=await inspector.InspectPackageAsync(commit.GameId,commit.PackageId,ct);}
            catch(GoogleDriveApiException ex)when(ex.StatusCode==System.Net.HttpStatusCode.NotFound){observed=null;}
            if(observed is not null)return false;// Present but different: handled by the strong-revision corruption repair.
            // PackageHash is the SHA-256 of the whole package file, so equality also pins its manifest and identity.
            string localHash;await using(var stream=new FileStream(local.LocalPath,FileMode.Open,FileAccess.Read,FileShare.Read,131072,FileOptions.Asynchronous|FileOptions.SequentialScan))localHash=Convert.ToHexString(await SHA256.HashDataAsync(stream,ct));
            if(!localHash.Equals(commit.PackageHash,StringComparison.OrdinalIgnoreCase))return false;
            await remote.PutPackageAsync(local,ct);
            return true;
        }
        catch(Exception ex)when(ex is not OperationCanceledException){return false;}
    }

    private static bool MetadataMatches(RemoteCommit commit,IReadOnlyDictionary<string,string> metadata)
        =>metadata.GetValueOrDefault("gshGame")==commit.GameId.ToString("N")&&metadata.GetValueOrDefault("gshSaveSet")==commit.SaveSetId.ToString("N")&&metadata.GetValueOrDefault("gshPackage")==commit.PackageId&&metadata.GetValueOrDefault("gshSha256")==commit.PackageHash;

    private async Task<bool> TryRepairExactPackageAsync(RemoteCloudState state,RemoteCommit commit,CancellationToken ct)
    {
        if(remote is not ICloudPackageRepairStore repairStore)return false;var local=await repository.GetPackageAsync(commit.PackageId,ct);if(local is not{Verified:true}||local.GameId!=commit.GameId||local.SaveSetId!=commit.SaveSetId||!local.PackageHash.Equals(commit.PackageHash,StringComparison.OrdinalIgnoreCase))return false;
        CloudPackageObservation? observed;try{observed=await repairStore.InspectPackageAsync(commit.GameId,commit.PackageId,ct);}catch(GoogleDriveApiException ex)when(ex.StatusCode==System.Net.HttpStatusCode.NotFound){return false;}if(observed is null)return false;var identity=new AutoRepairIdentity(commit.GameId,commit.SaveSetId,commit.CommitId,commit.ParentCommitId);var source=new AutoRepairSource(local.PackageId,identity,local.PackageHash,true,File.Exists(local.LocalPath),local.LocalPath);var target=new CloudPackageRepairTarget(commit.GameId,commit.SaveSetId,commit.PackageId,commit.CommitId,commit.ParentCommitId,commit.PackageHash,local.Size,observed.FileId,observed.ETag,observed.Sha256);var key=$"{commit.GameId:N}|{commit.SaveSetId:N}|{commit.CommitId}|{commit.PackageId}|History";var repairId=new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0,16));var service=new RecoverableCorruptionAutoRepairService(journalDirectory,new CloudPackageAutoRepairBackend(repository,repairStore),RepairClock);var request=new AutoRepairRequest(repairId,AutoRepairTargetKind.History,identity,[source],CurrentHealthy:true,PackageTarget:target);await service.EnqueueAsync(request,ct);var result=await service.RepairAsync(request,ct);ct.ThrowIfCancellationRequested();if(result.Disposition==AutoRepairDisposition.RetryLater&&!result.RepairRequired)throw new CloudRepairDeferredException(result.Message);return result.Repaired||result.Disposition==AutoRepairDisposition.AlreadyHealthy;
    }

    private async Task<RemoteCloudState> RequireSameCurrentAsync(Guid gameId,RemoteCloudState expected,CancellationToken ct){var current=await remote.ReadStateAsync(gameId,ct)??throw new InvalidDataException("HistoryAudit perdió el estado remoto.");if(current.GameId!=gameId||current.SaveSetId!=expected.SaveSetId||current.CurrentCommitId!=expected.CurrentCommitId||current.CurrentPackageId!=expected.CurrentPackageId||current.PreviousCommitId!=expected.PreviousCommitId||current.PreviousPackageId!=expected.PreviousPackageId)throw new IOException("La identidad Current/Previous cambió durante HistoryAudit; la obligación se reagrupará.");return current;}
    private async Task PersistPendingAsync(Guid gameId,string target,Exception error,CancellationToken ct){try{var state=await remote.ReadStateAsync(gameId,ct);if(state is null)return;state.HistoryAuditState=HistoryAuditStage.Pending;state.HistoryAuditTarget=state.CurrentCommitId??target;state.HistoryAuditError=error.GetType().Name+": "+error.Message;state.UpdatedUtc=DateTimeOffset.UtcNow;await remote.WriteStateAsync(state,ct);}catch{}}
}
