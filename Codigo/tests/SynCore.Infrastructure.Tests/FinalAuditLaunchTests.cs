using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class FinalAuditLaunchTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-final-launch-"+Guid.NewGuid().ToString("N"));
    public void Dispose()
    {
        for(var attempt=0;;attempt++)
        {
            SqliteConnection.ClearAllPools();
            try{if(Directory.Exists(root))Directory.Delete(root,true);return;}
            catch(IOException error)when((error.HResult&0xffff) is 32 or 33&&attempt<20){System.Threading.Thread.Sleep(50);}
        }
    }

    [Theory]
    [InlineData("none")]
    [InlineData("before-start")]
    [InlineData("after-start")]
    [InlineData("during-detection")]
    [InlineData("handoff")]
    [InlineData("wrapper-start")]
    public async Task CancellationCannotAbandonAStartedGameOrSealItsSaveWhileItIsRunning(string cancelAt)
    {
        var paths=new AppPaths(false,explicitDataRoot:root,deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();
        var games=new GameRepository(db);var installations=new GameInstallationRepository(db);var sessions=new GameSessionRepository(db);var repository=new CloudStateRepository(db);var audit=new AuditTrailService(paths,db);
        var executable=Environment.ProcessPath!;var game=new Game{Name="Synthetic launch",ExecutablePath=executable,MainProcessName="synthetic-game",IsInstalled=true};
        var installation=new GameInstallation{GameId=game.Id,DeviceId=paths.CurrentDeviceId,IsInstalled=true,ExecutablePath=executable,ExecutableExists=true,WorkingDirectory=Path.GetDirectoryName(executable),MainProcessName="synthetic-game"};
        await games.UpsertAsync(game);await installations.UpsertAsync(installation);
        var active=Directory.CreateDirectory(Path.Combine(paths.CloudGamesDirectory,game.Id.ToString("N"),"ActiveSave")).FullName;var save=Path.Combine(active,"slot.sav");await File.WriteAllTextAsync(save,"safe-A");
        await repository.UpsertSaveSetAsync(new(){Id=CloudIdentity.SaveSetId(game.Id),GameId=game.Id,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new(){SaveSetId=CloudIdentity.SaveSetId(game.Id),OriginalPath=active,ActivePath=active,JunctionRequired=false,Verified=true}]});
        var codec=new SavePackageCodec();var store=new FileImmutableCloudStore(Path.Combine(root,"synthetic-remote"),codec);var cloud=new ResilientCloudEngine(repository,new(paths),new(),codec,store,paths,audit);
        Assert.True((await cloud.ProtectInitialAsync(game.Id)).Success);var initial=(await store.ReadStateAsync(game.Id))!;
        using var cancellation=new CancellationTokenSource();var runtime=new Runtime(cancelAt,cancellation){ChildPath=Path.Combine(root,"synthetic-child.exe")};
        if(cancelAt=="handoff"){File.Copy(executable,runtime.ChildPath);installation.KnownExecutables=[runtime.ChildPath];}
        var launcher=new GameLauncherService(games,installations,sessions,new NoShortcut(),new ExecutableInspectionService(paths),audit,runtime,paths,timing:new(TimeSpan.FromMilliseconds(50),TimeSpan.FromMilliseconds(5),TimeSpan.FromMilliseconds(5),TimeSpan.FromMilliseconds(20)));
        var preparation=await launcher.PrepareAsync(game,installation);Assert.True(preparation.Success,preparation.Message);await launcher.ConfirmAsync(installation,preparation);
        var coordinator=new ProtectedGameLaunchCoordinator(games,installations,launcher,repository,cloud,new Guard(),paths);
        var progress=new List<CloudProgress>();coordinator.ProgressChanged+=(_,value)=>progress.Add(value);
        Task<ProtectedLaunchResult>? launching=null;
        try
        {
            launching=coordinator.LaunchAsync(game.Id,cancellation.Token);
            if(cancelAt=="wrapper-start")
            {
                try
                {
                    await runtime.DetectionEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));CloudSessionJournal? starting=null;
                    var deadline=DateTimeOffset.UtcNow.AddSeconds(5);
                    while(DateTimeOffset.UtcNow<deadline)
                    {
                        var prepared=(await repository.GetSaveSetAsync(game.Id,paths.CurrentDeviceId))!;
                        starting=prepared.ActiveSessionId is {} id?await repository.GetSessionAsync(id):null;
                        if(starting?.MainProcessId==runtime.Process!.ProcessId)break;await Task.Delay(10);
                    }
                    Assert.NotNull(starting);Assert.Equal(runtime.Process!.ProcessId,starting!.MainProcessId);
                    Assert.Equal(runtime.Process.ExecutablePath,starting.MainProcessPath);
                    Assert.Equal(runtime.Process.ExecutablePath,(await sessions.GetActiveAsync(game.Id,paths.CurrentDeviceId))!.ExecutablePath);
                }
                finally{runtime.ContinueDetection.TrySetResult();await launching.WaitAsync(TimeSpan.FromSeconds(5));}
            }
            var result=await launching;
            if(cancelAt=="before-start")
            {
                Assert.False(result.Success);Assert.Equal(GameLaunchErrorCode.Cancelled,result.Launch!.ErrorCode);Assert.Equal(0,runtime.Starts);Assert.Null(launcher.ActiveSession);
                Assert.False(progress.Last().IsBusy);Assert.False(progress.Last().IsError);
                var closed=(await repository.GetSaveSetAsync(game.Id,paths.CurrentDeviceId))!;Assert.Null(closed.ActiveSessionId);Assert.Equal(CloudEngineState.Synced,closed.State);Assert.Equal("safe-A",await File.ReadAllTextAsync(save));return;
            }
            Assert.True(result.Success,result.Message);Assert.Equal(1,runtime.Starts);Assert.True(runtime.Alive);
            var tracked=Assert.Single(await sessions.GetOpenAsync(paths.CurrentDeviceId));Assert.Equal(GameSessionStatus.Running,tracked.Status);Assert.Equal(runtime.Process!.ProcessId,launcher.ActiveSession!.TrackedProcessId);
            var playing=(await repository.GetSaveSetAsync(game.Id,paths.CurrentDeviceId))!;Assert.Equal(CloudEngineState.Playing,playing.State);Assert.NotNull(playing.ActiveSessionId);
            var cloudSession=(await repository.GetSessionAsync(playing.ActiveSessionId!.Value))!;Assert.Equal(runtime.Process.ProcessId,cloudSession.MainProcessId);Assert.Equal(runtime.Process.StartUtc,cloudSession.ProcessStartUtc);
            Assert.Equal(runtime.Process.ExecutablePath,cloudSession.MainProcessPath);Assert.Equal(runtime.Process.ExecutablePath,tracked.ExecutablePath);
            Assert.Equal(initial.CurrentCommitId,(await store.ReadStateAsync(game.Id))!.CurrentCommitId);
            await File.WriteAllTextAsync(save,"new-progress-B");runtime.Alive=false;
            var until=DateTimeOffset.UtcNow.AddSeconds(8);
            while(DateTimeOffset.UtcNow<until)
            {
                var current=(await repository.GetSaveSetAsync(game.Id,paths.CurrentDeviceId))!;
                if(current.ActiveSessionId is null&&current.State==CloudEngineState.PackagePending)break;
                await Task.Delay(10);
            }
            await WaitForSealCompletion(coordinator,game.Id);await cloud.ProcessRemoteQueueAsync();Assert.Empty(await repository.GetIncompleteOperationsAsync());
            var final=(await store.ReadStateAsync(game.Id))!;Assert.NotEqual(initial.CurrentCommitId,final.CurrentCommitId);Assert.Equal(initial.CurrentCommitId,final.PreviousCommitId);Assert.Equal("new-progress-B",await File.ReadAllTextAsync(save));
            Assert.Single(await sessions.GetAllAsync());
        }
        finally{runtime.ContinueDetection.TrySetResult();if(launching is{IsCompleted:false})await launching.WaitAsync(TimeSpan.FromSeconds(5));runtime.Alive=false;await launcher.PrepareForShutdownAsync();await WaitForSealCompletion(coordinator,game.Id);}
    }

    private static async Task WaitForSealCompletion(ProtectedGameLaunchCoordinator coordinator,Guid game)
    {
        var waiters=(System.Collections.Concurrent.ConcurrentDictionary<Guid,TaskCompletionSource<bool>>)typeof(ProtectedGameLaunchCoordinator).GetField("localSaveWaiters",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.GetValue(coordinator)!;
        var until=DateTimeOffset.UtcNow.AddSeconds(5);while(waiters.ContainsKey(game)&&DateTimeOffset.UtcNow<until)await Task.Delay(10);
        Assert.False(waiters.ContainsKey(game));
    }

    private sealed class Runtime(string cancelAt,CancellationTokenSource cancellation):IProcessRuntime
    {
        public int Starts;public bool Alive;public ProcessSnapshot? Process;public string ChildPath="";private bool detectionCancelled,detectionPaused;
        public TaskCompletionSource DetectionEntered=new(TaskCreationOptions.RunContinuationsAsynchronously),ContinueDetection=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ProcessSnapshot Start(string executable,string? arguments,string workingDirectory)
        {Starts++;Process=new(434343,"synthetic-game",DateTimeOffset.UtcNow,cancelAt=="wrapper-start"?ChildPath:executable);Alive=true;if(cancelAt=="after-start")cancellation.Cancel();return Process;}
        public ProcessSnapshot? TryGet(int processId){if(cancelAt=="wrapper-start"&&!detectionPaused){detectionPaused=true;DetectionEntered.TrySetResult();ContinueDetection.Task.GetAwaiter().GetResult();}if(cancelAt=="during-detection"&&!detectionCancelled){detectionCancelled=true;cancellation.Cancel();}return Alive&&Process?.ProcessId==processId&&!(cancelAt=="handoff"&&processId==434343)?Process:null;}
        public IReadOnlyList<ProcessSnapshot> FindCandidates(ProcessDetectionQuery query)
        {
            if(query.NotBeforeUtc==DateTimeOffset.MinValue){if(cancelAt=="before-start")cancellation.Cancel();return [];}
            if(cancelAt=="handoff"&&Alive&&Process?.ProcessId==434343)Process=new(434344,"synthetic-game",DateTimeOffset.UtcNow,ChildPath);
            return Alive&&Process is not null?[Process]:[];
        }
    }
    private sealed class Guard:IFastPreLaunchSaveGuard{public Task<FastPreLaunchSaveGuardResult> CheckAndRepairAsync(Guid gameId,CancellationToken ct=default)=>Task.FromResult(new FastPreLaunchSaveGuardResult(true,"Synthetic verified local protection"));}
    private sealed class NoShortcut:IShortcutInspectionService{public Task<ShortcutInspectionResult> InspectAsync(string path,CancellationToken ct=default)=>Task.FromResult(new ShortcutInspectionResult(false,path,null,null,null,null,null,LaunchTargetKind.Shortcut,true,[]));}
}
