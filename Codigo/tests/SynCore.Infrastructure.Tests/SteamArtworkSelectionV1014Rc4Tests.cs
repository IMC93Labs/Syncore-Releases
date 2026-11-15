using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using System.Drawing;
using System.Drawing.Imaging;
using System.Net;
using System.Text;
using System.Text.Json;
using Xunit;
#pragma warning disable CA1416

namespace SynCore.Infrastructure.Tests;

public sealed class SteamArtworkSelectionV1014Rc4Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v1014-rc4-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task HorizontalSteamAssetsNeverBecomeCoverAndHeroRemainsSeparate()
    {
        var handler=new ArtworkHandler(horizontalCover:true);var metadata=Assert.IsType<GameMetadata>(await Provider(handler).GetDetailsAsync("42"));
        Assert.Null(metadata.CoverPath);Assert.NotNull(metadata.BackgroundPath);Assert.Contains("library_hero_2x",metadata.BackgroundSourceUrl);
    }

    [Fact]
    public async Task RealFormatAlphaDimensionsAndSourceArePersisted()
    {
        var metadata=Assert.IsType<GameMetadata>(await Provider(new ArtworkHandler(coverAsPng:true)).GetDetailsAsync("42"));
        Assert.EndsWith(".png",metadata.CoverPath,StringComparison.OrdinalIgnoreCase);Assert.EndsWith(".png",metadata.LogoPath,StringComparison.OrdinalIgnoreCase);
        var cover=ReadMetadata("cover");var hero=ReadMetadata("background");var logo=ReadMetadata("logo");
        Assert.Equal((300,450,"image/png","Cover"),(cover.Width,cover.Height,cover.MimeType,cover.LogicalType));Assert.Equal((1920,1080,"Hero"),(hero.Width,hero.Height,hero.LogicalType));Assert.True(logo.HasAlpha);Assert.Equal("Logo",logo.LogicalType);Assert.Equal("steam-public",logo.Provider);Assert.Equal(64,logo.Sha256.Length);
    }

    [Fact]
    public async Task RefreshReevaluatesAutomaticAssetButManualOverrideRemainsProtected()
    {
        var handler=new ArtworkHandler();var provider=Provider(handler);var first=Assert.IsType<GameMetadata>(await provider.GetDetailsAsync("42"));var firstCover=first.CoverPath;handler.HighResolutionCover=true;
        _=await provider.GetDetailsAsync("42");Assert.Equal(1,handler.LibraryCoverRequests);
        var refreshed=Assert.IsType<GameMetadata>(await provider.RefreshDetailsAsync("42"));Assert.NotEqual(firstCover,refreshed.CoverPath);Assert.Equal(600,ReadMetadata("cover").Width);
        var game=new Game{CoverPath="manual-cover.png",UserEditedMetadataFields=new(StringComparer.OrdinalIgnoreCase){nameof(Game.CoverPath)}};GameMetadataMerger.Apply(game,refreshed);Assert.Equal("manual-cover.png",game.CoverPath);
    }

    [Fact]
    public async Task LegacyAssetWithoutMetadataStillLoadsAndGainsSidecar()
    {
        var paths=new AppPaths(false,root);var directory=Path.Combine(paths.LibraryAssetsDirectory,"Steam");Directory.CreateDirectory(directory);var legacy=Path.Combine(directory,"steam-42-cover.jpg");await File.WriteAllBytesAsync(legacy,Image(300,450,ImageFormat.Jpeg));await File.WriteAllTextAsync(legacy+".source","https://legacy.test/cover.jpg");var handler=new ArtworkHandler();
        var metadata=Assert.IsType<GameMetadata>(await new SteamPublicMetadataProvider(new HttpClient(handler),paths).GetDetailsAsync("42"));Assert.Equal(legacy,metadata.CoverPath);Assert.Equal(0,handler.LibraryCoverRequests);Assert.True(File.Exists(Path.Combine(directory,"steam-42-cover.asset.json")));
    }

    [Fact]
    public async Task RefreshPrefersLibraryHeroOverHigherScoredPageBackgroundCache()
    {
        var paths=new AppPaths(false,root);var directory=Path.Combine(paths.LibraryAssetsDirectory,"Steam");Directory.CreateDirectory(directory);var generic=Path.Combine(directory,"steam-42-background.jpg");var bytes=Image(1438,810,ImageFormat.Jpeg);await File.WriteAllBytesAsync(generic,bytes);Assert.True(SteamArtworkQuality.TryInspect(bytes,out var info));var cached=new SteamAssetMetadata("Hero","steam-public","https://cdn.test/page_bg_generated.jpg",generic,info.Width,info.Height,info.MimeType,info.Format,info.HasAlpha,info.Sha256,999_999);await File.WriteAllTextAsync(Path.Combine(directory,"steam-42-background.asset.json"),JsonSerializer.Serialize(cached));
        var refreshed=Assert.IsType<GameMetadata>(await Provider(new ArtworkHandler()).RefreshDetailsAsync("42"));Assert.Contains("library_hero_2x",refreshed.BackgroundSourceUrl);Assert.Equal(1920,ReadMetadata("background").Width);
    }

    [Fact]
    public void SpecificIconThenExecutableThenSquareRemoteAreTheOnlyAutomaticChoices()
    {
        Directory.CreateDirectory(root);var specific=Path.Combine(root,"specific.png");var executable=Path.Combine(root,"exe.png");var remote=Path.Combine(root,"remote.png");var cover=Path.Combine(root,"cover.png");var hero=Path.Combine(root,"hero.png");File.WriteAllBytes(specific,Image(64,64,ImageFormat.Png,true));File.WriteAllBytes(executable,Image(64,64,ImageFormat.Png));File.WriteAllBytes(remote,Image(96,96,ImageFormat.Png));File.WriteAllBytes(cover,Image(300,450,ImageFormat.Png));File.WriteAllBytes(hero,Image(1920,1080,ImageFormat.Jpeg));var service=new AutomaticGameIconService(Path.Combine(root,"icons"));
        var candidate=new GameCandidate{ProviderId="steam-public",ExternalId="42",ThumbnailPath=remote};Assert.Equal(AutomaticIconSourceKind.RemoteSquare,service.Resolve(candidate,new(){IconPath=specific},cover,hero,executable)!.Source);Assert.Equal(AutomaticIconSourceKind.Executable,service.Resolve(candidate,null,cover,hero,executable)!.Source);Assert.Equal(AutomaticIconSourceKind.RemoteSquare,service.Resolve(candidate,null,cover,hero,null)!.Source);candidate.ThumbnailPath=null;Assert.Null(service.Resolve(candidate,null,cover,hero,null));
    }

    private SteamPublicMetadataProvider Provider(ArtworkHandler handler)=>new(new HttpClient(handler),new AppPaths(false,root),TimeSpan.FromSeconds(2),TimeSpan.Zero,1);
    private SteamAssetMetadata ReadMetadata(string kind)=>JsonSerializer.Deserialize<SteamAssetMetadata>(File.ReadAllText(Path.Combine(root,"SynCore","LibraryAssets","Steam",$"steam-42-{kind}.asset.json")))!;

    private static byte[] Image(int width,int height,ImageFormat format,bool transparent=false)
    {
        using var bitmap=new Bitmap(width,height,PixelFormat.Format32bppArgb);using(var graphics=Graphics.FromImage(bitmap)){graphics.Clear(transparent?Color.Transparent:Color.FromArgb(65,85,120));for(var x=0;x<width;x+=32)graphics.FillRectangle(x%64==0?Brushes.White:Brushes.DarkSlateBlue,x,0,Math.Min(16,width-x),height);}using var stream=new MemoryStream();bitmap.Save(stream,format);return stream.ToArray();
    }

    private sealed class ArtworkHandler(bool horizontalCover=false,bool coverAsPng=false):HttpMessageHandler
    {
        public bool HighResolutionCover { get; set; }
        public int LibraryCoverRequests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            var url=request.RequestUri!.AbsoluteUri;
            if(url.Contains("appdetails",StringComparison.Ordinal))return Text("{\"42\":{\"success\":true,\"data\":{\"name\":\"Fixture\",\"short_description\":\"Un juego de prueba en español.\",\"capsule_imagev5\":\"https://cdn.test/capsule.jpg\",\"header_image\":\"https://cdn.test/header.jpg\",\"background_raw\":\"https://cdn.test/background.jpg\"}}}");
            if(url.Contains("library_600x900",StringComparison.Ordinal)){LibraryCoverRequests++;var format=coverAsPng?ImageFormat.Png:ImageFormat.Jpeg;return Picture(horizontalCover?Image(460,215,format):Image(HighResolutionCover?600:300,HighResolutionCover?900:450,format),coverAsPng?"image/png":"image/jpeg");}
            if(url.Contains("library_hero",StringComparison.Ordinal))return Picture(Image(1920,1080,ImageFormat.Jpeg),"image/jpeg");
            if(url.Contains("library_logo",StringComparison.Ordinal))return Picture(Image(600,180,ImageFormat.Png,true),"image/png");
            return Picture(Image(460,215,ImageFormat.Jpeg),"image/jpeg");
        }
        private static Task<HttpResponseMessage> Text(string value)=>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(value,Encoding.UTF8,"application/json")});
        private static Task<HttpResponseMessage> Picture(byte[] bytes,string mime){var content=new ByteArrayContent(bytes);content.Headers.ContentType=new(mime);return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=content});}
    }

    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
}
