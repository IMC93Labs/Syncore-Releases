using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SynCore.App.Services;

public enum ConsoleBackgroundPresentationMode { FullscreenCover,AmbientFit }

internal static class ConsoleBackgroundImageService
{
    private const string DefaultUri="pack://application:,,,/SynCore;component/Assets/Console/Backgrounds/console-default.png";
    private const double AmbientFitThreshold=2.35;
    private const int MaxCachedFiles=5;
    private static readonly Lazy<ImageSource> DefaultImage=new(()=>LoadPack(DefaultUri));
    private sealed record CachedImage(long Length,long WrittenUtcTicks,int DecodePixelWidth,ImageSource Image,long Access);
    private static readonly Dictionary<string,CachedImage> Cache=new(StringComparer.OrdinalIgnoreCase);
    private static readonly object CacheLock=new();
    private static int decodePixelWidth=1920;
    private static long accessSequence;

    public static ImageSource Load(string? primaryPath,string? fallbackPath)
        =>TryLoad(primaryPath)??TryLoad(fallbackPath)??DefaultImage.Value;
    internal static ImageSource Default=>DefaultImage.Value;
    internal static Task<ImageSource> LoadAsync(string? primaryPath,string? fallbackPath,CancellationToken ct=default)
        =>Task.Run(()=>{ct.ThrowIfCancellationRequested();return TryLoad(primaryPath,ct)??TryLoad(fallbackPath,ct)??Default;},ct);

    public static Task<bool> ValidateAsync(string? path,CancellationToken ct=default)=>Task.Run(()=>{ct.ThrowIfCancellationRequested();return TryLoad(path) is not null;},ct);

    internal static void SetDecodePixelWidth(int width)=>Volatile.Write(ref decodePixelWidth,Math.Clamp(width,640,7680));
    internal static int DecodePixelWidth=>Volatile.Read(ref decodePixelWidth);
    internal static ConsoleBackgroundPresentationMode PresentationFor(int width,int height)=>height>0&&(double)width/height>AmbientFitThreshold?ConsoleBackgroundPresentationMode.AmbientFit:ConsoleBackgroundPresentationMode.FullscreenCover;
    internal static ConsoleBackgroundPresentationMode PresentationFor(ImageSource source)=>source is BitmapSource bitmap?PresentationFor(bitmap.PixelWidth,bitmap.PixelHeight):ConsoleBackgroundPresentationMode.FullscreenCover;
    internal static Task PreloadAsync(string? path,CancellationToken ct=default)=>Task.Run(()=>{ct.ThrowIfCancellationRequested();_=TryLoad(path,ct);},ct);

    internal static ImageSource? TryLoad(string? path,CancellationToken ct=default)
    {
        if(string.IsNullOrWhiteSpace(path)||!File.Exists(path))return null;
        try
        {
            ct.ThrowIfCancellationRequested();
            var full=Path.GetFullPath(path);var info=new FileInfo(full);var requested=DecodePixelWidth;
            lock(CacheLock)if(Cache.TryGetValue(full,out var cached)&&cached.Length==info.Length&&cached.WrittenUtcTicks==info.LastWriteTimeUtc.Ticks&&cached.DecodePixelWidth==requested){Cache[full]=cached with{Access=++accessSequence};return cached.Image;}
            ct.ThrowIfCancellationRequested();
            ImageSource image;using(var stream=new FileStream(full,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            {
                var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);var frame=decoder.Frames.FirstOrDefault();if(frame is null||frame.PixelWidth<1||frame.PixelHeight<1)return null;
                if(frame.PixelWidth<=requested){frame.Freeze();image=frame;}
                else{stream.Position=0;var scaled=new BitmapImage();scaled.BeginInit();scaled.CacheOption=BitmapCacheOption.OnLoad;scaled.DecodePixelWidth=requested;scaled.StreamSource=stream;scaled.EndInit();scaled.Freeze();image=scaled;}
            }
            ct.ThrowIfCancellationRequested();
            lock(CacheLock){Cache[full]=new(info.Length,info.LastWriteTimeUtc.Ticks,requested,image,++accessSequence);foreach(var stale in Cache.OrderBy(value=>value.Value.Access).Take(Math.Max(0,Cache.Count-MaxCachedFiles)).Select(value=>value.Key).ToArray())Cache.Remove(stale);}
            return image;
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch{return null;}
    }

    internal static void Invalidate(string? path){if(!string.IsNullOrWhiteSpace(path))try{lock(CacheLock)Cache.Remove(Path.GetFullPath(path));}catch{}}
    private static ImageSource LoadPack(string uri){var image=new BitmapImage();image.BeginInit();image.UriSource=new Uri(uri,UriKind.Absolute);image.CacheOption=BitmapCacheOption.OnLoad;image.EndInit();image.Freeze();return image;}
}
