using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleInputLayoutV0413Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string Read(string file)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",file));

    [Fact] public void OverlaysOwnKeyboardAndControllerRouting()
    {
        var window=Read("ConsoleShellWindow.xaml.cs");var view=Read("ConsoleShellView.xaml.cs");
        var quick=window.IndexOf("if(viewModel.IsQuickMenu)",StringComparison.Ordinal);
        var library=window.IndexOf("if(viewModel.IsLibrary)",StringComparison.Ordinal);
        Assert.True(quick>=0&&quick<library);
        Assert.Contains("viewModel.Back();viewModel.SetFocus(FocusedConsoleElement.ActionMore)",window);
        Assert.Contains("GameActionButtons()",view);Assert.Contains("DispatcherPriority.Input",view);
        Assert.Contains("command.CanExecute(parameter)",view);Assert.Contains("command.Execute(parameter)",view);
        Assert.Contains("IsGameActionsFocused",view);Assert.Contains("IsQuickMenuFocused",view);
    }

            private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
