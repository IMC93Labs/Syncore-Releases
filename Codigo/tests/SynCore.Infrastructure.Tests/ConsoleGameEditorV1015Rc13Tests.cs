using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleGameEditorV1015Rc13Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",name));

    [Fact]
    public void ConsoleEditorHasThreeSharedDraftTabsWithOptionsSeparatedFromInformation()
    {
        var xaml=AppFile("ConsoleGameEditorOverlay.xaml");
        Assert.Contains("x:Name=\"InformationTabButton\"",xaml);Assert.Contains("x:Name=\"MultimediaTabButton\"",xaml);Assert.Contains("x:Name=\"OptionsTabButton\"",xaml);Assert.Contains("x:Name=\"OptionsScroll\"",xaml);
        var information=Between(xaml,"x:Name=\"EditorScroll\"","x:Name=\"OptionsScroll\"");Assert.DoesNotContain("x:Name=\"FavoriteButton\"",information);Assert.DoesNotContain("x:Name=\"AntiUacButton\"",information);
        var options=Between(xaml,"x:Name=\"OptionsScroll\"","x:Name=\"MultimediaScroll\"");Assert.Contains("x:Name=\"FavoriteButton\"",options);Assert.Contains("x:Name=\"AntiUacButton\"",options);
        Assert.Equal(1,Count(xaml,"x:Name=\"SaveButton\""));Assert.Equal(1,Count(xaml,"x:Name=\"CancelButton\""));
    }

    [Fact]
    public void ShoulderNavigationCyclesThreeTabsAndRemembersEachFocus()
    {
        var code=AppFile("ConsoleGameEditorOverlay.xaml.cs");
        Assert.Contains("%3",code);Assert.Contains("informationFocusIndex",code);Assert.Contains("multimediaFocusIndex",code);Assert.Contains("optionsFocusIndex",code);Assert.Contains("editorTab switch",code);
        var switcher=Between(code,"private void ShowEditorTab","private void TextField_Click");Assert.Contains("OptionsScroll.Visibility",switcher);Assert.DoesNotContain("model=new",switcher);Assert.DoesNotContain("save(",switcher,StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ConsolePreviewTracksFocusedCandidateWithoutApplyingIt()
    {
        var code=AppFile("ConsoleGameEditorOverlay.xaml.cs");
        Assert.Contains("ConsoleVisualCandidateChoice? previewCandidate",code);Assert.Contains("ListBoxItem{DataContext:ConsoleVisualCandidateChoice candidate}",code);Assert.Contains("PreviewCandidate(candidate)",code);
        var preview=Between(code,"private async void PreviewCandidate", "private void SetPreview");Assert.DoesNotContain("mediaChanges[",preview);Assert.DoesNotContain("PrepareCandidateAsync",preview);
        var confirmation=Between(code,"private async Task SelectMediaAsync","private void Automatic_Click");Assert.Contains("previewCandidate is not{} choice",confirmation);Assert.Contains("PrepareCandidateAsync",confirmation);Assert.Contains("mediaChanges[mediaType]",confirmation);
    }

    [Fact]
    public void DesktopPreviewTracksKeyboardFocusAndMouseHoverWithoutApplying()
    {
        var xaml=AppFile("VisualCandidatePickerWindow.xaml");var code=AppFile("VisualCandidatePickerWindow.xaml.cs");
        Assert.Contains("PreviewGotKeyboardFocus=\"Window_PreviewGotKeyboardFocus\"",xaml);Assert.Contains("MouseEnter=\"CandidateCard_MouseEnter\"",xaml);Assert.Contains("VisualCandidateChoice? previewCandidate",code);
        var focus=Between(code,"private void Window_PreviewGotKeyboardFocus","private void CandidateCard_MouseEnter");Assert.Contains("Preview(choice)",focus);Assert.DoesNotContain("changes[",focus);
        var hover=Between(code,"private void CandidateCard_MouseEnter","private async void CandidateList_PreviewMouseLeftButtonUp");Assert.Contains("Preview(choice)",hover);Assert.DoesNotContain("changes[",hover);
        var confirmation=Between(code,"private async Task ConfirmSelectedCandidateAsync","private void UploadLocal_Click");Assert.Contains("previewCandidate is not{} choice",confirmation);Assert.Contains("changes[selectedType]",confirmation);
    }

    private static int Count(string value,string token){var count=0;var index=0;while((index=value.IndexOf(token,index,StringComparison.Ordinal))>=0){count++;index+=token.Length;}return count;}
    private static string Between(string value,string start,string end){var first=value.IndexOf(start,StringComparison.Ordinal);var last=value.IndexOf(end,first+start.Length,StringComparison.Ordinal);Assert.True(first>=0&&last>first);return value[first..last];}
    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}
}
