using System.Globalization;
using System.Text.Json;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class UpdateExperienceV1014Tests
{
    [Fact]
    public void NoUpdateNeverQueuesTheAutomaticPopup()
    {
        var coordinator=new StartupUpdatePromptCoordinator();coordinator.Queue(UpdateCheckResult.None("Actual"));
        Assert.False(coordinator.TryTake(true,true,false,out _));
    }

    [Fact]
    public void LocalizedNotesResolveExactCultureNeutralLanguageAndEnglishFallback()
    {
        var notes=new Dictionary<string,string>{{"es-ES","España"},{"es","Español neutral"},{"en-US","US English"},{"en","English fallback"},{"pt","Português"}};
        var manifest=new UpdateManifest(1,"1.0.14","stable","GameSyncHub.exe",new string('A',64),DateTimeOffset.UtcNow,"1.0.0",LocalizedNotes:notes);
        Assert.Equal("España",PublicReleaseUpdater.SelectLocalizedNotes(null,manifest,CultureInfo.GetCultureInfo("es-ES")));
        Assert.Equal("Español neutral",PublicReleaseUpdater.SelectLocalizedNotes(null,manifest,CultureInfo.GetCultureInfo("es-MX")));
        Assert.Equal("US English",PublicReleaseUpdater.SelectLocalizedNotes(null,manifest,CultureInfo.GetCultureInfo("en-US")));
        Assert.Equal("English fallback",PublicReleaseUpdater.SelectLocalizedNotes(null,manifest,CultureInfo.GetCultureInfo("de-DE")));
        Assert.Equal("Português",PublicReleaseUpdater.SelectLocalizedNotes(null,manifest,CultureInfo.GetCultureInfo("pt-BR")));
    }

    [Fact]
    public void LegacyManifestKeepsEsEnCompatibilityAndCleanFallback()
    {
        var manifest=new UpdateManifest(1,"1.0.14","stable","GameSyncHub.exe",new string('A',64),DateTimeOffset.UtcNow,"1.0.0",NotesEn:"### Highlights\n- English legacy",NotesEs:"### Novedades\n- Español legacy");
        Assert.Equal("- Español legacy",PublicReleaseUpdater.SelectLocalizedNotes(null,manifest,CultureInfo.GetCultureInfo("es-MX")));
        Assert.Equal("- English legacy",PublicReleaseUpdater.SelectLocalizedNotes(null,manifest,CultureInfo.GetCultureInfo("fr-FR")));
    }

    [Fact]
    public void ManifestNotesDictionaryDeserializesNewCulturesWithoutUpdaterChanges()
    {
        var json="""{"schemaVersion":1,"version":"1.0.14","channel":"stable","asset":"GameSyncHub.exe","sha256":"AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA","publishedAt":"2026-08-25T00:00:00Z","minimumUpdaterVersion":"1.0.0","notes":{"de":"Deutsche Hinweise","pt-BR":"Notas brasileiras","en":"English"}}""";
        var manifest=JsonSerializer.Deserialize<UpdateManifest>(json,new JsonSerializerOptions{PropertyNameCaseInsensitive=true});
        Assert.NotNull(manifest);Assert.Equal("Deutsche Hinweise",PublicReleaseUpdater.SelectLocalizedNotes(null,manifest!,CultureInfo.GetCultureInfo("de-DE")));Assert.Equal("Notas brasileiras",PublicReleaseUpdater.SelectLocalizedNotes(null,manifest!,CultureInfo.GetCultureInfo("pt-BR")));
    }

    [Fact]
    public void DesktopUsesOneUpdaterFlowAndNoLongerExposesAutomaticCheckbox()
    {
        var root=FindCodigo();var xaml=File.ReadAllText(Path.Combine(root,"src","SynCore.App","MainWindow.xaml"));var dialog=File.ReadAllText(Path.Combine(root,"src","SynCore.App","UpdateAvailableDialog.xaml"));var window=File.ReadAllText(Path.Combine(root,"src","SynCore.App","MainWindow.xaml.cs"));var viewModel=File.ReadAllText(Path.Combine(root,"src","SynCore.App","MainViewModel.cs"));
        Assert.DoesNotContain("AutomaticUpdateChecks",xaml+viewModel);Assert.DoesNotContain("Content=\"Automático\"",xaml);Assert.Contains("Actualizar ahora",dialog);Assert.Contains("Más tarde",dialog);Assert.Contains("UpdateRequested",window);Assert.Contains("StartupUpdateDialog.UpdateRequested+=async(_,_)=>await OpenUpdateAboutAndStartAsync()",window);
    }

    [Fact]
    public void IntegratedPopupDimsLibraryHasNoCheckboxAndClosesXAsMoreLater()
    {
        var root=FindCodigo();var xaml=File.ReadAllText(Path.Combine(root,"src","SynCore.App","UpdateAvailableDialog.xaml"));var code=File.ReadAllText(Path.Combine(root,"src","SynCore.App","UpdateAvailableDialog.xaml.cs"));var main=File.ReadAllText(Path.Combine(root,"src","SynCore.App","MainWindow.xaml.cs"));
        Assert.Contains("#B8000000",xaml);Assert.Contains("CornerRadius=\"14\"",xaml);Assert.Contains("FlowDocumentScrollViewer",xaml);Assert.Contains("Click=\"Postpone_Click\"",xaml);Assert.DoesNotContain("CheckBox",xaml);Assert.DoesNotContain("No volver a avisar",xaml+code);Assert.Contains("StartupUpdateDialog.Present",main);Assert.DoesNotContain("ThemedDialogWindow.Show(\"Actualización disponible\"",main);
    }

        [Fact]
    public void ReleaseNotesRendererPreservesHeadingsAndListsWithoutRawMarkdown()
    {
        var lines=SynCore.App.UpdateAvailableDialog.ParseNotes("## Mejoras\n- Primera mejora\nTexto adicional");
        Assert.Equal(3,lines.Count);Assert.Equal(SynCore.App.UpdateAvailableDialog.NoteKind.Heading,lines[0].Kind);Assert.Equal("Mejoras",lines[0].Text);Assert.Equal(SynCore.App.UpdateAvailableDialog.NoteKind.Bullet,lines[1].Kind);Assert.Equal("Primera mejora",lines[1].Text);Assert.DoesNotContain('#',string.Concat(lines.Select(value=>value.Text)));
    }

    private static int Count(string value,string fragment){int count=0,index=0;while((index=value.IndexOf(fragment,index,StringComparison.Ordinal))>=0){count++;index+=fragment.Length;}return count;}
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}
}
