using SynCore.App;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class GameHealthProjectionRc5Tests : IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-health-projection-rc5",Guid.NewGuid().ToString("N"));

    [Fact]
    public void CompletedTransferRequestsOneHealthRefreshForItsGame()
    {
        var gameId=Guid.NewGuid();var operationId=Guid.NewGuid();var tracker=new CloudHealthRefreshTracker();
        var pending=new TransferCenterSnapshot([new(operationId,gameId,"RDR2","Current / Previous",TransferStage.Uploading)],"Sincronizando",true,true,false,1);
        Assert.Empty(tracker.Observe(pending));
        Assert.Equal([gameId],tracker.Observe(TransferCenterSnapshot.Empty));
        Assert.Empty(tracker.Observe(TransferCenterSnapshot.Empty));
    }

    [Fact]
    public void ConsoleCardAutomaticallyListensForAHealthyLibraryReplacement()
    {
        var game=new Game{Name="Red Dead Redemption 2"};var needsRepair=Item(game,CloudEngineState.NeedsAttention,SaveHealthState.RequiresAttention);var healthy=Item(game,CloudEngineState.Synced,SaveHealthState.ProtectionCorrect);
        Assert.True(needsRepair.RequiresReview);Assert.False(healthy.RequiresReview);Assert.Equal(SaveHealthState.ProtectionCorrect,healthy.SaveHealthState);
        var source=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App","ConsoleShellViewModel.cs"));
        Assert.Contains("source.LibraryGames.CollectionChanged+=LibraryGamesChanged",source);Assert.Contains("if(e.Action!=NotifyCollectionChangedAction.Replace)return",source);Assert.Contains("BuildCarousel()",source);Assert.Contains("source.LibraryGames.CollectionChanged-=LibraryGamesChanged",source);
    }

    [Fact]
    public void ConsoleCardKeepsARealConflictInNeedsRepairState()
    {
        var game=new Game{Name="Red Dead Redemption 2"};var conflict=Item(game,CloudEngineState.Conflict,SaveHealthState.RequiresAttention);
        Assert.True(conflict.RequiresReview);Assert.Equal("Necesita revisión",conflict.HumanStatus);Assert.Contains("Conflicto",conflict.SaveHealthText);
    }

    private static LibraryGameItem Item(Game game,CloudEngineState cloudState,SaveHealthState healthState)
    {
        var installation=new GameInstallation{GameId=game.Id,DeviceId=Guid.NewGuid(),IsInstalled=true,ExecutablePath=@"C:\Games\RDR2.exe",ExecutableExists=true};
        var saveSet=new GameSaveSet{GameId=game.Id,DeviceId=installation.DeviceId,State=cloudState};
        var health=new SaveHealthResult(game.Id,healthState,"Estado probado",@"C:\Saves\RDR2",@"C:\Cache\RDR2",@"C:\Cache\RDR2",healthState!=SaveHealthState.ProtectionCorrect,cloudState.ToString());
        return new(game,installation,saveSet:saveSet,hasSavePath:true,isDriveConnected:true,saveHealthResult:health);
    }

    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}
    private static string FindCodigo(){var current=new DirectoryInfo(AppContext.BaseDirectory);while(current is not null){if(File.Exists(Path.Combine(current.FullName,"SynCore.sln")))return current.FullName;current=current.Parent;}throw new DirectoryNotFoundException("No se encontró Codigo.");}
}
