using System.Security.Cryptography;
using System.Windows.Media.Imaging;
using SynCore.App.Services;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class GameEditorV1015Rc17Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",name));

    [Fact]
    public async Task RestartReusesPersistentPreviewWithoutAnotherDownload()
    {
        var root=TemporaryRoot();var bytes=await File.ReadAllBytesAsync(SourceLogo());var downloads=0;var request=Request();
        try
        {
            var first=new PersistentVisualPreviewStore(root,(uri,ct)=>{downloads++;return Task.FromResult(bytes);});await first.PreloadAsync([request]);Assert.Equal(1,downloads);Assert.NotNull(first.TryGet(request,VisualPreviewVariant.Thumbnail));Assert.NotNull(first.TryGet(request,VisualPreviewVariant.Preview));
            var restarted=new PersistentVisualPreviewStore(root,(uri,ct)=>{downloads++;throw new InvalidOperationException("No debe usar red");});Assert.NotNull(await restarted.LoadAsync(request,VisualPreviewVariant.Preview));Assert.NotNull(await restarted.LoadAsync(request,VisualPreviewVariant.Thumbnail));Assert.Equal(1,downloads);
        }
        finally{Delete(root);}
    }

    [Fact]
    public async Task DeletedOrCleanCacheIsRebuiltWithoutChangingTheOriginal()
    {
        var root=TemporaryRoot();var source=SourceLogo();var before=SHA256.HashData(await File.ReadAllBytesAsync(source));var request=new VisualPreviewCacheRequest(Guid.NewGuid(),VisualAssetLogicalType.Logo,"local-logo",source,source,3);
        try
        {
            var first=new PersistentVisualPreviewStore(root,(uri,ct)=>throw new InvalidOperationException());await first.PreloadAsync([request]);Assert.True(Directory.Exists(root));Directory.Delete(root,true);Assert.False(Directory.Exists(root));
            var rebuilt=new PersistentVisualPreviewStore(root,(uri,ct)=>throw new InvalidOperationException());Assert.Null(rebuilt.TryGet(request,VisualPreviewVariant.Preview));Assert.NotNull(await rebuilt.LoadAsync(request,VisualPreviewVariant.Preview));Assert.Equal(before,SHA256.HashData(await File.ReadAllBytesAsync(source)));
            var thumb=Assert.IsAssignableFrom<BitmapSource>(rebuilt.TryGet(request,VisualPreviewVariant.Thumbnail));var preview=Assert.IsAssignableFrom<BitmapSource>(rebuilt.TryGet(request,VisualPreviewVariant.Preview));Assert.True(thumb.PixelWidth<=VisualPreviewImageCache.ThumbnailPixelWidth);Assert.True(preview.PixelWidth<=VisualPreviewImageCache.DecodePixelWidth);Assert.Contains("\"HasAlpha\": true",File.ReadAllText(Directory.EnumerateFiles(root,"index.json",SearchOption.AllDirectories).Single()));
        }
        finally{Delete(root);}
    }

    [Fact]
    public async Task EqualCandidatesRemainCachedSeparatelyForEachGame()
    {
        var root=TemporaryRoot();var source=SourceLogo();var identity="shared-logo";var first=new VisualPreviewCacheRequest(Guid.NewGuid(),VisualAssetLogicalType.Logo,identity,source,source,1);var second=first with{GameId=Guid.NewGuid()};
        try
        {
            var store=new PersistentVisualPreviewStore(root,(uri,ct)=>throw new InvalidOperationException());await store.PreloadAsync([first,second]);
            Assert.NotNull(store.TryGet(first,VisualPreviewVariant.Preview));Assert.NotNull(store.TryGet(second,VisualPreviewVariant.Preview));Assert.Equal(2,Directory.EnumerateDirectories(root).Count());
        }
        finally{Delete(root);}
    }

    [Fact]
    public void DesktopConsoleStartupAndScrapeUseTheSamePersistentCache()
    {
        var desktop=AppFile("VisualCandidatePickerWindow.xaml.cs");var console=AppFile("ConsoleGameEditorOverlay.xaml.cs");var startup=AppFile("MainWindow.xaml.cs");var wizard=AppFile("AddGameWizardWindow.xaml.cs");var editor=AppFile("GameEditorWindow.xaml.cs");
        foreach(var source in new[]{desktop,console}){Assert.Contains("CacheRequest",source);Assert.Contains("ThumbnailImage",source);Assert.Contains("VisualPreviewVariant.Thumbnail",source);Assert.Contains("VisualPreviewImageCache.PreloadAsync",source);}
        Assert.Contains("QueueLibraryWarmup",startup);Assert.Contains("QueueWarmup",wizard);Assert.Contains("QueueWarmup",editor);Assert.Contains("QueueWarmup",console);Assert.Contains("QueueWarmup",desktop);
    }

    [Fact]
    public void CacheIsLocalPerGameIndexedBoundedAndNeverDriveBacked()
    {
        var cache=AppFile(Path.Combine("Services","VisualPreviewImageCache.cs"));Assert.Contains("ProductIdentity.InternalProductKey,\"Cache\",\"Visuals\"",cache);Assert.Contains("request.GameId.ToString(\"N\")",cache);Assert.Contains("index.json",cache);Assert.Contains("IdentityHash",cache);Assert.Contains("ContentSha256",cache);Assert.Contains("ThumbnailPixelWidth=320",cache);Assert.Contains("DecodePixelWidth=1200",cache);Assert.Contains("MaxDiskBytes=768L*1024*1024",cache);Assert.Contains("AddDays(-120)",cache);Assert.DoesNotContain("Drive",cache);
    }

    private static VisualPreviewCacheRequest Request()=>new(Guid.NewGuid(),VisualAssetLogicalType.Logo,"remote-logo-v1","https://example.test/logo.png","https://example.test/logo-thumb.png",3);
    private static string SourceLogo()=>Path.Combine(Codigo,"Assets","Branding","console-brand-lockup-v0416.png");
    private static string TemporaryRoot()=>Path.Combine(Path.GetTempPath(),"GameSyncHub-Rc17-"+Guid.NewGuid().ToString("N"));
    private static void Delete(string path){try{if(Directory.Exists(path))Directory.Delete(path,true);}catch{}}
    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}
}
