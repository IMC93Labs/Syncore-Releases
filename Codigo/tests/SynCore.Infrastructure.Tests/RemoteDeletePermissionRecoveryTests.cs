using System.Net;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class RemoteDeletePermissionRecoveryTests
{
    [Fact]
    public async Task FullAuthorizationDeletesOnlyTheSelectedGameAndUsesStrongCatalogCas()
    {
        var f = new Fixture();
        var result = await f.Service().DeleteAsync(f.Game);

        Assert.True(result.Success, result.Message);
        Assert.Equal([Fixture.GameFolder], f.Drive.Deletes);
        Assert.False(f.Drive.Items.ContainsKey(Fixture.GameFolder));
        Assert.False(f.Drive.Items.ContainsKey(Fixture.Save));
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, f.LocalSave);
        Assert.False(f.Drive.Items[Fixture.OtherFolder].Trashed);
        Assert.Equal(new byte[] { 9, 8, 7 }, f.Drive.Contents[Fixture.OtherSave]);
        var catalog = f.ReadCatalog();
        Assert.Equal(f.OtherGame, Assert.Single(catalog.Games).GameId);
        Assert.True(Assert.Single(catalog.DeletedGames!).Value > DateTimeOffset.MinValue);
        Assert.Contains(f.Game, catalog.DeletedGames!.Keys);
        Assert.Equal(1, f.Drive.ConditionalWrites);
        Assert.Equal(0, f.Drive.LegacyWrites);
        var etag = f.Drive.Events.IndexOf("etag:" + Fixture.Catalog);
        var metadata = f.Drive.Events.FindIndex(etag + 1, value => value == "get:" + Fixture.Catalog);
        var content = f.Drive.Events.IndexOf("download:" + Fixture.Catalog);
        var write = f.Drive.Events.IndexOf("cas-write:" + Fixture.Catalog);
        Assert.True(etag >= 0 && metadata > etag && content > metadata && write > content);
    }

    [Theory]
    [InlineData("appNotAuthorizedToChild")]
    [InlineData("childAccess")]
    public async Task LimitedAuthorizationExplainsTheExplicitUpgradeWithoutAnyFallbackMutation(string reason)
    {
        var f = new Fixture();
        f.UseLimitedAuthorization(reason);
        var catalog = f.Drive.Contents[Fixture.Catalog].ToArray();

        var result = await f.Service().DeleteAsync(f.Game);

        Assert.False(result.Success);
        Assert.Contains("Ajustes", result.Message);
        Assert.Contains("pendiente", result.Message);
        Assert.Contains("copias locales", result.Message);
        Assert.Equal([Fixture.GameFolder], f.Drive.Deletes);
        Assert.Equal(0, f.Drive.ConditionalWrites);
        Assert.Equal(0, f.Drive.LegacyWrites);
        Assert.Equal(catalog, f.Drive.Contents[Fixture.Catalog]);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, f.Drive.Contents[Fixture.Save]);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, f.LocalSave);
        Assert.Equal(2, f.ReadCatalog().Games.Count);
    }

    [Theory]
    [InlineData("identity")]
    [InlineData("parent")]
    [InlineData("mime")]
    [InlineData("id")]
    public async Task FreshTargetReadRejectsChangedIdentityOrLocationBeforeDeletion(string change)
    {
        var f = new Fixture();
        f.Drive.BeforeSecondGameGet = () => f.Drive.Mutate(Fixture.GameFolder, item => change switch
        {
            "identity" => item with { AppProperties = Props("game", f.OtherGame) },
            "parent" => item with { Parents = ["outside-synCore"] },
            "mime" => item with { MimeType = "application/octet-stream" },
            _ => item with { Id = "substituted-id" }
        });

        Assert.False((await f.Service().DeleteAsync(f.Game)).Success);
        Assert.Empty(f.Drive.Deletes);
        Assert.Equal(0, f.Drive.ConditionalWrites);
    }

    [Fact]
    public async Task VisibleForeignChildBlocksEvenTheFirstDelete()
    {
        var f = new Fixture();
        f.Drive.Mutate(Fixture.Save, item => item with { AppProperties = Props("save", f.OtherGame) });

        Assert.False((await f.Service().DeleteAsync(f.Game)).Success);
        Assert.Empty(f.Drive.Deletes);
    }

    [Fact]
    public async Task GlobalContainerWithGameIdentityCannotBecomeADeletionTarget()
    {
        var f = new Fixture();
        f.Drive.Mutate(Fixture.Games, item => item with { AppProperties = Props("games", f.Game) });

        Assert.False((await f.Service().DeleteAsync(f.Game)).Success);
        Assert.Empty(f.Drive.Deletes);
    }

    [Fact]
    public async Task CancellationIsPropagatedWithoutCatalogMutation()
    {
        var f = new Fixture();
        f.Drive.OnDelete = () => throw new OperationCanceledException();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Service().DeleteAsync(f.Game));
        Assert.Equal(0, f.Drive.ConditionalWrites);
        Assert.Equal(2, f.ReadCatalog().Games.Count);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, f.Drive.Contents[Fixture.Save]);
    }

    [Fact]
    public async Task RepeatingACompletedDeleteIsIdempotent()
    {
        var f = new Fixture();
        Assert.True((await f.Service().DeleteAsync(f.Game)).Success);

        var result = await f.Service().DeleteAsync(f.Game);

        Assert.True(result.Success, result.Message);
        Assert.Single(f.Drive.Deletes);
        Assert.Equal(1, f.Drive.ConditionalWrites);
        Assert.Equal(f.OtherGame, Assert.Single(f.ReadCatalog().Games).GameId);
    }

    [Fact]
    public async Task AppliedDeleteWithLostResponseConvergesInANewServiceWithoutTouchingOtherGames()
    {
        var f = new Fixture();
        f.Drive.LoseDeleteResponse = true;

        var interrupted = await f.Service().DeleteAsync(f.Game);

        Assert.False(interrupted.Success);
        Assert.False(f.Drive.Items.ContainsKey(Fixture.GameFolder));
        Assert.Equal(2, f.ReadCatalog().Games.Count);
        Assert.Equal(0, f.Drive.ConditionalWrites);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, f.LocalSave);
        Assert.Equal(new byte[] { 9, 8, 7 }, f.Drive.Contents[Fixture.OtherSave]);

        var recovered = await f.Service().DeleteAsync(f.Game);

        Assert.True(recovered.Success, recovered.Message);
        Assert.Single(f.Drive.Deletes);
        Assert.Equal(1, f.Drive.ConditionalWrites);
        Assert.Equal(f.OtherGame, Assert.Single(f.ReadCatalog().Games).GameId);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, f.LocalSave);
        Assert.Equal(new byte[] { 9, 8, 7 }, f.Drive.Contents[Fixture.OtherSave]);
    }

    [Fact]
    public async Task AppliedCatalogCasWithLostResponseConvergesWithoutASecondMutation()
    {
        var f = new Fixture();
        f.Drive.LoseCatalogWriteResponse = true;

        var interrupted = await f.Service().DeleteAsync(f.Game);

        Assert.False(interrupted.Success);
        Assert.False(f.Drive.Items.ContainsKey(Fixture.GameFolder));
        Assert.Equal(f.OtherGame, Assert.Single(f.ReadCatalog().Games).GameId);
        Assert.Equal(1, f.Drive.ConditionalWrites);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, f.LocalSave);
        Assert.Equal(new byte[] { 9, 8, 7 }, f.Drive.Contents[Fixture.OtherSave]);

        var recovered = await f.Service().DeleteAsync(f.Game);

        Assert.True(recovered.Success, recovered.Message);
        Assert.Single(f.Drive.Deletes);
        Assert.Equal(1, f.Drive.ConditionalWrites);
        Assert.Equal(f.OtherGame, Assert.Single(f.ReadCatalog().Games).GameId);
    }

    [Fact]
    public async Task ConcurrentCatalogAdditionIsPreservedAndRetryFinishesWithoutAnotherDelete()
    {
        var f = new Fixture();
        var addedGame = Guid.NewGuid();
        f.Drive.AfterCatalogDownload = () =>
        {
            var concurrent = f.ReadCatalog();
            concurrent.Games.Add(new() { GameId = addedGame, Name = "Added by second PC", Description = "Preserve me" });
            f.Drive.ReplaceContent(Fixture.Catalog, JsonSerializer.SerializeToUtf8Bytes(concurrent));
        };

        Assert.False((await f.Service().DeleteAsync(f.Game)).Success);
        Assert.Contains(f.ReadCatalog().Games, item => item.GameId == addedGame);
        Assert.Equal(0, f.Drive.ConditionalWrites);
        Assert.Equal(0, f.Drive.LegacyWrites);

        var result = await f.Service().DeleteAsync(f.Game);

        Assert.True(result.Success, result.Message);
        Assert.Single(f.Drive.Deletes);
        Assert.Equal(1, f.Drive.ConditionalWrites);
        Assert.DoesNotContain(f.ReadCatalog().Games, item => item.GameId == f.Game);
        Assert.Contains(f.ReadCatalog().Games, item => item.GameId == f.OtherGame);
        Assert.Equal("Preserve me", Assert.Single(f.ReadCatalog().Games, item => item.GameId == addedGame).Description);
    }

    [Theory]
    [InlineData("id")]
    [InlineData("parent")]
    [InlineData("trashed")]
    [InlineData("mime")]
    [InlineData("type")]
    public async Task ChangedCatalogScopeBeforeRevisionReadIsNeverWritten(string change)
    {
        var f = new Fixture();
        var catalogBytes = f.Drive.Contents[Fixture.Catalog].ToArray();
        f.Drive.BeforeCatalogEtag = () => f.Drive.Mutate(Fixture.Catalog, item => change switch
        {
            "id" => item with { Id = "substituted-catalog" },
            "parent" => item with { Parents = ["outside-synCore"] },
            "trashed" => item with { Trashed = true },
            "mime" => item with { MimeType = "application/octet-stream" },
            _ => item with { AppProperties = Props("foreign-catalog") }
        });

        Assert.False((await f.Service().DeleteAsync(f.Game)).Success);
        Assert.False(f.Drive.Items.ContainsKey(Fixture.GameFolder));
        Assert.Equal(0, f.Drive.ConditionalWrites);
        Assert.Equal(0, f.Drive.LegacyWrites);
        Assert.Equal(catalogBytes, f.Drive.Contents[Fixture.Catalog]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("W/\"weak-catalog\"")]
    public async Task MissingOrWeakCatalogRevisionKeepsTheCatalogUnchanged(string? etag)
    {
        var f = new Fixture();
        f.Drive.OverrideCatalogEtag = true;
        f.Drive.CatalogEtagOverride = etag;

        Assert.False((await f.Service().DeleteAsync(f.Game)).Success);
        Assert.False(f.Drive.Items.ContainsKey(Fixture.GameFolder));
        Assert.Equal(0, f.Drive.ConditionalWrites);
        Assert.Equal(0, f.Drive.LegacyWrites);
        Assert.Equal(2, f.ReadCatalog().Games.Count);
    }

    private static Dictionary<string, string> Props(string type, Guid? game = null)
    {
        var result = new Dictionary<string, string> { ["gshType"] = type };
        if (game.HasValue) result["gshGame"] = game.Value.ToString("N");
        return result;
    }

    private sealed class Fixture
    {
        public const string Root = "synCore-root", Games = "synCore-games", GameFolder = "own-game", Save = "own-save",
            OtherFolder = "other-game", OtherSave = "other-save", Catalog = "library-catalog";
        public byte[] LocalSave { get; } = [1, 2, 3, 4];
        public Guid Game { get; } = Guid.NewGuid();
        public Guid OtherGame { get; } = Guid.NewGuid();
        public DriveState Drive { get; } = new();
        private readonly MemoryCredentialStore credentials = new();

        public Fixture()
        {
            var rootProps = Props("root");
            rootProps["gshApp"] = LegacyGameSyncHubCompatibility.DriveAppMarker;
            rootProps["gshAccount"] = GoogleDriveRemoteLocator.AccountNamespace("fixture-account");
            Drive.Add(Root, "SynCore Server", DriveState.FolderMime, "drive-root", rootProps, []);
            Drive.Add(Games, "Juegos", DriveState.FolderMime, Root, Props("games"), []);
            Drive.Add(GameFolder, "Own fixture", DriveState.FolderMime, Games, Props("game", Game), []);
            Drive.Add(Save, "slot.sav", "application/octet-stream", GameFolder, Props("save", Game), [1, 2, 3, 4]);
            Drive.Add(OtherFolder, "Other fixture", DriveState.FolderMime, Games, Props("game", OtherGame), []);
            Drive.Add(OtherSave, "other.sav", "application/octet-stream", OtherFolder, Props("save", OtherGame), [9, 8, 7]);
            Drive.Add("system", "Sistema", DriveState.FolderMime, Root, Props("system"), []);
            Drive.Add(Catalog, "catalog.json", "application/json", "system", Props("library-catalog"),
                JsonSerializer.SerializeToUtf8Bytes(new RemoteLibraryCatalog
                {
                    OperationId = Guid.NewGuid(), Revision = 1,
                    Games = [new() { GameId = Game, Name = "Own fixture" }, new() { GameId = OtherGame, Name = "Other fixture" }]
                }));
            credentials.Credential = new() { ClientId = "fixture", RefreshToken = "fixture", AccountId = "fixture-account", RootFolderId = Root, Scopes = [GoogleOAuthService.DriveScope] };
        }

        public void UseLimitedAuthorization(string reason)
        {
            Drive.DeleteAllowed = false;
            Drive.DeleteReason = reason;
            credentials.Credential!.Scopes = [GoogleOAuthService.DriveFileScope];
        }

        public RemoteLibraryCatalog ReadCatalog() => JsonSerializer.Deserialize<RemoteLibraryCatalog>(Drive.Contents[Fixture.Catalog])!;
        public GoogleDriveRemoteGameDeletionService Service(IGoogleDriveApi? api = null) =>
            new(api ?? new ConditionalDriveApi(Drive), credentials, lifecycle: new RemoteLifecycleCoordinator());
    }

    private sealed class DriveState
    {
        public const string FolderMime = "application/vnd.google-apps.folder";
        public Dictionary<string, GoogleDriveItem> Items { get; } = [];
        public Dictionary<string, byte[]> Contents { get; } = [];
        public Dictionary<string, int> Versions { get; } = [];
        public List<string> Deletes { get; } = [];
        public List<string> Events { get; } = [];
        public HttpStatusCode DeleteStatus = HttpStatusCode.Forbidden;
        public string DeleteReason = "appNotAuthorizedToChild";
        public bool OverrideCatalogEtag;
        public string? CatalogEtagOverride;
        public bool DeleteAllowed = true;
        public bool LoseDeleteResponse, LoseCatalogWriteResponse;
        public int GameReadCount;
        public Action? BeforeSecondGameGet;
        public Action? OnDelete;
        public Action? AfterCatalogDownload;
        public Action? BeforeCatalogEtag;
        public int ConditionalWrites, LegacyWrites;

        public void Add(string id, string name, string mime, string parent, IReadOnlyDictionary<string, string> properties, byte[] bytes)
        {
            Items[id] = new(id, name, mime, [parent], new Dictionary<string, string>(properties), false,
                mime == FolderMime ? null : bytes.Length, null, null, 1);
            Contents[id] = bytes.ToArray();
            Versions[id] = 1;
        }

        public string Etag(string id) => "\"revision-" + Versions[id] + "\"";
        public void Mutate(string id, Func<GoogleDriveItem, GoogleDriveItem> change)
        {
            Items[id] = change(Items[id]) with { Version = ++Versions[id] };
        }
        public void ReplaceContent(string id, byte[] bytes)
        {
            Contents[id] = bytes.ToArray();
            Mutate(id, item => item with { Size = bytes.Length });
        }
        public GoogleDriveApiException Failure(HttpStatusCode status, string reason) =>
            new(status == HttpStatusCode.PreconditionFailed ? SaveSyncErrorCode.GenerationMismatch : SaveSyncErrorCode.AccessDenied, "Fixture Drive rejection", status) { Reason = reason };
    }

    private class DriveApi(DriveState state) : IGoogleDriveApi
    {
        protected readonly DriveState State = state;
        public Task<GoogleDriveIdentity> GetIdentityAsync(CancellationToken ct = default) => Task.FromResult(new GoogleDriveIdentity("fixture-account", "Fixture"));
        public Task<GoogleDriveItem?> GetAsync(string fileId, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            State.Events.Add("get:" + fileId);
            if (fileId == Fixture.GameFolder && ++State.GameReadCount == 2) State.BeforeSecondGameGet?.Invoke();
            return Task.FromResult(State.Items.GetValueOrDefault(fileId));
        }
        public Task<IReadOnlyList<GoogleDriveItem>> ListAsync(string? parentId, IReadOnlyDictionary<string, string> appProperties, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<GoogleDriveItem>>(State.Items.Values.Where(item => !item.Trashed &&
                (parentId is null || item.Parents.Contains(parentId)) && appProperties.All(pair => item.AppProperties.GetValueOrDefault(pair.Key) == pair.Value)).ToArray());
        }
        public Task<byte[]> DownloadAsync(string fileId, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            State.Events.Add("download:" + fileId);
            var bytes = State.Contents[fileId].ToArray();
            if (fileId == Fixture.Catalog && State.AfterCatalogDownload is { } concurrent)
            {
                State.AfterCatalogDownload = null;
                concurrent();
            }
            return Task.FromResult(bytes);
        }
        public Task DeleteAsync(string fileId, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            State.Deletes.Add(fileId);
            var onDelete = State.OnDelete;
            State.OnDelete = null;
            onDelete?.Invoke();
            if (!State.DeleteAllowed) throw State.Failure(State.DeleteStatus, State.DeleteReason);
            if (fileId != Fixture.GameFolder) throw new InvalidOperationException("Fixture refuses deletion outside the selected game subtree");
            var selected = new HashSet<string>(StringComparer.Ordinal) { fileId };
            while (true)
            {
                var children = State.Items.Values.Where(item => !selected.Contains(item.Id) && item.Parents.Any(selected.Contains)).Select(item => item.Id).ToArray();
                if (children.Length == 0) break;
                selected.UnionWith(children);
            }
            foreach (var id in selected) { State.Items.Remove(id); State.Contents.Remove(id); State.Versions.Remove(id); }
            if (State.LoseDeleteResponse) { State.LoseDeleteResponse = false; throw new HttpRequestException("Synthetic response lost after DELETE committed"); }
            return Task.CompletedTask;
        }
        public Task<GoogleDriveItem> UpdateContentAsync(string fileId, ReadOnlyMemory<byte> content, string mimeType, string? expectedEtag, CancellationToken ct = default)
        {
            State.LegacyWrites++;
            if (expectedEtag is not null && expectedEtag != State.Etag(fileId)) throw State.Failure(HttpStatusCode.PreconditionFailed, "conditionNotMet");
            State.ReplaceContent(fileId, content.ToArray());
            return Task.FromResult(State.Items[fileId]);
        }
        public Task<GoogleDriveItem> UpdateMetadataAsync(string fileId, IReadOnlyDictionary<string, string> appProperties, CancellationToken ct = default)
        {
            State.LegacyWrites++;
            State.Mutate(fileId, item => item with { AppProperties = new Dictionary<string, string>(appProperties) });
            return Task.FromResult(State.Items[fileId]);
        }
        public Task<GoogleDriveItem> CreateFolderAsync(string parentId, string name, IReadOnlyDictionary<string, string> appProperties, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GoogleDriveItem> UploadAsync(GoogleDriveUploadRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GoogleDriveItem> MoveAsync(string fileId, string newParentId, string newName, IReadOnlyDictionary<string, string> appProperties, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class ConditionalDriveApi(DriveState state) : DriveApi(state), IGoogleDriveCasApi
    {
        public Task<string> ReadETagAsync(string fileId, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            State.Events.Add("etag:" + fileId);
            if (fileId == Fixture.Catalog)
            {
                var beforeRead = State.BeforeCatalogEtag;
                State.BeforeCatalogEtag = null;
                beforeRead?.Invoke();
                if (State.OverrideCatalogEtag) return Task.FromResult(State.CatalogEtagOverride!);
            }
            return Task.FromResult(State.Etag(fileId));
        }
        public Task WriteConditionalAsync(string fileId, byte[] content, IReadOnlyDictionary<string, string> properties, string etag, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (etag != State.Etag(fileId)) throw State.Failure(HttpStatusCode.PreconditionFailed, "conditionNotMet");
            State.Events.Add("cas-write:" + fileId);
            State.ConditionalWrites++;
            State.Contents[fileId] = content.ToArray();
            State.Mutate(fileId, item => item with { Size = content.Length, AppProperties = new Dictionary<string, string>(properties) });
            if (State.LoseCatalogWriteResponse) { State.LoseCatalogWriteResponse = false; throw new HttpRequestException("Synthetic response lost after catalog CAS committed"); }
            return Task.CompletedTask;
        }
        public Task<GoogleDriveItem> EnsureStateSlotAsync(string folderId, IReadOnlyDictionary<string, string> properties, CancellationToken ct) => throw new NotSupportedException();
    }
}

