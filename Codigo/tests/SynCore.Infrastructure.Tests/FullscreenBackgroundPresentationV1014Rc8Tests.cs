using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Media.Imaging;
using SynCore.App.Services;
using SynCore.Infrastructure;
using Xunit;
#pragma warning disable CA1416

namespace SynCore.Infrastructure.Tests;

public sealed class FullscreenBackgroundPresentationV1014Rc8Tests
{
    [Theory]
    [InlineData(1920,1080,ConsoleBackgroundPresentationMode.FullscreenCover)]
    [InlineData(3840,2160,ConsoleBackgroundPresentationMode.FullscreenCover)]
    [InlineData(3840,1240,ConsoleBackgroundPresentationMode.AmbientFit)]
    [InlineData(1920,620,ConsoleBackgroundPresentationMode.AmbientFit)]
    public void PresentationModeUsesAspectRatioWithoutChangingSelection(int width,int height,ConsoleBackgroundPresentationMode expected)
        =>Assert.Equal(expected,ConsoleBackgroundImageService.PresentationFor(width,height));

    [Fact]
    public void RenderDecodeAdaptsToMonitorWidthAndPreservesAspectRatio()
    {
        var path=CreateImage(3840,2160);try{foreach(var width in new[]{1920,2560,3840}){ConsoleBackgroundImageService.Invalidate(path);ConsoleBackgroundImageService.SetDecodePixelWidth(width);var image=Assert.IsAssignableFrom<BitmapSource>(ConsoleBackgroundImageService.TryLoad(path));Assert.Equal(width,image.PixelWidth);Assert.Equal(16d/9,image.PixelWidth/(double)image.PixelHeight,2);}}finally{ConsoleBackgroundImageService.Invalidate(path);File.Delete(path);}
    }

    [Fact]
    public void ManualUltraWideBackgroundUsesAmbientFitAndIsNeverDeformed()
    {
        var path=CreateImage(1920,620);try{ConsoleBackgroundImageService.SetDecodePixelWidth(1920);var image=Assert.IsAssignableFrom<BitmapSource>(ConsoleBackgroundImageService.TryLoad(path));Assert.Equal(ConsoleBackgroundPresentationMode.AmbientFit,ConsoleBackgroundImageService.PresentationFor(image));Assert.Equal(1920d/620,image.PixelWidth/(double)image.PixelHeight,2);var xaml=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App","ConsoleShellView.xaml"));Assert.DoesNotContain("Stretch=\"Fill\"",xaml);Assert.Contains("Stretch=\"Uniform\"",xaml);Assert.Contains("Stretch=\"UniformToFill\"",xaml);}finally{ConsoleBackgroundImageService.Invalidate(path);File.Delete(path);}
    }

    [Fact]
    public void RankingModelKeepsOrderedTopTwentyFourForAlternativePicker()
    {
        using var root=new TemporaryDirectory();var paths=new AppPaths(false,root.Path);paths.EnsureDirectories();var catalog=new AutomaticVisualSelectionCatalog(paths);var gameId=Guid.NewGuid();var ordered=Enumerable.Range(0,30).Select(index=>new RankedVisualCandidate(new(VisualAssetLogicalType.Cover,"provider",index.ToString(),"Grid","https://example.test/a.png",null,600,900,"image/png",null,1,[]),100-index,$"rank {index}")).ToArray();
        catalog.SetRankings(gameId,new Dictionary<VisualAssetLogicalType,IReadOnlyList<RankedVisualCandidate>>{{VisualAssetLogicalType.Cover,ordered},{VisualAssetLogicalType.Icon,ordered}});var result=catalog.GetRankings(gameId);Assert.Equal(UnifiedVisualAssetScorer.MaximumRankedCandidates,result[VisualAssetLogicalType.Cover].Count);Assert.Equal(Enumerable.Range(0,UnifiedVisualAssetScorer.MaximumRankedCandidates).Select(value=>value.ToString()),result[VisualAssetLogicalType.Cover].Select(value=>value.Candidate.ProviderAssetId));Assert.Equal(UnifiedVisualAssetScorer.MaximumRankedCandidates,result[VisualAssetLogicalType.Icon].Count);
    }

    private static string CreateImage(int width,int height){var path=Path.Combine(Path.GetTempPath(),$"gsh-bg-{Guid.NewGuid():N}.jpg");using var bitmap=new Bitmap(width,height);using(var graphics=Graphics.FromImage(bitmap))graphics.Clear(Color.DarkSlateBlue);bitmap.Save(path,ImageFormat.Jpeg);return path;}
    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}
    private sealed class TemporaryDirectory:IDisposable{public TemporaryDirectory(){Path=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"gsh-ranking-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(Path);}public string Path{get;}public void Dispose(){try{Directory.Delete(Path,true);}catch{}}}
}
