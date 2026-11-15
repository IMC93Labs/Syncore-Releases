using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed partial class CloudDriveFinalIntegrationTests
{
    [Fact]
    public async Task RealRejectedAccessTokenRefreshesWithoutChangingStoredCredentials()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_DRIVE_AUTH_PROBE")!="1")return;
        var output=Root();Directory.CreateDirectory(output);var c=await Connect(output);using var http=c.Http;
        var source=new GoogleCredentialStore(new AppPaths(false,environmentReader:_=>null));
        var memory=CopyCredentials(c.Credential);memory.Client=await source.LoadClientConfigurationAsync();
        var tokens=new GoogleAccessTokenProvider(memory,new GoogleOAuthService(http,null!,GoogleApiEndpoints.Official));
        tokens.SetTransient("synthetic-rejected-access-token",DateTimeOffset.UtcNow.AddHours(1));
        var api=new GoogleDriveApiClient(http,tokens,GoogleApiEndpoints.Official,new GoogleUploadSessionStore(c.Paths));
        c.Meter.Reset();var actual=await api.GetIdentityAsync();Assert.Equal(c.Credential.AccountId,actual.AccountId);
        await Save(output,"auth-renewal.json",new{Success=true,RejectedAccessTokenRecovered=true,CredentialStore="memory only",RemoteWrites=0,Wire=c.Meter.Snapshot()});
    }

    [Fact]
    public async Task RealInvalidRefreshIsBoundedAndRequiresAuthorizationInsteadOfLooping()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_DRIVE_AUTH_PROBE")!="1")return;
        var output=Root();Directory.CreateDirectory(output);var c=await Connect(output);using var http=c.Http;
        var source=new GoogleCredentialStore(new AppPaths(false,environmentReader:_=>null));
        var memory=CopyCredentials(c.Credential);memory.Client=await source.LoadClientConfigurationAsync();
        memory.Credential!.RefreshToken="synthetic-invalid-refresh-token";
        var tokens=new GoogleAccessTokenProvider(memory,new GoogleOAuthService(http,null!,GoogleApiEndpoints.Official));
        var api=new GoogleDriveApiClient(http,tokens,GoogleApiEndpoints.Official,new GoogleUploadSessionStore(c.Paths));
        c.Meter.Reset();var error=await Assert.ThrowsAsync<GoogleDriveApiException>(()=>api.GetIdentityAsync());
        Assert.Equal(SaveSyncErrorCode.AuthenticationRequired,error.ErrorCode);var first=c.Meter.Count;
        await Assert.ThrowsAsync<GoogleDriveApiException>(()=>api.GetIdentityAsync());Assert.Equal(first,c.Meter.Count);
        await Save(output,"auth-intervention.json",new{Success=true,CredentialStore="memory only",RealAccountRevoked=false,AuthorizationRequired=true,RepeatedCallAddsRequests=false,RemoteWrites=0,Wire=c.Meter.Snapshot()});
    }
}
