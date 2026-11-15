using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class GameEditorV1015Rc15Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",name));

    [Fact]
    public void DesktopEditorDoesNotDependOnTheContentOnlyGlobalTabControlTemplate()
    {
        var theme=AppFile(Path.Combine("Themes","Controls.xaml"));var xaml=AppFile("GameEditorWindow.xaml");var code=AppFile("GameEditorWindow.xaml.cs");
        Assert.Contains("TargetType=\"TabControl\"",theme);Assert.Contains("ContentSource=\"SelectedContent\"",theme);Assert.DoesNotContain("<TabControl",xaml);Assert.DoesNotContain("<TabItem",xaml);
        Assert.Contains("x:Name=\"EditorTabHost\"",xaml);Assert.Contains("x:Name=\"InformationTabContent\"",xaml);Assert.Contains("x:Name=\"MultimediaTabContent\"",xaml);Assert.Contains("x:Name=\"OptionsTabContent\"",xaml);Assert.Contains("ShowEditorTab(0)",code);
    }

    [Fact]
    public void DesktopEditorRetainsAllThreeSectionsAndOneSharedFooter()
    {
        var xaml=AppFile("GameEditorWindow.xaml");
        foreach(var value in new[]{"Nombre *","Launcher","Ejecutable detectado","URI / protocolo","Argumentos","Descripción","Desarrollador","Editor","Portada","Fondo","Logo","Icono","Favorito","Instalado en este equipo","Forzar Anti-UAC si Windows no lo detecta"})Assert.Contains($"Text=\"{value}\"",xaml.Replace("Content=","Text="));
        Assert.Contains("SearchNewImages_Click",xaml);Assert.Contains("RestoreAutomaticAsset_Click",xaml);Assert.Equal(1,Count(xaml,"Content=\"Cancelar\""));Assert.Equal(1,Count(xaml,"Content=\"Guardar\""));
    }

    [Fact]
    public void ConsoleAndDesktopEditorsKeepAStableExteriorAcrossTabs()
    {
        var desktop=AppFile("GameEditorWindow.xaml");var console=AppFile("ConsoleGameEditorOverlay.xaml");
        Assert.Contains("Width=\"880\" Height=\"804\"",desktop);Assert.DoesNotContain("SizeToContent",desktop);Assert.Contains("x:Name=\"EditorTabHost\" Grid.Row=\"1\"",desktop);
        Assert.Contains("x:Name=\"EditorPanel\"",console);Assert.Contains("MaxWidth=\"1420\" MaxHeight=\"940\" Width=\"Auto\"",console);Assert.Contains("HorizontalAlignment=\"Stretch\" VerticalAlignment=\"Stretch\"",console);Assert.Equal(1,Count(desktop,"Content=\"Cancelar\""));Assert.Equal(1,Count(console,"Content=\"Cancelar\""));
    }

    [Fact]
    public void TabNavigationTracksTheActualInputAndPreservesFocusPerTab()
    {
        var desktop=AppFile("GameEditorWindow.xaml.cs");var console=AppFile("ConsoleGameEditorOverlay.xaml.cs");var shell=AppFile("ConsoleShellWindow.xaml.cs");
        Assert.Contains("Key.Right or Key.Tab",desktop);Assert.Contains("Key.Left",desktop);Assert.Contains("ModifierKeys.Shift",desktop);Assert.Contains("tabFocus",desktop);Assert.Contains("TabContent_GotKeyboardFocus",desktop);
        Assert.Contains("ConsoleAction.NextPage",console);Assert.Contains("ConsoleAction.PreviousPage",console);Assert.Contains("Key.Right or Key.Tab",console);Assert.Contains("!IsKeyboardOpen&&!IsMediaOpen&&!IsDiscardOpen",console);Assert.Contains("LB  RB · Cambiar pestaña",console);Assert.Contains("←  → / Tab · Pestaña   ↓ · Entrar",console);
        Assert.Contains("NotifyGamepadInput",shell);Assert.Contains("NotifyKeyboardInput",shell);Assert.Contains("informationFocusIndex",console);Assert.Contains("multimediaFocusIndex",console);Assert.Contains("optionsFocusIndex",console);
    }

    private static int Count(string value,string token){var count=0;var index=0;while((index=value.IndexOf(token,index,StringComparison.Ordinal))>=0){count++;index+=token.Length;}return count;}
    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}
}
