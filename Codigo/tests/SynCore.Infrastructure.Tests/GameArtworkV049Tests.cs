using System.Windows.Media;
using System.Windows.Media.Imaging;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

[Collection("GameArtworkCache")]
public sealed class GameArtworkV049Tests : IDisposable
{
    private static readonly string Codigo=FindCodigo();
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-art-v049-"+Guid.NewGuid().ToString("N"));
    public GameArtworkV049Tests()=>Directory.CreateDirectory(root);
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact] public void MissingArtworkUsesOfficialSynCoreResource()
    {
        Assert.Equal("/SynCore;component/Assets/Branding/SynCore/syncore-app-icon-1024.png",GameArtworkResolver.ResolvePath(null,null));
        WpfTestHost.Run(()=>Assert.IsAssignableFrom<BitmapSource>(GameArtworkResolver.Resolve(null,null)));
    }

    [Fact] public void EmptyMissingZeroCorruptAndUnsupportedPathsUseFallback()
    {
        var zero=Path.Combine(root,"zero.png");File.WriteAllBytes(zero,[]);
        var corrupt=Path.Combine(root,"corrupt.png");File.WriteAllText(corrupt,"not an image");
        var unsupported=Path.Combine(root,"image.txt");File.WriteAllText(unsupported,"plain text");
        foreach(var path in new string?[]{null,"",Path.Combine(root,"missing.png"),zero,corrupt,unsupported})Assert.Equal(GameArtworkResolver.DefaultCover,GameArtworkResolver.ResolvePath(path));
    }

    [Fact] public void TransparentWhiteAndInformationlessIconsAreRejected()
    {
        var transparent=Write("transparent.png",(_,_)=>Color.FromArgb(0,0,0,0));
        var white=Write("white.png",(_,_)=>Colors.White);
        var flat=Write("flat.png",(_,_)=>Color.FromRgb(20,30,40));
        Assert.False(GameArtworkResolver.IsValid(transparent));Assert.False(GameArtworkResolver.IsValid(white));Assert.False(GameArtworkResolver.IsValid(flat));
    }

    [Fact] public void ValidCoverWinsOverValidIconAndLoadsWithoutLocking()
    {
        var cover=Write("cover.png",(x,y)=>Color.FromRgb((byte)(20+x%180),(byte)(30+y%170),120));
        var icon=Write("icon.png",(x,y)=>Color.FromRgb(180,(byte)(20+x%100),(byte)(30+y%100)));
        Assert.Equal(Path.GetFullPath(cover),GameArtworkResolver.ResolvePath(cover,icon));
        var image=GameArtworkResolver.Resolve(cover,icon);Assert.True(image.Width>0);File.Delete(cover);Assert.False(File.Exists(cover));
    }

    [Fact] public void CorruptArtworkCanBeReplacedByValidArtworkWithoutRestart()
    {
        var path=Path.Combine(root,"replace.png");File.WriteAllText(path,"broken");Assert.False(GameArtworkResolver.IsValid(path));
        WriteAt(path,(x,y)=>Color.FromRgb((byte)(x*3%220),(byte)(y*5%220),100));Assert.True(GameArtworkResolver.IsValid(path));Assert.Equal(Path.GetFullPath(path),GameArtworkResolver.ResolvePath(path));
    }

    [Fact] public void RepeatedArtworkBindingsReuseDecodedImageAndInvalidateWhenFileChanges()
    {
        var path=Write("cached.png",(x,y)=>Color.FromRgb((byte)(20+x%180),(byte)(30+y%170),120));
        var first=GameArtworkResolver.Resolve(path,null);var second=GameArtworkResolver.Resolve(path,null);Assert.Same(first,second);
        WriteAt(path,(x,y)=>Color.FromRgb(180,(byte)(20+x%100),(byte)(30+y%100)));File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddSeconds(2));
        var changed=GameArtworkResolver.Resolve(path,null);Assert.NotSame(first,changed);
    }

    [Fact] public async Task ArtworkCanBeDecodedOffTheUiPathBeforeFirstBinding()
    {
        var path=Write("preloaded.png",(x,y)=>Color.FromRgb((byte)(20+x%180),(byte)(30+y%170),120));
        await GameArtworkResolver.PreloadAsync([(path,null)]);
        var first=GameArtworkResolver.Resolve(path,null);var second=GameArtworkResolver.Resolve(path,null);
        Assert.Same(first,second);Assert.True(first.IsFrozen);
    }

    [Fact] public void DesktopConsoleSearchAndDetailsUseTheCentralResolvedImage()
    {
        var model=File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App","MainViewModel.cs"));
        var shell=File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App","ConsoleShellView.xaml"));
        Assert.Contains("GameArtworkResolver.Resolve(game.CoverPath,game.IconPath)",model);
        Assert.True(shell.Split("ImagePath").Length>=3);Assert.Contains("DisplayedGame.ImagePath",shell);
        Assert.DoesNotContain("IconPath,game.CoverPath",model);
    }

    [Fact] public void BrandedDefaultCoverIsDarkVerticalAndEmbedded()
    {
        var asset=Path.Combine(Codigo,"Assets","Console","Images","default-game-cover.png");Assert.True(new FileInfo(asset).Length>100_000);
        var decoder=BitmapDecoder.Create(File.OpenRead(asset),BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);var frame=decoder.Frames[0];
        Assert.True(frame.PixelHeight>frame.PixelWidth);Assert.True(GameArtworkResolver.IsValid(asset));
        Assert.Contains(@"Assets\Console\Images\*.png",File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App","SynCore.App.csproj")));
    }

    private string Write(string name,Func<int,int,Color> color)=>WriteAt(Path.Combine(root,name),color);
    private static string WriteAt(string path,Func<int,int,Color> color)
    {
        const int width=64,height=64;var pixels=new byte[width*height*4];
        for(var y=0;y<height;y++)for(var x=0;x<width;x++){var value=color(x,y);var offset=(y*width+x)*4;pixels[offset]=value.B;pixels[offset+1]=value.G;pixels[offset+2]=value.R;pixels[offset+3]=value.A;}
        var source=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,width*4);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream=File.Create(path);encoder.Save(stream);return path;
    }
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
