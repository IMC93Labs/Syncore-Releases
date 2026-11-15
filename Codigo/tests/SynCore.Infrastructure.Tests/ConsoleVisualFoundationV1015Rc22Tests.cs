using System.Windows;
using System.Windows.Media;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleVisualFoundationV1015Rc22Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",name));

    [Fact]
    public void SemanticTokensCoverColorSpacingTypeControlAndMotionScales()
    {
        var tokens=AppFile("ConsoleVisualTokens.xaml");
        foreach(var key in new[]{"SurfaceBrush","SurfaceStrongBrush","OverlayBrush","MutedBrush","FocusBrush","ActiveBrush","SelectedBrush","CurrentBrush","DangerBrush"})Assert.Contains($"ConsoleVisual{key}",tokens);
        foreach(var value in new[]{8,12,16,24,32})Assert.Contains($"ConsoleSpacing{value}",tokens);
        foreach(var key in new[]{"ConsoleRadiusSmall","ConsoleRadiusMedium","ConsoleRadiusLarge","ConsoleRadiusModal","ConsoleRadiusPill","ConsoleBorderThin","ConsoleBorderActive","ConsoleBorderFocus","ConsoleFontHeroTitle","ConsoleFontTitle","ConsoleFontSection","ConsoleFontBody","ConsoleFontMetadata","ConsoleFontHelp","ConsoleControlCompactHeight","ConsoleControlHeight"})Assert.Contains($"x:Key=\"{key}\"",tokens);
        foreach(var duration in new[]{"0:0:0.12","0:0:0.18","0:0:0.25"})Assert.Contains(duration,tokens);
        var app=AppFile("App.xaml");Assert.True(app.IndexOf("ConsoleVisualTokens.xaml",StringComparison.Ordinal)<app.IndexOf("ConsoleStyles.xaml",StringComparison.Ordinal));
    }

    [Fact]
    public void ThemesProduceDistinctSemanticStates()
    {
        var resources=new ResourceDictionary();ConsoleThemeService.Apply(resources,"Predeterminado");
        var focus=Brush(resources,"ConsoleVisualFocusBrush");var active=Brush(resources,"ConsoleVisualActiveBrush");var selected=Brush(resources,"ConsoleVisualSelectedBrush");var current=Brush(resources,"ConsoleVisualCurrentBrush");var danger=Brush(resources,"ConsoleVisualDangerBrush");
        Assert.Equal(255,focus.A);Assert.Equal(96,active.A);Assert.Equal(52,selected.A);Assert.Equal(ConsoleThemeService.Get("Predeterminado").Success,current);Assert.Equal(ConsoleThemeService.Get("Predeterminado").Error,danger);
        Assert.Equal(5,new[]{focus,active,selected,current,danger}.Distinct().Count());
    }

    [Fact]
    public void SharedConsoleStylesOwnSemanticChromeWithoutEditorTemplateCopies()
    {
        var styles=AppFile("ConsoleStyles.xaml");var editor=AppFile("ConsoleGameEditorOverlay.xaml");var window=AppFile("ConsoleShellWindow.xaml");var command=AppFile("ConsoleCommandBar.xaml");
        foreach(var key in new[]{"ConsoleDangerButton","ConsoleActiveTabButton","ConsoleCandidateListItem","ConsoleScrollBar","ConsoleInputHelpText","ConsoleCurrentBadgeText","ConsoleDialogChrome","ConsoleDialogTitle","ConsoleDialogBody","ConsoleDialogFooter"})Assert.Contains($"x:Key=\"{key}\"",styles);
        Assert.Contains("BasedOn=\"{StaticResource ConsoleEditorSecondaryButton}\"",editor);Assert.DoesNotContain("x:Key=\"ConsoleEditorScrollBar\"",editor);Assert.DoesNotContain("ControlTemplate TargetType=\"Button\"",editor);
        Assert.Contains("ConsoleVisualSelectedBrush",styles);Assert.Contains("ConsoleVisualFocusBrush",styles);Assert.Contains("ConsoleVisualCurrentBrush",styles);Assert.Contains("ConsoleVisualDangerBrush",styles);
        Assert.Contains("Style=\"{StaticResource ConsoleCurrentBadgeText}\"",editor);Assert.Contains("Style=\"{StaticResource ConsoleDangerButton}\"",window);Assert.Contains("BasedOn=\"{StaticResource ConsoleInputHelpText}\"",command);
    }

    [Fact]
    public void ConsoleHelpAndTransferStatusNoLongerUseMicrotext()
    {
        var command=AppFile("ConsoleCommandBar.xaml");var window=AppFile("ConsoleShellWindow.xaml");
        Assert.DoesNotContain("x:Key=\"LegendText\" TargetType=\"TextBlock\"><Setter Property=\"FontSize\" Value=\"10\"",command);
        Assert.DoesNotContain("Menú · Ocultar durante esta sesión\" Foreground=\"#7892A5\" FontSize=\"10\"",window);
        Assert.Contains("ConsoleFontMetadata",window);Assert.Contains("ConsoleInputHelpText",window);
    }

    private static Color Brush(ResourceDictionary resources,string key)=>Assert.IsType<SolidColorBrush>(resources[key]).Color;
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
