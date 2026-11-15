using System.Reflection;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class TerminalSessionCompletionRecoveryTests
{
    [Fact]
    public async Task RestartAfterTerminalPersistFinishesOnlyOldJournalAndLeaseIdempotently()
    {
        using var f=await Fixture.Create();var setBefore=JsonSerializer.Serialize(await f.Set());var active=await File.ReadAllBytesAsync(f.Active);
        await f.Engine().RecoverAsync();await f.Engine().RecoverAsync();
        Assert.Equal(CloudEngineState.Synced,(await f.Repository.GetSessionAsync(f.SessionId))!.State);
        Assert.Equal("Completed",(await f.Store.ReadLeaseAsync(f.Game))!.State);Assert.Equal(1,f.Proxy.CasCalls);
        Assert.Equal(setBefore,JsonSerializer.Serialize(await f.Set()));Assert.Equal(active,await File.ReadAllBytesAsync(f.Active));
        Assert.Equal(2,(await f.Store.ListCommitsAsync(f.Game)).Count);Assert.Empty(await f.Repository.GetIncompleteOperationsAsync());
    }

    [Fact]
    public async Task ForeignLeaseBetweenReadAndCasIsNeverOverwritten()
    {
        using var f=await Fixture.Create();var foreign=f.ForeignLease();
        f.Proxy.BeforeCas=()=>f.Store.WriteLeaseAsync(foreign);
        await f.Engine().ProcessRemoteQueueAsync();await f.Engine().ProcessRemoteQueueAsync();
        Assert.Equal(JsonSerializer.Serialize(foreign),JsonSerializer.Serialize(await f.Store.ReadLeaseAsync(f.Game)));
        Assert.Equal(1,f.Proxy.CasCalls);Assert.Equal(CloudEngineState.Synced,(await f.Repository.GetSessionAsync(f.SessionId))!.State);
    }

    [Fact]
    public async Task AlreadyForeignLeaseIsPreservedWhileOldJournalCanFinish()
    {
        using var f=await Fixture.Create();var foreign=f.ForeignLease();await f.Store.WriteLeaseAsync(foreign);
        await f.Engine().ProcessRemoteQueueAsync();
        Assert.Equal(JsonSerializer.Serialize(foreign),JsonSerializer.Serialize(await f.Store.ReadLeaseAsync(f.Game)));
        Assert.Equal(0,f.Proxy.CasCalls);Assert.Equal(CloudEngineState.Synced,(await f.Repository.GetSessionAsync(f.SessionId))!.State);
    }

    [Fact]
    public async Task ForeignHeadDefersOldFinalizationWithoutChangingLocalMetadata()
    {
        using var f=await Fixture.Create();var head=(await f.Store.ReadStateAsync(f.Game))!;head.CurrentCommitId="foreign-head";head.OperationId=Guid.NewGuid();await f.Store.WriteStateAsync(head);
        var setBefore=JsonSerializer.Serialize(await f.Set());await f.Engine().ProcessRemoteQueueAsync();
        Assert.Equal(CloudEngineState.PackagePending,(await f.Repository.GetSessionAsync(f.SessionId))!.State);
        Assert.Equal("Playing",(await f.Store.ReadLeaseAsync(f.Game))!.State);Assert.Equal(0,f.Proxy.CasCalls);
        Assert.Equal(setBefore,JsonSerializer.Serialize(await f.Set()));Assert.Equal("foreign-head",(await f.Store.ReadStateAsync(f.Game))!.CurrentCommitId);
    }

    [Fact]
    public async Task NewLocalSessionAndItsLeaseRemainUntouched()
    {
        using var f=await Fixture.Create();var set=(await f.Set())!;var newId=Guid.NewGuid();set.ActiveSessionId=newId;set.State=CloudEngineState.Playing;set.HasLocalChanges=true;await f.Repository.UpsertSaveSetAsync(set);
        var lease=f.ForeignLease();lease.DeviceId=f.Paths.CurrentDeviceId;lease.SessionId=newId;await f.Store.WriteLeaseAsync(lease);
        var before=JsonSerializer.Serialize(await f.Set());await f.Engine().ProcessRemoteQueueAsync();
        Assert.Equal(before,JsonSerializer.Serialize(await f.Set()));Assert.Equal(newId,(await f.Store.ReadLeaseAsync(f.Game))!.SessionId);Assert.Equal(0,f.Proxy.CasCalls);
        Assert.Equal(CloudEngineState.PackagePending,(await f.Repository.GetSessionAsync(f.SessionId))!.State);
    }

    [Fact]
    public async Task AppliedCasWithLostAcknowledgementClosesWithoutSecondMutation()
    {
        using var f=await Fixture.Create();f.Proxy.LoseAcknowledgement=true;
        await f.Engine().RecoverAsync();await f.Engine().RecoverAsync();
        Assert.Equal("Completed",(await f.Store.ReadLeaseAsync(f.Game))!.State);Assert.Equal(1,f.Proxy.CasCalls);
        Assert.Equal(CloudEngineState.Synced,(await f.Repository.GetSessionAsync(f.SessionId))!.State);
    }

    [Fact]
    public async Task OfflineCasKeepsPendingJournalAndNextRestartRepairsIt()
    {
        using var f=await Fixture.Create();f.Proxy.FailBeforeCas=true;
        await f.Engine().RecoverAsync();Assert.Equal(CloudEngineState.PackagePending,(await f.Repository.GetSessionAsync(f.SessionId))!.State);
        Assert.Equal("Playing",(await f.Store.ReadLeaseAsync(f.Game))!.State);
        f.Proxy.FailBeforeCas=false;await f.Engine().RecoverAsync();Assert.Equal(CloudEngineState.Synced,(await f.Repository.GetSessionAsync(f.SessionId))!.State);Assert.Equal("Completed",(await f.Store.ReadLeaseAsync(f.Game))!.State);
    }

    [Fact]
    public async Task CorruptPackageCannotProduceFalseSessionCompletion()
    {
        using var f=await Fixture.Create();var set=(await f.Set())!;var package=(await f.Repository.GetPackageAsync(set.CurrentPackageId!))!;await File.WriteAllTextAsync(package.LocalPath,"synthetic-corruption");
        await f.Engine().ProcessRemoteQueueAsync();Assert.Equal(CloudEngineState.PackagePending,(await f.Repository.GetSessionAsync(f.SessionId))!.State);Assert.Equal(0,f.Proxy.CasCalls);
    }

    [Fact]
    public async Task StoreWithoutConditionalCapabilityLeavesLeaseToExpireSafely()
    {
        using var f=await Fixture.Create();var plain=DispatchProxy.Create<IImmutableCloudStore,StoreProxy>();((StoreProxy)(object)plain).Inner=f.Store;
        await f.Engine(plain).RecoverAsync();Assert.Equal("Playing",(await f.Store.ReadLeaseAsync(f.Game))!.State);
        Assert.Equal(CloudEngineState.Synced,(await f.Repository.GetSessionAsync(f.SessionId))!.State);
    }

    [Fact]
    public async Task FileStoreRejectsStaleLeaseAndSerializesConcurrentCompletion()
    {
        using var f=await Fixture.Create();var lease=(await f.Store.ReadLeaseAsync(f.Game))!;var commit=(await f.Set())!.CurrentCommitId!;
        var attempts=await Task.WhenAll(f.Store.TryCompleteLeaseAsync(lease,commit),f.Store.TryCompleteLeaseAsync(lease,commit));
        Assert.Single(attempts,value=>value);Assert.Single(attempts,value=>!value);
        Assert.False(await f.Store.TryCompleteLeaseAsync(lease,commit));Assert.Equal("Completed",(await f.Store.ReadLeaseAsync(f.Game))!.State);
    }

    [Fact]
    public async Task UnchangedSessionNeverCompletesAnotherPcLease()
    {
        using var f=await Fixture.Create();await f.Engine().RecoverAsync();Assert.True((await f.Engine().PrepareForPlayAsync(f.Game)).Success);
        var sessionId=(await f.Set())!.ActiveSessionId!.Value;var foreign=f.ForeignLease();await f.Store.WriteLeaseAsync(foreign);var before=(await f.Store.ListCommitsAsync(f.Game)).Count;
        Assert.True((await f.Engine().CompleteSessionAsync(f.Game,sessionId)).Success);
        Assert.Equal(JsonSerializer.Serialize(foreign),JsonSerializer.Serialize(await f.Store.ReadLeaseAsync(f.Game)));Assert.Equal(before,(await f.Store.ListCommitsAsync(f.Game)).Count);
    }

    public interface ITestStore:IImmutableCloudStore,IConditionalSessionLeaseStore{}
    public class StoreProxy:DispatchProxy
    {
        public FileImmutableCloudStore Inner=null!;public Func<Task>? BeforeCas;public bool LoseAcknowledgement,FailBeforeCas;public int CasCalls;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(method!.Name==nameof(IConditionalSessionLeaseStore.TryCompleteLeaseAsync))return Complete(args!);
            try{return method.Invoke(Inner,args);}catch(TargetInvocationException error)when(error.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();throw;}
        }
        private async Task<bool> Complete(object?[] args)
        {
            CasCalls++;var before=BeforeCas;BeforeCas=null;if(before is not null)await before();
            if(FailBeforeCas)throw new HttpRequestException("Synthetic offline before conditional lease completion");
            var result=await Inner.TryCompleteLeaseAsync((SessionLease)args[0]!, (string)args[1]!, (CancellationToken)args[2]!);
            if(LoseAcknowledgement){LoseAcknowledgement=false;throw new HttpRequestException("Synthetic lost acknowledgement after committed lease CAS");}return result;
        }
    }
    private sealed class TerminalFault:ICloudFaultInjector
    {
        public Task HitAsync(CloudFaultPoint point,Guid operationId,CancellationToken ct=default){if(point==CloudFaultPoint.AfterTerminalPersist)throw new IOException("Synthetic interruption after terminal state");return Task.CompletedTask;}
    }
    private sealed class Fixture:IDisposable
    {
        public readonly string Root=Path.Combine(Path.GetTempPath(),"syncore-terminal-session-"+Guid.NewGuid().ToString("N"));
        public AppPaths Paths=null!;public SqliteDatabase Database=null!;public CloudStateRepository Repository=null!;public FileImmutableCloudStore Store=null!;public ITestStore Wrapped=null!;public StoreProxy Proxy=null!;public Guid Game=Guid.NewGuid(),SessionId;public string Active="";
        public Task<GameSaveSet?> Set()=>Repository.GetSaveSetAsync(Game,Paths.CurrentDeviceId);
        public ResilientCloudEngine Engine(IImmutableCloudStore? remote=null,ICloudFaultInjector? fault=null)=>new(Repository,new DurableCloudJournalStore(Paths),new StableSnapshotService(),new SavePackageCodec(),remote??Wrapped,Paths,new AuditTrailService(Paths,Database),fault);
        public SessionLease ForeignLease()=>new(){GameId=Game,SaveSetId=CloudIdentity.SaveSetId(Game),DeviceId=Guid.NewGuid(),SessionId=Guid.NewGuid(),BaseCommitId="foreign-base",StartedUtc=DateTimeOffset.UtcNow,ExpiresUtc=DateTimeOffset.UtcNow.AddMinutes(5)};
        public static async Task<Fixture> Create()
        {
            var f=new Fixture();f.Paths=new AppPaths(false,Path.Combine(f.Root,"local"),deviceIdOverride:Guid.NewGuid());f.Database=new SqliteDatabase(f.Paths);await f.Database.InitializeAsync();f.Repository=new(f.Database);var directory=Directory.CreateDirectory(Path.Combine(f.Root,"active")).FullName;f.Active=Path.Combine(directory,"slot.sav");await File.WriteAllTextAsync(f.Active,"A");
            await f.Repository.UpsertSaveSetAsync(new GameSaveSet{Id=CloudIdentity.SaveSetId(f.Game),GameId=f.Game,DeviceId=f.Paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new SaveSource{SaveSetId=CloudIdentity.SaveSetId(f.Game),ActivePath=directory,OriginalPath=directory,Verified=true}]});
            f.Store=new FileImmutableCloudStore(Path.Combine(f.Root,"remote"),new SavePackageCodec());f.Wrapped=DispatchProxy.Create<ITestStore,StoreProxy>();f.Proxy=(StoreProxy)(object)f.Wrapped;f.Proxy.Inner=f.Store;
            Assert.True((await f.Engine().ProtectInitialAsync(f.Game)).Success);Assert.True((await f.Engine().PrepareForPlayAsync(f.Game)).Success);f.SessionId=(await f.Set())!.ActiveSessionId!.Value;await File.WriteAllTextAsync(f.Active,"B");
            Assert.True((await f.Engine(fault:new TerminalFault()).CompleteSessionAsync(f.Game,f.SessionId)).Success);Assert.Equal(CloudEngineState.PackagePending,(await f.Repository.GetSessionAsync(f.SessionId))!.State);f.Proxy.CasCalls=0;return f;
        }
        public void Dispose(){Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();try{Directory.Delete(Root,true);}catch{}}
    }
}
