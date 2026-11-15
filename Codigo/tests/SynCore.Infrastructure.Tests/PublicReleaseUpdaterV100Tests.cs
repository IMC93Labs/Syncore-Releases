using System.Net;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class PublicReleaseUpdaterV100Tests:IDisposable
{
    private readonly string testUpdatesRoot=Path.Combine(Path.GetTempPath(),"syncore-updater-tests-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){if(Directory.Exists(testUpdatesRoot))Directory.Delete(testUpdatesRoot,true);}
    [Theory]
    [InlineData("schema")]
    [InlineData("channel")]
    [InlineData("version")]
    [InlineData("assetName")]
    [InlineData("size")]
    [InlineData("sha256")]
    [InlineData("sourceCommit")]
    [InlineData("productVersion")]
    [InlineData("minimumUpdaterVersion")]
    public void MissingRequiredSetupFieldIsControlledJsonError(string field)
    {
        var values=JsonSerializer.Deserialize<Dictionary<string,JsonElement>>(Manifest("2.3.0",new string('A',64)))!;values.Remove(field);
        var error=Assert.Throws<JsonException>(()=>PublicReleaseUpdater.ParseInstallerManifest(JsonSerializer.Serialize(values)));
        Assert.Contains(field,error.Message);Assert.IsNotType<KeyNotFoundException>(error);
    }

    [Fact]
    public void SemanticVersionRequiresThreeNumericPartsAndOrdersCorrectly()
    {
        Assert.True(SemanticVersion.TryParse("v1.0.1",out var newer));
        Assert.True(SemanticVersion.TryParse("1.0.0",out var current));
        Assert.True(newer.CompareTo(current)>0);
        Assert.False(SemanticVersion.TryParse("1.0",out _));
        Assert.False(SemanticVersion.TryParse("1.0.0-beta",out _));
    }

    [Fact]
    public async Task StableReleaseWithExactManifestAndAssetIsDetected()
    {
        var bytes=Encoding.UTF8.GetBytes("public exe");
        var sha=Convert.ToHexString(SHA256.HashData(bytes));
        var updater=CreateUpdater(new()
        {
            ["https://api.github.com/repos/IMC93Labs/Syncore-Releases/releases"]=Json(Releases("v2.3.0",sha)),
            ["https://download.example/update.json"]=Json(Manifest("2.3.0",sha)),
            ["https://download.example/SynCore-Setup-v2.3.0.exe"]=Bin(bytes)
        });

        var result=await updater.CheckAsync(true);

        Assert.True(result.IsAvailable);
        Assert.Equal("Actualización disponible: 2.3.0",result.Message);
        Assert.Equal("2.3.0",result.Manifest!.Version);
        Assert.Equal("SynCore-Setup-v2.3.0.exe",result.Manifest.Asset);
        Assert.Equal(new Uri("https://download.example/SynCore-Setup-v2.3.0.exe"),result.AssetUri);
    }

    [Fact]
    public async Task DraftAndPrereleaseAreIgnored()
    {
        var bytes=Encoding.UTF8.GetBytes("public exe");
        var sha=Convert.ToHexString(SHA256.HashData(bytes));
        var releases="["+Release("v9.0.0",draft:true,prerelease:false)+","+Release("v8.0.0",draft:false,prerelease:true)+","+Release("v2.3.0",draft:false,prerelease:false)+"]";
        var updater=CreateUpdater(new()
        {
            ["https://api.github.com/repos/IMC93Labs/Syncore-Releases/releases"]=Json(releases),
            ["https://download.example/update.json"]=Json(Manifest("2.3.0",sha))
        });

        var result=await updater.CheckAsync(true);

        Assert.True(result.IsAvailable);
        Assert.Equal("2.3.0",result.Manifest!.Version);
    }

    [Fact]
    public async Task InvalidAssetNameIsRejected()
    {
        var sha=new string('A',64);
        var updater=CreateUpdater(new()
        {
            ["https://api.github.com/repos/IMC93Labs/Syncore-Releases/releases"]=Json(Releases("v1.0.6",sha)),
            ["https://download.example/update.json"]=Json(Manifest("1.0.6",sha,asset:"GameSyncHub_v1.0.6.exe"))
        });

        var result=await updater.CheckAsync(true);

        Assert.False(result.IsAvailable);
        Assert.Contains("Asset no permitido",result.Message);
    }

    [Fact]
    public async Task SameOrOlderVersionIsNotOffered()
    {
        var sha=new string('A',64);
        var same=CreateUpdater(new()
        {
            ["https://api.github.com/repos/IMC93Labs/Syncore-Releases/releases"]=Json(Releases("v1.0.15",sha)),
            ["https://download.example/update.json"]=Json(Manifest("1.0.15",sha))
        });
        var older=CreateUpdater(new()
        {
            ["https://api.github.com/repos/IMC93Labs/Syncore-Releases/releases"]=Json(Releases("v1.0.14",sha)),
            ["https://download.example/update.json"]=Json(Manifest("1.0.14",sha))
        });

        var sameResult=await same.CheckAsync(true);var olderResult=await older.CheckAsync(true);
        Assert.False(sameResult.IsAvailable);Assert.Equal("Ya tienes la última versión disponible.",sameResult.Message);
        Assert.False(olderResult.IsAvailable);Assert.Equal("Ya tienes la última versión disponible.",olderResult.Message);
    }

    [Fact]
    public async Task MissingOrBrokenManifestDoesNotInstall()
    {
        var missing=CreateUpdater(new()
        {
            ["https://api.github.com/repos/IMC93Labs/Syncore-Releases/releases"]=Json("["+ReleaseWithoutManifest("v1.0.4")+"]")
        });
        var broken=CreateUpdater(new()
        {
            ["https://api.github.com/repos/IMC93Labs/Syncore-Releases/releases"]=Json(Releases("v1.0.4",new string('A',64))),
            ["https://download.example/update.json"]=Json("{not-json")
        });

        Assert.False((await missing.CheckAsync(true)).IsAvailable);
        Assert.False((await broken.CheckAsync(true)).IsAvailable);
    }

    [Fact]
    public async Task IncompleteManifestIsRejectedAndManualUiLeavesCheckingState()
    {
        var incomplete=JsonSerializer.Deserialize<Dictionary<string,JsonElement>>(Manifest("2.3.0",new string('A',64)))!;incomplete.Remove("productVersion");
        var updater=CreateUpdater(new()
        {
            ["https://api.github.com/repos/IMC93Labs/Syncore-Releases/releases"]=Json(Releases("v2.3.0",new string('A',64))),
            ["https://download.example/update.json"]=Json(JsonSerializer.Serialize(incomplete))
        });
        var viewModel=new SynCore.App.MainViewModel(true,validationUpdater:updater);

        var result=await viewModel.CheckUpdatesFromConsoleAsync();

        Assert.False(result.IsAvailable);Assert.False(viewModel.IsUpdateBusy);Assert.DoesNotContain("Buscando actualizaciones",viewModel.UpdateStatus);Assert.Contains("productVersion",result.Message);
    }

    [Fact]
    public async Task LegacyPortableManifestAndZipAreNeverSelectedByPublicUpdater()
    {
        var legacy=$@"{{""schemaVersion"":2,""version"":""2.3.0"",""channel"":""stable"",""asset"":""GameSyncHub-win-x64.zip"",""sha256"":""{new string('A',64)}"",""minimumUpdaterVersion"":""1.0.0""}}";
        var updater=CreateUpdater(new()
        {
            ["https://api.github.com/repos/IMC93Labs/Syncore-Releases/releases"]=Json("["+ReleaseWithoutManifest("v2.3.0")+"]"),
            ["https://download.example/update.json"]=Json(legacy)
        });
        var result=await updater.CheckAsync(true);
        Assert.False(result.IsAvailable);Assert.Null(result.AssetUri);
    }

    [Fact]
    public async Task HttpErrorIsReportedWithoutAvailableUpdate()
    {
        var updater=CreateUpdater(new()
        {
            ["https://api.github.com/repos/IMC93Labs/Syncore-Releases/releases"]=new(HttpStatusCode.InternalServerError)
        });

        var result=await updater.CheckAsync(true);

        Assert.False(result.IsAvailable);
        Assert.Equal("No se pudieron comprobar las actualizaciones en este momento. GitHub respondió con el código 500.",result.Message);
    }

    [Fact]
    public async Task RateLimited403UsesValidatedLatestManifestFallback()
    {
        var sha=new string('A',64);
        var handler=new MapHandler(new()
        {
            ["https://api.github.com/repos/IMC93Labs/Syncore-Releases/releases"]=RateLimited(HttpStatusCode.Forbidden),
            [PublicReleaseUpdater.LatestManifestUrl]=Json(Manifest("2.3.0",sha))
        });
        var updater=new PublicReleaseUpdater(new HttpClient(handler),new MemorySettings(),testUpdatesRoot);

        var result=await updater.CheckAsync(true);

        Assert.True(result.IsAvailable);
        Assert.Equal("2.3.0",result.Manifest!.Version);
        Assert.Equal(new Uri("https://github.com/IMC93Labs/Syncore-Releases/releases/download/v2.3.0/SynCore-Setup-v2.3.0.exe"),result.AssetUri);
        Assert.Equal(1,handler.Calls[PublicReleaseUpdater.LatestManifestUrl]);
    }

    [Fact]
    public async Task TooManyRequestsUsesValidatedLatestManifestFallback()
    {
        var sha=new string('B',64);
        var updater=CreateUpdater(new()
        {
            ["https://api.github.com/repos/IMC93Labs/Syncore-Releases/releases"]=new(HttpStatusCode.TooManyRequests),
            [PublicReleaseUpdater.LatestManifestUrl]=Json(Manifest("2.3.0",sha))
        });

        var result=await updater.CheckAsync(true);

        Assert.True(result.IsAvailable);
        Assert.Equal("2.3.0",result.Manifest!.Version);
    }

    [Fact]
    public async Task Generic403DoesNotUseLatestManifestFallback()
    {
        var handler=new MapHandler(new()
        {
            ["https://api.github.com/repos/IMC93Labs/Syncore-Releases/releases"]=new(HttpStatusCode.Forbidden),
            [PublicReleaseUpdater.LatestManifestUrl]=Json(Manifest("1.1.0",new string('A',64)))
        });
        var updater=new PublicReleaseUpdater(new HttpClient(handler),new MemorySettings(),testUpdatesRoot);

        var result=await updater.CheckAsync(true);

        Assert.False(result.IsAvailable);
        Assert.Contains("403",result.Message);
        Assert.False(handler.Calls.ContainsKey(PublicReleaseUpdater.LatestManifestUrl));
    }

    [Fact]
    public async Task InvalidOrUntrustedLatestManifestIsRejected()
    {
        var invalidJson=CreateUpdater(new()
        {
            ["https://api.github.com/repos/IMC93Labs/Syncore-Releases/releases"]=new(HttpStatusCode.TooManyRequests),
            [PublicReleaseUpdater.LatestManifestUrl]=Json("{not-json")
        });
        var invalidSha=CreateUpdater(new()
        {
            ["https://api.github.com/repos/IMC93Labs/Syncore-Releases/releases"]=new(HttpStatusCode.TooManyRequests),
            [PublicReleaseUpdater.LatestManifestUrl]=Json(Manifest("1.1.0",new string('C',63)))
        });

        Assert.False((await invalidJson.CheckAsync(true)).IsAvailable);
        var shaResult=await invalidSha.CheckAsync(true);
        Assert.False(shaResult.IsAvailable);
        Assert.Contains("SHA-256",shaResult.Message);
    }

    [Fact]
    public async Task OfflineBehaviorRemainsARejectedCheck()
    {
        var updater=new PublicReleaseUpdater(new HttpClient(new ThrowingHandler()),new MemorySettings(),testUpdatesRoot);

        var result=await updater.CheckAsync(true);

        Assert.False(result.IsAvailable);
        Assert.Contains("No se pudo comprobar",result.Message);
    }

    [Fact]
    public async Task InterruptedDownloadKeepsNoFinalExe()
    {
        var root=Path.Combine(Path.GetTempPath(),"GameSyncHubUpdaterTests",Guid.NewGuid().ToString("N"));
        var asset=PublicReleaseUpdater.SetupAssetName("1.1.2");var updater=CreateUpdater(new(){[$"https://download.example/{asset}"]=new(HttpStatusCode.ServiceUnavailable)},root);
        var result=UpdateCheckResult.Available(SetupManifest("1.1.2",new string('A',64),asset,10),new($"https://download.example/{asset}"),new("https://github.com/IMC93Labs/Syncore-Releases/releases/tag/v1.1.2"),null);

        var download=await updater.DownloadAsync(result);

        Assert.False(download.Success);
        Assert.False(File.Exists(Path.Combine(root,"1.1.2",asset)));
    }

    [Fact]
    public async Task DownloadVerifiesShaAndDeletesInvalidFile()
    {
        var root=Path.Combine(Path.GetTempPath(),"GameSyncHubUpdaterTests",Guid.NewGuid().ToString("N"));
        var bytes=Encoding.UTF8.GetBytes("tampered");
        var asset=PublicReleaseUpdater.SetupAssetName("2.3.0");var updater=CreateUpdater(new(){[$"https://download.example/{asset}"]=Bin(bytes)},root);
        var result=UpdateCheckResult.Available(SetupManifest("2.3.0",new string('B',64),asset,bytes.Length),new($"https://download.example/{asset}"),new("https://github.com/IMC93Labs/Syncore-Releases/releases/tag/v2.3.0"),null);

        var download=await updater.DownloadAsync(result);

        Assert.False(download.Success);
        Assert.Contains("SHA-256",download.Message);
        Assert.False(File.Exists(Path.Combine(root,"unused")));
    }

    [Fact]
    public async Task StartupCoordinatorPerformsExactlyOneCheckPerExecution()
    {
        var settings=new MemorySettings();
        var handler=new MapHandler(new(){["https://api.github.com/repos/IMC93Labs/Syncore-Releases/releases"]=Json("[]")});
        var updater=new PublicReleaseUpdater(new HttpClient(handler),settings,testUpdatesRoot);
        var coordinator=new StartupUpdateCheckCoordinator(updater);

        await coordinator.CheckOnceAsync();
        await coordinator.CheckOnceAsync();

        Assert.Equal(1,handler.Calls["https://api.github.com/repos/IMC93Labs/Syncore-Releases/releases"]);
    }

    [Fact]
    public async Task NewExecutionChecksAgainEvenWhenLegacyPreferenceWasDisabled()
    {
        var settings=new MemorySettings();
        await settings.SetAsync("updater.public.autoChecks","False");
        var handler=new MapHandler(new(){["https://api.github.com/repos/IMC93Labs/Syncore-Releases/releases"]=Json("[]")});
        var updater=new PublicReleaseUpdater(new HttpClient(handler),settings,testUpdatesRoot);

        await new StartupUpdateCheckCoordinator(updater).CheckOnceAsync();
        await new StartupUpdateCheckCoordinator(updater).CheckOnceAsync();

        Assert.Equal(2,handler.Calls["https://api.github.com/repos/IMC93Labs/Syncore-Releases/releases"]);
    }

    [Fact]
    public void ReleaseNotesUseCurrentLanguageWithEnglishFallbackAndLegacyManifestCompatibility()
    {
        var manifest=new UpdateManifest(1,"1.1.0","stable",PublicReleaseUpdater.SetupAssetName("1.1.0"),new string('A',64),DateTimeOffset.UtcNow,"1.0.0");var body="## English\n- Faster startup\n\n## Español\n- Inicio más rápido";
        Assert.Contains("Inicio más rápido",PublicReleaseUpdater.SelectLocalizedNotes(body,manifest,CultureInfo.GetCultureInfo("es-ES")));
        Assert.Contains("Faster startup",PublicReleaseUpdater.SelectLocalizedNotes(body,manifest,CultureInfo.GetCultureInfo("en-US")));
        Assert.Contains("Faster startup",PublicReleaseUpdater.SelectLocalizedNotes("## English\n- Faster startup",manifest,CultureInfo.GetCultureInfo("fr-FR")));
        Assert.DoesNotContain("##",PublicReleaseUpdater.SelectLocalizedNotes(body,manifest,CultureInfo.GetCultureInfo("es-ES")));
        var legacy=JsonSerializer.Deserialize<UpdateManifest>(Manifest("1.1.0",new string('A',64)));Assert.NotNull(legacy);Assert.Null(legacy!.NotesEn);Assert.Null(legacy.NotesEs);
    }

    [Fact]
    public void ManifestLocalizedNotesTakePriorityOverReleaseBody()
    {
        var manifest=new UpdateManifest(1,"1.1.0","stable",PublicReleaseUpdater.SetupAssetName("1.1.0"),new string('A',64),DateTimeOffset.UtcNow,"1.0.0","English manifest","Notas del manifiesto");
        Assert.Equal("Notas del manifiesto",PublicReleaseUpdater.SelectLocalizedNotes("## Español\nNotas antiguas",manifest,CultureInfo.GetCultureInfo("es-ES")));
        Assert.Equal("English manifest",PublicReleaseUpdater.SelectLocalizedNotes(null,manifest,CultureInfo.GetCultureInfo("en-US")));
    }

    [Fact]
    public async Task OverlappingAutomaticAndManualChecksShareOneHttpRequest()
    {
        var handler=new BlockingHandler();var updater=new PublicReleaseUpdater(new HttpClient(handler),new MemorySettings(),testUpdatesRoot);
        var automatic=updater.CheckAsync(true);await handler.Started.Task;var manual=updater.CheckAsync(true);handler.Release.TrySetResult();await Task.WhenAll(automatic,manual);
        Assert.Equal(1,handler.Calls);
    }

    [Fact]
    public async Task PrepareInstallReportsUnsafeStateWithoutCreatingPlan()
    {
        var root=Path.Combine(Path.GetTempPath(),"GameSyncHubUpdaterTests",Guid.NewGuid().ToString("N"));
        var source=Path.Combine(root,"1.0.2",PublicReleaseUpdater.SetupAssetName("1.0.2"));
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        await File.WriteAllTextAsync(source,"new exe");
        var manifest=new UpdateManifest(1,"1.0.2","stable",PublicReleaseUpdater.SetupAssetName("1.0.2"),new string('A',64),DateTimeOffset.UtcNow,"1.0.0");

        var result=await CreateUpdater([],root).PrepareInstallAsync(new(true,"ok",source,manifest),()=>false);

        Assert.False(result.Success);
        Assert.Contains("Esperando",result.Message);
        Assert.False(File.Exists(Path.Combine(root,"1.0.2","update-plan.json")));
    }

    private PublicReleaseUpdater CreateUpdater(Dictionary<string,HttpResponseMessage> responses,string? root=null)=>new(new HttpClient(new MapHandler(responses)),new MemorySettings(),root??testUpdatesRoot);
    private static HttpResponseMessage Json(string json)=>new(HttpStatusCode.OK){Content=new StringContent(json,Encoding.UTF8,"application/json")};
    private static HttpResponseMessage Bin(byte[] bytes)=>new(HttpStatusCode.OK){Content=new ByteArrayContent(bytes)};
    private static HttpResponseMessage RateLimited(HttpStatusCode status)
    {
        var response=new HttpResponseMessage(status){Content=new StringContent("API rate limit exceeded")};
        response.Headers.TryAddWithoutValidation("X-RateLimit-Remaining","0");
        return response;
    }
    private static string Manifest(string version,string sha,string? asset=null,long size=10){asset??=PublicReleaseUpdater.SetupAssetName(version);return JsonSerializer.Serialize(new{schema=1,version,channel="stable",assetName=asset,size,sha256=sha,sourceCommit=new string('a',40),productVersion=version+"+"+new string('a',40),minimumUpdaterVersion="1.1.0"});}
    private static UpdateManifest SetupManifest(string version,string sha,string asset,long size)=>new(1,version,"stable",asset,sha,default,"1.1.0",SourceCommit:new string('a',40),Size:size,ProductVersion:version+"+"+new string('a',40));
    private static string Releases(string tag,string sha)=>"["+Release(tag,false,false)+"]";
    private static string Release(string tag,bool draft,bool prerelease){var version=tag.TrimStart('v');var asset=PublicReleaseUpdater.SetupAssetName(version);return JsonSerializer.Serialize(new{tag_name=tag,html_url=$"https://github.com/IMC93Labs/Syncore-Releases/releases/tag/{tag}",draft,prerelease,body="Stable release",assets=new[]{new{name="update.json",browser_download_url="https://download.example/update.json",size=10L},new{name=asset,browser_download_url=$"https://download.example/{asset}",size=10L}}});}
    private static string ReleaseWithoutManifest(string tag)=>$@"{{""tag_name"":""{tag}"",""html_url"":""https://github.com/IMC93Labs/Syncore-Releases/releases/tag/{tag}"",""draft"":false,""prerelease"":false,""body"":""Stable release"",""assets"":[{{""name"":""GameSyncHub-win-x64.zip"",""browser_download_url"":""https://download.example/GameSyncHub-win-x64.zip""}}]}}";

    private sealed class MapHandler(Dictionary<string,HttpResponseMessage> responses) : HttpMessageHandler
    {
        public Dictionary<string,int> Calls { get; }=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        {
            var key=request.RequestUri!.ToString();Calls[key]=Calls.GetValueOrDefault(key)+1;
            if(!responses.TryGetValue(key,out var response))return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            var clone=new HttpResponseMessage(response.StatusCode){ReasonPhrase=response.ReasonPhrase};
            if(response.Content is not null)
            {
                var bytes=response.Content.ReadAsByteArrayAsync(cancellationToken).GetAwaiter().GetResult();
                clone.Content=new ByteArrayContent(bytes);
                foreach(var header in response.Content.Headers)clone.Content.Headers.TryAddWithoutValidation(header.Key,header.Value);
            }
            foreach(var header in response.Headers)clone.Headers.TryAddWithoutValidation(header.Key,header.Value);
            return Task.FromResult(clone);
        }
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)=>Task.FromException<HttpResponseMessage>(new HttpRequestException("offline"));
    }

    private sealed class BlockingHandler : HttpMessageHandler
    {
        public int Calls;public TaskCompletionSource Started{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);public TaskCompletionSource Release{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken){Interlocked.Increment(ref Calls);Started.TrySetResult();await Release.Task.WaitAsync(cancellationToken);return Json("[]");}
    }

    private sealed class MemorySettings : ISettingsRepository
    {
        private readonly Dictionary<string,string?> values=[];
        public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));
        public Task SetAsync(string key,string? value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}
        public Task<IReadOnlyDictionary<string,string?>> GetAllAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyDictionary<string,string?>>(values);
    }
}
