using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;

namespace SynCore.Infrastructure.Tests;

// Experimental only: no runtime code reads this journal or changes publication/GC behavior.
internal sealed class DeferredHistoryAuditPrototype
{
    private readonly IImmutableCloudStore remote;private readonly string directory;
    internal sealed record Job(Guid GameId,Guid SaveSetId,string PublishedCommitId,string ParentCommitId,string CurrentPackageId,string? PreviousPackageId,string State,int Attempts,string? LastError,DateTimeOffset UpdatedUtc,IReadOnlyList<string> VerifiedCommitIds);
    public DeferredHistoryAuditPrototype(IImmutableCloudStore remote,string directory){this.remote=remote;this.directory=directory;}
    public async Task<Job> ScheduleAsync(Guid gameId,Guid saveSetId,RemoteCommit published,string? previousPackageId,CancellationToken ct=default)
    {
        var existing=await LoadAsync(gameId,ct);var verified=existing?.VerifiedCommitIds??[];
        // Coalescing may advance the target, never erase a durable pending obligation.
        var job=new Job(gameId,saveSetId,published.CommitId,published.ParentCommitId??throw new InvalidDataException("La auditoría diferida exige parent inmediato."),published.PackageId,previousPackageId,"Pending",existing?.Attempts??0,null,DateTimeOffset.UtcNow,verified);
        await SaveAsync(job,ct);return job;
    }
    public async Task<Job?> AuditAsync(Guid gameId,CancellationToken ct=default)
    {
        var job=await LoadAsync(gameId,ct);if(job is null||job.State=="Completed")return job;
        try
        {
            // This deliberately invokes the existing complete immutable-history validation.
            var commits=await remote.ListCommitsAsync(gameId,ct);var ids=commits.Select(value=>value.CommitId).ToHashSet(StringComparer.Ordinal);
            if(!ids.Contains(job.PublishedCommitId)||!ids.Contains(job.ParentCommitId))throw new InvalidDataException("La auditoría no encuentra Current o su parent inmediato.");
            job=job with{State="Completed",Attempts=job.Attempts+1,LastError=null,UpdatedUtc=DateTimeOffset.UtcNow,VerifiedCommitIds=ids.Order(StringComparer.Ordinal).ToArray()};await SaveAsync(job,ct);return job;
        }
        catch(Exception ex) when(ex is not OperationCanceledException)
        { job=job with{State="Pending",Attempts=job.Attempts+1,LastError=ex.GetType().Name,UpdatedUtc=DateTimeOffset.UtcNow};await SaveAsync(job,CancellationToken.None);return job; }
    }
    public async Task<bool> MayCollectGarbageAsync(Guid gameId,CancellationToken ct=default)=>((await LoadAsync(gameId,ct))?.State??"Completed")=="Completed";
    private string File(Guid gameId)=>Path.Combine(directory,$"history-audit-{gameId:N}.json");
    private async Task<Job?> LoadAsync(Guid gameId,CancellationToken ct){var file=File(gameId);return !System.IO.File.Exists(file)?null:JsonSerializer.Deserialize<Job>(await System.IO.File.ReadAllBytesAsync(file,ct));}
    private async Task SaveAsync(Job job,CancellationToken ct){Directory.CreateDirectory(directory);var file=File(job.GameId);var temp=file+".tmp";await System.IO.File.WriteAllBytesAsync(temp,JsonSerializer.SerializeToUtf8Bytes(job),ct);System.IO.File.Move(temp,file,true);}
}
