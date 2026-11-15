using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class GoogleDriveUploadFailureDiagnosticsTests
{
    [Fact]
    public void DriveReasonIsExtractedWithoutLoggingServerMessageOrSecrets()
    {
        const string response="{\"error\":{\"code\":403,\"message\":\"Bearer PRIVATE_TOKEN\",\"errors\":[{\"reason\":\"insufficientFilePermissions\",\"message\":\"PRIVATE_PATH\"}]}}";
        Assert.Equal("insufficientFilePermissions",GoogleDriveApiClient.SafeDriveReason(response));
        Assert.Equal("unspecified",GoogleDriveApiClient.SafeDriveReason("{\"error\":{\"message\":\"Bearer PRIVATE_TOKEN\"}}"));
        Assert.Equal("unspecified",GoogleDriveApiClient.SafeDriveReason("<html>PRIVATE_TOKEN</html>"));
        Assert.Equal("unspecified",GoogleDriveApiClient.SafeDriveReason("{\"error\":{\"errors\":[{\"reason\":\"Bearer PRIVATE_TOKEN\"}]}}"));
    }
}
