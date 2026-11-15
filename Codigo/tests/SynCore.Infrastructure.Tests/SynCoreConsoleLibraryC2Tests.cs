using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SynCore.App;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SynCoreConsoleLibraryC2Tests
{
    

    [Fact] public void ExistingSelectionSearchBackOverlaySessionAndArtworkContractsRemainConnected()
    {
        var model=AppFile("ConsoleShellViewModel.cs");var view=AppFile("ConsoleShellView.xaml.cs");var window=AppFile("ConsoleShellWindow.xaml.cs");var shell=AppFile("ConsoleShellView.xaml");
        foreach(var value in new[]{"SelectedItem","MoveSelection","UpdateCarouselFocus","PlayCommand","SearchCommand","ClearSearchCommand","BackCommand","QuickMenuCommand","CopiesCommand","ConsoleBackgroundImageService.PreloadAsync","DisplayedItem=SelectedItem"})Assert.Contains(value,model);
        foreach(var value in new[]{"GameCarousel.Focus","GameCarousel_SelectionChanged","ApplyBackgroundMotion"})Assert.Contains(value,view);
        foreach(var value in new[]{"RestoreAfterGameAsync","ConsoleOverlayOwnershipCoordinator","ReturnToTrayAsync"})Assert.Contains(value,window);
        foreach(var value in new[]{"x:Name=\"SearchList\"","ItemsSource=\"{Binding SearchResults}\"","x:Name=\"QuickMenuOverlay\""})Assert.Contains(value,shell);
        var controlCenter=AppFile(Path.Combine("Services","ControllerControlCenter.cs"));foreach(var value in new[]{"void Open()","void Close()","ConsoleOverlayKind.ControlCenter"})Assert.Contains(value,controlCenter);
        Assert.Equal(ConsoleBackTarget.None,ConsoleBackPolicy.Resolve(ConsoleView.Library,false));
        Assert.Equal(ConsoleBackTarget.CloseOverlay,ConsoleBackPolicy.Resolve(ConsoleView.Library,true));
        var navigator=new ConsoleFocusNavigator();Assert.Equal(FocusedConsoleElement.GameCarousel,navigator.FocusedElement);Assert.Equal(ConsoleActivation.Play,navigator.Activate());
    }

    [Fact] public void ConsoleLibraryAndSelectedGameRenderOnStaWithSeveralSyntheticArtworks()=>OnSta(() =>
    {
        var app=WpfTestHost.Application;ConsoleThemeService.Apply(app.Resources,ConsoleThemeService.DefaultTheme);
        var games=new[]{new SyntheticGame("Nebula Drift",true,false),new SyntheticGame("Hollow Circuit",false,true),new SyntheticGame("Atlas Run",true,false)};var fixture=new ConsoleLibraryFixture(games);
        var shell=new ConsoleShellView{DataContext=fixture};var window=new Window{Width=1920,Height=1080,Content=shell,ShowActivated=false};window.Show();window.UpdateLayout();
        var carousel=Assert.IsType<ListBox>(shell.FindName("GameCarousel"));Assert.Equal(3,carousel.Items.Count);Assert.Same(games[1],carousel.SelectedItem);
        var focused=Assert.IsType<ListBoxItem>(carousel.ItemContainerGenerator.ContainerFromItem(games[1]));var focusOutline=Assert.IsType<Border>(focused.Template.FindName("FocusOutline",focused));Assert.Equal(2,focusOutline.BorderThickness.Left);Assert.True(focused.RenderTransform is ScaleTransform or TransformGroup);
        var details=Assert.IsType<ConsoleGameDetails>(shell.FindName("GameDetailsPanel"));Assert.Equal(Visibility.Visible,details.Visibility);Assert.NotNull(details.FindName("PlayButton"));Assert.NotNull(details.FindName("MoreButton"));
        Assert.IsType<SolidColorBrush>(app.Resources["ConsoleVisualFocusBrush"]);Assert.IsType<Style>(app.Resources["SynCore.Console.GameItem"]);Assert.IsType<Style>(app.Resources["SynCore.Console.GameDetail"]);Assert.IsType<Style>(app.Resources["SynCore.Console.PrimaryAction"]);
        var design=Assert.IsType<Grid>(shell.FindName("DesignSurface"));foreach(var size in new[]{new Size(1920,1080),new Size(2560,1440),new Size(3840,2160)}){window.Width=size.Width;window.Height=size.Height;window.UpdateLayout();Assert.Equal(1920,design.ActualWidth,1);Assert.Equal(1080,design.ActualHeight,1);Assert.True(carousel.ActualWidth>1000);}
        window.Close();
    });

        private sealed class SyntheticGame(string name,bool hasImage,bool focused)
    {
        public string Name=>name;public ImageSource? ImagePath=>hasImage?new DrawingImage(new GeometryDrawing(Brushes.DarkSlateGray,null,new RectangleGeometry(new Rect(0,0,184,260)))):null;
        public bool HasImage=>hasImage;public bool IsPlaceholder=>!hasImage;public bool IsAdd=>!hasImage;public bool IsHidden=>false;public bool IsFocusedSelection=>focused;
    }

    private sealed class ConsoleLibraryFixture
    {
        public ConsoleLibraryFixture(SyntheticGame[] games){CarouselItems=games;SelectedItem=games[1];}
        public SyntheticGame[] CarouselItems{get;}public SyntheticGame SelectedItem{get;set;}public bool IsLibrary=>true;public bool IsSearch=>false;public bool IsActivity=>false;public bool IsSettings=>false;public bool IsGameDetailsVisible=>true;public bool IsAmbientFit=>false;public bool ShowSecondaryGameTitle=>true;public bool ShowIdentityFallbackTitle=>true;public bool CanPlayDisplayed=>true;public bool IsActionPlayFocused=>true;public bool IsActionMoreFocused=>false;public bool ReducedAnimations=>true;
        public string DisplayedTitle=>SelectedItem.Name;public string DisplayedDescription=>"Aventura sintética para validar la ficha a distancia.";public string DisplayedLastPlayed=>"Hoy";public string DisplayedPlayTime=>"2 h";public ImageSource? DisplayedLogo=>null;public ImageSource BackgroundPath=>new DrawingImage(new GeometryDrawing(Brushes.Black,null,new RectangleGeometry(new Rect(0,0,1920,1080))));
        public double BackgroundOpacity=>1;public double BackgroundBlur=>0;public double AmbientBackgroundBlur=>0;public double InterfaceScale=>1;public bool IsGameCardExpanded=>true;public double CarouselScale=>1;public double CarouselVerticalOffset=>0;public Thickness CarouselItemMargin=>new(20,38,20,38);public VerticalAlignment CarouselVerticalAlignment=>VerticalAlignment.Center;public ICommand PlayCommand=>new SyntheticCommand();public ICommand ToggleGameActionsCommand=>new SyntheticCommand();
    }

    private sealed class SyntheticCommand: ICommand{public bool CanExecute(object? parameter)=>true;public void Execute(object? parameter){}public event EventHandler? CanExecuteChanged{add{}remove{}}}
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(AppRoot(),name));
    private static string AppRoot()=>Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","SynCore.App"));
    private static string RunGit(string arguments){var root=Path.GetFullPath(Path.Combine(AppRoot(),"..",".."));var start=new System.Diagnostics.ProcessStartInfo("git",arguments){WorkingDirectory=root,RedirectStandardOutput=true,UseShellExecute=false};using var process=System.Diagnostics.Process.Start(start)!;var output=process.StandardOutput.ReadToEnd();process.WaitForExit();return output;}
    private static void OnSta(Action action)=>WpfTestHost.Run(action);
}
