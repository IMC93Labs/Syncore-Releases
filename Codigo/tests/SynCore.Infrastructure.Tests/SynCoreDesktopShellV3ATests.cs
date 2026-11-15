using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SynCoreDesktopShellV3ATests
{
    [Fact] public void CommandsIdentityAndWindowLifecycleWiringRemainUnchanged()
    {
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","SynCore.App"));var xaml=File.ReadAllText(Path.Combine(root,"MainWindow.xaml"));var code=File.ReadAllText(Path.Combine(root,"MainWindow.xaml.cs"));foreach(var target in new[]{"Library","Settings","About"})Assert.Contains($"CommandParameter=\"{target}\"",xaml);Assert.Contains("Title=\"{Binding ProductDisplayName}\"",xaml);Assert.Contains("ProductIdentity.DisplayName",code);Assert.Contains("PreviewKeyDown=\"Console_PreviewKeyDown\"",xaml);Assert.Contains("WindowStyle=\"None\"",xaml);Assert.Contains("WindowChrome CaptionHeight=\"44\"",xaml);Assert.Contains("SynCore.Shell.Content",xaml);Assert.Contains("Pc.Navigation",xaml);Assert.Contains("SynCore.NavigationItem",File.ReadAllText(Path.Combine(root,"Themes","SynCore.Pc.xaml")));
    }

}
