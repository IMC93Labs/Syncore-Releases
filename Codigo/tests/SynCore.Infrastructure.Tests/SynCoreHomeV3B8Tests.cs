using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SynCore.App;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SynCoreHomeV3B8Tests
{
    [Fact] public void HomePreservesExistingDataActionsAndConditions()
    {
        var view=File.ReadAllText(Path.Combine(AppRoot(),"MainWindow.xaml"));var start=view.IndexOf("x:Name=\"HomePage\"",StringComparison.Ordinal);var end=view.IndexOf("x:Name=\"LibraryPage\"",start,StringComparison.Ordinal);var home=view[start..end];
        foreach(var value in new[]{"IsDemoMode","HasActiveSession","ActiveSessionGameName","ActiveSessionStatus","ActiveSessionElapsed","ItemsSource=\"{Binding FavoriteGames}\"","ItemsSource=\"{Binding RecentGames}\"","ItemsSource=\"{Binding RecentSessions}\"","PlayGame_Click","CommandParameter=\"Library\"","CommandParameter=\"Profiles\"","CommandParameter=\"Console\"","SynCore.PageHeader","SynCore.Card.Elevated","SynCore.EmptyState"})Assert.Contains(value,home);
        foreach(var legacy in new[]{"PageTitleTextStyle","CardBorderStyle","SectionTitleTextStyle","SecondaryTextStyle","PrimaryButtonStyle","SecondaryButtonStyle","MutedTextStyle"})Assert.DoesNotContain(legacy,home);
    }

    [Fact] public void HomeShellNavigationAndAllPcPagesRenderOnSta()=>OnSta(() =>
    {
        var app=WpfTestHost.Application;var model=new MainViewModel(true);var window=new MainWindow(model,true);window.Show();model.NavigateCommand.Execute("Home");window.UpdateLayout();Assert.True(((StackPanel)window.FindName("HomePage")).IsVisible);Assert.True(((Border)window.FindName("HomeFavoritesEmpty")).IsVisible);Assert.True(((Border)window.FindName("HomeRecentEmpty")).IsVisible);Assert.True(((Border)window.FindName("HomeSessionsEmpty")).IsVisible);
        foreach(var name in new[]{"HomeLibraryButton","HomeProfilesButton","HomeConsoleButton"})Assert.NotNull(((Button)window.FindName(name)).GetBindingExpression(Button.CommandProperty));
        foreach(var page in new[]{"Library","Settings","About","Profiles","Sync","Audit","Discovery","Import","Home"}){model.NavigateCommand.Execute(page);window.UpdateLayout();Assert.Equal(page,model.CurrentPage);}Assert.True(((StackPanel)window.FindName("HomePage")).IsVisible);window.Close();
    });

        private static string AppRoot()=>Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","SynCore.App"));
    private static string RunGit(string arguments){var root=Path.GetFullPath(Path.Combine(AppRoot(),"..",".."));var start=new System.Diagnostics.ProcessStartInfo("git",arguments){WorkingDirectory=root,RedirectStandardOutput=true,UseShellExecute=false};using var process=System.Diagnostics.Process.Start(start)!;var output=process.StandardOutput.ReadToEnd();process.WaitForExit();return output;}
    private static void OnSta(Action action)=>WpfTestHost.Run(action);
}
