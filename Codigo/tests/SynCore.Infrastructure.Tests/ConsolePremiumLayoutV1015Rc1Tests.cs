using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsolePremiumLayoutV1015Rc1Tests
{
    [Fact]
    public void BackgroundUsesIndependentFullscreenLayersWithoutDeformation()
    {
        var xaml=AppFile("ConsoleShellView.xaml");var background=Slice(xaml,"x:Name=\"BackgroundLayer\"","x:Name=\"PrimaryContent\"");
        Assert.Contains("x:Name=\"MainArtwork\"",background);Assert.Contains("x:Name=\"AmbientBackground\"",background);Assert.Contains("x:Name=\"AmbientMainArtwork\"",background);Assert.Contains("x:Name=\"ContrastOverlays\"",background);Assert.Contains("Stretch=\"UniformToFill\"",background);Assert.Contains("Stretch=\"Uniform\"",background);Assert.DoesNotContain("Stretch=\"Fill\"",background);Assert.Contains("<ScaleTransform",background);Assert.Contains("<TranslateTransform",background);Assert.DoesNotContain("LayoutTransform",background);
    }

    [Fact]
    public void CarouselIsFloatingAndItsGeometryDoesNotSizeTheBackground()
    {
        var xaml=AppFile("ConsoleShellView.xaml");Assert.Contains("x:Name=\"LibraryExperience\"",xaml);Assert.Contains("VerticalAlignment=\"{Binding CarouselVerticalAlignment}\"",xaml);Assert.Contains("ScaleX=\"{Binding CarouselScale}\"",xaml);Assert.Contains("Y=\"{Binding CarouselVerticalOffset}\"",xaml);Assert.Contains("CarouselItemMargin",xaml);Assert.True(xaml.IndexOf("x:Name=\"BackgroundLayer\"",StringComparison.Ordinal)<xaml.IndexOf("x:Name=\"GameCarousel\"",StringComparison.Ordinal));
    }

    [Fact]
    public void LogoIsPrimaryAndTitleAlwaysHasASafeFallback()
    {
        var shell=AppFile("ConsoleShellView.xaml");var details=AppFile("ConsoleGameDetails.xaml");Assert.Contains("x:Name=\"GameIdentity\"",details);Assert.Contains("DisplayedLogo",details);Assert.Contains("ShowIdentityFallbackTitle",details);Assert.Contains("ShowSecondaryGameTitle",details);
    }

    

    [Fact]
    public async Task LegacyPreferencesReceiveSafeDefaultsAndAreNormalized()
    {
        var settings=new MemorySettings();await settings.SetAsync(ConsolePreferencesService.Key,"{\"SchemaVersion\":9,\"CoverSize\":\"Grande\",\"CarouselPosition\":\"Fuera\",\"CarouselVerticalOffset\":999,\"CarouselSpacing\":2}");var value=await new ConsolePreferencesService(settings).LoadAsync();Assert.Equal(14,value.SchemaVersion);Assert.Equal("Arriba",value.CarouselPosition);Assert.Equal(120,value.CarouselVerticalOffset);Assert.Equal(112,value.CarouselCoverSize);Assert.Equal(2,value.CarouselSpacing);Assert.False(value.ShowGameTitle);
    }

    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",name));
    private static string Slice(string value,string start,string end){var from=value.IndexOf(start,StringComparison.Ordinal);var to=value.IndexOf(end,from,StringComparison.Ordinal);Assert.True(from>=0&&to>from);return value[from..to];}
    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}
    private sealed class MemorySettings:ISettingsRepository
    {
        private readonly Dictionary<string,string> values=[];
        public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));
        public Task SetAsync(string key,string value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}
    }
}
