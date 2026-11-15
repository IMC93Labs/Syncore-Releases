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

public sealed class SynCoreConsoleNavigationSurfacesC5Tests
{
    [Fact] public void SearchActivityAndSettingsUseSynCoreWithoutChangingTheirContracts()
    {
        var shell=AppFile("ConsoleShellView.xaml");var styles=AppFile("ConsoleStyles.xaml");
        foreach(var value in new[]{"x:Name=\"SearchView\"","SearchText","ItemsSource=\"{Binding OnScreenKeys}\"","AppendSearchCommand","ClearSearchCommand","ItemsSource=\"{Binding SearchResults}\"","SelectedItem=\"{Binding SelectedItem}\"","x:Name=\"SearchEmptyState\""})Assert.Contains(value,shell);
        foreach(var value in new[]{"x:Name=\"ActivityView\"","ItemsSource=\"{Binding Activities}\"","Message","Time","Kind"})Assert.Contains(value,shell);
        foreach(var value in new[]{"x:Name=\"SettingsOverlayContent\"","ItemsSource=\"{Binding SettingsCategories}\"","ItemsSource=\"{Binding CurrentSettings}\"","BoolValue","ChoiceValue","NumberValue","ActionCommand","IsAction","IsRange"})Assert.Contains(value,shell);
        Assert.Contains("x:Key=\"SynCore.Console.ContentItem\"",styles);Assert.Contains("BasedOn=\"{StaticResource ConsoleSettingsCard}\"",styles);Assert.Contains("x:Key=\"ConsoleSettingsRow\"",styles);
    }

    [Fact] public void NavigationLaunchBackQuickMenuAndControlCenterContractsRemainAvailable()
    {
        var navigation=new ConsoleFullNavigation();navigation.Reset(ConsoleView.Search);Assert.Equal(ConsoleNavigationSurface.SearchKeyboard,navigation.Surface);Assert.True(navigation.Move(ConsoleAction.Right,6,2));Assert.True(navigation.Move(ConsoleAction.Down,6,2));
        navigation.Reset(ConsoleView.Activity);Assert.Equal(ConsoleNavigationSurface.ActivityList,navigation.Surface);navigation.Reset(ConsoleView.Settings);Assert.Equal(ConsoleNavigationSurface.SettingsTabs,navigation.Surface);
        Assert.Equal(ConsoleBackTarget.PreviousView,ConsoleBackPolicy.Resolve(ConsoleView.Search,false));Assert.Equal(ConsoleBackTarget.PreviousView,ConsoleBackPolicy.Resolve(ConsoleView.Activity,false));Assert.Equal(ConsoleBackTarget.PreviousView,ConsoleBackPolicy.Resolve(ConsoleView.Settings,false));Assert.Equal(ConsoleBackTarget.None,ConsoleBackPolicy.Resolve(ConsoleView.Library,false));
        var viewCode=AppFile("ConsoleShellView.xaml.cs");foreach(var value in new[]{"SearchList.SelectedIndex","viewModel.Open(ConsoleView.Details)","FocusListItem(ActivityList","FocusListItem(SettingsOptionsList"})Assert.Contains(value,viewCode);
        var model=AppFile("ConsoleShellViewModel.cs");foreach(var value in new[]{"QuickMenuCommand","ConsoleOverlayKind.ControlCenter","BuildActivities()","BuildSettings()","SavePreferences()"})Assert.Contains(value,model+AppFile(Path.Combine("Services","ControllerControlCenter.cs")));
    }

    [Fact] public void SettingKindsKeepInitialValuesAndImmediateCallbacks()
    {
        var boolWrites=0;var toggle=ConsoleSettingItem.Toggle("Toggle","Help",false,_=>boolWrites++);Assert.False(toggle.BoolValue);toggle.BoolValue=true;Assert.Equal(1,boolWrites);
        var choiceWrites=0;var choice=ConsoleSettingItem.Choice("Choice","Help","A",["A","B"],_=>choiceWrites++);Assert.Equal("A",choice.ChoiceValue);choice.ChoiceValue="B";Assert.Equal(1,choiceWrites);
        var rangeWrites=0;var range=ConsoleSettingItem.Range("Range","Help",40,0,100,_=>rangeWrites++);Assert.Equal(40,range.NumberValue);range.NumberValue=45;Assert.Equal(1,rangeWrites);
        var actions=0;var action=ConsoleSettingItem.Action("Action","Help","ABRIR",()=>actions++);action.ActionCommand!.Execute(null);Assert.Equal(1,actions);
    }

    [Fact] public void SearchActivitySettingsAndEmptyResultsRenderOnStaAtTvScales()=>OnSta(() =>
    {
        var app=WpfTestHost.Application;var shell=new ConsoleShellView();var window=new Window{Width=1920,Height=1080,Content=shell,ShowActivated=false};
        var games=new[]{new SyntheticGame("Nebula Drift"),new SyntheticGame("Hollow Circuit")};shell.DataContext=new SearchFixture(games);window.Show();window.UpdateLayout();var search=Assert.IsType<ListBox>(shell.FindName("SearchList"));Assert.Equal(2,search.Items.Count);search.SelectedIndex=1;Assert.Equal(Visibility.Collapsed,Assert.IsType<Border>(shell.FindName("SearchEmptyState")).Visibility);
        shell.DataContext=new SearchFixture([]);window.UpdateLayout();Assert.Equal(Visibility.Visible,Assert.IsType<Border>(shell.FindName("SearchEmptyState")).Visibility);
        shell.DataContext=new ActivityFixture();window.UpdateLayout();var activity=Assert.IsType<ListBox>(shell.FindName("ActivityList"));Assert.Equal(2,activity.Items.Count);activity.SelectedIndex=0;Assert.Equal("Evento más reciente",((SyntheticActivity)activity.Items[0]).Message);
        var settings=new[]{ConsoleSettingItem.Toggle("Animaciones","Reduce movimiento",true,_=>{}),ConsoleSettingItem.Choice("Tema","Aspecto", "SYNCORE",["SYNCORE"],_=>{}),ConsoleSettingItem.Range("Volumen","Nivel",65,0,100,_=>{})};shell.DataContext=new SettingsFixture(settings);window.UpdateLayout();Assert.Equal(3,Assert.IsType<ListBox>(shell.FindName("SettingsOptionsList")).Items.Count);
        var design=Assert.IsType<Grid>(shell.FindName("DesignSurface"));foreach(var size in new[]{new Size(1920,1080),new Size(2560,1440),new Size(3840,2160)}){window.Width=size.Width;window.Height=size.Height;window.UpdateLayout();Assert.Equal(1920,design.ActualWidth,1);Assert.Equal(1080,design.ActualHeight,1);}
        window.Close();
    });

        private sealed class SyntheticGame(string name){public string Name=>name;public ImageSource ImagePath=>new DrawingImage(new GeometryDrawing(Brushes.DarkSlateGray,null,new RectangleGeometry(new Rect(0,0,72,96))));public SyntheticLibraryStatus Game=>new();}
    private sealed class SyntheticLibraryStatus{public string HumanStatus=>"Instalado en este equipo";}
    private sealed record SyntheticActivity(string Message,string Time,string Kind);
    private abstract class SurfaceFixture
    {
        public bool IsLibrary=>false;public bool IsDetails=>false;public bool IsCopies=>false;public virtual bool IsSearch=>false;public virtual bool IsActivity=>false;public virtual bool IsSettings=>false;public bool IsQuickMenu=>false;public bool IsIdle=>false;public bool IsCloudPanelOpen=>false;public bool IsGameDetailsVisible=>false;public bool IsAmbientFit=>false;public double BackgroundOpacity=>0;public double BackgroundBlur=>0;public double AmbientBackgroundBlur=>0;public double InterfaceScale=>1;
    }
    private sealed class SearchFixture(SyntheticGame[] games):SurfaceFixture
    {
        public override bool IsSearch=>true;public string SearchText=>"NEBULA";public string[] OnScreenKeys=>["A","B","C"];public SyntheticGame[] SearchResults=>games;public SyntheticGame? SelectedItem{get;set;}=games.FirstOrDefault();public ICommand AppendSearchCommand=>new SyntheticCommand();public ICommand ClearSearchCommand=>new SyntheticCommand();
    }
    private sealed class ActivityFixture:SurfaceFixture{public override bool IsActivity=>true;public SyntheticActivity[] Activities=>[new("Evento más reciente","12:30","Sync"),new("Evento anterior","11:45","Juego")];}
    private sealed class SettingsFixture:SurfaceFixture
    {
        public SettingsFixture(ConsoleSettingItem[] settings){CurrentSettings=settings;SettingsCategories=[new {Title="PANTALLA",Icon=(Geometry?)null}];SelectedSettingsCategory=SettingsCategories[0];}
        public override bool IsSettings=>true;public object[] SettingsCategories{get;}public object SelectedSettingsCategory{get;set;}public ConsoleSettingItem[] CurrentSettings{get;}public bool IsGenericSettings=>true;public bool IsDisplaySettings=>false;public bool IsSoundSettings=>false;public bool IsCloudSettings=>false;public bool IsScraperSettings=>false;public bool IsSystemSettings=>false;public bool IsAboutSettings=>false;
    }
    private sealed class SyntheticCommand:ICommand{public bool CanExecute(object? parameter)=>true;public void Execute(object? parameter){}public event EventHandler? CanExecuteChanged{add{}remove{}}}
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(AppRoot(),name));
    private static string AppRoot()=>Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","SynCore.App"));
    private static string RunGit(string arguments){var root=Path.GetFullPath(Path.Combine(AppRoot(),"..",".."));var start=new System.Diagnostics.ProcessStartInfo("git",arguments){WorkingDirectory=root,RedirectStandardOutput=true,UseShellExecute=false};using var process=System.Diagnostics.Process.Start(start)!;var output=process.StandardOutput.ReadToEnd();process.WaitForExit();return output;}
    private static void OnSta(Action action)=>WpfTestHost.Run(action);
}
