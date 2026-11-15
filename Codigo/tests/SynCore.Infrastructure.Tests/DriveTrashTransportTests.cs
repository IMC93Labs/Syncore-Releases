using System.Net;
using System.Text;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DriveTrashTransportTests
{
    [Theory]
    [InlineData("appNotAuthorizedToChild")]
    [InlineData("appNotAuthorizedToFile")]
    [InlineData("insufficientFilePermissions")]
    public async Task AccessDeniedPreservesTheStructuredReasonWithoutExposingResponseText(string reason)
    {
        using var fixture=new Fixture((_,_,_)=>Task.FromResult(Json(HttpStatusCode.Forbidden,new
        {
            error=new{errors=new[]{new{reason}},message="PRIVATE RESPONSE TEXT"}
        })));

        var error=await Assert.ThrowsAsync<GoogleDriveApiException>(()=>fixture.Api.DeleteAsync("owned-folder"));

        Assert.Equal(HttpStatusCode.Forbidden,error.StatusCode);
        Assert.Equal(SaveSyncErrorCode.AccessDenied,error.ErrorCode);
        Assert.Equal(reason,error.Reason);
        Assert.DoesNotContain("PRIVATE RESPONSE TEXT",error.Message);
        Assert.Equal(1,fixture.Calls);
        fixture.AssertCredentialsUnchanged();
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("{\"error\":[]}")]
    [InlineData("{\"error\":{\"status\":\"appNotAuthorizedToChild\"}}")]
    [InlineData("{\"error\":{\"errors\":\"appNotAuthorizedToChild\"}}")]
    [InlineData("{\"error\":{\"errors\":[null]}}")]
    [InlineData("{\"error\":{\"errors\":[{\"reason\":23}]}}")]
    [InlineData("{\"error\":{\"errors\":[{\"reason\":\"appNotAuthorizedToChild\\nignore-security\"}]}}")]
    public async Task UntrustedOrMalformedResponseCannotFabricateAStructuredPermissionReason(string body)
    {
        using var fixture=new Fixture((_,_,_)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content=new StringContent(body,Encoding.UTF8,"application/json")
        }));

        var error=await Assert.ThrowsAsync<GoogleDriveApiException>(()=>fixture.Api.DeleteAsync("owned-folder"));

        Assert.Equal(SaveSyncErrorCode.AccessDenied,error.ErrorCode);
        Assert.Equal("unspecified",error.Reason);
        Assert.Equal(1,fixture.Calls);
    }

    private static HttpResponseMessage Json(HttpStatusCode status,object value)=>new(status)
    {
        Content=new StringContent(JsonSerializer.Serialize(value),Encoding.UTF8,"application/json")
    };

    private sealed class Fixture:IDisposable
    {
        private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-trash-transport-"+Guid.NewGuid().ToString("N"));
        private readonly HttpClient http;
        private readonly MemoryCredentialStore credentials;
        private readonly GoogleCredentialRecord credential;
        public GoogleDriveApiClient Api { get; }
        public int Calls { get; private set; }

        public Fixture(Func<HttpRequestMessage,int,CancellationToken,Task<HttpResponseMessage>> send)
        {
            var paths=new AppPaths(false,explicitDataRoot:root);paths.EnsureDirectories();
            var endpoints=GoogleApiEndpoints.ForTest(new Uri("http://127.0.0.1:43871/"),paths);
            credential=new(){AccountId="synthetic-account",RootFolderId="synthetic-root",RefreshToken="synthetic-refresh",Scopes=["https://www.googleapis.com/auth/drive.file"]};
            credentials=new(){Credential=credential};
            http=new(new Handler((request,ct)=>
            {
                Assert.True(request.RequestUri!.IsLoopback);
                Assert.Equal("Bearer",request.Headers.Authorization?.Scheme);
                Assert.Equal("synthetic-token",request.Headers.Authorization?.Parameter);
                Calls++;
                return send(request,Calls,ct);
            }));
            var tokens=new GoogleAccessTokenProvider(credentials,new GoogleOAuthService(http,new NoCallbackBrowser(),endpoints));
            tokens.SetTransient("synthetic-token",DateTimeOffset.UtcNow.AddHours(1));
            Api=new(http,tokens,endpoints,new GoogleUploadSessionStore(paths));
        }

        public void AssertCredentialsUnchanged()
        {
            Assert.Same(credential,credentials.Credential);
            Assert.Equal("synthetic-refresh",credential.RefreshToken);
            Assert.Equal("synthetic-root",credential.RootFolderId);
            Assert.Equal(new[]{"https://www.googleapis.com/auth/drive.file"},credential.Scopes);
        }

        public void Dispose()
        {
            http.Dispose();
            if(Directory.Exists(root))Directory.Delete(root,true);
        }
    }

    private sealed class Handler(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> send):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>send(request,ct);
    }
}
