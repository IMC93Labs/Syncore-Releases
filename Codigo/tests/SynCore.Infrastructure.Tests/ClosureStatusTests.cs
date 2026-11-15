using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ClosureStatusTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-closure-status-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact]
    public async Task BlockedCurrentLocalGenerationIsAnIssueWithItsCauseRatherThanAnAutomaticRetry()
    {
        var f=await Create();await PendingGeneration(f,"pending");
        await f.Cloud.UpsertOperationAsync(Operation(f,"pending",CloudOperationStage.Blocked,"La identidad remota fue retirada; la partida local se conserva."));
        Assert.Empty(await f.Cloud.GetIncompleteOperationsAsync());
        var status=Assert.Single(await f.Status.GetAllAsync());
        Assert.Equal("Revisión de partidas pendiente",status.Overall);Assert.Contains("identidad remota fue retirada",status.StatusDetails);
        Assert.DoesNotContain("reintentará automáticamente",status.StatusDetails);
    }

    [Fact]
    public async Task ResolvedHistoricalBlockDoesNotMakeAHealthyCurrentGenerationLookBroken()
    {
        var f=await Create();await f.Cloud.UpsertOperationAsync(Operation(f,"old",CloudOperationStage.Blocked,"Bloqueo histórico"));
        var status=Assert.Single(await f.Status.GetAllAsync());Assert.Equal("Todo sincronizado",status.Overall);Assert.DoesNotContain("Bloqueo histórico",status.StatusDetails);
    }

    [Fact]
    public async Task AHistoricalBlockCannotReplaceANewerPendingGenerationOrItsCause()
    {
        var f=await Create();await PendingGeneration(f,"new");
        await f.Cloud.UpsertOperationAsync(Operation(f,"old",CloudOperationStage.Blocked,"Bloqueo histórico"));
        await f.Cloud.UpsertOperationAsync(Operation(f,"new",CloudOperationStage.Interrupted,"Red desconectada"));
        var status=Assert.Single(await f.Status.GetAllAsync());Assert.Equal("Sincronización pendiente",status.Overall);
        Assert.Contains("Red desconectada",status.StatusDetails);Assert.DoesNotContain("Bloqueo histórico",status.StatusDetails);
    }

    [Fact]
    public async Task AResolvedHistoricalBlockCannotReappearWhenPlayingTheChosenPayloadAgain()
    {
        var f=await Create();f.Set.State=CloudEngineState.Playing;f.Set.HasLocalChanges=true;f.Set.ActiveSessionId=Guid.NewGuid();
        f.Set.LocalHeadCommitId="old-commit";f.Set.LocalHeadPackageId=f.Set.CurrentPackageId;await f.Cloud.UpsertSaveSetAsync(f.Set);
        var operation=Operation(f,"old",CloudOperationStage.Blocked,"Bloqueo ya resuelto");operation.PackageId=f.Set.CurrentPackageId;await f.Cloud.UpsertOperationAsync(operation);
        var status=Assert.Single(await f.Status.GetAllAsync());Assert.Equal("Juego en ejecución",status.Overall);Assert.DoesNotContain("Bloqueo ya resuelto",status.StatusDetails);
    }

    [Fact]
    public async Task ABlockedOperationFromAnotherSaveSetCannotBecomeThisGamesIssue()
    {
        var f=await Create();await PendingGeneration(f,"pending");
        var operation=Operation(f,"pending",CloudOperationStage.Blocked,"Otra partida");operation.SaveSetId=Guid.NewGuid();await f.Cloud.UpsertOperationAsync(operation);
        var status=Assert.Single(await f.Status.GetAllAsync());Assert.Equal("Sincronización pendiente",status.Overall);Assert.DoesNotContain("Otra partida",status.StatusDetails);
    }

    [Theory]
    [InlineData(CloudEngineState.InterruptedSession,true)]
    [InlineData(CloudEngineState.InterruptedSession,false)]
    [InlineData(CloudEngineState.DownloadPending,false)]
    [InlineData(CloudEngineState.ApplyingDownload,false)]
    [InlineData(CloudEngineState.PackagePending,false)]
    [InlineData(CloudEngineState.CleanupPending,false)]
    public async Task PersistedRecoveryWorkIsNotPresentedAsAnActiveGameOrAHealthyIdleEngine(CloudEngineState state,bool sessionReference)
    {
        var f=await Create();f.Set.State=state;f.Set.ActiveSessionId=sessionReference?Guid.NewGuid():null;await f.Cloud.UpsertSaveSetAsync(f.Set);
        var status=Assert.Single(await f.Status.GetAllAsync());Assert.Equal("Sincronización pendiente",status.Overall);
        Assert.DoesNotContain("al cerrar el juego",status.StatusDetails);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnActualPlayingStateKeepsThePlayingPresentation(bool sessionReference)
    {
        var f=await Create();f.Set.State=CloudEngineState.Playing;f.Set.ActiveSessionId=sessionReference?Guid.NewGuid():null;await f.Cloud.UpsertSaveSetAsync(f.Set);
        var status=Assert.Single(await f.Status.GetAllAsync());Assert.Equal("Juego en ejecución",status.Overall);Assert.Contains("al cerrar el juego",status.StatusDetails);
    }

    [Theory]
    [InlineData("game")]
    [InlineData("set")]
    public async Task AVerifiedPackageFromAnotherIdentityCannotConfirmThisGameAsFullySynced(string identity)
    {
        var f=await Create();var package=(await f.Cloud.GetPackageAsync(f.Set.CurrentPackageId!))!;
        if(identity=="game")package.GameId=Guid.NewGuid();else package.SaveSetId=Guid.NewGuid();
        await f.Cloud.UpsertPackageAsync(package);
        Assert.Equal("Paquete pendiente de verificación",Assert.Single(await f.Status.GetAllAsync()).Overall);
    }

    private static async Task PendingGeneration(Fixture f,string name)
    {
        f.Set.HasLocalChanges=true;f.Set.State=CloudEngineState.PackagePending;f.Set.LocalHeadCommitId=name+"-commit";f.Set.LocalHeadPackageId=name+"-package";
        await f.Cloud.UpsertSaveSetAsync(f.Set);
    }
    private static CloudSyncOperation Operation(Fixture f,string name,CloudOperationStage stage,string error)=>new()
    {OperationId=Guid.NewGuid(),GameId=f.Game.Id,SaveSetId=f.Set.Id,Stage=stage,CommitId=name+"-commit",PackageId=name+"-package",GenerationSequence=2,Sequence=1,Error=error};

    private async Task<Fixture> Create()
    {
        var paths=new AppPaths(false,root,deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var database=new SqliteDatabase(paths);await database.InitializeAsync();
        var cloud=new CloudStateRepository(database);var games=new GameRepository(database);var installations=new GameInstallationRepository(database);var profiles=new SaveProfileRepository(database);
        var game=new Game{Name="Juego de cierre"};await games.UpsertAsync(game);
        var executable=Path.Combine(root,"synthetic-game.exe");await File.WriteAllBytesAsync(executable,[1]);
        await installations.UpsertAsync(new(){GameId=game.Id,DeviceId=paths.CurrentDeviceId,IsInstalled=true,ExecutablePath=executable,ExecutableExists=true});
        var active=Directory.CreateDirectory(Path.Combine(root,"active")).FullName;await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"progress");
        var set=new GameSaveSet{Id=CloudIdentity.SaveSetId(game.Id),GameId=game.Id,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.Synced,
            CurrentCommitId="current-commit",CurrentPackageId="current-package",HasValidLocalCopy=true,RemoteProtocolVersion=RemoteProtocolVersion.ResilientPackageV2,
            LegacyMigrationState=LegacyMigrationState.ResilientActive,ResilientActivationVerified=true,Sources=[new(){SaveSetId=CloudIdentity.SaveSetId(game.Id),OriginalPath=active,ActivePath=active,Verified=true}]};
        await cloud.UpsertSaveSetAsync(set);await cloud.UpsertPackageAsync(new(){PackageId=set.CurrentPackageId,GameId=game.Id,SaveSetId=set.Id,Verified=true});
        return new(paths,cloud,game,set,new(games,installations,profiles,cloud,paths));
    }
    private sealed record Fixture(AppPaths Paths,CloudStateRepository Cloud,Game Game,GameSaveSet Set,GameCloudStatusService Status);
}
