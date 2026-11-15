using SynCore.App;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleVisualPolishV1015Rc2Tests
{
    [Fact]
    public void AmbientFitBlendsTheSharpArtworkIntoItsAmbientCopy()
    {
        var xaml=AppFile("ConsoleShellView.xaml");var ambient=Slice(xaml,"x:Name=\"AmbientBackground\"","x:Name=\"ContrastOverlays\"");
        Assert.Contains("x:Name=\"AmbientMainArtwork\"",ambient);Assert.Contains("Image.OpacityMask",ambient);Assert.Contains("LinearGradientBrush",ambient);Assert.Contains("#00FFFFFF",ambient);Assert.Contains("#FFFFFFFF",ambient);Assert.Contains("Stretch=\"Uniform\"",ambient);Assert.DoesNotContain("AmbientMainArtwork.Effect",ambient);Assert.DoesNotContain("Stretch=\"Fill\"",ambient);
    }

    [Fact]
    public void ContrastOverlaysRemainGradientsInsteadOfSolidBlackPanels()
    {
        var xaml=AppFile("ConsoleShellView.xaml");var overlays=Slice(xaml,"x:Name=\"ContrastOverlays\"","x:Name=\"PrimaryContent\"");
        Assert.Contains("LinearGradientBrush",overlays);Assert.Contains("RadialGradientBrush",overlays);Assert.Contains("#00000000",overlays);Assert.DoesNotContain("#A8000000",overlays);Assert.DoesNotContain("#C0000000",overlays);
    }

    [Fact]
    public void IdentityNeverRepeatsTheFallbackTitleAndCanRecoverTheSelectedLogo()
    {
        var viewModel=AppFile("ConsoleShellViewModel.cs");Assert.Contains("Preferences.ShowGameTitle&&HasDisplayedLogo",viewModel);
        var root=Path.Combine(Path.GetTempPath(),"gsh-rc2-logo-"+Guid.NewGuid().ToString("N"));try
        {
            var paths=new AppPaths(false,localAppDataOverride:root);var logo=Path.Combine(root,"logo.png");Directory.CreateDirectory(Path.GetDirectoryName(logo)!);File.WriteAllBytes(logo,[1,2,3]);var game=new Game{Id=Guid.NewGuid(),Name="Juego",LogoPath=logo};
            Assert.Equal(logo,ConsoleShellViewModel.ResolveAvailableLogo(game,paths));
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    [Fact]
    public void SettingsCategoriesScrollAndProviderSettingsUseTheShellCategory()
    {
        var xaml=AppFile("ConsoleShellView.xaml");Assert.Contains("ScrollViewer.VerticalScrollBarVisibility=\"Auto\"",xaml);Assert.Contains("SettingsCategoryList_SelectionChanged",xaml);Assert.Contains("Binding IsScraperSettings",xaml);Assert.Contains("<RowDefinition Height=\"*\"/><RowDefinition Height=\"Auto\"/>",xaml);
        var code=AppFile("ConsoleShellView.xaml.cs");Assert.Contains("SettingsCategoryList.ScrollIntoView",code);
    }

    [Theory]
    [InlineData(1920,1080)]
    [InlineData(2560,1440)]
    [InlineData(3840,2160)]
    public void ConsoleSurfaceKeepsAdaptiveLayoutAtSupportedResolutions(int width,int height)
    {
        Assert.Equal(16d/9d,(double)width/height,6);var xaml=AppFile("ConsoleShellView.xaml");Assert.Contains("<Viewbox Stretch=\"Uniform\">",xaml);Assert.Contains("Width=\"1920\" Height=\"1080\"",xaml);
    }

    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",name));
    private static string Slice(string value,string start,string end){var from=value.IndexOf(start,StringComparison.Ordinal);var to=value.IndexOf(end,from,StringComparison.Ordinal);Assert.True(from>=0&&to>from);return value[from..to];}
    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}
}
