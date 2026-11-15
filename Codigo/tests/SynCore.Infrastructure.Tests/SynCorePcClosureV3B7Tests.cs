using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using SynCore.App;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SynCorePcClosureV3B7Tests
{
    [Fact] public void SaveCloudAndAuditBindingsActionsRemainIntact()
    {
        var view=File.ReadAllText(Path.Combine(AppRoot(),"MainWindow.xaml"));
        foreach(var value in new[]{"x:Name=\"ProfilesPage\"","ItemsSource=\"{Binding CloudGames}\"","ItemsSource=\"{Binding Profiles}\"","PrepareJunction_Click","VerifyJunction_Click","UnlinkJunction_Click","RestorePreviousJunction_Click","x:Name=\"SyncPage\"","SyncProgressValue,Mode=OneWay","IsSyncProgressIndeterminate,Mode=OneWay","ResolveCloudIssue_Click","ReviewMigration_Click","CloudIssueGames","x:Name=\"AuditPage\"","Property=\"ItemsSource\" Value=\"{Binding AuditEntries}\"","CommandParameter=\"Settings\""})Assert.Contains(value,view);
        foreach(var state in new[]{"LocalPath","LocalInstallation","LocalProtection","Cloud","AutomaticEngine","Overall"})Assert.Contains($"Binding Status.{state}",view);
        foreach(var state in new[]{"Sequence","EventType","Message"})Assert.Contains($"Binding {state}",view);
    }

    [Fact] public void ProfilesSyncAuditAndExistingPcPagesRenderOnSta()=>OnSta(() =>
    {
        var app=WpfTestHost.Application;var model=new MainViewModel(true);var window=new MainWindow(model,true);window.Show();
        model.NavigateCommand.Execute("Profiles");window.UpdateLayout();Assert.True(((StackPanel)window.FindName("ProfilesPage")).IsVisible);Assert.True(((Border)window.FindName("ProfilesEmptyState")).IsVisible);Assert.NotNull(((ItemsControl)window.FindName("ProfileGameList")).GetBindingExpression(ItemsControl.ItemsSourceProperty));
        model.NavigateCommand.Execute("Sync");window.UpdateLayout();Assert.True(((StackPanel)window.FindName("SyncPage")).IsVisible);Assert.True(((Border)window.FindName("SyncEmptyState")).IsVisible);Assert.NotNull(((ItemsControl)window.FindName("SyncGameList")).GetBindingExpression(ItemsControl.ItemsSourceProperty));Assert.NotNull(((Border)window.FindName("SyncProgressSurface")).GetBindingExpression(UIElement.VisibilityProperty));
        model.NavigateCommand.Execute("Audit");window.UpdateLayout();Assert.True(((StackPanel)window.FindName("AuditPage")).IsVisible);Assert.True(((Border)window.FindName("AuditEmptyState")).IsVisible);Assert.NotNull(((ItemsControl)window.FindName("AuditEntryList")).GetBindingExpression(ItemsControl.ItemsSourceProperty));
        foreach(var page in new[]{"Library","Settings","About"}){model.NavigateCommand.Execute(page);window.UpdateLayout();Assert.Equal(page,model.CurrentPage);}window.Close();
    });

        private static string AppRoot()=>Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","SynCore.App"));
    private static string RunGit(string arguments){var root=Path.GetFullPath(Path.Combine(AppRoot(),"..",".."));var start=new System.Diagnostics.ProcessStartInfo("git",arguments){WorkingDirectory=root,RedirectStandardOutput=true,UseShellExecute=false};using var process=System.Diagnostics.Process.Start(start)!;var output=process.StandardOutput.ReadToEnd();process.WaitForExit();return output;}
    private static void OnSta(Action action)=>WpfTestHost.Run(action);
}
