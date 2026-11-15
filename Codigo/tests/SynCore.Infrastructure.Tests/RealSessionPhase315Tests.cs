using System.Diagnostics;
using SynCore.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class RealSessionPhase315Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v0315-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();foreach(var process in Process.GetProcessesByName("SynCore.FakeGame")){try{if(process.MainModule?.FileName.StartsWith(root,StringComparison.OrdinalIgnoreCase)==true)process.Kill(true);}catch{}finally{process.Dispose();}}if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact] public void VersionAndPhaseAreCentralized(){var version=File.ReadAllText(Path.Combine(FindCodigo(),"VERSION")).Trim();Assert.Equal(version,AppVersionInfo.Version);Assert.Equal("2.1",AppVersionInfo.Phase);Assert.Equal("v"+version,AppVersionInfo.HeaderLabel);}

    [Fact] public async Task RealFakeGameRemainsAliveAndExitsCleanly()
    {
        var process=Start("none",3);await Task.Delay(700);Assert.False(process.HasExited);await process.WaitForExitAsync();Assert.Equal(0,process.ExitCode);Assert.True(File.Exists(Path.Combine(root,"Saves","partida-prueba.sav")));
    }

    [Theory]
    [InlineData("save","partida-prueba.sav")]
    [InlineData("config","configuracion.ini")]
    [InlineData("slow","escritura-lenta.sav")]
    [InlineData("lock","archivo-bloqueado.sav")]
    [InlineData("slot","slots")]
    [InlineData("large","partida-grande.sav")]
    public async Task RealFakeGameExercisesControlledSaveOperations(string action,string expected)
    {
        var process=Start(action,0,"--large-bytes","1048576","--lock-ms","300","--delay-ms","10");await process.WaitForExitAsync();Assert.Equal(0,process.ExitCode);var path=Path.Combine(root,"Saves",expected);Assert.True(File.Exists(path)||Directory.Exists(path));
    }

    [Fact] public async Task RealFakeGameCrashUsesDocumentedExitCode(){var process=Start("crash",0);await process.WaitForExitAsync();Assert.Equal(70,process.ExitCode);Assert.True(File.Exists(Path.Combine(root,"Saves","partida-prueba.sav")));}

    [Fact] public async Task RealFakeGameHelperOutlivesMainAndWritesAfterExit()
    {
        var process=Start("none",1,"--spawn-helper","--helper-seconds","3","--write-after-main-exit");await process.WaitForExitAsync();Assert.Equal(0,process.ExitCode);
        var save=Path.Combine(root,"Saves","partida-prueba.sav");string? content=null;
        for(var attempt=0;attempt<20&&content?.Contains("helper=",StringComparison.Ordinal)!=true;attempt++){await Task.Delay(250);try{content=await File.ReadAllTextAsync(save);}catch(IOException){}}
        Assert.Contains("helper=",content);
    }

    [Fact] public async Task ProcessRuntimeRejectsSameNameFromAnotherInstallation()
    {
        var source=Path.GetDirectoryName(FakeGameExe())!;var a=Path.Combine(root,"install-a");var b=Path.Combine(root,"install-b");CopyOutput(source,a);CopyOutput(source,b);var pa=StartAt(Path.Combine(a,"SynCore.FakeGame.exe"),Path.Combine(root,"SavesA"),4);var pb=StartAt(Path.Combine(b,"SynCore.FakeGame.exe"),Path.Combine(root,"SavesB"),4);try{await Task.Delay(600);var runtime=new RealProcessRuntime();var found=runtime.FindCandidates(new(DateTimeOffset.UtcNow-TimeSpan.FromSeconds(5),"SynCore.FakeGame",[],Path.Combine(a,"SynCore.FakeGame.exe"),a));Assert.Contains(found,value=>value.ProcessId==pa.Id);Assert.DoesNotContain(found,value=>value.ProcessId==pb.Id);}finally{if(!pa.HasExited)pa.Kill(true);if(!pb.HasExited)pb.Kill(true);await Task.WhenAll(pa.WaitForExitAsync(),pb.WaitForExitAsync());}
    }

    [Fact] public async Task DirectSessionWithoutContentChangeCreatesNoPackageOrCommit()
    {
        var fixture=await CreateEngineAsync("direct-noop");await PublishInitialAsync(fixture);var before=(await fixture.Remote.ListCommitsAsync(fixture.Game)).Count;var direct=await fixture.Engine.RegisterDirectLaunchAsync(fixture.Game,FakeGameExe(),321,DateTimeOffset.UtcNow);Assert.True(direct.Success);var set=await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId);var completed=await fixture.Engine.CompleteSessionAsync(fixture.Game,set!.ActiveSessionId!.Value);Assert.True(completed.Success,completed.Message);Assert.Equal(before,(await fixture.Remote.ListCommitsAsync(fixture.Game)).Count);
    }

    [Fact] public async Task DirectSessionWithChangeRotatesCurrentAndPrevious()
    {
        var fixture=await CreateEngineAsync("direct-change");await PublishInitialAsync(fixture);var initial=(await fixture.Remote.ReadStateAsync(fixture.Game))!;Assert.True((await fixture.Engine.RegisterDirectLaunchAsync(fixture.Game,FakeGameExe(),322,DateTimeOffset.UtcNow)).Success);await File.AppendAllTextAsync(Path.Combine(fixture.Active,"partida-prueba.sav"),"avance-directo\n");var set=await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId);var completed=await fixture.Engine.CompleteSessionAsync(fixture.Game,set!.ActiveSessionId!.Value);Assert.True(completed.Success,completed.Message);var after=(await fixture.Remote.ReadStateAsync(fixture.Game))!;Assert.NotEqual(initial.CurrentPackageId,after.CurrentPackageId);Assert.Equal(initial.CurrentPackageId,after.PreviousPackageId);Assert.Equal(initial.CurrentPackageId,(await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!.PreviousPackageId);
    }

    [Fact] public async Task DiscardedConflictVariantCanBeRestoredAsNewCommit()
    {
        var fixture=await CreateEngineAsync("restore-conflict");await PublishInitialAsync(fixture);var baseState=(await fixture.Remote.ReadStateAsync(fixture.Game))!;Assert.True((await fixture.Engine.PrepareForPlayAsync(fixture.Game)).Success);await File.AppendAllTextAsync(Path.Combine(fixture.Active,"partida-prueba.sav"),"rama-local\n");var set=await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId);Assert.True((await fixture.Engine.CompleteSessionAsync(fixture.Game,set!.ActiveSessionId!.Value)).Success);var localState=(await fixture.Remote.ReadStateAsync(fixture.Game))!;
        var alternative=Path.Combine(root,"alternative");Directory.CreateDirectory(alternative);await File.WriteAllTextAsync(Path.Combine(alternative,"partida-prueba.sav"),"rama-remota");var operation=Guid.NewGuid();var package=await fixture.Codec.CreateAsync(alternative,Path.Combine(fixture.Paths.CloudPackageDirectory,operation.ToString("N")+".gshpack"),fixture.Game,CloudIdentity.SaveSetId(fixture.Game),fixture.Paths.CurrentDeviceId,baseState.CurrentCommitId,operation);var validation=await fixture.Codec.ValidateAsync(package.LocalPath,fixture.Game,CloudIdentity.SaveSetId(fixture.Game));var remoteCommit=new RemoteCommit{CommitId=validation.Manifest.CommitId,ParentCommitId=baseState.CurrentCommitId,PackageId=package.PackageId,PackageHash=package.PackageHash,ManifestHash=package.ManifestHash,GameId=fixture.Game,SaveSetId=CloudIdentity.SaveSetId(fixture.Game),DeviceId=Guid.NewGuid(),OperationId=operation,FileCount=validation.Manifest.FileCount,TotalBytes=validation.Manifest.TotalBytes,CreatedUtc=validation.Manifest.CreatedUtc};await fixture.Remote.PutPackageAsync(package);await fixture.Remote.PutCommitAsync(remoteCommit);
        var conflict=new CloudConflict{GameId=fixture.Game,SaveSetId=CloudIdentity.SaveSetId(fixture.Game),BaseCommitId=baseState.CurrentCommitId!,LocalCommitId=localState.CurrentCommitId!,RemoteCommitId=remoteCommit.CommitId};await fixture.Repository.UpsertConflictAsync(conflict);var resolved=await fixture.Engine.ResolveConflictAsync(conflict.ConflictId,localState.CurrentCommitId!);Assert.True(resolved.Success,resolved.Message);var restored=await fixture.Engine.RestoreConflictRecoveryAsync(conflict.ConflictId);Assert.True(restored.Success,restored.Message);Assert.Equal("rama-remota",(await File.ReadAllTextAsync(Path.Combine(fixture.Active,"partida-prueba.sav"))).Trim());Assert.NotEqual(resolved.CommitId,restored.CommitId);
    }

    [Fact] public async Task IdenticalPayloadConflictIsAutoResolvedWithoutComparingCommitMetadata()
    {
        var fixture=await CreateEngineAsync("synthetic-conflict");await PublishInitialAsync(fixture);var baseState=(await fixture.Remote.ReadStateAsync(fixture.Game))!;
        Assert.True((await fixture.Engine.PrepareForPlayAsync(fixture.Game)).Success);await File.AppendAllTextAsync(Path.Combine(fixture.Active,"partida-prueba.sav"),"migrated\n");var set=(await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!;Assert.True((await fixture.Engine.CompleteSessionAsync(fixture.Game,set.ActiveSessionId!.Value)).Success);var localState=(await fixture.Remote.ReadStateAsync(fixture.Game))!;
        var remoteCommit=await CreateRemoteBranchAsync(fixture,baseState.CurrentCommitId!,fixture.Active);var conflict=new CloudConflict{GameId=fixture.Game,SaveSetId=CloudIdentity.SaveSetId(fixture.Game),BaseCommitId=baseState.CurrentCommitId!,LocalCommitId=localState.CurrentCommitId!,RemoteCommitId=remoteCommit.CommitId};await fixture.Repository.UpsertConflictAsync(conflict);
        var review=await fixture.Engine.ReviewConflictAsync(conflict.ConflictId);Assert.NotNull(review);Assert.True(review!.PayloadsEqual);Assert.NotEqual(review.Local.CommitId,review.Remote.CommitId);Assert.Empty(review.DifferentFiles);var resolved=await fixture.Engine.AutoResolveSyntheticConflictAsync(conflict.ConflictId);Assert.True(resolved.Success,resolved.Message);Assert.Empty(await fixture.Repository.GetOpenConflictsAsync(fixture.Game));Assert.Equal(CloudEngineState.Synced,(await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!.State);
    }

    [Fact] public async Task DifferentPayloadConflictStaysOpenUntilPlayerChoosesABranch()
    {
        var fixture=await CreateEngineAsync("choice-conflict");await PublishInitialAsync(fixture);var baseState=(await fixture.Remote.ReadStateAsync(fixture.Game))!;
        Assert.True((await fixture.Engine.PrepareForPlayAsync(fixture.Game)).Success);await File.AppendAllTextAsync(Path.Combine(fixture.Active,"partida-prueba.sav"),"local\n");var set=(await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!;Assert.True((await fixture.Engine.CompleteSessionAsync(fixture.Game,set.ActiveSessionId!.Value)).Success);var localState=(await fixture.Remote.ReadStateAsync(fixture.Game))!;
        var alternative=Path.Combine(root,"choice-remote");Directory.CreateDirectory(alternative);await File.WriteAllTextAsync(Path.Combine(alternative,"partida-prueba.sav"),"remote\n");var remoteCommit=await CreateRemoteBranchAsync(fixture,baseState.CurrentCommitId!,alternative);var conflict=new CloudConflict{GameId=fixture.Game,SaveSetId=CloudIdentity.SaveSetId(fixture.Game),BaseCommitId=baseState.CurrentCommitId!,LocalCommitId=localState.CurrentCommitId!,RemoteCommitId=remoteCommit.CommitId};await fixture.Repository.UpsertConflictAsync(conflict);
        var review=await fixture.Engine.ReviewConflictAsync(conflict.ConflictId);Assert.NotNull(review);Assert.False(review!.PayloadsEqual);Assert.NotEmpty(review.DifferentFiles);Assert.False((await fixture.Engine.AutoResolveSyntheticConflictAsync(conflict.ConflictId)).Success);Assert.Single(await fixture.Repository.GetOpenConflictsAsync(fixture.Game));var chosen=await fixture.Engine.ResolveConflictAsync(conflict.ConflictId,remoteCommit.CommitId);Assert.True(chosen.Success,chosen.Message);Assert.Empty(await fixture.Repository.GetOpenConflictsAsync(fixture.Game));Assert.Equal("remote",(await File.ReadAllTextAsync(Path.Combine(fixture.Active,"partida-prueba.sav"))).Trim());
    }

    [Fact] public async Task ActiveResilientStatusHidesMigrationAndBindingActions()
    {
        var fixture=await CreateEngineAsync("state-ui");await PublishInitialAsync(fixture);var games=new GameRepository(fixture.Database);var installations=new GameInstallationRepository(fixture.Database);var profiles=new SaveProfileRepository(fixture.Database);await games.UpsertAsync(new Game{Id=fixture.Game,Name="Juego de prueba"});await installations.UpsertAsync(new GameInstallation{GameId=fixture.Game,DeviceId=fixture.Paths.CurrentDeviceId,IsInstalled=true,ExecutablePath=FakeGameExe(),ExecutableExists=true});var status=Assert.Single(await new GameCloudStatusService(games,installations,profiles,fixture.Repository,fixture.Paths).GetAllAsync());Assert.False(status.CanLinkInstallation);Assert.False(status.CanReviewMigration);Assert.False(status.CanExecuteMigration);Assert.True((await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!.ManualRecoveryPending);Assert.Equal("Partidas protegidas · Recuperación manual pendiente",status.Overall);Assert.Contains("pendiente de verificación",status.StatusDetails);
    }

    private Process Start(string action,int exitSeconds,params string[] extra)=>StartAt(FakeGameExe(),Path.Combine(root,"Saves"),exitSeconds,action,extra);
    private static Process StartAt(string exe,string saves,int exitSeconds,string action="none",params string[] extra){Directory.CreateDirectory(saves);var info=new ProcessStartInfo(exe){UseShellExecute=false};foreach(var arg in new[]{"--headless-test","--save-root",saves,"--session-id","sesión-ñ","--test-action",action,"--exit-after-seconds",exitSeconds.ToString()}.Concat(extra))info.ArgumentList.Add(arg);return Process.Start(info)!;}
    private static void CopyOutput(string source,string target){Directory.CreateDirectory(target);foreach(var file in Directory.EnumerateFiles(source))File.Copy(file,Path.Combine(target,Path.GetFileName(file)));}
    private static string FakeGameExe(){var codigo=FindCodigo();var exe=Path.Combine(codigo,"tools","SynCore.FakeGame","bin","Release","net8.0-windows","SynCore.FakeGame.exe");Assert.True(File.Exists(exe),"FakeGame no compilado: "+exe);Assert.True(new FileInfo(exe).Length>2048);return exe;}
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"VERSION")))directory=directory.Parent;return directory?.FullName??throw new DirectoryNotFoundException();}

    private async Task<EngineFixture> CreateEngineAsync(string name)
    {
        var game=Guid.NewGuid();var paths=new AppPaths(false,Path.Combine(root,name));paths.EnsureDirectories();var database=new SqliteDatabase(paths);await database.InitializeAsync();var active=Path.Combine(paths.CloudGamesDirectory,game.ToString("N"),"ActiveSave");Directory.CreateDirectory(active);await File.WriteAllTextAsync(Path.Combine(active,"partida-prueba.sav"),"base\n");var repository=new CloudStateRepository(database);await repository.UpsertSaveSetAsync(new GameSaveSet{Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new SaveSource{SaveSetId=CloudIdentity.SaveSetId(game),ActivePath=active,OriginalPath=active,JunctionRequired=false,Verified=true}]});var codec=new SavePackageCodec();var remote=new FileImmutableCloudStore(Path.Combine(root,name+"-drive"),codec);var engine=new ResilientCloudEngine(repository,new DurableCloudJournalStore(paths),new StableSnapshotService(),codec,remote,paths,new AuditTrailService(paths,database));return new(game,paths,database,active,repository,codec,remote,engine);
    }
    private static async Task PublishInitialAsync(EngineFixture fixture){Assert.True((await fixture.Engine.PrepareForPlayAsync(fixture.Game)).Success);await File.AppendAllTextAsync(Path.Combine(fixture.Active,"partida-prueba.sav"),"inicial\n");var set=await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId);Assert.True((await fixture.Engine.CompleteSessionAsync(fixture.Game,set!.ActiveSessionId!.Value)).Success);}
    private static async Task<RemoteCommit> CreateRemoteBranchAsync(EngineFixture fixture,string parent,string source)
    {
        var operation=Guid.NewGuid();var package=await fixture.Codec.CreateAsync(source,Path.Combine(fixture.Paths.CloudPackageDirectory,operation.ToString("N")+".gshpack"),fixture.Game,CloudIdentity.SaveSetId(fixture.Game),Guid.NewGuid(),parent,operation);var validation=await fixture.Codec.ValidateAsync(package.LocalPath,fixture.Game,CloudIdentity.SaveSetId(fixture.Game));var commit=new RemoteCommit{CommitId=validation.Manifest.CommitId,ParentCommitId=parent,PackageId=package.PackageId,PackageHash=package.PackageHash,ManifestHash=package.ManifestHash,GameId=fixture.Game,SaveSetId=CloudIdentity.SaveSetId(fixture.Game),DeviceId=Guid.NewGuid(),OperationId=operation,FileCount=validation.Manifest.FileCount,TotalBytes=validation.Manifest.TotalBytes,CreatedUtc=validation.Manifest.CreatedUtc};await fixture.Remote.PutPackageAsync(package);await fixture.Remote.PutCommitAsync(commit);return commit;
    }
    private sealed record EngineFixture(Guid Game,AppPaths Paths,SqliteDatabase Database,string Active,CloudStateRepository Repository,SavePackageCodec Codec,FileImmutableCloudStore Remote,ResilientCloudEngine Engine);
}
