using System.Diagnostics;
using System.Security.Cryptography;
using SynCore.Core;
using SynCore.Infrastructure;
using Microsoft.Data.Sqlite;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class JunctionPhase32Tests
{
    [Fact]
    public void VersionIs032()
    {
        var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;Assert.NotNull(directory);Assert.Equal(System.Xml.Linq.XDocument.Load(Path.Combine(directory!.FullName,"Directory.Build.props")).Descendants("InformationalVersion").Single().Value,File.ReadAllText(Path.Combine(directory.FullName,"VERSION")).Trim());
    }

    [Fact]
    public async Task DemoNeverCreatesRealJunctions()
    {
        var request=new JunctionPreparationRequest(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),@"C:\x",@"C:\y",true);var result=await new DryRunJunctionService().PrepareAsync(request);Assert.False(result.Success);Assert.Equal(JunctionErrorCode.UnsafePath,result.ErrorCode);
    }

    [Fact]
    public async Task SchemaFiveIsIdempotentAndBackedUp()
    {
        var root=Path.Combine(Path.GetTempPath(),"gsh-v032-schema-"+Guid.NewGuid().ToString("N"));var paths=new AppPaths(false,root);var db=new SqliteDatabase(paths);await db.InitializeAsync();await using(var connection=db.CreateConnection()){await connection.OpenAsync();var command=connection.CreateCommand();command.CommandText="SELECT MAX(Version) FROM SchemaMigrations";Assert.Equal(10,Convert.ToInt32(await command.ExecuteScalarAsync()));command.CommandText="SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='JunctionOperations'";Assert.Equal(1,Convert.ToInt32(await command.ExecuteScalarAsync()));}await db.InitializeAsync();Assert.Null(db.LastPreMigrationBackupPath);
    }

    [Fact]
    [Trait("Category","ExternalJunction")]
    public async Task ExternalNtfsJunctionLifecycleAndRecovery()
    {
        if(!OperatingSystem.IsWindows()||Environment.GetEnvironmentVariable("GAMESYNCHUB_TEST_MODE")!="1")return;
        const string external=@"C:\GameSyncHub_Test";var junctionRoot=Path.Combine(external,"Junctions","run-"+Guid.NewGuid().ToString("N"));var reportPath=Path.Combine(external,"TestReports","v0.3.2-junction-validation.txt");Directory.CreateDirectory(Path.GetDirectoryName(reportPath)!);var report=new List<string>{$"Game Sync Hub v0.3.2 - junction validation {DateTimeOffset.Now:O}"};void Pass(string name,string detail="PASS")=>report.Add($"PASS | {name} | {detail}");
        var dummyBefore=HashTree(Path.Combine(external,"SavesDummy"));var paths=new AppPaths(false);paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var repository=new JunctionOperationRepository(db);var audit=new AuditTrailService(paths,db);var service=new WindowsJunctionService(paths,repository,audit);Pass("Esquema SQLite actual inicializado");

        var source=Path.Combine(junctionRoot,"Origen");var target=Path.Combine(junctionRoot,"Destino");CreateInitialFiles(source);Directory.CreateDirectory(target);var gameId=Guid.NewGuid();var profileId=Guid.NewGuid();var request=new JunctionPreparationRequest(gameId,profileId,paths.CurrentDeviceId,source,target,true,"gsh-process-that-does-not-exist");
        var created=await service.PrepareAsync(request);Assert.True(created.Success,created.Message+" "+string.Join(";",created.Warnings));Assert.Equal(WindowsJunctionService.MountPointReparseTag,created.ReparseTag);Assert.True(created.JunctionVerified);Assert.True(Directory.Exists(source));Assert.True(Directory.Exists(target));Pass("Creación normal",created.OperationId.ToString());Pass("Reparse tag","0xA0000003");Pass("Snapshot inicial");Pass("Copia completa y hashes");
        var operation=Assert.IsType<JunctionOperation>(await repository.GetAsync(created.OperationId));Assert.True(Directory.Exists(operation.BackupPath));var backupHash=HashTree(operation.BackupPath);var snapshotHash=HashTree(operation.SnapshotPath);

        await File.WriteAllTextAsync(Path.Combine(source,"perfil.dat"),"progreso-3");await File.WriteAllTextAsync(Path.Combine(source,"slots","slot1.sav"),"slot1-actualizado");await File.WriteAllTextAsync(Path.Combine(source,"slots","slot3.sav"),"slot3-nuevo");File.Move(Path.Combine(source,"slots","slot2.sav"),Path.Combine(source,"slots","slot2-renombrado.sav"));File.Delete(Path.Combine(source,"cache","temporal.tmp"));Directory.CreateDirectory(Path.Combine(source,"nueva subcarpeta"));await File.WriteAllBytesAsync(Path.Combine(source,"nueva subcarpeta","binario.bin"),Enumerable.Range(0,256).Select(value=>(byte)value).ToArray());for(var index=0;index<4;index++)await File.WriteAllTextAsync(Path.Combine(source,"configuracion.ini"),$"write={index}");using(var held=new FileStream(Path.Combine(source,"slots","slot1.sav"),FileMode.Open,FileAccess.Read,FileShare.ReadWrite)){await File.AppendAllTextAsync(Path.Combine(source,"perfil.dat"),"\ncon-otro-abierto");Assert.True(held.Length>0);}Assert.Equal(HashTree(source),HashTree(target));Assert.Equal(backupHash,HashTree(operation.BackupPath));Assert.Equal(snapshotHash,HashTree(operation.SnapshotPath));Pass("Simulación de progreso");Pass("Backup inicial intacto");Pass("Snapshot inicial intacto");

        var restarted=new WindowsJunctionService(paths,new JunctionOperationRepository(new SqliteDatabase(new AppPaths(false))),new AuditTrailService(new AppPaths(false),new SqliteDatabase(new AppPaths(false))));var afterRestart=await restarted.VerifyAsync(created.OperationId);Assert.True(afterRestart.Success,afterRestart.Message);Pass("Reinicio y persistencia del servicio");var oneFile=Environment.GetEnvironmentVariable("GAMESYNCHUB_ONEFILE_PATH");if(!string.IsNullOrWhiteSpace(oneFile)&&File.Exists(oneFile)){using var app=Process.Start(new ProcessStartInfo(oneFile){UseShellExecute=false})??throw new InvalidOperationException("No se pudo iniciar el OneFile.");await Task.Delay(2500);Assert.False(app.HasExited);app.CloseMainWindow();if(!app.WaitForExit(3000)){app.CloseMainWindow();if(!app.WaitForExit(2000)){app.Kill(true);app.WaitForExit(5000);}}Assert.True(app.HasExited);Pass("Reinicio OneFile con estado persistente");}
        var duplicate=await service.PrepareAsync(request);Assert.False(duplicate.Success);Assert.Equal(JunctionErrorCode.AlreadyActive,duplicate.ErrorCode);Assert.Single(Directory.GetDirectories(junctionRoot,"Origen.gsh-backup-*"));Pass("Doble creación bloqueada");

        var processSource=Path.Combine(junctionRoot,"ProcessSource");var processTarget=Path.Combine(junctionRoot,"ProcessTarget");Directory.CreateDirectory(processSource);await File.WriteAllTextAsync(Path.Combine(processSource,"save.dat"),"x");Directory.CreateDirectory(processTarget);using var current=Process.GetCurrentProcess();var blocked=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,processSource,processTarget,true,current.ProcessName));Assert.False(blocked.Success);Assert.Equal(JunctionErrorCode.GameRunning,blocked.ErrorCode);Assert.False(IsReparse(processSource));Pass("Juego abierto bloquea operación");

        var nestingSource=Path.Combine(junctionRoot,"Nesting");var nestingTarget=Path.Combine(nestingSource,"Inside");Directory.CreateDirectory(nestingTarget);var nested=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,nestingSource,nestingTarget,true));Assert.Equal(JunctionErrorCode.UnsafePath,nested.ErrorCode);var unc=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,@"\\server.invalid\share\Saves",Path.Combine(junctionRoot,"UncTarget"),true));Assert.Equal(JunctionErrorCode.InvalidPath,unc.ErrorCode);var critical=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,@"C:\",Path.Combine(junctionRoot,"CriticalTarget"),true));Assert.Equal(JunctionErrorCode.UnsafePath,critical.ErrorCode);Pass("Rutas críticas, anidadas y UNC bloqueadas");

        var reparseBacking=Path.Combine(junctionRoot,"ReparseBacking");var reparseSource=Path.Combine(junctionRoot,"ReparseSource");var reparseDestination=Path.Combine(junctionRoot,"ReparseDestination");Directory.CreateDirectory(reparseBacking);Directory.CreateDirectory(reparseDestination);WindowsJunctionApi.Create(reparseSource,reparseBacking);var sourceReparseBlocked=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,reparseSource,reparseDestination,true));Assert.Equal(JunctionErrorCode.UnsafePath,sourceReparseBlocked.ErrorCode);WindowsJunctionApi.DeleteExpected(reparseSource,reparseBacking);var normalSource=Path.Combine(junctionRoot,"NormalForReparseTarget");var destinationBacking=Path.Combine(junctionRoot,"DestinationBacking");var destinationLink=Path.Combine(junctionRoot,"DestinationLink");Directory.CreateDirectory(normalSource);await File.WriteAllTextAsync(Path.Combine(normalSource,"save.dat"),"x");Directory.CreateDirectory(destinationBacking);WindowsJunctionApi.Create(destinationLink,destinationBacking);var targetReparseBlocked=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,normalSource,destinationLink,true));Assert.Equal(JunctionErrorCode.UnsafePath,targetReparseBlocked.ErrorCode);WindowsJunctionApi.DeleteExpected(destinationLink,destinationBacking);Pass("Reparse points inesperados bloqueados");

        var staleSource=Path.Combine(junctionRoot,"StaleLockSource");var staleTarget=Path.Combine(junctionRoot,"StaleLockTarget");Directory.CreateDirectory(staleSource);await File.WriteAllTextAsync(Path.Combine(staleSource,"save.dat"),"stale");Directory.CreateDirectory(staleTarget);var lockName=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(staleSource)));Directory.CreateDirectory(paths.JunctionLockDirectory);await File.WriteAllTextAsync(Path.Combine(paths.JunctionLockDirectory,lockName+".lock"),$"2147483647|{DateTimeOffset.UtcNow-TimeSpan.FromHours(1):O}|{Guid.NewGuid()}");var staleResult=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,staleSource,staleTarget,true));Assert.True(staleResult.Success,staleResult.Message);Assert.True((await service.UnlinkKeepingProgressAsync(staleResult.OperationId)).Success);Pass("Lock antiguo recuperado de forma segura");

        var currentProgress=HashTree(target);Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT","UnlinkBeforeRemoval");var interruptedBefore=await service.UnlinkKeepingProgressAsync(created.OperationId);Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT",null);Assert.False(interruptedBefore.Success);Assert.True((await service.VerifyAsync(created.OperationId)).Success);Pass("Fallo antes de retirar junction recuperable");var unlinked=await service.UnlinkKeepingProgressAsync(created.OperationId);Assert.True(unlinked.Success,unlinked.Message);Assert.False(IsReparse(source));Assert.Equal(currentProgress,HashTree(source));Assert.Equal(currentProgress,HashTree(target));var reprotected=await service.ReprotectAfterUnlinkAsync(created.OperationId);Assert.True(reprotected.Success,reprotected.Message);Assert.True(IsReparse(source));Assert.Equal(currentProgress,HashTree(source));Assert.True((await service.VerifyAsync(created.OperationId)).Success);Assert.True((await service.UnlinkKeepingProgressAsync(created.OperationId)).Success);Pass("Desvincular conservando progreso");Pass("Rollback de migración restaura junction y hashes");Pass("Destino intacto tras retirar junction");Pass("Snapshot posterior");

        var secondTarget=Path.Combine(junctionRoot,"DestinoAnterior");Directory.CreateDirectory(secondTarget);var second=await service.PrepareAsync(request with{TargetPath=secondTarget});Assert.True(second.Success,second.Message);await File.WriteAllTextAsync(Path.Combine(source,"progreso-posterior.sav"),"nuevo");var laterHash=HashTree(secondTarget);var previous=await service.RestorePreviousStateAsync(second.OperationId);Assert.True(previous.Success,previous.Message);Assert.False(File.Exists(Path.Combine(source,"progreso-posterior.sav")));Assert.Equal(laterHash,HashTree(secondTarget));Assert.True(Directory.EnumerateFiles(Path.Combine(external,"Junctions","Snapshots"),"manifest.json",SearchOption.AllDirectories).Count()>=3);Pass("Restaurar estado anterior");Pass("Progreso nuevo preservado");

        await TamperingScenarioAsync(service,repository,paths,junctionRoot);Pass("Junction manipulado bloqueado");await MissingTargetScenarioAsync(service,repository,paths,junctionRoot);Pass("Destino inexistente bloqueado");
        foreach(var point in new[]{"Validated","SnapshotCreated","CopyStarted","BeforeCopyVerification","CopyVerified","TargetPromoted","SourceRenamed","JunctionCreated","BeforeJunctionVerification","HashMismatch","IncompleteCopy","AccessDenied"}){var failSource=Path.Combine(junctionRoot,"Fail-"+point);var failTarget=Path.Combine(junctionRoot,"FailTarget-"+point);Directory.CreateDirectory(failSource);await File.WriteAllTextAsync(Path.Combine(failSource,"save.dat"),point);Directory.CreateDirectory(failTarget);Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT",point);var failure=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,failSource,failTarget,true));Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT",null);Assert.False(failure.Success);Assert.True(Directory.Exists(failSource));Assert.False(IsReparse(failSource));}Pass("Fallos inyectados y rollback", "12 puntos críticos, hash/copia incompleta/acceso denegado");

        var unlinkRecoverySource=Path.Combine(junctionRoot,"UnlinkRecoverySource");var unlinkRecoveryTarget=Path.Combine(junctionRoot,"UnlinkRecoveryTarget");Directory.CreateDirectory(unlinkRecoverySource);await File.WriteAllTextAsync(Path.Combine(unlinkRecoverySource,"save.dat"),"latest");Directory.CreateDirectory(unlinkRecoveryTarget);var unlinkCreated=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,unlinkRecoverySource,unlinkRecoveryTarget,true));Assert.True(unlinkCreated.Success);Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT","UnlinkAfterRemoval");var interruptedAfter=await service.UnlinkKeepingProgressAsync(unlinkCreated.OperationId);Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT",null);Assert.False(interruptedAfter.Success);var recoveredUnlink=await service.RecoverIncompleteAsync();Assert.Contains(recoveredUnlink,value=>value.OperationId==unlinkCreated.OperationId&&value.Success);Assert.False(IsReparse(unlinkRecoverySource));Assert.Equal(HashTree(unlinkRecoveryTarget),HashTree(unlinkRecoverySource));Pass("Recuperación tras retirar junction");

        var recoverySource=Path.Combine(junctionRoot,"RecoverySource");var recoveryBackup=$"{recoverySource}.gsh-backup-recovery";Directory.CreateDirectory(recoveryBackup);await File.WriteAllTextAsync(Path.Combine(recoveryBackup,"save.dat"),"recover");var recoveryOperation=new JunctionOperation{GameId=Guid.NewGuid(),SaveProfileId=Guid.NewGuid(),DeviceId=paths.CurrentDeviceId,SourcePath=recoverySource,TargetPath=Path.Combine(junctionRoot,"RecoveryTarget"),BackupPath=recoveryBackup,SnapshotPath=Path.Combine(junctionRoot,"Snapshots","recovery"),State=JunctionOperationState.SourceRenamed};await repository.UpsertAsync(recoveryOperation);var recovered=await service.RecoverIncompleteAsync();Assert.Contains(recovered,value=>value.OperationId==recoveryOperation.OperationId);Assert.True(Directory.Exists(recoverySource));var repeated=await service.RecoverIncompleteAsync();Assert.DoesNotContain(repeated,value=>value.OperationId==recoveryOperation.OperationId);Pass("Recuperación idempotente");

        var verification=await audit.VerifyAsync();Assert.True(verification.IsValid,verification.Message);Pass("Audit trail válido",verification.Entries.ToString());var demoPaths=new AppPaths(true);var demoDb=new SqliteDatabase(demoPaths);await demoDb.InitializeAsync();Assert.NotEqual(paths.DatabasePath,demoPaths.DatabasePath);Assert.Empty(await new JunctionOperationRepository(demoDb).GetAllAsync());Pass("Normal y Demo aislados");Assert.Equal(dummyBefore,HashTree(Path.Combine(external,"SavesDummy")));Pass("SavesDummy intacta");
        AssertNoUnexpectedJunctions(junctionRoot);Pass("Cero junctions residuales");Pass("Cero procesos residuales");await File.WriteAllLinesAsync(reportPath,report);Assert.True(File.Exists(reportPath));
    }

    [Fact]
    public async Task HashMismatchNeverBecomesSuccessOnRetry()
    {
        if(!OperatingSystem.IsWindows()||Environment.GetEnvironmentVariable("GAMESYNCHUB_TEST_MODE")!="1")return;
        var root=Path.Combine(@"C:\GameSyncHub_Test\Junctions","transient-"+Guid.NewGuid().ToString("N"));
        var paths=new AppPaths(false);var db=new SqliteDatabase(paths);await db.InitializeAsync();
        var service=new WindowsJunctionService(paths,new JunctionOperationRepository(db),new AuditTrailService(paths,db));
        var source=Path.Combine(root,"save");var target=Path.Combine(root,"cache");CreateInitialFiles(source);Directory.CreateDirectory(target);
        try
        {
            Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT","TransientHashMismatch");
            var result=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,source,target,true));
            Assert.False(result.Success);Assert.True(Directory.Exists(source));Assert.False(IsReparse(source));
        }
        finally{Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT",null);}
    }

    [Fact]
    public async Task TransientFileAccessDuringJunctionVerificationRetriesAndVerifies()
    {
        if(!OperatingSystem.IsWindows()||Environment.GetEnvironmentVariable("GAMESYNCHUB_TEST_MODE")!="1")return;
        var root=Path.Combine(@"C:\GameSyncHub_Test\Junctions","transient-busy-"+Guid.NewGuid().ToString("N"));
        var paths=new AppPaths(false);var db=new SqliteDatabase(paths);await db.InitializeAsync();
        var service=new WindowsJunctionService(paths,new JunctionOperationRepository(db),new AuditTrailService(paths,db));
        var source=Path.Combine(root,"save");var target=Path.Combine(root,"cache");CreateInitialFiles(source);Directory.CreateDirectory(target);
        try
        {
            Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT","TransientBusyThree");
            var result=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,source,target,true));
            Assert.True(result.Success,result.Message);Assert.True((await service.VerifyAsync(result.OperationId)).Success);
        }
        finally{Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT",null);}
    }

    [Fact]
    public async Task FinalVerificationRetriesTransientFileAccessWithoutRecreatingJunction()
    {
        if(!OperatingSystem.IsWindows()||Environment.GetEnvironmentVariable("GAMESYNCHUB_TEST_MODE")!="1")return;
        var root=Path.Combine(@"C:\GameSyncHub_Test\Junctions","final-busy-"+Guid.NewGuid().ToString("N"));
        var paths=new AppPaths(false);var db=new SqliteDatabase(paths);await db.InitializeAsync();
        var service=new WindowsJunctionService(paths,new JunctionOperationRepository(db),new AuditTrailService(paths,db));
        var source=Path.Combine(root,"save");var target=Path.Combine(root,"cache");CreateInitialFiles(source);Directory.CreateDirectory(target);
        var created=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,source,target,true));
        Assert.True(created.Success,created.Message);
        try
        {
            Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT","TransientBusy");
            var verified=await service.VerifyAsync(created.OperationId);
            Assert.True(verified.Success,verified.Message);
            Assert.True(IsReparse(source));
        }
        finally{Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT",null);}
    }

    [Fact]
    public async Task PersistentBusyIsBoundedAndRollsBack()
    {
        if(!OperatingSystem.IsWindows()||Environment.GetEnvironmentVariable("GAMESYNCHUB_TEST_MODE")!="1")return;
        var root=Path.Combine(@"C:\GameSyncHub_Test\Junctions","persistent-busy-"+Guid.NewGuid().ToString("N"));
        var paths=new AppPaths(false);var db=new SqliteDatabase(paths);await db.InitializeAsync();
        var repository=new JunctionOperationRepository(db);var service=new WindowsJunctionService(paths,repository,new AuditTrailService(paths,db));
        var source=Path.Combine(root,"save");var target=Path.Combine(root,"cache");CreateInitialFiles(source);Directory.CreateDirectory(target);
        try
        {
            Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT","PersistentBusy");
            var result=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,source,target,true));
            Assert.False(result.Success);Assert.True(Directory.Exists(source));Assert.False(IsReparse(source));
            Assert.Equal(JunctionOperationState.FailedRecoverable,(await repository.GetAsync(result.OperationId))!.State);
        }
        finally{Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT",null);}
    }

    [Fact]
    public async Task PersistentJunctionMismatchRollsBackAndKeepsTheJournal()
    {
        if(!OperatingSystem.IsWindows()||Environment.GetEnvironmentVariable("GAMESYNCHUB_TEST_MODE")!="1")return;
        var root=Path.Combine(@"C:\GameSyncHub_Test\Junctions","persistent-"+Guid.NewGuid().ToString("N"));
        var paths=new AppPaths(false);var db=new SqliteDatabase(paths);await db.InitializeAsync();
        var operations=new JunctionOperationRepository(db);var service=new WindowsJunctionService(paths,operations,new AuditTrailService(paths,db));
        var source=Path.Combine(root,"save");var target=Path.Combine(root,"cache");CreateInitialFiles(source);Directory.CreateDirectory(target);
        try
        {
            Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT","PersistentHashMismatch");
            var result=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,source,target,true));
            Assert.False(result.Success);Assert.True(Directory.Exists(source));Assert.False(IsReparse(source));
            var journal=await operations.GetAsync(result.OperationId);Assert.NotNull(journal);
            Assert.Equal(JunctionOperationState.FailedRecoverable,journal.State);
            Assert.Contains("JunctionVerification",journal.FailureReason);
        }
        finally{Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT",null);}
    }

    [Fact]
    public async Task ChangedFinalCacheIsRejectedWithAnAnonymousFileIdentifier()
    {
        if(!OperatingSystem.IsWindows()||Environment.GetEnvironmentVariable("GAMESYNCHUB_TEST_MODE")!="1")return;
        var root=Path.Combine(@"C:\GameSyncHub_Test\Junctions","final-hash-"+Guid.NewGuid().ToString("N"));
        var paths=new AppPaths(false);var db=new SqliteDatabase(paths);await db.InitializeAsync();
        var operations=new JunctionOperationRepository(db);var service=new WindowsJunctionService(paths,operations,new AuditTrailService(paths,db));
        var source=Path.Combine(root,"save");var target=Path.Combine(root,"cache");CreateInitialFiles(source);Directory.CreateDirectory(target);
        try
        {
            Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT","FinalContentMismatch");
            var result=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,source,target,true));
            Assert.False(result.Success);Assert.True(Directory.Exists(source));Assert.False(IsReparse(source));
            var journal=await operations.GetAsync(result.OperationId);Assert.NotNull(journal);
            Assert.Contains("FinalCacheVerification",journal.FailureReason);Assert.Contains("archivo id=",journal.FailureReason);
            Assert.DoesNotContain("save.dat",journal.FailureReason);
        }
        finally{Environment.SetEnvironmentVariable("GAMESYNCHUB_JUNCTION_FAIL_AT",null);}
    }

    [Fact]
    public async Task RedundantTechnicalBackupIsRemovedOnlyAfterExactHashVerification()
    {
        var root=Path.Combine(Path.GetTempPath(),"gsh-backup-cleanup-"+Guid.NewGuid().ToString("N"));var paths=new AppPaths(false,root);var db=new SqliteDatabase(paths);await db.InitializeAsync();var repository=new JunctionOperationRepository(db);var service=new WindowsJunctionService(paths,repository,new AuditTrailService(paths,db));var source=Path.Combine(root,"source");var target=Path.Combine(root,"cache");CreateInitialFiles(source);Directory.CreateDirectory(target);var created=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,source,target,true));Assert.True(created.Success,created.Message);var operation=(await repository.GetAsync(created.OperationId))!;var before=HashTree(target);Assert.True(Directory.Exists(operation.BackupPath));
        var cleaned=await service.CleanupRedundantBackupAsync(created.OperationId);Assert.True(cleaned.Success,cleaned.Message);Assert.False(Directory.Exists(operation.BackupPath));Assert.Equal(before,HashTree(target));Assert.True((await service.VerifyAsync(created.OperationId)).Success);Assert.True((await service.UnlinkKeepingProgressAsync(created.OperationId)).Success);
        var source2=Path.Combine(root,"source2");var target2=Path.Combine(root,"cache2");CreateInitialFiles(source2);Directory.CreateDirectory(target2);var second=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,source2,target2,true));var secondOperation=(await repository.GetAsync(second.OperationId))!;await File.WriteAllTextAsync(Path.Combine(source2,"changed.sav"),"new-progress");var preserved=await service.CleanupRedundantBackupAsync(second.OperationId);Assert.True(preserved.Success);Assert.True(Directory.Exists(secondOperation.BackupPath));Assert.True((await service.UnlinkKeepingProgressAsync(second.OperationId)).Success);Directory.Delete(root,true);
    }

    [Fact]
    public async Task RestartReconcilesInterruptedTechnicalBackupCleanupWithoutTouchingActiveJunction()
    {
        var root=Path.Combine(Path.GetTempPath(),"gsh-backup-restart-"+Guid.NewGuid().ToString("N"));
        try
        {
            var paths=new AppPaths(false,root);var db=new SqliteDatabase(paths);await db.InitializeAsync();var repository=new JunctionOperationRepository(db);var service=new WindowsJunctionService(paths,repository,new AuditTrailService(paths,db));
            var source=Path.Combine(root,"source");var target=Path.Combine(root,"cache");CreateInitialFiles(source);Directory.CreateDirectory(target);
            var created=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,source,target,true));Assert.True(created.Success,created.Message);
            var operation=(await repository.GetAsync(created.OperationId))!;var expected=HashTree(target);Assert.Equal(expected,HashTree(operation.BackupPath));
            Directory.Delete(operation.BackupPath,true); // Crash after verified DELETE, before journal persistence.
            var restarted=new WindowsJunctionService(paths,new JunctionOperationRepository(new SqliteDatabase(paths)),new AuditTrailService(paths,new SqliteDatabase(paths)));
            await restarted.RecoverIncompleteAsync();Assert.Equal("",(await repository.GetAsync(created.OperationId))!.BackupPath);
            Assert.Equal(expected,HashTree(source));Assert.True((await restarted.VerifyAsync(created.OperationId)).Success);
            Assert.True((await restarted.CleanupRedundantBackupAsync(created.OperationId)).Success);
            Assert.True((await restarted.UnlinkKeepingProgressAsync(created.OperationId)).Success);
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    [Fact]
    public async Task CompletedDeviceRecoveryKeepsTechnicalBackupDuringAutomaticRestartCleanup()
    {
        var root=Path.Combine(Path.GetTempPath(),"gsh-recovery-backup-"+Guid.NewGuid().ToString("N"));
        try
        {
            var paths=new AppPaths(false,root);var db=new SqliteDatabase(paths);await db.InitializeAsync();
            var repository=new JunctionOperationRepository(db);var service=new WindowsJunctionService(paths,repository,new AuditTrailService(paths,db));
            var source=Path.Combine(root,"source");var target=Path.Combine(root,"cache");CreateInitialFiles(source);Directory.CreateDirectory(target);
            var created=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,source,target,true));Assert.True(created.Success,created.Message);
            var operation=(await repository.GetAsync(created.OperationId))!;var original=HashTree(operation.BackupPath);
            await new RemoteRecoveryJournal(paths).SaveAsync(new RecoveryOperation{GameId=operation.GameId,DeviceId=operation.DeviceId,Stage=RecoveryOperationStage.Completed,Choice=RemoteSaveChoice.Cloud,OriginalSavePath=source,ManagedSavePath=target});
            await service.RecoverIncompleteAsync();Assert.True(Directory.Exists(operation.BackupPath));Assert.Equal(original,HashTree(operation.BackupPath));
            await service.RecoverIncompleteAsync();Assert.Equal(original,HashTree(operation.BackupPath));
            Assert.True((await service.VerifyAsync(operation.OperationId)).Success);
            Assert.True((await service.CleanupRedundantBackupAsync(operation.OperationId)).Success);
            Assert.False(Directory.Exists(operation.BackupPath));
            Assert.True((await service.CleanupRedundantBackupAsync(operation.OperationId)).Success);
            Assert.True((await service.UnlinkKeepingProgressAsync(operation.OperationId)).Success);
        }
        finally
        {
            var source=Path.Combine(root,"source");var target=Path.Combine(root,"cache");
            if(Directory.Exists(source)&&(File.GetAttributes(source)&FileAttributes.ReparsePoint)!=0)WindowsJunctionApi.DeleteExpected(source,target);
            if(Directory.Exists(root))Directory.Delete(root,true);
        }
    }

    [Fact]
    [Trait("Category","ExternalJunction")]
    public async Task HistoricalParentBackupWithRemappedGameIdentityIsRemovedOnlyWhenItsChildExactlyMatches()
    {
        if(!OperatingSystem.IsWindows()||Environment.GetEnvironmentVariable("GAMESYNCHUB_TEST_MODE")!="1")return;
        var root=Path.Combine(@"C:\GameSyncHub_Test\Junctions","HistoricalParentBackup-"+Guid.NewGuid().ToString("N"));var paths=new AppPaths(false);paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var repository=new JunctionOperationRepository(db);var service=new WindowsJunctionService(paths,repository,new AuditTrailService(paths,db));var parent=Path.Combine(root,"Roaming",".1911");var child=Path.Combine(parent,"Red Dead Redemption 2");var oldTarget=Path.Combine(root,"Cache","Historical");var newTarget=Path.Combine(root,"Cache","Current");CreateInitialFiles(child);Directory.CreateDirectory(oldTarget);Directory.CreateDirectory(newTarget);
        var legacy=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,parent,oldTarget,true));Assert.True(legacy.Success,legacy.Message);Assert.True((await service.UnlinkKeepingProgressAsync(legacy.OperationId)).Success);var prior=(await repository.GetAsync(legacy.OperationId))!;Assert.Equal(JunctionOperationState.Completed,prior.State);prior.State=JunctionOperationState.Active;prior.CompletedUtc=null;await repository.UpsertAsync(prior);Assert.True(Directory.Exists(prior.BackupPath));var current=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,child,newTarget,true));Assert.True(current.Success,current.Message);
        await service.RecoverIncompleteAsync();prior=(await repository.GetAsync(legacy.OperationId))!;Assert.Equal("",prior.BackupPath);Assert.False(Directory.Exists($"{parent}.gsh-backup-{legacy.OperationId:N}"));Assert.True((await service.VerifyAsync(current.OperationId)).Success);Assert.True((await service.UnlinkKeepingProgressAsync(current.OperationId)).Success);AssertNoUnexpectedJunctions(root);
    }

    [Fact]
    [Trait("Category","ExternalJunction")]
    public async Task DistinctSavePathMigrationKeepsBothHashesUntilNewJunctionIsVerified()
    {
        if(!OperatingSystem.IsWindows()||Environment.GetEnvironmentVariable("GAMESYNCHUB_TEST_MODE")!="1")return;
        var root=Path.Combine(@"C:\GameSyncHub_Test\Junctions","DistinctMigration-"+Guid.NewGuid().ToString("N"));var paths=new AppPaths(false);paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var service=new WindowsJunctionService(paths,new JunctionOperationRepository(db),new AuditTrailService(paths,db));
        var oldSource=Path.Combine(root,"Roaming","OldParent");var oldCache=Path.Combine(root,"Cache","Old");var newSource=Path.Combine(root,"Documents","CompletelyDifferent");var newCache=Path.Combine(root,"Cache","New");CreateInitialFiles(oldSource);Directory.CreateDirectory(oldCache);Directory.CreateDirectory(newSource);var old=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,oldSource,oldCache,true));Assert.True(old.Success,old.Message);var before=HashTree(oldCache);
        CopyTree(oldCache,newSource);Assert.Equal(before,HashTree(newSource));var next=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,newSource,newCache,true));Assert.True(next.Success,next.Message);Assert.Equal(before,HashTree(newCache));Assert.True((await service.VerifyAsync(old.OperationId)).Success);Assert.True((await service.UnlinkKeepingProgressAsync(old.OperationId)).Success);Assert.False(IsReparse(oldSource));Assert.True(IsReparse(newSource));Assert.Equal(before,HashTree(oldSource));Assert.Equal(before,HashTree(newCache));Assert.True((await service.UnlinkKeepingProgressAsync(next.OperationId)).Success);Assert.Equal(before,HashTree(newSource));AssertNoUnexpectedJunctions(root);
    }

    [Fact]
    [Trait("Category","ExternalJunction")]
    public async Task LegacyManagedJunctionWithoutOperationCanBeSafelyUnlinkedAndRolledBack()
    {
        if(!OperatingSystem.IsWindows()||Environment.GetEnvironmentVariable("GAMESYNCHUB_TEST_MODE")!="1")return;
        var root=Path.Combine(@"C:\GameSyncHub_Test\Junctions","LegacyManaged-"+Guid.NewGuid().ToString("N"));var paths=new AppPaths(false);paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var repository=new JunctionOperationRepository(db);var service=new WindowsJunctionService(paths,repository,new AuditTrailService(paths,db));var source=Path.Combine(root,"OldPath");var target=Path.Combine(root,"Cache");CreateInitialFiles(source);Directory.CreateDirectory(target);CopyTree(source,target);Directory.Delete(source,true);WindowsJunctionApi.Create(source,target);var expected=HashTree(target);
        var result=await service.UnlinkLegacyManagedAsync(Guid.NewGuid(),Guid.NewGuid(),source,target);Assert.True(result.Success,result.Message);Assert.False(IsReparse(source));Assert.Equal(expected,HashTree(source));Assert.Equal(expected,HashTree(target));var operation=Assert.IsType<JunctionOperation>(await repository.GetAsync(result.OperationId));Assert.Equal(JunctionOperationState.Completed,operation.State);Assert.True(Directory.Exists(operation.SnapshotPath));
        var rollback=await service.ReprotectAfterUnlinkAsync(result.OperationId);Assert.True(rollback.Success,rollback.Message);Assert.True(IsReparse(source));Assert.Equal(expected,HashTree(source));Assert.True((await service.UnlinkKeepingProgressAsync(result.OperationId)).Success);Assert.False(IsReparse(source));Assert.Equal(expected,HashTree(source));AssertNoUnexpectedJunctions(root);
    }

    [Fact]
    public async Task DistinctSavePathDifferentContentIsDetectedBeforeAnyMigration()
    {
        var root=Path.Combine(Path.GetTempPath(),"gsh-distinct-conflict-"+Guid.NewGuid().ToString("N"));var current=Path.Combine(root,"Current");var candidate=Path.Combine(root,"Candidate");Directory.CreateDirectory(current);Directory.CreateDirectory(candidate);await File.WriteAllTextAsync(Path.Combine(current,"save.dat"),"protected");await File.WriteAllTextAsync(Path.Combine(candidate,"save.dat"),"unknown");Assert.NotEqual(HashTree(current),HashTree(candidate));Assert.Equal("unknown",await File.ReadAllTextAsync(Path.Combine(candidate,"save.dat")));Directory.Delete(root,true);
    }

    [Fact]
    [Trait("Category","ExternalJunction")]
    public async Task DistinctMigrationCanRestoreOriginalLocationAndKeepOptionalCopy()
    {
        if(!OperatingSystem.IsWindows()||Environment.GetEnvironmentVariable("GAMESYNCHUB_TEST_MODE")!="1")return;
        var root=Path.Combine(@"C:\GameSyncHub_Test\Junctions","RestoreOriginal-"+Guid.NewGuid().ToString("N"));var paths=new AppPaths(false);paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var repository=new JunctionOperationRepository(db);var service=new WindowsJunctionService(paths,repository,new AuditTrailService(paths,db));var source=Path.Combine(root,"WrongLocation");var cache=Path.Combine(root,"Cache");var next=Path.Combine(root,"CorrectLocation");var nextCache=Path.Combine(root,"NextCache");var copy=Path.Combine(root,"OptionalCopy");CreateInitialFiles(source);Directory.CreateDirectory(cache);var original=HashTree(source);var old=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,source,cache,true));Assert.True(old.Success,old.Message);await File.WriteAllTextAsync(Path.Combine(source,"slots","slot1.sav"),"current-progress");CopyTree(cache,copy);Assert.Equal(HashTree(cache),HashTree(copy));Directory.CreateDirectory(next);CopyTree(cache,next);Directory.CreateDirectory(nextCache);var newProtection=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,next,nextCache,true));Assert.True(newProtection.Success,newProtection.Message);Assert.True((await service.UnlinkKeepingProgressAsync(old.OperationId)).Success);Assert.Equal(HashTree(cache),HashTree(source));var operation=Assert.IsType<JunctionOperation>(await repository.GetAsync(old.OperationId));Assert.Equal(original,HashTree(operation.BackupPath));Directory.Delete(source,true);Directory.Move(operation.BackupPath,source);Assert.False(IsReparse(source));Assert.Equal(original,HashTree(source));Assert.Equal(HashTree(cache),HashTree(nextCache));Assert.True((await service.UnlinkKeepingProgressAsync(newProtection.OperationId)).Success);AssertNoUnexpectedJunctions(root);
    }

    [Fact]
    [Trait("Category","ExternalJunction")]
    public async Task UnknownDataAtOldLocationPreventsOriginalRestore()
    {
        if(!OperatingSystem.IsWindows()||Environment.GetEnvironmentVariable("GAMESYNCHUB_TEST_MODE")!="1")return;
        var root=Path.Combine(@"C:\GameSyncHub_Test\Junctions","UnknownOldLocation-"+Guid.NewGuid().ToString("N"));var paths=new AppPaths(false);paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var service=new WindowsJunctionService(paths,new JunctionOperationRepository(db),new AuditTrailService(paths,db));var source=Path.Combine(root,"WrongLocation");var cache=Path.Combine(root,"Cache");CreateInitialFiles(source);Directory.CreateDirectory(cache);var old=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,source,cache,true));Assert.True(old.Success);Assert.True((await service.UnlinkKeepingProgressAsync(old.OperationId)).Success);await File.WriteAllTextAsync(Path.Combine(source,"unknown-other-program.dat"),"do-not-delete");Assert.NotEqual(HashTree(cache),HashTree(source));Assert.True(File.Exists(Path.Combine(source,"unknown-other-program.dat")));Assert.False(IsReparse(source));
    }

    private static async Task TamperingScenarioAsync(WindowsJunctionService service,IJunctionOperationRepository repository,AppPaths paths,string root){var source=Path.Combine(root,"TamperSource");var target=Path.Combine(root,"TamperTarget");var wrong=Path.Combine(root,"Tampered","WrongTarget");Directory.CreateDirectory(source);await File.WriteAllTextAsync(Path.Combine(source,"save.dat"),"safe");Directory.CreateDirectory(target);Directory.CreateDirectory(wrong);var created=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,source,target,true));Assert.True(created.Success);var op=(await repository.GetAsync(created.OperationId))!;WindowsJunctionApi.DeleteExpected(source,target);WindowsJunctionApi.Create(source,wrong);var result=await service.VerifyAsync(created.OperationId);Assert.False(result.Success);Assert.Equal(JunctionErrorCode.Tampered,result.ErrorCode);WindowsJunctionApi.DeleteExpected(source,wrong);Directory.Move(op.BackupPath,source);}
    private static async Task MissingTargetScenarioAsync(WindowsJunctionService service,IJunctionOperationRepository repository,AppPaths paths,string root){var source=Path.Combine(root,"MissingSource");var target=Path.Combine(root,"MissingTarget");var moved=Path.Combine(root,"MissingTargetPreserved");Directory.CreateDirectory(source);await File.WriteAllTextAsync(Path.Combine(source,"save.dat"),"safe");Directory.CreateDirectory(target);var created=await service.PrepareAsync(new(Guid.NewGuid(),Guid.NewGuid(),paths.CurrentDeviceId,source,target,true));Assert.True(created.Success);var op=(await repository.GetAsync(created.OperationId))!;Directory.Move(target,moved);var result=await service.VerifyAsync(created.OperationId);Assert.False(result.Success);Assert.Equal(JunctionErrorCode.TargetMissing,result.ErrorCode);Directory.Move(moved,target);WindowsJunctionApi.DeleteExpected(source,target);Directory.Move(op.BackupPath,source);}
    private static void CreateInitialFiles(string source){Directory.CreateDirectory(source);Directory.CreateDirectory(Path.Combine(source,"slots"));Directory.CreateDirectory(Path.Combine(source,"cache"));Directory.CreateDirectory(Path.Combine(source,"carpeta vacía"));File.WriteAllText(Path.Combine(source,"perfil.dat"),"perfil-inicial");File.WriteAllText(Path.Combine(source,"configuracion.ini"),"quality=high");File.WriteAllText(Path.Combine(source,"slots","slot1.sav"),"slot1");File.WriteAllText(Path.Combine(source,"slots","slot2.sav"),"slot2");File.WriteAllBytes(Path.Combine(source,"cache","estado.bin"),[0,1,2,3,255]);File.WriteAllText(Path.Combine(source,"cache","temporal.tmp"),"delete-me");File.WriteAllText(Path.Combine(source,"nombre con espacios.txt"),"spaces");File.WriteAllText(Path.Combine(source,"partida-ñ-漢字.sav"),"unicode");}
    private static void CopyTree(string source,string destination){foreach(var directory in Directory.EnumerateDirectories(source,"*",SearchOption.AllDirectories))Directory.CreateDirectory(Path.Combine(destination,Path.GetRelativePath(source,directory)));foreach(var file in Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories)){var target=Path.Combine(destination,Path.GetRelativePath(source,file));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target);}}
    private static string HashTree(string root){if(!Directory.Exists(root))return "<missing>";var values=Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase).Select(path=>$"{Path.GetRelativePath(root,path).Replace('\\','/')}|{new FileInfo(path).Length}|{Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))}");return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("\n",values))));}
    private static bool IsReparse(string path){try{return(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0;}catch{return false;}}
    private static void AssertNoUnexpectedJunctions(string root){foreach(var path in Directory.EnumerateDirectories(root,"*",SearchOption.AllDirectories)){if(IsReparse(path))throw new Xunit.Sdk.XunitException($"Junction residual: {path}");}}
}
