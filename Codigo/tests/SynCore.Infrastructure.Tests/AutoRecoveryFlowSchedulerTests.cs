using System.Diagnostics;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class AutoRecoveryFlowSchedulerTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-auto-recovery-flow-"+Guid.NewGuid().ToString("N"));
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
    [InlineData("")]
    [InlineData(nameof(ICloudStateRepository.GetSaveSetsAsync))]
    [InlineData(nameof(ICloudStateRepository.GetSaveSetAsync))]
    public async Task AgentRetriesInterruptedLocalSessionAfterOneTransientStartupFailure(string failingRead)
    {
        var f=await Create();var repository=DispatchProxy.Create<ICloudStateRepository,TransientRepository>();var fault=(TransientRepository)(object)repository;
        fault.Inner=f.Repository;fault.FailNext=failingRead;
        var engine=f.Engine(repository);var installations=new CountingInstallations();fault.Scans=()=>installations.Scans;
        using var instances=new ApplicationInstanceCoordinator(f.Paths,userIdentityOverride:"auto-recovery-flow-"+Guid.NewGuid().ToString("N"));Assert.True(instances.TryAcquireAgent());
        var host=new CloudAgentHost(null!,engine,installations,new SaveProfileRepository(f.Database),new GameRepository(f.Database),f.Paths,instances);
        using var stop=new CancellationTokenSource();var running=host.RunAsync(stop.Token);
        try
        {
            await fault.SecondQueueRead.Task.WaitAsync(TimeSpan.FromSeconds(12));
            Assert.Equal(string.IsNullOrEmpty(failingRead)?0:1,fault.Failures);
            Assert.True(await instances.SendAsync(new("Ping"),TimeSpan.FromSeconds(2)));
            await WaitForRecoveredAsync(f);
            await AssertRecovered(f);
        }
        finally{stop.Cancel();await running.WaitAsync(TimeSpan.FromSeconds(5));}
        Assert.Equal(0,instances.Diagnostics.Current.AgentCount);
    }

    [Fact]
    public async Task AgentCancellationDuringStartupRecoveryStopsItsDiagnosticsAndReturnsNormally()
    {
        var f=await Create();var repository=DispatchProxy.Create<ICloudStateRepository,TransientRepository>();var fault=(TransientRepository)(object)repository;
        fault.Inner=f.Repository;fault.BlockNextStartupRead=true;
        using var instances=new ApplicationInstanceCoordinator(f.Paths,userIdentityOverride:"auto-recovery-stop-"+Guid.NewGuid().ToString("N"));Assert.True(instances.TryAcquireAgent());
        var host=new CloudAgentHost(null!,f.Engine(repository),new CountingInstallations(),new SaveProfileRepository(f.Database),new GameRepository(f.Database),f.Paths,instances);
        using var stop=new CancellationTokenSource();var running=host.RunAsync(stop.Token);
        try
        {
            await fault.StartupReadEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));Assert.Equal(1,instances.Diagnostics.Current.AgentCount);
            stop.Cancel();Assert.Equal(0,await running.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(0,instances.Diagnostics.Current.AgentCount);Assert.True(fault.StartupReadCancelled);
        }
        finally{stop.Cancel();try{await running.WaitAsync(TimeSpan.FromSeconds(5));}catch(OperationCanceledException){}}
    }

    [Theory]
    [InlineData("")]
    [InlineData(nameof(ICloudStateRepository.GetSaveSetsAsync))]
    public async Task AgentRecoveryRetryPreservesAStillRunningSession(string failingRead)
    {
        var f=await Create();var before=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;var session=before.ActiveSessionId!.Value;
        using var current=Process.GetCurrentProcess();await f.Engine().UpdateSessionProcessAsync(f.Game,session,"SynCore",current.MainModule!.FileName,current.Id,new DateTimeOffset(current.StartTime));
        var repository=DispatchProxy.Create<ICloudStateRepository,TransientRepository>();var fault=(TransientRepository)(object)repository;fault.Inner=f.Repository;fault.FailNext=failingRead;
        var installations=new CountingInstallations();fault.Scans=()=>installations.Scans;
        using var instances=new ApplicationInstanceCoordinator(f.Paths,userIdentityOverride:"auto-recovery-live-"+Guid.NewGuid().ToString("N"));Assert.True(instances.TryAcquireAgent());
        var host=new CloudAgentHost(null!,f.Engine(repository),installations,new SaveProfileRepository(f.Database),new GameRepository(f.Database),f.Paths,instances);
        using var stop=new CancellationTokenSource();var running=host.RunAsync(stop.Token);
        try
        {
            await fault.SecondQueueRead.Task.WaitAsync(TimeSpan.FromSeconds(12));Assert.Equal(string.IsNullOrEmpty(failingRead)?0:1,fault.Failures);
            var after=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;
            Assert.Equal(CloudEngineState.Playing,after.State);Assert.Equal(session,after.ActiveSessionId);
            Assert.Equal(CloudEngineState.Playing,(await f.Repository.GetSessionAsync(session))!.State);
            Assert.Empty(await f.Repository.GetIncompleteOperationsAsync());Assert.Single(await f.Remote.ListCommitsAsync(f.Game));
            Assert.Equal("closed-game-progress",await File.ReadAllTextAsync(f.Save));
        }
        finally{stop.Cancel();await running.WaitAsync(TimeSpan.FromSeconds(5));}
        Assert.Equal(0,instances.Diagnostics.Current.AgentCount);
    }

    [Fact]
    public async Task AgentSerializesPendingAndResumeRecoveryWhileEngineCallsCanOverlap()
    {
        var f=await Create();await f.Engine().RecoverAsync();var repository=DispatchProxy.Create<ICloudStateRepository,RecoveryBarrierRepository>();var barrier=(RecoveryBarrierRepository)(object)repository;barrier.Inner=f.Repository;
        var engine=f.Engine(repository);var host=new CloudAgentHost(null!,engine,new CountingInstallations(),null!,null!,f.Paths,null!);
        var recover=typeof(CloudAgentHost).GetMethod("RecoverLocalStateAsync",BindingFlags.NonPublic|BindingFlags.Instance)!;
        foreach(var throughHost in new[]{false,true})
        {
            barrier.Reset();Task Start()=>throughHost?(Task)recover.Invoke(host,[CancellationToken.None])!:engine.RecoverAsync();
            var first=Start();await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));var second=Start();
            try{if(throughHost){Assert.Equal(2,Volatile.Read(ref barrier.Reads));Assert.False(second.IsCompleted);}else Assert.True(Volatile.Read(ref barrier.Reads)>=3);Assert.False(first.IsCompleted);}
            finally{barrier.Release.TrySetResult();await Task.WhenAll(first,second).WaitAsync(TimeSpan.FromSeconds(10));}
        }
        await AssertRecovered(f);
    }

    private static async Task WaitForRecoveredAsync(Fixture f)
    {
        var deadline=DateTimeOffset.UtcNow.AddSeconds(12);
        while(DateTimeOffset.UtcNow<deadline)
        {
            var current=await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId);
            if(current is{State:CloudEngineState.Synced,ActiveSessionId:null}&&(await f.Repository.GetIncompleteOperationsAsync()).Count==0&&(await f.Repository.GetInterruptedSessionsAsync()).Count==0)return;
            await Task.Delay(25);
        }
    }

    private static async Task AssertRecovered(Fixture f)
    {
        var after=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;
        Assert.Equal(CloudEngineState.Synced,after.State);Assert.Null(after.ActiveSessionId);Assert.False(after.HasLocalChanges);
        Assert.Empty(await f.Repository.GetInterruptedSessionsAsync());Assert.Empty(await f.Repository.GetIncompleteOperationsAsync());
        Assert.Equal("closed-game-progress",await File.ReadAllTextAsync(f.Save));
        Assert.Equal(2,(await f.Remote.ListCommitsAsync(f.Game)).Count);
    }

    private async Task<Fixture> Create()
    {
        var paths=new AppPaths(false,root,deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();
        var repository=new CloudStateRepository(db);var game=Guid.NewGuid();var active=Directory.CreateDirectory(Path.Combine(paths.CloudGamesDirectory,game.ToString("N"),"ActiveSave")).FullName;
        var save=Path.Combine(active,"slot.sav");await File.WriteAllTextAsync(save,"initial");var set=CloudIdentity.SaveSetId(game);
        await repository.UpsertSaveSetAsync(new(){Id=set,GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new(){SaveSetId=set,ActivePath=active,OriginalPath=active,JunctionRequired=false,Verified=true}]});
        var codec=new SavePackageCodec();var remote=new FileImmutableCloudStore(Path.Combine(root,"remote"),codec);var f=new Fixture(paths,db,repository,remote,game,save);
        Assert.True((await f.Engine().ProtectInitialAsync(game)).Success);Assert.True((await f.Engine().PrepareForPlayLocalAsync(game)).Success);
        await File.WriteAllTextAsync(save,"closed-game-progress");return f;
    }

    public class TransientRepository:DispatchProxy
    {
        public ICloudStateRepository Inner=null!;public string FailNext="";public int Failures;public Func<int> Scans=()=>0;
        public bool BlockNextStartupRead,StartupReadCancelled;public TaskCompletionSource StartupReadEntered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SecondQueueRead=new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(method!.Name==nameof(ICloudStateRepository.GetSaveSetsAsync)&&BlockNextStartupRead)
            {
                BlockNextStartupRead=false;return BlockStartupRead(args?[0] is CancellationToken startupToken?startupToken:default);
            }
            if(method.Name==FailNext)
            {
                FailNext="";Interlocked.Increment(ref Failures);var error=new IOException("synthetic transient startup read failure");
                return method.Name==nameof(ICloudStateRepository.GetSaveSetsAsync)?Task.FromException<IReadOnlyList<GameSaveSet>>(error):Task.FromException<GameSaveSet?>(error);
            }
            if(method.Name==nameof(ICloudStateRepository.GetIncompleteOperationsAsync))return ReadQueue(args?[0] is CancellationToken token?token:default);
            try{return method.Invoke(Inner,args);}catch(TargetInvocationException error)when(error.InnerException is not null){ExceptionDispatchInfo.Capture(error.InnerException).Throw();throw;}
        }
        private async Task<IReadOnlyList<CloudSyncOperation>> ReadQueue(CancellationToken ct)
        {
            var result=await Inner.GetIncompleteOperationsAsync(ct);if(Scans()>=2)SecondQueueRead.TrySetResult();return result;
        }
        private async Task<IReadOnlyList<GameSaveSet>> BlockStartupRead(CancellationToken ct)
        {
            StartupReadEntered.TrySetResult();try{await Task.Delay(Timeout.InfiniteTimeSpan,ct);return [];}finally{StartupReadCancelled=ct.IsCancellationRequested;}
        }
    }

    public class RecoveryBarrierRepository:DispatchProxy
    {
        public ICloudStateRepository Inner=null!;public int Reads;public TaskCompletionSource Entered=null!,Release=null!;
        public void Reset(){Reads=0;Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);Release=new(TaskCreationOptions.RunContinuationsAsynchronously);}
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(method!.Name==nameof(ICloudStateRepository.GetSaveSetsAsync)&&Interlocked.Increment(ref Reads)==2)return Wait(args?[0] is CancellationToken token?token:default);
            try{return method.Invoke(Inner,args);}catch(TargetInvocationException error)when(error.InnerException is not null){ExceptionDispatchInfo.Capture(error.InnerException).Throw();throw;}
        }
        private async Task<IReadOnlyList<GameSaveSet>> Wait(CancellationToken ct){Entered.TrySetResult();await Release.Task.WaitAsync(ct);return await Inner.GetSaveSetsAsync(ct);}
    }

    private sealed class CountingInstallations:IGameInstallationRepository
    {
        public int Scans;
        public Task<IReadOnlyList<GameInstallation>> GetAllAsync(CancellationToken ct=default){Interlocked.Increment(ref Scans);return Task.FromResult<IReadOnlyList<GameInstallation>>([]);}
        public Task<GameInstallation?> GetAsync(Guid gameId,Guid deviceId,CancellationToken ct=default)=>Task.FromResult<GameInstallation?>(null);
        public Task UpsertAsync(GameInstallation value,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task RemoveFromDeviceAsync(Guid gameId,Guid deviceId,CancellationToken ct=default)=>throw new NotSupportedException();
    }

    private sealed record Fixture(AppPaths Paths,SqliteDatabase Database,CloudStateRepository Repository,FileImmutableCloudStore Remote,Guid Game,string Save)
    {
        public ResilientCloudEngine Engine(ICloudStateRepository? repository=null)=>new(repository??Repository,new(Paths),new(),new(),Remote,Paths,new AuditTrailService(Paths,Database));
    }
}
