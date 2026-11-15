namespace SynCore.Infrastructure;

public sealed record CloudGamePaths(
    string Root,
    string ActiveSave,
    string PreSessionSnapshots,
    string PostSessionSnapshots,
    string RecoverySnapshots,
    string PendingPackages,
    string VerifiedPackages,
    string Journal,
    string Cache,
    string State);

public sealed class CloudLocalLayout(AppPaths paths)
{
    public CloudGamePaths Ensure(Guid gameId)
    {
        var root = Path.Combine(paths.CloudGamesDirectory, gameId.ToString("N"));
        var value = new CloudGamePaths(
            root,
            Path.Combine(root, "ActiveSave"),
            Path.Combine(root, "Snapshots", "PreSession"),
            Path.Combine(root, "Snapshots", "PostSession"),
            Path.Combine(root, "Snapshots", "Recovery"),
            Path.Combine(root, "Packages", "Pending"),
            Path.Combine(root, "Packages", "Verified"),
            Path.Combine(root, "Journal"),
            Path.Combine(root, "Cache"),
            Path.Combine(root, "State"));
        foreach (var directory in new[] { value.ActiveSave, value.PreSessionSnapshots, value.PostSessionSnapshots, value.RecoverySnapshots, value.PendingPackages, value.VerifiedPackages, value.Journal, value.Cache, value.State }) Directory.CreateDirectory(directory);
        return value;
    }
}
