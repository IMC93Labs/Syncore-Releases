using System.Net;
using System.Text;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SteamGridDbVisualProviderTests
{
    [Fact]
    public async Task WithoutKeyDoesNotCallApiAndSteamRemainsIndependent()
    {
        using var root=new TemporaryDirectory();var handler=new RecordingHandler(_=>throw new InvalidOperationException("No debe consultar red."));var paths=Paths(root.Path);var provider=new SteamGridDbVisualProvider(new MemoryCredentials(),new SteamGridDbApiClient(new HttpClient(handler)),new SteamGridDbCandidateCatalog(paths));
        Assert.False(await provider.IsConfiguredAsync());Assert.Null(await provider.DiscoverAsync("220","Half-Life 2"));Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ValidAndInvalidKeysAreDistinguishedWithoutExposingCredential()
    {
        const string secret="sgdb-secret-value";var handler=new RecordingHandler(request=>new HttpResponseMessage(request.Headers.Authorization?.Parameter==secret?HttpStatusCode.OK:HttpStatusCode.Unauthorized){Content=new StringContent("{\"success\":true,\"data\":[]}")});var client=new SteamGridDbApiClient(new HttpClient(handler));
        Assert.Equal(SteamGridDbValidationState.Connected,(await client.ValidateAsync(secret)).State);Assert.Equal(SteamGridDbValidationState.InvalidKey,(await client.ValidateAsync("bad")).State);
        Assert.All(handler.Requests,request=>Assert.DoesNotContain(secret,request.Uri,StringComparison.Ordinal));
    }

    [Fact]
    public async Task OfflineValidationIsNonDestructive()
    {
        var client=new SteamGridDbApiClient(new HttpClient(new RecordingHandler(_=>throw new HttpRequestException("offline"))));
        Assert.Equal(SteamGridDbValidationState.Offline,(await client.ValidateAsync("local-key")).State);
    }

    [Fact]
    public async Task SteamAppIdQueriesFourSeparateTypesAndPersistsRichLocalMetadata()
    {
        using var root=new TemporaryDirectory();var handler=new RecordingHandler(request=>Json("""
            {"success":true,"data":[{"id":42,"score":7.5,"style":"alternate","url":"https://cdn.example/art.png","thumb":"https://cdn.example/thumb.png","width":3840,"height":2160,"tags":["official"]}]}
            """));var paths=Paths(root.Path);var provider=new SteamGridDbVisualProvider(new MemoryCredentials("key"),new SteamGridDbApiClient(new HttpClient(handler)),new SteamGridDbCandidateCatalog(paths));
        var result=Assert.IsType<SteamGridDbCandidateSet>(await provider.DiscoverAsync("220","Half-Life 2"));
        Assert.Equal(4,result.Assets.Count);Assert.Equal(Enum.GetValues<SteamGridDbAssetType>(),result.Assets.Select(value=>value.Type).Order().ToArray());Assert.All(result.Assets,value=>{Assert.Equal("steamgriddb",value.Provider);Assert.Equal(3840,value.Width);Assert.Equal(2160,value.Height);Assert.Equal(16d/9,value.AspectRatio,5);Assert.Equal("image/png",value.MimeType);Assert.Contains("official",value.Tags);Assert.Contains("style:alternate",value.Tags);});
        Assert.Contains(handler.Requests,value=>value.Uri.Contains("/grids/steam/220",StringComparison.Ordinal));Assert.Contains(handler.Requests,value=>value.Uri.Contains("/heroes/steam/220",StringComparison.Ordinal));Assert.Contains(handler.Requests,value=>value.Uri.Contains("/logos/steam/220",StringComparison.Ordinal));Assert.Contains(handler.Requests,value=>value.Uri.Contains("/icons/steam/220",StringComparison.Ordinal));
        var cache=Directory.GetFiles(Path.Combine(paths.MetadataCacheDirectory,"SteamGridDB"),"*.candidates.json");Assert.Single(cache);var stored=await File.ReadAllTextAsync(cache[0]);Assert.Contains("OriginalUrl",stored);Assert.DoesNotContain("\"key\"",stored,StringComparison.Ordinal);
    }

    [Fact]
    public async Task NameFallbackResolvesSgdbIdentityWithoutChangingGameIdentity()
    {
        using var root=new TemporaryDirectory();var handler=new RecordingHandler(request=>request.RequestUri!.AbsolutePath.Contains("search/autocomplete",StringComparison.Ordinal)?Json("{\"success\":true,\"data\":[{\"id\":987,\"name\":\"Synthetic Game\"}]}"):Json("{\"success\":true,\"data\":[]}"));var provider=new SteamGridDbVisualProvider(new MemoryCredentials("key"),new SteamGridDbApiClient(new HttpClient(handler)),new SteamGridDbCandidateCatalog(Paths(root.Path)));
        var result=Assert.IsType<SteamGridDbCandidateSet>(await provider.DiscoverAsync(null,"Synthetic Game"));Assert.Null(result.SteamAppId);Assert.Contains(handler.Requests,value=>value.Uri.Contains("/grids/game/987",StringComparison.Ordinal));
    }

    [Fact]
    public async Task DpapiCredentialIsLocalEncryptedAndCanBeRemoved()
    {
        if(!OperatingSystem.IsWindows())return;using var root=new TemporaryDirectory();var paths=Paths(root.Path);var store=new SteamGridDbCredentialStore(paths);const string secret="plain-text-must-not-exist";
        await store.SaveAsync(secret);Assert.Equal(secret,await store.LoadAsync());var file=Directory.GetFiles(paths.ConfigDirectory,"steamgriddb-key.dat",SearchOption.AllDirectories).Single();var bytes=await File.ReadAllBytesAsync(file);Assert.DoesNotContain(secret,Encoding.UTF8.GetString(bytes));await store.DeleteAsync();Assert.Null(await store.LoadAsync());Assert.False(File.Exists(file));
    }

    [Fact]
    public void SettingsAndAddFlowRemainOptionalAndManualArtworkIsUntouched()
    {
        var appRoot=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","SynCore.App"));var main=File.ReadAllText(Path.Combine(appRoot,"MainWindow.xaml"));var console=File.ReadAllText(Path.Combine(appRoot,"ConsoleShellView.xaml"));var wizard=File.ReadAllText(Path.Combine(appRoot,"AddGameWizardWindow.xaml.cs"));
        Assert.Contains("DesktopScraperSettings",main);Assert.Contains("ConsoleScraperSettings",console);Assert.Contains("draftMultimedia.RefreshAsync",wizard);Assert.DoesNotContain("steamGridDb.DiscoverAsync",wizard,StringComparison.Ordinal);
    }

    private static AppPaths Paths(string root){var paths=new AppPaths(false,explicitDataRoot:root);paths.EnsureDirectories();return paths;}
    private static HttpResponseMessage Json(string json)=>new(HttpStatusCode.OK){Content=new StringContent(json,Encoding.UTF8,"application/json")};
    private sealed class MemoryCredentials(string? key=null):ISteamGridDbCredentialStore{public Task<string?> LoadAsync(CancellationToken ct=default)=>Task.FromResult(key);public Task SaveAsync(string apiKey,CancellationToken ct=default){key=apiKey;return Task.CompletedTask;}public Task DeleteAsync(CancellationToken ct=default){key=null;return Task.CompletedTask;}}
    private sealed class RecordingHandler(Func<HttpRequestMessage,HttpResponseMessage> response):HttpMessageHandler
    {
        public List<(string Uri,string? Authorization)> Requests{get;}=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){Requests.Add((request.RequestUri!.ToString(),request.Headers.Authorization?.ToString()));return Task.FromResult(response(request));}
    }
    private sealed class TemporaryDirectory:IDisposable{public TemporaryDirectory(){Path=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"gsh-sgdb-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path);}public string Path{get;}public void Dispose(){try{Directory.Delete(Path,true);}catch{}}}
}
