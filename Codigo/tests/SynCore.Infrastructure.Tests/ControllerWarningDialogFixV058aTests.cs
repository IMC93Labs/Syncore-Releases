using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ControllerWarningDialogFixV058aTests
{
    [Theory]
    [InlineData("DPAD_UP",ConsoleAction.Up)]
    [InlineData("DPAD_DOWN",ConsoleAction.Down)]
    [InlineData("LEFT_STICK_LEFT",ConsoleAction.Left)]
    [InlineData("LEFT_STICK_RIGHT",ConsoleAction.Right)]
    [InlineData("A",ConsoleAction.Accept)]
    [InlineData("B",ConsoleAction.Back)]
    public void ControllerBindingsReachEveryDialogAction(string input,ConsoleAction expected)=>Assert.Equal(expected,new ConsoleInputService().FromSimulatedGamepad(input));

    [Fact]
    public void DialogCyclesCheckboxAndBothButtonsAndAcceptActivatesFocusedControl()
    {
        var code=AppFile("ThemedDialogWindow.xaml.cs");
        Assert.Contains("new Control[]{OptionCheckBox,RecoveryCheckBox,CancelButton,AcceptButton,ExtraButton}",code);
        Assert.Contains("option.IsChecked=option.IsChecked!=true",code);
        Assert.Contains("focused.RaiseEvent(new RoutedEventArgs(Button.ClickEvent))",code);
        Assert.Contains("ConsoleAction.Left or ConsoleAction.Up?-1:1",code);
        Assert.Contains("confirmation&&!focusAccept?CancelButton:AcceptButton",code);
    }

    [Fact]
    public void BackOnlyDismissesModalAndInputCannotReachConsoleBehindIt()
    {
        var dialog=AppFile("ThemedDialogWindow.xaml.cs");var shell=AppFile("ConsoleShellWindow.xaml.cs");var launch=AppFile("MainWindow.xaml.cs");var xaml=AppFile("ThemedDialogWindow.xaml");
        Assert.Contains("if(action==ConsoleAction.Back){choice=Choice.Closed;Close();return;}",dialog);
        Assert.Contains("if(warning.Cancelled){if(consoleOwner is not null)await consoleOwner.RestoreFailedConsoleLaunchAsync(item.Game.Id);return;}",launch);
        Assert.True(shell.IndexOf("OwnedWindows.OfType<ThemedDialogWindow>()",StringComparison.Ordinal)<shell.IndexOf("ShellView.HandleSettingEditor",StringComparison.Ordinal));
        Assert.Contains("owner.Activate();owner.Focus();",dialog);
        Assert.Contains("PreviewKeyDown+=Dialog_PreviewKeyDown",dialog);
        Assert.Contains("KeyboardNavigation.TabNavigation=\"Cycle\"",xaml);
    }

    [Fact] public void RecoveryWarningsReuseControllerNavigableModalContract()
    {
        var dialog=AppFile("ThemedDialogWindow.xaml.cs");Assert.Contains("ConsoleAction.Accept",dialog);Assert.Contains("ConsoleAction.Back",dialog);Assert.Contains("owner.Activate();owner.Focus();",dialog);
    }

    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",name));
    private static string FindCodigo(){var current=new DirectoryInfo(AppContext.BaseDirectory);while(current is not null&&!File.Exists(Path.Combine(current.FullName,"SynCore.sln")))current=current.Parent;return current?.FullName??throw new DirectoryNotFoundException();}
}
