namespace SynCore.Core;

public enum GameBindingSignal { SameResolvedExecutable,SameExecutableHash,SameInstallDirectory,NormalizedName,HasSaveSet,HistoricalRelationship }

public sealed record GameBindingPlan(
    Guid OperationId,Guid TargetGameId,Guid? SourceGameId,string SelectedPath,string ResolvedExecutable,
    string? ShortcutPath,string? Arguments,string WorkingDirectory,string? IconPath,
    IReadOnlyList<GameBindingSignal> Signals,bool RequiresConfirmation,string Summary);

public sealed record GameBindingResult(bool Success,string Message,Guid TargetGameId,Guid? RemovedGameId=null,Guid? OperationId=null,bool CanUndo=false);

public sealed record GameCloudStatus(
    Guid GameId,string GameName,string LocalInstallation,string LocalProtection,string Cloud,string AutomaticEngine,
    string Overall,bool CanPlay,bool CanLinkInstallation,bool CanReviewMigration,bool CanExecuteMigration,
    string? LocalPath,string? LegacyDetails,RemoteProtocolVersion RemoteProtocol,LegacyMigrationState MigrationState)
{
    public string StatusDetails {get;init;}="";
}

public sealed record LegacyMigrationPreview(
    Guid OperationId,Guid GameId,Guid SaveSetId,string LocalPath,string LegacyPath,string? LegacyGenerationId,
    long FileCount,long TotalBytes,string LocalContentHash,string? KnownLegacyContentHash,
    bool HashesMatch,bool HasLocalChanges,bool HasLegacyChanges,bool HasConflict,string PackagePath,
    string Message);

public sealed record LegacyMigrationExecutionResult(
    bool Success,string Message,Guid OperationId,string? CommitId=null,string? PackageId=null,bool LegacyPreserved=true,bool CanResume=false);
