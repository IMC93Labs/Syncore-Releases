using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleBackgroundMotionV1015Rc18Tests
{
    [Theory]
    [InlineData("Estático","Lenta","Static")]
    [InlineData("Zoom lento","Normal","SlowZoom")]
    [InlineData("Pan suave","Rápida","SoftPan")]
    public async Task MotionAndSpeedPersistAcrossRestart(string motion,string speed,string kind)
    {
        var settings=new MemorySettings();var service=new ConsolePreferencesService(settings);var value=await service.LoadAsync();value.BackgroundMotion=motion;value.BackgroundMotionSpeed=speed;await service.SaveAsync(value);
        var restored=await new ConsolePreferencesService(settings).LoadAsync();Assert.Equal(motion,restored.BackgroundMotion);Assert.Equal(speed,restored.BackgroundMotionSpeed);Assert.Equal(kind,ConsoleBackgroundMotionProfile.From(restored).Kind.ToString());
    }

    [Fact]
    public void ReduceAnimationsForcesStaticWithoutChangingSavedPreference()
    {
        var preferences=new ConsolePreferences{BackgroundMotion="Pan suave",BackgroundMotionSpeed="Rápida",ReduceAnimations=true};var profile=ConsoleBackgroundMotionProfile.From(preferences);
        Assert.Equal(ConsoleBackgroundMotionKind.Static,profile.Kind);Assert.Equal("Pan suave",preferences.BackgroundMotion);preferences.ReduceAnimations=false;Assert.Equal(ConsoleBackgroundMotionKind.SoftPan,ConsoleBackgroundMotionProfile.From(preferences).Kind);
    }

    [Fact]
    public void ModesHaveBoundedTransformOnlyProfiles()
    {
        var zoom=ConsoleBackgroundMotionProfile.From(new(){BackgroundMotion="Zoom lento",BackgroundMotionSpeed="Normal"});var pan=ConsoleBackgroundMotionProfile.From(new(){BackgroundMotion="Pan suave",BackgroundMotionSpeed="Normal"});
        Assert.InRange(zoom.Scale,1.04,1.05);Assert.Equal(0,zoom.OffsetXRatio);Assert.InRange(pan.Scale,1.04,1.06);Assert.InRange(Math.Abs(pan.OffsetXRatio),.015,.025);Assert.InRange(Math.Abs(pan.OffsetYRatio),.015,.025);Assert.NotSame(zoom,pan);
    }

    [Fact]
    public void SpeedChangesCycleDurationWithoutHidingTheEffect()
    {
        static ConsoleBackgroundMotionProfile Profile(string speed)=>ConsoleBackgroundMotionProfile.From(new(){BackgroundMotion="Pan suave",BackgroundMotionSpeed=speed});var slow=Profile("Lenta");var normal=Profile("Normal");var fast=Profile("Rápida");
        Assert.Equal(TimeSpan.FromSeconds(20),slow.Duration);Assert.Equal(TimeSpan.FromSeconds(12),normal.Duration);Assert.Equal(TimeSpan.FromSeconds(8),fast.Duration);Assert.Equal(slow.Scale,normal.Scale);Assert.Equal(normal.Scale,fast.Scale);Assert.Equal(slow.OffsetXRatio,fast.OffsetXRatio);
    }

    [Fact]
    public void ViewStopsPreviousAnimationAndUsesRenderTransformForEveryBackgroundChange()
    {
        var codigo=FindCodigo();var xaml=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","ConsoleShellView.xaml"));var view=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","ConsoleShellView.xaml.cs"));var model=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","ConsoleShellViewModel.cs"));
        var target=xaml.IndexOf("x:Name=\"MainArtwork\"",StringComparison.Ordinal);Assert.True(target>=0);Assert.True(xaml.IndexOf("x:Name=\"FullscreenCoverArtwork\"",target,StringComparison.Ordinal)>target);Assert.True(xaml.IndexOf("x:Name=\"AmbientBackground\"",target,StringComparison.Ordinal)>target);Assert.True(xaml.IndexOf("x:Name=\"AmbientMainArtwork\"",target,StringComparison.Ordinal)>target);Assert.Contains("BackgroundMotionScale",xaml);Assert.Contains("BackgroundMotionTranslate",xaml);Assert.Contains("<Grid.RenderTransform>",xaml);Assert.Contains("nameof(ConsoleShellViewModel.BackgroundPath)",view);Assert.Contains("StopBackgroundMotion();if(!IsLoaded",view);Assert.Contains("ActualWidth",view);Assert.Contains("OffsetXRatio",view);Assert.Contains("Unloaded+=",view);Assert.Contains("HandoffBehavior.SnapshotAndReplace",view);Assert.Contains("Movimiento del fondo",model);Assert.Contains("Velocidad",model);
    }

    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}
    private sealed class MemorySettings:ISettingsRepository
    {
        private readonly Dictionary<string,string?> values=[];public Task<string?> GetAsync(string key,CancellationToken ct=default)=>Task.FromResult(values.GetValueOrDefault(key));public Task SetAsync(string key,string value,CancellationToken ct=default){values[key]=value;return Task.CompletedTask;}
    }
}
