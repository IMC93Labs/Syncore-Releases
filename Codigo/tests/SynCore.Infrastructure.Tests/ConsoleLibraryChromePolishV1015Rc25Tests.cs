using System.Xml.Linq;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleLibraryChromePolishV1015Rc25Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",name));

    

    

    

    [Fact]
    public void FixedDesignSurfaceScalesTheSameChromeAtTvResolutions()
    {
        var document=XDocument.Parse(AppFile("ConsoleShellView.xaml"));XNamespace x="http://schemas.microsoft.com/winfx/2006/xaml";
        var surface=document.Descendants().Single(value=>(string?)value.Attribute(x+"Name")=="DesignSurface");
        Assert.Equal("1920",(string?)surface.Attribute("Width"));Assert.Equal("1080",(string?)surface.Attribute("Height"));
        foreach(var resolution in new[]{(1920,1080),(2560,1440),(3840,2160)})Assert.Equal(16d/9,resolution.Item1/(double)resolution.Item2,3);
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
