using SynCore.Core;
using SynCore.Infrastructure;
using System.Drawing;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DirectAppIdResilienceFixV056fTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v056f-"+Guid.NewGuid().ToString("N"));

    [Theory][InlineData(DetailFailure.Empty)][InlineData(DetailFailure.Html)][InlineData(DetailFailure.SuccessFalse)]
    public async Task WikidataIdentityRemainsCandidateWhenAppDetailsIsUnusable(DetailFailure failure)
    {
        var steam=new FailingDetailsSteam(failure);var assistant=new GameMetadataAssistant([steam],wikidataResolver:new Wiki());var result=await assistant.SearchWithContextAsync("Grand Theft Auto V Legacy",Context());var candidate=Assert.Single(result.Candidates,value=>value.ExternalId=="271590");
        Assert.Equal("Grand Theft Auto V",candidate.SuggestedName);var metadata=Assert.IsType<GameMetadata>(await assistant.GetDetailsAsync(candidate));Assert.Equal("271590",metadata.ExternalId);Assert.Equal("Rockstar North",metadata.Developer);Assert.Equal("Resumen español desde Wikipedia.",metadata.Description);
    }

    [Fact] public async Task StorePageCdnAndWikipediaEnrichKnownAppIdWhenAppDetailsFails()
    {
        var handler=new ResilientSteamHandler();var provider=new SteamPublicMetadataProvider(new HttpClient(handler),new AppPaths(false,root),TimeSpan.FromSeconds(1),TimeSpan.Zero,1,NoDelay);var metadata=Assert.IsType<GameMetadata>(await provider.GetDetailsAsync("271590"));
        Assert.Equal("Grand Theft Auto V Legacy",metadata.OfficialTitle);Assert.Equal("271590",metadata.ExternalId);Assert.Equal("Rockstar North",metadata.Developer);Assert.Equal("Rockstar Games",metadata.Publisher);Assert.Equal("es",metadata.DescriptionLanguage);Assert.Equal("Descripción española recuperada desde Wikipedia.",metadata.Description);Assert.True(File.Exists(metadata.CoverPath));Assert.True(File.Exists(metadata.BackgroundPath));Assert.Contains("271590",metadata.CoverSourceUrl);Assert.Contains("271590",metadata.BackgroundSourceUrl);Assert.Contains(handler.Urls,value=>value.Contains("/app/271590/",StringComparison.Ordinal));Assert.Contains(handler.Urls,value=>value.Contains("library_600x900",StringComparison.Ordinal));Assert.Contains(handler.Urls,value=>value.Contains("library_hero",StringComparison.Ordinal));
    }

    [Fact] public async Task OneProviderFailureDoesNotBecomeGlobalFailureWhenIdentityIsUsable()
    {
        var assistant=new GameMetadataAssistant([new FailingSearchSteam()],wikidataResolver:new Wiki());var result=await assistant.SearchWithContextAsync("Grand Theft Auto V Legacy",Context());Assert.Equal(1,result.OnlineResultCount);Assert.Contains(result.Candidates,value=>value.ExternalId=="271590");
    }

    [Fact] public async Task ManualLegacyKeepsEnhancedAsIndependentCandidate()
    {
        var assistant=new GameMetadataAssistant([new FailingDetailsSteam(DetailFailure.Empty,includeEnhanced:true)],wikidataResolver:new Wiki());var result=await assistant.SearchWithContextAsync("Grand Theft Auto V Legacy",Context());var ids=result.Candidates.Where(value=>value.IsRemoteCandidate).Select(value=>value.ExternalId).ToArray();Assert.Contains("271590",ids);Assert.Contains("3240220",ids);Assert.Equal(2,ids.Distinct().Count());
    }

    [Fact] public async Task TemporaryDetailFailureIsNotCachedAsPermanentAbsence()
    {
        var steam=new RecoveringSteam();var assistant=new GameMetadataAssistant([steam],wikidataResolver:new Wiki());var candidate=(await assistant.SearchWithContextAsync("Grand Theft Auto V Legacy",Context())).Candidates.First(value=>value.ExternalId=="271590");var partial=Assert.IsType<GameMetadata>(await assistant.GetDetailsAsync(candidate));Assert.Equal("Grand Theft Auto V",partial.OfficialTitle);var recovered=Assert.IsType<GameMetadata>(await assistant.GetDetailsAsync(candidate));Assert.Equal("Grand Theft Auto V Legacy",recovered.OfficialTitle);Assert.Equal(2,steam.DetailCalls);
    }

    private static GameCandidate Context()=>new(){SuggestedName="GTA V Legacy",ProductName="Grand Theft Auto V Legacy",FileDescription="Grand Theft Auto V Legacy",CompanyName="Rockstar Games",SourcePath=@"C:\Games\GTA V\GTA5.exe",ResolvedTarget=@"C:\Games\GTA V\GTA5.exe"};
    private static WikidataGameIdentity Identity()=>new("QGTA5","271590","Grand Theft Auto V",["GTA V"],"Rockstar North","Rockstar Games",new DateTimeOffset(2013,9,17,0,0,0,TimeSpan.Zero),["Windows"],"Resumen español desde Wikipedia.","https://es.wikipedia.org/wiki/Grand_Theft_Auto_V",120);
    private static Task NoDelay(TimeSpan _,CancellationToken ct){ct.ThrowIfCancellationRequested();return Task.CompletedTask;}
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    public enum DetailFailure{Empty,Html,SuccessFalse}
    private sealed class Wiki:IWikidataGameIdentityResolver{public Task<WikidataGameIdentity?> ResolveAsync(IReadOnlyList<string> queries,string? companyName,int? year,CancellationToken ct=default)=>Task.FromResult<WikidataGameIdentity?>(Identity());}
    private sealed class FailingDetailsSteam(DetailFailure failure,bool includeEnhanced=false):IGameMetadataProvider
    {
        public string ProviderId=>"steam-public";public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameCandidate>>(includeEnhanced?[new(){SuggestedName="Grand Theft Auto V Enhanced",ProviderId=ProviderId,ExternalId="3240220",MatchScore=.65}]:[]);
        public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default)=>failure switch{DetailFailure.Empty=>Task.FromResult<GameMetadata?>(null),DetailFailure.Html=>Task.FromException<GameMetadata?>(new MetadataProviderException(MetadataFailureKind.InvalidResponse,"HTML inesperado")),_=>Task.FromResult<GameMetadata?>(null)};
    }
    private sealed class RecoveringSteam:IGameMetadataProvider
    {
        public string ProviderId=>"steam-public";public int DetailCalls{get;private set;}public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameCandidate>>([]);public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default){DetailCalls++;if(DetailCalls==1)throw new MetadataProviderException(MetadataFailureKind.Timeout,"Temporal");return Task.FromResult<GameMetadata?>(new(){OfficialTitle="Grand Theft Auto V Legacy",ProviderId=ProviderId,ExternalId=externalId,CoverPath="cover-271590"});}
    }
    private sealed class FailingSearchSteam:IGameMetadataProvider
    {
        public string ProviderId=>"steam-public";public Task<IReadOnlyList<GameCandidate>> SearchAsync(string query,CancellationToken ct=default)=>throw new MetadataProviderException(MetadataFailureKind.Network,"Steam Search no disponible");public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default)=>throw new MetadataProviderException(MetadataFailureKind.Network,"AppDetails no disponible");
    }
    private sealed class ResilientSteamHandler:HttpMessageHandler
    {
        public List<string> Urls{get;}=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            var url=request.RequestUri!.AbsoluteUri;Urls.Add(url);if(url.Contains("appdetails",StringComparison.Ordinal))return Text("<html>upstream failure</html>","text/html");if(url.Contains("/app/271590/",StringComparison.Ordinal))return Text("<html><div class=\"apphub_AppName\">Grand Theft Auto V Legacy</div><b>Developer:</b><a>Rockstar North</a><b>Publisher:</b><a>Rockstar Games</a><div class=\"game_description_snippet\">The game returns with improved compatibility for your computer.</div><meta property=\"og:image\" content=\"https://cdn.test/271590/header.jpg\"></html>","text/html");if(url.Contains("wikipedia.org",StringComparison.Ordinal))return Text("{\"query\":{\"pages\":{\"1\":{\"extract\":\"Descripción española recuperada desde Wikipedia.\"}}}}","application/json");if(url.Contains("library_600x900",StringComparison.Ordinal))return Image(600,900);if(url.Contains("library_hero",StringComparison.Ordinal))return Image(1920,1080);return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
        private static Task<HttpResponseMessage> Text(string value,string media)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(value,Encoding.UTF8,media)});
        private static Task<HttpResponseMessage> Image(int width,int height){using var bitmap=new Bitmap(width,height);using var graphics=Graphics.FromImage(bitmap);graphics.Clear(Color.DarkSlateBlue);for(var x=0;x<width;x+=32)graphics.FillRectangle(x%64==0?Brushes.White:Brushes.DarkOrange,x,0,16,height);using var stream=new MemoryStream();bitmap.Save(stream,System.Drawing.Imaging.ImageFormat.Jpeg);var content=new ByteArrayContent(stream.ToArray());content.Headers.ContentType=new MediaTypeHeaderValue("image/jpeg");return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=content});}
    }
}
