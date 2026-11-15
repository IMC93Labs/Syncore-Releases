using SynCore.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ActivationPhase313Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v0313-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact] public async Task SchemaNinePersistsProtocolAndNeverPromotesLegacySynced()
    {
        var fixture=await CreateAsync("schema");await using var connection=fixture.Database.CreateConnection();await connection.OpenAsync();var command=connection.CreateCommand();command.CommandText="SELECT MAX(Version) FROM SchemaMigrations";Assert.Equal(10,Convert.ToInt32(await command.ExecuteScalarAsync()));command.CommandText="SELECT COUNT(*) FROM pragma_table_info('GameSaveSets') WHERE name IN ('RemoteProtocolVersion','LegacyMigrationState','ResilientActivationVerified','Revision')";Assert.Equal(4,Convert.ToInt32(await command.ExecuteScalarAsync()));
        var game=new Game{Name="Legacy"};await fixture.Games.UpsertAsync(game);var active=Directory.CreateDirectory(Path.Combine(root,"schema-active")).FullName;var set=new GameSaveSet{GameId=game.Id,DeviceId=fixture.Paths.CurrentDeviceId,State=CloudEngineState.Synced,RemoteProtocolVersion=RemoteProtocolVersion.LegacyGenerationV1,LegacyMigrationState=LegacyMigrationState.LegacyDetected,ResilientActivationVerified=false,Sources=[new SaveSource{OriginalPath=active,ActivePath=active,Verified=true,LegacySaveProfileId=Guid.NewGuid()}]};await fixture.Cloud.UpsertSaveSetAsync(set);var loaded=await fixture.Cloud.GetSaveSetAsync(game.Id,fixture.Paths.CurrentDeviceId);Assert.False(loaded!.ResilientActivationVerified);Assert.Equal(RemoteProtocolVersion.LegacyGenerationV1,loaded.RemoteProtocolVersion);
    }

    [Fact] public async Task LegacySyncedUiIsHonestUntilAllResilientProofsExist()
    {
        var fixture=await CreateAsync("status");var game=new Game{Name="Juego de prueba GameSync"};await fixture.Games.UpsertAsync(game);var active=Directory.CreateDirectory(Path.Combine(root,"status-active")).FullName;var profile=new SaveProfile{GameId=game.Id,DeviceId=fixture.Paths.CurrentDeviceId,OriginalPathTemplate=active,LocalCachePath=active,JunctionStatus="Active",SyncStatus=SaveSyncState.Synced.ToString(),RepositoryPath="Game Sync Hub Server/Juegos/Juego de prueba GameSync/Partida principal"};await fixture.Profiles.UpsertAsync(profile);var set=new GameSaveSet{GameId=game.Id,DeviceId=fixture.Paths.CurrentDeviceId,State=CloudEngineState.Synced,RemoteProtocolVersion=RemoteProtocolVersion.LegacyGenerationV1,LegacyMigrationState=LegacyMigrationState.LegacyDetected,ResilientActivationVerified=false,Sources=[new SaveSource{OriginalPath=active,ActivePath=active,Verified=true,LegacySaveProfileId=profile.Id}]};await fixture.Cloud.UpsertSaveSetAsync(set);var status=Assert.Single(await new GameCloudStatusService(fixture.Games,fixture.Installations,fixture.Profiles,fixture.Cloud,fixture.Paths).GetAllAsync());Assert.Equal("Falta localizar el juego",status.Overall);Assert.Equal("Sistema anterior detectado",status.Cloud);Assert.NotEqual("Todo sincronizado",status.Overall);
    }

    [Fact] public async Task BindingKeepsSaveSetGameIdRemovesDuplicateAndCanUndo()
    {
        var fixture=await CreateAsync("binding");var target=new Game{Name="Juego de prueba GameSync",Categories=["RPG"]};var source=new Game{Name="JuegoPrueba",IsFavorite=true,Categories=["Pruebas"],IconPath="icon.ico"};await fixture.Games.UpsertAsync(target);await fixture.Games.UpsertAsync(source);var exe=Path.Combine(root,"binding","FakeGame.exe");Directory.CreateDirectory(Path.GetDirectoryName(exe)!);await File.WriteAllBytesAsync(exe,[0x4D,0x5A,0,0]);await fixture.Installations.UpsertAsync(new GameInstallation{GameId=source.Id,DeviceId=fixture.Paths.CurrentDeviceId,IsInstalled=true,ExecutablePath=exe,Arguments="--slot 1",WorkingDirectory=Path.GetDirectoryName(exe),ExecutableExists=true,DetectedSource="LNK"});var active=Directory.CreateDirectory(Path.Combine(root,"binding-save")).FullName;var set=new GameSaveSet{GameId=target.Id,DeviceId=fixture.Paths.CurrentDeviceId,Sources=[new SaveSource{OriginalPath=active,ActivePath=active,Verified=true}]};await fixture.Cloud.UpsertSaveSetAsync(set);
        var service=new GameBindingService(fixture.Database,fixture.Games,fixture.Installations,fixture.Cloud,new StubExecutableInspector(),new StubShortcutInspector(),fixture.Audit,fixture.Paths);var plan=await service.PrepareAsync(target.Id,exe);Assert.Equal(source.Id,plan.SourceGameId);Assert.Contains(GameBindingSignal.SameResolvedExecutable,plan.Signals);var result=await service.ConfirmAsync(plan,true);Assert.True(result.Success,result.Message);var linked=await fixture.Installations.GetAsync(target.Id,fixture.Paths.CurrentDeviceId);Assert.Equal(exe,linked!.ExecutablePath);Assert.Equal("--slot 1",linked.Arguments);Assert.Equal(Path.GetDirectoryName(exe),linked.WorkingDirectory);Assert.True((await fixture.Games.GetAsync(source.Id))!.IsRemovedFromLibrary);var updated=await fixture.Games.GetAsync(target.Id);Assert.True(updated!.IsFavorite);Assert.Equal("icon.ico",updated.IconPath);Assert.Contains("Pruebas",updated.Categories);Assert.Equal(target.Id,(await fixture.Cloud.GetSaveSetAsync(target.Id,fixture.Paths.CurrentDeviceId))!.GameId);
        Assert.True((await service.UndoAsync(plan.OperationId)).Success);Assert.Null(await fixture.Installations.GetAsync(target.Id,fixture.Paths.CurrentDeviceId));Assert.False((await fixture.Games.GetAsync(source.Id))!.IsRemovedFromLibrary);
    }

    [Fact] public async Task Imported_storage_only_game_can_bind_and_change_exe_without_touching_saves()
    {
        var fixture=await CreateAsync("imported-binding");
        var game=new Game{Name="Imported",IsStorageOnly=true};await fixture.Games.UpsertAsync(game);
        var vault=Directory.CreateDirectory(Path.Combine(root,"imported-binding-vault")).FullName;
        var set=new GameSaveSet{GameId=game.Id,DeviceId=fixture.Paths.CurrentDeviceId,LocalRoutePending=true,
            CurrentCommitId="commit",CurrentPackageId="package",Sources=[new SaveSource{OriginalPath="",ActivePath=vault,JunctionRequired=false,Verified=true}]};
        await fixture.Cloud.UpsertSaveSetAsync(set);
        var service=new GameBindingService(fixture.Database,fixture.Games,fixture.Installations,fixture.Cloud,new StubExecutableInspector(),new StubShortcutInspector(),fixture.Audit,fixture.Paths);
        var first=CreateExe("imported-binding","first.exe",[1]);
        var second=CreateExe("imported-binding","second.exe",[2]);
        Assert.True((await service.ConfirmAsync(await service.PrepareAsync(game.Id,first),false)).Success);
        Assert.True((await service.ConfirmAsync(await service.PrepareAsync(game.Id,second),false)).Success);
        Assert.False((await fixture.Games.GetAsync(game.Id))!.IsStorageOnly);
        Assert.Equal(second,(await fixture.Installations.GetAsync(game.Id,fixture.Paths.CurrentDeviceId))!.ExecutablePath);
        var after=await fixture.Cloud.GetSaveSetAsync(game.Id,fixture.Paths.CurrentDeviceId);
        Assert.Equal(set.Id,after!.Id);Assert.True(after.LocalRoutePending);
        Assert.Equal("",Assert.Single(after.Sources).OriginalPath);
        Assert.False(Assert.Single(after.Sources).JunctionRequired);
        Assert.Single(await fixture.Games.GetAllAsync(),x=>x.Id==game.Id);
    }

    [Fact] public async Task TodoSincronizadoRequiresVerifiedResilientPackageAndActivation()
    {
        var fixture=await CreateAsync("all-synced");var exe=CreateExe("all-synced","game.exe",[3]);var game=new Game{Name="Resiliente"};await fixture.Games.UpsertAsync(game);await fixture.Installations.UpsertAsync(new GameInstallation{GameId=game.Id,DeviceId=fixture.Paths.CurrentDeviceId,IsInstalled=true,ExecutablePath=exe,ExecutableExists=true});var active=Directory.CreateDirectory(Path.Combine(root,"all-synced-save")).FullName;var set=new GameSaveSet{GameId=game.Id,DeviceId=fixture.Paths.CurrentDeviceId,State=CloudEngineState.Synced,CurrentCommitId="commit",CurrentPackageId="package",RemoteProtocolVersion=RemoteProtocolVersion.ResilientPackageV2,LegacyMigrationState=LegacyMigrationState.ResilientActive,ResilientActivationVerified=true,Sources=[new SaveSource{OriginalPath=active,ActivePath=active,Verified=true}]};await fixture.Cloud.UpsertSaveSetAsync(set);var service=new GameCloudStatusService(fixture.Games,fixture.Installations,fixture.Profiles,fixture.Cloud,fixture.Paths);Assert.NotEqual("Todo sincronizado",Assert.Single(await service.GetAllAsync()).Overall);await fixture.Cloud.UpsertPackageAsync(new SavePackageRecord{PackageId="package",GameId=game.Id,SaveSetId=set.Id,Verified=true,PackageHash="hash",ManifestHash="manifest"});Assert.Equal("Todo sincronizado",Assert.Single(await service.GetAllAsync()).Overall);set.ManualRecoveryPending=true;set.ManualRecoveryMessage="Google Drive denegó el acceso.";await fixture.Cloud.UpsertSaveSetAsync(set);Assert.Equal("Partidas protegidas · Recuperación manual pendiente",Assert.Single(await service.GetAllAsync()).Overall);set.ManualRecoveryPending=false;set.ManualRecoveryMessage=null;await fixture.Cloud.UpsertSaveSetAsync(set);Assert.Equal("Todo sincronizado",Assert.Single(await service.GetAllAsync()).Overall);await fixture.Cloud.UpsertConflictAsync(new(){GameId=game.Id,SaveSetId=set.Id,BaseCommitId="initial",LocalCommitId="synthetic",RemoteCommitId="commit"});Assert.Equal("Conflicto de partidas",Assert.Single(await service.GetAllAsync()).Overall);
    }

    [Fact] public async Task CloudProblemIsNotMaskedByMissingInstallationAndIncludesItsCause()
    {
        var f=await CreateAsync("status-details");var game=new Game{Name="No instalado"};await f.Games.UpsertAsync(game);
        var set=new GameSaveSet{GameId=game.Id,DeviceId=f.Paths.CurrentDeviceId,State=CloudEngineState.Synced,RemoteProtocolVersion=RemoteProtocolVersion.ResilientPackageV2,ResilientActivationVerified=true,LocalRoutePending=true};
        set.CurrentPackageId="verified-package";await f.Cloud.UpsertPackageAsync(new SavePackageRecord{PackageId=set.CurrentPackageId,GameId=game.Id,SaveSetId=set.Id,Verified=true,PackageHash="synthetic",ManifestHash="synthetic"});
        await f.Cloud.UpsertSaveSetAsync(set);var service=new GameCloudStatusService(f.Games,f.Installations,f.Profiles,f.Cloud,f.Paths);
        var normal=Assert.Single(await service.GetAllAsync());Assert.Equal("Falta localizar el juego",normal.Overall);Assert.Contains("Configurar en este equipo",normal.StatusDetails);
        set.CurrentPackageId="missing";await f.Cloud.UpsertSaveSetAsync(set);Assert.Equal("Paquete pendiente de verificación",Assert.Single(await service.GetAllAsync()).Overall);set.CurrentPackageId="verified-package";
        set.RemoteRepairPending=true;set.RemoteRepairMessage="Referencia remota no verificable";await f.Cloud.UpsertSaveSetAsync(set);
        var error=Assert.Single(await service.GetAllAsync());Assert.Equal("Reparación de nube pendiente",error.Overall);Assert.Contains(set.RemoteRepairMessage,error.StatusDetails);
        set.RemoteRepairPending=false;set.State=CloudEngineState.OfflinePending;await f.Cloud.UpsertSaveSetAsync(set);
        var offline=Assert.Single(await service.GetAllAsync());Assert.Equal("Sin conexión · Sincronización pendiente",offline.Overall);Assert.Contains("automáticamente",offline.StatusDetails);Assert.DoesNotContain("Referencia remota",offline.StatusDetails);
        set.State=CloudEngineState.NeedsAttention;await f.Cloud.UpsertSaveSetAsync(set);Assert.Equal("Revisión de partidas pendiente",Assert.Single(await service.GetAllAsync()).Overall);
        set.State=CloudEngineState.Synced;set.ManualRecoveryPending=true;set.ManualRecoveryMessage="Acceso denegado a copia auxiliar";await f.Cloud.UpsertSaveSetAsync(set);
        var auxiliary=Assert.Single(await service.GetAllAsync());Assert.Equal("Partidas protegidas · Recuperación manual pendiente",auxiliary.Overall);Assert.Contains(set.ManualRecoveryMessage,auxiliary.StatusDetails);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VerifiedImportedSavesHaveSameStatusRegardlessOfStorageOnlyFlag(bool storageOnly)
    {
        var f=await CreateAsync("unified-"+storageOnly);var game=new Game{Name="Partida importada",IsStorageOnly=storageOnly};await f.Games.UpsertAsync(game);
        var active=Directory.CreateDirectory(Path.Combine(root,"unified-active-"+storageOnly)).FullName;
        var set=new GameSaveSet{GameId=game.Id,DeviceId=f.Paths.CurrentDeviceId,State=CloudEngineState.Synced,CurrentCommitId="commit",CurrentPackageId="package",RemoteProtocolVersion=RemoteProtocolVersion.ResilientPackageV2,ResilientActivationVerified=true,LocalRoutePending=true,Sources=[new SaveSource{OriginalPath=active,ActivePath=active,Verified=true}]};
        await f.Cloud.UpsertSaveSetAsync(set);await f.Cloud.UpsertPackageAsync(new SavePackageRecord{PackageId="package",GameId=game.Id,SaveSetId=set.Id,Verified=true,PackageHash="synthetic",ManifestHash="synthetic"});
        var service=new GameCloudStatusService(f.Games,f.Installations,f.Profiles,f.Cloud,f.Paths);
        var status=Assert.Single(await service.GetAllAsync());Assert.Equal("Todo sincronizado",status.Overall);Assert.Equal("No instalado en este equipo",status.LocalInstallation);Assert.Contains("Juego no instalado",status.StatusDetails);
        Assert.Empty(await f.Installations.GetAllAsync());Assert.True((await f.Games.GetAsync(game.Id))!.IsStorageOnly==storageOnly);Assert.True((await f.Cloud.GetSaveSetAsync(game.Id,f.Paths.CurrentDeviceId))!.LocalRoutePending);
        set.ManualRecoveryPending=true;await f.Cloud.UpsertSaveSetAsync(set);Assert.Equal("Partidas protegidas · Recuperación manual pendiente",Assert.Single(await service.GetAllAsync()).Overall);
        set.ManualRecoveryPending=false;set.State=CloudEngineState.Conflict;await f.Cloud.UpsertSaveSetAsync(set);Assert.Equal("Conflicto de partidas",Assert.Single(await service.GetAllAsync()).Overall);
        set.State=CloudEngineState.Synced;await f.Cloud.UpsertSaveSetAsync(set);await f.Cloud.UpsertPackageAsync(new SavePackageRecord{PackageId="package",GameId=game.Id,SaveSetId=set.Id,Verified=false,PackageHash="synthetic",ManifestHash="synthetic"});Assert.Equal("Paquete pendiente de verificación",Assert.Single(await service.GetAllAsync()).Overall);
    }

    [Fact] public async Task SameNameAloneNeverMergesDifferentExecutables()
    {
        var fixture=await CreateAsync("name-only");var target=new Game{Name="Mismo juego"};var source=new Game{Name="Mismo-juego"};await fixture.Games.UpsertAsync(target);await fixture.Games.UpsertAsync(source);var first=CreateExe("name-only","one.exe",[1]);var second=CreateExe("name-only","two.exe",[2]);await fixture.Installations.UpsertAsync(new GameInstallation{GameId=source.Id,DeviceId=fixture.Paths.CurrentDeviceId,IsInstalled=true,ExecutablePath=first,ExecutableExists=true});var service=new GameBindingService(fixture.Database,fixture.Games,fixture.Installations,fixture.Cloud,new StubExecutableInspector(),new StubShortcutInspector(),fixture.Audit,fixture.Paths);var plan=await service.PrepareAsync(target.Id,second);Assert.Null(plan.SourceGameId);Assert.DoesNotContain(GameBindingSignal.NormalizedName,plan.Signals);
    }

    [Fact] public async Task LnkResolvesSameExeAndCancellingPreviewWritesNothing()
    {
        var fixture=await CreateAsync("lnk-cancel");var target=new Game{Name="Juego con partida"};var source=new Game{Name="Juego local"};await fixture.Games.UpsertAsync(target);await fixture.Games.UpsertAsync(source);var exe=CreateExe("lnk-cancel","FakeGame.exe",[7]);var lnk=Path.Combine(root,"lnk-cancel","FakeGame.lnk");await File.WriteAllTextAsync(lnk,"isolated shortcut");await fixture.Installations.UpsertAsync(new GameInstallation{GameId=source.Id,DeviceId=fixture.Paths.CurrentDeviceId,IsInstalled=true,ExecutablePath=exe,ExecutableExists=true});var service=new GameBindingService(fixture.Database,fixture.Games,fixture.Installations,fixture.Cloud,new StubExecutableInspector(),new StubShortcutInspector(exe),fixture.Audit,fixture.Paths);var plan=await service.PrepareAsync(target.Id,lnk);Assert.Equal(exe,plan.ResolvedExecutable);Assert.Equal(source.Id,plan.SourceGameId);Assert.Contains(GameBindingSignal.SameResolvedExecutable,plan.Signals);Assert.Null(await fixture.Installations.GetAsync(target.Id,fixture.Paths.CurrentDeviceId));Assert.False((await fixture.Games.GetAsync(source.Id))!.IsRemovedFromLibrary);
    }

    [Fact] public async Task MigrationPreviewCancelWritesNothingAndConfirmedFlowIsIdempotent()
    {
        var fixture=await CreateMigrationAsync("migration",new NoCloudFaultInjector());var preview=await fixture.Service.PreviewAsync(fixture.SaveSet,fixture.Profile,fixture.Legacy);Assert.True(preview.HashesMatch);Assert.Null(await fixture.Remote.ReadStateAsync(fixture.Game.Id));Assert.True(File.Exists(Path.Combine(fixture.Legacy,"slot.sav")));
        var prepared=await fixture.Service.PrepareAsync(preview);Assert.True(prepared.Success,prepared.Message);Assert.Null(await fixture.Remote.ReadStateAsync(fixture.Game.Id));var repeated=await fixture.Service.PrepareAsync(preview);Assert.Equal(prepared.PackageId,repeated.PackageId);var executed=await fixture.Service.ExecuteAsync(fixture.Game.Id,preview.OperationId,true);Assert.True(executed.Success,executed.Message);var again=await fixture.Service.ExecuteAsync(fixture.Game.Id,preview.OperationId,true);Assert.True(again.Success);var state=await fixture.Cloud.GetSaveSetAsync(fixture.Game.Id,fixture.Paths.CurrentDeviceId);Assert.True(state!.ResilientActivationVerified);Assert.Equal(RemoteProtocolVersion.ResilientPackageV2,state.RemoteProtocolVersion);Assert.Equal(LegacyMigrationState.ResilientActive,state.LegacyMigrationState);Assert.True(File.Exists(Path.Combine(fixture.Legacy,"slot.sav")));Assert.Single(await fixture.Remote.ListCommitsAsync(fixture.Game.Id));
    }

    [Fact] public async Task TwentyConcurrentActivationCallsPublishOnlyOnce()
    {
        var fixture=await CreateMigrationAsync("twenty-concurrent",new NoCloudFaultInjector());var preview=await fixture.Service.PreviewAsync(fixture.SaveSet,fixture.Profile,fixture.Legacy);Assert.True((await fixture.Service.PrepareAsync(preview)).Success);var results=await Task.WhenAll(Enumerable.Range(0,20).Select(_=>fixture.Service.ExecuteAsync(fixture.Game.Id,preview.OperationId,true)));Assert.All(results,value=>Assert.True(value.Success,value.Message));Assert.Single(await fixture.Remote.ListCommitsAsync(fixture.Game.Id));var remote=await fixture.Remote.ReadStateAsync(fixture.Game.Id);Assert.NotNull(remote);Assert.Equal(1,remote!.Sequence);
    }

    [Theory]
    [InlineData(CloudFaultPoint.BeforeUpload)][InlineData(CloudFaultPoint.DuringUpload)][InlineData(CloudFaultPoint.AfterUpload)][InlineData(CloudFaultPoint.BeforeRemoteVerify)][InlineData(CloudFaultPoint.AfterRemoteVerify)][InlineData(CloudFaultPoint.BeforeCommit)][InlineData(CloudFaultPoint.AfterCommit)][InlineData(CloudFaultPoint.BeforeActivation)][InlineData(CloudFaultPoint.AfterPublish)][InlineData(CloudFaultPoint.AfterActivationBeforeSqlite)][InlineData(CloudFaultPoint.MigrationCleanup)]
    public async Task MigrationFailuresRemainRecoverableAndNeverLoseLegacy(CloudFaultPoint point)
    {
        var injector=new OneShotFault(point);var fixture=await CreateMigrationAsync("fault-"+point,injector);var preview=await fixture.Service.PreviewAsync(fixture.SaveSet,fixture.Profile,fixture.Legacy);Assert.True((await fixture.Service.PrepareAsync(preview)).Success);var failed=await fixture.Service.ExecuteAsync(fixture.Game.Id,preview.OperationId,true);Assert.False(failed.Success);var state=await fixture.Cloud.GetSaveSetAsync(fixture.Game.Id,fixture.Paths.CurrentDeviceId);Assert.False(state!.ResilientActivationVerified);Assert.True(File.Exists(Path.Combine(fixture.Legacy,"slot.sav")));var recovered=await fixture.Service.ExecuteAsync(fixture.Game.Id,preview.OperationId,true);Assert.True(recovered.Success,recovered.Message);Assert.True((await fixture.Cloud.GetSaveSetAsync(fixture.Game.Id,fixture.Paths.CurrentDeviceId))!.ResilientActivationVerified);Assert.Single(await fixture.Remote.ListCommitsAsync(fixture.Game.Id));
    }

    [Theory]
    [InlineData(CloudFaultPoint.BeforeSnapshot)][InlineData(CloudFaultPoint.DuringSnapshot)][InlineData(CloudFaultPoint.AfterSnapshot)][InlineData(CloudFaultPoint.BeforePackage)][InlineData(CloudFaultPoint.DuringPackage)][InlineData(CloudFaultPoint.AfterPackage)][InlineData(CloudFaultPoint.AfterJournal)]
    public async Task MigrationPreparationFailuresRemainRecoverableAndNeverLoseSources(CloudFaultPoint point)
    {
        var fixture=await CreateMigrationAsync("prepare-fault-"+point,new OneShotFault(point));var preview=await fixture.Service.PreviewAsync(fixture.SaveSet,fixture.Profile,fixture.Legacy);var failed=await fixture.Service.PrepareAsync(preview);Assert.False(failed.Success);Assert.True(failed.CanResume);Assert.True(File.Exists(Path.Combine(fixture.Legacy,"slot.sav")));Assert.True(File.Exists(Path.Combine(preview.LocalPath,"slot.sav")));Assert.False((await fixture.Cloud.GetSaveSetAsync(fixture.Game.Id,fixture.Paths.CurrentDeviceId))!.ResilientActivationVerified);var recovered=await fixture.Service.PrepareAsync(preview);Assert.True(recovered.Success,recovered.Message);
    }

    [Fact] public void MutexScopeAllowsOnlyOneAgentAndOneUiPerIdentity()
    {
        var paths=new AppPaths(false,Path.Combine(root,"instances"));using var ready=new ManualResetEventSlim();using var releaseUi=new ManualResetEventSlim();using var uiReleased=new ManualResetEventSlim();using var finish=new ManualResetEventSlim();Exception? ownerError=null;var ownerIdentity="";var ownerThread=new Thread(()=>{try{using var owner=new ApplicationInstanceCoordinator(paths,"S-1-SIMULATED-A",7);Assert.True(owner.TryAcquireAgent());Assert.True(owner.TryAcquireUi());ownerIdentity=owner.Identity;ready.Set();releaseUi.Wait();owner.ReleaseUi();uiReleased.Set();finish.Wait();}catch(Exception ex){ownerError=ex;ready.Set();uiReleased.Set();}});ownerThread.Start();ready.Wait();using var contender=new ApplicationInstanceCoordinator(paths,"S-1-SIMULATED-A",7);Assert.False(contender.TryAcquireAgent());Assert.False(contender.TryAcquireUi());releaseUi.Set();uiReleased.Wait();Assert.True(contender.TryAcquireUi());contender.ReleaseUi();using var otherUser=new ApplicationInstanceCoordinator(paths,"S-1-SIMULATED-B",7);using var otherSession=new ApplicationInstanceCoordinator(paths,"S-1-SIMULATED-A",8);Assert.True(otherUser.TryAcquireAgent());Assert.True(otherSession.TryAcquireAgent());Assert.NotEqual(ownerIdentity,otherUser.Identity);Assert.NotEqual(ownerIdentity,otherSession.Identity);finish.Set();ownerThread.Join();Assert.Null(ownerError);
    }

    private string CreateExe(string folder,string name,byte[] suffix){var path=Path.Combine(root,folder,name);Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllBytes(path,[0x4D,0x5A,..suffix]);return path;}
    [Fact]
    public async Task ImportedMetadataIsNotAnUnprotectedLocalSaveAndMultipleSourcesNeverCrashStatus()
    {
        var f=await CreateAsync("imported-metadata");var game=new Game{Name="Juego remoto ficticio"};await f.Games.UpsertAsync(game);
        var set=new GameSaveSet{GameId=game.Id,DeviceId=f.Paths.CurrentDeviceId,RemoteProtocolVersion=RemoteProtocolVersion.ResilientPackageV2,CurrentCommitId="remote-commit",CurrentPackageId="remote-package"};
        await f.Cloud.UpsertSaveSetAsync(set);var service=new GameCloudStatusService(f.Games,f.Installations,f.Profiles,f.Cloud,f.Paths);
        var status=Assert.Single(await service.GetAllAsync());Assert.Equal("Pendiente de vincular",status.Overall);Assert.Equal("Sin partida local en este equipo",status.LocalProtection);Assert.Equal("Paquete remoto pendiente de verificar",status.Cloud);Assert.False(status.CanPlay);
        set.ManualRecoveryPending=true;set.ManualRecoveryMessage="Copia auxiliar no verificable";await f.Cloud.UpsertSaveSetAsync(set);
        Assert.Equal("Partidas protegidas · Recuperación manual pendiente",Assert.Single(await service.GetAllAsync()).Overall);
        set.Sources=[new SaveSource{ActivePath="one"},new SaveSource{ActivePath="two"}];await f.Cloud.UpsertSaveSetAsync(set);
        Assert.Equal("Partidas protegidas · Recuperación manual pendiente",Assert.Single(await service.GetAllAsync()).Overall);
    }

    private async Task<Fixture> CreateAsync(string name){var paths=new AppPaths(false,Path.Combine(root,name));var database=new SqliteDatabase(paths);await database.InitializeAsync();var games=new GameRepository(database);var installations=new GameInstallationRepository(database);var profiles=new SaveProfileRepository(database);var cloud=new CloudStateRepository(database);var audit=new AuditTrailService(paths,database);return new(paths,database,games,installations,profiles,cloud,audit);}
    private async Task<MigrationFixture> CreateMigrationAsync(string name,ICloudFaultInjector injector){var fixture=await CreateAsync(name);var game=new Game{Name="Juego de prueba GameSync"};await fixture.Games.UpsertAsync(game);var local=Directory.CreateDirectory(Path.Combine(root,name,"local")).FullName;var legacy=Directory.CreateDirectory(Path.Combine(root,name,"Partida principal","Generaciones","generation-00000002")).FullName;await File.WriteAllTextAsync(Path.Combine(local,"slot.sav"),"progress");await File.WriteAllTextAsync(Path.Combine(legacy,"slot.sav"),"progress");var profile=new SaveProfile{GameId=game.Id,DeviceId=fixture.Paths.CurrentDeviceId,OriginalPathTemplate=local,LocalCachePath=local,JunctionStatus="Active",RepositoryPath="Game Sync Hub Server/Juegos/Juego de prueba GameSync/Partida principal",SyncStatus=SaveSyncState.Synced.ToString()};await fixture.Profiles.UpsertAsync(profile);var set=new GameSaveSet{GameId=game.Id,DeviceId=fixture.Paths.CurrentDeviceId,State=CloudEngineState.LocalReady,RemoteProtocolVersion=RemoteProtocolVersion.LegacyGenerationV1,LegacyMigrationState=LegacyMigrationState.LegacyDetected,Sources=[new SaveSource{OriginalPath=local,ActivePath=local,Verified=true,LegacySaveProfileId=profile.Id}]};await fixture.Cloud.UpsertSaveSetAsync(set);var codec=new SavePackageCodec();var remote=new FileImmutableCloudStore(Path.Combine(root,name,"FakeDrive"),codec);var service=new LegacyCloudMigrationService(new StableSnapshotService(),codec,remote,fixture.Paths,fixture.Cloud,new SaveSyncRepository(fixture.Database),injector);return new(fixture.Paths,fixture.Cloud,remote,service,game,set,profile,legacy);}
    private sealed record Fixture(AppPaths Paths,SqliteDatabase Database,GameRepository Games,GameInstallationRepository Installations,SaveProfileRepository Profiles,CloudStateRepository Cloud,AuditTrailService Audit);
    private sealed record MigrationFixture(AppPaths Paths,CloudStateRepository Cloud,FileImmutableCloudStore Remote,LegacyCloudMigrationService Service,Game Game,GameSaveSet SaveSet,SaveProfile Profile,string Legacy);
    private sealed class StubExecutableInspector:IExecutableInspectionService{public Task<ExecutableInspectionResult> InspectAsync(string path,Guid? gameId=null,CancellationToken ct=default)=>Task.FromResult(new ExecutableInspectionResult(true,Path.GetFullPath(path),Path.GetFileNameWithoutExtension(path),null,null,null,null,Path.GetDirectoryName(path),Path.GetFileNameWithoutExtension(path),null,false,false,[]));}
    private sealed class StubShortcutInspector(string? target=null):IShortcutInspectionService{public Task<ShortcutInspectionResult> InspectAsync(string path,CancellationToken ct=default)=>Task.FromResult(target is null?new ShortcutInspectionResult(false,path,null,null,null,null,null,LaunchTargetKind.Shortcut,true,[]):new ShortcutInspectionResult(true,path,target,null,Path.GetDirectoryName(target),null,null,LaunchTargetKind.Executable,false,[]));}
    private sealed class OneShotFault(CloudFaultPoint point):ICloudFaultInjector{private int fired;public Task HitAsync(CloudFaultPoint current,Guid operationId,CancellationToken ct=default){if(current==point&&Interlocked.Exchange(ref fired,1)==0)throw new IOException("Fallo inyectado "+point);return Task.CompletedTask;}}
}
