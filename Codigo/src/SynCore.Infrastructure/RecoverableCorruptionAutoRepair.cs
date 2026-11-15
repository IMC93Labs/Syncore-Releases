using System.Text.Json;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using SynCore.Core;

namespace SynCore.Infrastructure;

public enum AutoRepairDisposition { RepairFromSource,AlreadyHealthy,RetryLater,Ambiguous,NoGoodSource }
public enum AutoRepairTargetKind { Current,History,Metadata,Missing }
public enum AutoRepairJournalStage { Prepared,Repairing,Verifying,Reauditing,Completed,RetryPending,RepairRequired }

public sealed record AutoRepairIdentity(Guid GameId,Guid SaveSetId,string RevisionId,string? ParentRevisionId);
public sealed record AutoRepairSource(string SourceId,AutoRepairIdentity Identity,string ContentHash,bool Verified,bool Available=true,string? LocalPath=null);
public sealed record AutoRepairDecision(AutoRepairDisposition Disposition,AutoRepairSource? Source=null,string? Reason=null);
public sealed record AutoRepairRequest(Guid RepairId,AutoRepairTargetKind Kind,AutoRepairIdentity Target,IReadOnlyList<AutoRepairSource> Sources,bool CurrentHealthy=false,CloudPackageRepairTarget? PackageTarget=null);
public sealed record AutoRepairResult(AutoRepairDisposition Disposition,bool Repaired,bool AuditCompleted,bool RepairRequired,bool CanPlaySafely,string Message);
public sealed class AutoRepairJournal
{
    public Guid RepairId { get; set; }public AutoRepairRequest Request { get; set; }=null!;public string? SourceId { get; set; }
    public AutoRepairJournalStage Stage { get; set; }public string? LastError { get; set; }public DateTimeOffset UpdatedUtc { get; set; }=DateTimeOffset.UtcNow;
    public string? WorkRevision { get; set; }
    public string? AuthorizationEpoch { get; set; }public bool AuthorizationBlocked { get; set; }
    public DateTimeOffset? ReadbackAfterUtc { get; set; }
}

public interface IRecoverableCorruptionRepairBackend
{
    Task<bool> IsTargetHealthyAsync(AutoRepairRequest request,CancellationToken ct=default);
    Task RepairFromSourceAsync(AutoRepairRequest request,AutoRepairSource source,CancellationToken ct=default);
    Task<bool> ReauditAsync(AutoRepairRequest request,CancellationToken ct=default);
}

public interface IRecoverableCorruptionSourceEvidence
{
    Task<IReadOnlyList<AutoRepairSource>> RefreshSourceEvidenceAsync(AutoRepairRequest request,CancellationToken ct=default);
}

public sealed record CloudPackageObservation(string FileId,string? ETag,long Size,string Sha256,IReadOnlyDictionary<string,string> Metadata);
public sealed record CloudPackageRevision(string FileId,string ETag,IReadOnlyDictionary<string,string> Metadata);
public interface ICloudPackageRevisionStore
{
    Task<CloudPackageRevision?> ReadPackageRevisionAsync(Guid gameId,string packageId,CancellationToken ct=default);
}
public sealed record CloudPackageRepairTarget(Guid GameId,Guid SaveSetId,string PackageId,string RevisionId,string? ParentRevisionId,string ExpectedSha256,long ExpectedSize,string FileId,string? ObservedETag,string ObservedCorruptSha256);
public enum CloudPackageRepairStatus { Repaired,AlreadyHealthy,StaleTarget,Missing }
public sealed record CloudPackageRepairResult(CloudPackageRepairStatus Status,CloudPackageObservation? Observation=null);
public interface ICloudPackageRepairStore
{
    Task<CloudPackageObservation?> InspectPackageAsync(Guid gameId,string packageId,CancellationToken ct=default);
    Task<CloudPackageRepairResult> RepairCorruptPackageAsync(CloudPackageRepairTarget target,SavePackageRecord replacement,CancellationToken ct=default);
}

public sealed class RecoverableCorruptionAutoRepairService
{
    private readonly string journalDirectory;private readonly IRecoverableCorruptionRepairBackend backend;private readonly CloudRepairRetryJournal retries;private readonly TimeProvider clock;
    private static readonly ConcurrentDictionary<string,SemaphoreSlim> RepairGates=new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Guid,(Guid GameId,string Revision)> verifiedWork=[];
    private static readonly JsonSerializerOptions JsonOptions=new(){WriteIndented=true};
    public RecoverableCorruptionAutoRepairService(string journalDirectory,IRecoverableCorruptionRepairBackend backend,TimeProvider? clock=null){this.journalDirectory=journalDirectory;this.backend=backend;this.clock=clock??TimeProvider.System;retries=new(Path.Combine(journalDirectory,"retry-policy"),this.clock);}

    public async Task EnqueueAsync(AutoRepairRequest request,CancellationToken ct=default)
    {
        var gate=GateFor(request.RepairId);await gate.WaitAsync(ct);
        try{Directory.CreateDirectory(journalDirectory);await LoadOrRefreshAsync(request,ct);}
        finally{gate.Release();}
    }

    public static AutoRepairDecision Decide(AutoRepairRequest request)
    {
        var eligible=request.Sources.Where(source=>source.Verified&&source.Available&&source.Identity.GameId==request.Target.GameId&&source.Identity.SaveSetId==request.Target.SaveSetId&&string.Equals(source.Identity.RevisionId,request.Target.RevisionId,StringComparison.Ordinal)&&string.Equals(source.Identity.ParentRevisionId,request.Target.ParentRevisionId,StringComparison.Ordinal)&&!string.IsNullOrWhiteSpace(source.ContentHash)).ToArray();
        if(eligible.Length==0)return new(AutoRepairDisposition.NoGoodSource,Reason:"No existe una fuente verificablemente buena para la misma revisión.");
        var hashes=eligible.Select(value=>value.ContentHash).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if(hashes.Length!=1)return new(AutoRepairDisposition.Ambiguous,Reason:"Varias fuentes válidas representan contenidos distintos para la misma revisión.");
        return new(AutoRepairDisposition.RepairFromSource,eligible.OrderBy(value=>value.SourceId,StringComparer.Ordinal).First());
    }

    public async Task<AutoRepairResult> RepairAsync(AutoRepairRequest request,CancellationToken ct=default)
    {
        var gate=GateFor(request.RepairId);await gate.WaitAsync(ct);
        try{return await RepairCoreAsync(request,ct);}
        finally{gate.Release();}
    }

    private async Task<AutoRepairResult> RepairCoreAsync(AutoRepairRequest request,CancellationToken ct)
    {
        Directory.CreateDirectory(journalDirectory);var journal=await LoadOrRefreshAsync(request,ct);
        request=journal.Request;
        var canPlay=request.Kind==AutoRepairTargetKind.History&&request.CurrentHealthy;
        var canAttempt=await retries.CanAttemptAsync(request.RepairId.ToString("N"),journal.WorkRevision??request.Target.RevisionId,ct);
        var canWrite=canAttempt&&journal.Stage is not (AutoRepairJournalStage.Completed or AutoRepairJournalStage.RepairRequired);
        try{if(await backend.IsTargetHealthyAsync(request,ct)){if(!await backend.ReauditAsync(request,ct))throw new IOException("Auditoría pendiente de confirmación.");journal.Stage=AutoRepairJournalStage.Completed;journal.LastError=null;journal.ReadbackAfterUtc=null;await SaveAsync(journal,ct);return new(AutoRepairDisposition.AlreadyHealthy,false,true,false,true,"La reparación ya estaba aplicada y fue reconciliada.");}}
        catch(Exception ex)when(ex is IOException or HttpRequestException or GoogleDriveApiException or UnauthorizedAccessException or TimeoutException or OperationCanceledException){return canWrite?await PersistRetryAsync(journal,ex,canPlay):await DeferredAsync();}
        if(!canWrite)return await DeferredAsync();
        var decision=Decide(request);
        if(decision.Disposition is AutoRepairDisposition.NoGoodSource or AutoRepairDisposition.Ambiguous){journal.Stage=AutoRepairJournalStage.RepairRequired;journal.LastError=decision.Reason;journal.ReadbackAfterUtc=clock.GetUtcNow().AddMinutes(2);await SaveAsync(journal,ct);return new(decision.Disposition,false,false,true,canPlay,decision.Reason!);}
        if(decision.Disposition==AutoRepairDisposition.AlreadyHealthy)return new(decision.Disposition,false,false,false,true,decision.Reason!);
        journal.SourceId=decision.Source!.SourceId;journal.Stage=AutoRepairJournalStage.Repairing;await SaveAsync(journal,ct);
        try
        {
            await backend.RepairFromSourceAsync(request,decision.Source,ct);journal.Stage=AutoRepairJournalStage.Verifying;await SaveAsync(journal,ct);
            if(!await backend.IsTargetHealthyAsync(request,ct))throw new InvalidDataException("La reparación no superó la verificación read-back.");
            journal.Stage=AutoRepairJournalStage.Reauditing;await SaveAsync(journal,ct);var audited=await backend.ReauditAsync(request,ct);if(!audited)throw new IOException("La auditoría todavía no puede completarse.");
            journal.Stage=AutoRepairJournalStage.Completed;journal.LastError=null;journal.ReadbackAfterUtc=null;await SaveAsync(journal,ct);return new(AutoRepairDisposition.RepairFromSource,true,true,false,true,"Corrupción reparada, verificada y reauditable.");
        }
        catch(Exception ex)when(ex is IOException or HttpRequestException or GoogleDriveApiException or UnauthorizedAccessException or TimeoutException or OperationCanceledException)
        {
            if(ex is not OperationCanceledException&&await SafeHealthyAsync(request)){journal.Stage=AutoRepairJournalStage.Reauditing;await SaveAsync(journal,CancellationToken.None);if(await SafeReauditAsync(request)){journal.Stage=AutoRepairJournalStage.Completed;journal.LastError=null;journal.ReadbackAfterUtc=null;await SaveAsync(journal,CancellationToken.None);return new(AutoRepairDisposition.AlreadyHealthy,true,true,false,true,"Respuesta perdida reconciliada mediante read-back.");}}
            return await PersistRetryAsync(journal,ex,canPlay);
        }
        catch(InvalidDataException ex){journal.Stage=AutoRepairJournalStage.RepairRequired;journal.LastError=ex.Message;journal.ReadbackAfterUtc=clock.GetUtcNow().AddMinutes(2);await SaveAsync(journal,CancellationToken.None);return new(AutoRepairDisposition.Ambiguous,false,false,true,canPlay,ex.Message);}
        async Task<AutoRepairResult> DeferredAsync()
        {
            var retry=await retries.ReadAsync(request.RepairId.ToString("N"),ct);
            var attention=journal.Stage==AutoRepairJournalStage.RepairRequired||retry is{RequiresAttention:true}&&retry.Revision==(journal.WorkRevision??request.Target.RevisionId)||retry is{InvalidJournal:true};
            return new(AutoRepairDisposition.RetryLater,false,false,attention,canPlay,journal.LastError??"La reparación espera nueva evidencia o su próximo reintento seguro.");
        }
    }

    public async Task<IReadOnlyList<AutoRepairResult>> ResumePendingAsync(CancellationToken ct=default)
    {
        if(!Directory.Exists(journalDirectory))return [];
        var results=new List<AutoRepairResult>();
        var pendingFiles=Directory.EnumerateFiles(journalDirectory,"*.json").Concat(Directory.EnumerateFiles(journalDirectory,"*.json.previous").Select(value=>value[..^9])).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach(var path in pendingFiles)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path),"N",out var id))throw new InvalidDataException("El nombre del journal no identifica una reparación.");
                var result=await ResumeOneAsync(id,ct);if(result is not null)results.Add(result);
            }
            catch(Exception ex)when(ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            {
                // A damaged auxiliary journal must not stop recovery for other games.
                // Keep its exact bytes for diagnosis instead of inventing repair intent.
                results.Add(new(AutoRepairDisposition.Ambiguous,false,false,true,false,"Journal de autorreparación pendiente; se conserva "+Path.GetFileName(path)+": "+ex.Message));
            }
        }
        return results;
    }

    private async Task<AutoRepairResult?> ResumeOneAsync(Guid id,CancellationToken ct)
    {
        var gate=GateFor(id);await gate.WaitAsync(ct);
        try
        {
            var journal=await LoadAsync(id,ct);
            if(journal is not null)journal=await RefreshAuthorizationAsync(journal,ct);
            if(journal is null)return null;
            if(journal.Stage==AutoRepairJournalStage.Completed){RememberVerified(journal);return null;}
            verifiedWork.TryRemove(id,out _);
            var retry=await retries.ReadAsync(id.ToString("N"),ct);
            var result=journal.Stage==AutoRepairJournalStage.RepairRequired||retry is{RequiresAttention:true,InvalidJournal:false}&&retry.Revision==(journal.WorkRevision??journal.Request.Target.RevisionId)
                ?await RevalidateBlockedAsync(journal,ct)
                :await retries.CanAttemptAsync(id.ToString("N"),journal.WorkRevision??journal.Request.Target.RevisionId,ct)?await RepairCoreAsync(journal.Request,ct):null;
            if(result is{AuditCompleted:true,RepairRequired:false}&&await LoadAsync(id,ct) is{Stage:AutoRepairJournalStage.Completed} completed)RememberVerified(completed);
            return result;
        }
        finally{gate.Release();}
    }

    private void RememberVerified(AutoRepairJournal journal)=>verifiedWork[journal.RepairId]=(journal.Request.Target.GameId,journal.WorkRevision??WorkRevision(journal.Request,journal.AuthorizationEpoch));
    internal string? VerifiedRepairRevision(Guid gameId)
    {
        var evidence=verifiedWork.Where(value=>value.Value.GameId==gameId).OrderBy(value=>value.Key).Select(value=>value.Key.ToString("N")+":"+value.Value.Revision).ToArray();
        return evidence.Length==0?null:Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("|",evidence))));
    }
    internal async Task<string?> RefreshVerifiedRepairRevisionAsync(Guid gameId,CancellationToken ct)
    {
        if(!Directory.Exists(journalDirectory))return VerifiedRepairRevision(gameId);
        foreach(var path in Directory.EnumerateFiles(journalDirectory,"*.json").Concat(Directory.EnumerateFiles(journalDirectory,"*.json.previous").Select(value=>value[..^9])).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path),"N",out var id))continue;
            try
            {
                var journal=await LoadAsync(id,ct);if(journal?.Request.Target.GameId!=gameId)continue;
                if(journal.Stage==AutoRepairJournalStage.Completed)RememberVerified(journal);else verifiedWork.TryRemove(id,out _);
            }
            catch(Exception ex)when(ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException){}
        }
        return VerifiedRepairRevision(gameId);
    }

    private async Task<AutoRepairResult?> RevalidateBlockedAsync(AutoRepairJournal journal,CancellationToken ct)
    {
        var retry=await retries.ReadAsync(journal.RepairId.ToString("N"),ct);
        var sameBudget=retry?.Revision==(journal.WorkRevision??journal.Request.Target.RevisionId);
        var after=journal.ReadbackAfterUtc??(sameBudget?retry!.RetryAfter:journal.UpdatedUtc.AddMinutes(2));
        var delay=sameBudget&&after==retry!.RetryAfter?CloudRepairRetryJournal.RetryDelay(retry!.Attempts):TimeSpan.FromMinutes(2);
        var now=clock.GetUtcNow();var remaining=after-now;
        // A future deadline beyond its original delay identifies a corrected clock.
        // Keep the terminal budget and rebase only this read-only probe's schedule.
        if(remaining>TimeSpan.Zero&&remaining<=delay)return null;
        // Reserve a durable read-only probe before downloading. Its schedule is
        // independent of the terminal write budget and survives another restart.
        journal.ReadbackAfterUtc=now.AddMinutes(2);await SaveAsync(journal,ct);
        try
        {
            if(!await backend.IsTargetHealthyAsync(journal.Request,ct))
            {
                // A source that was absent at detection can return after restart.
                // Refresh only this missing-source intent; never reset a failed
                // write/authorization budget merely because a local file exists.
                if(journal.Stage!=AutoRepairJournalStage.RepairRequired||journal.AuthorizationBlocked||sameBudget||retry is{InvalidJournal:true}
                    ||Decide(journal.Request).Disposition!=AutoRepairDisposition.NoGoodSource||backend is not IRecoverableCorruptionSourceEvidence evidence)return null;
                var request=journal.Request with{Sources=await evidence.RefreshSourceEvidenceAsync(journal.Request,ct)};
                if(Decide(request).Disposition!=AutoRepairDisposition.RepairFromSource||WorkRevision(request)==WorkRevision(journal.Request))return null;
                return await RepairCoreAsync(request,ct);
            }
            if(!await backend.ReauditAsync(journal.Request,ct))return null;
            journal.Stage=AutoRepairJournalStage.Completed;journal.LastError=null;journal.ReadbackAfterUtc=null;await SaveAsync(journal,ct);
            return new(AutoRepairDisposition.AlreadyHealthy,false,true,false,true,"La reparación externa fue verificada y reconciliada.");
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
        catch(Exception ex)when(ex is IOException or InvalidDataException or HttpRequestException or GoogleDriveApiException or UnauthorizedAccessException or TimeoutException or OperationCanceledException){return null;}
    }

    private async Task<AutoRepairResult> PersistRetryAsync(AutoRepairJournal journal,Exception error,bool canPlay)
    {
        journal.Stage=AutoRepairJournalStage.RetryPending;journal.LastError=error.Message;
        journal.AuthorizationBlocked=IsProviderAuthorizationFailure(error);
        if(error is not OperationCanceledException)
        {
            var retry=await retries.FailedAsync(journal.RepairId.ToString("N"),journal.WorkRevision??journal.Request.Target.RevisionId,error,CancellationToken.None);
            journal.ReadbackAfterUtc=retry.RetryAfter;
            if(retry.RequiresAttention)journal.Stage=AutoRepairJournalStage.RepairRequired;
        }
        await SaveAsync(journal,CancellationToken.None);
        return new(AutoRepairDisposition.RetryLater,false,false,journal.Stage==AutoRepairJournalStage.RepairRequired,canPlay,error.Message);
    }

    private async Task<bool> SafeReauditAsync(AutoRepairRequest request){try{return await backend.ReauditAsync(request,CancellationToken.None);}catch{return false;}}
    private async Task<bool> SafeHealthyAsync(AutoRepairRequest request){try{return await backend.IsTargetHealthyAsync(request,CancellationToken.None);}catch{return false;}}
    private string PathFor(Guid id)=>Path.Combine(journalDirectory,id.ToString("N")+".json");
    private SemaphoreSlim GateFor(Guid id)=>RepairGates.GetOrAdd(Path.GetFullPath(PathFor(id)),_=>new(1,1));
    private async Task<AutoRepairJournal> LoadOrRefreshAsync(AutoRepairRequest request,CancellationToken ct)
    {
        if(!ValidRequest(request))throw new InvalidDataException("La intención de reparación no tiene una identidad válida.");
        var journal=await LoadAsync(request.RepairId,ct);
        if(journal is not null)
        {
            var old=journal.Request;
            if(old.Target!=request.Target||!SameKind(old.Kind,request.Kind)||!SamePackageIdentity(old.PackageTarget,request.PackageTarget))
                throw new InvalidDataException("La nueva evidencia no pertenece a la misma reparación; se conserva la intención anterior.");
            if(WorkRevision(old)==WorkRevision(request))return await RefreshAuthorizationAsync(journal,ct);
        }
        // A new physical observation or a newly available exact source is new work.
        // Persist its revision together with its intent; a crash cannot reset the old
        // budget while leaving the old intent active. Legacy intents keep their budget.
        var authorizationEpoch=await ReadAuthorizationEpochAsync(ct);
        journal=new(){RepairId=request.RepairId,Request=request,Stage=AutoRepairJournalStage.Prepared,AuthorizationEpoch=authorizationEpoch,WorkRevision=WorkRevision(request,authorizationEpoch)};
        await SaveAsync(journal,ct);
        return journal;
    }
    private static bool SameKind(AutoRepairTargetKind left,AutoRepairTargetKind right)=>left==right||(left is AutoRepairTargetKind.Current or AutoRepairTargetKind.Missing)&&(right is AutoRepairTargetKind.Current or AutoRepairTargetKind.Missing);
    private static bool IsProviderAuthorizationFailure(Exception error)=>error is GoogleDriveApiException{ErrorCode:SaveSyncErrorCode.AuthenticationRequired or SaveSyncErrorCode.AccessRevoked or SaveSyncErrorCode.AccessDenied}
        ||error is HttpRequestException{StatusCode:System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden};
    private async Task<string?> ReadAuthorizationEpochAsync(CancellationToken ct)
    {
        if(backend is not ICloudRepairAuthorizationEpoch authorization)return null;
        try
        {
            var epoch=await authorization.GetRepairAuthorizationEpochAsync(ct);
            return string.IsNullOrWhiteSpace(epoch)||epoch=="disconnected"?null:epoch;
        }
        catch(OperationCanceledException)when(ct.IsCancellationRequested){throw;}
        catch(Exception){return null;}// Missing authorization evidence must never reset a terminal budget.
    }
    private async Task<AutoRepairJournal> RefreshAuthorizationAsync(AutoRepairJournal journal,CancellationToken ct)
    {
        if(!journal.AuthorizationBlocked||journal.AuthorizationEpoch is null&&journal.WorkRevision is null)return journal;
        var epoch=await ReadAuthorizationEpochAsync(ct);
        if(epoch is null||epoch==journal.AuthorizationEpoch)return journal;
        var refreshed=new AutoRepairJournal{RepairId=journal.RepairId,Request=journal.Request,Stage=AutoRepairJournalStage.Prepared,AuthorizationEpoch=epoch,WorkRevision=WorkRevision(journal.Request,epoch)};
        await SaveAsync(refreshed,ct);return refreshed;
    }
    private static bool SamePackageIdentity(CloudPackageRepairTarget? left,CloudPackageRepairTarget? right)=>left is null||right is null||left.GameId==right.GameId&&left.SaveSetId==right.SaveSetId&&left.PackageId==right.PackageId&&left.RevisionId==right.RevisionId&&left.ParentRevisionId==right.ParentRevisionId&&left.ExpectedSize==right.ExpectedSize&&left.ExpectedSha256.Equals(right.ExpectedSha256,StringComparison.OrdinalIgnoreCase);
    private static string WorkRevision(AutoRepairRequest request,string? authorizationEpoch=null)
    {
        var sources=request.Sources.Where(source=>source.Verified&&source.Available&&source.Identity==request.Target&&!string.IsNullOrWhiteSpace(source.ContentHash))
            .OrderBy(source=>source.SourceId,StringComparer.Ordinal).ThenBy(source=>source.LocalPath,StringComparer.Ordinal)
            .Select(source=>new{source.SourceId,source.LocalPath,Hash=source.ContentHash.ToUpperInvariant()}).ToArray();
        var target=request.PackageTarget;
        var evidence=new{request.Target,Package=target is null?null:new{target.PackageId,Hash=target.ExpectedSha256.ToUpperInvariant(),target.ExpectedSize,target.FileId,target.ObservedETag,ObservedHash=target.ObservedCorruptSha256.ToUpperInvariant()},Sources=sources};
        var bytes=authorizationEpoch is null?JsonSerializer.SerializeToUtf8Bytes(evidence):JsonSerializer.SerializeToUtf8Bytes(new{Evidence=evidence,AuthorizationEpoch=authorizationEpoch});
        return request.Target.RevisionId+"|"+Convert.ToHexString(SHA256.HashData(bytes));
    }
    private static bool ValidRequest(AutoRepairRequest? request)=>request is{Target:not null,Sources:not null}&&request.RepairId!=Guid.Empty&&Enum.IsDefined(request.Kind)&&request.Target.GameId!=Guid.Empty&&request.Target.SaveSetId!=Guid.Empty&&!string.IsNullOrWhiteSpace(request.Target.RevisionId)&&!request.Sources.Any(source=>source is null||source.Identity is null)
        &&(request.PackageTarget is not {} target||target.GameId==request.Target.GameId&&target.SaveSetId==request.Target.SaveSetId&&target.RevisionId==request.Target.RevisionId&&target.ParentRevisionId==request.Target.ParentRevisionId&&!string.IsNullOrWhiteSpace(target.PackageId)&&!string.IsNullOrWhiteSpace(target.ExpectedSha256)&&target.ExpectedSize>=0&&!string.IsNullOrWhiteSpace(target.FileId)&&!string.IsNullOrWhiteSpace(target.ObservedCorruptSha256));
    private async Task<AutoRepairJournal?> LoadAsync(Guid id,CancellationToken ct)
    {
        var path=PathFor(id);var exists=File.Exists(path)||File.Exists(path+".previous");
        var current=await TryLoadAsync(path,id,ct);if(current is not null)return current;
        var previous=await TryLoadAsync(path+".previous",id,ct);if(previous is not null)return previous;
        if(exists)throw new InvalidDataException("El journal de autorreparación y su copia anterior no contienen una intención verificable.");
        return null;
    }
    private async Task<AutoRepairJournal?> TryLoadAsync(string path,Guid id,CancellationToken ct)
    {
        try{return await LoadFileAsync(path,id,ct);}
        catch(Exception ex)when(ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException){return null;}
    }
    private async Task<AutoRepairJournal?> LoadFileAsync(string path,Guid id,CancellationToken ct)
    {
        AutoRepairJournal? journal;
        try
        {
            await using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,4096,FileOptions.Asynchronous|FileOptions.SequentialScan);
            journal=await JsonSerializer.DeserializeAsync<AutoRepairJournal>(stream,cancellationToken:ct);
        }
        catch(FileNotFoundException){return null;}
        catch(DirectoryNotFoundException){return null;}
        if(journal is null||journal.RepairId!=id||!Enum.IsDefined(journal.Stage)||!ValidRequest(journal.Request)||journal.Request.RepairId!=id||journal.AuthorizationEpoch is not null&&(string.IsNullOrWhiteSpace(journal.AuthorizationEpoch)||journal.WorkRevision is null)||journal.WorkRevision is not null&&journal.WorkRevision!=WorkRevision(journal.Request,journal.AuthorizationEpoch))
            throw new InvalidDataException("El journal de autorreparación no contiene una intención válida para su identidad.");
        return journal;
    }
    private async Task SaveAsync(AutoRepairJournal journal,CancellationToken ct)
    {
        journal.UpdatedUtc=DateTimeOffset.UtcNow;var path=PathFor(journal.RepairId);var temp=path+".tmp";
        var bytes=JsonSerializer.SerializeToUtf8Bytes(journal,JsonOptions);
        await using(var output=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None,4096,FileOptions.Asynchronous|FileOptions.WriteThrough))
        {await output.WriteAsync(bytes,ct);await output.FlushAsync(ct);output.Flush(true);}
        if(File.Exists(path)&&await TryLoadAsync(path,journal.RepairId,ct) is null)File.Move(path,path+".corrupt-"+Guid.NewGuid().ToString("N"));
        if(File.Exists(path))File.Replace(temp,path,path+".previous",true);else File.Move(temp,path);
    }
}
