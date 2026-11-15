using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SynCoreContentComponentsV3B1Tests
{
    [Fact] public void AboutPreservesIdentityDiagnosticsActionsAndNavigation()
    {
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","SynCore.App"));
        var xaml=File.ReadAllText(Path.Combine(root,"MainWindow.xaml"));
        Assert.Contains("x:Name=\"AboutPage\"",xaml);
        Assert.Contains("CommandParameter=\"About\"",xaml);
        Assert.Contains("{Binding AboutVersionTitle,Mode=OneWay}",xaml);
        Assert.Contains("{x:Static core:AppVersionInfo.SourceCommit}",xaml);
        Assert.Contains("{Binding DataProfilePath,Mode=OneWay}",xaml);
        Assert.Contains("{Binding DataDatabasePath,Mode=OneWay}",xaml);
        Assert.Contains("{Binding UpdateNowCommand}",xaml);
        Assert.Contains("{Binding UpdateAnywayCommand}",xaml);
        Assert.Contains("OpenExternalLink_Click",xaml);
        Assert.Contains("OpenKnownSavePaths_Click",xaml);
        Assert.Contains("syncore-logo-horizontal-color-transparent-2400x900.png",xaml);
        Assert.False(string.IsNullOrWhiteSpace(AppVersionInfo.Version));
    }

    [Fact] public void LegacyResourcesAndUnmigratedPagesRemainAvailable()
    {
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","SynCore.App"));
        var xaml=File.ReadAllText(Path.Combine(root,"MainWindow.xaml"));
        var legacy=File.ReadAllText(Path.Combine(root,"Themes","Controls.xaml"))+File.ReadAllText(Path.Combine(root,"Themes","Typography.xaml"));
        foreach(var key in new[]{"CardBorderStyle","PageTitleTextStyle","SectionTitleTextStyle","StatusBadgeStyle"})Assert.Contains($"x:Key=\"{key}\"",legacy);
        foreach(var page in new[]{"IsLibrary","IsSettings","IsDiscovery","IsSync"})Assert.Contains(page,xaml);
    }
}
