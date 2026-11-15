using SynCore.App;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DefaultDriveConnectionPresentationTests
{
    [Theory]
    [InlineData(GoogleDriveConnectionState.Connected,GoogleOAuthService.DriveFileScope,true)]
    [InlineData(GoogleDriveConnectionState.Connected,null,true)]
    [InlineData(GoogleDriveConnectionState.Connected,GoogleOAuthService.DriveScope,false)]
    [InlineData(GoogleDriveConnectionState.Connected,GoogleOAuthService.DriveFileScope+" "+GoogleOAuthService.DriveScope,false)]
    [InlineData(GoogleDriveConnectionState.Connected,"https://www.googleapis.com/auth/drive.readonly",true)]
    [InlineData(GoogleDriveConnectionState.SignInRequired,GoogleOAuthService.DriveFileScope,false)]
    [InlineData(GoogleDriveConnectionState.NotConfigured,null,false)]
    public void LegacyConnectionsCanCompleteConsentWithoutFirstDisconnecting(GoogleDriveConnectionState state,string? scope,bool needsConsent)
    {
        var status=new GoogleDriveAccountStatus(state,"fixture",Scope:scope);
        Assert.Equal(needsConsent,MainViewModel.NeedsDefaultDriveAuthorization(status));
        Assert.False(MainViewModel.NeedsDefaultDriveAuthorization(status,demo:true));
    }
}
