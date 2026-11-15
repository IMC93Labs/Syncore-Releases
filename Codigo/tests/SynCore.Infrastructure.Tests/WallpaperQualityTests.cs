using SynCore.Infrastructure;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class WallpaperQualityTests
{
    [Fact]
    public void ExpandsOnlyWallpaperGallery()
    {
        Assert.Equal(72,UnifiedVisualAssetScorer.CandidateLimit(VisualAssetLogicalType.FullscreenBackground));
        Assert.Equal(24,UnifiedVisualAssetScorer.CandidateLimit(VisualAssetLogicalType.Cover));
    }
}
