using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class GameEditorV1015Rc16Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",name));

        [Fact]
    public void KeyboardTabSwitchingIsScopedToTheTabBar()
    {
        var desktop=AppFile("GameEditorWindow.xaml.cs");var console=AppFile("ConsoleGameEditorOverlay.xaml.cs");var shell=AppFile("ConsoleShellWindow.xaml.cs");
        Assert.Contains("if(IsTabButton(focused))",desktop);Assert.Contains("if(IsTabButton(Keyboard.FocusedElement))",console);Assert.Contains("e.Key==Key.Down",desktop);Assert.Contains("e.Key==Key.Down",console);Assert.Contains("ActiveTabButton().Focus()",desktop);Assert.Contains("ActiveTabButton().Focus()",console);
        Assert.Contains("if(editorAction!=ConsoleAction.None)",shell);Assert.DoesNotContain("e.Handled=true;return;}\n        if(isRemoveGameOverlayOpen)",shell);
    }

    [Fact]
    public void ContentNavigationKeepsMultimediaHorizontalAndReturnsUpToTheActiveTab()
    {
        var desktop=AppFile("GameEditorWindow.xaml.cs");var console=AppFile("ConsoleGameEditorOverlay.xaml.cs");
        Assert.Contains("MediaTabButtons()",desktop);Assert.Contains("MediaButtons()",console);Assert.Contains("e.Key==Key.Up&&ReferenceEquals(focused,FirstTabControl())",desktop);Assert.Contains("e.Key==Key.Up&&Keyboard.FocusedElement is Button first",console);
        Assert.Contains("informationFocusIndex",console);Assert.Contains("multimediaFocusIndex",console);Assert.Contains("optionsFocusIndex",console);Assert.Contains("tabFocus",desktop);
    }

    [Fact]
    public void ConsoleModalIsViewportSafeAndOnlyItsContentScrolls()
    {
        var xaml=AppFile("ConsoleGameEditorOverlay.xaml");
        Assert.Contains("x:Name=\"EditorPanel\" MaxWidth=\"1420\" MaxHeight=\"940\" Width=\"Auto\" Margin=\"44\" HorizontalAlignment=\"Stretch\" VerticalAlignment=\"Stretch\"",xaml);Assert.DoesNotContain("Width=\"1240\"",xaml);Assert.Contains("Style=\"{StaticResource ConsoleDialogChrome}\"",xaml);
        Assert.Contains("x:Name=\"EditorScroll\" Grid.Row=\"1\" VerticalScrollBarVisibility=\"Auto\"",xaml);Assert.Contains("x:Name=\"MultimediaScroll\" Grid.Row=\"1\"",xaml);Assert.Contains("x:Name=\"OptionsScroll\" Grid.Row=\"1\"",xaml);Assert.Contains("<Grid Grid.Row=\"2\" Margin=\"0,18,0,0\"",xaml);
    }

    [Fact]
    public void InputHelpMatchesTheLastInputContract()
    {
        var desktop=AppFile("GameEditorWindow.xaml");var console=AppFile("ConsoleGameEditorOverlay.xaml.cs");var shell=AppFile("ConsoleShellWindow.xaml.cs");
        Assert.Contains("←  → / Tab · Pestaña   ↓ · Entrar",desktop);Assert.Contains("←  → / Tab · Pestaña   ↓ · Entrar",console);Assert.Contains("LB  RB · Cambiar pestaña",console);Assert.Contains("NotifyKeyboardInput",shell);Assert.Contains("NotifyGamepadInput",shell);
    }

    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}
}
