using SynCore.Core;
using SynCore.Infrastructure;
using System.Drawing;
using System.Net;
using System.Text;
using Xunit;
#pragma warning disable CA1416

namespace SynCore.Infrastructure.Tests;

public sealed class AddGameDiscoveryQualityV055Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v055-"+Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData("Project CARS 3","Project CARS 3","Project CARS 3")]
    [InlineData("MGSDelta.exe","","MGS Delta")]
    [InlineData("RDR2.exe","Red Dead Redemption 2","Red Dead Redemption 2")]
    public void QueriesUseMetadataFolderExeAndNormalizedVariants(string exe,string product,string expected)
    {
        var analysis=new GameCandidate{SuggestedName=Path.GetFileNameWithoutExtension(exe),ProductName=product,FileDescription=product,ResolvedTarget=Path.Combine("C:\\Games",string.IsNullOrWhiteSpace(product)?"Metal Gear Solid Delta Snake Eater":product,exe)};
        var queries=new GameMetadataAssistant([]).BuildSearchQueries(analysis);Assert.Contains(expected,queries,StringComparer.OrdinalIgnoreCase);if(!string.IsNullOrWhiteSpace(product))Assert.Equal(product,queries[0]);
    }

    [Fact]
    public void KnownExecutableAliasesProduceDiscoverableSteamTitles()
    {
        var assistant=new GameMetadataAssistant([]);var mgs=assistant.BuildSearchQueries(new(){SuggestedName="MGSDelta",ResolvedTarget=Path.Combine("C:\\Games","Unknown","MGSDelta.exe")});var rdr=assistant.BuildSearchQueries(new(){SuggestedName="RDR2",ResolvedTarget=Path.Combine("C:\\Games","Unknown","RDR2.exe")});Assert.Contains("Metal Gear Solid Delta",mgs,StringComparer.OrdinalIgnoreCase);Assert.Contains("Red Dead Redemption 2",rdr,StringComparer.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Project CARS 3","958400","Project CARS 3")]
    [InlineData("Metal Gear Solid Delta Snake Eater","2417610","METAL GEAR SOLID Δ: SNAKE EATER")]
    public async Task PublicFallbackKeepsStableAppId(string query,string appId,string title)
    {
        var provider=new FallbackFixture(query,appId,title);var result=await new GameMetadataAssistant([provider]).SearchWithStatusAsync(query);var candidate=result.Candidates.First();Assert.Equal(appId,candidate.ExternalId);var details=await new GameMetadataAssistant([provider]).GetDetailsAsync(candidate);Assert.Equal(appId,details!.ExternalId);Assert.True(provider.FallbackCalled);
    }

    [Fact]
    public async Task SteamFallbackParsesSuggestionAndHeroBelongsToSelectedAppId()
    {
        var handler=new SteamHttpFixture();var provider=new SteamPublicMetadataProvider(new HttpClient(handler),new AppPaths(false,root),TimeSpan.FromSeconds(2));var candidate=Assert.Single(await provider.SearchFallbackAsync("Project CARS 3"));Assert.Equal("958400",candidate.ExternalId);
        var metadata=Assert.IsType<GameMetadata>(await provider.GetDetailsAsync(candidate.ExternalId!));Assert.Equal("958400",metadata.ExternalId);Assert.Contains("/958400/library_hero_2x.jpg",metadata.BackgroundSourceUrl);Assert.Equal("es",metadata.DescriptionLanguage);Assert.True(File.Exists(metadata.LogoPath));
    }

    [Fact]
    public void FinalizationKeepsOneManualFiltersOnlySuccessfulEmptyAndPrefersSpanishOnTie()
    {
        var english=Remote("1",.9,CandidateDetailsLoadState.Loaded,"cover",null,"en");var spanish=Remote("2",.9,CandidateDetailsLoadState.Loaded,"cover",null,"es");var empty=Remote("3",.8,CandidateDetailsLoadState.Loaded,null,null,null);var network=Remote("4",.7,CandidateDetailsLoadState.Failed,null,null,null);var manual=new GameCandidate{SuggestedName="Local",IsManualConfiguration=true};
        var result=CandidateQualityFilter.Finalize([english,spanish,manual,empty,network,new(){SuggestedName="Otro",IsManualConfiguration=true}]);Assert.Equal(["2","1","4"],result.Where(value=>value.IsRemoteCandidate).Select(value=>value.ExternalId));Assert.Single(result,value=>value.IsManualConfiguration);Assert.Equal("Configurar manualmente",result[^1].DisplayName);
    }

    [Fact]
    public void HeroQualityRejectsDarkAndLowResolutionAndScoresDetailedHero()
    {
        Assert.False(SteamArtworkQuality.TryMeasure(Image(600,300,false),out _));Assert.False(SteamArtworkQuality.TryMeasure(Image(1280,720,false),out _));Assert.True(SteamArtworkQuality.TryMeasure(Image(1920,1080,true),out var score));Assert.True(score>0);
    }

    [Fact]
    public void WizardAutoSelectsRemoteAndUpdatesPanelWithoutClick()
    {
        var code=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App","AddGameWizardWindow.xaml.cs"));var xaml=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App","AddGameWizardWindow.xaml"));Assert.Contains("listed.FirstOrDefault(candidate=>candidate.IsRemoteCandidate)",code);Assert.Contains("FinalizeCandidatePreloadAsync",code);Assert.Contains("CandidateQualityFilter.Finalize",code);Assert.Contains("DescriptionLanguageLabel",xaml);Assert.Contains("DisplayName",xaml);
    }

    private static GameCandidate Remote(string id,double score,CandidateDetailsLoadState state,string? cover,string? background,string? language)=>new(){SuggestedName="Juego "+id,ProviderId="fixture",ExternalId=id,MatchScore=score,DetailsLoadState=state,CoverPath=cover,BackgroundPath=background,DescriptionLanguage=language};
    private static byte[] Image(int width,int height,bool detailed){using var bitmap=new Bitmap(width,height);using var graphics=Graphics.FromImage(bitmap);graphics.Clear(Color.FromArgb(detailed?100:5,detailed?110:5,detailed?120:5));if(detailed)for(var x=0;x<width;x+=32)graphics.FillRectangle(x%64==0?Brushes.White:Brushes.DarkSlateBlue,x,0,16,height);using var stream=new MemoryStream();bitmap.Save(stream,System.Drawing.Imaging.ImageFormat.Jpeg);return stream.ToArray();}
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    private sealed class FallbackFixture(string query,string appId,string title):IGameMetadataProvider,IFallbackGameMetadataSearchProvider
    {
        public string ProviderId=>"fixture";public bool FallbackCalled { get; private set; }
        public Task<IReadOnlyList<GameCandidate>> SearchAsync(string value,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<GameCandidate>>([]);
        public Task<IReadOnlyList<GameCandidate>> SearchFallbackAsync(string value,CancellationToken ct=default){FallbackCalled=true;return Task.FromResult<IReadOnlyList<GameCandidate>>(value.Equals(query,StringComparison.OrdinalIgnoreCase)?[new(){SuggestedName=title,ProviderId=ProviderId,ExternalId=appId,MatchScore=.99}]:[]);}
        public Task<GameMetadata?> GetDetailsAsync(string externalId,CancellationToken ct=default)=>Task.FromResult<GameMetadata?>(new(){OfficialTitle=title,ProviderId=ProviderId,ExternalId=externalId,CoverPath=$"cover-{externalId}",BackgroundPath=$"hero-{externalId}",Description="Una aventura en espaÃ±ol.",DescriptionLanguage="es"});
    }
    private sealed class SteamHttpFixture:HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            var url=request.RequestUri!.AbsoluteUri;if(url.Contains("search/suggest",StringComparison.Ordinal))return Text("<a data-ds-appid=\"958400\"><div class=\"match_img\"><img src=\"https://cdn.test/958400/tiny.jpg\"></div><div class=\"match_name\">Project CARS 3</div></a>","text/html");
            if(url.Contains("appdetails",StringComparison.Ordinal))return Text("{\"958400\":{\"success\":true,\"data\":{\"name\":\"Project CARS 3\",\"short_description\":\"Una experiencia de carreras en espaÃ±ol para todos.\",\"header_image\":\"https://cdn.test/958400/header.jpg\",\"background_raw\":\"https://cdn.test/958400/background.jpg\"}}}","application/json");
            return ImageResponse(Image(url.Contains("library_hero",StringComparison.Ordinal)?1920:1200,url.Contains("library_hero",StringComparison.Ordinal)?1080:700,true));
        }
        private static Task<HttpResponseMessage> Text(string value,string media)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(value,Encoding.UTF8,media)});
        private static Task<HttpResponseMessage> ImageResponse(byte[] value){var content=new ByteArrayContent(value);content.Headers.ContentType=new("image/jpeg");return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=content});}
    }
}
