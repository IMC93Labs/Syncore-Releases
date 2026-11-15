namespace SynCore.Core;

public enum CloudFaultPoint
{
    BeforeSnapshot,
    DuringSnapshot,
    AfterSnapshot,
    BeforePackage,
    DuringPackage,
    AfterPackage,
    AfterJournal,
    BeforeUpload,
    DuringUpload,
    AfterUpload,
    BeforeRemoteVerify,
    AfterRemoteVerify,
    BeforeCommit,
    AfterCommit,
    BeforeActivation,
    AfterActivationBeforeSqlite,
    MigrationCleanup,
    BeforePublish,
    AfterPublish,
    BeforeCleanup,
    AfterTerminalPersist,
    DuringDownload,
    DuringDownloadBytes,
    AfterDownload,
    DuringExtraction,
    BeforeLocalSwap,
    DuringLocalSwap,
    AfterLocalSwap,
    AfterLocalCommit,
    DuringLocalCleanup,
    SessionClose
}

public interface ICloudFaultInjector
{
    Task HitAsync(CloudFaultPoint point, Guid operationId, CancellationToken ct = default);
}

public sealed class NoCloudFaultInjector : ICloudFaultInjector
{
    public Task HitAsync(CloudFaultPoint point, Guid operationId, CancellationToken ct = default) => Task.CompletedTask;
}
