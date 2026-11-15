using SynCore.App.Services;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleExitShutdownSeparationV110Rc4Tests
{
    private static readonly string Codigo=FindCodigo();

    [Fact]
    public void ExitConsoleModeNeverShowsTheApplicationPendingDialog()
    {
        var durable=new[]{new CloudSyncOperation{Stage=CloudOperationStage.Started}};
        var console=ShellExitPolicy.Decide(ShellExitIntent.ExitConsoleMode,true,durable);
        Assert.False(console.ShowPendingDialog);Assert.Equal("Salir del modo consola",console.Title);Assert.DoesNotContain("Operaciones pendientes",console.Title);
        var shutdown=ShellExitPolicy.Decide(ShellExitIntent.ShutdownApplication,false,durable);
        Assert.True(shutdown.ShowPendingDialog);Assert.Equal("Operaciones pendientes",shutdown.Title);
        Assert.False(ShellExitPolicy.Decide(ShellExitIntent.ShutdownApplication,false,[]).ShowPendingDialog);
    }

    [Fact]
    public async Task ExitConsoleModeLeavesCloudProjectionAliveAndProgressing()
    {
        var center=new TransferCenterService();var operation=Guid.NewGuid();center.StartOrUpdate(operation,Guid.NewGuid(),"RDR2","Current / Previous",TransferStage.Uploading,10,100);
        var shutdown=new FakeShutdownService();var coordinator=new ConsolePowerCoordinator(()=>true,_=>Task.FromResult(true),shutdown);
        Assert.True(coordinator.TryBeginExitConfirmation());Assert.Equal(ConsolePowerResult.Completed,await coordinator.ConfirmExitAsync());Assert.Equal(0,shutdown.Requests);
        Assert.True(center.Current.HasBlockingWork);Assert.NotEqual("Todo sincronizado",center.Current.GlobalStatus);
        center.Report(operation,TransferStage.Uploading,65,100);Assert.Equal(65,center.Current.Operations.Single().BytesTransferred);Assert.True(center.Current.HasBlockingWork);
    }

    [Fact]
    public void ProductionRoutesKeepConsoleExitSeparateAndPreservePendingProjection()
    {
        var console=File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App","ConsoleShellWindow.xaml.cs"));var confirm=Slice(console,"private void ConfirmExitConsole()","private async void ExitOverlayAccept_Click");
        Assert.Contains("ShellExitIntent.ExitConsoleMode",confirm);Assert.DoesNotContain("Operaciones pendientes",confirm);Assert.DoesNotContain("Cerrar de todos modos",confirm);
        var main=File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App","MainWindow.xaml.cs"));var desktop=Slice(main,"private void ExitConsoleMode()","private void MinimizeConsoleToTray()");var realExit=Slice(main,"internal async Task<bool> ConfirmExitCompletelyAsync()","private async void ExitCompletely_Click");
        Assert.DoesNotContain("ExitCompletelyAsync",desktop);Assert.DoesNotContain("RequestShutdown",desktop);Assert.Contains("GetApplicationExitDecisionAsync",realExit);
        var app=File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App","App.xaml.cs"));var shutdown=Slice(app,"internal async Task<bool> ExitCompletelyAsync()","private static void CompleteUpdateHandshake");
        Assert.Contains("GetApplicationExitDecisionAsync",shutdown);Assert.Contains("RequestShutdown",shutdown);Assert.Contains("agentUi.RequestShutdown",shutdown);Assert.DoesNotContain("DeferRecoverableWorkForUpdate",shutdown);
        var viewModel=File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App","MainViewModel.cs"));var authority=Slice(viewModel,"internal async Task<ShellExitDecision> GetApplicationExitDecisionAsync","public void CancelSyncAtSafePoint");
        Assert.Contains("cloudState.GetIncompleteOperationsAsync",authority);Assert.DoesNotContain("transfers.Current",authority);
    }

    private sealed class FakeShutdownService:ISystemShutdownService
    {
        public int Requests{get;private set;}public Task<bool> RequestShutdownAsync(CancellationToken ct=default){Requests++;return Task.FromResult(true);}
    }
    private static string Slice(string value,string start,string end){var first=value.IndexOf(start,StringComparison.Ordinal);var last=value.IndexOf(end,first,StringComparison.Ordinal);Assert.True(first>=0&&last>first);return value[first..last];}
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
