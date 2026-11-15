using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class FinalAuditStartupProcessTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-final-startup-process-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedDirectRegistrationDefersRecoveryOnlyForAnExistingPlayingSession(bool playing)
    {
        var paths=new AppPaths(false,root,deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var database=new SqliteDatabase(paths);await database.InitializeAsync();
        var repository=new CloudStateRepository(database);var games=new GameRepository(database);var installations=new GameInstallationRepository(database);var game=new Game{Name="Synthetic direct registration guard"};await games.UpsertAsync(game);
        var session=playing?Guid.NewGuid():(Guid?)null;var state=playing?CloudEngineState.Playing:CloudEngineState.NeedsAttention;
        await repository.UpsertSaveSetAsync(new(){Id=CloudIdentity.SaveSetId(game.Id),GameId=game.Id,DeviceId=paths.CurrentDeviceId,State=state,ActiveSessionId=session,HasValidLocalCopy=false,Sources=[]});
        var save=Path.Combine(paths.TempDirectory,"unregistered-slot.sav");var progress="local progress must survive failed process registration"u8.ToArray();await File.WriteAllBytesAsync(save,progress);
        var codec=new SavePackageCodec();var remote=new FileImmutableCloudStore(Path.Combine(root,"synthetic-remote"),codec);
        var cloud=new ResilientCloudEngine(repository,new(paths),new(),codec,remote,paths,new AuditTrailService(paths,database));
        var coordinator=new ProtectedGameLaunchCoordinator(games,installations,new NoLaunch(),repository,cloud,new Guard(),paths);
        using var current=Process.GetCurrentProcess();Task<CloudEngineResult> Register()=>coordinator.RegisterDirectAsync(game.Id,current.MainModule!.FileName,current.Id,new DateTimeOffset(current.StartTime));
        if(playing)await Assert.ThrowsAsync<IOException>(Register);else Assert.False((await Register()).Success);
        var after=(await repository.GetSaveSetAsync(game.Id,paths.CurrentDeviceId))!;Assert.Equal(state,after.State);Assert.Equal(session,after.ActiveSessionId);Assert.False(after.HasValidLocalCopy);Assert.Empty(after.Sources);
        Assert.Equal(progress,await File.ReadAllBytesAsync(save));Assert.Empty(await repository.GetIncompleteOperationsAsync());Assert.Empty(Directory.GetFiles(paths.CloudPackageDirectory,"*.gshpack",SearchOption.AllDirectories));
        Assert.Empty(await remote.ListCommitsAsync(game.Id));
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    public async Task AgentStartupKeepsTheOriginalPlayingSessionWhenItsRealProcessIsAlreadyAlive(bool processPreviouslyRegistered,bool initialScanIOException)
    {
        using var current=Process.GetCurrentProcess();var executable=current.MainModule!.FileName!;var started=new DateTimeOffset(current.StartTime);
        var paths=new AppPaths(false,root,deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var database=new SqliteDatabase(paths);await database.InitializeAsync();
        var repository=new CloudStateRepository(database);var games=new GameRepository(database);var installations=new GameInstallationRepository(database);
        var game=new Game{Name="Synthetic startup process",ExecutablePath=executable,IsInstalled=true};await games.UpsertAsync(game);
        await installations.UpsertAsync(new(){GameId=game.Id,DeviceId=paths.CurrentDeviceId,IsInstalled=true,ExecutablePath=executable,ExecutableExists=true});
        var active=Directory.CreateDirectory(Path.Combine(paths.CloudGamesDirectory,game.Id.ToString("N"),"ActiveSave")).FullName;
        var save=Path.Combine(active,"slot.sav");await File.WriteAllTextAsync(save,"initial protected progress");var saveSetId=CloudIdentity.SaveSetId(game.Id);
        await repository.UpsertSaveSetAsync(new(){Id=saveSetId,GameId=game.Id,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,
            Sources=[new(){SaveSetId=saveSetId,ActivePath=active,OriginalPath=active,JunctionRequired=false,Verified=true}]});
        var codec=new SavePackageCodec();var remote=new FileImmutableCloudStore(Path.Combine(root,"synthetic-remote"),codec);
        ResilientCloudEngine Engine(ICloudStateRepository? state=null)=>new(state??repository,new(paths),new(),codec,remote,paths,new AuditTrailService(paths,database));
        var cloud=Engine();Assert.True((await cloud.ProtectInitialAsync(game.Id)).Success);Assert.True((await cloud.PrepareForPlayLocalAsync(game.Id)).Success);
        var before=(await repository.GetSaveSetAsync(game.Id,paths.CurrentDeviceId))!;var session=before.ActiveSessionId!.Value;
        if(processPreviouslyRegistered)await cloud.UpdateSessionProcessAsync(game.Id,session,"ProtectedShortcut",executable,current.Id,started);
        else Assert.Null((await repository.GetSessionAsync(session))!.MainProcessId);
        var progress="live unsaved progress from the running process"u8.ToArray();await File.WriteAllBytesAsync(save,progress);
        var packageFiles=Directory.GetFiles(paths.CloudPackageDirectory,"*.gshpack",SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
        var remoteBefore=(await remote.ReadStateAsync(game.Id))!;
        var scans=new ObservedInstallations(installations){ThrowFirstScan=initialScanIOException};var observed=DispatchProxy.Create<ICloudStateRepository,ObservedQueue>();var queue=(ObservedQueue)(object)observed;queue.Inner=repository;queue.Scans=()=>Volatile.Read(ref scans.Scans);
        var restarted=Engine(observed);var launches=new ProtectedGameLaunchCoordinator(games,scans,new NoLaunch(),observed,restarted,new Guard(),paths);
        using var instances=new ApplicationInstanceCoordinator(paths,userIdentityOverride:"final-startup-process-"+Guid.NewGuid().ToString("N"));Assert.True(instances.TryAcquireAgent());
        var host=new CloudAgentHost(launches,restarted,scans,new SaveProfileRepository(database),games,paths,instances);
        using var stop=new CancellationTokenSource();var running=host.RunAsync(stop.Token);
        try
        {
            await queue.TwoCycles.Task.WaitAsync(TimeSpan.FromSeconds(15));Assert.True(await instances.SendAsync(new("Ping"),TimeSpan.FromSeconds(2)));
            var after=(await repository.GetSaveSetAsync(game.Id,paths.CurrentDeviceId))!;
            Assert.Equal(CloudEngineState.Playing,after.State);Assert.Equal(session,after.ActiveSessionId);Assert.Equal(before.CurrentCommitId,after.CurrentCommitId);Assert.Equal(before.CurrentPackageId,after.CurrentPackageId);
            var tracked=(await repository.GetSessionAsync(session))!;Assert.Equal(CloudEngineState.Playing,tracked.State);Assert.Null(tracked.EndedUtc);Assert.Null(tracked.OperationId);
            Assert.Equal(current.Id,tracked.MainProcessId);Assert.Equal(executable,tracked.MainProcessPath);Assert.Equal(started,tracked.ProcessStartUtc);
            if(processPreviouslyRegistered)Assert.Equal("ProtectedShortcut",tracked.LaunchOrigin);
            var durable=(await new DurableCloudJournalStore(paths).ReadSessionAsync(session))!;
            Assert.Equal(CloudEngineState.Playing,durable.State);Assert.Equal(current.Id,durable.MainProcessId);Assert.Equal(started,durable.ProcessStartUtc);Assert.Null(durable.EndedUtc);
            Assert.Equal(progress,await File.ReadAllBytesAsync(save));Assert.Empty(await repository.GetIncompleteOperationsAsync());
            Assert.Equal(packageFiles,Directory.GetFiles(paths.CloudPackageDirectory,"*.gshpack",SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray());
            Assert.Single(await remote.ListCommitsAsync(game.Id));Assert.Equal(remoteBefore.CurrentCommitId,(await remote.ReadStateAsync(game.Id))!.CurrentCommitId);
        }
        finally{stop.Cancel();await running.WaitAsync(TimeSpan.FromSeconds(5));}
        Assert.Equal(0,instances.Diagnostics.Current.AgentCount);
    }

    private sealed class ObservedInstallations(IGameInstallationRepository inner):IGameInstallationRepository
    {
        public int Scans;public bool ThrowFirstScan;
        public async Task<IReadOnlyList<GameInstallation>> GetAllAsync(CancellationToken ct=default){var values=await inner.GetAllAsync(ct);Interlocked.Increment(ref Scans);if(ThrowFirstScan){ThrowFirstScan=false;throw new IOException("synthetic transient initial process scan failure");}return values;}
        public Task<GameInstallation?> GetAsync(Guid gameId,Guid deviceId,CancellationToken ct=default)=>inner.GetAsync(gameId,deviceId,ct);
        public Task UpsertAsync(GameInstallation value,CancellationToken ct=default)=>inner.UpsertAsync(value,ct);
        public Task RemoveFromDeviceAsync(Guid gameId,Guid deviceId,CancellationToken ct=default)=>inner.RemoveFromDeviceAsync(gameId,deviceId,ct);
    }
    public class ObservedQueue:DispatchProxy
    {
        public ICloudStateRepository Inner=null!;public Func<int> Scans=()=>0;public TaskCompletionSource TwoCycles=new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(method!.Name==nameof(ICloudStateRepository.GetIncompleteOperationsAsync))return ReadQueue(args?[0] is CancellationToken ct?ct:default);
            try{return method.Invoke(Inner,args);}catch(TargetInvocationException error)when(error.InnerException is not null){ExceptionDispatchInfo.Capture(error.InnerException).Throw();throw;}
        }
        private async Task<IReadOnlyList<CloudSyncOperation>> ReadQueue(CancellationToken ct)
        {var result=await Inner.GetIncompleteOperationsAsync(ct);if(Scans()>=3)TwoCycles.TrySetResult();return result;}
    }
    private sealed class Guard:IFastPreLaunchSaveGuard
    {public Task<FastPreLaunchSaveGuardResult> CheckAndRepairAsync(Guid gameId,CancellationToken ct=default)=>Task.FromResult(new FastPreLaunchSaveGuardResult(true,"Synthetic verified local protection"));}
    private sealed class NoLaunch:IGameLauncherService
    {
        public event EventHandler<GameSession>? SessionChanged{add{}remove{}}public GameSession? ActiveSession=>null;
        public Task<GameLaunchPreparation> PrepareAsync(Game game,GameInstallation installation,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task ConfirmAsync(GameInstallation installation,GameLaunchPreparation preparation,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task CancelAsync(Game game,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<GameLaunchResult> LaunchAsync(Game game,GameInstallation installation,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<IReadOnlyList<GameSession>> RecoverAsync(CancellationToken ct=default)=>throw new NotSupportedException();
        public Task PrepareForShutdownAsync(CancellationToken ct=default)=>throw new NotSupportedException();
    }
}
