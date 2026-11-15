using System.Diagnostics;
using System.Reflection;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ClosureRecoveryTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-closure-recovery-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact]
    public async Task SynchronizationRepairCannotOverwriteASessionStartedAfterItsInitialRead()
    {
        var f=await Fixture.Create(root);var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var repository=DispatchProxy.Create<ICloudStateRepository,ReadBarrier>();var barrier=(ReadBarrier)(object)repository;barrier.Inner=f.Repository;barrier.Entered=entered;barrier.Release=release;
        var engine=new ResilientCloudEngine(repository,new(f.Paths),new(),f.Codec,f.Remote,f.Paths,new AuditTrailService(f.Paths,f.Database));
        var repair=engine.RepairSynchronizationAsync(f.Game);await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        GameSaveSet playing=null!;int calls=0;
        try
        {
            Assert.True((await f.Engine().PrepareForPlayLocalAsync(f.Game)).Success);await RegisterCurrentProcess(f);
            await File.WriteAllTextAsync(f.Save,"still playing");playing=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;calls=f.Network.Calls;
        }
        finally{release.TrySetResult();}
        var result=await repair.WaitAsync(TimeSpan.FromSeconds(10));Assert.False(result.Success);Assert.Equal(calls,f.Network.Calls);
        var after=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;
        Assert.Equal(CloudEngineState.Playing,after.State);Assert.Equal(playing.ActiveSessionId,after.ActiveSessionId);Assert.Equal(playing.Revision,after.Revision);Assert.Equal("still playing",await File.ReadAllTextAsync(f.Save));
    }

    [Theory]
    [InlineData(false,true)]
    [InlineData(true,true)]
    [InlineData(true,false)]
    public async Task SynchronizationRepairPreservesALiveSessionWhenTheSaveSetStateIsStale(bool terminalFlag,bool ended)
    {
        var f=await Fixture.Create(root);Assert.True((await f.Engine().PrepareForPlayLocalAsync(f.Game)).Success);await RegisterCurrentProcess(f);await File.WriteAllTextAsync(f.Save,"still playing");
        if(terminalFlag)
        {
            var set=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;var session=(await f.Repository.GetSessionAsync(set.ActiveSessionId!.Value))!;
            session.State=CloudEngineState.Conflict;session.EndedUtc=ended?DateTimeOffset.UtcNow:null;await new DurableCloudJournalStore(f.Paths).WriteSessionAsync(session);await f.Repository.UpsertSessionAsync(session);
        }
        var playing=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;playing.State=CloudEngineState.Synced;await f.Repository.UpsertSaveSetAsync(playing);var calls=f.Network.Calls;
        var result=await f.Engine().RepairSynchronizationAsync(f.Game);Assert.False(result.Success);Assert.Equal(calls,f.Network.Calls);
        var after=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;Assert.Equal(playing.Revision,after.Revision);Assert.Equal(playing.ActiveSessionId,after.ActiveSessionId);Assert.Equal("still playing",await File.ReadAllTextAsync(f.Save));
    }

    [Fact]
    public async Task SynchronizationRepairStillCompletesForAClosedHealthySave()
    {
        var f=await Fixture.Create(root);var result=await f.Engine().RepairSynchronizationAsync(f.Game);Assert.True(result.Success,result.Message);
        Assert.Equal(CloudEngineState.Synced,(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!.State);Assert.Equal("A",await File.ReadAllTextAsync(f.Save));
    }

    [Fact]
    public async Task SynchronizationRepairDoesNotAssumeAnUntrackedSessionHasEnded()
    {
        var f=await Fixture.Create(root);Assert.True((await f.Engine().PrepareForPlayLocalAsync(f.Game)).Success);
        var set=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;set.State=CloudEngineState.Conflict;await f.Repository.UpsertSaveSetAsync(set);var calls=f.Network.Calls;
        Assert.False((await f.Engine().RepairSynchronizationAsync(f.Game)).Success);Assert.Equal(calls,f.Network.Calls);
        var after=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;Assert.Equal(set.ActiveSessionId,after.ActiveSessionId);Assert.Equal(set.Revision,after.Revision);Assert.Equal("A",await File.ReadAllTextAsync(f.Save));
    }

    [Fact]
    public async Task OneUnavailableTerminalJournalCannotPreventAnotherGamesRecovery()
    {
        var f=await Fixture.Create(root);var bad=await f.Seal("B");var good=await f.AddOtherGame();
        var journal=(await f.Repository.GetOperationAsync(bad.OperationId))!;journal.Stage=CloudOperationStage.Completed;await new DurableCloudJournalStore(f.Paths).WriteOperationAsync(journal);
        var file=Path.Combine(f.Paths.CloudJournalDirectory,"operations",bad.OperationId.ToString("N")+".json");var before=await File.ReadAllBytesAsync(file);
        var engine=new ResilientCloudEngine(f.Repository,new DurableCloudJournalStore(f.Paths,new FailJournal(bad.OperationId)),new(),f.Codec,f.Remote,f.Paths,new AuditTrailService(f.Paths,f.Database));
        var results=await engine.RecoverAsync();Assert.Contains(results,r=>r.Success&&r.PackageId==good.PackageId);
        Assert.Equal(CloudOperationStage.Completed,(await f.Repository.GetOperationAsync(good.OperationId))!.Stage);Assert.Equal(before,await File.ReadAllBytesAsync(file));Assert.Equal("B",await File.ReadAllTextAsync(f.Save));
    }

    [Fact]
    public async Task ConflictReviewRejectsAnAbsoluteRemotePackageIdentifierBeforeCreatingAFile()
    {
        var f=await Fixture.Create(root);var set=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;
        var original=(await f.Store.ReadStateAsync(f.Game))!.CurrentPackageId!;var outside=Path.Combine(root,"unexpected-conflict-package");
        var remote=DispatchProxy.Create<IImmutableCloudStore,AliasStore>();var alias=(AliasStore)(object)remote;alias.Inner=f.Store;alias.PackageId=original;
        var engine=new ResilientCloudEngine(f.Repository,new(f.Paths),new(),f.Codec,remote,f.Paths,new AuditTrailService(f.Paths,f.Database));
        var method=typeof(ResilientCloudEngine).GetMethod("ReadCanonicalPayloadAsync",BindingFlags.NonPublic|BindingFlags.Instance)!;
        await Assert.ThrowsAsync<InvalidDataException>(()=>(Task)method.Invoke(engine,[set,outside,CancellationToken.None])!);
        Assert.False(File.Exists(outside+".gshpack"));Assert.Equal("A",await File.ReadAllTextAsync(f.Save));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedAgentCommandDoesNotDisableTheNextRequest(bool cancellation)
    {
        var paths=new AppPaths(false,Path.Combine(root,"ipc"),deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();
        using var instances=new ApplicationInstanceCoordinator(paths,userIdentityOverride:"closure-"+Guid.NewGuid().ToString("N"));
        var host=new CloudAgentHost(null!,null!,null!,null!,null!,paths,instances);
        host.CommandHandler=(message,_)=>message.Command=="Fail"?Task.FromException<bool>(cancellation?new OperationCanceledException("command cancelled"):new InvalidOperationException("command failed")):Task.FromResult(false);
        using var stop=new CancellationTokenSource();var listen=(Task)typeof(CloudAgentHost).GetMethod("ListenAsync",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(host,[stop.Token])!;
        try
        {
            Assert.False(await instances.SendAsync(new("Fail"),TimeSpan.FromSeconds(1)));
            Assert.True(await instances.SendAsync(new("Ping"),TimeSpan.FromSeconds(2)));
            Assert.False(await instances.SendAsync(new("Unknown"),TimeSpan.FromSeconds(1)));
            Assert.True(await instances.SendAsync(new("Ping"),TimeSpan.FromSeconds(2)));
        }
        finally{stop.Cancel();await listen.WaitAsync(TimeSpan.FromSeconds(3));}
    }

    private static async Task RegisterCurrentProcess(Fixture f)
    {
        using var current=Process.GetCurrentProcess();var set=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;
        await f.Engine().UpdateSessionProcessAsync(f.Game,set.ActiveSessionId!.Value,"SynCore",current.MainModule!.FileName,current.Id,new DateTimeOffset(current.StartTime));
    }
    private sealed class FailJournal(Guid id):IDurableJournalFaultInjector
    {
        public Task HitAsync(DurableJournalWritePoint point,string path,CancellationToken ct=default)=>point==DurableJournalWritePoint.BeforeTemporaryWrite&&Path.GetFileNameWithoutExtension(path)==id.ToString("N")?Task.FromException(new IOException("synthetic game journal temporarily unavailable")):Task.CompletedTask;
    }
    public class AliasStore:DispatchProxy
    {
        public IImmutableCloudStore Inner=null!;public string PackageId="";
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(method!.Name==nameof(IImmutableCloudStore.OpenPackageAsync))args![1]=PackageId;
            try{return method.Invoke(Inner,args);}catch(TargetInvocationException ex)when(ex.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();throw;}
        }
    }
    public class ReadBarrier:DispatchProxy
    {
        public ICloudStateRepository Inner=null!;public TaskCompletionSource Entered=null!,Release=null!;private int calls;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(method!.Name==nameof(ICloudStateRepository.GetSaveSetAsync)&&Interlocked.Increment(ref calls)==1)return Read((Guid)args![0]!, (Guid)args[1]!,args.Length>2?(CancellationToken)args[2]!:default);
            try{return method.Invoke(Inner,args);}catch(TargetInvocationException ex)when(ex.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();throw;}
        }
        private async Task<GameSaveSet?> Read(Guid game,Guid device,CancellationToken ct){var snapshot=await Inner.GetSaveSetAsync(game,device,ct);Entered.TrySetResult();await Release.Task.WaitAsync(ct);return snapshot;}
    }
    public class NetworkProxy:DispatchProxy
    {
        public IImmutableCloudStore Inner=null!;public int Calls;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            Interlocked.Increment(ref Calls);try{return method!.Invoke(Inner,args);}catch(TargetInvocationException ex)when(ex.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();throw;}
        }
    }
    private sealed record Fixture(AppPaths Paths,CloudStateRepository Repository,SqliteDatabase Database,SavePackageCodec Codec,FileImmutableCloudStore Store,IImmutableCloudStore Remote,NetworkProxy Network,Guid Game,string Active,RepairTestClock Clock)
    {
        public Guid Set=>CloudIdentity.SaveSetId(Game);public string Save=>Path.Combine(Active,"slot.sav");
        public ResilientCloudEngine Engine(ICloudFaultInjector? fault=null)=>new(Repository,new(Paths),new(),Codec,Remote,Paths,new AuditTrailService(Paths,Database),fault,repairClock:Clock);
        public static async Task<Fixture> Create(string root)
        {
            var paths=new AppPaths(false,Path.Combine(root,Guid.NewGuid().ToString("N")),deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var repository=new CloudStateRepository(db);var codec=new SavePackageCodec();
            var store=new FileImmutableCloudStore(Path.Combine(paths.Root,"remote"),codec);var remote=DispatchProxy.Create<IImmutableCloudStore,NetworkProxy>();var network=(NetworkProxy)(object)remote;network.Inner=store;var game=Guid.NewGuid();var active=Directory.CreateDirectory(Path.Combine(paths.CloudGamesDirectory,game.ToString("N"),"ActiveSave")).FullName;
            var f=new Fixture(paths,repository,db,codec,store,remote,network,game,active,new());await File.WriteAllTextAsync(f.Save,"A");
            var baseline=await f.Package("A",null,paths.CurrentDeviceId);await repository.UpsertPackageAsync(baseline);await repository.UpsertCommitAsync(await f.Commit(baseline));await f.Publish(baseline);
            await repository.UpsertSaveSetAsync(new(){Id=f.Set,GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.Synced,BaseCommitId=baseline.CommitId,CurrentCommitId=baseline.CommitId,CurrentPackageId=baseline.PackageId,HasValidLocalCopy=true,RemoteProtocolVersion=RemoteProtocolVersion.ResilientPackageV2,LegacyMigrationState=LegacyMigrationState.ResilientActive,ResilientActivationVerified=true,Sources=[new(){SaveSetId=f.Set,ActivePath=active,OriginalPath=@"%APPDATA%\SYNCORE-QueueReplica-Synthetic",Verified=true}]});return f;
        }
        public async Task<CloudSyncOperation> Seal(string content)
        {
            var play=await Engine().PrepareForPlayLocalAsync(Game);Assert.True(play.Success,play.Message);await File.WriteAllTextAsync(Save,content);var session=(await Repository.GetSaveSetAsync(Game,Paths.CurrentDeviceId))!.ActiveSessionId!.Value;
            var result=await Engine().SealSessionForBackgroundAsync(Game,session);Assert.True(result.Success,result.Message);
            return (await Repository.GetIncompleteOperationsAsync()).Where(value=>value.PackageId==result.PackageId).Single();
        }
        public async Task<SavePackageRecord> Package(string content,string? parent,Guid device)
        {
            var temporary=Directory.CreateDirectory(Path.Combine(Paths.TempDirectory,Guid.NewGuid().ToString("N"))).FullName;await File.WriteAllTextAsync(Path.Combine(temporary,"slot.sav"),content);
            return await Codec.CreateAsync(temporary,Path.Combine(Paths.CloudPackageDirectory,Guid.NewGuid().ToString("N")+".gshpack"),Game,Set,device,parent,Guid.NewGuid());
        }
        public async Task<CloudSyncOperation> AddOtherGame()
        {
            var game=Guid.NewGuid();var set=CloudIdentity.SaveSetId(game);var active=Directory.CreateDirectory(Path.Combine(Paths.CloudGamesDirectory,game.ToString("N"),"ActiveSave")).FullName;await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"other-game");
            await Repository.UpsertSaveSetAsync(new(){Id=set,GameId=game,DeviceId=Paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new(){SaveSetId=set,ActivePath=active,OriginalPath=active,Verified=true}]});
            Assert.True((await Engine().PrepareForPlayLocalAsync(game)).Success);var session=(await Repository.GetSaveSetAsync(game,Paths.CurrentDeviceId))!.ActiveSessionId!.Value;
            Assert.True((await Engine().SealSessionForBackgroundAsync(game,session)).Success);
            return Assert.Single(await Repository.GetIncompleteOperationsAsync(),value=>value.GameId==game);
        }
        public async Task<RemoteCommit> Commit(SavePackageRecord package)
        {
            var validation=await Codec.ValidateAsync(package.LocalPath,Game,Set);var m=validation.Manifest;
            return new(){CommitId=m.CommitId,ParentCommitId=m.ParentCommitId,PackageId=m.PackageId,PackageHash=validation.PackageHash,ManifestHash=m.ManifestHash,GameId=Game,SaveSetId=Set,DeviceId=m.DeviceId,OperationId=m.OperationId,FileCount=m.FileCount,TotalBytes=m.TotalBytes,CreatedUtc=m.CreatedUtc};
        }
        public async Task Publish(SavePackageRecord package)
        {
            var previous=await Store.ReadStateAsync(Game);await Store.PutPackageAsync(package);await Store.PutCommitAsync(await Commit(package));
            await Store.WriteStateAsync(new(){GameId=Game,SaveSetId=Set,CurrentCommitId=package.CommitId,CurrentPackageId=package.PackageId,PreviousCommitId=previous?.CurrentCommitId,PreviousPackageId=previous?.CurrentPackageId,Sequence=(previous?.Sequence??0)+1,OperationId=package.OperationId,UpdatedUtc=DateTimeOffset.UtcNow});
        }
    }
}
