using System.Runtime.Versioning;
using System.Text;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

[SupportedOSPlatform("windows")]
public sealed class GoogleDriveRealSmokeTests
{
    [RealGoogleDriveFact]
    [Trait("Category","RealGoogleDrive")]
    public async Task AuthorizedUserCanRunIsolatedRealSmoke()
    {
        Assert.Equal("1",Environment.GetEnvironmentVariable("GSH_GOOGLE_REAL_TEST_APPROVED"));Assert.Equal("1",Environment.GetEnvironmentVariable("GAMESYNCHUB_TEST_MODE"));Assert.Equal(@"C:\GameSyncHub_Test\RuntimeData\GoogleReal",Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.GetEnvironmentVariable("GAMESYNCHUB_DATA_ROOT")!)),StringComparer.OrdinalIgnoreCase);var json=Environment.GetEnvironmentVariable("GSH_GOOGLE_OAUTH_CLIENT_JSON");if(!string.IsNullOrWhiteSpace(json))Assert.True(Path.IsPathFullyQualified(json));
        var paths=new AppPaths(false);var db=new SqliteDatabase(paths);await db.InitializeAsync();var audit=new AuditTrailService(paths,db);using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(100)};var endpoints=GoogleApiEndpoints.Official;var store=new GoogleCredentialStore(paths);if(!string.IsNullOrWhiteSpace(json)){var imported=await new GoogleOAuthClientImporter().ImportAsync(json!,await store.LoadClientConfigurationAsync());await store.SaveClientConfigurationAsync(imported);}Assert.NotNull(await store.LoadClientConfigurationAsync());var activator=new RecordingActivator();var oauth=new GoogleOAuthService(http,new SystemExternalBrowserLauncher(),endpoints,TimeSpan.FromMinutes(5),activator);var tokens=new GoogleAccessTokenProvider(store,oauth,audit);var sessions=new GoogleUploadSessionStore(paths);var api=new GoogleDriveApiClient(http,tokens,endpoints,sessions);var account=new GoogleDriveAccountService(store,new GoogleOAuthClientImporter(),oauth,tokens,api,audit,true);
        var connected=await account.ConnectAsync();Assert.Equal(GoogleDriveConnectionState.Connected,connected.State);await activator.Activated.Task.WaitAsync(TimeSpan.FromMinutes(3));Assert.Equal(1,activator.Calls);Assert.Equal(GoogleOAuthService.DriveFileScope,connected.Scope);Assert.NotNull(account.GetVerifiedRootBrowserUri());var locator=await account.GetProfileRemoteLocatorAsync(Guid.NewGuid());Assert.True((await new GoogleDriveSyncProvider(api,store,audit,paths).CheckCapabilitiesAsync(locator,true)).Success);Assert.True((await audit.VerifyAsync()).IsValid);await account.DisconnectAsync();var report=Path.Combine(@"C:\GameSyncHub_Test\TestReports","v0.5.17-google-real-smoke.txt");Directory.CreateDirectory(Path.GetDirectoryName(report)!);await File.WriteAllLinesAsync(report,["PASS | OAuth real autorizado por el usuario","PASS | Retorno loopback | Activación solicitada una sola vez tras pulsar Abrir SYNCORE","PASS | Scope | drive.file","PASS | Drive | Cuenta y raíz verificadas sin cambiar scopes","PASS | Credencial local de prueba | Desconectada; informe sin tokens"],new UTF8Encoding(false));
    }
}

public sealed class RealGoogleDriveFactAttribute : FactAttribute
{
    public RealGoogleDriveFactAttribute()
    {
        if(Environment.GetEnvironmentVariable("GSH_GOOGLE_REAL_TEST")!="1")
            Skip="NOT EXECUTED: set GSH_GOOGLE_REAL_TEST=1 to run the explicitly approved real Google Drive smoke test.";
    }
}
