using System.Net;
using System.Text;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class TheGamesDbVisualProviderTests
{
    [Fact]
    public async Task WithoutKeyDoesNotCallApiAndSteamRemainsBase()
    {
        using var root=new TemporaryDirectory();var handler=new RecordingHandler(_=>throw new InvalidOperationException("No debe consultar red."));var provider=new TheGamesDbVisualProvider(new MemoryCredentials(),new TheGamesDbApiClient(new HttpClient(handler)),new TheGamesDbCandidateCatalog(Paths(root.Path)));
        Assert.False(await provider.IsConfiguredAsync());Assert.Null(await provider.DiscoverAsync("Portal"));Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task LimitValidationDistinguishesValidInvalidAndOfflineKeys()
    {
        var client=new TheGamesDbApiClient(new HttpClient(new RecordingHandler(request=>request.RequestUri!.Query.Contains("good",StringComparison.Ordinal)?Json("{\"remaining_monthly_allowance\":249}"):new(HttpStatusCode.Forbidden))));
        Assert.Equal(TheGamesDbValidationState.Connected,(await client.ValidateAsync("good")).State);Assert.Equal(TheGamesDbValidationState.InvalidKey,(await client.ValidateAsync("bad")).State);
        var offline=new TheGamesDbApiClient(new HttpClient(new RecordingHandler(_=>throw new HttpRequestException("offline"))));Assert.Equal(TheGamesDbValidationState.Offline,(await offline.ValidateAsync("key")).State);
    }

    [Fact]
    public async Task NameSearchSelectsExactGameAndMapsOfficialImageTypesWithoutMixing()
    {
        using var root=new TemporaryDirectory();var handler=new RecordingHandler(request=>request.RequestUri!.AbsolutePath.EndsWith("ByGameName",StringComparison.Ordinal)?Json("""
            {"code":200,"status":"Success","data":{"count":2,"games":[{"id":8,"game_title":"Portal Stories"},{"id":5,"game_title":"Portal"}]}}
            """):Json("""
            {"code":200,"status":"Success","data":{"count":5,"base_url":{"original":"https://cdn.thegamesdb.net/images/original/","thumb":"https://cdn.thegamesdb.net/images/thumb/"},"images":{"5":[
              {"id":1,"type":"fanart","side":null,"filename":"fanart/a.jpg","resolution":"3840x2160"},
              {"id":2,"type":"boxart","side":"front","filename":"boxart/front/a.png","resolution":"1000x1426"},
              {"id":3,"type":"boxart","side":"back","filename":"boxart/back/a.png","resolution":"1000x1426"},
              {"id":4,"type":"clearlogo","side":null,"filename":"clearlogo/a.png","resolution":"1200x400"},
              {"id":5,"type":"screenshot","side":null,"filename":"screenshots/a.jpg","resolution":"1920x1080"}]}}}
            """));var paths=Paths(root.Path);var provider=new TheGamesDbVisualProvider(new MemoryCredentials("secret"),new TheGamesDbApiClient(new HttpClient(handler)),new TheGamesDbCandidateCatalog(paths));
        var result=Assert.IsType<TheGamesDbCandidateSet>(await provider.DiscoverAsync("Portal"));Assert.Equal(5,result.TheGamesDbGameId);Assert.Equal(4,result.Assets.Count);
        Assert.Single(result.Assets,value=>value.Type==TheGamesDbAssetType.Cover&&value.SourceType=="boxart");Assert.Single(result.Assets,value=>value.Type==TheGamesDbAssetType.Logo);Assert.Equal(2,result.Assets.Count(value=>value.Type==TheGamesDbAssetType.FullscreenBackground));Assert.Single(result.Assets,value=>value.IsFallback&&value.SourceType=="screenshot");Assert.DoesNotContain(result.Assets,value=>value.OriginalUrl.Contains("back",StringComparison.Ordinal));
        var fanart=Assert.Single(result.Assets,value=>value.SourceType=="fanart");Assert.Equal(3840,fanart.Width);Assert.Equal(2160,fanart.Height);Assert.Equal(16d/9,fanart.AspectRatio,5);Assert.Equal("image/jpeg",fanart.MimeType);Assert.StartsWith("https://",fanart.OriginalUrl,StringComparison.Ordinal);
        var stored=Assert.Single(Directory.GetFiles(Path.Combine(paths.MetadataCacheDirectory,"TheGamesDB"),"*.candidates.json"));var json=await File.ReadAllTextAsync(stored);Assert.Contains("FullscreenBackground",json);Assert.Contains("AspectRatio",json);Assert.DoesNotContain("secret",json,StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProviderCombinationsAreIndependentAndCanBothRun()
    {
        using var root=new TemporaryDirectory();var paths=Paths(root.Path);var tgHandler=new RecordingHandler(request=>request.RequestUri!.AbsolutePath.EndsWith("ByGameName",StringComparison.Ordinal)?Json("{\"data\":{\"games\":[{\"id\":5,\"game_title\":\"Portal\"}]}}") : Json("{\"data\":{\"base_url\":{\"original\":\"https://cdn.example/\"},\"images\":{\"5\":[]}}}"));var sgHandler=new RecordingHandler(_=>Json("{\"success\":true,\"data\":[]}"));
        var tg=new TheGamesDbVisualProvider(new MemoryCredentials("tg"),new TheGamesDbApiClient(new HttpClient(tgHandler)),new TheGamesDbCandidateCatalog(paths));var sg=new SteamGridDbVisualProvider(new SteamMemoryCredentials("sg"),new SteamGridDbApiClient(new HttpClient(sgHandler)),new SteamGridDbCandidateCatalog(paths));
        await Task.WhenAll(tg.DiscoverAsync("Portal"),sg.DiscoverAsync("400","Portal"));Assert.Equal(2,tgHandler.Requests.Count);Assert.Equal(4,sgHandler.Requests.Count);
    }

    [Fact]
    public async Task DpapiCredentialIsLocalEncryptedIndependentAndRemovable()
    {
        if(!OperatingSystem.IsWindows())return;using var root=new TemporaryDirectory();var paths=Paths(root.Path);var store=new TheGamesDbCredentialStore(paths);const string secret="thegamesdb-secret-plain-text";await store.SaveAsync(secret);Assert.Equal(secret,await store.LoadAsync());var file=Directory.GetFiles(paths.ConfigDirectory,"thegamesdb-key.dat",SearchOption.AllDirectories).Single();Assert.DoesNotContain(secret,Encoding.UTF8.GetString(await File.ReadAllBytesAsync(file)));await store.DeleteAsync();Assert.Null(await store.LoadAsync());Assert.False(File.Exists(file));
    }

    [Fact]
    public void SettingsRemainSharedAndDiscoveryNeverAppliesManualArtwork()
    {
        var appRoot=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","SynCore.App"));var main=File.ReadAllText(Path.Combine(appRoot,"MainWindow.xaml"));var console=File.ReadAllText(Path.Combine(appRoot,"ConsoleShellView.xaml"));var wizard=File.ReadAllText(Path.Combine(appRoot,"AddGameWizardWindow.xaml.cs"));var settings=File.ReadAllText(Path.Combine(appRoot,"ScraperMultimediaSettingsView.xaml"));
        Assert.Contains("DesktopScraperSettings",main);Assert.Contains("ConsoleScraperSettings",console);Assert.Contains("Recomendado para fondos",settings);Assert.Contains("SteamGridDB",settings);Assert.Contains("draftMultimedia.RefreshAsync",wizard);Assert.DoesNotContain("theGamesDb.DiscoverAsync",wizard,StringComparison.Ordinal);
    }

    private static AppPaths Paths(string root){var paths=new AppPaths(false,explicitDataRoot:root);paths.EnsureDirectories();return paths;}
    private static HttpResponseMessage Json(string json)=>new(HttpStatusCode.OK){Content=new StringContent(json,Encoding.UTF8,"application/json")};
    private sealed class MemoryCredentials(string? key=null):ITheGamesDbCredentialStore{public Task<string?> LoadAsync(CancellationToken ct=default)=>Task.FromResult(key);public Task SaveAsync(string apiKey,CancellationToken ct=default){key=apiKey;return Task.CompletedTask;}public Task DeleteAsync(CancellationToken ct=default){key=null;return Task.CompletedTask;}}
    private sealed class SteamMemoryCredentials(string? key=null):ISteamGridDbCredentialStore{public Task<string?> LoadAsync(CancellationToken ct=default)=>Task.FromResult(key);public Task SaveAsync(string apiKey,CancellationToken ct=default){key=apiKey;return Task.CompletedTask;}public Task DeleteAsync(CancellationToken ct=default){key=null;return Task.CompletedTask;}}
    private sealed class RecordingHandler(Func<HttpRequestMessage,HttpResponseMessage> response):HttpMessageHandler{public List<string> Requests{get;}=[];protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){Requests.Add(request.RequestUri!.AbsolutePath);return Task.FromResult(response(request));}}
    private sealed class TemporaryDirectory:IDisposable{public TemporaryDirectory(){Path=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"gsh-tgdb-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path);}public string Path{get;}public void Dispose(){try{Directory.Delete(Path,true);}catch{}}}
}
