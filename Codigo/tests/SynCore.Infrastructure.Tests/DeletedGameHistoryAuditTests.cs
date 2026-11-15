using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DeletedGameHistoryAuditTests
{
    [Fact]
    public async Task ConfirmedRemoteDeletionStopsHistoryAuditsAndClearsOnlyItsObsoleteNotice()
    {
        using var f = await Fixture.CreateAsync();
        f.Game.IsRemovedFromLibrary = true;
        f.Game.RemoteContentDeletedUtc = DateTimeOffset.UtcNow;
        await f.Games.UpsertAsync(f.Game);
        var retries = new CloudRepairRetryJournal(Path.Combine(f.Paths.CloudJournalDirectory, "repair-retries"));
        await retries.FailedAsync("history:" + f.Game.Id, "history-cas-v2:" + f.Package.CommitId,
            new InvalidDataException("No se puede confirmar el historial sin una revisión remota verificada; se conservan los originales."));
        var retryFiles = HashTree(Path.Combine(f.Paths.CloudJournalDirectory, "repair-retries"));
        var localFiles = f.LocalHashes();
        var localState = JsonSerializer.Serialize(await f.Repository.GetSaveSetAsync(f.Game.Id, f.Paths.CurrentDeviceId));
        f.StartOldHistoryNotice();
        var unrelatedOperation = Guid.NewGuid();
        f.Transfers.StartOrUpdate(unrelatedOperation, Guid.NewGuid(), "Other game", "Backup", TransferStage.Queued);

        var results = await f.Engine().ProcessDeferredHistoryAuditsAsync();

        Assert.Empty(results);
        Assert.Empty(f.Remote.Calls);
        Assert.DoesNotContain(f.Transfers.Current.Operations, operation => operation.OperationId == f.HistoryOperation);
        Assert.Contains(f.Transfers.Current.Operations, operation => operation.OperationId == unrelatedOperation);
        Assert.Equal(retryFiles, HashTree(Path.Combine(f.Paths.CloudJournalDirectory, "repair-retries")));
        Assert.Equal(localFiles, f.LocalHashes());
        Assert.Equal(localState, JsonSerializer.Serialize(await f.Repository.GetSaveSetAsync(f.Game.Id, f.Paths.CurrentDeviceId)));
        Assert.NotNull(await f.Repository.GetPackageAsync(f.Package.PackageId));
        Assert.NotNull(await f.Repository.GetCommitAsync(f.Package.CommitId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalRemovalOrPendingDeletionWithoutConfirmationStillAuditsRemoteHistory(bool deletePending)
    {
        using var f = await Fixture.CreateAsync();
        f.Game.IsRemovedFromLibrary = true;
        f.Game.RemoteDeletePending = deletePending;
        await f.Games.UpsertAsync(f.Game);
        f.Remote.State = new()
        {
            GameId = f.Game.Id, SaveSetId = f.Package.SaveSetId, CurrentCommitId = f.Package.CommitId,
            CurrentPackageId = f.Package.PackageId, HistoryAuditState = HistoryAuditStage.Completed,
            HistoryAuditedThrough = f.Package.CommitId
        };

        var result = Assert.Single(await f.Engine().ProcessDeferredHistoryAuditsAsync());

        Assert.Equal(HistoryAuditStage.Completed, result.State);
        Assert.Equal(f.Package.CommitId, result.AuditedThrough);
        Assert.Equal(["ReadState"], f.Remote.Calls);
        Assert.False(f.Transfers.Current.HasError);
        Assert.Null((await f.Games.GetAsync(f.Game.Id))!.RemoteContentDeletedUtc);
    }

    [Fact]
    public async Task MissingRemoteHeadForAnActiveGameStillRaisesTheSafetyWarning()
    {
        using var f = await Fixture.CreateAsync();
        var localFiles = f.LocalHashes();

        var result = Assert.Single(await f.Engine().ProcessDeferredHistoryAuditsAsync());

        Assert.Equal(HistoryAuditStage.Pending, result.State);
        Assert.Contains("sin una revisión remota verificada", result.Error!);
        Assert.Equal(["ReadState"], f.Remote.Calls);
        Assert.Contains(f.Transfers.Current.Operations, operation => operation.OperationId == f.HistoryOperation && operation.IsError);
        Assert.Equal(localFiles, f.LocalHashes());
    }

    [Fact]
    public async Task DeletionConfirmedDuringRemoteReadDoesNotPublishAnObsoleteFailure()
    {
        using var f = await Fixture.CreateAsync();
        f.StartOldHistoryNotice();
        var localFiles = f.LocalHashes();
        f.Remote.OnRead = async () =>
        {
            f.Game.IsRemovedFromLibrary = true;
            f.Game.RemoteContentDeletedUtc = DateTimeOffset.UtcNow;
            await f.Games.UpsertAsync(f.Game);
            throw new IOException("Fixture remote response after confirmed deletion");
        };

        var results = await f.Engine().ProcessDeferredHistoryAuditsAsync();

        Assert.Empty(results);
        Assert.Equal(["ReadState"], f.Remote.Calls);
        Assert.DoesNotContain(f.Transfers.Current.Operations, operation => operation.OperationId == f.HistoryOperation);
        Assert.False(Directory.Exists(Path.Combine(f.Paths.CloudJournalDirectory, "repair-retries")));
        Assert.Equal(localFiles, f.LocalHashes());
    }

    private static SortedDictionary<string, string> HashTree(string directory) => new(
        Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories).ToDictionary(
            path => Path.GetRelativePath(directory, path), path => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))), StringComparer.Ordinal);

    private sealed class Fixture : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "SynCore-DeletedHistory-" + Guid.NewGuid().ToString("N"));
        public AppPaths Paths { get; }
        public Game Game { get; } = new() { Id = Guid.NewGuid(), Name = "Deleted history fixture" };
        public GameRepository Games { get; private set; } = null!;
        public CloudStateRepository Repository { get; private set; } = null!;
        public TransferCenterService Transfers { get; } = new();
        public HistoryRemote Remote { get; } = new();
        public SavePackageRecord Package { get; private set; } = null!;
        private readonly SavePackageCodec codec = new();
        private SqliteDatabase database = null!;
        private string activeFile = "";
        public Guid HistoryOperation => new(SHA256.HashData(Encoding.UTF8.GetBytes($"{Game.Id:N}:history-audit")).AsSpan(0, 16));

        private Fixture() => Paths = new(false, root, deviceIdOverride: Guid.NewGuid());
        public static async Task<Fixture> CreateAsync()
        {
            var f = new Fixture();
            f.Paths.EnsureDirectories();
            f.database = new(f.Paths);
            await f.database.InitializeAsync();
            f.Games = new(f.database);
            f.Repository = new(f.database);
            await f.Games.UpsertAsync(f.Game);
            var active = Directory.CreateDirectory(Path.Combine(f.root, "fixture-active")).FullName;
            f.activeFile = Path.Combine(active, "slot.sav");
            await File.WriteAllTextAsync(f.activeFile, "Synthetic progress retained locally");
            var set = CloudIdentity.SaveSetId(f.Game.Id);
            f.Package = await f.codec.CreateAsync(active, Path.Combine(f.Paths.CloudPackageDirectory, "fixture.gshpack"),
                f.Game.Id, set, f.Paths.CurrentDeviceId, null, Guid.NewGuid());
            await f.Repository.UpsertPackageAsync(f.Package);
            await f.Repository.UpsertCommitAsync(new()
            {
                CommitId = f.Package.CommitId, PackageId = f.Package.PackageId, PackageHash = f.Package.PackageHash,
                ManifestHash = f.Package.ManifestHash, GameId = f.Game.Id, SaveSetId = set, DeviceId = f.Paths.CurrentDeviceId,
                OperationId = f.Package.OperationId, CreatedUtc = f.Package.CreatedUtc
            });
            await f.Repository.UpsertSaveSetAsync(new()
            {
                Id = set, GameId = f.Game.Id, DeviceId = f.Paths.CurrentDeviceId, State = CloudEngineState.Synced,
                CurrentCommitId = f.Package.CommitId, CurrentPackageId = f.Package.PackageId, HasValidLocalCopy = true,
                ResilientActivationVerified = true, RemoteProtocolVersion = RemoteProtocolVersion.ResilientPackageV2,
                Sources = [new() { SaveSetId = set, ActivePath = active, OriginalPath = active, Verified = true }]
            });
            await new ProtectedSaveHistoryStore(Path.Combine(f.Paths.Root, "ProtectedSaveHistory"), f.codec)
                .PreservePackageAsync(f.Package.LocalPath, f.Game.Id, set, "Fixture PC", "Actual");
            return f;
        }
        public void StartOldHistoryNotice()
        {
            Transfers.StartOrUpdate(HistoryOperation, Game.Id, Game.Name, "Historial de partidas", TransferStage.Queued);
            Transfers.Fail(HistoryOperation, "Old missing remote history warning");
        }
        public SortedDictionary<string, string> LocalHashes()
        {
            var hashes = HashTree(Path.Combine(Paths.Root, "ProtectedSaveHistory"));
            hashes["active-slot"] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(activeFile)));
            hashes["local-package"] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Package.LocalPath)));
            return hashes;
        }
        public ResilientCloudEngine Engine() => new(Repository, new(Paths), new(), codec, Remote, Paths,
            new AuditTrailService(Paths, database), games: Games, transfers: Transfers);
        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            var resolved = Path.GetFullPath(root);
            var expectedPrefix = Path.Combine(Path.GetFullPath(Path.GetTempPath()), "SynCore-DeletedHistory-");
            if (!resolved.StartsWith(expectedPrefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Fixture cleanup escaped its temporary directory.");
            if (Directory.Exists(resolved)) Directory.Delete(resolved, true);
        }
    }

    private sealed class HistoryRemote : IImmutableCloudStore
    {
        public RemoteCloudState? State;
        public Func<Task>? OnRead;
        public List<string> Calls { get; } = [];
        public async Task<RemoteCloudState?> ReadStateAsync(Guid gameId, CancellationToken ct = default)
        {
            Calls.Add("ReadState");
            if (OnRead is not null) await OnRead();
            return State;
        }
        private Task Unexpected(string operation) { Calls.Add(operation); throw new InvalidOperationException("Unexpected remote mutation in history fixture"); }
        public Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid gameId, CancellationToken ct = default) => throw new InvalidOperationException("Unexpected commit enumeration");
        public Task PutPackageAsync(SavePackageRecord package, CancellationToken ct = default) => Unexpected("PutPackage");
        public Task<Stream> OpenPackageAsync(Guid gameId, string packageId, CancellationToken ct = default) => throw new InvalidOperationException("Unexpected remote package read");
        public Task PutCommitAsync(RemoteCommit commit, CancellationToken ct = default) => Unexpected("PutCommit");
        public Task WriteStateAsync(RemoteCloudState state, CancellationToken ct = default) => Unexpected("WriteState");
        public Task<SessionLease?> ReadLeaseAsync(Guid gameId, CancellationToken ct = default) => throw new InvalidOperationException("Unexpected lease read");
        public Task WriteLeaseAsync(SessionLease lease, CancellationToken ct = default) => Unexpected("WriteLease");
        public Task<IReadOnlyList<string>> CollectGarbageAsync(Guid gameId, IReadOnlySet<string> retainedPackageIds, DateTimeOffset olderThan, CancellationToken ct = default) => throw new InvalidOperationException("Unexpected garbage collection");
    }
}
