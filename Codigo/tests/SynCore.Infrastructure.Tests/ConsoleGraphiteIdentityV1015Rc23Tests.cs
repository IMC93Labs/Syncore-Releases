using System.Windows;
using System.Windows.Media;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleGraphiteIdentityV1015Rc23Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",name));

    [Fact]
    public void DefaultThemeUsesTheGraphitePalette()
    {
        var palette=ConsoleThemeService.Get(ConsoleThemeService.DefaultTheme);
        Assert.Equal(Color("#0B0D0E"),palette.Background);
        Assert.Equal(Color("#131617"),palette.Surface);
        Assert.Equal(Color("#333A37"),palette.Border);
        Assert.Equal(Color("#B7F52A"),palette.Accent);
        Assert.Equal(Color("#F3F5F2"),palette.Text);
        Assert.Equal(Color("#989F9B"),palette.Muted);
        Assert.Equal(Color("#75BD78"),palette.Success);
        Assert.Equal(Color("#D9AE55"),palette.Warning);
        Assert.Equal(Color("#D96A63"),palette.Error);
    }

    [Fact]
    public void SemanticGraphiteStatesRemainDistinctAndAccessible()
    {
        var resources=new ResourceDictionary();
        ConsoleThemeService.Apply(resources,ConsoleThemeService.DefaultTheme);
        var focus=Brush(resources,"ConsoleVisualFocusBrush");
        var active=Brush(resources,"ConsoleVisualActiveBrush");
        var selected=Brush(resources,"ConsoleVisualSelectedBrush");
        var current=Brush(resources,"ConsoleVisualCurrentBrush");
        var danger=Brush(resources,"ConsoleVisualDangerBrush");
        Assert.Equal(Color("#B7F52A"),focus);
        Assert.Equal(96,active.A);
        Assert.Equal(52,selected.A);
        Assert.Equal(5,new[]{focus,active,selected,current,danger}.Distinct().Count());
    }

    [Fact]
    public void ConsoleSurfacesDoNotRetainLegacyNeonChrome()
    {
        var files=new[]{"ConsoleStyles.xaml","ConsoleShellView.xaml","ConsoleShellWindow.xaml","ConsoleGameEditorOverlay.xaml","ConsoleGameCard.xaml","ConsoleGameDetails.xaml","ConsoleCommandBar.xaml","VisualCandidatePickerWindow.xaml"};
        var text=string.Join('\n',files.Select(AppFile));
        foreach(var legacy in new[]{"#73E1FF","#C7F5FF","#82E8FF","#9DDFF0","#8FDFF1","#91EBD2","#BFEAF5","#7600D9FF","BrandCyanBrush","ConsoleThemeAccentBrush"})Assert.DoesNotContain(legacy,text,StringComparison.OrdinalIgnoreCase);
        foreach(var token in new[]{"ConsoleVisualBackgroundBrush","ConsoleVisualSurfaceBrush","ConsoleVisualSurfaceStrongBrush","ConsoleVisualBorderBrush","ConsoleVisualTextPrimaryBrush","ConsoleVisualTextSecondaryBrush","ConsoleVisualFocusBrush","ConsoleVisualActiveBrush","ConsoleVisualSelectedBrush","ConsoleVisualCurrentBrush","ConsoleVisualDangerBrush"})Assert.Contains(token,text);
    }

    [Fact]
    public void FocusUsesContainedContrastInsteadOfNeonGlow()
    {
        var styles=AppFile("ConsoleStyles.xaml");
        Assert.Contains("ConsoleVisualFocusBrush",styles);
        Assert.Contains("ConsoleBorderFocus",styles);
        Assert.DoesNotContain("BlurRadius=\"24\"",styles);
        Assert.DoesNotContain("BlurRadius=\"26\"",styles);
        Assert.DoesNotContain("Opacity=\".85\"",styles);
    }

    private static Color Brush(ResourceDictionary resources,string key)=>Assert.IsType<SolidColorBrush>(resources[key]).Color;
    private static Color Color(string value)=>(Color)ColorConverter.ConvertFromString(value);
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
