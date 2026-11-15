using System.IO.Compression;
using System.Diagnostics;
using System.Text.Json;
using SynCore.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed partial class CloudEnginePhase312Tests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "gsh-v0312-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    [Fact]
    public async Task SchemaEightCreatesAllCloudTablesIdempotently()
    {
        var paths = new AppPaths(false, Path.Combine(root, "schema"));
        var database = new SqliteDatabase(paths);
        await database.InitializeAsync();
        await database.InitializeAsync();
        await using var connection = database.CreateConnection();
        await connection.OpenAsync();
        var command = connection.CreateCommand();
        command.CommandText = "SELECT MAX(Version) FROM SchemaMigrations";
        Assert.Equal(10, Convert.ToInt32(await command.ExecuteScalarAsync()));
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('GameSaveSets','GameSaveSources','CloudSessionJournals','CloudSyncOperations','LocalSnapshotsV2','SavePackages','RemoteCommits','CloudConflicts','DeviceStates','SessionLeases','PerformanceMetrics')";
        Assert.Equal(11, Convert.ToInt32(await command.ExecuteScalarAsync()));
    }

    [Fact]
    public async Task MigrationPreservesMultipleLegacyProfilesAndRequiresAttention()
    {
        var paths = new AppPaths(false, Path.Combine(root, "migration"));
        paths.EnsureDirectories();
        var game = Guid.NewGuid();
        await using (var connection = new SqliteConnection($"Data Source={paths.DatabasePath};Pooling=False"))
        {
            await connection.OpenAsync();
            var setup = connection.CreateCommand();
            setup.CommandText = "CREATE TABLE SchemaMigrations(Version INTEGER PRIMARY KEY,AppliedUtc TEXT NOT NULL); INSERT INTO SchemaMigrations VALUES(7,'2026-01-01T00:00:00Z'); CREATE TABLE SaveProfiles(Id TEXT PRIMARY KEY,GameId TEXT NULL,Json TEXT NOT NULL);";
            await setup.ExecuteNonQueryAsync();
            foreach (var profile in new[]
            {
                new SaveProfile { GameId = game, OriginalPathTemplate = Path.Combine(root, "legacy-a") },
                new SaveProfile { GameId = game, OriginalPathTemplate = Path.Combine(root, "legacy-b") }
            })
            {
                var insert = connection.CreateCommand();
                insert.CommandText = "INSERT INTO SaveProfiles(Id,GameId,Json) VALUES($id,$game,$json)";
                insert.Parameters.AddWithValue("$id", profile.Id.ToString());
                insert.Parameters.AddWithValue("$game", game.ToString());
                insert.Parameters.AddWithValue("$json", JsonSerializer.Serialize(profile));
                await insert.ExecuteNonQueryAsync();
            }
        }

        var database = new SqliteDatabase(paths);
        await database.InitializeAsync();
        var migrated = Assert.Single(await new CloudStateRepository(database).GetSaveSetsAsync());
        Assert.Equal(SaveSetMigrationState.NeedsAttention, migrated.MigrationState);
        Assert.Equal(2, migrated.Sources.Count);
        Assert.All(migrated.Sources, source => Assert.NotNull(source.LegacySaveProfileId));
    }

    [Fact]
    public async Task PackageIsRestorableIdempotentAndRejectsUnexpectedContent()
    {
        var source = Path.Combine(root, "package-source");
        Directory.CreateDirectory(Path.Combine(source, "slots", "vacío"));
        await File.WriteAllTextAsync(Path.Combine(source, "slots", "partida-ñ.sav"), "contenido seguro");
        await File.WriteAllBytesAsync(Path.Combine(source, "imagen.png"), [1, 2, 3, 4]);
        var destination = Path.Combine(root, "save.gshpack");
        var codec = new SavePackageCodec();
        var game = Guid.NewGuid();
        var saveSet = CloudIdentity.SaveSetId(game);
        var operation = Guid.NewGuid();
        var first = await codec.CreateAsync(source, destination, game, saveSet, Guid.NewGuid(), null, operation);
        var second = await codec.CreateAsync(source, destination, game, saveSet, first.DeviceId, null, operation);
        Assert.Equal(first.PackageHash, second.PackageHash);
        var extracted = Path.Combine(root, "extracted");
        await codec.ExtractVerifiedAsync(destination, extracted, game, saveSet);
        Assert.Equal("contenido seguro", await File.ReadAllTextAsync(Path.Combine(extracted, "slots", "partida-ñ.sav")));
        Assert.True(Directory.Exists(Path.Combine(extracted, "slots", "vacío")));

        var corrupt = Path.Combine(root, "corrupt.gshpack");
        File.Copy(destination, corrupt);
        using (var archive = ZipFile.Open(corrupt, ZipArchiveMode.Update))
        {
            var extra = archive.CreateEntry("data/extra.sav");
            await using var stream = extra.Open();
            await stream.WriteAsync(new byte[] { 9 });
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => codec.ValidateAsync(corrupt, game, saveSet));
        await Assert.ThrowsAsync<InvalidDataException>(() => codec.ValidateAsync(destination, Guid.NewGuid(), saveSet));
        var truncated = Path.Combine(root, "truncated.gshpack");
        var originalBytes = await File.ReadAllBytesAsync(destination);
        await File.WriteAllBytesAsync(truncated, originalBytes[..(originalBytes.Length / 2)]);
        await Assert.ThrowsAnyAsync<InvalidDataException>(() => codec.ValidateAsync(truncated, game, saveSet));
        Assert.Throws<InvalidDataException>(() => SavePackageCodec.ValidateRelativePath("../fuera.sav"));
        Assert.Throws<InvalidDataException>(() => SavePackageCodec.ValidateRelativePath("C:/fuera.sav"));
        Assert.Throws<InvalidDataException>(() => SavePackageCodec.ValidateRelativePath("CON.txt"));
    }

    [Fact]
    public async Task SingleDevicePublishesAndSecondDevicePullsVerifiedPackage()
    {
        var game = Guid.NewGuid();
        var cloud = Path.Combine(root, "fake-cloud");
        var a = await CreateEngineAsync("pc-a", game, cloud, Guid.NewGuid(), "A0");
        var preparedA = await a.Engine.PrepareForPlayAsync(game);
        Assert.True(preparedA.Success, preparedA.Message);
        await File.WriteAllTextAsync(Path.Combine(a.Active, "slot.sav"), "A1");
        var publishedA = await a.Engine.CompleteSessionAsync(game, a.SessionId);
        Assert.True(publishedA.Success, publishedA.Message);

        var b = await CreateEngineAsync("pc-b", game, cloud, Guid.NewGuid(), "B0");
        var preparedB = await b.Engine.PrepareForPlayAsync(game);
        Assert.True(preparedB.Success, preparedB.Message);
        Assert.Equal("A1", await File.ReadAllTextAsync(Path.Combine(b.Active, "slot.sav")));
        Assert.NotNull(preparedB.CommitId);
    }

    [Fact]
    public async Task SecondPcStillOnABringsRemoteBBeforePlayingWhenItHasNoProgress()
    {
        var game=Guid.NewGuid();var cloud=Path.Combine(root,"ff-pull-cloud");var pc1=await CreateEngineAsync("ff-pull-pc1",game,cloud,Guid.NewGuid(),"seed");
        Assert.True((await pc1.Engine.PrepareForPlayAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(pc1.Active,"slot.sav"),"A");Assert.True((await pc1.Engine.CompleteSessionAsync(game,pc1.SessionId)).Success);
        var pc2=await CreateEngineAsync("ff-pull-pc2",game,cloud,Guid.NewGuid(),"fresh");Assert.True((await pc2.Engine.PrepareForPlayAsync(game)).Success);Assert.Equal("A",await File.ReadAllTextAsync(Path.Combine(pc2.Active,"slot.sav")));await ExpireLeaseAsync(cloud,game);
        Assert.True((await pc1.Engine.PrepareForPlayAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(pc1.Active,"slot.sav"),"B");Assert.True((await pc1.Engine.CompleteSessionAsync(game,pc1.SessionId)).Success);
        Assert.True((await pc2.Engine.CompleteSessionAsync(game,pc2.SessionId)).Success);var refreshed=await pc2.Engine.PrepareForPlayAsync(game);Assert.True(refreshed.Success,refreshed.Message);Assert.Equal("B",await File.ReadAllTextAsync(Path.Combine(pc2.Active,"slot.sav")));
    }

    [Fact]
    public async Task SiblingBranchesArePreservedAndRemoteCurrentNeverChangesByTimestamp()
    {
        var game=Guid.NewGuid();var cloud=Path.Combine(root,"divergence-cloud");var pc1=await CreateEngineAsync("div-pc1",game,cloud,Guid.NewGuid(),"seed");
        Assert.True((await pc1.Engine.PrepareForPlayAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(pc1.Active,"slot.sav"),"A");Assert.True((await pc1.Engine.CompleteSessionAsync(game,pc1.SessionId)).Success);
        var pc2=await CreateEngineAsync("div-pc2",game,cloud,Guid.NewGuid(),"fresh");Assert.True((await pc2.Engine.PrepareForPlayAsync(game)).Success);await ExpireLeaseAsync(cloud,game);
        Assert.True((await pc1.Engine.PrepareForPlayAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(pc1.Active,"slot.sav"),"B");Assert.True((await pc1.Engine.CompleteSessionAsync(game,pc1.SessionId)).Success);var remote=new FileImmutableCloudStore(cloud,new SavePackageCodec());var currentB=(await remote.ReadStateAsync(game))!;
        await File.WriteAllTextAsync(Path.Combine(pc2.Active,"slot.sav"),"C");File.SetLastWriteTimeUtc(Path.Combine(pc2.Active,"slot.sav"),DateTime.UtcNow.AddYears(10));var center=new TransferCenterService();var laggingEngine=NewEngine(pc2.Paths,pc2.Database,new LaggingCurrentCommitListStore(remote),center);var conflict=await laggingEngine.CompleteSessionAsync(game,pc2.SessionId);
        Assert.False(conflict.Success);Assert.Equal(CloudEngineState.Conflict,conflict.State);Assert.Contains("rama local",conflict.Message);var unchangedRemote=(await remote.ReadStateAsync(game))!;Assert.Equal(currentB.CurrentCommitId,unchangedRemote.CurrentCommitId);Assert.Equal(currentB.CurrentPackageId,unchangedRemote.CurrentPackageId);Assert.Equal(currentB.PreviousCommitId,unchangedRemote.PreviousCommitId);Assert.Equal(currentB.PreviousPackageId,unchangedRemote.PreviousPackageId);
        var commits=await remote.ListCommitsAsync(game);var tips=RemoteGraphResult.Build(commits).Tips;Assert.Equal(2,tips.Count);Assert.Contains(tips,value=>value.CommitId==currentB.CurrentCommitId);Assert.Contains(tips,value=>value.CommitId==conflict.CommitId);
        var localState=await new CloudStateRepository(pc2.Database).GetSaveSetAsync(game,pc2.Paths.CurrentDeviceId);Assert.Equal(CloudEngineState.Conflict,localState!.State);Assert.Equal(conflict.CommitId,localState.CurrentCommitId);Assert.Single(center.Current.Operations);Assert.Equal(TransferStage.Error,center.Current.Operations.Single().Stage);
        var restarted=NewEngine(pc2.Paths,pc2.Database,remote);var afterRestart=await restarted.PrepareForPlayAsync(game);Assert.Equal(CloudEngineState.Conflict,afterRestart.State);Assert.False(afterRestart.CanPlay);Assert.Equal(currentB.CurrentCommitId,(await remote.ReadStateAsync(game))!.CurrentCommitId);
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    public async Task UnregisteredLocalChangesAreComparedByContentBeforeRemoteApply(bool sameContent,bool interrupt)
    {
        var game=Guid.NewGuid();var cloud=Path.Combine(root,"unregistered-cloud");
        var a=await CreateEngineAsync("unregistered-a",game,cloud,Guid.NewGuid(),"progress-80");
        Assert.True((await a.Engine.PrepareForPlayAsync(game)).Success);
        Assert.True((await a.Engine.CompleteSessionAsync(game,a.SessionId)).Success);
        var b=await CreateEngineAsync("unregistered-b",game,cloud,Guid.NewGuid(),"fresh");
        Assert.True((await b.Engine.PrepareForPlayAsync(game)).Success);
        Assert.True((await b.Engine.CompleteSessionAsync(game,b.SessionId)).Success);
        Assert.True((await b.Engine.PrepareForPlayAsync(game)).Success);
        await File.WriteAllTextAsync(Path.Combine(b.Active,"slot.sav"),"progress-20");
        Assert.True((await b.Engine.CompleteSessionAsync(game,b.SessionId)).Success);
        // A changed outside a registered session. Its old clean flag is not proof of equality.
        await File.WriteAllTextAsync(Path.Combine(a.Active,"slot.sav"),sameContent?"progress-20":"progress-90");
        File.SetLastWriteTimeUtc(Path.Combine(a.Active,"slot.sav"),DateTime.UtcNow.AddYears(-10));
        var store=new FileImmutableCloudStore(cloud,new SavePackageCodec());
        var preflight=interrupt?new ResilientCloudEngine(new CloudStateRepository(a.Database),new DurableCloudJournalStore(a.Paths),new StableSnapshotService(),new SavePackageCodec(),store,a.Paths,new AuditTrailService(a.Paths,a.Database),new ThrowAtFault(CloudFaultPoint.AfterPackage)):a.Engine;
        var result=await preflight.PrepareForPlayAsync(game);
        if(sameContent){Assert.True(result.Success,result.Message);return;}
        Assert.False(result.Success);
        Assert.Equal("progress-90",await File.ReadAllTextAsync(Path.Combine(a.Active,"slot.sav")));
        var repo=new CloudStateRepository(a.Database);
        var restarted=NewEngine(a.Paths,a.Database,store);
        if(interrupt)await restarted.RecoverAsync();else Assert.Equal(CloudEngineState.Conflict,result.State);
        var conflict=Assert.Single(await repo.GetOpenConflictsAsync(game));
        Assert.Equal(CloudEngineState.Conflict,(await restarted.PrepareForPlayAsync(game)).State);
        var otherGame=Guid.NewGuid();var independent=await CreateEngineAsync("independent",otherGame,cloud,Guid.NewGuid(),"independent-save");
        Assert.True((await independent.Engine.PrepareForPlayAsync(otherGame)).Success);
        var review=(await restarted.ReviewConflictAsync(conflict.ConflictId))!;
        Assert.True(review.Local.Verified);Assert.True(review.Remote.Verified);
        Assert.True((await restarted.ResolveConflictAsync(conflict.ConflictId,review.Remote.CommitId)).Success);
        Assert.Equal("progress-20",await File.ReadAllTextAsync(Path.Combine(a.Active,"slot.sav")));
        var history=await restarted.ListProtectedVersionsAsync(game);Assert.True(history.Count>=3);
    }

    [Fact]
    public async Task ChildOfRemoteCurrentIsNormalFastForward()
    {
        var game=Guid.NewGuid();var cloud=Path.Combine(root,"child-cloud");var pc=await CreateEngineAsync("child-pc",game,cloud,Guid.NewGuid(),"seed");
        Assert.True((await pc.Engine.PrepareForPlayAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(pc.Active,"slot.sav"),"B");var b=await pc.Engine.CompleteSessionAsync(game,pc.SessionId);Assert.True(b.Success,b.Message);
        Assert.True((await pc.Engine.PrepareForPlayAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(pc.Active,"slot.sav"),"C");var c=await pc.Engine.CompleteSessionAsync(game,pc.SessionId);Assert.True(c.Success,c.Message);
        var commits=await new FileImmutableCloudStore(cloud,new SavePackageCodec()).ListCommitsAsync(game);Assert.Equal(b.CommitId,commits.Single(value=>value.CommitId==c.CommitId).ParentCommitId);Assert.True(ResilientCloudEngine.IsDescendantOrSame(c.CommitId!,b.CommitId,commits));
    }

    [Fact]
    public async Task HistoricalSiblingDoesNotTurnAuthoritativeFastForwardIntoConflict()
    {
        var game=Guid.NewGuid();var cloud=Path.Combine(root,"historical-sibling-cloud");var pc=await CreateEngineAsync("historical-sibling",game,cloud,Guid.NewGuid(),"seed");
        Assert.True((await pc.Engine.PrepareForPlayAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(pc.Active,"slot.sav"),"A");var a=await pc.Engine.CompleteSessionAsync(game,pc.SessionId);Assert.True(a.Success,a.Message);
        Assert.True((await pc.Engine.PrepareForPlayAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(pc.Active,"slot.sav"),"B");var b=await pc.Engine.CompleteSessionAsync(game,pc.SessionId);Assert.True(b.Success,b.Message);
        var store=new FileImmutableCloudStore(cloud,new SavePackageCodec());var commits=await store.ListCommitsAsync(game);var commitA=commits.Single(value=>value.CommitId==a.CommitId);var commitB=commits.Single(value=>value.CommitId==b.CommitId);
        await store.PutCommitAsync(new RemoteCommit{CommitId="legacy-"+Guid.NewGuid().ToString("N"),ParentCommitId=commitA.CommitId,PackageId=commitB.PackageId,PackageHash=commitB.PackageHash,ManifestHash=commitB.ManifestHash,GameId=game,SaveSetId=commitB.SaveSetId,DeviceId=commitB.DeviceId,OperationId=Guid.NewGuid(),FileCount=commitB.FileCount,TotalBytes=commitB.TotalBytes,CreatedUtc=DateTimeOffset.UtcNow});
        Assert.True(RemoteGraphResult.Build(await store.ListCommitsAsync(game)).HasConflict);
        Assert.True((await pc.Engine.PrepareForPlayAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(pc.Active,"slot.sav"),"C");var c=await pc.Engine.CompleteSessionAsync(game,pc.SessionId);
        Assert.True(c.Success,c.Message);var state=(await store.ReadStateAsync(game))!;Assert.Equal(c.CommitId,state.CurrentCommitId);Assert.Equal(b.CommitId,state.PreviousCommitId);
    }

    [Fact]
    public void CommitAncestryIgnoresArtificialTimestamps()
    {
        var game=Guid.NewGuid();var set=CloudIdentity.SaveSetId(game);var a=Commit("A",null,game,set);var b=Commit("B","A",game,set);var c=Commit("C","A",game,set);a.CreatedUtc=DateTimeOffset.MaxValue;b.CreatedUtc=DateTimeOffset.MinValue;c.CreatedUtc=DateTimeOffset.MaxValue;
        Assert.True(ResilientCloudEngine.IsDescendantOrSame("B","A",[a,b,c]));Assert.False(ResilientCloudEngine.IsDescendantOrSame("C","B",[a,b,c]));
    }

    [Fact]
    public async Task UnchangedSessionDoesNotCreateAnotherPackageOrCommit()
    {
        var game = Guid.NewGuid();
        var remoteRoot = Path.Combine(root, "unchanged-cloud");
        var fixture = await CreateEngineAsync("unchanged", game, remoteRoot, Guid.NewGuid(), "v1");
        Assert.True((await fixture.Engine.PrepareForPlayAsync(game)).Success);
        Assert.True((await fixture.Engine.CompleteSessionAsync(game, fixture.SessionId)).Success);
        var store = new FileImmutableCloudStore(remoteRoot, new SavePackageCodec());
        Assert.Single(await store.ListCommitsAsync(game));
        Assert.True((await fixture.Engine.PrepareForPlayAsync(game)).Success);
        var unchanged = await fixture.Engine.CompleteSessionAsync(game, fixture.SessionId);
        Assert.True(unchanged.Success, unchanged.Message);
        Assert.Single(await store.ListCommitsAsync(game));
    }

    [Fact]
    public void CommitDagDetectsSiblingConflictWithoutUsingTimestamps()
    {
        var game = Guid.NewGuid();
        var saveSet = CloudIdentity.SaveSetId(game);
        var parent = Commit("base", null, game, saveSet);
        var a = Commit("child-a", "base", game, saveSet);
        var b = Commit("child-b", "base", game, saveSet);
        a.CreatedUtc = DateTimeOffset.MaxValue;
        b.CreatedUtc = DateTimeOffset.MinValue;
        var graph = RemoteGraphResult.Build([parent, a, b]);
        Assert.True(graph.HasConflict);
        Assert.Null(graph.Current);
        Assert.Equal(2, graph.Tips.Count);
        var resolution = Commit("resolution", "child-a", game, saveSet);
        resolution.SupersedesCommitIds.Add("child-b");
        var resolved = RemoteGraphResult.Build([parent, a, b, resolution]);
        Assert.False(resolved.HasConflict);
        Assert.Equal("resolution", resolved.Current!.CommitId);
    }

    [Fact]
    public async Task OfflineSessionRemainsPlayableAndIsMarkedForRecovery()
    {
        var game = Guid.NewGuid();
        var fixture = await CreateEngineAsync("offline", game, Path.Combine(root, "offline-cloud"), Guid.NewGuid(), "local");
        var engine = NewEngine(fixture.Paths, fixture.Database, new OfflineCloudStore());
        var prepared = await engine.PrepareForPlayAsync(game);
        Assert.True(prepared.Success);
        Assert.True(prepared.CanPlay);
        Assert.Equal(CloudEngineState.OfflinePending, prepared.State);
        await File.WriteAllTextAsync(Path.Combine(fixture.Active, "slot.sav"), "offline-progress");
        var completed = await engine.CompleteSessionAsync(game, (await new CloudStateRepository(fixture.Database).GetSaveSetAsync(game, fixture.Paths.CurrentDeviceId))!.ActiveSessionId!.Value);
        Assert.True(completed.Success);
        Assert.Equal(CloudEngineState.OfflinePending, completed.State);
        Assert.Contains(await new CloudStateRepository(fixture.Database).GetInterruptedSessionsAsync(), value => value.GameId == game);
    }

    [Fact]
    public async Task JournalChecksumRejectsTruncationOrTampering()
    {
        var paths = new AppPaths(false, Path.Combine(root, "journal"));
        paths.EnsureDirectories();
        var store = new DurableCloudJournalStore(paths);
        var journal = new CloudSessionJournal { GameId = Guid.NewGuid(), SaveSetId = Guid.NewGuid(), DeviceId = Guid.NewGuid() };
        await store.WriteSessionAsync(journal);
        var path = Path.Combine(paths.CloudJournalDirectory, "sessions", journal.SessionId.ToString("N") + ".json");
        var json = await File.ReadAllTextAsync(path);
        await File.WriteAllTextAsync(path, json.Replace(journal.GameId.ToString(), Guid.NewGuid().ToString(), StringComparison.Ordinal));
        await Assert.ThrowsAsync<InvalidDataException>(() => store.ReadSessionAsync(journal.SessionId));
    }

    [Fact]
    public async Task GoogleDriveStoreUsesImmutableIdentityAndVerifiesUploadedPackage()
    {
        var paths = new AppPaths(false, Path.Combine(root, "drive-store"));
        paths.EnsureDirectories();
        var api = new FakeGoogleDriveApi();
        var credentialStore = new MemoryCredentialStore();
        var rootItem = await api.CreateFolderAsync("root", "Game Sync Hub Server", new Dictionary<string, string> { ["gshType"] = "root", ["gshApp"] = "game-sync-hub" });
        await credentialStore.SaveCredentialAsync(new GoogleCredentialRecord { ClientId = "fixture", RefreshToken = "fixture", AccountId = "fixture", RootFolderId = rootItem.Id });
        var source = Path.Combine(root, "drive-package-source");
        Directory.CreateDirectory(source);
        await File.WriteAllTextAsync(Path.Combine(source, "slot.sav"), "drive-content");
        var game = Guid.NewGuid();
        var saveSet = CloudIdentity.SaveSetId(game);
        var codec = new SavePackageCodec();
        var package = await codec.CreateAsync(source, Path.Combine(paths.CloudPackageDirectory, "drive.gshpack"), game, saveSet, paths.CurrentDeviceId, null, Guid.NewGuid());
        var store = new GoogleDriveImmutableCloudStore(api, credentialStore, codec, paths);
        await store.PutPackageAsync(package);
        await store.PutPackageAsync(package);
        var remotePackage = Assert.Single(api.Items, item => item.AppProperties.GetValueOrDefault("gshType") == "package");
        api.RenameForUser(remotePackage.Id, "renombrado-por-usuario.gshpack");
        await using var remoteStream = await store.OpenPackageAsync(game, package.PackageId);
        Assert.True(remoteStream.Length > 0);
        Assert.Single(api.Items, item => item.AppProperties.GetValueOrDefault("gshPackage") == package.PackageId);
        var commit = new RemoteCommit { CommitId = package.CommitId, PackageId = package.PackageId, PackageHash = package.PackageHash, ManifestHash = package.ManifestHash, GameId = game, SaveSetId = saveSet, DeviceId = paths.CurrentDeviceId, OperationId = package.OperationId, FileCount = 1, TotalBytes = package.Size, CreatedUtc = package.CreatedUtc };
        await store.PutCommitAsync(commit);
        await store.PutCommitAsync(commit);
        Assert.Single(await store.ListCommitsAsync(game));
    }

    [Fact]
    public async Task ArchivedPreviousPackageRemainsReadableForSafeManualRecovery()
    {
        var paths=new AppPaths(false,Path.Combine(root,"archived-previous"));paths.EnsureDirectories();var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();var drive=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=drive.Id});var game=Guid.NewGuid();var saveSet=CloudIdentity.SaveSetId(game);var source=Path.Combine(root,"archived-source");Directory.CreateDirectory(source);await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),"previous");var codec=new SavePackageCodec();var package=await codec.CreateAsync(source,Path.Combine(paths.CloudPackageDirectory,"previous.gshpack"),game,saveSet,paths.CurrentDeviceId,null,Guid.NewGuid());var store=new GoogleDriveImmutableCloudStore(api,credentials,codec,paths);await store.PutPackageAsync(package);
        var item=Assert.Single(api.Items,value=>value.AppProperties.GetValueOrDefault("gshType")=="package"&&value.AppProperties.GetValueOrDefault("gshPackage")==package.PackageId);var recovery=Assert.Single(api.Items,value=>value.AppProperties.GetValueOrDefault("gshType")=="recovery");var archivedProperties=new Dictionary<string,string>(item.AppProperties){["gshType"]="orphan-package"};await api.MoveAsync(item.Id,recovery.Id,item.Name+".recuperación",archivedProperties);
        await using var stream=await store.OpenPackageAsync(game,package.PackageId);Assert.True(stream.Length>0);
    }

    [Fact]
    public async Task LegacyMigrationCreatesRestorablePackageWithoutDeletingLegacy()
    {
        var paths = new AppPaths(false, Path.Combine(root, "legacy-cloud"));
        paths.EnsureDirectories();
        var legacy = Path.Combine(root, "legacy-generation", "active");
        Directory.CreateDirectory(legacy);
        await File.WriteAllTextAsync(Path.Combine(legacy, "slot.sav"), "legacy-progress");
        var game = Guid.NewGuid();
        var saveSet = CloudIdentity.SaveSetId(game);
        var codec = new SavePackageCodec();
        var remote = new FileImmutableCloudStore(Path.Combine(root, "legacy-fake-drive"), codec);
        var database=new SqliteDatabase(paths);await database.InitializeAsync();var cloud=new CloudStateRepository(database);var legacySync=new SaveSyncRepository(database);var state=new GameSaveSet{Id=saveSet,GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,RemoteProtocolVersion=RemoteProtocolVersion.LegacyGenerationV1,LegacyMigrationState=LegacyMigrationState.LegacyDetected,Sources=[new SaveSource{SaveSetId=saveSet,OriginalPath=legacy,ActivePath=legacy,Verified=true,LegacySaveProfileId=Guid.NewGuid()}]};await cloud.UpsertSaveSetAsync(state);var profile=new SaveProfile{Id=state.Sources[0].LegacySaveProfileId!.Value,GameId=game,OriginalPathTemplate=legacy,LocalCachePath=legacy,RepositoryPath="Partida principal/Generaciones/generation-00000002"};
        var migration = new LegacyCloudMigrationService(new StableSnapshotService(), codec, remote, paths,cloud,legacySync,new NoCloudFaultInjector());
        var preview=await migration.PreviewAsync(state,profile,legacy);var prepared=await migration.PrepareAsync(preview);Assert.True(prepared.Success,prepared.Message);Assert.Null(await remote.ReadStateAsync(game));var result=await migration.ExecuteAsync(game,preview.OperationId,true);
        Assert.True(result.Success, result.Message);
        Assert.True(File.Exists(Path.Combine(legacy, "slot.sav")));
        await using var package = await remote.OpenPackageAsync(game, result.PackageId!);
        var localPackage = Path.Combine(root, "legacy-download.gshpack");
        await using (var output = File.Create(localPackage)) await package.CopyToAsync(output);
        var restored = Path.Combine(root, "legacy-restored");
        await codec.ExtractVerifiedAsync(localPackage, restored, game, saveSet);
        Assert.Equal("legacy-progress", await File.ReadAllTextAsync(Path.Combine(restored, "slot.sav")));
    }

    [Fact]
    public void StateMachineRejectsDestructiveTransitionWhilePlaying()
    {
        var saveSet = new GameSaveSet { State = CloudEngineState.Playing };
        Assert.Throws<InvalidOperationException>(() => CloudStateMachine.Transition(saveSet, CloudEngineState.Downloading));
        Assert.Equal(CloudEngineState.Playing, saveSet.State);
    }

    [Fact]
    public async Task PackagePerformanceCoversFiveThousandFilesAndSparseFiveHundredMegabytes()
    {
        var codec = new SavePackageCodec();
        var game = Guid.NewGuid();
        var saveSet = CloudIdentity.SaveSetId(game);
        var many = Path.Combine(root, "perf-many");
        Directory.CreateDirectory(many);
        for (var index = 0; index < 5000; index++) await File.WriteAllTextAsync(Path.Combine(many, $"f-{index:D4}.sav"), index.ToString());
        var started = Stopwatch.StartNew();
        var manyPackage = await codec.CreateAsync(many, Path.Combine(root, "perf-many.gshpack"), game, saveSet, Guid.NewGuid(), null, Guid.NewGuid());
        Assert.True(manyPackage.Verified);
        Assert.True(started.Elapsed < TimeSpan.FromMinutes(3));

        var large = Path.Combine(root, "perf-large");
        Directory.CreateDirectory(large);
        await using (var stream = new FileStream(Path.Combine(large, "large.bin"), FileMode.CreateNew, FileAccess.Write, FileShare.None)) stream.SetLength(500L * 1024 * 1024);
        started.Restart();
        var largePackage = await codec.CreateAsync(large, Path.Combine(root, "perf-large.gshpack"), game, saveSet, Guid.NewGuid(), null, Guid.NewGuid());
        Assert.True(largePackage.Verified);
        Assert.True(started.Elapsed < TimeSpan.FromMinutes(3));
    }

    [Fact]
    public async Task CrashAfterUploadCannotPublishIncompleteStateAndRecoveryConverges()
    {
        var game = Guid.NewGuid();
        var remoteRoot = Path.Combine(root, "fault-cloud");
        var fixture = await CreateEngineAsync("fault-device", game, remoteRoot, Guid.NewGuid(), "base");
        Assert.True((await fixture.Engine.PrepareForPlayAsync(game)).Success);
        await File.WriteAllTextAsync(Path.Combine(fixture.Active, "slot.sav"), "progress-before-crash");
        var store = new FileImmutableCloudStore(remoteRoot, new SavePackageCodec());
        var crashing = new ResilientCloudEngine(new CloudStateRepository(fixture.Database), new DurableCloudJournalStore(fixture.Paths), new StableSnapshotService(), new SavePackageCodec(), store, fixture.Paths, new AuditTrailService(fixture.Paths, fixture.Database), new ThrowAtFault(CloudFaultPoint.AfterUpload));
        var interrupted = await crashing.CompleteSessionAsync(game, fixture.SessionId);
        Assert.False(interrupted.Success);
        Assert.Null(await store.ReadStateAsync(game));
        Assert.Equal("progress-before-crash", await File.ReadAllTextAsync(Path.Combine(fixture.Active, "slot.sav")));
        var recovered = await fixture.Engine.RecoverAsync();
        Assert.Contains(recovered, value => value.Success && value.State == CloudEngineState.Synced);
        Assert.NotNull(await store.ReadStateAsync(game));
        Assert.Single(await store.ListCommitsAsync(game));
        Assert.Single(Directory.EnumerateFiles(Path.Combine(remoteRoot, "Games", game.ToString("N"), "Packages"), "*.gshpack"));
    }

    [Fact]
    public async Task RecoveryAfterPackageCreationReusesTheOriginalImmutablePackage()
    {
        var game = Guid.NewGuid();
        var remoteRoot = Path.Combine(root, "after-package-cloud");
        var fixture = await CreateEngineAsync("after-package", game, remoteRoot, Guid.NewGuid(), "base");
        Assert.True((await fixture.Engine.PrepareForPlayAsync(game)).Success);
        await File.WriteAllTextAsync(Path.Combine(fixture.Active, "slot.sav"), "progress-before-crash");
        var store = new FileImmutableCloudStore(remoteRoot, new SavePackageCodec());
        var crashing = new ResilientCloudEngine(new CloudStateRepository(fixture.Database), new DurableCloudJournalStore(fixture.Paths), new StableSnapshotService(), new SavePackageCodec(), store, fixture.Paths, new AuditTrailService(fixture.Paths, fixture.Database), new ThrowAtFault(CloudFaultPoint.AfterPackage));
        Assert.False((await crashing.CompleteSessionAsync(game, fixture.SessionId)).Success);
        Assert.Contains(Directory.EnumerateFiles(fixture.Paths.CloudPackageDirectory, "*.gshpack"), _ => true);
        var recovered = await fixture.Engine.RecoverAsync();
        Assert.Contains(recovered, value => value.Success && value.State == CloudEngineState.Synced);
        Assert.Single(await store.ListCommitsAsync(game));
        Assert.Single(Directory.EnumerateFiles(fixture.Paths.CloudPackageDirectory, "*.gshpack"));
    }

    [Fact]
    public async Task EndedPlayingSessionWithDurableOperationIsResumedAndLeavesNoPhantomUploadingTransfer()
    {
        var game=Guid.NewGuid();var remoteRoot=Path.Combine(root,"ended-playing-drive");var fixture=await CreateEngineAsync("ended-playing",game,remoteRoot,Guid.NewGuid(),"base");var repository=new CloudStateRepository(fixture.Database);var store=new FileImmutableCloudStore(remoteRoot,new SavePackageCodec());
        Assert.True((await fixture.Engine.PrepareForPlayAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(fixture.Active,"slot.sav"),"physical-progress");var crashing=new ResilientCloudEngine(repository,new DurableCloudJournalStore(fixture.Paths),new StableSnapshotService(),new SavePackageCodec(),store,fixture.Paths,new AuditTrailService(fixture.Paths,fixture.Database),new ThrowAtFault(CloudFaultPoint.AfterPackage));Assert.False((await crashing.CompleteSessionAsync(game,fixture.SessionId)).Success);
        var operation=Assert.Single(await repository.GetIncompleteOperationsAsync());operation.Kind=CloudOperationKind.Upload;operation.Stage=CloudOperationStage.Durable;operation.Error=null;await repository.UpsertOperationAsync(operation);var set=(await repository.GetSaveSetAsync(game,fixture.Paths.CurrentDeviceId))!;set.State=CloudEngineState.Uploading;set.ActiveSessionId=fixture.SessionId;set.HasLocalChanges=true;await repository.UpsertSaveSetAsync(set);var session=Assert.Single(await repository.GetInterruptedSessionsAsync(),value=>value.SessionId==fixture.SessionId);session.State=CloudEngineState.Playing;session.EndedUtc=DateTimeOffset.UtcNow;session.WasInterrupted=false;session.OperationId=operation.OperationId;await repository.UpsertSessionAsync(session);
        var games=new GameRepository(fixture.Database);await games.UpsertAsync(new Game{Id=game,Name="RDR2 sintético"});var center=new TransferCenterService();await center.RestorePendingAsync(repository,games,fixture.Paths.CurrentDeviceId);Assert.Equal(TransferStage.Queued,Assert.Single(center.Current.Operations).Stage);
        var gated=new GatedPackageStore(store);var recovery=NewEngine(fixture.Paths,fixture.Database,gated,center).RecoverAsync();await gated.UploadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));Assert.Equal(TransferStage.Uploading,Assert.Single(center.Current.Operations).Stage);gated.Release.TrySetResult();var recovered=await recovery;Assert.Contains(recovered,value=>value.Success&&value.State==CloudEngineState.Synced);Assert.False(center.Current.HasBlockingWork);Assert.Empty(center.Current.Operations);Assert.Empty(await repository.GetIncompleteOperationsAsync());Assert.Empty(await repository.GetInterruptedSessionsAsync());Assert.NotNull(await store.ReadStateAsync(game));
    }

    [Fact]
    public async Task OperationWatchdogTurnsAStalledUploadIntoRecoverableFailureAndNeverLeavesUploading()
    {
        var game=Guid.NewGuid();var remoteRoot=Path.Combine(root,"watchdog-drive");var fixture=await CreateEngineAsync("watchdog",game,remoteRoot,Guid.NewGuid(),"base");Assert.True((await fixture.Engine.PrepareForPlayAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(fixture.Active,"slot.sav"),"stalled-progress");var center=new TransferCenterService();var hanging=new HangingPackageStore(new FileImmutableCloudStore(remoteRoot,new SavePackageCodec()));var engine=new ResilientCloudEngine(new CloudStateRepository(fixture.Database),new DurableCloudJournalStore(fixture.Paths),new StableSnapshotService(),new SavePackageCodec(),hanging,fixture.Paths,new AuditTrailService(fixture.Paths,fixture.Database),transfers:center,watchdogTiming:new(TimeSpan.FromMilliseconds(120)));
        var completion=engine.CompleteSessionAsync(game,fixture.SessionId);await hanging.UploadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));Assert.Equal(TransferStage.Uploading,center.Current.Operations.Single(value=>value.GameId==game).Stage);var result=await completion.WaitAsync(TimeSpan.FromSeconds(5));Assert.False(result.Success);var failed=Assert.Single(center.Current.Operations);Assert.Equal(TransferStage.Error,failed.Stage);Assert.Contains("UploadPackage",failed.Error);Assert.DoesNotContain(center.Current.Operations,value=>value.Stage==TransferStage.Uploading);
    }

    [Fact]
    public async Task MissingDurablePackageBecomesAttentionInsteadOfAnEndlessPendingTransfer()
    {
        var game=Guid.NewGuid();var remoteRoot=Path.Combine(root,"missing-package-cloud");var fixture=await CreateEngineAsync("missing-package",game,remoteRoot,Guid.NewGuid(),"base");Assert.True((await fixture.Engine.PrepareForPlayAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(fixture.Active,"slot.sav"),"protected-progress");var store=new FileImmutableCloudStore(remoteRoot,new SavePackageCodec());var crashing=new ResilientCloudEngine(new CloudStateRepository(fixture.Database),new DurableCloudJournalStore(fixture.Paths),new StableSnapshotService(),new SavePackageCodec(),store,fixture.Paths,new AuditTrailService(fixture.Paths,fixture.Database),new ThrowAtFault(CloudFaultPoint.AfterPackage));Assert.False((await crashing.CompleteSessionAsync(game,fixture.SessionId)).Success);foreach(var package in Directory.EnumerateFiles(fixture.Paths.CloudPackageDirectory,"*.gshpack"))File.Delete(package);var recovered=Assert.Single(await fixture.Engine.RecoverAsync());Assert.False(recovered.Success);Assert.Equal(CloudEngineState.NeedsAttention,recovered.State);var repository=new CloudStateRepository(fixture.Database);Assert.Equal(CloudEngineState.NeedsAttention,(await repository.GetSaveSetAsync(game,fixture.Paths.CurrentDeviceId))!.State);Assert.Empty(await repository.GetIncompleteOperationsAsync());Assert.Equal("protected-progress",await File.ReadAllTextAsync(Path.Combine(fixture.Active,"slot.sav")));
    }

    [Fact]
    public async Task AbandonedCloudLockIsReclaimedAndDoesNotLeaveRecoveryQueuedForever()
    {
        var game=Guid.NewGuid();var remoteRoot=Path.Combine(root,"stale-lock-cloud");var fixture=await CreateEngineAsync("stale-lock",game,remoteRoot,Guid.NewGuid(),"base");Assert.True((await fixture.Engine.PrepareForPlayAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(fixture.Active,"slot.sav"),"progress-with-stale-lock");var store=new FileImmutableCloudStore(remoteRoot,new SavePackageCodec());var crashing=new ResilientCloudEngine(new CloudStateRepository(fixture.Database),new DurableCloudJournalStore(fixture.Paths),new StableSnapshotService(),new SavePackageCodec(),store,fixture.Paths,new AuditTrailService(fixture.Paths,fixture.Database),new ThrowAtFault(CloudFaultPoint.AfterPackage));Assert.False((await crashing.CompleteSessionAsync(game,fixture.SessionId)).Success);Directory.CreateDirectory(fixture.Paths.CloudLockDirectory);var lockPath=Path.Combine(fixture.Paths.CloudLockDirectory,CloudIdentity.SaveSetId(game).ToString("N")+".lock");await File.WriteAllTextAsync(lockPath,"1234");Assert.Contains(await fixture.Engine.RecoverAsync(),value=>value.Success&&value.State==CloudEngineState.Synced);Assert.False(File.Exists(lockPath));Assert.Equal("progress-with-stale-lock",await File.ReadAllTextAsync(Path.Combine(fixture.Active,"slot.sav")));Assert.Empty(await new CloudStateRepository(fixture.Database).GetIncompleteOperationsAsync());
    }

    [Theory]
    [InlineData(CloudFaultPoint.AfterPackage)]
    [InlineData(CloudFaultPoint.DuringUpload)]
    [InlineData(CloudFaultPoint.AfterUpload)]
    [InlineData(CloudFaultPoint.AfterRemoteVerify)]
    [InlineData(CloudFaultPoint.BeforePublish)]
    [InlineData(CloudFaultPoint.AfterPublish)]
    [InlineData(CloudFaultPoint.BeforeCleanup)]
    public async Task CrashAtEveryDurableCloudPhasePreservesSaveAndConvergesWithoutDuplicates(CloudFaultPoint fault)
    {
        var game = Guid.NewGuid();
        var remoteRoot = Path.Combine(root, "crash-" + fault);
        var fixture = await CreateEngineAsync("crash-" + fault, game, remoteRoot, Guid.NewGuid(), "base");
        Assert.True((await fixture.Engine.PrepareForPlayAsync(game)).Success);
        await File.WriteAllTextAsync(Path.Combine(fixture.Active, "slot.sav"), "progress-" + fault);
        var store = new FileImmutableCloudStore(remoteRoot, new SavePackageCodec());
        var crashing = new ResilientCloudEngine(new CloudStateRepository(fixture.Database), new DurableCloudJournalStore(fixture.Paths), new StableSnapshotService(), new SavePackageCodec(), store, fixture.Paths, new AuditTrailService(fixture.Paths, fixture.Database), new ThrowAtFault(fault));
        Assert.False((await crashing.CompleteSessionAsync(game, fixture.SessionId)).Success);
        Assert.Equal("progress-" + fault, await File.ReadAllTextAsync(Path.Combine(fixture.Active, "slot.sav")));
        Assert.Contains(await fixture.Engine.RecoverAsync(), value => value.Success && value.State == CloudEngineState.Synced);
        Assert.Single(await store.ListCommitsAsync(game));
        Assert.Single(Directory.EnumerateFiles(Path.Combine(remoteRoot, "Games", game.ToString("N"), "Packages"), "*.gshpack"));
        Assert.Equal("progress-" + fault, await File.ReadAllTextAsync(Path.Combine(fixture.Active, "slot.sav")));
    }

    [Fact]
    public async Task ChangedSaveSupersedesInterruptedPackageAndAutomaticallyPublishesCurrentSaveWhenRemoteDidNotAdvance()
    {
        var game = Guid.NewGuid();
        var remoteRoot = Path.Combine(root, "changed-after-crash");
        var fixture = await CreateEngineAsync("changed-after-crash", game, remoteRoot, Guid.NewGuid(), "base");
        Assert.True((await fixture.Engine.PrepareForPlayAsync(game)).Success);
        await File.WriteAllTextAsync(Path.Combine(fixture.Active, "slot.sav"), "protected-before-crash");
        var store = new FileImmutableCloudStore(remoteRoot, new SavePackageCodec());
        var repository=new CloudStateRepository(fixture.Database);var crashing = new ResilientCloudEngine(repository, new DurableCloudJournalStore(fixture.Paths), new StableSnapshotService(), new SavePackageCodec(), store, fixture.Paths, new AuditTrailService(fixture.Paths, fixture.Database), new ThrowAtFault(CloudFaultPoint.AfterPackage));
        Assert.False((await crashing.CompleteSessionAsync(game, fixture.SessionId)).Success);
        var oldOperation=Assert.Single(await repository.GetIncompleteOperationsAsync());var oldPackagePath=Path.Combine(fixture.Paths.CloudPackageDirectory,oldOperation.OperationId.ToString("N")+".gshpack");Assert.True(File.Exists(oldPackagePath));oldOperation.Stage=CloudOperationStage.Blocked;oldOperation.Error="La partida local cambiÃ³ tras la interrupciÃ³n; el paquete anterior se conserva y no se publicarÃ¡ automÃ¡ticamente.";await repository.UpsertOperationAsync(oldOperation);var blockedSet=(await repository.GetSaveSetAsync(game,fixture.Paths.CurrentDeviceId))!;blockedSet.State=CloudEngineState.NeedsAttention;await repository.UpsertSaveSetAsync(blockedSet);var blockedSession=(await repository.GetInterruptedSessionsAsync()).Single(value=>value.SessionId==fixture.SessionId);blockedSession.State=CloudEngineState.Playing;blockedSession.EndedUtc=DateTimeOffset.UtcNow;blockedSession.WasInterrupted=false;blockedSession.OperationId=oldOperation.OperationId;await repository.UpsertSessionAsync(blockedSession);Assert.Contains(await repository.GetInterruptedSessionsAsync(),value=>value.SessionId==fixture.SessionId);
        await File.WriteAllTextAsync(Path.Combine(fixture.Active, "slot.sav"), "newer-local-progress");
        var center=new TransferCenterService();var recoveryEngine=NewEngine(fixture.Paths,fixture.Database,store,center);var recovered = await recoveryEngine.RecoverAsync();await recoveryEngine.BackfillManualRecoveryAsync();Assert.False((await repository.GetSaveSetAsync(game,fixture.Paths.CurrentDeviceId))!.ManualRecoveryPending);
        Assert.Contains(recovered,value=>value.Success&&value.State==CloudEngineState.Synced);var superseded=(await repository.GetOperationAsync(oldOperation.OperationId))!;Assert.Equal(CloudOperationStage.Superseded,superseded.Stage);Assert.True(File.Exists(oldPackagePath));var remoteState=(await store.ReadStateAsync(game))!;Assert.NotEqual(oldOperation.CommitId,remoteState.CurrentCommitId);Assert.DoesNotContain(await store.ListCommitsAsync(game),value=>value.CommitId==oldOperation.CommitId);Assert.Empty(await repository.GetIncompleteOperationsAsync());Assert.Empty(await repository.GetInterruptedSessionsAsync());Assert.False(center.Current.HasBlockingWork);Assert.Empty(center.Current.Operations);
        Assert.Equal("newer-local-progress", await File.ReadAllTextAsync(Path.Combine(fixture.Active, "slot.sav")));
        for(var boot=2;boot<=3;boot++)
        {
            var bootCenter=new TransferCenterService();var bootEngine=NewEngine(fixture.Paths,fixture.Database,store,bootCenter);var repeated=await bootEngine.RecoverAsync();await bootEngine.BackfillManualRecoveryAsync();var persisted=(await repository.GetSaveSetAsync(game,fixture.Paths.CurrentDeviceId))!;Assert.Empty(repeated);Assert.Equal(CloudEngineState.Synced,persisted.State);Assert.False(persisted.HasLocalChanges);Assert.Null(persisted.ActiveSessionId);Assert.Equal(CloudOperationStage.Superseded,(await repository.GetOperationAsync(oldOperation.OperationId))!.Stage);Assert.Empty(await repository.GetIncompleteOperationsAsync());Assert.Empty(await repository.GetInterruptedSessionsAsync());Assert.Empty(await repository.GetOpenConflictsAsync(game));Assert.False(bootCenter.Current.HasBlockingWork);Assert.Empty(bootCenter.Current.Operations);
        }
    }

    [Fact]
    public async Task RealPersistedEmptyDriveStageConvergesOnFirstBootAndRemainsHealthyForThreeBoots()
    {
        var game=Guid.NewGuid();var paths=new AppPaths(false,Path.Combine(root,"rc38-real-persisted-stage"));var database=new SqliteDatabase(paths);await database.InitializeAsync();var repository=new CloudStateRepository(database);var active=Path.Combine(paths.CloudGamesDirectory,game.ToString("N"),"ActiveSave");Directory.CreateDirectory(active);await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"base");var saveSet=new GameSaveSet{Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new SaveSource{SaveSetId=CloudIdentity.SaveSetId(game),OriginalPath=@"%APPDATA%\GSH-RC38\Save",ActivePath=active,Verified=true}]};await repository.UpsertSaveSetAsync(saveSet);
        var api=new FakeGoogleDriveApi();var credentials=new MemoryCredentialStore();var driveRoot=await api.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"}});await credentials.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture",RootFolderId=driveRoot.Id});var store=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);ResilientCloudEngine Engine(ICloudFaultInjector? faults=null,TransferCenterService? center=null)=>new(repository,new DurableCloudJournalStore(paths),new StableSnapshotService(),new SavePackageCodec(),store,paths,new AuditTrailService(paths,database),faults,transfers:center);
        Assert.True((await Engine().ProtectInitialAsync(game)).Success);Assert.True((await Engine().PrepareForPlayLocalAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"A-interrupted");var session=(await repository.GetSaveSetAsync(game,paths.CurrentDeviceId))!.ActiveSessionId!.Value;Assert.False((await Engine(new ThrowAtFault(CloudFaultPoint.AfterPackage)).CompleteSessionAsync(game,session)).Success);var oldOperation=Assert.Single(await repository.GetIncompleteOperationsAsync());var oldPackage=Path.Combine(paths.CloudPackageDirectory,oldOperation.OperationId.ToString("N")+".gshpack");Assert.True(File.Exists(oldPackage));
        var games=api.Items.Single(value=>value.AppProperties.GetValueOrDefault("gshType")=="games");var gameFolder=api.Items.Single(value=>value.Parents.Contains(games.Id)&&value.AppProperties.GetValueOrDefault("gshGame")==game.ToString("N"));var saves=api.Items.Single(value=>value.Parents.Contains(gameFolder.Id)&&value.AppProperties.GetValueOrDefault("gshType")=="game-saves");var abandoned=await api.CreateFolderAsync(saves.Id,".Recuperación manual preparando",new Dictionary<string,string>{{"gshType","manual-recovery-staging"},{"gshGame",game.ToString("N")},{"gshSaveSet",saveSet.Id.ToString("N")},{"gshSchema","12"},{"gshManagedBy","GameSyncHub"},{"gshLogicalType","ManualRecoveryStaging"},{"gshRevision",Guid.NewGuid().ToString("N")},{"gshOperation",Guid.NewGuid().ToString("N")},{"gshStageState","Preparing"},{"gshDevice",paths.CurrentDeviceId.ToString("N")},{"gshCandidatePackage",oldOperation.PackageId!}});Assert.DoesNotContain(api.Items,value=>value.Parents.Contains(abandoned.Id));
        await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"B-current");var firstCenter=new TransferCenterService();var firstBoot=Engine(center:firstCenter);var recovered=await firstBoot.RecoverAsync();await firstBoot.BackfillManualRecoveryAsync();Assert.Contains(recovered,value=>value.Success&&value.State==CloudEngineState.Synced);Assert.DoesNotContain(api.Items,value=>value.Id==abandoned.Id);Assert.Equal(CloudOperationStage.Superseded,(await repository.GetOperationAsync(oldOperation.OperationId))!.Stage);Assert.True(File.Exists(oldPackage));
        for(var boot=1;boot<=3;boot++)
        {
            var center=boot==1?firstCenter:new TransferCenterService();var engine=boot==1?firstBoot:Engine(center:center);if(boot>1){Assert.Empty(await engine.RecoverAsync());await engine.BackfillManualRecoveryAsync();}var persisted=(await repository.GetSaveSetAsync(game,paths.CurrentDeviceId))!;var remote=(await store.ReadStateAsync(game))!;Assert.Equal(CloudEngineState.Synced,persisted.State);Assert.False(persisted.HasLocalChanges);Assert.Null(persisted.ActiveSessionId);Assert.Equal(remote.CurrentCommitId,persisted.CurrentCommitId);Assert.Equal(remote.CurrentPackageId,persisted.CurrentPackageId);Assert.Empty(await repository.GetIncompleteOperationsAsync());Assert.Empty(await repository.GetInterruptedSessionsAsync());Assert.Empty(await repository.GetOpenConflictsAsync(game));Assert.False(center.Current.HasBlockingWork);Assert.Empty(center.Current.Operations);var manual=Assert.Single(api.Items,value=>value.Parents.Contains(saves.Id)&&value.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");Assert.Equal(remote.CurrentPackageId,manual.AppProperties["gshCurrentPackage"]);
        }
    }

    [Fact]
    public async Task ChangedSaveNeverOverwritesRemoteAdvanceAndCreatesSafeConflictAfterSupersedingOldPackage()
    {
        var game=Guid.NewGuid();var remoteRoot=Path.Combine(root,"changed-with-remote-advance");var fixture=await CreateEngineAsync("changed-with-remote-advance",game,remoteRoot,Guid.NewGuid(),"base");var repository=new CloudStateRepository(fixture.Database);var store=new FileImmutableCloudStore(remoteRoot,new SavePackageCodec());
        Assert.True((await fixture.Engine.PrepareForPlayAsync(game)).Success);Assert.True((await fixture.Engine.CompleteSessionAsync(game,fixture.SessionId)).Success);var baseState=(await store.ReadStateAsync(game))!;Assert.True((await fixture.Engine.PrepareForPlayAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(fixture.Active,"slot.sav"),"A-interrupted");var crashing=new ResilientCloudEngine(repository,new DurableCloudJournalStore(fixture.Paths),new StableSnapshotService(),new SavePackageCodec(),store,fixture.Paths,new AuditTrailService(fixture.Paths,fixture.Database),new ThrowAtFault(CloudFaultPoint.AfterPackage));Assert.False((await crashing.CompleteSessionAsync(game,fixture.SessionId)).Success);var oldOperation=Assert.Single(await repository.GetIncompleteOperationsAsync());await File.WriteAllTextAsync(Path.Combine(fixture.Active,"slot.sav"),"B-local-current");
        var otherRoot=Path.Combine(root,"remote-c-source");Directory.CreateDirectory(otherRoot);await File.WriteAllTextAsync(Path.Combine(otherRoot,"slot.sav"),"C-other-pc");var codec=new SavePackageCodec();var cOperation=Guid.NewGuid();var cPackage=await codec.CreateAsync(otherRoot,Path.Combine(root,cOperation.ToString("N")+".gshpack"),game,CloudIdentity.SaveSetId(game),Guid.NewGuid(),baseState.CurrentCommitId,cOperation);var cCommit=new RemoteCommit{CommitId=cPackage.CommitId,ParentCommitId=baseState.CurrentCommitId,PackageId=cPackage.PackageId,PackageHash=cPackage.PackageHash,ManifestHash=cPackage.ManifestHash,GameId=game,SaveSetId=CloudIdentity.SaveSetId(game),DeviceId=Guid.NewGuid(),OperationId=cOperation,FileCount=1,TotalBytes=new FileInfo(Path.Combine(otherRoot,"slot.sav")).Length,CreatedUtc=DateTimeOffset.UtcNow};await store.PutPackageAsync(cPackage);await store.PutCommitAsync(cCommit);await store.WriteStateAsync(new(){GameId=game,SaveSetId=CloudIdentity.SaveSetId(game),CurrentCommitId=cCommit.CommitId,CurrentPackageId=cPackage.PackageId,PreviousCommitId=baseState.CurrentCommitId,PreviousPackageId=baseState.CurrentPackageId,OperationId=cOperation,Sequence=baseState.Sequence+1,UpdatedUtc=DateTimeOffset.UtcNow});
        var recovered=await NewEngine(fixture.Paths,fixture.Database,store,new TransferCenterService()).RecoverAsync();Assert.Contains(recovered,value=>!value.Success&&value.State==CloudEngineState.Conflict);Assert.Equal(cCommit.CommitId,(await store.ReadStateAsync(game))!.CurrentCommitId);Assert.Equal(CloudOperationStage.Superseded,(await repository.GetOperationAsync(oldOperation.OperationId))!.Stage);var conflict=Assert.Single(await repository.GetOpenConflictsAsync(game));Assert.Empty(await repository.GetInterruptedSessionsAsync());Assert.Equal("B-local-current",await File.ReadAllTextAsync(Path.Combine(fixture.Active,"slot.sav")));
        for(var boot=2;boot<=3;boot++)
        {
            var bootCenter=new TransferCenterService();var repeated=await NewEngine(fixture.Paths,fixture.Database,store,bootCenter).RecoverAsync();Assert.Empty(repeated);Assert.Equal(CloudEngineState.Conflict,(await repository.GetSaveSetAsync(game,fixture.Paths.CurrentDeviceId))!.State);Assert.Equal(cCommit.CommitId,(await store.ReadStateAsync(game))!.CurrentCommitId);Assert.Equal(conflict.ConflictId,Assert.Single(await repository.GetOpenConflictsAsync(game)).ConflictId);Assert.Equal(CloudOperationStage.Superseded,(await repository.GetOperationAsync(oldOperation.OperationId))!.Stage);Assert.Empty(await repository.GetIncompleteOperationsAsync());Assert.Empty(await repository.GetInterruptedSessionsAsync());Assert.False(bootCenter.Current.HasBlockingWork);Assert.Empty(bootCenter.Current.Operations);
        }
    }

    [Fact]
    public async Task WatchdogMeasuresAbsenceOfProgressInsteadOfAbsoluteTransferDuration()
    {
        var game=Guid.NewGuid();var remoteRoot=Path.Combine(root,"progressing-watchdog");var fixture=await CreateEngineAsync("progressing-watchdog",game,remoteRoot,Guid.NewGuid(),"base");Assert.True((await fixture.Engine.PrepareForPlayAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(fixture.Active,"slot.sav"),"slow-but-progressing");var center=new TransferCenterService();var progressing=new ProgressingPackageStore(new FileImmutableCloudStore(remoteRoot,new SavePackageCodec()),center);var engine=new ResilientCloudEngine(new CloudStateRepository(fixture.Database),new DurableCloudJournalStore(fixture.Paths),new StableSnapshotService(),new SavePackageCodec(),progressing,fixture.Paths,new AuditTrailService(fixture.Paths,fixture.Database),transfers:center,watchdogTiming:new(TimeSpan.FromMilliseconds(120)));var result=await engine.CompleteSessionAsync(game,fixture.SessionId).WaitAsync(TimeSpan.FromSeconds(5));Assert.True(result.Success,result.Message);Assert.True(progressing.Elapsed>=TimeSpan.FromMilliseconds(200));Assert.False(center.Current.HasCriticalWork);var pending=Assert.Single(center.Current.Operations);Assert.Equal("Recuperación manual",pending.Operation);Assert.Equal(TransferStage.Queued,pending.Stage);Assert.True((await new CloudStateRepository(fixture.Database).GetSaveSetAsync(game,fixture.Paths.CurrentDeviceId))!.ManualRecoveryPending);
    }

    [Fact]
    public async Task CompletedLegacyPathMigrationWithIdenticalContentIsReconciledButDifferentContentRemainsConflict()
    {
        async Task<(EngineFixture Fixture,CloudStateRepository Repository,RemoteCloudState RemoteState,RemoteCommit LocalCommit)> CreateConflictAsync(string name,string localContent)
        {
            var game=Guid.NewGuid();var cloud=Path.Combine(root,name+"-drive");var fixture=await CreateEngineAsync(name,game,cloud,Guid.NewGuid(),"base");var repository=new CloudStateRepository(fixture.Database);
            Assert.True((await fixture.Engine.PrepareForPlayAsync(game)).Success);var initialSet=(await repository.GetSaveSetAsync(game,fixture.Paths.CurrentDeviceId))!;Assert.True((await fixture.Engine.CompleteSessionAsync(game,initialSet.ActiveSessionId!.Value)).Success);
            var remote=new FileImmutableCloudStore(cloud,new SavePackageCodec());var remoteState=(await remote.ReadStateAsync(game))!;var set=(await repository.GetSaveSetAsync(game,fixture.Paths.CurrentDeviceId))!;
            await File.WriteAllTextAsync(Path.Combine(fixture.Active,"slot.sav"),localContent);var operation=Guid.NewGuid();var codec=new SavePackageCodec();var package=await codec.CreateAsync(fixture.Active,Path.Combine(fixture.Paths.CloudPackageDirectory,operation.ToString("N")+".gshpack"),game,set.Id,fixture.Paths.CurrentDeviceId,null,operation);var local=new RemoteCommit{CommitId=package.CommitId,ParentCommitId=null,PackageId=package.PackageId,PackageHash=package.PackageHash,ManifestHash=package.ManifestHash,GameId=game,SaveSetId=set.Id,DeviceId=fixture.Paths.CurrentDeviceId,OperationId=operation,FileCount=1,TotalBytes=new FileInfo(Path.Combine(fixture.Active,"slot.sav")).Length,CreatedUtc=DateTimeOffset.UtcNow};await remote.PutPackageAsync(package);await remote.PutCommitAsync(local);
            set.State=CloudEngineState.Conflict;set.BaseCommitId=null;set.CurrentCommitId=local.CommitId;set.CurrentPackageId=local.PackageId;set.HasLocalChanges=true;set.ResilientActivationVerified=false;await repository.UpsertSaveSetAsync(set);await repository.UpsertConflictAsync(new(){GameId=game,SaveSetId=set.Id,BaseCommitId="initial",LocalCommitId=local.CommitId,RemoteCommitId=remoteState.CurrentCommitId!,RecoveryReason="Estado post-migración heredado"});
            return(fixture,repository,remoteState,local);
        }

        var identical=await CreateConflictAsync("post-migration-identical","base");var identicalConflict=Assert.Single(await identical.Repository.GetOpenConflictsAsync((await identical.Repository.GetSaveSetsAsync()).Single().GameId));var identicalReview=await identical.Fixture.Engine.ReviewConflictAsync(identicalConflict.ConflictId);Assert.NotNull(identicalReview);Assert.True(identicalReview!.PayloadsEqual,string.Join(", ",identicalReview.DifferentFiles));var repaired=await identical.Fixture.Engine.RepairSynchronizationAsync((await identical.Repository.GetSaveSetsAsync()).Single().GameId);Assert.True(repaired.Success,repaired.Message);var after=(await identical.Repository.GetSaveSetsAsync()).Single();Assert.Equal(CloudEngineState.Synced,after.State);Assert.Equal(identical.RemoteState.CurrentCommitId,after.CurrentCommitId);Assert.False(after.HasLocalChanges);Assert.Empty(await identical.Repository.GetOpenConflictsAsync(after.GameId));

        var divergent=await CreateConflictAsync("post-migration-divergent","changed");var blocked=await divergent.Fixture.Engine.RepairSynchronizationAsync((await divergent.Repository.GetSaveSetsAsync()).Single().GameId);Assert.False(blocked.Success);Assert.Equal(CloudEngineState.Conflict,blocked.State);Assert.Single(await divergent.Repository.GetOpenConflictsAsync((await divergent.Repository.GetSaveSetsAsync()).Single().GameId));
    }

    [Fact]
    public async Task RepairWaitsForAnExistingNonCriticalCloudLockInsteadOfReportingAlreadyRunning()
    {
        var game=Guid.NewGuid();var cloud=Path.Combine(root,"repair-waits-drive");var fixture=await CreateEngineAsync("repair-waits",game,cloud,Guid.NewGuid(),"base");
        Assert.True((await fixture.Engine.PrepareForPlayAsync(game)).Success);Assert.True((await fixture.Engine.CompleteSessionAsync(game,fixture.SessionId)).Success);
        Directory.CreateDirectory(fixture.Paths.CloudLockDirectory);var lockPath=Path.Combine(fixture.Paths.CloudLockDirectory,CloudIdentity.SaveSetId(game).ToString("N")+".lock");
        await using var held=new FileStream(lockPath,FileMode.Create,FileAccess.ReadWrite,FileShare.None);
        var repair=fixture.Engine.RepairSynchronizationAsync(game);await Task.Delay(300);Assert.False(repair.IsCompleted);
        await held.DisposeAsync();var result=await repair;
        Assert.True(result.Success,result.Message);Assert.DoesNotContain("Ya hay otra operación",result.Message,StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task LegacyMigrationWithWrappedRemotePayloadMultipleSyntheticConflictsAndClosedSessionIsReconciled()
    {
        var game=Guid.NewGuid();var cloud=Path.Combine(root,"wrapped-migration-drive");var fixture=await CreateEngineAsync("wrapped-migration",game,cloud,Guid.NewGuid(),"same-save");var repository=new CloudStateRepository(fixture.Database);var codec=new SavePackageCodec();var store=new FileImmutableCloudStore(cloud,codec);var set=(await repository.GetSaveSetAsync(game,fixture.Paths.CurrentDeviceId))!;
        var wrapper=Path.Combine(root,"Roaming",".1911","Red Dead Redemption 2");Directory.CreateDirectory(wrapper);await File.WriteAllTextAsync(Path.Combine(wrapper,"slot.sav"),"same-save");var remoteOperation=Guid.NewGuid();var remotePackage=await codec.CreateAsync(Path.GetDirectoryName(Path.GetDirectoryName(wrapper)!)!,Path.Combine(fixture.Paths.CloudPackageDirectory,"wrapped.gshpack"),game,set.Id,fixture.Paths.CurrentDeviceId,null,remoteOperation);var remoteCommit=new RemoteCommit{CommitId=remotePackage.CommitId,ParentCommitId=null,PackageId=remotePackage.PackageId,PackageHash=remotePackage.PackageHash,ManifestHash=remotePackage.ManifestHash,GameId=game,SaveSetId=set.Id,DeviceId=fixture.Paths.CurrentDeviceId,OperationId=remoteOperation,FileCount=1,TotalBytes=remotePackage.Size,CreatedUtc=DateTimeOffset.UtcNow};await store.PutPackageAsync(remotePackage);await store.PutCommitAsync(remoteCommit);await store.WriteStateAsync(new(){GameId=game,SaveSetId=set.Id,CurrentCommitId=remoteCommit.CommitId,CurrentPackageId=remoteCommit.PackageId,OperationId=remoteOperation,UpdatedUtc=DateTimeOffset.UtcNow});
        var localOperations=new List<Guid>();for(var index=0;index<2;index++){var operation=Guid.NewGuid();localOperations.Add(operation);var local=await codec.CreateAsync(fixture.Active,Path.Combine(fixture.Paths.CloudPackageDirectory,$"local-{index}.gshpack"),game,set.Id,fixture.Paths.CurrentDeviceId,null,operation);var commit=new RemoteCommit{CommitId=local.CommitId,ParentCommitId=null,PackageId=local.PackageId,PackageHash=local.PackageHash,ManifestHash=local.ManifestHash,GameId=game,SaveSetId=set.Id,DeviceId=fixture.Paths.CurrentDeviceId,OperationId=operation,FileCount=1,TotalBytes=local.Size,CreatedUtc=DateTimeOffset.UtcNow};await store.PutPackageAsync(local);await store.PutCommitAsync(commit);await repository.UpsertConflictAsync(new(){GameId=game,SaveSetId=set.Id,BaseCommitId="initial",LocalCommitId=commit.CommitId,RemoteCommitId=remoteCommit.CommitId});if(index==1){set.CurrentCommitId=commit.CommitId;set.CurrentPackageId=commit.PackageId;}}
        var closedSession=new CloudSessionJournal{GameId=game,SaveSetId=set.Id,DeviceId=fixture.Paths.CurrentDeviceId,State=CloudEngineState.Playing,EndedUtc=DateTimeOffset.UtcNow,WasInterrupted=false};await repository.UpsertSessionAsync(closedSession);set.ActiveSessionId=closedSession.SessionId;set.State=CloudEngineState.Conflict;set.HasLocalChanges=true;set.Sources[0].OriginalPath=wrapper;await repository.UpsertSaveSetAsync(set);
        var wrappedConflicts=await repository.GetOpenConflictsAsync(game);Assert.Equal(2,wrappedConflicts.Count);foreach(var wrappedConflict in wrappedConflicts){var wrappedReview=await fixture.Engine.ReviewConflictAsync(wrappedConflict.ConflictId);Assert.NotNull(wrappedReview);Assert.True(wrappedReview!.PayloadsEqual,string.Join(", ",wrappedReview.DifferentFiles));}var result=await fixture.Engine.RepairSynchronizationAsync(game);Assert.True(result.Success,result.Message);var repaired=(await repository.GetSaveSetAsync(game,fixture.Paths.CurrentDeviceId))!;Assert.Equal(CloudEngineState.Synced,repaired.State);Assert.Equal(remoteCommit.CommitId,repaired.CurrentCommitId);Assert.Empty(await repository.GetOpenConflictsAsync(game));Assert.DoesNotContain(await repository.GetInterruptedSessionsAsync(),value=>value.SessionId==closedSession.SessionId);Assert.Equal(2,(await store.ListCommitsAsync(game)).Count(value=>localOperations.Contains(value.OperationId)));
    }

    [Fact]
    public async Task ProtectedHistoryRestorationIsReversibleAcrossSeveralSelectionsAndRestart()
    {
        var game=Guid.NewGuid();var cloud=Path.Combine(root,"protected-history-cloud");var a=await CreateEngineAsync("history-a",game,cloud,Guid.NewGuid(),"first");
        Assert.True((await a.Engine.PrepareForPlayAsync(game)).Success);Assert.True((await a.Engine.CompleteSessionAsync(game,a.SessionId)).Success);
        var b=await CreateEngineAsync("history-b",game,cloud,Guid.NewGuid(),"second-local");Assert.True((await b.Engine.PrepareForPlayAsync(game)).Success);
        Assert.True((await b.Engine.CompleteSessionAsync(game,b.SessionId)).Success);
        var versions=await b.Engine.ListProtectedVersionsAsync(game);Assert.True(versions.Count>=2);
        var local=versions.Single(v=>v.DeviceId==b.Paths.CurrentDeviceId);var firstHash=local.PackageHash;
        var restored=await b.Engine.RestoreProtectedVersionAsync(game,local.Id);Assert.True(restored.Success,restored.Message);Assert.Equal("second-local",await File.ReadAllTextAsync(Path.Combine(b.Active,"slot.sav")));
        var restarted=NewEngine(b.Paths,b.Database,new FileImmutableCloudStore(cloud,new SavePackageCodec()));var retained=await restarted.ListProtectedVersionsAsync(game);Assert.Contains(retained,v=>v.Id==local.Id&&v.PackageHash==firstHash);
        var original=retained.First(v=>v.DeviceId!=b.Paths.CurrentDeviceId);Assert.True((await restarted.RestoreProtectedVersionAsync(game,original.Id)).Success);Assert.Equal("first",await File.ReadAllTextAsync(Path.Combine(b.Active,"slot.sav")));
        Assert.True((await restarted.RestoreProtectedVersionAsync(game,local.Id)).Success);Assert.Equal("second-local",await File.ReadAllTextAsync(Path.Combine(b.Active,"slot.sav")));
        Assert.All(retained,v=>Assert.True(File.Exists(v.BlobPath)));Assert.Equal(retained.Count,(await restarted.ListProtectedVersionsAsync(game)).Count);
    }

    [Theory]
    [InlineData("Alpha")]
    [InlineData("Beta")]
    [InlineData("Gamma")]
    public async Task ChoosingConflictVersionKeepsBothVerifiedBranchesAndCurrentSave(string name)
    {
        var game=Guid.NewGuid();var cloud=Path.Combine(root,"history-conflict-"+name);var f=await CreateEngineAsync("conflict-"+name,game,cloud,Guid.NewGuid(),"cloud-first");
        Assert.True((await f.Engine.PrepareForPlayAsync(game)).Success);Assert.True((await f.Engine.CompleteSessionAsync(game,f.SessionId)).Success);
        var repository=new CloudStateRepository(f.Database);var set=(await repository.GetSaveSetAsync(game,f.Paths.CurrentDeviceId))!;var store=new FileImmutableCloudStore(cloud,new SavePackageCodec());var prior=Assert.Single(await store.ListCommitsAsync(game));
        await File.WriteAllTextAsync(Path.Combine(f.Active,"slot.sav"),"local-second");var codec=new SavePackageCodec();var p=await codec.CreateAsync(f.Active,Path.Combine(root,name+".gshpack"),game,set.Id,f.Paths.CurrentDeviceId,prior.CommitId,Guid.NewGuid());await store.PutPackageAsync(p);
        var v=await codec.ValidateAsync(p.LocalPath);var local=new RemoteCommit{CommitId=p.CommitId,ParentCommitId=prior.CommitId,PackageId=p.PackageId,PackageHash=p.PackageHash,ManifestHash=p.ManifestHash,GameId=game,SaveSetId=set.Id,DeviceId=f.Paths.CurrentDeviceId,OperationId=p.OperationId,FileCount=v.Manifest.FileCount,TotalBytes=v.Manifest.TotalBytes,CreatedUtc=p.CreatedUtc};await store.PutCommitAsync(local);
        var conflict=new CloudConflict{GameId=game,SaveSetId=set.Id,BaseCommitId=prior.CommitId,LocalCommitId=local.CommitId,RemoteCommitId=prior.CommitId};await repository.UpsertConflictAsync(conflict);set.State=CloudEngineState.Conflict;set.HasLocalChanges=true;set.CurrentCommitId=local.CommitId;set.CurrentPackageId=local.PackageId;await repository.UpsertSaveSetAsync(set);
        Assert.False((await f.Engine.RestoreProtectedVersionAsync(game,"not-a-version")).Success);
        var result=await f.Engine.ResolveConflictAsync(conflict.ConflictId,prior.CommitId);Assert.True(result.Success,result.Message);Assert.Equal("cloud-first",await File.ReadAllTextAsync(Path.Combine(f.Active,"slot.sav")));
        var history=await f.Engine.ListProtectedVersionsAsync(game);Assert.Equal(2,history.Count);Assert.Contains(history,h=>h.ContentHash==StableSnapshotService.CalculateManifestContentHash(v.Manifest));
        Assert.NotNull(await repository.GetConflictAsync(conflict.ConflictId));Assert.All(history,h=>Assert.True(File.Exists(h.BlobPath)));
        var restore=await f.Engine.RestoreProtectedVersionAsync(game,history.Single(h=>h.ContentHash==StableSnapshotService.CalculateManifestContentHash(v.Manifest)).Id);Assert.True(restore.Success,restore.Message);Assert.Equal("local-second",await File.ReadAllTextAsync(Path.Combine(f.Active,"slot.sav")));Assert.Equal(2,(await f.Engine.ListProtectedVersionsAsync(game)).Count);
    }

    [Fact]
    public async Task ProtectedLaunchChecksRemoteBeforeRendererAndRetainsTwoPcHistory()
    {
        var game=Guid.NewGuid();var cloud=Path.Combine(root,"launch-history-cloud");
        var a=await CreateEngineAsync("launch-a",game,cloud,Guid.NewGuid(),"A1");
        Assert.True((await a.Engine.PrepareForPlayAsync(game)).Success);
        Assert.True((await a.Engine.CompleteSessionAsync(game,a.SessionId)).Success);
        var b=await CreateEngineAsync("launch-b",game,cloud,Guid.NewGuid(),"B0");
        Assert.True((await b.Engine.PrepareForPlayAsync(game)).Success);
        await File.WriteAllTextAsync(Path.Combine(b.Active,"slot.sav"),"B2");
        Assert.True((await b.Engine.CompleteSessionAsync(game,b.SessionId)).Success);
        var repository=new CloudStateRepository(a.Database);var store=new FileImmutableCloudStore(cloud,new SavePackageCodec());
        var set=(await repository.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!;
        await File.WriteAllTextAsync(Path.Combine(a.Active,"slot.sav"),"A2");
        var package=await new SavePackageCodec().CreateAsync(a.Active,Path.Combine(root,"A2.gshpack"),game,set.Id,a.Paths.CurrentDeviceId,set.BaseCommitId,Guid.NewGuid());
        await store.PutPackageAsync(package);
        await store.PutCommitAsync(new(){CommitId=package.CommitId,ParentCommitId=set.BaseCommitId,PackageId=package.PackageId,PackageHash=package.PackageHash,ManifestHash=package.ManifestHash,GameId=game,SaveSetId=set.Id,DeviceId=a.Paths.CurrentDeviceId,OperationId=package.OperationId,CreatedUtc=package.CreatedUtc});
        set.CurrentCommitId=package.CommitId;set.CurrentPackageId=package.PackageId;set.HasLocalChanges=true;await repository.UpsertSaveSetAsync(set);
        var games=new GameRepository(a.Database);var installations=new GameInstallationRepository(a.Database);
        await games.UpsertAsync(new(){Id=game,Name="Juego ficticio A/B"});
        await installations.UpsertAsync(new(){GameId=game,DeviceId=a.Paths.CurrentDeviceId,IsInstalled=true});
        var launcher=new HistoryLauncher();
        var coordinator=new ProtectedGameLaunchCoordinator(games,installations,launcher,repository,a.Engine,new HistoryGuard(),a.Paths);
        var blocked=await coordinator.LaunchAsync(game);
        Assert.False(blocked.Success);Assert.Equal(CloudEngineState.Conflict,blocked.Cloud.State);Assert.Equal(0,launcher.Calls);
        var conflict=Assert.Single(await repository.GetOpenConflictsAsync(game));
        var review=(await a.Engine.ReviewConflictAsync(conflict.ConflictId))!;
        Assert.True(review.Local.Verified);Assert.True(review.Remote.Verified);
        Assert.Equal(a.Paths.CurrentDeviceId,review.Local.DeviceId);Assert.Equal(b.Paths.CurrentDeviceId,review.Remote.DeviceId);
        // Cancel / restart leaves the choice unresolved and the renderer unstarted.
        var restarted=NewEngine(a.Paths,a.Database,store);
        Assert.False((await restarted.PrepareForPlayAsync(game)).Success);
        Assert.Equal("A2",await File.ReadAllTextAsync(Path.Combine(a.Active,"slot.sav")));
        Assert.True((await restarted.ResolveConflictAsync(conflict.ConflictId,review.Remote.CommitId)).Success);
        var history=await restarted.ListProtectedVersionsAsync(game);
        Assert.True(history.Count>=2);
        var resolved=new ProtectedGameLaunchCoordinator(games,installations,launcher,repository,restarted,new HistoryGuard(),a.Paths);
        Assert.True((await resolved.LaunchAsync(game)).Success);Assert.Equal(1,launcher.Calls);
        Assert.Equal("B2",await File.ReadAllTextAsync(Path.Combine(a.Active,"slot.sav")));
        var playing=(await repository.GetSaveSetAsync(game,a.Paths.CurrentDeviceId))!;
        Assert.True((await restarted.CompleteSessionAsync(game,playing.ActiveSessionId!.Value)).Success);
        var local=history.Single(v=>v.DeviceId==a.Paths.CurrentDeviceId&&v.PackageHash==package.PackageHash);
        Assert.True((await restarted.RestoreProtectedVersionAsync(game,local.Id)).Success);
        Assert.Equal("A2",await File.ReadAllTextAsync(Path.Combine(a.Active,"slot.sav")));
        Assert.True((await restarted.ListProtectedVersionsAsync(game)).Count>=history.Count);
    }

    [Theory]
    [InlineData("offline")]
    [InlineData("cancelled")]
    [InlineData("corrupt")]
    public async Task FailedHistoryRestoreNeverReplacesCurrentSave(string failure)
    {
        var game=Guid.NewGuid();var cloud=Path.Combine(root,"failed-history-cloud-"+failure);
        var f=await CreateEngineAsync("failed-history-"+failure,game,cloud,Guid.NewGuid(),"original");
        Assert.True((await f.Engine.PrepareForPlayAsync(game)).Success);
        Assert.True((await f.Engine.CompleteSessionAsync(game,f.SessionId)).Success);
        var set=(await new CloudStateRepository(f.Database).GetSaveSetAsync(game,f.Paths.CurrentDeviceId))!;
        var archived=await new ProtectedSaveHistoryStore(Path.Combine(f.Paths.Root,"ProtectedSaveHistory"),new SavePackageCodec()).PreserveCurrentAsync(set,f.Paths.CurrentDeviceId,f.Active,new StableSnapshotService());
        await File.WriteAllTextAsync(Path.Combine(f.Active,"slot.sav"),"actual preservada");
        var engine=NewEngine(f.Paths,f.Database,failure=="offline"?new OfflineCloudStore():new FileImmutableCloudStore(cloud,new SavePackageCodec()));
        if(failure=="corrupt")await File.WriteAllTextAsync(archived.BlobPath,"corrupted");
        using var cancellation=new CancellationTokenSource();if(failure=="cancelled")cancellation.Cancel();
        await Assert.ThrowsAnyAsync<Exception>(()=>engine.RestoreProtectedVersionAsync(game,archived.Id,cancellation.Token));
        Assert.Equal("actual preservada",await File.ReadAllTextAsync(Path.Combine(f.Active,"slot.sav")));
        Assert.True(File.Exists(archived.BlobPath));
    }

    private sealed class HistoryGuard:IFastPreLaunchSaveGuard
    {
        public Task<FastPreLaunchSaveGuardResult> CheckAndRepairAsync(Guid gameId,CancellationToken ct=default)=>Task.FromResult(new FastPreLaunchSaveGuardResult(true,"Fixture verificada"));
    }
    private sealed class HistoryLauncher:IGameLauncherService
    {
        public int Calls {get;private set;}
        public event EventHandler<GameSession>? SessionChanged {add{} remove{}}
        public GameSession? ActiveSession=>null;
        public Task<GameLaunchPreparation> PrepareAsync(Game game,GameInstallation installation,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task ConfirmAsync(GameInstallation installation,GameLaunchPreparation preparation,CancellationToken ct=default)=>Task.CompletedTask;
        public Task CancelAsync(Game game,CancellationToken ct=default)=>Task.CompletedTask;
        public Task<GameLaunchResult> LaunchAsync(Game game,GameInstallation installation,CancellationToken ct=default){Calls++;return Task.FromResult(new GameLaunchResult(true,GameLaunchErrorCode.None,"Renderer ficticio",null,null,null,null,[]));}
        public Task<IReadOnlyList<GameSession>> RecoverAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameSession>>([]);
        public Task PrepareForShutdownAsync(CancellationToken ct=default)=>Task.CompletedTask;
    }

    private async Task<EngineFixture> CreateEngineAsync(string name, Guid game, string cloud, Guid device, string content)
    {
        var paths = new AppPaths(false, Path.Combine(root, name), deviceIdOverride: device);
        var database = new SqliteDatabase(paths);
        await database.InitializeAsync();
        var active = Path.Combine(paths.CloudGamesDirectory, game.ToString("N"), "ActiveSave");
        Directory.CreateDirectory(active);
        await File.WriteAllTextAsync(Path.Combine(active, "slot.sav"), content);
        var saveSet = new GameSaveSet
        {
            Id = CloudIdentity.SaveSetId(game),
            GameId = game,
            DeviceId = device,
            State = CloudEngineState.LocalReady,
            HasValidLocalCopy = true,
            Sources = [new SaveSource { SaveSetId = CloudIdentity.SaveSetId(game), ActivePath = active, OriginalPath = active, JunctionRequired = false, Verified = true }]
        };
        await new CloudStateRepository(database).UpsertSaveSetAsync(saveSet);
        var engine = NewEngine(paths, database, new FileImmutableCloudStore(cloud, new SavePackageCodec()));
        return new(paths, database, engine, active);
    }

    private static Task ExpireLeaseAsync(string cloud,Guid game)=>new FileImmutableCloudStore(cloud,new SavePackageCodec()).WriteLeaseAsync(new(){GameId=game,SaveSetId=CloudIdentity.SaveSetId(game),DeviceId=Guid.NewGuid(),State="Offline",StartedUtc=DateTimeOffset.UtcNow.AddHours(-1),ExpiresUtc=DateTimeOffset.UtcNow.AddMinutes(-1)});

    private static ResilientCloudEngine NewEngine(AppPaths paths, SqliteDatabase database, IImmutableCloudStore cloud,TransferCenterService? transfers=null)
    {
        return new(new CloudStateRepository(database), new DurableCloudJournalStore(paths), new StableSnapshotService(), new SavePackageCodec(), cloud, paths, new AuditTrailService(paths, database),transfers:transfers);
    }

    private static RemoteCommit Commit(string id, string? parent, Guid game, Guid saveSet) => new()
    {
        CommitId = id,
        ParentCommitId = parent,
        PackageId = "package-" + id,
        GameId = game,
        SaveSetId = saveSet,
        DeviceId = Guid.NewGuid(),
        OperationId = Guid.NewGuid(),
        CreatedUtc = DateTimeOffset.UtcNow
    };

    private sealed record EngineFixture(AppPaths Paths, SqliteDatabase Database, ResilientCloudEngine Engine, string Active)
    {
        public Guid SessionId => new CloudStateRepository(Database).GetSaveSetsAsync().GetAwaiter().GetResult().Single().ActiveSessionId!.Value;
    }

    private sealed class OfflineCloudStore : IImmutableCloudStore
    {
        private static Task<T> Offline<T>() => Task.FromException<T>(new HttpRequestException("offline"));
        public Task<RemoteCloudState?> ReadStateAsync(Guid gameId, CancellationToken ct = default) => Offline<RemoteCloudState?>();
        public Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid gameId, CancellationToken ct = default) => Offline<IReadOnlyList<RemoteCommit>>();
        public Task PutPackageAsync(SavePackageRecord package, CancellationToken ct = default) => Offline<bool>();
        public Task<Stream> OpenPackageAsync(Guid gameId, string packageId, CancellationToken ct = default) => Offline<Stream>();
        public Task PutCommitAsync(RemoteCommit commit, CancellationToken ct = default) => Offline<bool>();
        public Task WriteStateAsync(RemoteCloudState state, CancellationToken ct = default) => Offline<bool>();
        public Task<SessionLease?> ReadLeaseAsync(Guid gameId, CancellationToken ct = default) => Offline<SessionLease?>();
        public Task WriteLeaseAsync(SessionLease lease, CancellationToken ct = default) => Offline<bool>();
        public Task<IReadOnlyList<string>> CollectGarbageAsync(Guid gameId, IReadOnlySet<string> retainedPackageIds, DateTimeOffset olderThan, CancellationToken ct = default) => Offline<IReadOnlyList<string>>();
    }

    private sealed class LaggingCurrentCommitListStore(IImmutableCloudStore inner):IImmutableCloudStore
    {
        public Task<RemoteCloudState?> ReadStateAsync(Guid gameId,CancellationToken ct=default)=>inner.ReadStateAsync(gameId,ct);
        public async Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid gameId,CancellationToken ct=default){var state=await inner.ReadStateAsync(gameId,ct);return (await inner.ListCommitsAsync(gameId,ct)).Where(value=>value.CommitId!=state?.CurrentCommitId).ToArray();}
        public Task PutPackageAsync(SavePackageRecord package,CancellationToken ct=default)=>inner.PutPackageAsync(package,ct);public Task<Stream> OpenPackageAsync(Guid gameId,string packageId,CancellationToken ct=default)=>inner.OpenPackageAsync(gameId,packageId,ct);public Task PutCommitAsync(RemoteCommit commit,CancellationToken ct=default)=>inner.PutCommitAsync(commit,ct);public Task WriteStateAsync(RemoteCloudState state,CancellationToken ct=default)=>inner.WriteStateAsync(state,ct);public Task<SessionLease?> ReadLeaseAsync(Guid gameId,CancellationToken ct=default)=>inner.ReadLeaseAsync(gameId,ct);public Task WriteLeaseAsync(SessionLease lease,CancellationToken ct=default)=>inner.WriteLeaseAsync(lease,ct);public Task<IReadOnlyList<string>> CollectGarbageAsync(Guid gameId,IReadOnlySet<string> retainedPackageIds,DateTimeOffset olderThan,CancellationToken ct=default)=>inner.CollectGarbageAsync(gameId,retainedPackageIds,olderThan,ct);
    }

    private sealed class HangingPackageStore(IImmutableCloudStore inner):IImmutableCloudStore
    {
        public TaskCompletionSource UploadStarted {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<RemoteCloudState?> ReadStateAsync(Guid gameId,CancellationToken ct=default)=>inner.ReadStateAsync(gameId,ct);public Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid gameId,CancellationToken ct=default)=>inner.ListCommitsAsync(gameId,ct);
        public async Task PutPackageAsync(SavePackageRecord package,CancellationToken ct=default){UploadStarted.TrySetResult();await Task.Delay(Timeout.InfiniteTimeSpan,ct);}
        public Task<Stream> OpenPackageAsync(Guid gameId,string packageId,CancellationToken ct=default)=>inner.OpenPackageAsync(gameId,packageId,ct);public Task PutCommitAsync(RemoteCommit commit,CancellationToken ct=default)=>inner.PutCommitAsync(commit,ct);public Task WriteStateAsync(RemoteCloudState state,CancellationToken ct=default)=>inner.WriteStateAsync(state,ct);public Task<SessionLease?> ReadLeaseAsync(Guid gameId,CancellationToken ct=default)=>inner.ReadLeaseAsync(gameId,ct);public Task WriteLeaseAsync(SessionLease lease,CancellationToken ct=default)=>inner.WriteLeaseAsync(lease,ct);public Task<IReadOnlyList<string>> CollectGarbageAsync(Guid gameId,IReadOnlySet<string> retainedPackageIds,DateTimeOffset olderThan,CancellationToken ct=default)=>inner.CollectGarbageAsync(gameId,retainedPackageIds,olderThan,ct);
    }

    private sealed class ProgressingPackageStore(IImmutableCloudStore inner,TransferCenterService transfers):IImmutableCloudStore
    {
        public TimeSpan Elapsed{get;private set;}
        public Task<RemoteCloudState?> ReadStateAsync(Guid gameId,CancellationToken ct=default)=>inner.ReadStateAsync(gameId,ct);public Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid gameId,CancellationToken ct=default)=>inner.ListCommitsAsync(gameId,ct);
        public async Task PutPackageAsync(SavePackageRecord package,CancellationToken ct=default){var timer=Stopwatch.StartNew();for(var index=1;index<=5;index++){await Task.Delay(55,ct);transfers.Report(package.OperationId,TransferStage.Uploading,index,5);}await inner.PutPackageAsync(package,ct);timer.Stop();Elapsed=timer.Elapsed;}
        public Task<Stream> OpenPackageAsync(Guid gameId,string packageId,CancellationToken ct=default)=>inner.OpenPackageAsync(gameId,packageId,ct);public Task PutCommitAsync(RemoteCommit commit,CancellationToken ct=default)=>inner.PutCommitAsync(commit,ct);public Task WriteStateAsync(RemoteCloudState state,CancellationToken ct=default)=>inner.WriteStateAsync(state,ct);public Task<SessionLease?> ReadLeaseAsync(Guid gameId,CancellationToken ct=default)=>inner.ReadLeaseAsync(gameId,ct);public Task WriteLeaseAsync(SessionLease lease,CancellationToken ct=default)=>inner.WriteLeaseAsync(lease,ct);public Task<IReadOnlyList<string>> CollectGarbageAsync(Guid gameId,IReadOnlySet<string> retainedPackageIds,DateTimeOffset olderThan,CancellationToken ct=default)=>inner.CollectGarbageAsync(gameId,retainedPackageIds,olderThan,ct);
    }

    private sealed class GatedPackageStore(IImmutableCloudStore inner):IImmutableCloudStore
    {
        public Task PublishManualRecoveryAsync(ManualRecoverySnapshot snapshot,CancellationToken ct=default)=>inner.PublishManualRecoveryAsync(snapshot,ct);
        public Task<bool> IsManualRecoveryCurrentAsync(Guid gameId,string currentPackageId,string? previousPackageId,string? portablePath=null,CancellationToken ct=default)=>inner.IsManualRecoveryCurrentAsync(gameId,currentPackageId,previousPackageId,portablePath,ct);
        public TaskCompletionSource UploadStarted {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);public TaskCompletionSource Release {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<RemoteCloudState?> ReadStateAsync(Guid gameId,CancellationToken ct=default)=>inner.ReadStateAsync(gameId,ct);public Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid gameId,CancellationToken ct=default)=>inner.ListCommitsAsync(gameId,ct);
        public async Task PutPackageAsync(SavePackageRecord package,CancellationToken ct=default){UploadStarted.TrySetResult();await Release.Task.WaitAsync(ct);await inner.PutPackageAsync(package,ct);}
        public Task<Stream> OpenPackageAsync(Guid gameId,string packageId,CancellationToken ct=default)=>inner.OpenPackageAsync(gameId,packageId,ct);public Task PutCommitAsync(RemoteCommit commit,CancellationToken ct=default)=>inner.PutCommitAsync(commit,ct);public Task WriteStateAsync(RemoteCloudState state,CancellationToken ct=default)=>inner.WriteStateAsync(state,ct);public Task<SessionLease?> ReadLeaseAsync(Guid gameId,CancellationToken ct=default)=>inner.ReadLeaseAsync(gameId,ct);public Task WriteLeaseAsync(SessionLease lease,CancellationToken ct=default)=>inner.WriteLeaseAsync(lease,ct);public Task<IReadOnlyList<string>> CollectGarbageAsync(Guid gameId,IReadOnlySet<string> retainedPackageIds,DateTimeOffset olderThan,CancellationToken ct=default)=>inner.CollectGarbageAsync(gameId,retainedPackageIds,olderThan,ct);
    }

    private sealed class ThrowAtFault(CloudFaultPoint target) : ICloudFaultInjector
    {
        private bool thrown;
        public Task HitAsync(CloudFaultPoint point, Guid operationId, CancellationToken ct = default)
        {
            if (!thrown && point == target) { thrown = true; throw new IOException("Cierre forzado simulado en " + point); }
            return Task.CompletedTask;
        }
    }
}
