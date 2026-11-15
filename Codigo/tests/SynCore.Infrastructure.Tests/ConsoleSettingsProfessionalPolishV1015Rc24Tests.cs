using System.Xml.Linq;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleSettingsProfessionalPolishV1015Rc24Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",name));

        [Fact]
    public void SettingsUsesCompactGraphiteTabsAndGroupedRows()
    {
        var shell=AppFile("ConsoleShellView.xaml");var styles=AppFile("ConsoleStyles.xaml");
        Assert.Contains("Text=\"AJUSTES\"",shell);Assert.Contains("Personaliza tu experiencia de SYNCORE.",shell);
        Assert.Contains("ItemContainerStyle=\"{StaticResource ConsoleSettingsCategoryTab}\"",shell);
        Assert.Contains("ItemContainerStyle=\"{StaticResource ConsoleSettingsRow}\"",shell);
        Assert.Contains("x:Key=\"ConsoleSettingsCategoryTab\"",styles);Assert.Contains("x:Key=\"ConsoleSettingsRow\"",styles);
        foreach(var token in new[]{"ConsoleVisualSurfaceBrush","ConsoleVisualSurfaceStrongBrush","ConsoleVisualBorderBrush","ConsoleVisualFocusBrush","ConsoleVisualActiveBrush","ConsoleVisualSelectedBrush"})Assert.Contains(token,shell+styles);
    }

    [Fact]
    public void ContextPanelTracksTheFocusedSettingWithoutNewBusinessLogic()
    {
        var shell=AppFile("ConsoleShellView.xaml");
        Assert.Contains("SelectedItem.Label,ElementName=SettingsOptionsList",shell);
        Assert.Contains("SelectedItem.Help,ElementName=SettingsOptionsList",shell);
        Assert.Contains("Las flechas recorren opciones y categorías sin cambiar valores",shell);
    }

    [Fact]
    public void SettingsRemainInsideTheFixed1080pSurfaceWithOneContentScroll()
    {
        var document=XDocument.Parse(AppFile("ConsoleShellView.xaml"));XNamespace x="http://schemas.microsoft.com/winfx/2006/xaml";
        var surface=document.Descendants().Single(value=>(string?)value.Attribute(x+"Name")=="DesignSurface");
        var settings=document.Descendants().Single(value=>(string?)value.Attribute(x+"Name")=="SettingsOverlayContent");
        var options=document.Descendants().Single(value=>(string?)value.Attribute(x+"Name")=="SettingsOptionsList");
        Assert.Equal("1920",(string?)surface.Attribute("Width"));Assert.Equal("1080",(string?)surface.Attribute("Height"));
        Assert.Equal("True",(string?)settings.Attribute("ClipToBounds"));Assert.Equal("Auto",(string?)options.Attribute("ScrollViewer.VerticalScrollBarVisibility"));Assert.Equal("Disabled",(string?)options.Attribute("ScrollViewer.HorizontalScrollBarVisibility"));
    }

    private static int Count(string value,string token){var count=0;for(var index=0;(index=value.IndexOf(token,index,StringComparison.Ordinal))>=0;index+=token.Length)count++;return count;}
    private static string Slice(string value,string start,string end){var from=value.IndexOf(start,StringComparison.Ordinal);var to=value.IndexOf(end,from,StringComparison.Ordinal);Assert.True(from>=0&&to>from);return value[from..to];}
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
