using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleMotionLanguageV1015Rc27Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",name));

    [Fact]
    public void SharedMotionLanguageUsesFastNormalContextAndNonLinearEasing()
    {
        var tokens=AppFile("ConsoleVisualTokens.xaml");
        Assert.Contains("x:Key=\"ConsoleMotionFast\">0:0:0.12",tokens);
        Assert.Contains("x:Key=\"ConsoleMotionNormal\">0:0:0.18",tokens);
        Assert.Contains("x:Key=\"ConsoleMotionContext\">0:0:0.25",tokens);
        Assert.Contains("x:Key=\"ConsoleMotionEaseOut\" EasingMode=\"EaseOut\"",tokens);
        Assert.Contains("x:Key=\"ConsoleMotionEaseIn\" EasingMode=\"EaseIn\"",tokens);
        Assert.Equal(TimeSpan.FromMilliseconds(120),ConsoleUiMotion.FastFallback);
        Assert.Equal(TimeSpan.FromMilliseconds(180),ConsoleUiMotion.NormalFallback);
        Assert.Equal(TimeSpan.FromMilliseconds(250),ConsoleUiMotion.ContextFallback);
    }

    [Fact]
    public void OverlaysTabsFocusAndPreviewsUseReplaceableNonBlockingMotion()
    {
        var motion=AppFile(Path.Combine("Services","ConsoleUiMotion.cs"));var editor=AppFile("ConsoleGameEditorOverlay.xaml.cs");var shell=AppFile("ConsoleShellWindow.xaml.cs");var view=AppFile("ConsoleShellView.xaml.cs");
        Assert.Contains("HandoffBehavior.SnapshotAndReplace",motion);Assert.Contains("state.Generation!=generation",motion);Assert.DoesNotContain("Task.Delay",motion);
        foreach(var method in new[]{"ConsoleUiMotion.Show","ConsoleUiMotion.Hide","ConsoleUiMotion.Crossfade","ConsoleUiMotion.SwapImage","ConsoleUiMotion.FocusIn","ConsoleUiMotion.Confirm"})Assert.Contains(method,editor+shell+view);
        Assert.Contains("ConsoleMotionFast",motion);Assert.Contains("ConsoleMotionNormal",motion);
    }

    [Fact]
    public void ReduceAnimationsCompletesEveryNewMotionAndKeepsBackgroundStatic()
    {
        var motion=AppFile(Path.Combine("Services","ConsoleUiMotion.cs"));var editor=AppFile("ConsoleGameEditorOverlay.xaml.cs");var shell=AppFile("ConsoleShellWindow.xaml.cs");var view=AppFile("ConsoleShellView.xaml.cs");var styles=AppFile("ConsoleStyles.xaml");
        Assert.Contains("if(reduced)return",motion);Assert.Contains("if(reduced||",motion);Assert.Contains("CompleteTransientMotion",view);Assert.Contains("ConsoleEditor.CompleteMotion()",shell);Assert.Contains("ReducedAnimations",editor);
        Assert.Contains("ReducedMotion=\"{Binding ReducedAnimations}\"",AppFile("ConsoleShellView.xaml"));Assert.Contains("ConsoleBackgroundMotionKind.Static",AppFile(Path.Combine("Services","ConsoleBackgroundMotion.cs")));
    }

    [Fact]
    public void RapidReplacementAlwaysRestoresFinalOpacityAndTransforms()
    {
        var motion=AppFile(Path.Combine("Services","ConsoleUiMotion.cs"));
        Assert.Contains("Cancel(overlay)",motion);Assert.Contains("overlay.Opacity=1",motion);Assert.Contains("ResetPanel(panel)",motion);Assert.Contains("translate.X=translate.Y=0",motion);Assert.Contains("scale.ScaleX=scale.ScaleY=1",motion);
        var xaml=AppFile("ConsoleGameEditorOverlay.xaml");foreach(var panel in new[]{"EditorPanel","KeyboardPanel","MediaPanel","DiscardPanel"})Assert.Contains($"x:Name=\"{panel}\"",xaml);
        var window=AppFile("ConsoleShellWindow.xaml");foreach(var panel in new[]{"ConsoleUpdatePanel","ExitConsolePanel","RemoveGamePanel","ResetPreferencesPanel"})Assert.Contains($"x:Name=\"{panel}\"",window);
    }

    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}
}
