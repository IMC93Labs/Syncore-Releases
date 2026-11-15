using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed record ArchivedPackageCandidate(string FileId,string PackageId,string ParentId,string ETag,DateTimeOffset ArchivedUtc);
public interface IRetentionGcStore
{
    Task<IReadOnlyList<ArchivedPackageCandidate>> ListArchivedPackagesAsync(Guid gameId,CancellationToken ct=default);
    Task<bool> DeleteArchivedPackageAsync(Guid gameId,ArchivedPackageCandidate candidate,CancellationToken ct=default);
}
public enum RetentionGcStage { Prepared,Retired,Deleted,Completed }
public sealed record RetentionGcJournal(Guid GameId,ArchivedPackageCandidate Candidate,RetentionGcStage Stage,int Attempts,string? Error);
public sealed record RetentionGcResult(Guid GameId,int Deleted,int Blocked,string? Error=null);

public sealed class RetentionGcService(IImmutableCloudStore remote,DeferredHistoryAuditService audit,string journalDirectory,Func<DateTimeOffset>? clock=null,Func<ArchivedPackageCandidate,Task>? afterDelete=null)
{
    private static readonly ConcurrentDictionary<Guid,SemaphoreSlim> gates=[];
    private DateTimeOffset Now=>clock?.Invoke()??DateTimeOffset.UtcNow;
    public async Task<RetentionGcResult> RunAsync(Guid gameId,CancellationToken ct=default)
    {
        if(remote is not IRetentionGcStore store)return new(gameId,0,1,"El proveedor no admite GC condicional.");
        var gate=gates.GetOrAdd(gameId,_=>new SemaphoreSlim(1,1));if(!await gate.WaitAsync(0,ct))return new(gameId,0,1,"GC ya está en marcha.");
        try
        {
            var deleted=0;var blocked=0;Directory.CreateDirectory(journalDirectory);
            var journals=new List<RetentionGcJournal>();
            foreach(var file in Directory.EnumerateFiles(journalDirectory,$"{gameId:N}-*.json"))
            {
                try{var journal=JsonSerializer.Deserialize<RetentionGcJournal>(await File.ReadAllTextAsync(file,ct));if(journal?.GameId!=gameId||journal.Candidate is null||!Enum.IsDefined(journal.Stage)||journal.Attempts<0||string.IsNullOrWhiteSpace(journal.Candidate.FileId)||string.IsNullOrWhiteSpace(journal.Candidate.PackageId)||!Path.GetFullPath(file).Equals(Path.GetFullPath(JournalPath(gameId,journal.Candidate.FileId)),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Journal GC inválido.");if(journal.Stage!=RetentionGcStage.Completed)journals.Add(journal);}
                catch(Exception ex)when(ex is not OperationCanceledException){return new(gameId,deleted,++blocked,"Journal GC ilegible; DELETE bloqueado.");}
            }
            IReadOnlyList<ArchivedPackageCandidate> candidates;
            try
            {
                var inspection=await audit.RunAsync(gameId,ct,force:true);if(inspection.State!=HistoryAuditStage.Completed)throw new InvalidDataException("Auditoría histórica pendiente o corrupta.");
                var state=await remote.ReadStateAsync(gameId,ct)??throw new InvalidDataException("Current remoto ausente.");
                var commits=await remote.ListCommitsAsync(gameId,ct);
                if(state.HistoryAuditState!=HistoryAuditStage.Completed||state.HistoryAuditedThrough!=state.CurrentCommitId||state.HistoryAuditTarget!=state.CurrentCommitId||commits.Any(value=>value.GameId!=gameId||value.SaveSetId!=state.SaveSetId))throw new InvalidDataException("Inventario histórico no demostrable.");
                var protectedIds=commits.Select(value=>value.PackageId).Append(state.CurrentPackageId??"").Append(state.PreviousPackageId??"").ToHashSet(StringComparer.Ordinal);
                await remote.CollectGarbageAsync(gameId,protectedIds,Now.AddDays(-30),ct);
                candidates=await store.ListArchivedPackagesAsync(gameId,ct);
            }
            catch(Exception ex)when(ex is not OperationCanceledException){return new(gameId,0,1,ex.Message);}
            foreach(var candidate in candidates.Where(value=>value.ArchivedUtc<=Now.AddDays(-30)))
                if(journals.All(value=>value.Candidate.FileId!=candidate.FileId))journals.Add(new(gameId,candidate,RetentionGcStage.Prepared,0,null));
            foreach(var journal in journals)
            {
                ct.ThrowIfCancellationRequested();var candidate=journal.Candidate;var file=JournalPath(gameId,candidate.FileId);var current=journal;
                try
                {
                    if(current.Stage is RetentionGcStage.Prepared or RetentionGcStage.Retired)
                    {
                        var refreshed=candidates.SingleOrDefault(value=>value.FileId==candidate.FileId);
                        if(refreshed is not null&&refreshed!=candidate&&refreshed.PackageId==candidate.PackageId&&refreshed.ParentId==candidate.ParentId&&refreshed.ArchivedUtc==candidate.ArchivedUtc&&!string.IsNullOrWhiteSpace(refreshed.ETag)&&!refreshed.ETag.StartsWith("W/",StringComparison.Ordinal))
                        {
                            // A new revision invalidates the old delete authorization, not
                            // the identity of the orphan. Repeat retirement and all checks.
                            candidate=refreshed;current=current with{Candidate=refreshed,Stage=RetentionGcStage.Prepared,Error=null};
                        }
                    }
                    await PersistAsync(file,current with{Attempts=current.Attempts+1,Error=null},ct);
                    if(current.Stage is RetentionGcStage.Deleted){if(candidates.Any(value=>value.FileId==candidate.FileId))throw new IOException("DELETE no confirmado; candidato reapareció.");await PersistAsync(file,current with{Stage=RetentionGcStage.Completed},ct);deleted++;continue;}
                    if(candidate.ArchivedUtc>Now.AddDays(-30))throw new InvalidDataException("Candidato todavía dentro de la ventana de retención.");
                    var observed=candidates.SingleOrDefault(value=>value.FileId==candidate.FileId);
                    if(observed is not null&&observed!=candidate||observed is null&&current.Stage==RetentionGcStage.Prepared)throw new InvalidDataException("El inventario remoto ya no coincide con el candidato durable.");
                    // Retirement is reversible metadata, not DELETE. The initial forced audit,
                    // fresh inventory below and CAS protect this phase; the full chain is
                    // revalidated after retirement and immediately before every DELETE.
                    var state=await remote.ReadStateAsync(gameId,ct)??throw new InvalidDataException("Current remoto ausente.");
                    var commits=await remote.ListCommitsAsync(gameId,ct);if(!Eligible(state,commits,candidate))throw new InvalidDataException("Package protegido o estado remoto no demostrable.");
                    if(!state.GcRetiredPackageIds.Contains(candidate.PackageId,StringComparer.Ordinal))
                    {
                        state.GcRetiredPackageIds.Add(candidate.PackageId);state.GcRetiredPackageIds=state.GcRetiredPackageIds.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();state.UpdatedUtc=Now;
                        await remote.WriteStateAsync(state,ct);
                    }
                    current=current with{Stage=RetentionGcStage.Retired};await PersistAsync(file,current,ct);
                    if(!await audit.RevalidateForGcAsync(gameId,ct))throw new InvalidDataException("Auditoría cambió antes de DELETE.");
                    state=await remote.ReadStateAsync(gameId,ct)??throw new InvalidDataException("Current remoto ausente.");commits=await remote.ListCommitsAsync(gameId,ct);
                    if(!Eligible(state,commits,candidate)||!state.GcRetiredPackageIds.Contains(candidate.PackageId,StringComparer.Ordinal))throw new InvalidDataException("Elegibilidad cambió antes de DELETE.");
                    if(!await store.DeleteArchivedPackageAsync(gameId,candidate,ct))throw new IOException("DELETE no confirmado.");
                    if(afterDelete is not null)await afterDelete(candidate);
                    current=current with{Stage=RetentionGcStage.Deleted};await PersistAsync(file,current,ct);await PersistAsync(file,current with{Stage=RetentionGcStage.Completed},ct);deleted++;
                }
                catch(Exception ex)when(ex is not OperationCanceledException){blocked++;await PersistAsync(file,current with{Error=ex.GetType().Name+": "+ex.Message},CancellationToken.None);}
            }
            return new(gameId,deleted,blocked);
        }
        finally{gate.Release();}
    }
    public static bool Eligible(RemoteCloudState state,IReadOnlyList<RemoteCommit> commits,ArchivedPackageCandidate candidate)
    {
        if(state.CurrentCommitId is null||state.CurrentPackageId is null||state.HistoryAuditState!=HistoryAuditStage.Completed||state.HistoryAuditedThrough!=state.CurrentCommitId||state.HistoryAuditTarget!=state.CurrentCommitId||state.CurrentPackageId==candidate.PackageId||state.PreviousPackageId==candidate.PackageId)return false;
        var byId=commits.Where(x=>x.GameId==state.GameId&&x.SaveSetId==state.SaveSetId).ToDictionary(x=>x.CommitId,StringComparer.Ordinal);
        if(byId.Count!=commits.Count||!byId.TryGetValue(state.CurrentCommitId,out var current)||current.PackageId!=state.CurrentPackageId||commits.Any(x=>x.PackageId==candidate.PackageId))return false;
        if(state.PreviousCommitId is not null&&(!byId.TryGetValue(state.PreviousCommitId,out var previous)||previous.PackageId!=state.PreviousPackageId||current.ParentCommitId!=state.PreviousCommitId))return false;
        return true;
    }
    private string JournalPath(Guid game,string id)=>Path.Combine(journalDirectory,$"{game:N}-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))}.json");
    private static async Task PersistAsync(string path,RetentionGcJournal value,CancellationToken ct)
    {
        var temp=path+".tmp";await using(var stream=new FileStream(temp,FileMode.Create,FileAccess.Write,FileShare.None,4096,FileOptions.WriteThrough)){await JsonSerializer.SerializeAsync(stream,value,cancellationToken:ct);await stream.FlushAsync(ct);stream.Flush(true);}File.Move(temp,path,true);
    }
}
