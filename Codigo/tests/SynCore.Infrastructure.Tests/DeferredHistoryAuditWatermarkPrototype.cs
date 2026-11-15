namespace SynCore.Infrastructure.Tests;

// Pure test model. It deliberately adds no remote object or production state.
internal sealed record DeferredPublishIntent(string TargetCommit,string ParentCommit,bool AuditRequired,string State);
internal sealed record ExperimentalAuditWatermark(string? AuditedThrough,DateTimeOffset? AuditedUtc);
internal sealed record DerivedAuditObligation(string TargetCommit,string? AuditedThrough,bool Pending);

internal static class DeferredHistoryAuditWatermarkPrototype
{
    public static DerivedAuditObligation Reconcile(string currentCommit,ExperimentalAuditWatermark watermark)
        =>new(currentCommit,watermark.AuditedThrough,!string.Equals(currentCommit,watermark.AuditedThrough,StringComparison.Ordinal));
    public static ExperimentalAuditWatermark Complete(string currentCommit,IReadOnlySet<string> fullyValidatedCommits)
    {
        if(!fullyValidatedCommits.Contains(currentCommit))throw new InvalidDataException("Una auditoría incompleta no puede avanzar el watermark.");
        return new(currentCommit,DateTimeOffset.UtcNow);
    }
    public static bool MayCollectGarbage(string currentCommit,ExperimentalAuditWatermark watermark)
        =>!Reconcile(currentCommit,watermark).Pending;
}
