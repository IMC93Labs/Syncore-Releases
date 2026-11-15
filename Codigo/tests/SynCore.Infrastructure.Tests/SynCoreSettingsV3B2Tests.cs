using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SynCoreSettingsV3B2Tests
{
    [Fact] public void SettingsPreserveBindingsCommandsHandlersAndStateRules()
    {
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","SynCore.App"));
        var xaml=File.ReadAllText(Path.Combine(root,"MainWindow.xaml"));
        foreach(var binding in new[]{"StartWithWindows","StartMinimized","CanConfigureStartMinimized","MinimizeToTray","ShowTrayNotice","ShowSyncNotifications","AutoStartStatusText","AutoStartNeedsRepair","MinimizeOnLaunch,Mode=TwoWay","KeepVisibleOnLaunch,Mode=TwoWay","AntiUacEnabled,Mode=TwoWay","GoogleDriveStatusText","GoogleDriveAccountText","GoogleDriveRootStateText","IsGoogleDriveConnected"})Assert.Contains(binding,xaml);
        foreach(var command in new[]{"RepairAutoStartCommand","NavigateCommand"})Assert.Contains(command,xaml);
        foreach(var handler in new[]{"AddManualFile_Click","ConnectGoogleDrive_Click","DisconnectGoogleDrive_Click","OpenGoogleDrive_Click","GoogleDriveMore_Click","TestGoogleDrive_Click","ReviewRemoteData_Click"})Assert.Contains(handler,xaml);
        Assert.Contains("GroupName=\"LaunchBehavior\"",xaml);
        Assert.Contains("x:Name=\"SettingsContentScroll\"",xaml);
        Assert.Contains("SynCore.Toggle.CheckBox",xaml);
        Assert.Contains("SynCore.Toggle.Radio",xaml);
        Assert.Contains("SynCore.FormSection",xaml);
    }

    [Fact] public void MultimediaSettingsPreserveProviderBindingsAndActions()
    {
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","SynCore.App"));
        var xaml=File.ReadAllText(Path.Combine(root,"ScraperMultimediaSettingsView.xaml"));
        foreach(var binding in new[]{"TheGamesDbStatus","TheGamesDbApiKey,UpdateSourceTrigger=PropertyChanged","TheGamesDbDetail","ApiKey,UpdateSourceTrigger=PropertyChanged","Detail","Status"})Assert.Contains(binding,xaml);
        foreach(var handler in new[]{"TheGamesDbHiddenKey_PasswordChanged","ToggleTheGamesDbKey_Click","GetTheGamesDbKey_Click","ValidateTheGamesDb_Click","RemoveTheGamesDb_Click","SteamGridDbHiddenKey_PasswordChanged","ToggleSteamGridDbKey_Click","GetSteamGridDbKey_Click","ValidateSteamGridDb_Click","RemoveSteamGridDb_Click"})Assert.Contains(handler,xaml);
        Assert.DoesNotContain("BorderBrush=\"#",xaml);
        Assert.DoesNotContain("Foreground=\"#",xaml);
    }
}
