using System.Windows;
using System.Windows.Controls;
using SynCore.App.Services;

namespace SynCore.App;

public partial class MainWindow
{
    private void ShowDesktopLaunchPresentation(LibraryGameItem item)
    {
        if(paths is null)return;
        try
        {
            DesktopLaunchExperience.Visibility=Visibility.Visible;
            DesktopLaunchExperience.Begin(item.Game.Name,item.ImagePath,MiniArcadeState.For(paths.ConfigDirectory),gamepad,ConsoleBackgroundImageService.TryLoad(item.Game.BackgroundPath));
            if(IsActive)DesktopLaunchExperience.Focus();
            if(gamepad is not null){gamepad.ActionPressed-=DesktopArcadeAction;gamepad.ActionPressed+=DesktopArcadeAction;}
        }
        catch(Exception ex)when(ex is not OutOfMemoryException){StopDesktopLaunchPresentation();}
    }
    private void DesktopArcadeAction(object? sender,ConsoleAction action)
    {
        // Reuse the existing provider: no controller acquisition, polling loop or global input hook.
        Dispatcher.BeginInvoke(()=>DesktopLaunchExperience.HandleAction(action));
    }
    private void StopDesktopLaunchPresentation()
    {
        if(gamepad is not null)gamepad.ActionPressed-=DesktopArcadeAction;
        DesktopLaunchExperience.Stop();DesktopLaunchExperience.Visibility=Visibility.Collapsed;
    }
    private void SetLaunchPresentationStatus(ConsoleShellWindow? console,string text)
    {
        RuntimeLifecycleDiagnostics.Candidate("LaunchStage "+text);
        if(console is not null)console.SetLaunchPresentationStatus(text);else DesktopLaunchExperience.Status=text;
    }
    private async void ArcadeOptions_Loaded(object sender,RoutedEventArgs e)
    {
        if(paths is null)return;var preferences=MiniArcadeState.For(paths.ConfigDirectory);await preferences.Ready;
        MiniArcadeEnabledOption.IsChecked=preferences.Enabled;MiniArcadeSoundOption.IsChecked=preferences.Sounds;
    }
    private void ArcadeOptions_VisibleChanged(object sender,DependencyPropertyChangedEventArgs e){if(sender is FrameworkElement{IsVisible:true})ArcadeOptions_Loaded(sender,new RoutedEventArgs());}
    private void ArcadeEnabled_Click(object sender,RoutedEventArgs e){if(paths is not null)_=MiniArcadeState.For(paths.ConfigDirectory).SetEnabledAsync(((CheckBox)sender).IsChecked==true);}
    private void ArcadeSounds_Click(object sender,RoutedEventArgs e){if(paths is not null)_=MiniArcadeState.For(paths.ConfigDirectory).SetSoundsAsync(((CheckBox)sender).IsChecked==true);}
}
