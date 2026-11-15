using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class UpdateDriveCredentialPreservationTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-update-drive-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory]
    [InlineData("Prepared",false)]
    [InlineData("Cancelled",false)]
    [InlineData("Failed",false)]
    [InlineData("Completed",false)]
    [InlineData("Prepared",true)]
    [InlineData("Cancelled",true)]
    [InlineData("Failed",true)]
    [InlineData("Completed",true)]
    public async Task UpdateTransactionNeverReplacesOrLosesPersistedDriveAuthorization(string stage,bool explicitProfile)
    {
        var fixture=await Prepare(explicitProfile);var before=ReadEncryptedFiles(fixture.Paths);
        var plan=await SetupUpdateTransaction.PrepareAsync(fixture.Executable,new(true,"Synthetic download",fixture.Setup,fixture.Manifest),fixture.Updates,default);
        SetupUpdateTransaction.ValidateHelperPlan(plan,plan.JournalPath,fixture.LocalAppData,fixture.ProgramFiles);
        if(stage=="Completed")
        {
            // Simulate replacing only installation files; never execute a setup or application.
            await File.WriteAllTextAsync(fixture.Executable,"new synthetic runtime");
            await SetupUpdateTransaction.WriteStateAsync(plan,"AwaitingConfirmation",null);
            Assert.True(SetupUpdateTransaction.Confirm(plan,plan.OperationId.ToString("D"),plan.Nonce,plan.TargetVersion,plan.SourceCommit,plan.ProductVersion));
        }
        else if(stage!="Prepared")await SetupUpdateTransaction.WriteStateAsync(plan,stage,"Synthetic setup outcome");
        using var journal=JsonDocument.Parse(await File.ReadAllTextAsync(plan.JournalPath));Assert.Equal(stage,journal.RootElement.GetProperty("State").GetString());
        var restarted=Paths(fixture.LocalAppData,explicitProfile);Assert.Equal(fixture.Paths.GoogleCredentialsDirectory,restarted.GoogleCredentialsDirectory);
        var store=new GoogleCredentialStore(restarted);await AssertIdentity(store,fixture.Client,fixture.Credential);
        AssertEncryptedFilesEqual(before,ReadEncryptedFiles(restarted));

        var endpointPaths=new AppPaths(false,explicitDataRoot:Path.Combine(root,"endpoints"));endpointPaths.EnsureDirectories();
        var endpoints=GoogleApiEndpoints.ForTest(new Uri("http://127.0.0.1:43871/"),endpointPaths);
        var handler=new AuthorizationHandler(fixture.Credential);using var http=new HttpClient(handler);var browser=new RejectBrowser();
        var tokens=new GoogleAccessTokenProvider(store,new GoogleOAuthService(http,browser,endpoints));
        Assert.Equal("synthetic-refreshed-access",await tokens.GetAsync());Assert.Equal(1,handler.Refreshes);Assert.Equal(0,browser.Calls);
        await AssertIdentity(new GoogleCredentialStore(restarted),fixture.Client,fixture.Credential);
        AssertEncryptedFilesEqual(before,ReadEncryptedFiles(restarted));
        Assert.False(Directory.GetFiles(Path.GetDirectoryName(fixture.Executable)!,"*.dat",SearchOption.AllDirectories).Any());
    }

    [Fact]
    public async Task RestartAfterRuntimeReplacementRestoresConnectedStatusWithoutInteractiveAuthorization()
    {
        var fixture=await Prepare(false);var oldPaths=fixture.Paths;
        Assert.Equal(Path.Combine(fixture.LocalAppData,"SynCore","Credentials"),oldPaths.GoogleCredentialsDirectory);
        await File.WriteAllTextAsync(fixture.Executable,"replacement synthetic runtime");
        var restarted=Paths(fixture.LocalAppData,false);Assert.Equal(oldPaths.CurrentDeviceId,restarted.CurrentDeviceId);
        var store=new GoogleCredentialStore(restarted);var endpointPaths=new AppPaths(false,explicitDataRoot:Path.Combine(root,"endpoints"));endpointPaths.EnsureDirectories();
        var endpoints=GoogleApiEndpoints.ForTest(new Uri("http://127.0.0.1:43871/"),endpointPaths);var handler=new AuthorizationHandler(fixture.Credential);
        using var http=new HttpClient(handler);var browser=new RejectBrowser();var oauth=new GoogleOAuthService(http,browser,endpoints);var tokens=new GoogleAccessTokenProvider(store,oauth);
        var api=new GoogleDriveApiClient(http,tokens,endpoints,new GoogleUploadSessionStore(endpointPaths));
        var account=new GoogleDriveAccountService(store,new GoogleOAuthClientImporter(),oauth,tokens,api,new NoAudit());
        var status=await account.GetStatusAsync();Assert.Equal(GoogleDriveConnectionState.Connected,status.State);Assert.Equal(RemoteRootState.Verified,status.RootState);Assert.True(status.CanOpenRoot);
        Assert.Equal(fixture.Credential.RootFolderId,account.GetVerifiedRootBrowserUri()!.Segments.Last());
        Assert.Equal(1,handler.Refreshes);Assert.Equal(0,browser.Calls);Assert.Equal(2,handler.RemoteReads);Assert.Equal(0,handler.RemoteWrites);
        await AssertIdentity(new GoogleCredentialStore(restarted),fixture.Client,fixture.Credential);
    }

    private AppPaths Paths(string local,bool explicitProfile)=>explicitProfile
        ?new(false,explicitDataRoot:Path.Combine(local,"SynCore"))
        :new(false,localAppDataOverride:local,environmentReader:_=>null);

    private async Task<Fixture> Prepare(bool explicitProfile)
    {
        var local=Path.Combine(root,"LocalAppData");var paths=Paths(local,explicitProfile);paths.EnsureDirectories();var store=new GoogleCredentialStore(paths);
        var client=new GoogleOAuthClientConfiguration{ClientId="synthetic-client.apps.googleusercontent.com",ClientSecret="synthetic-client-secret",AuthorizationEndpoint="https://accounts.google.com/o/oauth2/v2/auth",TokenEndpoint="https://oauth2.googleapis.com/token"};
        var credential=new GoogleCredentialRecord{ClientId=client.ClientId,RefreshToken="synthetic-refresh-token",AccountId="synthetic-account",RootFolderId="synthetic-root",Scopes=[GoogleOAuthService.DriveFileScope]};
        await store.SaveClientConfigurationAsync(client);await store.SaveCredentialAsync(credential);
        var encrypted=ReadEncryptedFiles(paths);Assert.Equal(2,encrypted.Count);Assert.DoesNotContain(credential.RefreshToken,Encoding.UTF8.GetString(encrypted["account.dat"]));Assert.DoesNotContain(client.ClientSecret,Encoding.UTF8.GetString(encrypted["oauth-client.dat"]));
        var programFiles=Path.Combine(root,"Program Files");var exe=Path.Combine(programFiles,"SYNCORE","SynCore.exe");Directory.CreateDirectory(Path.GetDirectoryName(exe)!);await File.WriteAllTextAsync(exe,"old synthetic runtime");
        var updates=Path.Combine(paths.Root,"Updates");const string version="9.9.9";var setup=Path.Combine(updates,version,PublicReleaseUpdater.SetupAssetName(version));Directory.CreateDirectory(Path.GetDirectoryName(setup)!);await File.WriteAllTextAsync(setup,"synthetic setup bytes; never execute");
        var commit=new string('a',40);var manifest=new UpdateManifest(1,version,"stable",Path.GetFileName(setup),await PublicReleaseUpdater.Sha256FileAsync(setup),default,"1.1.0",SourceCommit:commit,Size:new FileInfo(setup).Length,ProductVersion:version+"+"+commit);
        return new(paths,local,programFiles,exe,updates,setup,manifest,client,credential);
    }
    private static Dictionary<string,byte[]> ReadEncryptedFiles(AppPaths paths)=>Directory.GetFiles(paths.GoogleCredentialsDirectory,"*.dat").ToDictionary(file=>Path.GetFileName(file),File.ReadAllBytes);
    private static void AssertEncryptedFilesEqual(Dictionary<string,byte[]> before,Dictionary<string,byte[]> after)
    {
        Assert.Equal(before.Keys.Order(),after.Keys.Order());foreach(var name in before.Keys)Assert.Equal(SHA256.HashData(before[name]),SHA256.HashData(after[name]));
    }
    private static async Task AssertIdentity(GoogleCredentialStore store,GoogleOAuthClientConfiguration client,GoogleCredentialRecord expected)
    {
        var loaded=await store.LoadCredentialAsync();var loadedClient=await store.LoadClientConfigurationAsync();Assert.NotNull(loaded);Assert.NotNull(loadedClient);
        Assert.Equal(expected.AccountId,loaded.AccountId);Assert.Equal(expected.RootFolderId,loaded.RootFolderId);Assert.Equal(expected.RefreshToken,loaded.RefreshToken);Assert.Equal(expected.ClientId,loaded.ClientId);Assert.Equal(expected.Scopes,loaded.Scopes);
        Assert.Equal(client.InstallationId,loadedClient.InstallationId);Assert.Equal(client.ClientId,loadedClient.ClientId);Assert.Equal(client.ClientSecret,loadedClient.ClientSecret);
    }
    private sealed record Fixture(AppPaths Paths,string LocalAppData,string ProgramFiles,string Executable,string Updates,string Setup,UpdateManifest Manifest,GoogleOAuthClientConfiguration Client,GoogleCredentialRecord Credential);
    private sealed class RejectBrowser:IExternalBrowserLauncher
    {
        public int Calls;public Task OpenAsync(Uri uri,CancellationToken ct=default){Calls++;throw new InvalidOperationException("Update must not request interactive OAuth.");}
    }
    private sealed class AuthorizationHandler(GoogleCredentialRecord credential):HttpMessageHandler
    {
        public int Refreshes,RemoteReads,RemoteWrites;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Assert.True(request.RequestUri!.IsLoopback);object body;
            if(request.RequestUri.AbsolutePath=="/token")
            {
                Assert.Equal(HttpMethod.Post,request.Method);var form=await request.Content!.ReadAsStringAsync(ct);Assert.Contains("grant_type=refresh_token",form);Assert.Contains("refresh_token="+Uri.EscapeDataString(credential.RefreshToken),form);Refreshes++;
                body=new{access_token="synthetic-refreshed-access",expires_in=3600,scope=GoogleOAuthService.DriveFileScope};
            }
            else
            {
                if(request.Method!=HttpMethod.Get)RemoteWrites++;Assert.Equal(HttpMethod.Get,request.Method);RemoteReads++;Assert.Equal("synthetic-refreshed-access",request.Headers.Authorization?.Parameter);
                if(request.RequestUri.AbsolutePath.EndsWith("/about",StringComparison.Ordinal))body=new{user=new{permissionId=credential.AccountId,displayName="Synthetic account"}};
                else
                {
                    Assert.EndsWith("/files/"+credential.RootFolderId,request.RequestUri.AbsolutePath);
                    body=new{id=credential.RootFolderId,name=LegacyGameSyncHubCompatibility.DriveCurrentRootName,mimeType="application/vnd.google-apps.folder",parents=new[]{"root"},trashed=false,appProperties=new Dictionary<string,string>{{"gshType","root"},{"gshApp",LegacyGameSyncHubCompatibility.DriveAppMarker},{"gshAccount",GoogleDriveRemoteLocator.AccountNamespace(credential.AccountId)}}};
                }
            }
            return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(body),Encoding.UTF8,"application/json")};
        }
    }
    private sealed class NoAudit:IAuditTrailService
    {
        public Task<AuditEntry> AppendAsync(AuditEntry value,CancellationToken ct=default)=>Task.FromResult(value);
        public Task<(bool IsValid,string Message,long Entries)> VerifyAsync(CancellationToken ct=default)=>Task.FromResult((true,"Synthetic audit",0L));
        public Task ExportAsync(string destination,bool redactPersonalPaths,CancellationToken ct=default)=>Task.CompletedTask;
        public Task<IReadOnlyList<AuditEntry>> ReadAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<AuditEntry>>([]);
    }
}
