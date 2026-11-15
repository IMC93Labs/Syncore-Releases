using SynCore.Core;
using SynCore.Infrastructure;
using System.Drawing;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class AddGameEnrichmentPhase2Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-enrichment-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task SteamPublicProviderUsesSpanishAndStoresPrimaryFieldsLocally()
    {
        var handler=new SteamFixtureHandler();var paths=new AppPaths(false,root);var provider=new SteamPublicMetadataProvider(new HttpClient(handler),paths,TimeSpan.FromSeconds(2));
        var matches=await provider.SearchAsync("Juego Prueba");var selected=Assert.Single(matches);
        var metadata=Assert.IsType<GameMetadata>(await provider.GetDetailsAsync(selected.ExternalId!));

        Assert.Equal("Juego Prueba",metadata.OfficialTitle);Assert.Equal("Aventura en castellano & cooperativa.",metadata.Description);
        Assert.True(File.Exists(metadata.CoverPath));Assert.True(File.Exists(metadata.BackgroundPath));
        Assert.StartsWith(paths.LibraryAssetsDirectory,metadata.CoverPath,StringComparison.OrdinalIgnoreCase);Assert.Contains("l=spanish",handler.Requests[0]);Assert.Contains("cc=ES",handler.Requests[0]);
    }

    [Fact]
    public async Task DiskCacheAvoidsRepeatingNetworkRequests()
    {
        var paths=new AppPaths(false,root);var online=new SteamPublicMetadataProvider(new HttpClient(new SteamFixtureHandler()),paths);
        var selected=Assert.Single(await online.SearchAsync("Juego Prueba"));await online.GetDetailsAsync(selected.ExternalId!);
        var offline=new SteamPublicMetadataProvider(new HttpClient(new FailingHandler()),paths);

        var cached=Assert.Single(await offline.SearchAsync("Juego Prueba"));var metadata=await offline.GetDetailsAsync(cached.ExternalId!);
        Assert.NotNull(metadata);Assert.True(File.Exists(metadata.CoverPath));Assert.True(File.Exists(metadata.BackgroundPath));
    }

    [Fact]
    public void PrimaryMetadataStillRespectsManualEdits()
    {
        var game=new Game{CoverPath="manual-cover.jpg",BackgroundPath="manual-background.jpg",Description="Texto manual",UserEditedMetadataFields=new(StringComparer.OrdinalIgnoreCase){nameof(Game.CoverPath),nameof(Game.BackgroundPath),nameof(Game.Description)}};
        GameMetadataMerger.Apply(game,new GameMetadata{CoverPath="steam-cover.jpg",BackgroundPath="steam-background.jpg",Description="Texto Steam",ProviderId="steam-public",ExternalId="42"});
        Assert.Equal("manual-cover.jpg",game.CoverPath);Assert.Equal("manual-background.jpg",game.BackgroundPath);Assert.Equal("Texto manual",game.Description);
    }

    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    private sealed class SteamFixtureHandler:HttpMessageHandler
    {
        public List<string> Requests { get; }=[];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
        {
            var url=request.RequestUri!.ToString();Requests.Add(url);
            if(url.Contains("storesearch",StringComparison.Ordinal))return Json("{\"total\":1,\"items\":[{\"id\":42,\"name\":\"Juego Prueba\"}]}");
            if(url.Contains("appdetails",StringComparison.Ordinal))return Json("{\"42\":{\"success\":true,\"data\":{\"name\":\"Juego Prueba\",\"short_description\":\"Aventura en castellano &amp; cooperativa.\",\"header_image\":\"https://cdn.test/header.jpg\",\"background_raw\":\"https://cdn.test/background.jpg\",\"developers\":[\"Estudio\"],\"publishers\":[\"Editor\"],\"genres\":[{\"description\":\"Aventura\"}],\"platforms\":{\"windows\":true}}}}");
            return Task.FromResult(Image(url.Contains("library_600x900",StringComparison.Ordinal)?300:1200,url.Contains("library_600x900",StringComparison.Ordinal)?450:700));
        }
        private static Task<HttpResponseMessage> Json(string json)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(json,Encoding.UTF8,"application/json")});
        private static HttpResponseMessage Image(int width,int height){using var bitmap=new Bitmap(width,height);using var graphics=Graphics.FromImage(bitmap);graphics.Clear(Color.DarkSlateBlue);for(var x=0;x<width;x+=32)graphics.FillRectangle(x%64==0?Brushes.White:Brushes.DarkOrange,x,0,Math.Min(16,width-x),height);using var stream=new MemoryStream();bitmap.Save(stream,System.Drawing.Imaging.ImageFormat.Jpeg);var content=new ByteArrayContent(stream.ToArray());content.Headers.ContentType=new MediaTypeHeaderValue("image/jpeg");return new HttpResponseMessage(HttpStatusCode.OK){Content=content};}
    }
    private sealed class FailingHandler:HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)=>throw new HttpRequestException("Internet must not be used by this test.");
    }
}
