using System.IO;
using System.Runtime.InteropServices;
using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SynCore.Infrastructure;

namespace SynCore.App.Services;

public static class GameArtworkResolver
{
    public const string DefaultCover="/SynCore;component/Assets/Branding/SynCore/syncore-app-icon-1024.png";
    internal const int MaxCacheEntries=64;
    private static readonly Lazy<ImageSource> DefaultImage=new(LoadDefault);
    private sealed record CachedArtwork(long Length,long WrittenUtcTicks,BitmapSource Image,long Access);
    private static readonly ConcurrentDictionary<string,CachedArtwork> Cache=new(StringComparer.OrdinalIgnoreCase);
    private static readonly object CacheGate=new();
    private static long accessSequence;
    private static string? diagnosticPath;

    internal static int CacheEntryCount=>Cache.Count;
    internal static void ClearCacheForTesting(){lock(CacheGate){Cache.Clear();accessSequence=0;}}

    public static void Configure(AppPaths paths)=>diagnosticPath=Path.Combine(paths.LogsDirectory,"artwork.log");

    public static ImageSource Resolve(string? coverPath,string? iconPath)
    {
        foreach(var candidate in new[]{coverPath,iconPath})
        {
            if(TryLoad(candidate,out var image,out var reason))return image;
            if(!string.IsNullOrWhiteSpace(candidate))WriteDiagnostic(candidate,reason);
        }
        return DefaultImage.Value;
    }

    internal static Task PreloadAsync(IEnumerable<(string? Cover,string? Icon)> artwork,CancellationToken ct=default)
    {
        var unique=artwork.Distinct().ToArray();return Task.Run(()=>{foreach(var item in unique){ct.ThrowIfCancellationRequested();Resolve(item.Cover,item.Icon);}},ct);
    }

    public static string ResolvePath(params string?[] candidates)
    {
        foreach(var candidate in candidates)if(TryLoad(candidate,out _,out _))return Path.GetFullPath(candidate!);
        return DefaultCover;
    }

    public static bool IsValid(string? path)=>TryLoad(path,out _,out _);

    private static bool TryLoad(string? path,out BitmapSource image,out string reason)
    {
        image=null!;reason="ruta vacía";
        if(string.IsNullOrWhiteSpace(path))return false;
        try
        {
            if(!File.Exists(path)){reason="archivo inexistente";return false;}var full=Path.GetFullPath(path);var info=new FileInfo(full);
            if(info.Length==0){reason="archivo vacío";return false;}
            lock(CacheGate)if(Cache.TryGetValue(full,out var cached)&&cached.Length==info.Length&&cached.WrittenUtcTicks==info.LastWriteTimeUtc.Ticks){cached=cached with{Access=++accessSequence};Cache[full]=cached;image=cached.Image;reason="válida (caché)";return true;}
            if(LooksLikeGenericWindowsIcon(full)){reason="icono genérico de Windows";return false;}
            using var stream=new FileStream(full,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
            var frame=decoder.Frames.OrderByDescending(value=>(long)value.PixelWidth*value.PixelHeight).FirstOrDefault();
            if(frame is null||frame.PixelWidth==0||frame.PixelHeight==0){reason="bitmap vacío";return false;}
            if(!ContainsUsefulPixels(frame,out reason))return false;
            image=frame;image.Freeze();Remember(full,info.Length,info.LastWriteTimeUtc.Ticks,image);return true;
        }
        catch(Exception ex){reason=ex.GetType().Name+": "+ex.Message;return false;}
    }

    private static void Remember(string path,long length,long writtenUtcTicks,BitmapSource image)
    {
        lock(CacheGate)
        {
            Cache[path]=new(length,writtenUtcTicks,image,++accessSequence);
            while(Cache.Count>MaxCacheEntries)
            {
                var oldest=Cache.OrderBy(value=>value.Value.Access).ThenBy(value=>value.Key,StringComparer.OrdinalIgnoreCase).First();
                Cache.TryRemove(oldest.Key,out _);
            }
        }
    }

    private static bool LooksLikeGenericWindowsIcon(string path)
    {
        if(!OperatingSystem.IsWindows()||!Path.GetExtension(path).Equals(".ico",StringComparison.OrdinalIgnoreCase))return false;
        try
        {
            var bytes=File.ReadAllBytes(path);
            if(MatchesSerializedSystemIcon(bytes,System.Drawing.SystemIcons.Application)||MatchesSerializedSystemIcon(bytes,System.Drawing.SystemIcons.WinLogo))return true;
            using var candidate=new System.Drawing.Icon(path);
            return IsSameAsSystemIcon(candidate,System.Drawing.SystemIcons.Application)||
                   IsSameAsSystemIcon(candidate,System.Drawing.SystemIcons.WinLogo);
        }
        catch(Exception ex)when(ex is ArgumentException or ExternalException or IOException or UnauthorizedAccessException){return false;}
    }

    private static bool MatchesSerializedSystemIcon(byte[] candidate,System.Drawing.Icon systemIcon)
    {
        using var stream=new MemoryStream();systemIcon.Save(stream);var system=stream.ToArray();
        return candidate.AsSpan().SequenceEqual(system)||candidate.Length==system.Length&&candidate.Length<2048;
    }

    private static bool IsSameAsSystemIcon(System.Drawing.Icon candidate,System.Drawing.Icon systemIcon)
    {
        using var stream=new MemoryStream();systemIcon.Save(stream);stream.Position=0;using var normalized=new System.Drawing.Icon(stream);
        return IconDifference(candidate,normalized)<40;
    }

    private static double IconDifference(System.Drawing.Icon left,System.Drawing.Icon right)
    {
        using var a=new System.Drawing.Bitmap(32,32);using var b=new System.Drawing.Bitmap(32,32);
        using(var graphics=System.Drawing.Graphics.FromImage(a)){graphics.Clear(System.Drawing.Color.Transparent);graphics.DrawIcon(left,new System.Drawing.Rectangle(0,0,32,32));}
        using(var graphics=System.Drawing.Graphics.FromImage(b)){graphics.Clear(System.Drawing.Color.Transparent);graphics.DrawIcon(right,new System.Drawing.Rectangle(0,0,32,32));}
        long difference=0;
        for(var y=0;y<32;y++)for(var x=0;x<32;x++){var p=a.GetPixel(x,y);var q=b.GetPixel(x,y);difference+=Math.Abs(p.A-q.A)+Math.Abs(p.R-q.R)+Math.Abs(p.G-q.G)+Math.Abs(p.B-q.B);}
        return difference/(32d*32*4);
    }

    private static bool ContainsUsefulPixels(BitmapSource source,out string reason)
    {
        var scale=Math.Min(1d,128d/Math.Max(source.PixelWidth,source.PixelHeight));
        BitmapSource sampled=scale<1?new TransformedBitmap(source,new ScaleTransform(scale,scale)):source;
        if(sampled.Format!=PixelFormats.Bgra32)sampled=new FormatConvertedBitmap(sampled,PixelFormats.Bgra32,null,0);
        var stride=sampled.PixelWidth*4;var pixels=new byte[stride*sampled.PixelHeight];sampled.CopyPixels(pixels,stride,0);
        var visible=0;var informative=0;var min=255;var max=0;
        for(var offset=0;offset<pixels.Length;offset+=4)
        {
            var alpha=pixels[offset+3];if(alpha<20)continue;visible++;
            var blue=pixels[offset];var green=pixels[offset+1];var red=pixels[offset+2];
            var luminance=(red*299+green*587+blue*114)/1000;min=Math.Min(min,luminance);max=Math.Max(max,luminance);
            if(red<238||green<238||blue<238)informative++;
        }
        var total=sampled.PixelWidth*sampled.PixelHeight;
        if(visible<Math.Max(8,total/50)){reason="imagen transparente";return false;}
        if(informative<Math.Max(8,visible/50)){reason="imagen prácticamente blanca";return false;}
        if(max-min<6){reason="imagen sin información visual";return false;}
        reason="válida";return true;
    }

    private static ImageSource LoadDefault()
    {
        try
        {
            var resource=Application.GetResourceStream(new Uri(DefaultCover,UriKind.Relative));
            if(resource is null)throw new FileNotFoundException("Recurso default-game-cover ausente.");
            using(resource.Stream)
            {
                var decoder=BitmapDecoder.Create(resource.Stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);
                var image=decoder.Frames[0];image.Freeze();return image;
            }
        }
        catch
        {
            var drawing=new DrawingGroup();
            drawing.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(7,16,25)),null,new RectangleGeometry(new Rect(0,0,600,900),42,42)));
            drawing.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(18,39,54)),new Pen(new SolidColorBrush(Color.FromRgb(115,225,255)),12),new EllipseGeometry(new Point(300,390),145,145)));
            drawing.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromRgb(115,225,255)),null,Geometry.Parse("M245,310 L385,390 L245,470 Z")));
            drawing.Freeze();var fallback=new DrawingImage(drawing);fallback.Freeze();return fallback;
        }
    }

    private static void WriteDiagnostic(string path,string reason)
    {
        try
        {
            var log=diagnosticPath;if(string.IsNullOrWhiteSpace(log))return;
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);File.AppendAllText(log,$"{DateTimeOffset.Now:O} | Fallback | {reason} | {path}{Environment.NewLine}");
        }
        catch{}
    }
}

public static class LibraryImageResolver
{
    public const string DefaultCover=GameArtworkResolver.DefaultCover;
    public static string Resolve(params string?[] candidates)=>GameArtworkResolver.ResolvePath(candidates);
}
