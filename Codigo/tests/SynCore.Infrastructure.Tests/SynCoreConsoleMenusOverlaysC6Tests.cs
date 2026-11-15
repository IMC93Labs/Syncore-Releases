using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SynCore.App.Services;
using SynCore.App;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SynCoreConsoleMenusOverlaysC6Tests
{
    [Fact]
    public void QuickMenuKeepsItsCommandsOrderAndPowerSemantics()
    {
        var menu=Slice(AppFile("ConsoleShellView.xaml"),"x:Name=\"QuickMenuOverlay\"","Visibility=\"{Binding IsIdle");
        var commands=new[]{"BackCommand","SearchCommand","MinimizeCommand","ExitCommand","ShutdownCommand"};
        var cursor=-1;foreach(var command in commands){var next=menu.IndexOf(command,cursor+1,StringComparison.Ordinal);Assert.True(next>cursor);cursor=next;}
        Assert.Contains("SynCore.Console.QuickMenu",menu);Assert.Contains("QuickMenuScroller",menu);Assert.Contains("Content=\"Salir\"",menu);Assert.Contains("Content=\"Apagar\"",menu);
        foreach(var forbidden in new[]{"Suspender","Reiniciar","SuspendCommand","RestartCommand"})Assert.DoesNotContain(forbidden,menu,StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GameActionsKeepExactCommandsAndUseSharedOverlayPresentation()
    {
        var menu=Slice(AppFile("ConsoleShellView.xaml"),"x:Name=\"GameActionsOverlay\"","x:Name=\"CloudPanel\"");
        foreach(var command in new[]{"EditGameCommand","ToggleHiddenGameCommand","RemoveFromLibraryCommand"})Assert.Contains(command,menu);
        Assert.Equal(3,Count(menu," Command=\"{Binding "));Assert.Contains("SynCore.Console.Overlay",menu);Assert.Contains("SynCore.Console.OverlayAction",menu);
    }

    [Fact]
    public void LaunchUpdaterAndConfirmationsKeepTheirRuntimeContracts()
    {
        var xaml=AppFile("ConsoleShellWindow.xaml");
        foreach(var name in new[]{"LaunchTransitionOverlay","LaunchTransitionBackground","LaunchPresentation","ConsoleUpdateOverlay","ConsoleUpdatePanel","ExitConsoleOverlay","RemoveGameOverlay","ResetPreferencesOverlay"})Assert.Contains(name,xaml);
        var presentation=AppFile("LaunchExperienceView.xaml");Assert.Contains("x:Name=\"Artwork\"",presentation);Assert.Contains("x:Name=\"Spinner\"",presentation);
        foreach(var handler in new[]{"ConsoleUpdateLater_Click","ConsoleUpdateNow_Click","ExitOverlayAccept_Click","ExitOverlayCancel_Click","RemoveGameCancel_Click","RemoveGameAccept_Click","ResetPreferencesCancel_Click","ResetPreferencesAccept_Click"})Assert.Contains(handler,xaml);
        Assert.Contains("SynCore.Console.Confirmation",xaml);Assert.Contains("SynCore.Console.Overlay",xaml);Assert.Contains("KeyboardNavigation.TabNavigation=\"Cycle\"",xaml);
    }

    [Fact]
    public void PassiveNoticesUseSharedPresentationWithoutTakingInput()
    {
        var xaml=AppFile("ConsoleShellView.xaml");Assert.Equal(3,Count(xaml,"Style=\"{StaticResource SynCore.Console.PassiveNotice}\""));
        var styles=AppFile("ConsoleStyles.xaml");Assert.Contains("x:Key=\"SynCore.Console.PassiveNotice\"",styles);Assert.Contains("Property=\"IsHitTestVisible\" Value=\"False\"",styles);
        var ownership=new ConsoleOverlayOwnershipCoordinator();ownership.EnterConsole();Assert.True(ownership.TryOpen(new("notice",ConsoleOverlayKind.Notification,ConsoleOverlayInteraction.Passive)));Assert.Equal(ConsoleFocusOwner.Console,ownership.FocusOwner);
    }

    [Fact]
    public void C6UsesCentralComponentsWithoutChangingOperationalCode()
    {
        var styles=AppFile("ConsoleStyles.xaml");foreach(var key in new[]{"SynCore.Console.Overlay","SynCore.Console.QuickMenu","SynCore.Console.OverlayAction","SynCore.Console.Confirmation"})Assert.Contains($"x:Key=\"{key}\"",styles);
        var window=AppFile("ConsoleShellWindow.xaml.cs");Assert.Contains("ConsoleOverlayOwnershipCoordinator",window);Assert.Contains("ExitOverlayCancelButton.Focus()",window);Assert.Contains("RemoveGameCancelButton.Focus()",window);Assert.Contains("ResetPreferencesCancelButton.Focus()",window);
    }

    [Fact] public void QuickMenuAndGameActionsRenderOnStaAtTvScales()=>OnSta(() =>
    {
        var app=WpfTestHost.Application;var shell=new ConsoleShellView{DataContext=new OverlayFixture(true,false)};var window=new Window{Width=1920,Height=1080,Content=shell,ShowActivated=false};window.Show();window.UpdateLayout();
        var quick=Assert.IsType<Border>(shell.FindName("QuickMenuPanel"));Assert.True(quick.ActualWidth>0);Assert.True(quick.ActualHeight>0);Assert.IsType<Button>(FindCommandButton(quick,"Salir"));Assert.IsType<Button>(FindCommandButton(quick,"Apagar"));
        shell.DataContext=new OverlayFixture(false,true);window.UpdateLayout();Assert.True(Assert.IsType<Border>(shell.FindName("GameActionsPanel")).ActualWidth>0);
        var design=Assert.IsType<Grid>(shell.FindName("DesignSurface"));foreach(var size in new[]{new Size(1920,1080),new Size(2560,1440),new Size(3840,2160)}){window.Width=size.Width;window.Height=size.Height;window.UpdateLayout();Assert.Equal(1920,design.ActualWidth,1);Assert.Equal(1080,design.ActualHeight,1);}window.Close();
    });

    private static FrameworkElement? FindCommandButton(DependencyObject root,string content){for(var i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);i++){var child=System.Windows.Media.VisualTreeHelper.GetChild(root,i);if(child is Button button&&Equals(button.Content,content))return button;var found=FindCommandButton(child,content);if(found is not null)return found;}return null;}
    private sealed class OverlayFixture(bool quick,bool actions)
    {
        public bool IsLibrary=>false;public bool IsDetails=>false;public bool IsCopies=>false;public bool IsSearch=>false;public bool IsActivity=>false;public bool IsSettings=>false;public bool IsQuickMenu=>quick;public bool IsGameActionsOpen=>actions;public bool IsIdle=>false;public bool IsCloudPanelOpen=>false;public bool IsGameDetailsVisible=>false;public bool IsAmbientFit=>false;public double BackgroundOpacity=>0;public double BackgroundBlur=>0;public double AmbientBackgroundBlur=>0;public double InterfaceScale=>1;public string CloudStatus=>"Nube preparada";public string ControllerStatus=>"Mando conectado";public string HideRestoreGameText=>"Ocultar juego";public int QuickInterfaceVolume{get;set;}=70;public int QuickMusicVolume{get;set;}=45;public bool QuickMusicEnabled{get;set;}=true;public bool QuickNotificationsEnabled{get;set;}=true;public bool QuickReducedAnimations{get;set;}public ICommand BackCommand=>new SyntheticCommand();public ICommand LibraryCommand=>new SyntheticCommand();public ICommand SearchCommand=>new SyntheticCommand();public ICommand RecentCommand=>new SyntheticCommand();public ICommand FavoritesCommand=>new SyntheticCommand();public ICommand ActivityCommand=>new SyntheticCommand();public ICommand CopiesCommand=>new SyntheticCommand();public ICommand SettingsCommand=>new SyntheticCommand();public ICommand MinimizeCommand=>new SyntheticCommand();public ICommand ExitCommand=>new SyntheticCommand();public ICommand ShutdownCommand=>new SyntheticCommand();public ICommand EditGameCommand=>new SyntheticCommand();public ICommand ToggleHiddenGameCommand=>new SyntheticCommand();public ICommand RemoveFromLibraryCommand=>new SyntheticCommand();
    }
    private sealed class SyntheticCommand:ICommand{public bool CanExecute(object? parameter)=>true;public void Execute(object? parameter){}public event EventHandler? CanExecuteChanged{add{}remove{}}}
    private static void OnSta(Action action)=>WpfTestHost.Run(action);

    private static int Count(string value,string token){var count=0;for(var index=0;(index=value.IndexOf(token,index,StringComparison.Ordinal))>=0;index+=token.Length)count++;return count;}
    private static string Slice(string value,string start,string end){var a=value.IndexOf(start,StringComparison.Ordinal);var b=value.IndexOf(end,a+start.Length,StringComparison.Ordinal);Assert.True(a>=0&&b>a);return value[a..b];}
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",name));
    private static string FindCodigo(){var path=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(path,"SynCore.sln")))path=Directory.GetParent(path)?.FullName??throw new DirectoryNotFoundException();return path;}
}
