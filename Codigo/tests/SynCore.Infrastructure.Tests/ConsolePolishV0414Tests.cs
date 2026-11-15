using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsolePolishV0414Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string Read(string file)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",file));

    [Fact] public void DetailsNavigationIncludesPlayCopiesAndBack()
    {
        var view=Read("ConsoleShellView.xaml.cs");var shell=Read("ConsoleShellView.xaml");
        Assert.Contains("DetailsActionCount=>FindVisualChildren<Button>(DetailsActions).Count(value=>value.IsVisible&&value.IsEnabled)",view);
        Assert.Contains("return ClickButton(DetailsActions,navigation.Index)",view);
        foreach(var label in new[]{"Content=\"JUGAR\"","Content=\"PARTIDAS / HISTORIAL\"","Content=\"EDITAR\""})Assert.Contains(label,shell);
    }

    [Fact] public void QuickMenuMakesEveryControlVisibleAndControllerFriendly()
    {
        var xaml=Read("ConsoleShellView.xaml");var view=Read("ConsoleShellView.xaml.cs");
        foreach(var token in new[]{"QuickMenuButton","IsKeyboardFocusWithin","QuickMenuScroller","SearchCommand","ExitCommand","ShutdownCommand"})Assert.Contains(token,xaml);
        Assert.Contains("FocusQuickMenuControl",view);Assert.Contains("EnsureScraperVisible(target,QuickMenuScroller)",view);
        Assert.Contains("case Slider slider:",view);
    }

    [Fact] public void AudioHasOverlapAndGainProtection()
    {
        var audio=Read(Path.Combine("Services","ConsoleAmbientSound.cs"));
        foreach(var token in new[]{"MoveVoiceCount=5","ActionVoiceCount=2","MoveHeadroom=.16f","ActionHeadroom=.76f","sound==ConsoleUiSound.Move)return true","pool.VoiceCount"})Assert.Contains(token,audio);
    }

        private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
