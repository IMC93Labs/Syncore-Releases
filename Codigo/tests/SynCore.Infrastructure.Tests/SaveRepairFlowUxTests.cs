using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SaveRepairFlowUxTests
{
    [Fact]
    public void DesktopRepairFlowUsesOnePresentationAndOneCoordinatedOperationPerGame()
    {
        var app=Path.Combine(FindCodigo(),"src","SynCore.App");var window=File.ReadAllText(Path.Combine(app,"MainWindow.xaml.cs"));var model=File.ReadAllText(Path.Combine(app,"MainViewModel.cs"));
        Assert.Contains("TryBeginRepairPresentation(item.Game.Id)",window);Assert.Contains("finally{ViewModel.EndRepairPresentation(item.Game.Id);}",window);Assert.Contains("repairButton.IsEnabled=false",window);Assert.Contains("RepairSynchronizationAsync(item.Game.Id)",window);Assert.Contains("ViewModel.RepairCompletionMessage",window);
        Assert.DoesNotContain("Ya hay otra operación de nube para este juego",window);Assert.DoesNotContain("No se encontró un conflicto de nube resoluble",window);
        Assert.Contains("SaveRepairOperationCoordinator",model);Assert.Contains("CoordinateRepairAsync",model);Assert.Contains("Comprobando partidas…",model);Assert.Contains("Corrigiendo historial…",model);
    }

    [Fact]
    public void RepairCompletionDoesNotClaimRemoteSynchronizationWhenDriveIsOffline()
    {
        var model=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App","MainViewModel.cs"));
        Assert.Contains("public string RepairCompletionMessage=>IsGoogleDriveConnected?\"Partidas reparadas y sincronizadas.\":\"Partidas reparadas localmente.\"",model);
        Assert.Contains("Status=result.Success?RepairCompletionMessage:result.Message;",model);
    }

    [Fact]
    public async Task EngineWaitsForOwnNonCriticalWorkInsteadOfEmittingContradictoryBusyMessage()
    {
        var coordinator=new SynCore.App.Services.SaveRepairOperationCoordinator();var game=Guid.NewGuid();var starts=0;
        var priorCompletion=new TaskCompletionSource<SynCore.Core.CloudEngineResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<SynCore.Core.CloudEngineResult> StartExistingWork(){starts++;return priorCompletion.Task;}

        var existing=coordinator.JoinOrStartAsync(game,StartExistingWork);
        var repair=coordinator.JoinOrStartAsync(game,StartExistingWork);

        Assert.Same(existing,repair);Assert.Equal(1,starts);Assert.False(repair.IsCompleted);
        priorCompletion.SetResult(new(true,SynCore.Core.CloudEngineState.Synced,"Partidas reparadas y sincronizadas.",true));
        var result=await repair;
        Assert.True(result.Success,result.Message);Assert.Equal(SynCore.Core.CloudEngineState.Synced,result.State);Assert.Equal(1,starts);
        Assert.DoesNotContain("ocupad",result.Message,StringComparison.OrdinalIgnoreCase);
    }

    private static string FindCodigo()
    {
        var current=new DirectoryInfo(AppContext.BaseDirectory);while(current is not null){var candidate=Path.Combine(current.FullName,"Codigo");if(Directory.Exists(candidate))return candidate;current=current.Parent;}throw new DirectoryNotFoundException("Codigo");
    }
}
