using SynCore.App.Services;
using SynCore.Core;
using System.Windows.Media.Imaging;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class AddGameSummaryPolishV053Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v053-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public void ExecutableIconPrecedesGenericRemoteSquareAndCachesIt()
    {
        var remote=Image("remote.png",96,96,true);var cover=Image("cover.png",120,200);var exe=Image("exe.png",64,64);var service=new AutomaticGameIconService(Path.Combine(root,"cache"));var candidate=new GameCandidate{ProviderId="steam-public",ExternalId="42",ThumbnailPath=remote};var metadata=new GameMetadata{ExternalId="42",ProviderId="steam-public"};
        var first=service.Resolve(candidate,metadata,cover,null,exe);var second=service.Resolve(candidate,metadata,cover,null,exe);
        Assert.Equal(AutomaticIconSourceKind.Executable,first!.Source);Assert.Equal(first.Path,second!.Path);Assert.Single(Directory.GetFiles(Path.Combine(root,"cache")));AssertSquare(first.Path);
    }

    [Fact]
    public void CoverAndHeroAreNotUsedAsAutomaticIcons()
    {
        var remoteWide=Image("remote-wide.png",240,100);var cover=Image("portrait.png",100,220);var background=Image("hero.png",320,120);var service=new AutomaticGameIconService(Path.Combine(root,"cache"));var candidate=new GameCandidate{ProviderId="fixture",ExternalId="6",ThumbnailPath=remoteWide};
        Assert.Null(service.Resolve(candidate,null,cover,background,null));
    }

    [Fact]
    public void ExecutableIconIsTheLastFallback()
    {
        var exe=Image("exe.png",48,64,true);var result=new AutomaticGameIconService(Path.Combine(root,"cache")).Resolve(new GameCandidate{ProviderId="fixture",ExternalId="9"},null,null,null,exe);Assert.Equal(AutomaticIconSourceKind.Executable,result!.Source);AssertSquare(result.Path);
    }

    [Fact]
    public void CompactSummaryHidesPathsAndKeepsAllActionsAccessible()
    {
        var xaml=AppFile("AddGameWizardWindow.xaml");var code=AppFile("AddGameWizardWindow.xaml.cs");
        foreach(var text in new[]{"SummaryHeaderTitle","Ficha completa que se guardará","IconPlaceholder","CoverPlaceholder","BackgroundPlaceholder","DescriptionPlaceholder","SummaryIconMedia","SummaryCoverMedia","SummaryBackgroundMedia"})Assert.Contains(text,xaml);
        foreach(var removed in new[]{"IconPathBox","CoverPathBox","BackgroundPathBox","Rutas de imágenes e icono","Información preparada","Portada encontrada","Fondo encontrado","Descripción encontrada","Ver descripción completa","Reintentar información"})Assert.DoesNotContain(removed,xaml);
        Assert.Contains("Grid.Row=\"2\" Background=\"{DynamicResource SynCore.Brush.Surface}\"",xaml);Assert.Contains("BackButton",xaml);Assert.Contains("NextButton",xaml);Assert.Contains("VerticalScrollBarVisibility=\"Auto\" HorizontalScrollBarVisibility=\"Disabled\"",xaml);Assert.Contains("EnsureAutomaticIcon",code);Assert.Contains("UserEditedMetadataFields.Contains(nameof(Game.IconPath))",code);
    }

    [Fact]
    public void ManualIconRemainsProtectedFromAutomaticMetadata()
    {
        var game=new Game{IconPath="manual.png"};game.UserEditedMetadataFields.Add(nameof(Game.IconPath));GameMetadataMerger.Apply(game,new GameMetadata{IconPath="remote.png",ProviderId="steam-public",ExternalId="42"});Assert.Equal("manual.png",game.IconPath);Assert.Equal("42",game.MetadataExternalId);
    }

    private string Image(string name,int width,int height,bool transparent=false)
    {
        Directory.CreateDirectory(root);var path=Path.Combine(root,name);using var bitmap=new System.Drawing.Bitmap(width,height,System.Drawing.Imaging.PixelFormat.Format32bppArgb);using(var graphics=System.Drawing.Graphics.FromImage(bitmap)){graphics.Clear(transparent?System.Drawing.Color.Transparent:System.Drawing.Color.DarkBlue);graphics.FillRectangle(System.Drawing.Brushes.Orange,width/4,height/4,width/2,height/2);}bitmap.Save(path,System.Drawing.Imaging.ImageFormat.Png);return path;
    }
    private static void AssertSquare(string path){using var stream=File.OpenRead(path);var frame=BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];Assert.Equal(256,frame.PixelWidth);Assert.Equal(256,frame.PixelHeight);}
    private static bool HasTransparency(string path){using var bitmap=new System.Drawing.Bitmap(path);return Enumerable.Range(0,bitmap.Width).Any(x=>bitmap.GetPixel(x,0).A<255);}
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",name));
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
}
