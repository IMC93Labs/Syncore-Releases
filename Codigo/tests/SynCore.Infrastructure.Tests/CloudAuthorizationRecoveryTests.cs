using System.Net;
using System.Text;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class CloudAuthorizationRecoveryTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"SynCore-auth-repair-"+Guid.NewGuid());
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact] public async Task RejectedCachedTokenRefreshesOnceAndReplaysWithinSameSession()
    {
        var handler=new Handler();var (api,tokens)=await Create(handler);tokens.SetTransient("expired",DateTimeOffset.UtcNow.AddHours(1));
        var identity=await api.GetIdentityAsync();Assert.Equal("fixture",identity.AccountId);Assert.Equal(1,handler.Refreshes);Assert.Equal(2,handler.Requests);Assert.Equal(["expired","renewed"],handler.AccessTokens);
    }
    [Fact] public async Task RevokedPermissionIsReportedWithoutLoopOrCredentialDeletion()
    {
        var handler=new Handler{AlwaysReject=true};var (api,tokens)=await Create(handler);tokens.SetTransient("expired",DateTimeOffset.UtcNow.AddHours(1));
        var error=await Assert.ThrowsAsync<GoogleDriveApiException>(()=>api.GetIdentityAsync());Assert.Equal(SaveSyncErrorCode.AuthenticationRequired,error.ErrorCode);Assert.Equal(1,handler.Refreshes);Assert.Equal(2,handler.Requests);
    }
    [Fact] public async Task AccountSwitchCannotReplayAnOldRequestUsingAnotherAccountsToken()
    {
        var handler=new Handler();var (api,tokens)=await Create(handler);tokens.SetTransient("expired",DateTimeOffset.UtcNow.AddHours(1));handler.OnRejected=()=>tokens.SetTransient("another-account",DateTimeOffset.UtcNow.AddHours(1));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>api.GetIdentityAsync());Assert.Equal(1,handler.Requests);Assert.Equal(0,handler.Refreshes);
    }
    [Fact] public async Task ConditionalMetadataPatchUsesStrongRevisionAndContainsNoFileBytes()
    {
        var handler=new Handler();var (api,tokens)=await Create(handler);tokens.SetTransient("renewed",DateTimeOffset.UtcNow.AddHours(1));
        await api.PatchMetadataConditionalAsync("file",new Dictionary<string,string?>{{"gshRelative","Save/slot.sav"},{"gshSha256",null}},"\"revision\"",CancellationToken.None);
        Assert.Equal("\"revision\"",handler.IfMatch);Assert.Contains("PRIVATE",handler.PatchBody);Assert.Contains("gshRelative",handler.PatchBody);Assert.DoesNotContain("multipart",handler.PatchType);Assert.DoesNotContain("upload",handler.PatchUri);
        await Assert.ThrowsAsync<InvalidDataException>(()=>api.PatchMetadataConditionalAsync("file",new Dictionary<string,string?>(),"W/weak",CancellationToken.None));
    }

    [Fact] public async Task InvalidRefreshIsLatchedUntilExplicitNewAuthorizationWithoutDeletingCredentials()
    {
        var handler=new Handler{RejectRefresh=true};var (api,tokens)=await Create(handler);
        for(var i=0;i<8;i++)await Assert.ThrowsAsync<GoogleDriveApiException>(()=>api.GetIdentityAsync());
        Assert.Equal(1,handler.Refreshes);Assert.Equal(0,handler.Requests);
        handler.RejectRefresh=false;tokens.SetTransient("renewed",DateTimeOffset.UtcNow.AddHours(1));
        Assert.Equal("fixture",(await api.GetIdentityAsync()).AccountId);Assert.Equal(1,handler.Refreshes);
    }
    [Fact] public void IdenticalTransferFailurePublishesOnceAndRemainsPending()
    {
        var transfers=new TransferCenterService();var id=Guid.NewGuid();transfers.StartOrUpdate(id,Guid.NewGuid(),"Fixture","Backup",TransferStage.Preparing);
        var changes=0;transfers.Changed+=(_,_)=>changes++;
        for(var i=0;i<8;i++)transfers.Fail(id,"Conecta Google Drive",true);
        Assert.Equal(1,changes);Assert.True(transfers.Current.HasBlockingWork);Assert.False(transfers.Current.HasError);Assert.NotEqual("Todo sincronizado",transfers.Current.GlobalStatus);
    }

    [Fact] public void DisconnectedViewDoesNotClaimEverythingIsSynced()=>WpfTestHost.Run(()=>
    {
        var view=new SynCore.App.MainViewModel(true,validationPaths:new AppPaths(false,Path.Combine(root,"isolated-view")));
        Assert.Contains("Sin Google Drive",view.GlobalSyncStatus);Assert.DoesNotContain("Todo sincronizado",view.GlobalSyncStatus);
        return Task.CompletedTask;
    });

    private async Task<(GoogleDriveApiClient,GoogleAccessTokenProvider)> Create(Handler handler)
    {
        var store=new MemoryCredentialStore();await store.SaveClientConfigurationAsync(new(){ClientId="fixture",ClientSecret="fixture",TokenEndpoint="https://oauth2.googleapis.com/token"});await store.SaveCredentialAsync(new(){ClientId="fixture",RefreshToken="fixture",AccountId="fixture"});
        var http=new HttpClient(handler);var tokens=new GoogleAccessTokenProvider(store,new GoogleOAuthService(http,new NoCallbackBrowser(),GoogleApiEndpoints.Official));
        return (new GoogleDriveApiClient(http,tokens,GoogleApiEndpoints.Official,new GoogleUploadSessionStore(new AppPaths(false,root))),tokens);
    }
    private sealed class Handler:HttpMessageHandler
    {
        public int Refreshes,Requests;public bool AlwaysReject,RejectRefresh;public Action? OnRejected;public List<string> AccessTokens=[];public string? IfMatch,PatchBody,PatchType,PatchUri;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            if(request.RequestUri!.Host=="oauth2.googleapis.com"){Refreshes++;if(RejectRefresh)return new(HttpStatusCode.BadRequest){Content=new StringContent("{\"error\":\"invalid_grant\"}")};return Json("{\"access_token\":\"renewed\",\"expires_in\":3600}");}
            if(request.Method==HttpMethod.Patch){IfMatch=request.Headers.GetValues("If-Match").Single();PatchBody=await request.Content!.ReadAsStringAsync(ct);PatchType=request.Content.Headers.ContentType!.MediaType;PatchUri=request.RequestUri.AbsoluteUri;return Json("{}");}
            Requests++;AccessTokens.Add(request.Headers.Authorization!.Parameter!);
            if(AlwaysReject||request.Headers.Authorization.Parameter=="expired"){OnRejected?.Invoke();return new(HttpStatusCode.Unauthorized){Content=new StringContent("{}")};}
            return Json("{\"user\":{\"permissionId\":\"fixture\",\"displayName\":\"Fixture\"}}");
        }
        private static HttpResponseMessage Json(string json)=>new(HttpStatusCode.OK){Content=new StringContent(json,Encoding.UTF8,"application/json")};
    }
}
