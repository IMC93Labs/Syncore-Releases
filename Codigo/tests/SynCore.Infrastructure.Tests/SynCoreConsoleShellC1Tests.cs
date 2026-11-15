using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SynCore.App;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SynCoreConsoleShellC1Tests
{
    [Fact] public void ShellHomeNavigationAndBrandingUseSynCoreWithoutChangingCarousel()
    {
        var shell=AppFile("ConsoleShellView.xaml");var top=AppFile("ConsoleTopBar.xaml");var window=AppFile("ConsoleShellWindow.xaml");
        foreach(var value in new[]{"x:Name=\"DesignSurface\"","x:Name=\"BackgroundLayer\"","x:Name=\"ContrastOverlays\"","Margin=\"74,34,74,28\"","x:Name=\"LibraryExperience\"","x:Name=\"GameCarousel\"","ItemsSource=\"{Binding CarouselItems}\""})Assert.Contains(value,shell);
        foreach(var value in new[]{"syncore-logo-horizontal-color-transparent-2400x900.png","TopControllersButton","BatteryIndicator","NetworkIndicator","TopStatusCommand","SettingsCommand"})Assert.Contains(value,top);
        Assert.Contains("x:Name=\"GameIdentity\"",AppFile("ConsoleGameDetails.xaml"));Assert.DoesNotContain("console-brand-lockup-v0416.png",top);Assert.Contains("<local:ConsoleShellView",window);
    }

    [Fact] public void FocusBackLifecycleBackgroundLegendAndControlCenterContractsRemainPresent()
    {
        var model=AppFile("ConsoleShellViewModel.cs");var view=AppFile("ConsoleShellView.xaml.cs");var window=AppFile("ConsoleShellWindow.xaml.cs");var command=AppFile("ConsoleCommandBar.xaml");
        foreach(var value in new[]{"LibraryCommand","SearchCommand","ActivityCommand","SettingsCommand","BackCommand","QuickMenuCommand","ReturnDesktopCommand"})Assert.Contains(value,model);
        foreach(var value in new[]{"FocusCurrentView","GameCarousel.Focus","BackgroundMotionScale","BackgroundMotionTranslate","ApplyBackgroundMotion"})Assert.Contains(value,view);
        foreach(var value in new[]{"ConfigureTopmostForConsoleEntry","ReleaseTopmostForDeactivation","Window_Deactivated","RestoreAfterGameAsync","ReturnToTrayAsync"})Assert.Contains(value,window);
        foreach(var value in new[]{"ControllerAcceptGlyph","ControllerBackGlyph","ControllerMenuGlyph","ControllerDetailsGlyph","CopiesLegendText","SearchLegendText"})Assert.Contains(value,command);
        Assert.Contains("x:Name=\"QuickMenuOverlay\"",AppFile("ConsoleShellView.xaml"));Assert.Contains("ConsoleOverlayOwnershipCoordinator",window);
    }

    [Fact] public void ConsoleShellAndHomeRenderOnStaWithSynCoreFocus()=>OnSta(() =>
    {
        var app=WpfTestHost.Application;ConsoleThemeService.Apply(app.Resources,ConsoleThemeService.DefaultTheme);var shell=new ConsoleShellView{DataContext=new ConsoleShellFixture()};var window=new Window{Width=1280,Height=720,Content=shell,ShowActivated=false};window.Show();window.UpdateLayout();Assert.NotNull(shell.FindName("DesignSurface"));Assert.NotNull(shell.FindName("LibraryExperience"));Assert.NotNull(shell.FindName("GameCarousel"));Assert.NotNull(shell.FindName("TopBar"));var focus=Assert.IsType<SolidColorBrush>(app.Resources["ConsoleVisualFocusBrush"]);Assert.Equal((Color)ColorConverter.ConvertFromString("#B7F52A"),focus.Color);window.Close();
    });

        private sealed class ConsoleShellFixture{public bool IsLibrary=>true;public bool IsSearch=>false;public bool IsActivity=>false;public bool IsSettings=>false;public bool IsAmbientFit=>false;public double BackgroundOpacity=>0;public double BackgroundBlur=>0;public double AmbientBackgroundBlur=>0;public double InterfaceScale=>1;public bool IsGameCardExpanded=>false;public double CarouselScale=>1;public double CarouselVerticalOffset=>0;public VerticalAlignment CarouselVerticalAlignment=>VerticalAlignment.Center;public Array CarouselItems=>Array.Empty<object>();}
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(AppRoot(),name));
    private static string AppRoot()=>Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","SynCore.App"));
    private static string RunGit(string arguments){var root=Path.GetFullPath(Path.Combine(AppRoot(),"..",".."));var start=new System.Diagnostics.ProcessStartInfo("git",arguments){WorkingDirectory=root,RedirectStandardOutput=true,UseShellExecute=false};using var process=System.Diagnostics.Process.Start(start)!;var output=process.StandardOutput.ReadToEnd();process.WaitForExit();return output;}
    private static void OnSta(Action action)=>WpfTestHost.Run(action);
}
