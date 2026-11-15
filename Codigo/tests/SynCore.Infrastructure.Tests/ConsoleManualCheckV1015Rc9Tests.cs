using SynCore.App;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleManualCheckV1015Rc9Tests
{
    [Fact]
    public void CheckingAppearsOnlyWhileRealWorkIsActiveAndNeverOverridesTransfersOrErrors()
    {
        var clean=new[]{Status("Todo sincronizado")};
        Assert.Equal("Comprobando partidas…",ConsoleSyncStatusPresentation.Create(TransferCenterSnapshot.Empty,clean,true,true).Text);
        Assert.Equal("Todo sincronizado",ConsoleSyncStatusPresentation.Create(TransferCenterSnapshot.Empty,clean,true,false).Text);
        Assert.Equal("Subiendo partidas…",ConsoleSyncStatusPresentation.Create(Snapshot(TransferStage.Uploading),clean,true,true).Text);
        Assert.Equal("1 error de sincronización",ConsoleSyncStatusPresentation.Create(Snapshot(TransferStage.Error,"fallo"),clean,true,true).Text);
        Assert.Equal("Conflicto de partidas",ConsoleSyncStatusPresentation.Create(TransferCenterSnapshot.Empty,[Status("Conflicto de partidas")],true,true).Text);
    }

    [Fact]
    public void ManualCheckPublishesBusyBeforeAwaitAndClearsItInFinallyWithoutArtificialDelay()
    {
        var source=AppFile("ConsoleShellViewModel.cs");var method=Slice(source,"private async Task CheckNowAsync()","private async Task TestMusicAsync()");
        Assert.Contains("isCheckingPartidas=true;NotifyCloudStateChanged()",method);Assert.Contains("finally{isCheckingPartidas=false;NotifyCloudStateChanged();}",method);Assert.Contains("await source.TestGoogleDriveAsync()",method);Assert.Contains("await source.VerifyPendingCloudPackagesAsync()",method);Assert.Contains("await source.RefreshAsync()",method);Assert.DoesNotContain("Task.Delay",method);Assert.DoesNotContain("Thread.Sleep",method);
    }

    private static TransferCenterSnapshot Snapshot(TransferStage stage,string? error=null){var operation=new TransferOperationSnapshot(Guid.NewGuid(),Guid.NewGuid(),"Juego","Current",stage,Error:error);return new([operation],operation.StageText,true,true,stage==TransferStage.Error,1);}
    private static GameCloudStatus Status(string overall)=>new(Guid.NewGuid(),"Juego","Instalado","Protección correcta","Google Drive","Automático",overall,true,false,false,false,null,null,RemoteProtocolVersion.ResilientPackageV2,LegacyMigrationState.ResilientActive);
    private static string AppFile(string name)=>File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App",name));
    private static string Slice(string value,string start,string end){var begin=value.IndexOf(start,StringComparison.Ordinal);var finish=value.IndexOf(end,begin,StringComparison.Ordinal);Assert.True(begin>=0&&finish>begin);return value[begin..finish];}
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
