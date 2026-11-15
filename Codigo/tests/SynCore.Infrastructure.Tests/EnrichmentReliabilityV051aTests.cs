using SynCore.Core;
using SynCore.Infrastructure;
using System.Drawing;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class EnrichmentReliabilityV051aTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v051a-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task SameSelectedCandidateIsStableTenTimesAndDetailsUseItsAppId()
    {
        var handler=new DelegateHandler((request,_,_)=>Task.FromResult(ResponseFor(request,"Ace Combat 7","Vuela por el cielo con tu escuadrón.")));var assistant=new GameMetadataAssistant([Provider(handler)]);using var comparison=new GameCandidateComparisonService(assistant);var candidate=new GameCandidate{SuggestedName="ACE COMBAT 7",ProviderId="steam-public",ExternalId="502500"};
        for(var attempt=0;attempt<10;attempt++){var result=await comparison.SelectAsync(candidate);Assert.Equal("502500",result!.Metadata!.ExternalId);Assert.Equal("Ace Combat 7",result.Metadata.OfficialTitle);}
        Assert.Single(handler.Urls,url=>url.Contains("appdetails",StringComparison.Ordinal));Assert.Contains("appids=502500",handler.Urls.Single(url=>url.Contains("appdetails",StringComparison.Ordinal)));Assert.DoesNotContain(handler.Urls,url=>url.Contains("Ace7Game",StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task TimeoutRetriesAndKeepsValidCdnPartialResult()
    {
        var handler=new DelegateHandler(async(request,_,ct)=>{if(request.RequestUri!.AbsoluteUri.Contains("appdetails")){await Task.Delay(TimeSpan.FromSeconds(2),ct);}return Image(request.RequestUri!.AbsoluteUri);});var progress=new InlineProgress<MetadataLookupProgress>();var provider=Provider(handler,TimeSpan.FromMilliseconds(20));
        var metadata=Assert.IsType<GameMetadata>(await provider.GetDetailsAsync("502500",progress));
        Assert.Null(metadata.OfficialTitle);Assert.NotNull(metadata.CoverPath);Assert.Equal(3,handler.Urls.Count(url=>url.Contains("appdetails",StringComparison.Ordinal)));Assert.Contains(progress.Values,value=>value.Stage==MetadataLookupStage.Retrying);
    }

    [Theory][InlineData(429)][InlineData(500)][InlineData(503)]
    public async Task RateLimitAndServerErrorsRetryThenRecover(int status)
    {
        var detailsCalls=0;var handler=new DelegateHandler((request,_,_)=>{if(request.RequestUri!.AbsoluteUri.Contains("appdetails")&&++detailsCalls<3)return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status));return Task.FromResult(ResponseFor(request,"Recuperado","Explora el mundo con tu equipo en esta aventura."));});var progress=new InlineProgress<MetadataLookupProgress>();var metadata=await Provider(handler).GetDetailsAsync("42",progress);
        Assert.NotNull(metadata);Assert.Equal(3,detailsCalls);Assert.Contains(progress.Values,value=>value.Stage==MetadataLookupStage.Retrying);
    }

    [Fact]
    public async Task TransientEmptyResponseIsNotCachedAsDefinitiveAbsence()
    {
        var detailsCalls=0;var handler=new DelegateHandler((request,_,_)=>{if(request.RequestUri!.AbsoluteUri.Contains("appdetails")&&++detailsCalls<=2)return Task.FromResult(Json("{\"42\":{\"success\":false}}"));return Task.FromResult(ResponseFor(request,"Disponible","Explora el mundo con tu equipo en esta aventura."));});var assistant=new GameMetadataAssistant([Provider(handler)]);var candidate=new GameCandidate{ProviderId="steam-public",ExternalId="42",SuggestedName="Disponible"};
        var partial=Assert.IsType<GameMetadata>(await assistant.GetDetailsAsync(candidate));Assert.Null(partial.OfficialTitle);Assert.NotNull(partial.CoverPath);var recovered=await assistant.GetDetailsAsync(candidate);Assert.NotNull(recovered);Assert.Equal("Disponible",recovered.OfficialTitle);Assert.Equal(3,detailsCalls);
    }

    [Fact]
    public async Task ValidDiskAndMemoryCachesAvoidRepeatedDownloads()
    {
        var handler=new DelegateHandler((request,_,_)=>Task.FromResult(ResponseFor(request,"Cacheado","Explora el mundo con tu equipo en esta aventura.")));var paths=new AppPaths(false,root);var provider=new SteamPublicMetadataProvider(new HttpClient(handler),paths,TimeSpan.FromMilliseconds(100),TimeSpan.Zero,3,NoDelay);var candidate=new GameCandidate{ProviderId="steam-public",ExternalId="42",SuggestedName="Cacheado"};var assistant=new GameMetadataAssistant([provider]);
        var first=await assistant.GetDetailsAsync(candidate);var requestCount=handler.Urls.Count;var second=await assistant.GetDetailsAsync(candidate);Assert.Same(first,second);Assert.Equal(requestCount,handler.Urls.Count);
        var offline=new DelegateHandler((_,_,_)=>throw new HttpRequestException("offline"));var cached=await new SteamPublicMetadataProvider(new HttpClient(offline),paths,TimeSpan.FromMilliseconds(20),TimeSpan.Zero,3,NoDelay).GetDetailsAsync("42");Assert.NotNull(cached);Assert.Empty(offline.Urls);Assert.Equal(first!.CoverPath,cached.CoverPath);
    }

    [Fact]
    public async Task CoverSurvivesMissingDescriptionAndProvenanceIsAvailable()
    {
        var handler=new DelegateHandler((request,_,_)=>Task.FromResult(ResponseFor(request,"Parcial",null)));var metadata=await Provider(handler).GetDetailsAsync("42");
        Assert.NotNull(metadata);Assert.NotNull(metadata.CoverPath);Assert.Null(metadata.Description);Assert.Null(metadata.DescriptionLanguage);Assert.Equal("steam-public",metadata.ProviderId);Assert.Equal("42",metadata.ExternalId);Assert.StartsWith("https://",metadata.CoverSourceUrl);Assert.StartsWith("https://store.steampowered.com/api/appdetails",metadata.DescriptionSourceUrl);
    }

    [Fact]
    public async Task SpanishDescriptionReportsActualLanguageAndImageOrigins()
    {
        var metadata=await Provider(new DelegateHandler((request,_,_)=>Task.FromResult(ResponseFor(request,"Español","Explora el mundo con tu equipo y descubre los secretos del juego.")))).GetDetailsAsync("42");
        Assert.Equal("es",metadata!.DescriptionLanguage);Assert.StartsWith("https://",metadata.CoverSourceUrl);Assert.StartsWith("https://",metadata.BackgroundSourceUrl);
    }

    [Fact]
    public async Task ChangingCandidateCancelsOldRequestAndOldResultCannotWin()
    {
        var provider=new DelayedProvider();using var service=new GameCandidateComparisonService(new GameMetadataAssistant([provider]));var old=service.SelectAsync(new GameCandidate{SuggestedName="Anterior",ProviderId="delayed",ExternalId="old"});await Task.Delay(15);var current=service.SelectAsync(new GameCandidate{SuggestedName="Actual",ProviderId="delayed",ExternalId="new"});
        Assert.Null(await old);var selected=await current;Assert.Equal("new",selected!.Candidate.ExternalId);Assert.Equal("new",selected.Metadata!.ExternalId);Assert.True(provider.OldCancelled);
    }

    [Fact]
    public void WizardUsesAccurateNetworkNotFoundPartialAndRetryStates()
    {
        var code=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App","AddGameWizardWindow.xaml.cs"));foreach(var state in new[]{"Buscando información…","Reintentando conexión…","Información parcial encontrada","Steam no devolvió información para este candidato","No se pudo conectar. Puedes reintentar."})Assert.Contains(state,code);Assert.Contains("comparison.SelectAsync(candidate,progress)",code);Assert.Contains("comparison.RetryAsync(confirmedCandidate,progress)",code);Assert.DoesNotContain("assistant.SearchAsync(candidate.SuggestedName",code);
    }

    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
    private SteamPublicMetadataProvider Provider(HttpMessageHandler handler,TimeSpan? timeout=null)=>new(new HttpClient(handler),new AppPaths(false,Path.Combine(root,Guid.NewGuid().ToString("N"))),timeout??TimeSpan.FromMilliseconds(100),TimeSpan.Zero,3,NoDelay);
    private static Task NoDelay(TimeSpan _,CancellationToken ct){ct.ThrowIfCancellationRequested();return Task.CompletedTask;}
    private static HttpResponseMessage ResponseFor(HttpRequestMessage request,string title,string? description)
    {
        var url=request.RequestUri!.AbsoluteUri;if(!url.Contains("appdetails",StringComparison.Ordinal))return Image(url);var descriptionJson=description is null?"":$",\"short_description\":\"{description}\"";return Json($"{{\"42\":{{\"success\":true,\"data\":{{\"name\":\"{title}\"{descriptionJson},\"header_image\":\"https://cdn.test/header.jpg\",\"background_raw\":\"https://cdn.test/background.jpg\"}}}},\"502500\":{{\"success\":true,\"data\":{{\"name\":\"{title}\"{descriptionJson},\"header_image\":\"https://cdn.test/header.jpg\",\"background_raw\":\"https://cdn.test/background.jpg\"}}}}}}");
    }
    private static HttpResponseMessage Json(string value)=>new(HttpStatusCode.OK){Content=new StringContent(value,Encoding.UTF8,"application/json")};
    private static HttpResponseMessage Image(string url){var portrait=url.Contains("library_600x900",StringComparison.Ordinal);var width=portrait?300:1200;var height=portrait?450:700;using var bitmap=new Bitmap(width,height);using var graphics=Graphics.FromImage(bitmap);graphics.Clear(Color.DarkSlateBlue);for(var x=0;x<width;x+=32)graphics.FillRectangle(x%64==0?Brushes.White:Brushes.DarkOrange,x,0,Math.Min(16,width-x),height);using var stream=new MemoryStream();bitmap.Save(stream,System.Drawing.Imaging.ImageFormat.Jpeg);var content=new ByteArrayContent(stream.ToArray());content.Headers.ContentType=new MediaTypeHeaderValue("image/jpeg");return new HttpResponseMessage(HttpStatusCode.OK){Content=content};}
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}

    private sealed class DelegateHandler(Func<HttpRequestMessage,int,CancellationToken,Task<HttpResponseMessage>> callback):HttpMessageHandler
    {
        private int count;public List<string> Urls { get; }=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken){Urls.Add(request.RequestUri!.AbsoluteUri);return callback(request,Interlocked.Increment(ref count),cancellationToken);}
    }
    private sealed class InlineProgress<T>:IProgress<T>{public List<T> Values { get; }=[];public void Report(T value)=>Values.Add(value);}
    private sealed class DelayedProvider:IGameMetadataProvider
    {
        public string ProviderId=>"delayed";public bool OldCancelled { get; private set; }
        public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameCandidate>>([]);
        public async Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default){try{await Task.Delay(externalId=="old"?300:5,ct);}catch(OperationCanceledException){if(externalId=="old")OldCancelled=true;throw;}return new GameMetadata{OfficialTitle=externalId,ProviderId=ProviderId,ExternalId=externalId};}
    }
}
