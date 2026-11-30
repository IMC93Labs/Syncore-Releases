using SynCore.Core;
using SynCore.Infrastructure;
using SynCore.App;
using Microsoft.Data.Sqlite;
using System.Security.Cryptography;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class TransferCenterV0522Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"GameSyncHub-v0522",Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact] public void AnOperationThatOnlyKnowsTheIdentifierIsShownWithTheGameName()
    {
        var center=new TransferCenterService();var game=new SynCore.Core.Game{Name="Tavern Keeper"};var unknown=new TransferCenterService();
        center.RememberGameNames([game]);center.StartOrUpdate(Guid.NewGuid(),game.Id,"","Datos de Google Drive",TransferStage.Uploading,1,10);
        Assert.Equal("Tavern Keeper",center.Current.PrimaryGameName);
        unknown.StartOrUpdate(Guid.NewGuid(),game.Id,"","Datos de Google Drive",TransferStage.Uploading,1,10);
        Assert.Equal("Juego sin nombre",unknown.Current.PrimaryGameName);
    }

    [Fact] public void MultipleRealOperationsNeverReportSynchronizedPrematurely()
    {
        var center=new TransferCenterService();var first=Guid.NewGuid();var second=Guid.NewGuid();var gameA=Guid.NewGuid();var gameB=Guid.NewGuid();center.StartOrUpdate(first,gameA,"Juego A","Current / Previous",TransferStage.Uploading,0,100);center.StartOrUpdate(second,gameB,"Juego B","Metadata y multimedia",TransferStage.Preparing);center.Report(first,TransferStage.Uploading,68,100);Assert.Equal(2,center.Current.PendingCount);Assert.Equal(68,center.Current.Operations.Single(value=>value.OperationId==first).Percentage);Assert.StartsWith("Sincronizando",center.Current.GlobalStatus);center.Complete(first);Assert.True(center.Current.HasBlockingWork);Assert.NotEqual("Todo sincronizado",center.Current.GlobalStatus);center.Report(second,TransferStage.Verifying);center.Complete(second);Assert.False(center.Current.HasBlockingWork);Assert.False(center.Current.JustCompleted);Assert.Equal("Todo sincronizado",center.Current.GlobalStatus);
    }

    [Fact] public void UnattributedDriveReadsDoNotAppearAsAnotherGame()
    {
        var center=new TransferCenterService();var game=Guid.NewGuid();center.StartOrUpdate(Guid.NewGuid(),game,"ACE COMBAT 7","Current",TransferStage.Uploading);center.StartOrUpdate(Guid.NewGuid(),null,"Juego "+game.ToString("N")[..8],"Datos de Google Drive",TransferStage.Downloading);Assert.Equal(1,center.Current.PendingGameCount);Assert.Equal("ACE COMBAT 7",center.Current.PrimaryGameName);
    }

    [Fact] public void SameGameIdWithNamedAndFallbackOperationsIsOneLogicalGame()
    {
        var center=new TransferCenterService();var game=Guid.NewGuid();center.StartOrUpdate(Guid.NewGuid(),game,"ACE COMBAT™ 7: SKIES UNKNOWN","Current / Previous",TransferStage.Verifying);center.StartOrUpdate(Guid.NewGuid(),game,"","Recuperación manual",TransferStage.Preparing);Assert.Equal(1,center.Current.PendingGameCount);Assert.Equal("ACE COMBAT™ 7: SKIES UNKNOWN",center.Current.PrimaryGameName);
    }

    [Fact] public void LogicalManualRecoveryCompletesAfterItsLastJoinedFile()
    {
        var center=new TransferCenterService();var operation=Guid.NewGuid();var game=Guid.NewGuid();center.StartOrUpdate(operation,game,"Juego sintético","Recuperación manual",TransferStage.Preparing);center.StartOrUpdate(operation,game,"","Recuperación manual",TransferStage.Uploading,10,10,"Save/save.dat",true);center.Complete(operation);Assert.True(center.Current.HasBlockingWork);center.Report(operation,TransferStage.Verifying,10,10);center.Complete(operation);Assert.False(center.Current.HasBlockingWork);Assert.Empty(center.Current.Operations);
    }

    [Fact] public void LogicalOperationRemainsPendingUntilItsFileAndFinalVerificationFinish()
    {
        var center=new TransferCenterService();var operation=Guid.NewGuid();var game=Guid.NewGuid();center.StartOrUpdate(operation,game,"Juego agrupado","Current / Previous",TransferStage.Preparing);center.StartOrUpdate(operation,game,"","paquete.gshpack",TransferStage.Uploading,25,100,"paquete.gshpack",true);center.Complete(operation);Assert.True(center.Current.HasBlockingWork);Assert.NotEqual("Todo sincronizado",center.Current.GlobalStatus);Assert.Equal("Current / Previous",center.Current.Operations.Single().Operation);Assert.Equal("paquete.gshpack",center.Current.Operations.Single().CurrentItem);center.Report(operation,TransferStage.Verifying,100,100);center.Complete(operation);Assert.False(center.Current.HasBlockingWork);Assert.False(center.Current.JustCompleted);
    }

    [Fact] public void FollowUpReconciliationDoesNotLeaveCompletedPackageAtOneHundredPercent()
    {
        var center=new TransferCenterService();var operation=Guid.NewGuid();center.StartOrUpdate(operation,Guid.NewGuid(),"Juego","Current / Previous",TransferStage.Verifying,100,100,"current.gshpack");Assert.Equal(100,center.Current.Operations.Single().Percentage);center.ReportIndeterminate(operation,TransferStage.Preparing,"Actualizando recuperación manual");var current=center.Current.Operations.Single();Assert.Null(current.Percentage);Assert.Equal(TransferStage.Preparing,current.Stage);Assert.Equal("Actualizando recuperación manual",current.Operation);Assert.True(center.Current.HasBlockingWork);
    }

    [Fact] public void OfflineErrorAndRetryRemainVisibleUntilActuallyResolved()
    {
        var center=new TransferCenterService();var operation=Guid.NewGuid();center.StartOrUpdate(operation,Guid.NewGuid(),"Juego","Recuperación manual",TransferStage.Queued);center.Fail(operation,"Sin red",true);Assert.True(center.Current.IsVisible);Assert.Contains("Sin conexión",center.Current.GlobalStatus);center.Retry(operation);Assert.True(center.Current.HasBlockingWork);Assert.Equal(TransferStage.Retrying,center.Current.Operations.Single().Stage);center.Fail(operation,"Drive rechazó la verificación");Assert.True(center.Current.HasError);Assert.Equal("Error de sincronización",center.Current.GlobalStatus);center.Complete(operation);Assert.False(center.Current.HasBlockingWork);Assert.False(center.Current.JustCompleted);
    }

    [Fact] public async Task PendingDurableStateReturnsAfterReopen()
    {
        var paths=new AppPaths(false,root);var db=new SqliteDatabase(paths);await db.InitializeAsync();var cloud=new CloudStateRepository(db);var games=new GameRepository(db);var game=new Game{Name="Pendiente sintético"};var saveSet=CloudIdentity.SaveSetId(game.Id);var operation=Guid.NewGuid();var packageId=Guid.NewGuid().ToString("N");var packagePath=Path.Combine(paths.CloudPackageDirectory,packageId+".gshpack");await games.UpsertAsync(game);await cloud.UpsertSaveSetAsync(new(){Id=saveSet,GameId=game.Id,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.OfflinePending,HasValidLocalCopy=true,HasLocalChanges=true});await cloud.UpsertOperationAsync(new(){OperationId=operation,SaveSetId=saveSet,GameId=game.Id,Kind=CloudOperationKind.Upload,Stage=CloudOperationStage.Interrupted,PackageId=packageId});await cloud.UpsertPackageAsync(new(){PackageId=packageId,SaveSetId=saveSet,GameId=game.Id,DeviceId=paths.CurrentDeviceId,OperationId=operation,LocalPath=packagePath});var reopened=new TransferCenterService();await reopened.RestorePendingAsync(cloud,games,paths.CurrentDeviceId);Assert.True(reopened.Current.HasBlockingWork);Assert.Contains("Sin conexión",reopened.Current.GlobalStatus);var pending=Assert.Single(reopened.Current.Operations);Assert.Equal(operation,pending.OperationId);Assert.Equal(game.Id,pending.GameId);Assert.Equal("Pendiente sintético",pending.GameName);Assert.Equal(Path.GetFileName(packagePath),pending.CurrentItem);
    }

    [Fact] public async Task PendingRestoreNeverOverwritesARecoveryWorkerThatAlreadyStarted()
    {
        var paths=new AppPaths(false,Path.Combine(root,"restore-race"));var db=new SqliteDatabase(paths);await db.InitializeAsync();var cloud=new CloudStateRepository(db);var games=new GameRepository(db);var game=new Game{Name="Recuperación activa"};var saveSet=CloudIdentity.SaveSetId(game.Id);var operation=Guid.NewGuid();await games.UpsertAsync(game);await cloud.UpsertSaveSetAsync(new(){Id=saveSet,GameId=game.Id,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.Uploading,HasValidLocalCopy=true,HasLocalChanges=true});await cloud.UpsertOperationAsync(new(){OperationId=operation,SaveSetId=saveSet,GameId=game.Id,Kind=CloudOperationKind.Upload,Stage=CloudOperationStage.Durable,PackageId="durable-package"});var center=new TransferCenterService();center.StartOrUpdate(operation,game.Id,game.Name,"Current / Previous",TransferStage.Uploading,25,100);await center.RestorePendingAsync(cloud,games,paths.CurrentDeviceId);var active=Assert.Single(center.Current.Operations);Assert.Equal(TransferStage.Uploading,active.Stage);Assert.Equal(25,active.BytesTransferred);Assert.Equal(100,active.TotalBytes);
    }

    [Fact] public async Task OrphanSaveSetStateDoesNotCreateAQueueEntryWithoutRealWork()
    {
        var paths=new AppPaths(false,Path.Combine(root,"orphan"));var db=new SqliteDatabase(paths);await db.InitializeAsync();var cloud=new CloudStateRepository(db);var games=new GameRepository(db);var game=new Game{Name="Estado antiguo"};await games.UpsertAsync(game);await cloud.UpsertSaveSetAsync(new(){Id=CloudIdentity.SaveSetId(game.Id),GameId=game.Id,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.InterruptedSession,HasValidLocalCopy=true,HasLocalChanges=true});var center=new TransferCenterService();await center.RestorePendingAsync(cloud,games,paths.CurrentDeviceId);Assert.False(center.Current.HasBlockingWork);Assert.Empty(center.Current.Operations);Assert.Equal("Todo sincronizado",center.Current.GlobalStatus);
    }

    [Fact] public async Task RemovedOrDeletedGameNeverRestoresAFormerTransfer()
    {
        var paths=new AppPaths(false,Path.Combine(root,"removed-transfer"));var db=new SqliteDatabase(paths);await db.InitializeAsync();var cloud=new CloudStateRepository(db);var games=new GameRepository(db);var game=new Game{Name="Juego de prueba retirado",IsRemovedFromLibrary=true};var saveSet=CloudIdentity.SaveSetId(game.Id);await games.UpsertAsync(game);await cloud.UpsertSaveSetAsync(new(){Id=saveSet,GameId=game.Id,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.OfflinePending,HasValidLocalCopy=true,HasLocalChanges=true});await cloud.UpsertOperationAsync(new(){OperationId=Guid.NewGuid(),SaveSetId=saveSet,GameId=game.Id,Kind=CloudOperationKind.Upload,Stage=CloudOperationStage.Interrupted,PackageId="old-test-package"});var center=new TransferCenterService();await center.RestorePendingAsync(cloud,games,paths.CurrentDeviceId);Assert.Empty(center.Current.Operations);Assert.False(center.Current.HasBlockingWork);
    }

    [Fact] public void DesktopConsoleAndExitWarningUseTheSharedTransferState()
    {
        var codigo=FindCodigo();var agent=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","AgentUiHost.cs"));var console=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","ConsoleShellWindow.xaml"));var consoleCode=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","ConsoleShellWindow.xaml.cs"));var exit=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","MainWindow.xaml.cs"));var policy=File.ReadAllText(Path.Combine(codigo,"src","SynCore.App","Services","ConsoleFocusNavigation.cs"));Assert.Contains("ProductIdentity.DisplayName+\" · Transferencias\"",agent);Assert.Contains("HideManually",agent);Assert.Contains("CompactStatus",agent);Assert.DoesNotContain("Actual:",agent);Assert.Contains("SYNCORE · Transferencias",console);Assert.Contains("TransferCenterPending",console);Assert.DoesNotContain("TransferCenterItem",console);Assert.Contains("TransferProgress,Mode=OneWay",console);Assert.Contains("TransferCenterMenuIcon",console);Assert.Contains("durante esta sesión",console);Assert.Contains("HideTransferCenter",consoleCode);Assert.Contains("GetApplicationExitDecisionAsync",exit);Assert.Contains("Todavía hay operaciones de sincronización pendientes.",policy);Assert.Contains("Esperar a que termine",policy);
    }

    [Fact] public void RepeatedUpdatesAndCancellationCannotLeaveOnePhantomPending()
    {
        var center=new TransferCenterService();var operation=Guid.NewGuid();center.StartOrUpdate(operation,null,"","Metadata",TransferStage.Preparing);for(var index=0;index<20;index++)center.StartOrUpdate(operation,null,"","Metadata",TransferStage.Preparing,index,100);center.Complete(operation);Assert.False(center.Current.HasBlockingWork);Assert.Equal(0,center.Current.PendingCount);var cancelled=Guid.NewGuid();center.StartOrUpdate(cancelled,null,"","Descarga",TransferStage.Downloading);center.Cancel(cancelled);Assert.False(center.Current.HasBlockingWork);Assert.Empty(center.Current.Operations);
    }

    [Fact] public void CloudTransfersNeverBlockUpdaterButLocalMutationsAndRunningGamesDo()
    {
        var center=new TransferCenterService();var deferred=Guid.NewGuid();center.StartOrUpdate(deferred,Guid.NewGuid(),"Juego","Recuperación manual",TransferStage.OfflinePending);Assert.True(UpdateShutdownSafety.Assess(false,false,center.Current).SafeToInstall);center.Fail(deferred,"403 permanente");Assert.True(UpdateShutdownSafety.Assess(false,false,center.Current).SafeToInstall);var active=Guid.NewGuid();center.StartOrUpdate(active,Guid.NewGuid(),"Juego","Current",TransferStage.Verifying,10,10);Assert.True(UpdateShutdownSafety.Assess(false,false,center.Current).SafeToInstall);Assert.False(UpdateShutdownSafety.Assess(false,true,center.Current).SafeToInstall);Assert.False(UpdateShutdownSafety.Assess(true,false,center.Current).SafeToInstall);
    }

    [Fact] public void StuckVerificationCanBeDeferredForAnUpdateWithoutLosingTheRecoverableState()
    {
        var center=new TransferCenterService();var operation=Guid.NewGuid();center.StartOrUpdate(operation,Guid.NewGuid(),"Juego","Current / Previous",TransferStage.Verifying,100,100);var safety=UpdateShutdownSafety.Assess(false,false,center.Current);Assert.True(safety.SafeToInstall);Assert.True(safety.HasRecoverableCloudWork);Assert.Equal(1,center.DeferRecoverableWorkForUpdate());Assert.False(center.Current.HasBlockingWork);
    }

    [Fact] public void NestedFailureRetryAndCompletionReleaseExactlyTheirOwnReference()
    {
        var center=new TransferCenterService();var operation=Guid.NewGuid();center.StartOrUpdate(operation,Guid.NewGuid(),"Juego","Recuperación manual",TransferStage.Queued);center.StartOrUpdate(operation,null,"","Recuperación manual",TransferStage.Uploading,1,10,"perfil.dat",true);center.Fail(operation,"Sin red",true);Assert.Single(center.Current.Operations);Assert.Equal(TransferStage.OfflinePending,center.Current.Operations.Single().Stage);center.Retry(operation);center.StartOrUpdate(operation,null,"","Recuperación manual",TransferStage.Uploading,5,10,"perfil.dat",true);center.Complete(operation);Assert.True(center.Current.HasBlockingWork);center.Report(operation,TransferStage.Verifying,10,10);center.Complete(operation);Assert.False(center.Current.HasBlockingWork);Assert.Equal(0,center.Current.PendingCount);
    }

    [Fact] public void ManualHideLastsForTheWholeSessionWithoutChangingTruth()
    {
        var center=new TransferCenterService();var operation=Guid.NewGuid();center.StartOrUpdate(operation,null,"","Current",TransferStage.Uploading,1,10,"save01.dat");center.HideManually();Assert.False(center.Current.IsVisible);Assert.True(center.Current.HasBlockingWork);Assert.StartsWith("Sincronizando",center.Current.GlobalStatus);center.Report(operation,TransferStage.Uploading,2,10);center.Report(operation,TransferStage.Verifying,10,10);center.Fail(operation,"Verificación rechazada");Assert.False(center.Current.IsVisible);Assert.True(center.Current.HasError);center.Complete(operation);Assert.False(center.Current.IsVisible);Assert.False(center.Current.HasBlockingWork);var next=Guid.NewGuid();center.StartOrUpdate(next,null,"","Metadata",TransferStage.Uploading);Assert.False(center.Current.IsVisible);Assert.True(center.Current.HasBlockingWork);
    }

    [Fact] public async Task FileBurstsAreVisuallyThrottledButErrorsRemainImmediate()
    {
        var center=new TransferCenterService();var notifications=0;center.Changed+=(_,_)=>Interlocked.Increment(ref notifications);var operation=Guid.NewGuid();center.StartOrUpdate(operation,Guid.NewGuid(),"Juego","Current",TransferStage.Uploading,0,100,"save00.dat");for(var index=1;index<=50;index++)center.StartOrUpdate(operation,null,"","Current",TransferStage.Uploading,index,100,$"save{index:00}.dat");Assert.Equal("save50.dat",center.Current.Operations.Single().CurrentItem);Assert.Equal(0,notifications);await Task.Delay(1200);Assert.Equal(1,notifications);center.Fail(operation,"Error inmediato");Assert.Equal(2,notifications);
    }

    [Fact] public async Task ConsecutiveInternalOperationsDoNotFlashCompletedBetweenFiles()
    {
        var center=new TransferCenterService();var notices=0;center.Changed+=(_,_)=>Interlocked.Increment(ref notices);for(var index=0;index<12;index++){var operation=Guid.NewGuid();center.StartOrUpdate(operation,Guid.NewGuid(),"Juego","Current",TransferStage.Uploading,index,12,$"save{index}.dat");center.Complete(operation);await Task.Delay(40);}await Task.Delay(1400);Assert.Equal(0,notices);Assert.False(center.Current.IsVisible);
    }

    [Fact] public async Task NotificationPreferencePersistsAndNeverChangesTheQueue()
    {
        var paths=new AppPaths(false,Path.Combine(root,"notification-setting"));var db=new SqliteDatabase(paths);await db.InitializeAsync();var settings=new SettingsRepository(db);var center=new TransferCenterService(settings);await center.InitializeAsync();Assert.True(center.NotificationsEnabled);await center.SetNotificationsEnabledAsync(false);var operation=Guid.NewGuid();center.StartOrUpdate(operation,Guid.NewGuid(),"Juego","Current",TransferStage.Uploading,5,10);Assert.False(center.Current.IsVisible);Assert.True(center.Current.HasBlockingWork);Assert.Equal(50,center.Current.GlobalPercentage);center.Complete(operation);Assert.False(center.Current.IsVisible);var reopened=new TransferCenterService(settings);await reopened.InitializeAsync();Assert.False(reopened.NotificationsEnabled);await reopened.SetNotificationsEnabledAsync(true);Assert.True(reopened.NotificationsEnabled);
    }

    [Fact] public void PhysicalPositionUsesWindowsWorkingAreaAtDifferentDpiAndTaskbarLayouts()
    {
        Assert.Equal(new System.Drawing.Point(1499,829),AgentUiHost.CalculatePhysicalPosition(new(0,0,1920,1040),new(405,195)));
        Assert.Equal(new System.Drawing.Point(2162,1186),AgentUiHost.CalculatePhysicalPosition(new(120,0,2440,1400),new(382,198)));
        Assert.Equal(new System.Drawing.Point(-421,821),AgentUiHost.CalculatePhysicalPosition(new(-1280,0,1280,1024),new(405,187)));
    }

    [Fact] public async Task CompletionAutoHidesButErrorDoesNot()
    {
        var completed=new TransferCenterService();var operation=Guid.NewGuid();completed.StartOrUpdate(operation,null,"","Metadata",TransferStage.Verifying);await Task.Delay(1200);Assert.True(completed.Current.IsVisible);completed.Complete(operation);await Task.Delay(1400);Assert.True(completed.Current.IsVisible);Assert.True(completed.Current.JustCompleted);await Task.Delay(3300);Assert.False(completed.Current.IsVisible);var failed=new TransferCenterService();var error=Guid.NewGuid();failed.StartOrUpdate(error,null,"","Current",TransferStage.Uploading);failed.Fail(error,"Fallo real");await Task.Delay(2100);Assert.True(failed.Current.IsVisible);Assert.True(failed.Current.HasError);
    }

    [Fact][Trait("Category","RealGoogleDrive")] public async Task OptionalRealDriveReportsUploadDownloadVerificationAndCleansProbe()
    {
        if(Environment.GetEnvironmentVariable("GSH_V0523_REAL_TRANSFER")!="1")return;var paths=new AppPaths(false);var credentials=new GoogleCredentialStore(paths);var credential=await credentials.LoadCredentialAsync()??throw new InvalidOperationException("Falta credencial real de Google Drive.");using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(100)};var oauth=new GoogleOAuthService(http,new SystemExternalBrowserLauncher(),GoogleApiEndpoints.Official,TimeSpan.FromMinutes(5));var center=new TransferCenterService();var observed=new List<TransferCenterSnapshot>();center.Changed+=(_,value)=>observed.Add(value);var api=new GoogleDriveApiClient(http,new GoogleAccessTokenProvider(credentials,oauth),GoogleApiEndpoints.Official,new GoogleUploadSessionStore(paths),center);var marker=Guid.NewGuid().ToString("N");GoogleDriveItem? folder=null;GoogleDriveItem? uploaded=null;var local=Path.Combine(root,"real-transfer.bin");Directory.CreateDirectory(root);await File.WriteAllBytesAsync(local,RandomNumberGenerator.GetBytes(1024*1024));try{folder=await api.CreateFolderAsync(credential.RootFolderId!,"_TEST Transfer Center v0.5.23",new Dictionary<string,string>{{"gshType","transfer-center-test"},{"gshMarker",marker}});var operation=Guid.NewGuid();uploaded=await api.UploadAsync(new(operation,folder.Id,"probe.bin",local,"application/octet-stream",new Dictionary<string,string>{{"gshType","transfer-center-test-file"},{"gshMarker",marker}}));var downloaded=await api.DownloadAsync(uploaded.Id);Assert.Equal(await File.ReadAllBytesAsync(local),downloaded);Assert.Contains(observed,value=>value.Operations.Any(item=>item.Stage==TransferStage.Uploading&&item.TotalBytes==new FileInfo(local).Length&&item.CurrentItem=="probe.bin"));Assert.Contains(observed,value=>value.Operations.Any(item=>item.Stage is TransferStage.Downloading or TransferStage.Verifying));Assert.Equal("Todo sincronizado",center.Current.GlobalStatus);}finally{if(uploaded is not null)await api.DeleteAsync(uploaded.Id);if(folder is not null)await api.DeleteAsync(folder.Id);Assert.Empty(await api.ListAsync(credential.RootFolderId!,new Dictionary<string,string>{{"gshType","transfer-center-test"},{"gshMarker",marker}}));}
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}
}
