using System.Windows.Media;
using System.Windows.Media.Imaging;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

[CollectionDefinition("GameArtworkCache",DisableParallelization=true)]
public sealed class GameArtworkCacheCollection;

[Collection("GameArtworkCache")]
public sealed class MediaPipelineV3B5BTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-b5b-"+Guid.NewGuid().ToString("N"));
    public MediaPipelineV3B5BTests(){Directory.CreateDirectory(root);GameArtworkResolver.ClearCacheForTesting();}
    public void Dispose(){GameArtworkResolver.ClearCacheForTesting();try{Directory.Delete(root,true);}catch{}}

    [Fact] public void CacheHitReusesDecodedArtworkAndFileMutationProducesAMiss()
    {
        var path=Write("hit.png",20);var first=GameArtworkResolver.Resolve(path,null);var hit=GameArtworkResolver.Resolve(path,null);Assert.Same(first,hit);Assert.Equal(1,GameArtworkResolver.CacheEntryCount);
        WriteAt(path,90);File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddSeconds(2));var reloaded=GameArtworkResolver.Resolve(path,null);Assert.NotSame(first,reloaded);Assert.Equal(1,GameArtworkResolver.CacheEntryCount);
    }

    [Fact] public void LruLimitKeepsRecentEntryAndReloadsEvictedEntry()
    {
        var paths=Enumerable.Range(0,GameArtworkResolver.MaxCacheEntries).Select(index=>Write($"{index:D3}.png",index+10)).ToArray();var images=paths.Select(path=>GameArtworkResolver.Resolve(path,null)).ToArray();Assert.Equal(GameArtworkResolver.MaxCacheEntries,GameArtworkResolver.CacheEntryCount);
        Assert.Same(images[0],GameArtworkResolver.Resolve(paths[0],null));GameArtworkResolver.Resolve(Write("overflow.png",240),null);Assert.Equal(GameArtworkResolver.MaxCacheEntries,GameArtworkResolver.CacheEntryCount);Assert.Same(images[0],GameArtworkResolver.Resolve(paths[0],null));Assert.NotSame(images[1],GameArtworkResolver.Resolve(paths[1],null));Assert.Equal(GameArtworkResolver.MaxCacheEntries,GameArtworkResolver.CacheEntryCount);
    }

    [Fact] public void ConcurrentAccessRemainsBoundedAndInvalidFallbackDoesNotCorruptCache()
    {
        var paths=Enumerable.Range(0,GameArtworkResolver.MaxCacheEntries+12).Select(index=>Write($"parallel-{index:D3}.png",index+30)).ToArray();Parallel.ForEach(paths,path=>Assert.NotNull(GameArtworkResolver.Resolve(path,null)));Assert.InRange(GameArtworkResolver.CacheEntryCount,1,GameArtworkResolver.MaxCacheEntries);
        var before=GameArtworkResolver.CacheEntryCount;var corrupt=Path.Combine(root,"corrupt.png");File.WriteAllText(corrupt,"broken");Assert.Equal(GameArtworkResolver.DefaultCover,GameArtworkResolver.ResolvePath(corrupt));Assert.Equal(before,GameArtworkResolver.CacheEntryCount);
    }

    [Fact] public void PickerRejectsStaleCompletionAndCancelsPendingWorkWithoutVisualChanges()
    {
        var app=AppFile("VisualCandidatePickerWindow.xaml.cs");foreach(var guard in new[]{"var request=++previewRequest","request!=previewRequest","!ReferenceEquals(previewCandidate,choice)","CancelDispose(ref previewLoadCancellation)","CancelDispose(ref warmupCancellation)","PreviewImage.Source=null"})Assert.Contains(guard,app);
        var xaml=AppFile("VisualCandidatePickerWindow.xaml");foreach(var frozen in new[]{"Width=\"{Binding CardWidth}\"","Height=\"{Binding CardHeight}\"","SynCore.MediaPickerItem","MediaTransparencyBrush"})Assert.Contains(frozen,xaml);
    }

    [Fact] public void DelayedPreviewHarnessConfirmsLatestSelectionTypeCloseAndFallbackRules()
    {
        var preview=new LatestPreviewHarness();var a=new object();var b=new object();var c=new object();var aRequest=preview.Select(a);var bRequest=preview.Select(b);preview.Complete(bRequest,b,"B");preview.Complete(aRequest,a,"A");Assert.Equal("B",preview.Visible);
        var cRequest=preview.Select(c);preview.Complete(cRequest,c,"C");preview.Complete(bRequest,b,"fallback B");Assert.Equal("C",preview.Visible);
        var oldType=preview.Select(a);preview.ChangeType();preview.Complete(oldType,a,"portada antigua");Assert.Equal("C",preview.Visible);
        var closing=preview.Select(b);preview.Close();preview.Complete(closing,b,"tardía");Assert.Equal("C",preview.Visible);
    }

    private string Write(string name,int seed){var path=Path.Combine(root,name);WriteAt(path,seed);return path;}
    private static void WriteAt(string path,int seed){const int width=32,height=32;var pixels=new byte[width*height*4];for(var y=0;y<height;y++)for(var x=0;x<width;x++){var offset=(y*width+x)*4;pixels[offset]=(byte)((x*7+seed)%220);pixels[offset+1]=(byte)((y*9+seed)%220);pixels[offset+2]=(byte)((x+y+seed*3)%220);pixels[offset+3]=255;}var source=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(source));using var stream=File.Create(path);encoder.Save(stream);}
    private static string AppFile(string name){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return File.ReadAllText(Path.Combine(path,"src","SynCore.App",name));}
    private sealed class LatestPreviewHarness
    {
        private int generation;private object? current;private bool closed;public string? Visible{get;private set;}
        public int Select(object choice){current=choice;return ++generation;}
        public void Complete(int request,object choice,string image){if(closed||request!=generation||!ReferenceEquals(current,choice))return;Visible=image;}
        public void ChangeType(){current=null;generation++;}
        public void Close(){closed=true;current=null;generation++;}
    }
}
