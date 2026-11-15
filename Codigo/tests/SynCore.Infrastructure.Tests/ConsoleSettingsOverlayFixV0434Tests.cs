using System.Xml.Linq;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleSettingsOverlayFixV0434Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string Read(string file)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",file));

    [Fact] public void SettingsUsesAnOpaqueTopLevelModalLayer()
    {
        var document=XDocument.Load(Path.Combine(Codigo,"src","SynCore.App","ConsoleShellView.xaml"));
        XNamespace x="http://schemas.microsoft.com/winfx/2006/xaml";
        var primary=document.Descendants().Single(value=>(string?)value.Attribute(x+"Name")=="PrimaryContent");
        var backdrop=document.Descendants().Single(value=>(string?)value.Attribute(x+"Name")=="SettingsModalBackdrop");
        var settings=document.Descendants().Single(value=>(string?)value.Attribute(x+"Name")=="SettingsOverlayContent");
        Assert.Equal("{DynamicResource ConsoleVisualBackgroundBrush}",(string?)backdrop.Attribute("Background"));Assert.Equal("40",(string?)backdrop.Attribute("Panel.ZIndex"));
        Assert.Equal("{DynamicResource ConsoleVisualBackgroundBrush}",(string?)settings.Attribute("Background"));Assert.Equal("True",(string?)settings.Attribute("ClipToBounds"));
        Assert.Contains(primary.Descendants(),value=>value.Name.LocalName=="DataTrigger"&&(string?)value.Attribute("Binding")=="{Binding IsSettings}"&&value.Descendants().Any(setter=>(string?)setter.Attribute("Property")=="Panel.ZIndex"&&(string?)setter.Attribute("Value")=="50"));
    }

    [Fact] public void SettingsListIsClippedAndUsesTheSharedDarkScrollbar()
    {
        var document=XDocument.Load(Path.Combine(Codigo,"src","SynCore.App","ConsoleShellView.xaml"));XNamespace x="http://schemas.microsoft.com/winfx/2006/xaml";
        var list=document.Descendants().Single(value=>(string?)value.Attribute(x+"Name")=="SettingsOptionsList");
        Assert.Equal("True",(string?)list.Attribute("ClipToBounds"));Assert.Equal("Auto",(string?)list.Attribute("ScrollViewer.VerticalScrollBarVisibility"));Assert.Equal("Disabled",(string?)list.Attribute("ScrollViewer.HorizontalScrollBarVisibility"));
        Assert.Equal("False",(string?)list.Attribute("ScrollViewer.CanContentScroll"));Assert.Equal("Stretch",(string?)list.Attribute("HorizontalContentAlignment"));Assert.Equal("0,0,8,28",(string?)list.Attribute("Padding"));
        Assert.Contains(list.Descendants(),value=>value.Name.LocalName=="Style"&&(string?)value.Attribute("TargetType")=="ScrollBar"&&(string?)value.Attribute("BasedOn")=="{StaticResource ConsoleScrollBar}");
        Assert.DoesNotContain(list.Descendants(),value=>(string?)value.Attribute("Width")=="1130");
    }

    [Fact] public void SettingsOwnsInputAndBackRestoresThePreviousFocus()
    {
        var code=Read("ConsoleShellWindow.xaml.cs");
        var settingsGate=code.IndexOf("if(viewModel.IsSettings){HandleSecondaryAction(action,false);return;}",StringComparison.Ordinal);
        var libraryActions=code.IndexOf("if(action==ConsoleAction.Copies)",StringComparison.Ordinal);
        Assert.True(settingsGate>=0&&settingsGate<libraryActions);Assert.Contains("var wasSettings=viewModel.IsSettings",code);Assert.Contains("restoreSettingsFocus=wasSettings",code);
        Assert.Contains("settingsReturnFocus=viewModel.FocusedConsoleElement",code);Assert.Contains("viewModel.SetFocus(settingsReturnFocus);ShellView.ApplyFocus(viewModel)",code);
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
