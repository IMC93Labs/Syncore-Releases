using System.Drawing;
using System.Security.Cryptography;
#pragma warning disable CA1416

namespace SynCore.Infrastructure;

public sealed record SteamImageInfo(int Width,int Height,string MimeType,string Format,string Extension,bool HasAlpha,string Sha256)
{
    public double AspectRatio=>Width/(double)Height;
}

public static class SteamArtworkQuality
{
    public static bool TryInspect(byte[] bytes,out SteamImageInfo info)
    {
        info=null!;
        try
        {
            var format=DetectFormat(bytes);if(format is null)return false;
            using var stream=new MemoryStream(bytes,false);using var image=new Bitmap(stream);if(image.Width<=0||image.Height<=0)return false;
            var alpha=Image.IsAlphaPixelFormat(image.PixelFormat);
            info=new(image.Width,image.Height,format.Value.Mime,format.Value.Format,format.Value.Extension,alpha,Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());return true;
        }
        catch{return false;}
    }

    public static bool IsValidCover(SteamImageInfo info)=>info.Width>=200&&info.Height>=300&&info.AspectRatio>=.55&&info.AspectRatio<=.8;
    public static bool IsValidHero(SteamImageInfo info,int minimumWidth=900,int minimumHeight=400)=>info.Width>=minimumWidth&&info.Height>=minimumHeight&&info.AspectRatio>=1.45;
    public static bool IsValidLogo(SteamImageInfo info)=>info.Width>=48&&info.Height>=32;
    public static bool IsValidSquare(SteamImageInfo info)=>info.Width>=32&&info.Height>=32&&info.AspectRatio>=.8&&info.AspectRatio<=1.25;

    public static double BasicScore(SteamImageInfo info,int sourcePriority,double idealRatio)
    {
        var typePriority=Math.Max(0,10-sourcePriority)*10_000d;var ratio=Math.Max(0,1-Math.Abs(info.AspectRatio-idealRatio)/idealRatio)*1_000d;var resolution=Math.Log2(Math.Max(1,(double)info.Width*info.Height))*10d;return typePriority+ratio+resolution;
    }

    public static bool HasMinimumDimensions(byte[] bytes,int minimumWidth,int minimumHeight)=>TryInspect(bytes,out var info)&&info.Width>=minimumWidth&&info.Height>=minimumHeight;

    public static bool TryMeasure(byte[] bytes,out double score)
    {
        score=0;if(!TryInspect(bytes,out var info)||!IsValidHero(info))return false;
        try
        {
            using var stream=new MemoryStream(bytes,false);using var image=new Bitmap(stream);var values=new List<double>();var detail=0d;var previous=-1d;var stepX=Math.Max(1,image.Width/48);var stepY=Math.Max(1,image.Height/24);
            for(var y=0;y<image.Height;y+=stepY)for(var x=0;x<image.Width;x+=stepX){var color=image.GetPixel(x,y);var light=.2126*color.R+.7152*color.G+.0722*color.B;values.Add(light);if(previous>=0)detail+=Math.Abs(light-previous);previous=light;}
            var average=values.Average();var contrast=Math.Sqrt(values.Sum(value=>(value-average)*(value-average))/values.Count);var averageDetail=detail/Math.Max(1,values.Count-1);if(average<22||average>238||contrast<12||averageDetail<2.5)return false;
            score=BasicScore(info,0,16d/9d)+contrast/32+averageDetail/24;return true;
        }
        catch{return false;}
    }

    private static (string Mime,string Format,string Extension)? DetectFormat(ReadOnlySpan<byte> bytes)
    {
        if(bytes.Length>=8&&bytes[..8].SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}))return("image/png","png",".png");
        if(bytes.Length>=3&&bytes[0]==0xff&&bytes[1]==0xd8&&bytes[2]==0xff)return("image/jpeg","jpeg",".jpg");
        if(bytes.Length>=6&&(bytes[..6].SequenceEqual("GIF87a"u8)||bytes[..6].SequenceEqual("GIF89a"u8)))return("image/gif","gif",".gif");
        if(bytes.Length>=2&&bytes[0]=='B'&&bytes[1]=='M')return("image/bmp","bmp",".bmp");
        if(bytes.Length>=12&&bytes[..4].SequenceEqual("RIFF"u8)&&bytes.Slice(8,4).SequenceEqual("WEBP"u8))return("image/webp","webp",".webp");
        return null;
    }
}
