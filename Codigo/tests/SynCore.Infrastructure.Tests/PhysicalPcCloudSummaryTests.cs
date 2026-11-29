using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using SynCore.App;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class PhysicalPcCloudSummaryTests
{
    [Theory]
    [InlineData("Pendiente de vincular","Paquete remoto pendiente de verificar")]
    [InlineData("Falta localizar el juego","Paquete remoto pendiente de verificar")]
    [InlineData("Pendiente de vincular","Nube resiliente activa")]
    [InlineData("Falta localizar el juego","Nube resiliente activa")]
    public void HealthyLocalGamesKeepTheActualFooterGreenWhenOtherGamesAreNotInstalled(string uninstalledStatus,string cloud)=>WpfTestHost.Run(()=>
    {
        var vm=Model();vm.CloudGames.Add(Healthy("Local A"));vm.CloudGames.Add(Healthy("Local B"));
        AddUninstalled(vm,uninstalledStatus,cloud);
        Assert.Equal(new CloudIssueSummary(14,0,12,0,2,12),vm.CloudIssuesSummary);
        var window=new MainWindow(vm,true);
        try
        {
            AssertFooter(window,"Comprobación correcta","#BBFA18");
            foreach(var row in vm.CloudIssueGames.Where(row=>row.IsUninstalled))
            {
                Assert.Equal(uninstalledStatus,row.Status.Overall);Assert.False(row.IsHealthy);Assert.False(row.HasIssue);
                Assert.Equal("#9FAEB5",row.Accent);Assert.Equal(CloudIssueAction.ConfigureInstallation,row.Action);
            }
        }
        finally{window.Close();}
    });

    [Theory]
    [InlineData("Paquete pendiente de verificación","Verificación pendiente")]
    [InlineData("Sincronización pendiente","Sincronización pendiente")]
    [InlineData("Sin conexión · Sincronización pendiente","Sincronización pendiente")]
    public void UninstalledCatalogRowsCannotHideAnInstalledGamesRealPendingWork(string state,string expected)=>WpfTestHost.Run(()=>
    {
        var vm=Model();AddUninstalled(vm);vm.CloudGames.Add(Healthy("Local pendiente") with{Overall=state});
        var window=new MainWindow(vm,true);
        try{AssertFooter(window,expected,"#9FAEB5");Assert.Equal(1,vm.CloudIssuesSummary.Pending);}
        finally{window.Close();}
    });

    [Theory]
    [InlineData("Conflicto de partidas")]
    [InlineData("Reparación de nube pendiente")]
    [InlineData("Protección local necesita revisión")]
    [InlineData("Estado desconocido que no se puede dar por correcto")]
    public void AnActualIssueRemainsRedBesideHealthyAndUninstalledGames(string issue)=>WpfTestHost.Run(()=>
    {
        var vm=Model();AddUninstalled(vm);vm.CloudGames.Add(Healthy("Local correcto"));vm.CloudGames.Add(Healthy("Local con incidencia") with{Overall=issue});
        var window=new MainWindow(vm,true);
        try{AssertFooter(window,"Se necesita atención","#F36B74");Assert.Equal(1,vm.CloudIssuesSummary.Issues);}
        finally{window.Close();}
    });

    [Theory]
    [InlineData("Pendiente de vincular")]
    [InlineData("Falta localizar el juego")]
    public void CatalogOnlyWithoutAnyVerifiedLocalGameStillDoesNotClaimACompletedCheck(string state)=>WpfTestHost.Run(()=>
    {
        var vm=Model();AddUninstalled(vm,state);var window=new MainWindow(vm,true);
        try{AssertFooter(window,"Pendiente de vincular","#9FAEB5");Assert.Equal(0,vm.CloudIssuesSummary.Healthy);}
        finally{window.Close();}
    });

    [Fact]
    public void LoadingAndEmptyCatalogDoNotClaimSuccessfulGameChecks()=>WpfTestHost.Run(()=>
    {
        var empty=Model();var emptyWindow=new MainWindow(empty,true);
        try{AssertFooter(emptyWindow,"Comprobación pendiente","#9FAEB5");}finally{emptyWindow.Close();}
        var busy=Model();busy.CloudGames.Add(Healthy("Local"));AddUninstalled(busy);
        typeof(MainViewModel).GetProperty(nameof(MainViewModel.IsLibraryLoading))!.SetValue(busy,true);
        var busyWindow=new MainWindow(busy,true);
        try{AssertFooter(busyWindow,"Comprobando…","#9FAEB5");}finally{busyWindow.Close();}
    });

    [Fact]
    public void AStorageOnlyRowWhichIsNotClassifiedAsUninstalledKeepsItsOwnPendingStatus()=>WpfTestHost.Run(()=>
    {
        var vm=Model();vm.CloudGames.Add(Healthy("Local"));vm.CloudGames.Add(Uninstalled("Catálogo sin vinculación") with{CanLinkInstallation=false});
        Assert.Equal(1,vm.CloudIssuesSummary.Pending);var window=new MainWindow(vm,true);
        try{AssertFooter(window,"Pendiente de vincular","#9FAEB5");}finally{window.Close();}
    });

    [Fact]
    public void FooterRecomputesFromCollectionChangesWithoutChangingPerGameLinkingState()=>WpfTestHost.Run(()=>
    {
        var vm=Model();AddUninstalled(vm);vm.CloudGames.Add(Healthy("Local"));var window=new MainWindow(vm,true);
        try
        {
            AssertFooter(window,"Comprobación correcta","#BBFA18");
            vm.CloudGames[^1]=vm.CloudGames[^1] with{Overall="Sincronización pendiente"};AssertFooter(window,"Sincronización pendiente","#9FAEB5");
            vm.CloudGames[^1]=vm.CloudGames[^1] with{Overall="Conflicto de partidas"};AssertFooter(window,"Se necesita atención","#F36B74");
            vm.CloudGames[^1]=vm.CloudGames[^1] with{Overall="Todo sincronizado"};AssertFooter(window,"Comprobación correcta","#BBFA18");
            vm.CloudGames.RemoveAt(vm.CloudGames.Count-1);AssertFooter(window,"Pendiente de vincular","#9FAEB5");
            Assert.All(vm.CloudIssueGames,row=>Assert.True(row.IsUninstalled));
        }
        finally{window.Close();}
    });

    private static MainViewModel Model()
    {
        var vm=new MainViewModel(true);typeof(MainViewModel).GetProperty(nameof(MainViewModel.IsLibraryLoading))!.SetValue(vm,false);
        typeof(MainViewModel).GetProperty(nameof(MainViewModel.GoogleDriveStatus))!.SetValue(vm,new GoogleDriveAccountStatus(GoogleDriveConnectionState.Connected,"Conexión sintética verificada"));return vm;
    }
    private static void AddUninstalled(MainViewModel vm,string state="Pendiente de vincular",string cloud="Paquete remoto pendiente de verificar")
    {for(var i=0;i<12;i++)vm.CloudGames.Add(Uninstalled("Remoto "+i) with{Overall=state,Cloud=cloud});}
    private static GameCloudStatus Healthy(string name)=>new(Guid.NewGuid(),name,"Instalación vinculada","Partida local protegida","Nube resiliente activa","Motor resiliente activo","Todo sincronizado",true,false,false,false,null,null,RemoteProtocolVersion.ResilientPackageV2,LegacyMigrationState.ResilientActive);
    private static GameCloudStatus Uninstalled(string name)=>new(Guid.NewGuid(),name,"No instalado en este equipo","Sin partida local en este equipo","Paquete remoto pendiente de verificar","Se comprobará al vincular la instalación","Pendiente de vincular",false,true,false,false,null,null,RemoteProtocolVersion.ResilientPackageV2,LegacyMigrationState.LegacyUnknown);
    private static void AssertFooter(MainWindow window,string expected,string color)
    {
        Assert.Equal(expected,Assert.IsType<TextBlock>(window.FindName("PcCloudSummary")).Text);
        var indicator=Assert.IsType<Ellipse>(window.FindName("PcCloudIndicator"));Assert.Equal((Color)ColorConverter.ConvertFromString(color),Assert.IsType<SolidColorBrush>(indicator.Fill).Color);
    }
}
