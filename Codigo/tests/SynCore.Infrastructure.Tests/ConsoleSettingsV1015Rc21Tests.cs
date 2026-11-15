using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleSettingsV1015Rc21Tests
{
    [Theory]
    [InlineData("General","Display","Transición interna de entrada")]
    [InlineData("LibraryMultimedia","Cloud","Mostrar juegos ocultos")]
    [InlineData("Cloud","Accessibility","Mostrar avisos de sincronización")]
    [InlineData("SystemAbout","break;","Restablecer preferencias")]
    public void SingleOptionSectionsExposeTheirOptionWithoutAdvanced(string key,string next,string expected)
    {
        var model=AppFile("ConsoleShellViewModel.cs");var start=model.IndexOf($"case \"{key}\":",StringComparison.Ordinal);var end=next=="break;"?model.IndexOf("break;",start,StringComparison.Ordinal):model.IndexOf($"case \"{next}\":",start,StringComparison.Ordinal);var section=model[start..end];
        Assert.Contains(expected,section);Assert.DoesNotContain("Advanced();",section);Assert.DoesNotContain("if(advanced)",section);
    }

    [Fact]
    public void ResetUsesNativeSafeConsoleOverlayAndBackCancels()
    {
        var xaml=AppFile("ConsoleShellWindow.xaml");var code=AppFile("ConsoleShellWindow.xaml.cs");
        Assert.Contains("x:Name=\"ResetPreferencesOverlay\"",xaml);Assert.Contains("¿Restablecer las preferencias?",xaml);Assert.Contains("Las claves API protegidas se conservarán.",xaml);Assert.Contains("ResetPreferencesCancelButton.Focus()",code);Assert.Contains("action==ConsoleAction.Back",code);Assert.Contains("ResetPreferencesCancelButton.RaiseEvent",code);Assert.DoesNotContain("ThemedDialogWindow.Show(\"Restablecer preferencias\"",code);
    }

    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",name));
    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}
}
