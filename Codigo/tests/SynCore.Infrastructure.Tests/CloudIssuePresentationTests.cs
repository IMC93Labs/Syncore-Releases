using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SynCore.App;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class CloudIssuePresentationTests
{
    private static GameCloudStatus Status(string overall,bool uninstalled=false,bool migration=false,bool activate=false)=>new(Guid.NewGuid(),"Juego de prueba","Instalación vinculada","Partida local protegida","Nube resiliente activa","Motor resiliente activo",overall,!uninstalled,uninstalled,migration,activate,"C:\\Juegos ficticios\\Partida",null,RemoteProtocolVersion.ResilientPackageV2,LegacyMigrationState.ResilientActive){StatusDetails="Detalle completo de la incidencia. Las versiones se conservan."};

    [Theory]
    [InlineData("Todo sincronizado",false,false,CloudIssueAction.None)]
    [InlineData("Pendiente de vincular",true,false,CloudIssueAction.ConfigureInstallation)]
    [InlineData("Falta localizar el juego",true,false,CloudIssueAction.ConfigureInstallation)]
    [InlineData("Conflicto de partidas",true,true,CloudIssueAction.Repair)]
    [InlineData("Reparación de nube pendiente",false,true,CloudIssueAction.Repair)]
    [InlineData("Recuperación de historial pendiente",false,true,CloudIssueAction.Repair)]
    [InlineData("Partidas protegidas · Recuperación manual pendiente",true,true,CloudIssueAction.Repair)]
    [InlineData("Paquete pendiente de verificación",false,false,CloudIssueAction.VerifyPackage)]
    [InlineData("Protección local necesita revisión",false,true,CloudIssueAction.ConfigureProtection)]
    [InlineData("Sin conexión · Sincronización pendiente",false,false,CloudIssueAction.CheckConnection)]
    [InlineData("Sincronización pendiente",false,false,CloudIssueAction.None)]
    [InlineData("Juego en ejecución",false,false,CloudIssueAction.None)]
    public void RealIssuesAndExpectedStatesHaveDistinctActions(string overall,bool uninstalled,bool issue,CloudIssueAction action)
    {
        var row=new CloudGameIssueItem(Status(overall,uninstalled));Assert.Equal(issue,row.HasIssue);Assert.Equal(action,row.Action);
        Assert.False(row.HasIssue&&row.IsUninstalled);Assert.False(row.HasIssue&&row.IsPending);
    }
    [Fact] public void MigrationAndUnknownStatesCannotBeCountedAsHarmlessUninstalledGames()
    {
        var migration=new CloudGameIssueItem(Status("Pendiente de vincular",true,true));Assert.True(migration.HasIssue);Assert.False(migration.IsUninstalled);Assert.Equal(CloudIssueAction.ReviewMigration,migration.Action);
        Assert.Equal(CloudIssueAction.ActivateMigration,new CloudGameIssueItem(Status("Preparado para migrar",true,true,true)).Action);
        Assert.True(new CloudGameIssueItem(Status("Error nuevo no clasificado",true)).HasIssue);
    }
    [Fact] public void SummaryCountsEachGameOnceAndUpdatesWhenStatusesChange()
    {
        var vm=new MainViewModel(true);vm.CloudGames.Clear();var notifications=new List<string?>();vm.PropertyChanged+=(_,e)=>notifications.Add(e.PropertyName);
        vm.CloudGames.Add(Status("Todo sincronizado"));vm.CloudGames.Add(Status("Pendiente de vincular",true));vm.CloudGames.Add(Status("Paquete pendiente de verificación"));vm.CloudGames.Add(Status("Conflicto de partidas",true));
        Assert.Equal(new CloudIssueSummary(4,1,1,1,1,2),vm.CloudIssuesSummary);Assert.True(vm.CloudIssueGames[0].HasIssue);Assert.True(vm.CloudIssueGames[1].IsPending);
        Assert.Contains(nameof(MainViewModel.CloudIssueGames),notifications);Assert.Contains(nameof(MainViewModel.CloudIssuesSummary),notifications);
        vm.CloudGames[3]=vm.CloudGames[3] with{Overall="Todo sincronizado"};Assert.Equal(new CloudIssueSummary(4,0,1,1,2,2),vm.CloudIssuesSummary);
    }
    [Fact] public void SynchronisedGamesThatAreNotInstalledAreStillReportedAsNotInstalled()
    {
        var installed=Status("Todo sincronizado");var elsewhere=Status("Todo sincronizado",true);
        var row=new CloudGameIssueItem(elsewhere);Assert.True(row.IsHealthy);Assert.True(row.IsNotInstalledHere);Assert.Contains("no instalado en este equipo",row.Summary);
        Assert.DoesNotContain("no instalado",new CloudGameIssueItem(installed).Summary);
        var summary=CloudIssueSummary.From(new[]{installed,elsewhere});Assert.Equal(new CloudIssueSummary(2,0,0,0,2,1),summary);
        Assert.Equal("2 juegos · 0 incidencias · 0 pendientes · 2 correctos · 1 sin instalar en este equipo (no es un error)",summary.Text);
    }
    [Fact] public void WizardReviewShowsTheLauncherWhenNoExecutableWasIdentified()
    {
        var shortcut=new GameInstallation{LaunchPath=@"C:\Accesos ficticios\Juego.lnk",ShortcutPath=@"C:\Accesos ficticios\Juego.lnk"};
        var text=AddGameWizardWindow.ReviewLaunchText(shortcut);Assert.Contains("Juego.lnk",text);Assert.Contains("no identificado",text);
        Assert.DoesNotContain("se ha leído",AddGameWizardWindow.ReviewNoticeFor(shortcut));
        var resolved=new GameInstallation{ResolvedExecutablePath=@"C:\Juegos ficticios\juego.exe",LaunchPath=shortcut.LaunchPath};
        Assert.Equal(@"Ejecutable: C:\Juegos ficticios\juego.exe",AddGameWizardWindow.ReviewLaunchText(resolved));
        Assert.Contains("se ha leído",AddGameWizardWindow.ReviewNoticeFor(resolved));
        Assert.Contains("se localizará después",AddGameWizardWindow.ReviewLaunchText(new GameInstallation()));
    }
    [Fact] public void CloudActionsCanFindUninstalledGamesEvenWhenLibraryIsFiltered()
    {
        var vm=new MainViewModel(true){LibraryFilter="Instalados",SearchText="Otro juego"};
        var game=new LibraryGameItem(new Game{Name="Juego no instalado"},null);
        typeof(MainViewModel).GetField("cloudIssueLibraryItems",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.SetValue(vm,new[]{game});
        Assert.Empty(vm.LibraryGames);Assert.Same(game,vm.FindCloudIssueGame(game.Game.Id));
        Assert.Equal("Instalados",vm.LibraryFilter);Assert.Equal("Otro juego",vm.SearchText);
    }
    [Fact] public void CloudHasItsOwnSidebarEntryThatOpensAndMarksTheCloudPage()=>WpfTestHost.Run(()=>
    {
        var vm=new MainViewModel(true);var window=new MainWindow(vm,true);
        try
        {
            window.Show();window.UpdateLayout();
            var entry=Assert.IsType<System.Windows.Controls.Primitives.ToggleButton>(window.FindName("PcCloudNavigation"));
            vm.CurrentPage="Library";window.UpdateLayout();Assert.False(entry.IsChecked);
            Assert.Equal("Sync",entry.CommandParameter);entry.Command.Execute(entry.CommandParameter);window.UpdateLayout();
            Assert.True(vm.IsSync);Assert.True(entry.IsChecked);Assert.False(vm.IsSettingsGroup);
        }
        finally{window.Close();}
    });
    [Theory] [InlineData(960,640,1d)] [InlineData(1440,900,1.25d)] [InlineData(1920,1080,1.5d)]
    public void CompactRowsKeepActionsAndCollapsibleDetailsInsideScrollableViewport(double width,double height,double scale)=>WpfTestHost.Run(()=>
    {
        var vm=new MainViewModel(true);vm.CloudGames.Clear();vm.CloudGames.Add(Status("Conflicto de partidas"));vm.CloudGames.Add(Status("Paquete pendiente de verificación"));
        for(var i=0;i<10;i++)vm.CloudGames.Add(Status("Pendiente de vincular",true) with{GameName=$"Juego sin instalar {i+1}"});
        typeof(MainViewModel).GetProperty(nameof(MainViewModel.GoogleDriveStatus))!.SetValue(vm,new GoogleDriveAccountStatus(GoogleDriveConnectionState.Connected,"Conexión verificada",EmailAddress:"cuenta.ficticia@example.test"));
        var window=new MainWindow(vm,true){Width=width,Height=height};
        try
        {
            ((FrameworkElement)window.Content).LayoutTransform=new ScaleTransform(scale,scale);vm.CurrentPage="Sync";window.Show();window.UpdateLayout();
            var summary=Assert.IsType<TextBlock>(window.FindName("SyncIssueSummary"));Assert.Equal(vm.CloudIssuesSummary.Text,summary.Text);
            var list=Assert.IsType<ItemsControl>(window.FindName("SyncGameList"));Assert.Equal(12,list.Items.Count);Assert.True(((CloudGameIssueItem)list.Items[0]).HasIssue);
            foreach(var card in Descendants<Border>(list).Where(value=>value.Name=="CloudIssueCard"))
            {
                Assert.InRange(card.ActualHeight,50,220);
                var details=Assert.Single(Descendants<Expander>(card));Assert.False(details.IsExpanded);
                var button=Descendants<Button>(card).First(value=>value.IsVisible);
                var location=button.TranslatePoint(new Point(),card);Assert.True(location.X>=0);Assert.True(location.X+button.ActualWidth<=card.ActualWidth+1);
            }
            var first=Descendants<Expander>(list).First();first.IsExpanded=true;window.UpdateLayout();Assert.Contains(Descendants<TextBlock>(first),label=>label.IsVisible&&label.Text.Contains("Detalle completo"));first.IsExpanded=false;
            var scroll=Assert.IsType<ScrollViewer>(window.FindName("SyncContentScroll"));scroll.ScrollToBottom();window.UpdateLayout();Assert.InRange(scroll.ScrollableHeight-scroll.VerticalOffset,0,1);scroll.ScrollToTop();window.UpdateLayout();
            var output=Environment.GetEnvironmentVariable("SYNCORE_CLOUD_LAYOUT_OUTPUT");
            if(!string.IsNullOrWhiteSpace(output))
            {
                Directory.CreateDirectory(output);var bitmap=new RenderTargetBitmap((int)window.ActualWidth,(int)window.ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(window);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(Path.Combine(output,$"cloud-{width}-{height}-{scale}.png"));encoder.Save(file);
            }
        }
        finally{window.Close();}
    });
    private static IEnumerable<T> Descendants<T>(DependencyObject root)where T:DependencyObject
    {for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){var child=VisualTreeHelper.GetChild(root,i);if(child is T value)yield return value;foreach(var nested in Descendants<T>(child))yield return nested;}}
}
