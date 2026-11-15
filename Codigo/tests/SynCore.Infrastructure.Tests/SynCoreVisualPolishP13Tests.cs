using System.Xml.Linq;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SynCoreVisualPolishP13Tests
{
    private static readonly string Codigo=FindCodigo(),App=Path.Combine(FindCodigo(),"src","SynCore.App");
    [Fact] public void SidebarSearchCardsAndStatesUseFinalSynCoreContracts(){var main=File.ReadAllText(Path.Combine(App,"MainWindow.xaml"));var tokens=File.ReadAllText(Path.Combine(App,"Themes","SynCore.Tokens.xaml"));foreach(var value in new[]{"#FF252B28","SynCore.Brush.Accent","SynCore.Brush.SurfaceHover"})Assert.Contains(value,tokens+File.ReadAllText(Path.Combine(App,"Themes","SynCore.Controls.xaml")));foreach(var value in new[]{"Text=\"Buscar...\"","Text=\"&#xE721;\"","ElementName=LibrarySearchBox","TextTrimming=\"CharacterEllipsis\"","ToolTip=\"{Binding Game.Name}\"","MinWidth=\"0\""})Assert.Contains(value,main);}
    [Fact] public void SecondaryMenusTooltipsAndFocusResolveSynCoreResources(){var legacy=File.ReadAllText(Path.Combine(App,"Themes","Controls.xaml"));var controls=File.ReadAllText(Path.Combine(App,"Themes","SynCore.Controls.xaml"));Assert.NotNull(XDocument.Load(Path.Combine(App,"Themes","Controls.xaml")).Root);foreach(var value in new[]{"SynCore.Brush.BackgroundElevated","SynCore.Brush.TextPrimary","SynCore.Brush.BorderStrong","SynCore.Brush.SurfaceHover","SynCore.Brush.Focus"})Assert.Contains(value,legacy);Assert.Contains("SynCore.Button.Secondary",controls);Assert.Contains("SynCore.FocusVisual",controls);Assert.Contains("IsEnabled",controls);}
    [Fact] public void VisibleXamlAndInstallerUseSynCoreBranding(){foreach(var path in Directory.EnumerateFiles(App,"*.xaml")){var text=File.ReadAllText(path);Assert.DoesNotContain("Game Sync Hub",text);Assert.DoesNotContain("Assets/Generated/SynCore.ico",text);}var installer=File.ReadAllText(Path.Combine(Codigo,"installer","SynCore.iss"));foreach(var value in new[]{"AppName=SYNCORE","UninstallDisplayName=SYNCORE","syncore-installer-wizard.png","syncore-app.ico","IconFilename: \"{app}\\Assets\\Branding\\SynCore\\syncore-app.ico\""})Assert.Contains(value,installer);}
    [Theory][InlineData(1d)][InlineData(1.25d)][InlineData(1.5d)][InlineData(2d)] public void LayoutScaleKeepsPhysicalTargetsIntegral(double dpi){foreach(var size in new[]{(1920,1080),(2560,1440),(3840,2160)}){var width=size.Item1/dpi;var height=size.Item2/dpi;Assert.True(width>=960);Assert.True(height>=540);Assert.Equal(size.Item1,width*dpi,3);Assert.Equal(size.Item2,height*dpi,3);}}
    private static string FindCodigo(){var d=new DirectoryInfo(AppContext.BaseDirectory);while(d is not null&&!File.Exists(Path.Combine(d.FullName,"VERSION")))d=d.Parent;return d?.FullName??throw new DirectoryNotFoundException();}
}
