using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DriveScopeUpgradeOAuthTests
{
    [Theory]
    [InlineData(GoogleOAuthService.DriveScope)]
    [InlineData(GoogleOAuthService.DriveFileScope+" "+GoogleOAuthService.DriveScope)]
    [InlineData(GoogleOAuthService.DriveScope+" "+GoogleOAuthService.DriveFileScope)]
    [InlineData(null)]
    public async Task ExplicitUpgradeRequestsFullScopeWithConsentStateAndPkce(string? grantedScope)
    {
        using var fixture=new Fixture();fixture.Handler.Scope=grantedScope;fixture.Handler.IncludeScope=grantedScope is not null;

        var session=await fixture.Authorize(full:true);

        var query=Parse(fixture.Browser.AuthorizationUri!.Query);
        Assert.Equal(GoogleOAuthService.DriveScope,query["scope"]);
        Assert.Equal("true",query["include_granted_scopes"]);
        Assert.Equal("offline",query["access_type"]);
        Assert.Equal("consent",query["prompt"]);
        Assert.Equal("S256",query["code_challenge_method"]);
        Assert.False(string.IsNullOrWhiteSpace(query["state"]));
        Assert.True(fixture.Handler.PkceVerified);
        Assert.Contains(GoogleOAuthService.DriveScope,session.Scopes);
        Assert.Equal("synthetic-refresh",session.RefreshToken);
        Assert.Equal(1,fixture.Handler.Requests);
        Assert.Contains("Todo listo",fixture.Browser.CallbackHtml);
    }

    [Theory]
    [InlineData(GoogleOAuthService.DriveFileScope)]
    [InlineData("")]
    [InlineData("none")]
    [InlineData(GoogleOAuthService.DriveScope+" https://www.googleapis.com/auth/userinfo.email")]
    public async Task UpgradeRejectsMissingOrUnexpectedGrantedPermissions(string grantedScope)
    {
        using var fixture=new Fixture();fixture.Handler.Scope=grantedScope;

        await Assert.ThrowsAsync<InvalidDataException>(()=>fixture.Authorize(full:true));

        Assert.DoesNotContain("Todo listo",fixture.Browser.CallbackHtml);
        Assert.Contains("No se ha completado la conexión",fixture.Browser.CallbackHtml);
    }

    [Fact]
    public async Task UpgradeWithoutRefreshTokenDoesNotReportASuccessfulConnection()
    {
        using var fixture=new Fixture();fixture.Handler.IncludeRefresh=false;

        await Assert.ThrowsAsync<InvalidDataException>(()=>fixture.Authorize(full:true));

        Assert.DoesNotContain("Todo listo",fixture.Browser.CallbackHtml);
    }

    [Theory]
    [InlineData(GoogleOAuthService.DriveScope)]
    [InlineData(null)]
    public async Task InitialConnectionRequestsFullScopeWithExplicitGoogleConsent(string? grantedScope)
    {
        using var fixture=new Fixture();fixture.Handler.Scope=grantedScope;fixture.Handler.IncludeScope=grantedScope is not null;

        var session=await fixture.Authorize(full:false);

        var query=Parse(fixture.Browser.AuthorizationUri!.Query);
        Assert.Equal(GoogleOAuthService.DriveScope,query["scope"]);
        Assert.Equal("true",query["include_granted_scopes"]);
        Assert.Equal("consent",query["prompt"]);
        Assert.Equal(new[]{GoogleOAuthService.DriveScope},session.Scopes);
        Assert.True(fixture.Handler.PkceVerified);
    }

    [Theory]
    [InlineData(GoogleOAuthService.DriveFileScope)]
    [InlineData("")]
    [InlineData(GoogleOAuthService.DriveScope+" https://www.googleapis.com/auth/userinfo.email")]
    public async Task InitialConnectionRejectsIncompleteOrUnexpectedPermissions(string grantedScope)
    {
        using var fixture=new Fixture();fixture.Handler.Scope=grantedScope;

        await Assert.ThrowsAsync<InvalidDataException>(()=>fixture.Authorize(full:false));

        Assert.DoesNotContain("Todo listo",fixture.Browser.CallbackHtml);
    }

    [Fact]
    public async Task UpgradeStillRejectsWrongStateBeforeExchangingTheAuthorizationCode()
    {
        using var fixture=new Fixture();fixture.Browser.WrongState=true;

        await Assert.ThrowsAsync<InvalidDataException>(()=>fixture.Authorize(full:true));

        Assert.Equal(0,fixture.Handler.Requests);
        Assert.DoesNotContain("Todo listo",fixture.Browser.CallbackHtml);
    }

    [Theory]
    [InlineData(GoogleOAuthService.DriveFileScope)]
    [InlineData(GoogleOAuthService.DriveScope)]
    [InlineData(GoogleOAuthService.DriveFileScope+" "+GoogleOAuthService.DriveScope)]
    [InlineData(null)]
    public async Task RefreshAcceptsBothPreviouslyAuthorizedModesWithoutRequestingMoreScopes(string? grantedScope)
    {
        using var fixture=new Fixture();fixture.Handler.Scope=grantedScope;fixture.Handler.IncludeScope=grantedScope is not null;fixture.Handler.IncludeRefresh=false;

        var session=await fixture.Service.RefreshAsync(Client(),"existing-refresh");

        Assert.Equal("existing-refresh",session.RefreshToken);
        Assert.Equal((grantedScope??GoogleOAuthService.DriveFileScope).Split(' '),session.Scopes);
        Assert.Equal("refresh_token",fixture.Handler.LastForm!["grant_type"]);
        Assert.False(fixture.Handler.LastForm.ContainsKey("scope"));
        Assert.False(fixture.Handler.LastForm.ContainsKey("include_granted_scopes"));
        Assert.Equal(1,fixture.Handler.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("none")]
    [InlineData("https://www.googleapis.com/auth/userinfo.email")]
    public async Task RefreshDoesNotAcceptEmptyOrUnknownScopes(string grantedScope)
    {
        using var fixture=new Fixture();fixture.Handler.Scope=grantedScope;

        await Assert.ThrowsAsync<InvalidDataException>(()=>fixture.Service.RefreshAsync(Client(),"existing-refresh"));
    }

    [Fact]
    public async Task PresentNullScopeIsRejectedRatherThanTreatedAsAnOmittedGrant()
    {
        using var fixture=new Fixture();fixture.Handler.Scope=null;

        await Assert.ThrowsAsync<InvalidDataException>(()=>fixture.Authorize(full:true));
    }

    [Theory]
    [InlineData(GoogleOAuthService.DriveFileScope,GoogleOAuthService.DriveFileScope)]
    [InlineData(GoogleOAuthService.DriveScope,GoogleOAuthService.DriveScope)]
    [InlineData(GoogleOAuthService.DriveScope,null)]
    public async Task TokenProviderRefreshPreservesTheStoredConnectionAndItsScopes(string storedScope,string? grantedScope)
    {
        using var fixture=new Fixture();fixture.Handler.Scope=grantedScope;fixture.Handler.IncludeScope=grantedScope is not null;
        var credential=new GoogleCredentialRecord{ClientId="synthetic-client",RefreshToken="existing-refresh",AccountId="synthetic-account",RootFolderId="existing-root",Scopes=[storedScope]};
        var store=new MemoryCredentialStore{Client=Client(),Credential=credential};
        var provider=new GoogleAccessTokenProvider(store,fixture.Service);

        Assert.Equal("synthetic-access",await provider.GetAsync());
        Assert.Equal("synthetic-access",await provider.GetAsync());

        Assert.Equal(1,fixture.Handler.Requests);
        Assert.Same(credential,store.Credential);
        Assert.Equal("existing-refresh",credential.RefreshToken);
        Assert.Equal("existing-root",credential.RootFolderId);
        Assert.Equal(new[]{storedScope},credential.Scopes);
    }

    private static GoogleOAuthClientConfiguration Client()=>new()
    {
        ClientId="synthetic-client",ClientSecret="synthetic-secret",
        AuthorizationEndpoint="https://accounts.google.com/o/oauth2/v2/auth",TokenEndpoint="https://oauth2.googleapis.com/token"
    };

    private static Dictionary<string,string> Parse(string value)=>value.TrimStart('?').Split('&',StringSplitOptions.RemoveEmptyEntries)
        .Select(pair=>pair.Split('=',2)).ToDictionary(pair=>Uri.UnescapeDataString(pair[0]),pair=>pair.Length==2?Uri.UnescapeDataString(pair[1].Replace('+',' ')):"");

    private sealed class Fixture:IDisposable
    {
        private readonly HttpClient http;
        public Browser Browser { get; }=new();
        public TokenHandler Handler { get; }
        public GoogleOAuthService Service { get; }
        public Fixture()
        {
            Handler=new(Browser);http=new(Handler);
            Service=new(http,Browser,GoogleApiEndpoints.Official,TimeSpan.FromSeconds(5));
        }
        public async Task<GoogleAuthorizationSession> Authorize(bool full)
        {
            try {return full?await Service.AuthorizeWithFullDriveAccessAsync(Client()):await Service.AuthorizeAsync(Client());}
            finally {if(Browser.AuthorizationUri is not null)await Browser.Completed.Task.WaitAsync(TimeSpan.FromSeconds(5));}
        }
        public void Dispose()=>http.Dispose();
    }

    private sealed class Browser:IExternalBrowserLauncher
    {
        public Uri? AuthorizationUri;
        public bool WrongState;
        public string CallbackHtml="";
        public TaskCompletionSource Completed { get; }=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task OpenAsync(Uri uri,CancellationToken ct=default)
        {
            AuthorizationUri=uri;var query=Parse(uri.Query);var redirect=new Uri(query["redirect_uri"]);
            Assert.Equal("127.0.0.1",redirect.Host);Assert.Equal("http",redirect.Scheme);
            _=Task.Run(async()=>
            {
                try
                {
                    using var callback=new HttpClient{Timeout=TimeSpan.FromSeconds(5)};
                    CallbackHtml=await callback.GetStringAsync(redirect.AbsoluteUri+"?code=synthetic-code&state="+Uri.EscapeDataString(WrongState?"wrong":query["state"]),ct);
                    var returnLink=Regex.Match(CallbackHtml,"href='([^']+/oauth2return/[^']*)'");
                    if(returnLink.Success)await callback.GetStringAsync(returnLink.Groups[1].Value,ct);
                    Completed.TrySetResult();
                }
                catch(Exception ex){Completed.TrySetException(ex);}
            },ct);
            return Task.CompletedTask;
        }
    }

    private sealed class TokenHandler(Browser browser):HttpMessageHandler
    {
        public string? Scope=GoogleOAuthService.DriveScope;
        public bool IncludeScope=true,IncludeRefresh=true,PkceVerified;
        public int Requests;
        public Dictionary<string,string>? LastForm;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Post,request.Method);Assert.Equal(GoogleApiEndpoints.Official.Token,request.RequestUri);
            Requests++;LastForm=Parse(await request.Content!.ReadAsStringAsync(ct));
            if(LastForm["grant_type"]=="authorization_code")
            {
                var query=Parse(browser.AuthorizationUri!.Query);
                Assert.Equal("synthetic-code",LastForm["code"]);
                Assert.Equal(query["redirect_uri"],LastForm["redirect_uri"]);
                PkceVerified=GoogleOAuthPkce.CreateChallenge(LastForm["code_verifier"])==query["code_challenge"];
                Assert.True(PkceVerified);
            }
            else
            {
                Assert.Equal("refresh_token",LastForm["grant_type"]);
                Assert.Equal("existing-refresh",LastForm["refresh_token"]);
            }
            var body=new Dictionary<string,object?>{{"access_token","synthetic-access"},{"expires_in",3600}};
            if(IncludeRefresh)body["refresh_token"]="synthetic-refresh";
            if(IncludeScope)body["scope"]=Scope;
            return new(HttpStatusCode.OK){Content=new StringContent(JsonSerializer.Serialize(body),Encoding.UTF8,"application/json")};
        }
    }
}
