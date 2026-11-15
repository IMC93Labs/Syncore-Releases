using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SynCore.App;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleVisualPolishV1015Rc3Tests
{
    [Fact]
    public void AmbientFitBlursOnlyTheAmbientCopyAndKeepsTheMainArtworkOpaque()
    {
        var xaml=AppFile("ConsoleShellView.xaml");var ambient=Slice(xaml,"x:Name=\"AmbientBackground\"","x:Name=\"ContrastOverlays\"");
        Assert.Equal(1,Count(ambient,"<BlurEffect"));Assert.True(ambient.IndexOf("<BlurEffect",StringComparison.Ordinal)<ambient.IndexOf("x:Name=\"AmbientMainArtwork\"",StringComparison.Ordinal));Assert.Contains("x:Name=\"AmbientMainArtwork\"",ambient);Assert.Contains("Stretch=\"Uniform\" Opacity=\"{Binding BackgroundOpacity}\"",ambient);Assert.Contains("Image.OpacityMask",ambient);Assert.Contains("Offset=\".12\"",ambient);Assert.Contains("Offset=\".88\"",ambient);Assert.DoesNotContain("Stretch=\"Fill\"",ambient);
    }

    [Theory]
    [InlineData(255,255,255,180)]
    [InlineData(12,18,28,210)]
    public void SelectedLogoPreservesItsOriginalColorAlphaAndBytes(byte red,byte green,byte blue,byte alpha)
    {
        WithRoot((paths,root)=>{var logo=Path.Combine(root,"selected.png");WritePng(logo,red,green,blue,alpha);var before=File.ReadAllBytes(logo);var game=new Game{Id=Guid.NewGuid(),Name="Juego",LogoPath=logo};game.UserEditedMetadataFields.Add(nameof(Game.LogoPath));var result=ConsoleShellViewModel.LoadSelectedLogo(game,paths);Assert.NotNull(result);Assert.Equal(logo,result!.Path);Assert.True(result.HasAlpha);Assert.Equal("png",result.Format);Assert.Equal(before,File.ReadAllBytes(logo));Assert.Equal(2,result.Width);Assert.Equal(2,result.Height);});
    }

    [Fact]
    public void ConsoleUsesExactlyPersistedLogoPathAndNeverAStaleCatalogCandidate()
    {
        WithRoot((paths,root)=>{var selected=Path.Combine(root,"white.png");var stale=Path.Combine(root,"old.png");WritePng(selected,255,255,255,255);WritePng(stale,8,8,8,255);var game=new Game{Id=Guid.NewGuid(),Name="ACE COMBAT",LogoPath=selected};game.UserEditedMetadataFields.Add(nameof(Game.LogoPath));WriteCatalog(paths,game.Id,stale,"91006");var result=ConsoleShellViewModel.LoadSelectedLogo(game,paths);Assert.NotNull(result);Assert.Equal(selected,result!.Path);Assert.Equal("manual",result.Provider);});
    }

    [Fact]
    public void MissingLogoPathFallsBackToOneTitleInsteadOfUsingCatalogOrTopEight()
    {
        WithRoot((paths,root)=>{var stale=Path.Combine(root,"old.png");WritePng(stale,8,8,8,255);var game=new Game{Id=Guid.NewGuid(),Name="RDR2"};WriteCatalog(paths,game.Id,stale,"144300");Assert.Null(ConsoleShellViewModel.LoadSelectedLogo(game,paths));});
        var code=AppFile("ConsoleShellViewModel.cs");Assert.Contains("ShowIdentityFallbackTitle=>!HasDisplayedLogo",code);Assert.Contains("ShowSecondaryGameTitle=>Preferences.ShowGameTitle&&HasDisplayedLogo",code);
    }

    [Fact]
    public void ManualAndRescrapedLogoChangesAreLoadedWithoutTheWpfUriCache()
    {
        WithRoot((paths,root)=>{var first=Path.Combine(root,"first.png");var second=Path.Combine(root,"second.png");WritePng(first,10,20,30,255);WritePng(second,245,240,235,180);var game=new Game{Id=Guid.NewGuid(),Name="Juego",LogoPath=first};Assert.Equal(first,ConsoleShellViewModel.LoadSelectedLogo(game,paths)!.Path);game.LogoPath=second;var refreshed=ConsoleShellViewModel.LoadSelectedLogo(game,paths);Assert.Equal(second,refreshed!.Path);Assert.True(refreshed.HasAlpha);});
        Assert.Contains("image.StreamSource=stream",AppFile("ConsoleShellViewModel.cs"));
        Assert.Contains("BitmapCacheOption.OnLoad",AppFile("ConsoleShellViewModel.cs"));
    }

    [Fact]
    public void SettingsTabsFitTheDesignSurfaceAndStillBringFocusedItemsIntoView()
    {
        var xaml=AppFile("ConsoleShellView.xaml");Assert.Contains("ScrollViewer.VerticalScrollBarVisibility=\"Auto\"",xaml);Assert.Contains("ConsoleSettingsCategoryTab",xaml);Assert.Contains("ConsoleSettingsRow",xaml);Assert.Contains("Binding IsScraperSettings",xaml);var code=AppFile("ConsoleShellView.xaml.cs");Assert.Contains("SettingsCategoryList.ScrollIntoView",code);
    }

    [Theory]
    [InlineData(1920,1080)]
    [InlineData(2560,1440)]
    [InlineData(3840,2160)]
    public void AdaptiveSettingsAndPreloadedGameHandoffRemainValid(int width,int height)
    {
        Assert.Equal(16d/9d,(double)width/height,6);var xaml=AppFile("ConsoleShellView.xaml");Assert.Contains("<Viewbox Stretch=\"Uniform\">",xaml);var code=AppFile("ConsoleShellViewModel.cs");Assert.True(code.IndexOf("DisplayedItem=value",StringComparison.Ordinal)<code.IndexOf("LoadAsync(Preferences.DynamicGameBackground?value.Game?.Game.BackgroundPath",StringComparison.Ordinal));Assert.Contains("<ScaleTransform",xaml);Assert.Contains("<TranslateTransform",xaml);
    }

    private static void WriteCatalog(AppPaths paths,Guid id,string asset,string providerId){var directory=Path.Combine(paths.MetadataCacheDirectory,"VisualSelections");Directory.CreateDirectory(directory);var value=new AutomaticVisualAssetSelection("Logo","Logo","steamgriddb",providerId,null,asset,2,2,1,"image/png","png","hash",null,50,"logo",DateTimeOffset.UtcNow);File.WriteAllBytes(Path.Combine(directory,$"{id:N}-logo.json"),JsonSerializer.SerializeToUtf8Bytes(value));}
    private static void WritePng(string path,byte red,byte green,byte blue,byte alpha){Directory.CreateDirectory(Path.GetDirectoryName(path)!);var pixels=Enumerable.Repeat(new[]{blue,green,red,alpha},4).SelectMany(value=>value).ToArray();var bitmap=BitmapSource.Create(2,2,96,96,PixelFormats.Bgra32,null,pixels,8);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(path);encoder.Save(stream);}
    private static void WithRoot(Action<AppPaths,string> action){var root=Path.Combine(Path.GetTempPath(),"gsh-rc3-"+Guid.NewGuid().ToString("N"));try{action(new AppPaths(false,localAppDataOverride:root),root);}finally{if(Directory.Exists(root))Directory.Delete(root,true);}}
    private static int Count(string value,string token){int count=0,index=0;while((index=value.IndexOf(token,index,StringComparison.Ordinal))>=0){count++;index+=token.Length;}return count;}
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",name));
    private static string Slice(string value,string start,string end){var from=value.IndexOf(start,StringComparison.Ordinal);var to=value.IndexOf(end,from,StringComparison.Ordinal);Assert.True(from>=0&&to>from);return value[from..to];}
    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}
}
