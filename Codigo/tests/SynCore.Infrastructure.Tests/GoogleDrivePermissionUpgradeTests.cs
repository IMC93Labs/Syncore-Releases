using System.Net;
using System.Text;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class GoogleDrivePermissionUpgradeTests
{
    [Fact]
    public async Task VerifiedUpgradeCommitsOnceAndKeepsTheSameAccountAndRoot()
    {
        using var f = await Fixture.CreateAsync();
        var old = f.Store.Credential!;

        var result = await f.Account.UpgradePermissionsAsync();

        Assert.Equal(GoogleDriveConnectionState.Connected, result.State);
        Assert.True(result.CanOpenRoot);
        Assert.Contains(GoogleOAuthService.DriveScope, result.Scope!.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal("account-a", f.Store.Credential!.AccountId);
        Assert.Equal("saved-root", f.Store.Credential.RootFolderId);
        Assert.Equal("candidate-refresh-1", f.Store.Credential.RefreshToken);
        Assert.NotSame(old, f.Store.Credential);
        Assert.Equal([GoogleOAuthService.DriveFileScope], old.Scopes);
        Assert.Equal(1, f.Store.SuccessfulSaves);
        Assert.Equal("candidate-access-1", await f.Tokens.GetAsync());
        Assert.Equal(f.OriginalRootUri, f.Account.GetVerifiedRootBrowserUri());
        Assert.Equal(["candidate-access-1", "candidate-access-1"], f.ApiState.CandidateTokens);
        Assert.Equal(GoogleOAuthService.DriveScope, Assert.Single(f.Browser.RequestedScopes));
    }

    [Fact]
    public async Task OldConnectionRemainsUsableWhileCandidateValidationIsPending()
    {
        using var f = await Fixture.CreateAsync();
        var gate = f.ApiState.NextCandidateIdentity = new Gate();
        var pending = f.Account.UpgradePermissionsAsync();
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(8));

        await f.AssertOriginalConnectionAsync();
        Assert.Equal(0, f.Store.SaveAttempts);

        gate.Release.TrySetResult();
        Assert.True((await pending).CanOpenRoot);
        Assert.Contains(GoogleOAuthService.DriveScope, f.Store.Credential!.Scopes);
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("browser")]
    [InlineData("identity-network")]
    [InlineData("root-network")]
    [InlineData("token-http")]
    [InlineData("missing-refresh")]
    [InlineData("missing-full-scope")]
    [InlineData("credential-save")]
    public async Task FailedLegacyReconnectionPreservesTheOriginalCredentialTokensAndVerifiedRoot(string failure)
    {
        using var f = await Fixture.CreateAsync();
        switch (failure)
        {
            case "cancel": f.Browser.Failure = new OperationCanceledException(); break;
            case "browser": f.Browser.Failure = new IOException("Fixture browser unavailable"); break;
            case "identity-network": f.ApiState.FailCandidateIdentity = true; break;
            case "root-network": f.ApiState.FailCandidateRoot = true; break;
            case "token-http": f.Handler.FailToken = true; break;
            case "missing-refresh": f.Handler.IncludeRefresh = false; break;
            case "missing-full-scope": f.Handler.GrantedScope = GoogleOAuthService.DriveFileScope; break;
            case "credential-save": f.Store.FailSave = true; break;
        }

        var result = await f.Account.ConnectAsync();

        Assert.Equal(GoogleDriveConnectionState.Connected, result.State);
        Assert.True(result.CanOpenRoot);
        Assert.DoesNotContain(GoogleOAuthService.DriveScope, f.Store.Credential!.Scopes);
        Assert.Equal(0, f.Store.SuccessfulSaves);
        await f.AssertOriginalConnectionAsync();
    }

    [Theory]
    [InlineData("account")]
    [InlineData("missing-root")]
    [InlineData("root-id")]
    [InlineData("trashed")]
    [InlineData("mime")]
    [InlineData("type")]
    [InlineData("app")]
    [InlineData("root-account")]
    public async Task AChangedAccountOrRootCannotReplaceTheOldConnection(string change)
    {
        using var f = await Fixture.CreateAsync();
        var root = f.ApiState.CandidateRoot!;
        switch (change)
        {
            case "account": f.ApiState.CandidateAccount = "account-b"; break;
            case "missing-root": f.ApiState.CandidateRoot = null; break;
            case "root-id": f.ApiState.CandidateRoot = root with { Id = "another-root" }; break;
            case "trashed": f.ApiState.CandidateRoot = root with { Trashed = true }; break;
            case "mime": f.ApiState.CandidateRoot = root with { MimeType = "application/json" }; break;
            default:
                var properties = new Dictionary<string, string>(root.AppProperties)
                { [change == "type" ? "gshType" : change == "app" ? "gshApp" : "gshAccount"] = "foreign" };
                f.ApiState.CandidateRoot = root with { AppProperties = properties };
                break;
        }

        var result = await f.Account.UpgradePermissionsAsync();

        Assert.Equal(GoogleDriveConnectionState.Connected, result.State);
        Assert.Equal(0, f.Store.SaveAttempts);
        await f.AssertOriginalConnectionAsync();
    }

    [Fact]
    public async Task MissingIndependentValidationCapabilityFailsBeforeOpeningGoogle()
    {
        using var f = await Fixture.CreateAsync(validationCapability: false);

        await f.Account.ConnectAsync();

        Assert.Empty(f.Browser.RequestedScopes);
        Assert.Equal(0, f.Handler.TokenCalls);
        await f.AssertOriginalConnectionAsync();
    }

    [Fact]
    public async Task CancellationDuringCandidateValidationLeavesOldConnectionIntact()
    {
        using var f = await Fixture.CreateAsync();
        var gate = f.ApiState.NextCandidateIdentity = new Gate();
        using var cancellation = new CancellationTokenSource();
        var pending = f.Account.ConnectAsync(cancellation.Token);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(8));
        cancellation.Cancel();

        await pending;

        Assert.Equal(0, f.Store.SaveAttempts);
        await f.AssertOriginalConnectionAsync();
    }

    [Fact]
    public async Task DisconnectSupersedesAnOlderUpgradeCallback()
    {
        using var f = await Fixture.CreateAsync();
        var gate = f.ApiState.NextCandidateIdentity = new Gate();
        var pending = f.Account.UpgradePermissionsAsync();
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(8));
        await f.Account.DisconnectAsync();
        gate.Release.TrySetResult();

        var result = await pending;

        Assert.NotEqual(GoogleDriveConnectionState.Connected, result.State);
        Assert.Null(f.Store.Credential);
        Assert.Equal(0, f.Store.SuccessfulSaves);
        await Assert.ThrowsAsync<GoogleDriveApiException>(() => f.Tokens.GetAsync());
    }

    [Fact]
    public async Task ANewerNormalConnectionCannotBeOverwrittenByAnOlderUpgrade()
    {
        using var f = await Fixture.CreateAsync();
        var gate = f.ApiState.NextCandidateIdentity = new Gate();
        var pending = f.Account.UpgradePermissionsAsync();
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(8));
        var connected = await f.Account.ConnectAsync();
        Assert.True(connected.CanOpenRoot);
        var connectedCredential = JsonSerializer.Serialize(f.Store.Credential);
        gate.Release.TrySetResult();

        await pending;

        Assert.Equal(connectedCredential, JsonSerializer.Serialize(f.Store.Credential));
        Assert.Equal([GoogleOAuthService.DriveScope], f.Store.Credential!.Scopes);
        Assert.Equal("candidate-access-2", await f.Tokens.GetAsync());
    }

    [Fact]
    public async Task ANewerUpgradeSupersedesTheOlderCandidate()
    {
        using var f = await Fixture.CreateAsync();
        var gate = f.ApiState.NextCandidateIdentity = new Gate();
        var older = f.Account.UpgradePermissionsAsync();
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(8));

        var newer = await f.Account.UpgradePermissionsAsync();
        Assert.Contains(GoogleOAuthService.DriveScope, newer.Scope!.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        gate.Release.TrySetResult();
        await older;

        Assert.Equal(1, f.Store.SuccessfulSaves);
        Assert.Equal("candidate-refresh-2", f.Store.Credential!.RefreshToken);
        Assert.Equal("candidate-access-2", await f.Tokens.GetAsync());
    }

    [Fact]
    public async Task AnOldConnectionCheckQueuedBehindCommitCannotRestoreTheLimitedCredential()
    {
        using var f = await Fixture.CreateAsync();
        var gate = f.Store.NextSave = new Gate();
        var upgrade = f.Account.UpgradePermissionsAsync();
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(8));
        var oldCheck = f.Account.TestConnectionAsync();
        gate.Release.TrySetResult();

        await upgrade;
        await oldCheck;

        Assert.Equal(1, f.Store.SuccessfulSaves);
        Assert.Equal([GoogleOAuthService.DriveScope], f.Store.Credential!.Scopes);
        Assert.Equal("candidate-refresh-1", f.Store.Credential.RefreshToken);
        Assert.Equal("candidate-access-1", await f.Tokens.GetAsync());
    }

    [Fact]
    public async Task ImportingAnotherOAuthClientSupersedesACandidateStillBeingValidated()
    {
        using var f = await Fixture.CreateAsync();
        var originalCredential = JsonSerializer.Serialize(f.Store.Credential);
        var configurationPath = await CreateImportConfigurationAsync();
        try
        {
            var gate = f.ApiState.NextCandidateIdentity = new Gate();
            var upgrade = f.Account.UpgradePermissionsAsync();
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(8));

            var imported = await f.Account.ImportDesktopConfigurationAsync(configurationPath);
            Assert.True(imported.Success);
            gate.Release.TrySetResult();
            await upgrade;

            Assert.Equal("imported-client", f.Store.Client.ClientId);
            Assert.Equal(1, f.Store.ClientSaves);
            Assert.Equal(originalCredential, JsonSerializer.Serialize(f.Store.Credential));
            Assert.Equal(0, f.Store.SuccessfulSaves);
            Assert.Equal("old-access", await f.Tokens.GetAsync());
        }
        finally { File.Delete(configurationPath); }
    }

    [Fact]
    public async Task AnImportStartedBeforeUpgradeCommitCannotOverwriteConfigurationAfterTheNewSessionWins()
    {
        using var f = await Fixture.CreateAsync();
        var originalClient = JsonSerializer.Serialize(f.Store.Client);
        var configurationPath = await CreateImportConfigurationAsync();
        try
        {
            var gate = f.Store.NextSave = new Gate();
            var upgrade = f.Account.UpgradePermissionsAsync();
            await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(8));
            var import = f.Account.ImportDesktopConfigurationAsync(configurationPath);

            gate.Release.TrySetResult();
            Assert.True((await upgrade).CanOpenRoot);
            Assert.False((await import).Success);

            Assert.Equal(0, f.Store.ClientSaves);
            Assert.Equal(originalClient, JsonSerializer.Serialize(f.Store.Client));
            Assert.Equal([GoogleOAuthService.DriveScope], f.Store.Credential!.Scopes);
            Assert.Equal("candidate-refresh-1", f.Store.Credential.RefreshToken);
            Assert.Equal("candidate-access-1", await f.Tokens.GetAsync());
        }
        finally { File.Delete(configurationPath); }
    }

    [Fact]
    public async Task ReconnectingARememberedFullGrantRequestsFullScopeWithoutDowngrading()
    {
        using var f = await Fixture.CreateAsync();
        Assert.True((await f.Account.UpgradePermissionsAsync()).CanOpenRoot);

        var result = await f.Account.ConnectAsync();

        Assert.True(result.CanOpenRoot);
        Assert.Contains(GoogleOAuthService.DriveScope, result.Scope!.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal([GoogleOAuthService.DriveScope, GoogleOAuthService.DriveScope], f.Browser.RequestedScopes);
        Assert.Equal("saved-root", f.Store.Credential!.RootFolderId);
        Assert.Equal("candidate-refresh-2", f.Store.Credential.RefreshToken);
    }

    [Fact]
    public async Task RestartedTokenProviderRenewsTheRememberedFullGrantWithoutInteractiveOAuth()
    {
        using var f = await Fixture.CreateAsync();
        Assert.True((await f.Account.UpgradePermissionsAsync()).CanOpenRoot);
        var browserCalls = f.Browser.RequestedScopes.Count;
        var restarted = new GoogleAccessTokenProvider(f.Store, f.OAuth);

        Assert.Equal("candidate-access-2", await restarted.GetAsync());
        Assert.Equal(browserCalls, f.Browser.RequestedScopes.Count);
        Assert.Equal([GoogleOAuthService.DriveScope], f.Store.Credential!.Scopes);
        Assert.Equal("candidate-refresh-1", f.Store.Credential.RefreshToken);
    }

    [Fact]
    public async Task FirstConnectionRequestsFullAccessWithoutAPreviousCredential()
    {
        using var f = await Fixture.CreateAsync();
        await f.Account.DisconnectAsync();

        var result = await f.Account.ConnectAsync();

        Assert.True(result.CanOpenRoot);
        Assert.Contains(GoogleOAuthService.DriveScope, result.Scope!.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        Assert.Equal([GoogleOAuthService.DriveScope], f.Browser.RequestedScopes);
        Assert.Equal([GoogleOAuthService.DriveScope], f.Store.Credential!.Scopes);
        Assert.Empty(f.ApiState.CandidateTokens);
        Assert.Equal("saved-root", f.Store.Credential.RootFolderId);
    }

    [Fact]
    public async Task LegacyConnectionUsesFullConsentAndVerifiesTheSameRootWithoutListingOrChangingItsChildren()
    {
        using var f = await Fixture.CreateAsync();
        f.ApiState.RejectRootEnumeration = true;

        var result = await f.Account.ConnectAsync();

        Assert.True(result.CanOpenRoot);
        Assert.Equal([GoogleOAuthService.DriveScope], f.Browser.RequestedScopes);
        Assert.Equal(["candidate-access-1", "candidate-access-1"], f.ApiState.CandidateTokens);
        Assert.Equal("account-a", f.Store.Credential!.AccountId);
        Assert.Equal("saved-root", f.Store.Credential.RootFolderId);
        Assert.Equal(0, f.ApiState.RootEnumerations);
        Assert.Equal(1, f.Store.SuccessfulSaves);
    }

    [Fact]
    public async Task LegacyConnectionWithAnInvalidatedTokenCanStillReconnectWithoutDiscardingItsSavedRoot()
    {
        using var f = await Fixture.CreateAsync();
        f.Tokens.Clear();
        Assert.NotEqual(GoogleDriveConnectionState.Connected, (await f.Account.GetStatusAsync()).State);

        var result = await f.Account.ConnectAsync();

        Assert.True(result.CanOpenRoot);
        Assert.Equal([GoogleOAuthService.DriveScope], f.Store.Credential!.Scopes);
        Assert.Equal("saved-root", f.Store.Credential.RootFolderId);
        Assert.Equal("account-a", f.Store.Credential.AccountId);
        Assert.Equal("candidate-access-1", await f.Tokens.GetAsync());
        Assert.Equal(1, f.Store.SuccessfulSaves);
    }

    [Theory]
    [InlineData("client", false)]
    [InlineData("client", true)]
    [InlineData("credential", false)]
    [InlineData("credential", true)]
    public async Task ConnectionReadFailureBeforeAuthorizationPreservesTheLiveConnection(string read, bool cancelled)
    {
        using var f = await Fixture.CreateAsync();
        Exception failure = cancelled ? new OperationCanceledException() : new IOException("Fixture credential read unavailable");
        if (read == "client") f.Store.ClientReadFailure = failure;
        else f.Store.CredentialReadFailure = failure;

        var result = await f.Account.ConnectAsync();

        Assert.Equal(GoogleDriveConnectionState.Connected, result.State);
        Assert.True(result.CanOpenRoot);
        Assert.Equal(f.OriginalRootUri, f.Account.GetVerifiedRootBrowserUri());
        Assert.Empty(f.Browser.RequestedScopes);
        Assert.Equal(0, f.Store.SaveAttempts);
        f.Store.ClientReadFailure = f.Store.CredentialReadFailure = null;
        await f.AssertOriginalConnectionAsync();
    }

    [Fact]
    public async Task CandidateHttpProbeUsesOnlyTwoReadRequestsAndDoesNotChangeTheLiveToken()
    {
        using var f = await Fixture.CreateAsync();
        using var handler = new ProbeHandler();
        using var http = new HttpClient(handler);
        var paths = new AppPaths(false, Path.Combine(Path.GetTempPath(), "synCore-permission-probe-" + Guid.NewGuid().ToString("N")));
        var client = new GoogleDriveApiClient(http, f.Tokens, GoogleApiEndpoints.Official, new GoogleUploadSessionStore(paths));

        var identity = await client.VerifyAuthorizationIdentityAsync("candidate-only-access");
        var root = await client.VerifyAuthorizationRootAsync("saved-root", "candidate-only-access");

        Assert.Equal("account-a", identity.AccountId);
        Assert.Equal("saved-root", root!.Id);
        Assert.Equal(2, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.Equal(HttpMethod.Get, request.Method));
        Assert.All(handler.Requests, request => Assert.Equal("candidate-only-access", request.Token));
        Assert.EndsWith("/drive/v3/about", handler.Requests[0].Uri.AbsolutePath);
        Assert.EndsWith("/drive/v3/files/saved-root", handler.Requests[1].Uri.AbsolutePath);
        await f.AssertOriginalConnectionAsync();
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task CandidateProbeFailureNeverRefreshesOrInvalidatesTheLiveConnection(HttpStatusCode status)
    {
        using var f = await Fixture.CreateAsync();
        using var handler = new ProbeHandler { Status = status };
        using var http = new HttpClient(handler);
        var paths = new AppPaths(false, Path.Combine(Path.GetTempPath(), "synCore-permission-probe-" + Guid.NewGuid().ToString("N")));
        var client = new GoogleDriveApiClient(http, f.Tokens, GoogleApiEndpoints.Official, new GoogleUploadSessionStore(paths));

        await Assert.ThrowsAsync<GoogleDriveApiException>(() => client.VerifyAuthorizationIdentityAsync("rejected-candidate"));

        Assert.Single(handler.Requests);
        Assert.Equal(0, f.Handler.TokenCalls);
        await f.AssertOriginalConnectionAsync();
    }

    private static async Task<string> CreateImportConfigurationAsync()
    {
        var path = Path.Combine(Path.GetTempPath(), "synCore-permission-import-" + Guid.NewGuid().ToString("N") + ".json");
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new
        {
            installed = new
            {
                client_id = "imported-client", client_secret = "fixture-import-secret",
                auth_uri = "https://accounts.google.com/o/oauth2/v2/auth", token_uri = "https://oauth2.googleapis.com/token",
                redirect_uris = new[] { "http://localhost" }
            }
        }));
        return path;
    }

    private sealed class Gate
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task PauseAsync(CancellationToken ct)
        {
            Entered.TrySetResult();
            await Release.Task.WaitAsync(TimeSpan.FromSeconds(8), ct);
        }
    }

    private sealed class Fixture : IDisposable
    {
        public UpgradeStore Store { get; } = new();
        public UpgradeBrowser Browser { get; } = new();
        public ApiState ApiState { get; } = new();
        public TokenHandler Handler { get; }
        public GoogleOAuthService OAuth { get; }
        public GoogleAccessTokenProvider Tokens { get; }
        public GoogleDriveAccountService Account { get; }
        private readonly HttpClient http;
        private string originalCredential = "";
        public Uri? OriginalRootUri { get; private set; }

        private Fixture(bool validationCapability)
        {
            Handler = new(Browser);
            http = new(Handler);
            OAuth = new(http, Browser, GoogleApiEndpoints.Official, TimeSpan.FromSeconds(5));
            Tokens = new(Store, OAuth);
            Tokens.SetTransient("old-access", DateTimeOffset.UtcNow.AddHours(1));
            IGoogleDriveApi api = validationCapability ? new ValidationApi(ApiState) : new ExistingApi(ApiState);
            Account = new(Store, new GoogleOAuthClientImporter(), OAuth, Tokens, api, new UpgradeAudit());
        }
        public static async Task<Fixture> CreateAsync(bool validationCapability = true)
        {
            var fixture = new Fixture(validationCapability);
            Assert.True((await fixture.Account.GetStatusAsync()).CanOpenRoot);
            fixture.Store.SaveAttempts = fixture.Store.SuccessfulSaves = 0;
            fixture.originalCredential = JsonSerializer.Serialize(fixture.Store.Credential);
            fixture.OriginalRootUri = fixture.Account.GetVerifiedRootBrowserUri();
            return fixture;
        }
        public async Task AssertOriginalConnectionAsync()
        {
            Assert.Equal(originalCredential, JsonSerializer.Serialize(Store.Credential));
            Assert.Equal("old-access", await Tokens.GetAsync());
            Assert.Equal(OriginalRootUri, Account.GetVerifiedRootBrowserUri());
            var status = await Account.GetStatusAsync();
            Assert.True(status.CanOpenRoot);
            Assert.Equal(GoogleDriveConnectionState.Connected, status.State);
        }
        public void Dispose() => http.Dispose();
    }

    private sealed class UpgradeStore : IGoogleCredentialStore
    {
        public GoogleOAuthClientConfiguration Client = new()
        {
            ClientId = "fixture-client", ClientSecret = "fixture-secret",
            AuthorizationEndpoint = "https://accounts.google.com/o/oauth2/auth", TokenEndpoint = "https://oauth2.googleapis.com/token"
        };
        public GoogleCredentialRecord? Credential = new()
        {
            ClientId = "fixture-client", RefreshToken = "old-refresh", AccountId = "account-a", RootFolderId = "saved-root",
            DisplayName = "Original account", EmailAddress = "fixture@example.test", Scopes = [GoogleOAuthService.DriveFileScope]
        };
        public int SaveAttempts, SuccessfulSaves, ClientSaves;
        public bool FailSave;
        public Exception? ClientReadFailure, CredentialReadFailure;
        public Gate? NextSave;
        public Task<GoogleOAuthClientConfiguration?> LoadClientConfigurationAsync(CancellationToken ct = default)
        {
            if (ClientReadFailure is not null) throw ClientReadFailure;
            return Task.FromResult<GoogleOAuthClientConfiguration?>(Client);
        }
        public Task SaveClientConfigurationAsync(GoogleOAuthClientConfiguration value, CancellationToken ct = default) { Client = value; ClientSaves++; return Task.CompletedTask; }
        public Task DeleteClientConfigurationAsync(CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GoogleCredentialRecord?> LoadCredentialAsync(CancellationToken ct = default)
        {
            if (CredentialReadFailure is not null) throw CredentialReadFailure;
            return Task.FromResult(Credential);
        }
        public async Task SaveCredentialAsync(GoogleCredentialRecord value, CancellationToken ct = default)
        {
            SaveAttempts++;
            if (FailSave) throw new IOException("Fixture storage unavailable");
            var gate = NextSave;
            NextSave = null;
            if (gate is not null) await gate.PauseAsync(ct);
            ct.ThrowIfCancellationRequested();
            Credential = value;
            SuccessfulSaves++;
        }
        public Task DeleteCredentialAsync(CancellationToken ct = default) { Credential = null; return Task.CompletedTask; }
    }

    private sealed class UpgradeBrowser : IExternalBrowserLauncher
    {
        private readonly CallbackBrowser callback = new(false);
        public List<string> RequestedScopes { get; } = [];
        public string LastScope => RequestedScopes.Last();
        public Exception? Failure;
        public Task OpenAsync(Uri uri, CancellationToken ct = default)
        {
            RequestedScopes.Add(Uri.UnescapeDataString(uri.Query.TrimStart('?').Split('&').Single(value => value.StartsWith("scope=", StringComparison.Ordinal))[6..]));
            if (Failure is not null) throw Failure;
            return callback.OpenAsync(uri, ct);
        }
    }

    private sealed class TokenHandler(UpgradeBrowser browser) : HttpMessageHandler
    {
        public int TokenCalls;
        public bool FailToken, IncludeRefresh = true;
        public string? GrantedScope;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            TokenCalls++;
            if (FailToken) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("{}") });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new
                {
                    access_token = "candidate-access-" + TokenCalls,
                    refresh_token = IncludeRefresh ? "candidate-refresh-" + TokenCalls : null,
                    expires_in = 3600, scope = GrantedScope ?? browser.LastScope
                }), Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class ApiState
    {
        public string CandidateAccount = "account-a";
        public GoogleDriveItem ExistingRoot { get; } = new("saved-root", LegacyGameSyncHubCompatibility.DriveCurrentRootName,
            "application/vnd.google-apps.folder", ["drive-root"], new Dictionary<string, string>
            {
                ["gshType"] = "root", ["gshApp"] = LegacyGameSyncHubCompatibility.DriveAppMarker,
                ["gshAccount"] = GoogleDriveRemoteLocator.AccountNamespace("account-a")
            }, false, null, null, "fixture-etag", 1);
        public GoogleDriveItem? CandidateRoot;
        public List<string> CandidateTokens { get; } = [];
        public bool FailCandidateIdentity, FailCandidateRoot;
        public bool RejectRootEnumeration;
        public int RootEnumerations;
        public Gate? NextCandidateIdentity;
        public ApiState() => CandidateRoot = ExistingRoot;
    }

    private class ExistingApi(ApiState state) : IGoogleDriveApi
    {
        protected readonly ApiState State = state;
        public Task<GoogleDriveIdentity> GetIdentityAsync(CancellationToken ct = default) => Task.FromResult(new GoogleDriveIdentity("account-a", "Original account", "fixture@example.test"));
        public Task<GoogleDriveItem?> GetAsync(string id, CancellationToken ct = default) => Task.FromResult<GoogleDriveItem?>(id == "saved-root" ? State.ExistingRoot : null);
        public Task<IReadOnlyList<GoogleDriveItem>> ListAsync(string? parent, IReadOnlyDictionary<string, string> properties, CancellationToken ct = default)
        {
            State.RootEnumerations++;
            if (State.RejectRootEnumeration) throw new InvalidOperationException("Existing root contents must not be enumerated during legacy reconnection");
            return Task.FromResult<IReadOnlyList<GoogleDriveItem>>(properties.All(pair => State.ExistingRoot.AppProperties.GetValueOrDefault(pair.Key) == pair.Value) ? [State.ExistingRoot] : []);
        }
        public Task<GoogleDriveItem> CreateFolderAsync(string parent, string name, IReadOnlyDictionary<string, string> properties, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GoogleDriveItem> UploadAsync(GoogleDriveUploadRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<byte[]> DownloadAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task DeleteAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GoogleDriveItem> UpdateContentAsync(string id, ReadOnlyMemory<byte> content, string mime, string? etag, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GoogleDriveItem> UpdateMetadataAsync(string id, IReadOnlyDictionary<string, string> properties, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<GoogleDriveItem> MoveAsync(string id, string parent, string name, IReadOnlyDictionary<string, string> properties, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class ValidationApi(ApiState state) : ExistingApi(state), IGoogleDriveAuthorizationValidationApi
    {
        public async Task<GoogleDriveIdentity> VerifyAuthorizationIdentityAsync(string accessToken, CancellationToken ct = default)
        {
            State.CandidateTokens.Add(accessToken);
            var gate = State.NextCandidateIdentity;
            State.NextCandidateIdentity = null;
            if (gate is not null) await gate.PauseAsync(ct);
            if (State.FailCandidateIdentity) throw new HttpRequestException("Fixture candidate identity offline");
            return new(State.CandidateAccount, "Verified candidate", "fixture@example.test");
        }
        public Task<GoogleDriveItem?> VerifyAuthorizationRootAsync(string fileId, string accessToken, CancellationToken ct = default)
        {
            State.CandidateTokens.Add(accessToken);
            Assert.Equal("saved-root", fileId);
            if (State.FailCandidateRoot) throw new HttpRequestException("Fixture candidate root offline");
            return Task.FromResult(State.CandidateRoot);
        }
    }

    private sealed class UpgradeAudit : IAuditTrailService
    {
        public Task<AuditEntry> AppendAsync(AuditEntry entry, CancellationToken ct = default) => Task.FromResult(entry);
        public Task<(bool IsValid, string Message, long Entries)> VerifyAsync(CancellationToken ct = default) => Task.FromResult((true, "Fixture", 0L));
        public Task<IReadOnlyList<AuditEntry>> ReadAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<AuditEntry>>([]);
        public Task ExportAsync(string destination, bool redactPersonalPaths, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class ProbeHandler : HttpMessageHandler
    {
        public HttpStatusCode Status = HttpStatusCode.OK;
        public List<(HttpMethod Method, Uri Uri, string? Token)> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request.Method, request.RequestUri!, request.Headers.Authorization?.Parameter));
            object body = request.RequestUri!.AbsolutePath.EndsWith("/about", StringComparison.Ordinal)
                ? new { user = new { permissionId = "account-a", displayName = "Fixture", emailAddress = "fixture@example.test" } }
                : new { id = "saved-root", name = "Root", mimeType = "application/vnd.google-apps.folder", parents = new[] { "drive-root" }, appProperties = new Dictionary<string, string>(), trashed = false };
            return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") });
        }
    }
}
