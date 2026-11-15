using System.Xml.Linq;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleDetailsOverlayFixV0436Tests
{
    private static readonly string Codigo=FindCodigo();
    private static string Read(string file)=>File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App",file));

    [Fact] public void LowerGameCompositionFollowsTheExclusiveLibraryState()
    {
        var viewModel=Read("ConsoleShellViewModel.cs");
        Assert.Contains("IsGameDetailsVisible=>IsLibrary&&focus.FocusedElement",viewModel);
        var viewsChanged=viewModel[viewModel.IndexOf("private void OnViewsChanged()",StringComparison.Ordinal)..];
        Assert.Contains("nameof(IsGameDetailsVisible)",viewsChanged[..viewsChanged.IndexOf("ViewChanged?.Invoke",StringComparison.Ordinal)]);
        var document=XDocument.Load(Path.Combine(Codigo,"src","SynCore.App","ConsoleShellView.xaml"));XNamespace x="http://schemas.microsoft.com/winfx/2006/xaml";
        var lower=document.Descendants().Single(value=>(string?)value.Attribute(x+"Name")=="GameDetailsPanel");
        Assert.Equal("{Binding IsGameDetailsVisible,Converter={StaticResource Visible}}",(string?)lower.Attribute("Visibility"));
    }

    [Fact] public void DetailsRestoresItsOriginFocusWithoutChangingSelection()
    {
        var window=Read("ConsoleShellWindow.xaml.cs");
        Assert.Contains("detailsReturnFocus=viewModel.FocusedConsoleElement",window);
        Assert.Contains("restoreDetailsFocus=wasDetails",window);
        Assert.Contains("viewModel.SetFocus(detailsReturnFocus);ShellView.ApplyFocus(viewModel)",window);
        var detailsBack=window[window.IndexOf("var wasCloud=viewModel.IsCloudPanelOpen",StringComparison.Ordinal)..window.IndexOf("if(viewModel.IsSettings)",StringComparison.Ordinal)];
        Assert.DoesNotContain("SelectedItem=",detailsBack);
    }

    [Fact] public void SettingsModalContractRemainsIntact()
    {
        var shell=Read("ConsoleShellView.xaml");var window=Read("ConsoleShellWindow.xaml.cs");
        Assert.Contains("x:Name=\"SettingsModalBackdrop\" Panel.ZIndex=\"40\" Background=\"{DynamicResource ConsoleVisualBackgroundBrush}\"",shell);
        Assert.Contains("BasedOn=\"{StaticResource ConsoleScrollBar}\"",shell);
        Assert.Contains("if(viewModel.IsSettings){HandleSecondaryAction(action,false);return;}",window);
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
