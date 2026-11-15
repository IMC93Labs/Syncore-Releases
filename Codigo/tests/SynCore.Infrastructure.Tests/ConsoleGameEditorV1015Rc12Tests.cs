using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleGameEditorV1015Rc12Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",name));

    [Fact]
    public void ConsoleEditorSeparatesInformationAndMultimediaWithoutDuplicatingCommitControls()
    {
        var xaml=AppFile("ConsoleGameEditorOverlay.xaml");
        Assert.Contains("x:Name=\"InformationTabButton\"",xaml);Assert.Contains("x:Name=\"MultimediaTabButton\"",xaml);Assert.Contains("x:Name=\"MultimediaScroll\"",xaml);
        Assert.Equal(1,Count(xaml,"x:Name=\"CancelButton\""));Assert.Equal(1,Count(xaml,"x:Name=\"SaveButton\""));Assert.Equal(1,Count(xaml,"x:Name=\"CoverButton\""));
        Assert.True(xaml.IndexOf("x:Name=\"MultimediaScroll\"",StringComparison.Ordinal)<xaml.IndexOf("x:Name=\"CancelButton\"",StringComparison.Ordinal));
    }

    [Fact]
    public void ShoulderTabsRememberIndependentFocusAndShareTheSameDraft()
    {
        var code=AppFile("ConsoleGameEditorOverlay.xaml.cs");
        Assert.Contains("ConsoleAction.NextPage or ConsoleAction.PreviousPage",code);Assert.Contains("informationFocusIndex",code);Assert.Contains("multimediaFocusIndex",code);Assert.Contains("CurrentFocusIndex",code);Assert.Contains("Editor_GotKeyboardFocus",code);
        var tabBody=Between(code,"private void ShowEditorTab","private void TextField_Click");Assert.DoesNotContain("save(",tabBody,StringComparison.OrdinalIgnoreCase);Assert.DoesNotContain("model=new",tabBody,StringComparison.OrdinalIgnoreCase);
        Assert.Contains("private Button[] RootButtons()=>editorTab switch",code);
    }

    [Fact]
    public void BothPickersKeepAppliedAssetMarkedWhileFocusOnlyPreviews()
    {
        var consoleXaml=AppFile("ConsoleGameEditorOverlay.xaml");var desktopXaml=AppFile("VisualCandidatePickerWindow.xaml");var desktop=AppFile("VisualCandidatePickerWindow.xaml.cs");
        Assert.Contains("✓ EN USO",consoleXaml);Assert.Contains("Binding IsCurrent",consoleXaml);Assert.Contains("✓ EN USO",desktopXaml);Assert.Contains("Binding IsCurrent",desktopXaml);
        Assert.Contains("MouseEnter=\"CandidateCard_MouseEnter\"",desktopXaml);Assert.Contains("CandidateCard_MouseEnter",desktop);
        var selection=Between(desktop,"private void CandidateList_SelectionChanged","private void Window_PreviewGotKeyboardFocus");Assert.Contains("Preview(choice)",selection);Assert.DoesNotContain("PrepareCandidateAsync",selection);
    }

    [Fact]
    public void ConfirmationRefreshesTheAppliedMarkerButPreviewDoesNotCommit()
    {
        var desktop=AppFile("VisualCandidatePickerWindow.xaml.cs");var confirmation=Between(desktop,"private async Task ConfirmSelectedCandidateAsync","private void UploadLocal_Click");
        Assert.Contains("PrepareCandidateAsync",confirmation);Assert.Contains("changes[selectedType]",confirmation);Assert.Contains("LoadType()",confirmation);
        var console=AppFile("ConsoleGameEditorOverlay.xaml.cs");var preview=Between(console,"private void MediaCandidates_SelectionChanged","private async Task SelectMediaAsync");Assert.DoesNotContain("mediaChanges[",preview);Assert.DoesNotContain("PrepareCandidateAsync",preview);
    }

    private static int Count(string value,string token){var count=0;var index=0;while((index=value.IndexOf(token,index,StringComparison.Ordinal))>=0){count++;index+=token.Length;}return count;}
    private static string Between(string value,string start,string end){var first=value.IndexOf(start,StringComparison.Ordinal);var last=value.IndexOf(end,first+start.Length,StringComparison.Ordinal);Assert.True(first>=0&&last>first);return value[first..last];}
    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}
}
