using SynCore.App.Services;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleBackgroundCustomizationV0528Tests
{
    [Fact]
    public async Task PngAndJpegValidateLoadOnceAndPreserveTheirAspectRatio()
    {
        var png=Path.Combine(FindCodigo(),"Assets","Console","Backgrounds","console-default.png");var jpg=Path.Combine(Path.GetTempPath(),"gsh-background-"+Guid.NewGuid().ToString("N")+".jpg");CreateJpeg(jpg,320,90);
        try
        {
            Assert.True(await ConsoleBackgroundImageService.ValidateAsync(png));Assert.True(await ConsoleBackgroundImageService.ValidateAsync(jpg));
            var first=Assert.IsAssignableFrom<BitmapSource>(ConsoleBackgroundImageService.TryLoad(jpg));var second=ConsoleBackgroundImageService.TryLoad(jpg);Assert.Same(first,second);Assert.Equal(320,first.PixelWidth);Assert.Equal(90,first.PixelHeight);
        }
        finally{if(File.Exists(jpg))File.Delete(jpg);}
    }

    [Fact]
    public async Task InvalidOrDeletedImageFallsBackSafely()
    {
        var path=Path.Combine(Path.GetTempPath(),"gsh-bad-background-"+Guid.NewGuid().ToString("N")+".png");await File.WriteAllTextAsync(path,"not an image");Assert.False(await ConsoleBackgroundImageService.ValidateAsync(path));File.Delete(path);Assert.False(await ConsoleBackgroundImageService.ValidateAsync(path));Assert.Null(ConsoleBackgroundImageService.TryLoad(path));
    }

    [Fact]
    public void GameBackgroundHasPriorityOverCustomFallback()
    {
        var game=Path.Combine(Path.GetTempPath(),"gsh-game-background-"+Guid.NewGuid().ToString("N")+".jpg");var custom=Path.Combine(Path.GetTempPath(),"gsh-custom-background-"+Guid.NewGuid().ToString("N")+".jpg");CreateJpeg(game,640,360);CreateJpeg(custom,320,180);
        try
        {
            var image=Assert.IsAssignableFrom<BitmapSource>(ConsoleBackgroundImageService.Load(game,custom));
            Assert.Equal(640,image.PixelWidth);Assert.Equal(360,image.PixelHeight);
        }
        finally{if(File.Exists(game))File.Delete(game);if(File.Exists(custom))File.Delete(custom);}
    }

    [Fact]
    public void EmbeddedFallbackBackgroundUsesOneLazyFrozenResource()
    {
        var source=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App","Services","ConsoleBackgroundImageService.cs"));Assert.Contains("Lazy<ImageSource> DefaultImage",source);Assert.Contains("??DefaultImage.Value",source);
    }

    [Fact]
    public async Task BackgroundPreferencePersistsLocallyAndNeverEntersRemoteModels()
    {
        var settings=new MemorySettings();var service=new ConsolePreferencesService(settings);var value=await service.LoadAsync();value.CustomBackgroundImagePath=Path.Combine(Path.GetTempPath(),"private-background.png");await service.SaveAsync(value);Assert.Equal(Path.GetFullPath(value.CustomBackgroundImagePath),(await service.LoadAsync()).CustomBackgroundImagePath);
        var remote=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.Infrastructure","RemoteLibraryServices.cs"));Assert.DoesNotContain("CustomBackgroundImagePath",remote);
    }

    [Fact]
    public void ConsoleUsesNonDeformingCachedBackgroundAndKeepsAllLegibilityLayers()
    {
        var codigo=FindCodigo();var xaml=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","ConsoleShellView.xaml"))+File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","ConsoleShellWindow.xaml"));var viewModel=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","ConsoleShellViewModel.cs"));
        Assert.Contains("Stretch=\"UniformToFill\"",xaml);Assert.Contains("BitmapScalingMode=\"HighQuality\"",xaml);Assert.Contains("<BitmapCache/>",xaml);Assert.Contains("LinearGradientBrush",xaml);Assert.Contains("RadialGradientBrush",xaml);Assert.Contains("ConsoleThemeBackgroundSoftColor",xaml);
        foreach(var token in new[]{"IsLibrary","IsTransferCenterVisible","IsQuickMenu","IsSettings","GameActionsOverlay"})Assert.Contains(token,xaml);
        Assert.DoesNotContain("Action(\"Imagen personalizada\"",viewModel);Assert.DoesNotContain("Action(\"Restaurar imagen\"",viewModel);
        Assert.Contains("ConsoleBackgroundImageService.Load",viewModel);Assert.Contains("Preferences.CustomBackgroundImagePath",viewModel);
    }

    private static void CreateJpeg(string path,int width,int height)
    {
        var stride=width*4;var pixels=new byte[stride*height];for(var index=0;index<pixels.Length;index+=4){pixels[index]=30;pixels[index+1]=80;pixels[index+2]=160;pixels[index+3]=255;}
        var bitmap=BitmapSource.Create(width,height,96,96,PixelFormats.Bgra32,null,pixels,stride);var encoder=new JpegBitmapEncoder{QualityLevel=88};encoder.Frames.Add(BitmapFrame.Create(bitmap));using var stream=File.Create(path);encoder.Save(stream);
    }
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory!.FullName;}
    private sealed class MemorySettings:SynCore.Core.ISettingsRepository
    {
        private readonly Dictionary<string,string?> values=[];public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));public Task SetAsync(string key,string? value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}public Task<IReadOnlyDictionary<string,string?>> GetAllAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyDictionary<string,string?>>(values);
    }
}
