using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using SynCore.App;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class OAuthDisconnectRc8Tests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PendingTestOrStatusCannotRestoreCredentialAfterDisconnect(bool statusRead)
    {
        using var f=await Fixture.CreateAsync();var gate=f.Api.NextIdentity=new Gate();
        var pending=statusRead?f.Account.GetStatusAsync():f.Account.TestConnectionAsync();await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await f.Account.DisconnectAsync();gate.Release.TrySetResult();
        AssertDisconnected(await pending);Assert.Null(f.Store.Credential);Assert.Null(f.Account.GetVerifiedRootBrowserUri());
        AssertDisconnected(await f.Account.GetStatusAsync());Assert.Equal(0,f.Store.Saves);
    }

    [Fact]
    public async Task DisconnectWaitsForAlreadyEnteredSaveThenDeletesIt()
    {
        using var f=await Fixture.CreateAsync();var gate=f.Store.NextSave=new Gate();
        var pending=f.Account.TestConnectionAsync();await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var disconnect=f.Account.DisconnectAsync();Assert.False(disconnect.IsCompleted);
        AssertDisconnected(await f.Account.TestConnectionAsync());
        gate.Release.TrySetResult();await disconnect;AssertDisconnected(await pending);
        Assert.Null(f.Store.Credential);Assert.Equal(1,f.Store.Saves);AssertDisconnected(await f.Account.GetStatusAsync());
    }

    [Fact]
    public async Task DisconnectDeletionStillRunsWhenNewConnectionFailsWhileOldSaveIsPending()
    {
        using var f=await Fixture.CreateAsync();var gate=f.Store.NextSave=new Gate();var old=f.Account.TestConnectionAsync();await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var disconnect=f.Account.DisconnectAsync();f.HttpHandler.FailNextToken=true;
        Assert.NotEqual(GoogleDriveConnectionState.Connected,(await f.Account.ConnectAsync()).State);
        gate.Release.TrySetResult();await disconnect;await old;Assert.Null(f.Store.Credential);
    }

    [Fact]
    public async Task PendingAndQueuedRefreshCannotPublishAfterDisconnect()
    {
        using var f=await Fixture.CreateAsync();var gate=f.HttpHandler.NextToken=new Gate();
        var pending=f.Tokens.GetAsync();await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));var queued=f.Tokens.GetAsync();
        await f.Account.DisconnectAsync();gate.Release.TrySetResult();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>pending);await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>queued);
        await AssertAuthenticationRequiredAsync(f.Tokens);Assert.Equal(1,f.HttpHandler.TokenCalls);Assert.Null(f.Store.Credential);
    }

    [Fact]
    public async Task ClearAloneInvalidatesRefreshEvenBeforeCredentialDeletion()
    {
        using var f=await Fixture.CreateAsync();var gate=f.HttpHandler.NextToken=new Gate();var pending=f.Tokens.GetAsync();await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        f.Tokens.Clear();gate.Release.TrySetResult();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>pending);
        await AssertAuthenticationRequiredAsync(f.Tokens);Assert.NotNull(f.Store.Credential);
        f.Tokens.SetTransient("synthetic-new-token",DateTimeOffset.UtcNow.AddHours(1));Assert.Equal("synthetic-new-token",await f.Tokens.GetAsync());
    }

    [Fact]
    public async Task ClearDuringRefreshAuditAlsoDiscardsReturnedToken()
    {
        using var f=await Fixture.CreateAsync();var gate=f.Audit.RefreshGate=new Gate();var pending=f.Tokens.GetAsync();await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await f.Account.DisconnectAsync();gate.Release.TrySetResult();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>pending);
        await AssertAuthenticationRequiredAsync(f.Tokens);
    }

    [Fact]
    public async Task LegitimateConnectAfterDisconnectPersistsAndRefreshesNormally()
    {
        using var f=await Fixture.CreateAsync();await f.Account.DisconnectAsync();var connected=await f.Account.ConnectAsync();
        Assert.Equal(GoogleDriveConnectionState.Connected,connected.State);Assert.True(connected.CanOpenRoot);Assert.NotNull(f.Store.Credential);
        Assert.Equal("synthetic-access",await f.Tokens.GetAsync());Assert.True((await f.Account.TestConnectionAsync()).CanOpenRoot);
    }

    [Fact]
    public async Task RepeatedDisconnectIsIdempotent()
    {
        using var f=await Fixture.CreateAsync();await Task.WhenAll(f.Account.DisconnectAsync(),f.Account.DisconnectAsync());await f.Account.DisconnectAsync();
        Assert.Null(f.Store.Credential);AssertDisconnected(await f.Account.GetStatusAsync());AssertDisconnected(await f.Account.TestConnectionAsync());
        await AssertAuthenticationRequiredAsync(f.Tokens);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OldAccountResponseCannotOverrideNewConnection(bool oldConnect)
    {
        using var f=await Fixture.CreateAsync();var gate=f.Api.NextIdentity=new Gate();
        var pending=oldConnect?f.Account.ConnectAsync():f.Account.TestConnectionAsync();await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await f.Api.ChangeAccountAsync("synthetic-account-b");var connected=await f.Account.ConnectAsync();Assert.True(connected.CanOpenRoot);
        var newCredential=f.Store.Credential;gate.Release.TrySetResult();var late=await pending;
        Assert.Same(newCredential,f.Store.Credential);Assert.Equal("synthetic-account-b",f.Store.Credential!.AccountId);
        Assert.Equal(connected,late);Assert.Equal(connected,await f.Account.GetStatusAsync());Assert.Equal("synthetic-access",await f.Tokens.GetAsync());
    }

    [Fact]
    public async Task LateOAuthCallbackCannotSetTransientTokenAfterDisconnect()
    {
        using var f=await Fixture.CreateAsync();var gate=f.HttpHandler.NextToken=new Gate();var pending=f.Account.ConnectAsync();await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await f.Account.DisconnectAsync();gate.Release.TrySetResult();AssertDisconnected(await pending);Assert.Null(f.Store.Credential);
        await AssertAuthenticationRequiredAsync(f.Tokens);Assert.Equal(0,f.Store.Saves);
    }

    [Fact]
    public async Task OldRefreshCannotReplaceTokenFromNewConnection()
    {
        using var f=await Fixture.CreateAsync();var gate=f.HttpHandler.NextToken=new Gate();var pending=f.Tokens.GetAsync();await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await f.Account.DisconnectAsync();await f.Api.ChangeAccountAsync("synthetic-account-b");Assert.True((await f.Account.ConnectAsync()).CanOpenRoot);
        gate.Release.TrySetResult();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>pending);
        Assert.Equal("synthetic-access",await f.Tokens.GetAsync());Assert.Equal("synthetic-account-b",f.Store.Credential!.AccountId);
    }

    [Theory]
    [InlineData("Test",false)]
    [InlineData("Test",true)]
    [InlineData("Connect",false)]
    [InlineData("Status",false)]
    [InlineData("Revoke",false)]
    public async Task UiDiscardsLateAccountResultsAfterDisconnect(string operation,bool lateError)
    {
        var drive=new UiDrive{PendingOperation=operation};var vm=new MainViewModel(true);
        typeof(MainViewModel).GetField("googleDrive",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(vm,drive);
        var pending=operation switch
        {
            "Test"=>vm.TestGoogleDriveAsync(),"Connect"=>vm.ConnectGoogleDriveAsync(),"Revoke"=>vm.RevokeGoogleDriveAsync(),
            _=>(Task)typeof(MainViewModel).GetMethod("RefreshGoogleDriveStatusAsync",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(vm,null)!
        };
        await drive.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));await vm.DisconnectGoogleDriveAsync();Assert.False(vm.IsGoogleDriveConnected);
        var notifications=new List<bool>();vm.PropertyChanged+=(_,_)=>notifications.Add(vm.IsGoogleDriveConnected);
        drive.Response.SetResult(new(lateError?GoogleDriveConnectionState.Offline:GoogleDriveConnectionState.Connected,"Synthetic late result",CanOpenRoot:true,RootState:RemoteRootState.Verified));
        await pending;AssertDisconnected(vm.GoogleDriveStatus);Assert.DoesNotContain(true,notifications);
    }

    [Fact]
    public async Task UiKeepsNewAccountWhenOlderTestReturns()
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-oauth-ui-"+Guid.NewGuid().ToString("N"));
        var paths=new AppPaths(true,root);paths.EnsureDirectories();var database=new SqliteDatabase(paths);await database.InitializeAsync();
        var repository=new CloudStateRepository(database);var codec=new SavePackageCodec();
        var engine=new ResilientCloudEngine(repository,new DurableCloudJournalStore(paths),new StableSnapshotService(),codec,new FileImmutableCloudStore(Path.Combine(root,"fake-drive"),codec),paths,new FakeAudit());
        var drive=new UiDrive{PendingOperation="Test"};var vm=new MainViewModel(true);
        typeof(MainViewModel).GetField("remoteLibrary",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(vm,new EmptyRemoteLibrary());
        typeof(MainViewModel).GetField("cloudEngine",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(vm,engine);
        try
        {
        typeof(MainViewModel).GetField("googleDrive",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(vm,drive);
        typeof(MainViewModel).GetField("remoteLibrarySynchronized",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(vm,true);
        var pending=vm.TestGoogleDriveAsync();await drive.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));await vm.DisconnectGoogleDriveAsync();
        drive.Current=new(GoogleDriveConnectionState.Connected,"Synthetic new account",DisplayName:"Account B",CanOpenRoot:true,RootState:RemoteRootState.Verified);
        await vm.ConnectGoogleDriveAsync();drive.Response.SetResult(new(GoogleDriveConnectionState.Connected,"Synthetic old account",DisplayName:"Account A"));await pending;
        Assert.Equal("Account B",vm.GoogleDriveStatus.DisplayName);Assert.True(vm.IsGoogleDriveConnected);
        }
        finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();Directory.Delete(root,true);}
    }

    private static async Task AssertAuthenticationRequiredAsync(GoogleAccessTokenProvider tokens)
    {
        var error=await Assert.ThrowsAsync<GoogleDriveApiException>(()=>tokens.GetAsync());
        Assert.Equal(SaveSyncErrorCode.AuthenticationRequired,error.ErrorCode);Assert.Equal(HttpStatusCode.Unauthorized,error.StatusCode);
    }
    private sealed class EmptyRemoteLibrary:IRemoteLibraryService
    {
        public Task<RemoteCatalogResult> SynchronizeAsync(CancellationToken ct=default)=>Task.FromResult(new RemoteCatalogResult(true,"Catálogo ficticio vacío"));
        public Task<RemoteCatalogResult> ConfirmRecoveryAsync(Guid id,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<RemoteLibraryDiscovery> ReviewRemoteDataAsync(CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<RemoteLibraryCatalog> BuildLocalCatalogAsync(Guid id,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<RemoteCatalogResult> ImportAsync(RemoteLibraryCatalog catalog,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<RemoteGameCatalogEntry?> GetRemoteGameAsync(Guid id,CancellationToken ct=default)=>Task.FromResult<RemoteGameCatalogEntry?>(null);
    }

    private static void AssertDisconnected(GoogleDriveAccountStatus status){Assert.Equal(GoogleDriveConnectionState.ConfigurationImported,status.State);Assert.False(status.CanOpenRoot);}
    private sealed class Gate
    {
        public TaskCompletionSource Entered{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task PauseAsync(){Entered.TrySetResult();await Release.Task.WaitAsync(TimeSpan.FromSeconds(10));}
    }
    private sealed class Fixture:IDisposable
    {
        public GatedStore Store{get;}=new();public GatedApi Api{get;}=new();public GatedHttp HttpHandler{get;}=new();public FakeAudit Audit{get;}=new();
        private readonly HttpClient http;public GoogleAccessTokenProvider Tokens{get;}public GoogleDriveAccountService Account{get;}
        private Fixture(){http=new(HttpHandler);var oauth=new GoogleOAuthService(http,new CallbackBrowser(false),GoogleApiEndpoints.Official,TimeSpan.FromSeconds(5));Tokens=new(Store,oauth,Audit);Account=new(Store,new GoogleOAuthClientImporter(),oauth,Tokens,Api,Audit);}
        public static async Task<Fixture> CreateAsync(){var f=new Fixture();await f.Api.ChangeAccountAsync("synthetic-account-a");return f;}
        public void Dispose()=>http.Dispose();
    }
    private sealed class GatedStore:IGoogleCredentialStore
    {
        private GoogleOAuthClientConfiguration? client=new(){ClientId="synthetic-client",ClientSecret="synthetic-secret",AuthorizationEndpoint="https://accounts.google.com/o/oauth2/v2/auth",TokenEndpoint="https://oauth2.googleapis.com/token"};
        public GoogleCredentialRecord? Credential=new(){ClientId="synthetic-client",RefreshToken="synthetic-refresh",AccountId="synthetic-account-a",Scopes=[GoogleOAuthService.DriveFileScope]};
        public Gate? NextSave;public int Saves;
        public Task<GoogleOAuthClientConfiguration?> LoadClientConfigurationAsync(CancellationToken ct=default)=>Task.FromResult(client);
        public Task SaveClientConfigurationAsync(GoogleOAuthClientConfiguration value,CancellationToken ct=default){client=value;return Task.CompletedTask;}
        public Task DeleteClientConfigurationAsync(CancellationToken ct=default){client=null;return Task.CompletedTask;}
        public Task<GoogleCredentialRecord?> LoadCredentialAsync(CancellationToken ct=default)=>Task.FromResult(Credential);
        public async Task SaveCredentialAsync(GoogleCredentialRecord value,CancellationToken ct=default){var gate=NextSave;NextSave=null;if(gate is not null)await gate.PauseAsync();Credential=value;Saves++;}
        public Task DeleteCredentialAsync(CancellationToken ct=default){Credential=null;return Task.CompletedTask;}
    }
    private sealed class GatedHttp:HttpMessageHandler
    {
        public Gate? NextToken;public int TokenCalls;public bool FailNextToken;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            TokenCalls++;if(FailNextToken){FailNextToken=false;return new(HttpStatusCode.BadRequest){Content=new StringContent("{}")} ;}var gate=NextToken;NextToken=null;if(gate is not null)await gate.PauseAsync();
            var form=await request.Content!.ReadAsStringAsync(ct);var refreshing=form.Contains("grant_type=refresh_token",StringComparison.Ordinal);var grantedScope=refreshing?GoogleOAuthService.DriveFileScope:GoogleOAuthService.DriveScope;return new(HttpStatusCode.OK){Content=new StringContent("{\"access_token\":\"synthetic-access\",\"refresh_token\":\"synthetic-refresh\",\"expires_in\":3600,\"scope\":\""+grantedScope+"\"}",Encoding.UTF8,"application/json")};
        }
    }
    private sealed class FakeAudit:IAuditTrailService
    {
        public Gate? RefreshGate;
        public async Task<AuditEntry> AppendAsync(AuditEntry entry,CancellationToken ct=default){if(entry.EventType=="GoogleTokenRefreshed"&&RefreshGate is{} gate){RefreshGate=null;await gate.PauseAsync();}return entry;}
        public Task<(bool IsValid,string Message,long Entries)> VerifyAsync(CancellationToken ct=default)=>Task.FromResult((true,"Synthetic",0L));
        public Task<IReadOnlyList<AuditEntry>> ReadAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<AuditEntry>>([]);
        public Task ExportAsync(string destination,bool redactPersonalPaths,CancellationToken ct=default)=>throw new NotSupportedException();
    }
    private sealed class GatedApi:IGoogleDriveApi
    {
        private readonly FakeGoogleDriveApi inner=new();private string account="synthetic-account-a";public Gate? NextIdentity;
        public async Task ChangeAccountAsync(string value){account=value;await inner.CreateFolderAsync("root","Game Sync Hub Server",new Dictionary<string,string>{{"gshType","root"},{"gshApp","game-sync-hub"},{"gshAccount",GoogleDriveRemoteLocator.AccountNamespace(value)}});}
        public async Task<GoogleDriveIdentity> GetIdentityAsync(CancellationToken ct=default){var captured=account;var gate=NextIdentity;NextIdentity=null;if(gate is not null)await gate.PauseAsync();return new(captured,captured);}
        public Task<GoogleDriveItem?> GetAsync(string id,CancellationToken ct=default)=>inner.GetAsync(id,ct);
        public Task<IReadOnlyList<GoogleDriveItem>> ListAsync(string? parent,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)=>inner.ListAsync(parent,props,ct);
        public Task<GoogleDriveItem> CreateFolderAsync(string parent,string name,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)=>inner.CreateFolderAsync(parent,name,props,ct);
        public Task<GoogleDriveItem> UploadAsync(GoogleDriveUploadRequest request,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<byte[]> DownloadAsync(string id,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task DeleteAsync(string id,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<GoogleDriveItem> UpdateContentAsync(string id,ReadOnlyMemory<byte> content,string mime,string? etag,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<GoogleDriveItem> UpdateMetadataAsync(string id,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<GoogleDriveItem> MoveAsync(string id,string parent,string name,IReadOnlyDictionary<string,string> props,CancellationToken ct=default)=>inner.MoveAsync(id,parent,name,props,ct);
    }
    private sealed class UiDrive:IGoogleDriveAccountService
    {
        public string PendingOperation="";public TaskCompletionSource Entered{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<GoogleDriveAccountStatus> Response{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public GoogleDriveAccountStatus Current=new(GoogleDriveConnectionState.ConfigurationImported,"Synthetic disconnected");
        private Task<GoogleDriveAccountStatus> Result(string operation){if(PendingOperation==operation){PendingOperation="";Entered.TrySetResult();return Response.Task;}return Task.FromResult(Current);}
        public Task<GoogleDriveAccountStatus> ConnectAsync(CancellationToken ct=default)=>Result("Connect");
        public Task<GoogleDriveAccountStatus> TestConnectionAsync(CancellationToken ct=default)=>Result("Test");
        public Task<GoogleDriveAccountStatus> GetStatusAsync(CancellationToken ct=default)=>Result("Status");
        public Task<GoogleDriveAccountStatus> RevokeAsync(CancellationToken ct=default)=>Result("Revoke");
        public Task DisconnectAsync(CancellationToken ct=default)=>Task.CompletedTask;
        public Task<GoogleOAuthImportResult> ImportDesktopConfigurationAsync(string path,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task ForgetConfigurationAsync(CancellationToken ct=default)=>Task.CompletedTask;
        public Task<string> GetProfileRemoteLocatorAsync(Guid profile,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<string> GetProfileRemoteLocatorAsync(Guid profile,Guid game,string gameName,string profileName,CancellationToken ct=default)=>throw new NotSupportedException();
        public Uri? GetVerifiedRootBrowserUri()=>null;
    }
}

