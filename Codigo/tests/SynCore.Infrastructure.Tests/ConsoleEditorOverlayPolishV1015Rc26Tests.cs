using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleEditorOverlayPolishV1015Rc26Tests
{
    private static readonly string Codigo = FindCodigo();
    private static string AppFile(string name) => File.ReadAllText(Path.Combine(Codigo, "src", "SynCore.App", name));

    [Fact]
    public void EditorKeepsStableThreeTabLayoutUsingSharedGraphiteRowsAndChrome()
    {
        var editor = AppFile("ConsoleGameEditorOverlay.xaml");
        foreach (var name in new[] { "InformationTabButton", "MultimediaTabButton", "OptionsTabButton", "CancelButton", "SaveButton" })
            Assert.Contains($"x:Name=\"{name}\"", editor);
        Assert.Contains("Style=\"{StaticResource ConsoleDialogChrome}\"", editor);
        Assert.Contains("Style=\"{StaticResource ConsoleEditorRowButton}\"", editor);
        Assert.Contains("Style=\"{StaticResource ConsoleMediaAssetCardButton}\"", editor);
        Assert.Contains("MaxWidth=\"1420\" MaxHeight=\"940\"", editor);
        Assert.DoesNotContain("ConsoleThemeBorderBrush", editor);
    }

        [Fact]
    public void ConfirmationDialogsUseOneSharedChromeWithoutLocalGlow()
    {
        var styles = AppFile("ConsoleStyles.xaml");
        var window = AppFile("ConsoleShellWindow.xaml");
        var editor = AppFile("ConsoleGameEditorOverlay.xaml");
        Assert.Contains("x:Key=\"ConsoleDialogChrome\"", styles);
        Assert.Contains("Property=\"Width\" Value=\"720\"", styles);
        Assert.Contains("Property=\"Padding\" Value=\"40\"", styles);
        foreach (var overlay in new[] { "ConsoleUpdateOverlay", "ExitConsoleOverlay", "RemoveGameOverlay", "ResetPreferencesOverlay" })
            Assert.Contains($"x:Name=\"{overlay}\"", window);
        Assert.Contains("¿Descartar los cambios?", editor);
        Assert.DoesNotContain("<Border.Effect>", window);
    }

    [Fact]
    public void SearchAndEditorKeyboardsUseSharedTenFootKeyStyles()
    {
        var styles = AppFile("ConsoleStyles.xaml");
        var shell = AppFile("ConsoleShellView.xaml");
        var editor = AppFile("ConsoleGameEditorOverlay.xaml");
        Assert.Contains("x:Key=\"ConsoleVirtualKeyButton\"", styles);
        Assert.Contains("x:Key=\"ConsoleVirtualKeyItem\"", styles);
        foreach (var action in new[] { "BORRAR", "MAYÚS", "SÍMBOLOS", "ACEPTAR", "CANCELAR" })
            Assert.Contains(action, styles);
        Assert.Contains("Style=\"{StaticResource ConsoleVirtualKeyButton}\"", shell);
        Assert.Contains("ItemContainerStyle=\"{StaticResource ConsoleVirtualKeyItem}\"", editor);
    }

    private static string FindCodigo()
    {
        var path = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(path, "SynCore.sln")))
            path = Directory.GetParent(path)?.FullName ?? throw new DirectoryNotFoundException();
        return path;
    }
}
