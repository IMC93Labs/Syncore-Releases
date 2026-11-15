using SynCore.Core;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SynCore.App.Services;

public enum AutomaticIconSourceKind { RemoteSquare,RemoteAdaptable,Cover,Background,Executable }
public sealed record AutomaticIconResult(string Path,AutomaticIconSourceKind Source);

public sealed class AutomaticGameIconService(string cacheDirectory)
{
    private const int IconSize=256;

    public AutomaticIconResult? Resolve(GameCandidate candidate,GameMetadata? metadata,string? confirmedCover,string? confirmedBackground,string? executableIcon)
    {
        if(IsLocalImage(metadata?.IconPath)&&TryCreate(candidate,metadata!.IconPath!,AutomaticIconSourceKind.RemoteSquare,!IsSquare(metadata.IconPath!)) is { } specific)return specific;
        if(IsLocalImage(executableIcon)&&TryCreate(candidate,executableIcon!,AutomaticIconSourceKind.Executable,false) is { } executable)return executable;
        if(IsLocalImage(candidate.ThumbnailPath)&&IsSquare(candidate.ThumbnailPath!)&&TryCreate(candidate,candidate.ThumbnailPath!,AutomaticIconSourceKind.RemoteSquare,true) is { } remote)return remote;
        return null;
    }

    private AutomaticIconResult? TryCreate(GameCandidate candidate,string source,AutomaticIconSourceKind kind,bool crop){try{return Create(candidate,source,kind,crop);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or ArgumentException){return null;}}

    private AutomaticIconResult Create(GameCandidate candidate,string source,AutomaticIconSourceKind kind,bool crop)
    {
        source=Path.GetFullPath(source);var stamp=File.GetLastWriteTimeUtc(source).Ticks;var identity=$"{candidate.ProviderId}|{candidate.ExternalId}|{kind}|{source}|{stamp}|v1";var hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity))).ToLowerInvariant();Directory.CreateDirectory(cacheDirectory);var target=Path.Combine(cacheDirectory,$"{Safe(candidate.ProviderId)}-{Safe(candidate.ExternalId)}-{hash[..16]}.png");if(File.Exists(target))return new(target,kind);
        var bitmap=Decode(source);BitmapSource square;
        if(crop){var edge=Math.Min(bitmap.PixelWidth,bitmap.PixelHeight);square=new CroppedBitmap(bitmap,new System.Windows.Int32Rect((bitmap.PixelWidth-edge)/2,(bitmap.PixelHeight-edge)/2,edge,edge));}
        else square=Letterbox(bitmap);
        var scaled=new TransformedBitmap(square,new ScaleTransform(IconSize/(double)square.PixelWidth,IconSize/(double)square.PixelHeight));scaled.Freeze();var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(scaled));using(var stream=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.Read))encoder.Save(stream);return new(target,kind);
    }

    private static BitmapSource Letterbox(BitmapSource source)
    {
        var scale=Math.Min(IconSize/(double)source.PixelWidth,IconSize/(double)source.PixelHeight);var width=Math.Max(1,(int)Math.Round(source.PixelWidth*scale));var height=Math.Max(1,(int)Math.Round(source.PixelHeight*scale));var resized=new TransformedBitmap(source,new ScaleTransform(width/(double)source.PixelWidth,height/(double)source.PixelHeight));var visual=new DrawingVisual();using(var drawing=visual.RenderOpen())drawing.DrawImage(resized,new System.Windows.Rect((IconSize-width)/2d,(IconSize-height)/2d,width,height));var target=new RenderTargetBitmap(IconSize,IconSize,96,96,PixelFormats.Pbgra32);target.Render(visual);target.Freeze();return target;
    }

    private static BitmapSource Decode(string path)
    {
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);var decoder=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);var frame=decoder.Frames.OrderByDescending(value=>(long)value.PixelWidth*value.PixelHeight).First();frame.Freeze();return frame;
    }

    private static bool IsSquare(string path){try{var image=Decode(path);var ratio=image.PixelWidth/(double)image.PixelHeight;return ratio>=.9&&ratio<=1.1;}catch{return false;}}
    private static bool IsLocalImage(string? path)=>!string.IsNullOrWhiteSpace(path)&&File.Exists(path);
    private static string Safe(string? value)=>string.Concat((string.IsNullOrWhiteSpace(value)?"local":value).Select(ch=>char.IsLetterOrDigit(ch)?ch:'-'));
}
