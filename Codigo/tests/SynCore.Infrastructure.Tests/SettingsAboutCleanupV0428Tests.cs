using System.Xml.Linq;
using SynCore.App;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SettingsAboutCleanupV0428Tests
{
    private static readonly string Codigo=FindCodigo();
    private static readonly string AppRoot=Path.Combine(Codigo,"src","SynCore.App");
    private static readonly XNamespace X="http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void SettingsKeepsOnlyEndUserDriveActionsAndCompactContent()
    {
        var document=XDocument.Load(Path.Combine(AppRoot,"MainWindow.xaml"));
        var settings=Named(document,"SettingsRoot");
        var text=string.Join("|",settings.DescendantsAndSelf().SelectMany(value=>value.Attributes()).Select(value=>value.Value));
        Assert.DoesNotContain("Mostrar opciones avanzadas",text);
        Assert.DoesNotContain("Diagnóstico",text);
        Assert.DoesNotContain("Google Drive avanzado",text);
        Assert.DoesNotContain("Importar OAuth",text);
        Assert.DoesNotContain("Revocar acceso",text);
        foreach(var expected in new[]{"Inicio y segundo plano","Al iniciar un juego","Google Drive","Desconectar","Abrir carpeta"})Assert.Contains(expected,text);
        Assert.NotNull(Named(settings,"SettingsContentScroll"));
    }

        [Fact]
    public void DriveOverflowUsesTheExistingDarkMenuAndOnlyTwoConnectedActions()
    {
        var document=XDocument.Load(Path.Combine(AppRoot,"MainWindow.xaml"));
        var button=Named(document,"GoogleDriveMoreButton");
        Assert.Equal("...",button.Attribute("Content")?.Value);
        var menu=Assert.Single(button.Descendants(),value=>value.Name.LocalName=="ContextMenu");
        var items=menu.Elements().Where(value=>value.Name.LocalName=="MenuItem").ToArray();
        Assert.Equal(new[]{"Probar conexión","Revisión de datos remotos"},items.Select(value=>value.Attribute("Header")?.Value));
        Assert.Equal(new[]{"TestGoogleDrive_Click","ReviewRemoteData_Click"},items.Select(value=>value.Attribute("Click")?.Value));
        Assert.All(items,value=>Assert.Contains("IsGoogleDriveConnected",value.Attribute("IsEnabled")?.Value));
        Assert.DoesNotContain("ImportGoogleOAuth_Click",document.Descendants().Attributes("Click").Select(value=>value.Value));
        Assert.DoesNotContain("RevokeGoogleDrive_Click",document.Descendants().Attributes("Click").Select(value=>value.Value));
        var controls=File.ReadAllText(Path.Combine(AppRoot,"Themes","Controls.xaml"));
        Assert.Contains("Style TargetType=\"ContextMenu\"",controls);
        Assert.Contains("Style TargetType=\"MenuItem\"",controls);
        Assert.DoesNotContain("Background=\"White\"",controls,StringComparison.OrdinalIgnoreCase);
    }

    private static XElement Named(XContainer container,string name)=>container.Descendants().Single(value=>value.Attribute(X+"Name")?.Value==name);
    private static string FindCodigo(){var current=new DirectoryInfo(AppContext.BaseDirectory);while(current is not null){if(File.Exists(Path.Combine(current.FullName,"SynCore.sln")))return current.FullName;current=current.Parent;}throw new DirectoryNotFoundException("Codigo no encontrado");}
}
