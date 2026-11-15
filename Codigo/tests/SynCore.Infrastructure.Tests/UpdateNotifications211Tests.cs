using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class UpdateNotifications211Tests
{
    [Theory]
    [InlineData(0,false,false)] [InlineData(1,false,false)] [InlineData(2,false,false)]
    [InlineData(3,false,false)] [InlineData(4,false,false)] [InlineData(5,false,true)]
    [InlineData(5,true,false)] [InlineData(6,false,false)] [InlineData(7,false,false)]
    public void Own_panel_waits_while_shell_or_game_requires_silence(int state,bool game,bool allowed)
        =>Assert.Equal(allowed,SynCore.App.UpdateNoticeWindow.MayShow(state,game));
    [Theory]
    [InlineData(true,false,false,false)]
    [InlineData(false,true,false,false)]
    [InlineData(false,false,false,true)]
    [InlineData(true,false,true,true)]
    [InlineData(false,true,true,true)]
    public void Background_minimized_and_game_use_own_panel_without_window_activation(bool desktop,bool console,bool game,bool native)
        =>Assert.Equal(native,UpdateNoticePreferences.UseBackgroundPanel(desktop,console,game));

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Shown_or_postponed_version_survives_database_reopen_and_new_version_is_announced(bool later)
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-update-notice-"+Guid.NewGuid().ToString("N"));
        try
        {
            var paths=new AppPaths(false,explicitDataRoot:root);var db=new SqliteDatabase(paths);await db.InitializeAsync();
            var preferences=new UpdateNoticePreferences(new SettingsRepository(db));
            Assert.True(await preferences.ShouldNotifyAsync("2.1.2"));await preferences.RecordAsync("v2.1.2",later);
            for(var restart=0;restart<3;restart++)
            {
                preferences=new(new SettingsRepository(new SqliteDatabase(paths)));
                Assert.False(await preferences.ShouldNotifyAsync("2.1.2"));Assert.True(await preferences.ShouldNotifyAsync("2.1.3"));
            }
        }
        finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    [Fact] public void Notification_click_and_initial_action_navigate_and_start_existing_update_flow()
    {
        var root=FindCodigo();var desktop=File.ReadAllText(Path.Combine(root,"src/SynCore.App/MainWindow.xaml.cs"));
        var tray=File.ReadAllText(Path.Combine(root,"src/SynCore.App/AgentUiHost.cs"));
        Assert.Contains("StartupUpdateDialog.UpdateRequested+=async(_,_)=>await OpenUpdateAboutAndStartAsync()",desktop);
        Assert.Contains("ViewModel.CurrentPage=\"About\"",desktop);
        Assert.Contains("await windows.ShowOrActivateAsync();if(windows.Current is {} current)await current.OpenUpdateAboutAndStartAsync()",tray);
        var show=tray[tray.IndexOf("public void NotifyUpdate(")..tray.IndexOf("private async void TrayMouseClick")];
        Assert.DoesNotContain(".Activate()",show);Assert.DoesNotContain("DownloadAsync",show);
        var about=File.ReadAllText(Path.Combine(root,"src/SynCore.App/MainWindow.xaml"));
        Assert.Contains("{Binding UpdateNowCommand}",about);Assert.Contains("{Binding UpdateProgress,Mode=OneWay}",about);
        Assert.Contains("{Binding UpdateStatus}",about);
    }

    [Fact] public void BusyShellHidesButDoesNotDiscardPendingNotice()=>WpfTestHost.Run(()=>
    {
        var records=0;
        using var notice=new SynCore.App.UpdateNoticeWindow("9.9.98",()=>false,()=>IntPtr.Zero,()=>Task.CompletedTask,_=>{records++;return Task.CompletedTask;},()=>3);
        var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        typeof(SynCore.App.UpdateNoticeWindow).GetField("shown",flags)!.SetValue(notice,true);
        typeof(SynCore.App.UpdateNoticeWindow).GetMethod("Tick",flags)!.Invoke(notice,[null,EventArgs.Empty]);
        Assert.False((bool)typeof(SynCore.App.UpdateNoticeWindow).GetField("finished",flags)!.GetValue(notice)!);
        Assert.False((bool)typeof(SynCore.App.UpdateNoticeWindow).GetField("shown",flags)!.GetValue(notice)!);
        Assert.Equal(0,records);Assert.False(notice.IsVisible);
    });
    private static string FindCodigo(){var dir=new DirectoryInfo(AppContext.BaseDirectory);while(dir is not null&&!File.Exists(Path.Combine(dir.FullName,"VERSION")))dir=dir.Parent;return dir?.FullName??throw new DirectoryNotFoundException();}

    [Fact]
    public void Real_WPF_offer_invokes_navigation_or_postpone_without_downloading()
    {
        WpfTestHost.Run(()=>
        {
                var records=0;var opened=0;
                using(var notice=new SynCore.App.UpdateNoticeWindow("9.9.9",()=>false,()=>IntPtr.Zero,()=>{opened++;return Task.CompletedTask;},_=>{records++;return Task.CompletedTask;},()=>3))
                {
                    Assert.False(notice.IsVisible);Assert.False(notice.ShowActivated);Assert.False(notice.ShowInTaskbar);
                    Assert.Equal(0,records);Assert.Equal(0,opened);
                    var stack=(System.Windows.Controls.StackPanel)((System.Windows.Controls.Border)notice.Content).Child;
                    var actions=(System.Windows.Controls.StackPanel)stack.Children[3];
                    foreach(System.Windows.Controls.Button action in actions.Children)action.ApplyTemplate();
                    ((System.Windows.Controls.Button)actions.Children[1]).RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    Assert.Equal(1,records);Assert.Equal(0,opened);
                }
                foreach(var later in new[]{false,true})
                {
                var dialog=new SynCore.App.UpdateAvailableDialog();var navigate=0;var postpone=0;
                dialog.UpdateRequested+=(_,_)=>navigate++;dialog.Postponed+=(_,_)=>postpone++;
                dialog.Present("9.9.9","### Versión simulada\n- No instalar.");
                Assert.Equal(System.Windows.Visibility.Visible,dialog.Visibility);
                var method=typeof(SynCore.App.UpdateAvailableDialog).GetMethod(later?"Postpone_Click":"Update_Click",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
                method.Invoke(dialog,[dialog,new System.Windows.RoutedEventArgs()]);
                Assert.Equal(System.Windows.Visibility.Collapsed,dialog.Visibility);
                Assert.Equal(later?0:1,navigate);Assert.Equal(later?1:0,postpone);
                }
        });
    }
}
