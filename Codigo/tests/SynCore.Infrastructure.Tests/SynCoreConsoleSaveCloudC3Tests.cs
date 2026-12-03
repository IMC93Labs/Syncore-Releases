using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SynCore.App;
using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SynCoreConsoleSaveCloudC3Tests
{
    [Fact] public void SaveCopiesCloudAndTransferSurfacesUseSynCoreWithoutChangingBindings()
    {
        var shell=AppFile("ConsoleShellView.xaml");var window=AppFile("ConsoleShellWindow.xaml");var styles=AppFile("ConsoleStyles.xaml");
        foreach(var value in new[]{"SynCore.Console.SaveItem","SynCore.Console.CloudStatus","SynCore.Console.EmptyState","SynCore.Console.ProgressSurface","SynCore.Console.TransferProgress"})Assert.Contains(value,styles);
        foreach(var value in new[]{"x:Name=\"CopiesView\"","SaveCloudHeaderStatus","CloudStatusBrush","ItemsSource=\"{Binding VisibleSaveCloudItems}\"","SelectedSaveCloudItem","LocalText","CloudText","CopiesText","SaveCloudEmptyMessage","ProblemsTabText"})Assert.Contains(value,shell);
        foreach(var value in new[]{"CopiesCommand","ErrorsCommand","BackCommand","CheckNowCommand","x:Name=\"CopiesCheckButton\"","x:Name=\"QuickMenuOverlay\""})Assert.Contains(value,shell);
        foreach(var value in new[]{"x:Name=\"TransferCenterSurface\"","TransferCenterGame","TransferCenterStatus","TransferCenterPending","TransferProgress,Mode=OneWay","IsTransferProgressIndeterminate,Mode=OneWay"})Assert.Contains(value,window);
        var routing=AppFile("ConsoleShellWindow.xaml.cs");Assert.Contains("action==ConsoleAction.Menu&&viewModel.IsTransferCenterVisible",routing);Assert.Contains("viewModel.HideTransferCenter();return;",routing);
    }

    [Fact] public void ExistingCloudStatesFiltersNavigationBackAndControlCenterRemainAuthoritative()
    {
        var clean=ConsoleSyncStatusPresentation.Create(TransferCenterSnapshot.Empty,[Status("Todo sincronizado")],true,false);Assert.Equal("Todo sincronizado",clean.Text);
        var offline=ConsoleSyncStatusPresentation.Create(TransferCenterSnapshot.Empty,[Status("Todo sincronizado")],false,false);Assert.Equal("Sin conexión",offline.Text);
        Assert.True(ConsoleShellViewModel.IsCloudProblem(Status("Conflicto de partidas")));Assert.True(ConsoleShellViewModel.IsCloudCopyAvailable(Status("Todo sincronizado")));
        var navigation=new ConsoleFullNavigation();navigation.Reset(ConsoleView.Copies);Assert.Equal(ConsoleNavigationSurface.CopiesFilters,navigation.Surface);Assert.True(navigation.Move(ConsoleAction.Down,2,2));Assert.Equal(ConsoleNavigationSurface.CopiesList,navigation.Surface);
        Assert.Equal(ConsoleBackTarget.PreviousView,ConsoleBackPolicy.Resolve(ConsoleView.Copies,false));Assert.Equal(ConsoleBackTarget.None,ConsoleBackPolicy.Resolve(ConsoleView.Library,false));
        var ownership=new ConsoleOverlayOwnershipCoordinator();ownership.EnterConsole();Assert.True(ownership.TryOpen(new("control-center",ConsoleOverlayKind.ControlCenter,ConsoleOverlayInteraction.Interactive)));Assert.True(ownership.Close("control-center"));
    }

    [Fact] public void SaveSummarySeparatesOfflineVerificationProblemsAndAvailableCopies()
    {
        var game=new LibraryGameItem(new Game{Name="Un título de juego muy largo que debe seguir siendo legible desde el sofá"},new GameInstallation{IsInstalled=true});
        var noSave=new ConsoleSaveCloudItem(game,null,null,null,false);
        Assert.True(noSave.IsProblem);Assert.Contains("sin configurar",noSave.StateText);Assert.Contains("Sin conexión",noSave.CloudText);
        var set=new GameSaveSet{CurrentPackageId="current"};var package=new SavePackageRecord{PackageId="current",Verified=true,CreatedUtc=new DateTimeOffset(2026,9,20,12,0,0,TimeSpan.Zero)};
        var clean=new ConsoleSaveCloudItem(game,Status("Todo sincronizado"),set,package,false);
        Assert.True(clean.IsProblem);Assert.Contains("Sin conexión",clean.CloudText);Assert.DoesNotContain("Todo sincronizado",clean.StateText);Assert.Contains("Sin copia local",clean.CopiesText);
        var local=Path.GetTempFileName();try{package.LocalPath=local;Assert.False(clean.IsProblem);Assert.Contains("1 copia local",clean.CopiesText);Assert.Contains("2026",clean.CopyDateText);}finally{File.Delete(local);}
        var conflict=new ConsoleSaveCloudItem(game,Status("Conflicto de partidas"),set,package,true);
        Assert.True(conflict.IsProblem);Assert.Contains("ninguna se sustituirá",conflict.ImpactText);
        var navigation=new ConsoleFullNavigation();navigation.Reset(ConsoleView.Copies);
        Assert.True(navigation.Move(ConsoleAction.Up,2,3));Assert.Equal(ConsoleNavigationSurface.CopiesCheck,navigation.Surface);
        navigation.Move(ConsoleAction.Down,2,3);navigation.Move(ConsoleAction.Down,2,3);navigation.Move(ConsoleAction.Down,2,3);
        Assert.Equal(1,navigation.Index);navigation.Move(ConsoleAction.Right,2,3,tertiaryCount:2);
        Assert.Equal(ConsoleNavigationSurface.CopiesDetails,navigation.Surface);navigation.Move(ConsoleAction.Left,2,3,tertiaryCount:2);
        Assert.Equal(ConsoleNavigationSurface.CopiesList,navigation.Surface);Assert.Equal(1,navigation.Index);
    }

    [Fact] public void AGameThatIsNotInstalledHereIsNotAProblemUnlessSomethingCouldBeLost()
    {
        var game=new LibraryGameItem(new Game{Name="Sin instalar"},null);
        var untouched=new ConsoleSaveCloudItem(game,null,null,null,true);
        var withoutCopy=new ConsoleSaveCloudItem(game,Status("Pendiente"),new GameSaveSet{CurrentPackageId="current",State=CloudEngineState.NeedsAttention},null,true);
        foreach(var item in new[]{untouched,withoutCopy})
        {
            Assert.False(item.IsProblem);Assert.Equal("No instalado en este equipo",item.StateText);Assert.Contains("No hay nada que corregir",item.ImpactText);
        }
        // The same card is a problem once the game is installed.
        Assert.True((untouched with{InstalledHere=true}).IsProblem);
        Assert.True(new ConsoleSaveCloudItem(game,Status("Conflicto de partidas"),null,null,true).IsProblem);
        var local=Path.GetTempFileName();
        try
        {
            var set=new GameSaveSet{CurrentPackageId="current",State=CloudEngineState.PackagePending};var package=new SavePackageRecord{PackageId="current",Verified=true,LocalPath=local};
            var unsent=new ConsoleSaveCloudItem(game,Status("Pendiente"),set,package,true);
            Assert.True(unsent.IsProblem);Assert.NotEqual("No instalado en este equipo",unsent.StateText);
        }
        finally{File.Delete(local);}
    }

    [Fact] public void CopiesCloudAndEmptyStateRenderOnStaWithSyntheticStatusOnly()=>OnSta(() =>
    {
        var app=WpfTestHost.Application;ConsoleThemeService.Apply(app.Resources,ConsoleThemeService.DefaultTheme);
        var statuses=new[]{Status("Todo sincronizado","Nebula Drift","Protección local verificada","Nube actualizada"),Status("Conflicto de partidas","Hollow Circuit","Revisión necesaria","Conflicto de partidas"),Status("Pendiente","Atlas Run: una aventura extraordinariamente larga para comprobar la lectura en televisión","Cambios locales pendientes","Sin conexión")};
        var shell=new ConsoleShellView{DataContext=new CopiesFixture(statuses)};var window=new Window{Width=1920,Height=1080,Content=shell,ShowActivated=false};window.Show();window.UpdateLayout();
        var copies=Assert.IsType<ListBox>(shell.FindName("CopiesList"));Assert.Equal(3,copies.Items.Count);copies.SelectedIndex=1;copies.UpdateLayout();var selected=Assert.IsType<ListBoxItem>(copies.ItemContainerGenerator.ContainerFromIndex(1));Assert.NotEqual(Brushes.Transparent,selected.Background);Assert.True(copies.ActualWidth>400);
        Assert.Equal(Visibility.Visible,Assert.IsType<Grid>(shell.FindName("CopiesView")).Visibility);Assert.Equal(Visibility.Collapsed,Assert.IsType<Border>(shell.FindName("CopiesEmptyState")).Visibility);Assert.NotNull(shell.FindName("CopiesCheckButton"));
        var design=Assert.IsType<Grid>(shell.FindName("DesignSurface"));foreach(var size in new[]{new Size(1280,720),new Size(1920,1080),new Size(3840,2160)}){window.Width=size.Width;window.Height=size.Height;window.UpdateLayout();Assert.Equal(1920,design.ActualWidth,1);Assert.Equal(1080,design.ActualHeight,1);Assert.True(copies.ActualWidth>400);}
        shell.DataContext=new CopiesFixture(statuses,true);window.UpdateLayout();Assert.Equal(2,copies.Items.Count);
        shell.DataContext=new CopiesFixture([],true);window.UpdateLayout();Assert.Empty(copies.Items);Assert.Equal(Visibility.Visible,Assert.IsType<Border>(shell.FindName("CopiesEmptyState")).Visibility);
        window.Close();
    });

    [Fact] public void CopiesNavigationVisitsEveryVisibleGameOnceInBothDirectionsAndKeepsSelection()=>OnSta(() =>
    {
        var app=WpfTestHost.Application;ConsoleThemeService.Apply(app.Resources,ConsoleThemeService.DefaultTheme);
        var statuses=Enumerable.Range(0,16).Select(index=>Status("Pendiente",$"Juego {index:00}")).ToArray();
        var fixture=new CopiesFixture(statuses,technical:true);fixture.SelectedSaveCloudItem=fixture.VisibleSaveCloudItems[0];var shell=new ConsoleShellView{DataContext=fixture};var window=new Window{Width=1280,Height=720,Content=shell,ShowActivated=false};window.Show();window.UpdateLayout();
        var technical=Assert.IsType<ScrollViewer>(shell.FindName("CopiesTechnicalScroll"));var technicalText=Assert.IsType<TextBlock>(shell.FindName("CopiesTechnicalText"));technicalText.Text=string.Join("\n",Enumerable.Repeat("Paquete remoto: pendiente de comprobación; conservar la copia local hasta finalizar.",40));
        foreach(var size in new[]{new Size(1280,720),new Size(1920,1080),new Size(3840,2160)})
        {
            window.Width=size.Width;window.Height=size.Height;window.UpdateLayout();
            Assert.True(technical.ScrollableHeight>0,$"{size}: visible={technical.IsVisible}, text={technicalText.Text.Length}, extent={technical.ExtentHeight}, viewport={technical.ViewportHeight}");
            shell.ScrollCopiesTechnical(1);technical.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.Background);Assert.True(technical.VerticalOffset>0,$"{size}: offset={technical.VerticalOffset}");
            technical.ScrollToEnd();technical.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.Background);Assert.Equal(technical.ScrollableHeight,technical.VerticalOffset,1);
            Assert.True(Assert.IsType<Button>(shell.FindName("CopiesTechnicalButton")).IsVisible);technical.ScrollToTop();
        }
        var list=Assert.IsType<ListBox>(shell.FindName("CopiesList"));var navigation=new ConsoleFullNavigation();navigation.Reset(ConsoleView.Copies);
        Assert.True(navigation.Move(ConsoleAction.Down,2,list.Items.Count));
        for(var index=0;index<list.Items.Count;index++)
        {
            Assert.Equal(ConsoleNavigationSurface.CopiesList,navigation.Surface);Assert.Equal(index,navigation.Index);
            shell.SelectCopiesItem(navigation.Index);Assert.Same(list.Items[index],list.SelectedItem);
            if(index<list.Items.Count-1)Assert.True(navigation.Move(ConsoleAction.Down,2,list.Items.Count));
        }
        for(var index=list.Items.Count-1;index>0;index--){Assert.True(navigation.Move(ConsoleAction.Up,2,list.Items.Count));shell.SelectCopiesItem(navigation.Index);Assert.Equal(index-1,navigation.Index);Assert.Same(list.Items[index-1],list.SelectedItem);}
        Assert.True(navigation.Move(ConsoleAction.Up,2,list.Items.Count));Assert.Equal(ConsoleNavigationSurface.CopiesFilters,navigation.Surface);
        Assert.True(navigation.Move(ConsoleAction.Down,2,list.Items.Count));Assert.Equal(0,navigation.Index);
        navigation.Move(ConsoleAction.Right,2,list.Items.Count,tertiaryCount:2);Assert.Equal(ConsoleNavigationSurface.CopiesDetails,navigation.Surface);
        navigation.Move(ConsoleAction.Down,2,list.Items.Count,tertiaryCount:2);navigation.Move(ConsoleAction.Down,2,list.Items.Count,tertiaryCount:2,technicalVisible:true);
        Assert.Equal(ConsoleNavigationSurface.CopiesTechnical,navigation.Surface);navigation.Move(ConsoleAction.Up,2,list.Items.Count,tertiaryCount:2);Assert.Equal(ConsoleNavigationSurface.CopiesDetails,navigation.Surface);
        window.Close();
    });

    [Fact] public void CopiesRealListFocusKeepsSecondGameVisibleWithoutJumpingScroll()=>OnSta(() =>
    {
        ConsoleThemeService.Apply(WpfTestHost.Application.Resources,ConsoleThemeService.DefaultTheme);
        var names=new[]{"ACE COMBAT","METAL GEAR","Project Cars","Red Dead Redemption","Yet Another Zombie Survivors"};
        var fixture=new CopiesFixture(names.Concat(Enumerable.Range(0,15).Select(index=>$"Otro juego {index}")) .Select(name=>Status("Pendiente",name)).ToArray());
        fixture.SelectedSaveCloudItem=fixture.VisibleSaveCloudItems[0];
        var shell=new ConsoleShellView{DataContext=fixture};var window=new Window{Width=1280,Height=720,Content=shell,ShowActivated=false};window.Show();window.UpdateLayout();
        var list=Assert.IsType<ListBox>(shell.FindName("CopiesList"));var navigation=new ConsoleFullNavigation();navigation.Reset(ConsoleView.Copies);
        navigation.Move(ConsoleAction.Down,2,list.Items.Count);
        var scroll=FindVisualChild<ScrollViewer>(list)!;var priorOffset=scroll.VerticalOffset;
        void Check(int index,string action)
        {
            shell.SelectCopiesItem(navigation.Index);shell.ApplySecondaryFocus(navigation,null!);Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.Background);
            var item=Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(index));var y=item.TranslatePoint(new Point(0,0),scroll).Y;
            var selected=Assert.IsType<ConsoleSaveCloudItem>(list.SelectedItem);
            Assert.Equal(names[index],selected.Game.Game.Name);Assert.Same(selected,fixture.SelectedSaveCloudItem);Assert.True(item.IsKeyboardFocusWithin,$"{action} {names[index]}: focus={Keyboard.FocusedElement}, offset={scroll.VerticalOffset}");
            Assert.True(y>=-1&&y+item.ActualHeight<=scroll.ViewportHeight+1,$"{action} {names[index]}: offset={priorOffset}->{scroll.VerticalOffset}, itemY={y}, height={item.ActualHeight}, viewport={scroll.ViewportHeight}");
            if(action=="abajo"&&index<3)Assert.True(scroll.VerticalOffset<item.ActualHeight,$"{action} {names[index]}: desplazamiento innecesario {scroll.VerticalOffset}");
            priorOffset=scroll.VerticalOffset;
        }
        for(var index=0;index<names.Length;index++){if(index>0)navigation.Move(ConsoleAction.Down,2,list.Items.Count);Check(index,"abajo");}
        for(var index=names.Length-2;index>=0;index--){navigation.Move(ConsoleAction.Up,2,list.Items.Count);Check(index,"arriba");}
        window.Close();
    });

    private static T? FindVisualChild<T>(DependencyObject root) where T:DependencyObject
    {for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var child=VisualTreeHelper.GetChild(root,i);if(child is T match)return match;if(FindVisualChild<T>(child) is{} nested)return nested;}return null;}

        private sealed class CopiesFixture(GameCloudStatus[] statuses,bool problems=false,bool technical=false):System.ComponentModel.INotifyPropertyChanged
    {
        private readonly ConsoleSaveCloudItem[] items=statuses.Select(value=>new ConsoleSaveCloudItem(new LibraryGameItem(new Game{Name=value.GameName},new GameInstallation{IsInstalled=true}),value,null,null,true)).ToArray();
        public ConsoleSaveCloudItem[] VisibleSaveCloudItems=>items.Where(value=>!problems||value.IsProblem).ToArray();
        private ConsoleSaveCloudItem? selectedSaveCloudItem;
        public ConsoleSaveCloudItem? SelectedSaveCloudItem{get=>selectedSaveCloudItem;set{selectedSaveCloudItem=value;PropertyChanged?.Invoke(this,new(nameof(SelectedSaveCloudItem)));PropertyChanged?.Invoke(this,new(nameof(HasSelectedSaveCloudItem)));}}
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        public bool IsSaveCloudEmpty=>VisibleSaveCloudItems.Length==0;public bool IsSaveCloudLoading=>false;public bool HasSaveCloudError=>false;public string? SaveCloudError=>null;public string SaveCloudEmptyMessage=>problems?"No hay problemas con tus partidas.":"No hay juegos en la biblioteca.";public bool ShowingCopyEntries=>!problems;public bool ShowingErrorEntries=>problems;public bool HasSelectedSaveCloudItem=>SelectedSaveCloudItem is not null;public bool CanOpenSelectedSaveCloudGame=>true;public bool ShowSaveTechnicalDetails=>technical;public string SaveProblemCountText=>$"{statuses.Count(value=>value.Overall!="Todo sincronizado")} problemas";public string SaveCloudHeaderStatus=>SaveProblemCountText;public string ProblemsTabText=>"PROBLEMAS · "+SaveProblemCountText;public string PendingOperationsText=>"Sin operaciones pendientes";public Brush CloudStatusBrush=>Brushes.YellowGreen;
        public bool IsBooting=>false;public bool IsCopies=>true;public bool IsLibrary=>false;public bool IsDetails=>false;public bool IsSearch=>false;public bool IsActivity=>false;public bool IsSettings=>false;public bool IsQuickMenu=>false;public bool IsIdle=>false;public bool IsCloudPanelOpen=>false;public bool IsGameDetailsVisible=>false;public bool IsAmbientFit=>false;public double BackgroundOpacity=>0;public double BackgroundBlur=>0;public double AmbientBackgroundBlur=>0;public double InterfaceScale=>1;public ICommand CopiesCommand=>new SyntheticCommand();public ICommand ErrorsCommand=>new SyntheticCommand();public ICommand BackCommand=>new SyntheticCommand();public ICommand CheckNowCommand=>new SyntheticCommand();public ICommand OpenSelectedSaveCloudGameCommand=>new SyntheticCommand();public ICommand ToggleSaveTechnicalDetailsCommand=>new SyntheticCommand();

    }

    private sealed class SyntheticCommand:ICommand{public bool CanExecute(object? parameter)=>true;public void Execute(object? parameter){}public event EventHandler? CanExecuteChanged{add{}remove{}}}
    private static GameCloudStatus Status(string overall,string game="Juego",string protection="Protección correcta",string cloud="Google Drive")=>new(Guid.NewGuid(),game,"Instalado",protection,cloud,"Automático",overall,true,false,false,false,null,null,RemoteProtocolVersion.ResilientPackageV2,LegacyMigrationState.ResilientActive);
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(AppRoot(),name));
    private static string AppRoot()=>Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","src","SynCore.App"));
    private static string RunGit(string arguments){var root=Path.GetFullPath(Path.Combine(AppRoot(),"..",".."));var start=new System.Diagnostics.ProcessStartInfo("git",arguments){WorkingDirectory=root,RedirectStandardOutput=true,UseShellExecute=false};using var process=System.Diagnostics.Process.Start(start)!;var output=process.StandardOutput.ReadToEnd();process.WaitForExit();return output;}
    private static void OnSta(Action action)=>WpfTestHost.Run(action);
}
