using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DeferredHistoryAuditPrototypeTests
{
    [Theory]
    [InlineData("N","N",false)]
    [InlineData("N1","N",true)]
    [InlineData("N3","N",true)]
    public void RemoteWatermarkDerivesPendingAuditWithoutPublisherJournal(string current,string audited,bool pending)
    {
        var obligation=DeferredHistoryAuditWatermarkPrototype.Reconcile(current,new(audited,DateTimeOffset.UtcNow));
        Assert.Equal(pending,obligation.Pending);Assert.Equal(current,obligation.TargetCommit);Assert.Equal(audited,obligation.AuditedThrough);
    }

    [Fact]
    public void WatermarkCoalescesN1N2N3AndBlocksGcUntilFullAudit()
    {
        var watermark=new ExperimentalAuditWatermark("N",DateTimeOffset.UtcNow);Assert.False(DeferredHistoryAuditWatermarkPrototype.MayCollectGarbage("N3",watermark));
        Assert.Throws<InvalidDataException>(()=>DeferredHistoryAuditWatermarkPrototype.Complete("N3",new HashSet<string>{"N","N1","N2"}));
        watermark=DeferredHistoryAuditWatermarkPrototype.Complete("N3",new HashSet<string>{"N","N1","N2","N3"});Assert.True(DeferredHistoryAuditWatermarkPrototype.MayCollectGarbage("N3",watermark));
    }

    [Fact]
    public void CrashAfterCasAndAbsentPublisherAreRecoveredByAnotherPcFromRemoteState()
    {
        var published=new DeferredPublishIntent("N1","N",true,"PreparedForPublish");
        var remoteCurrent="N1";var remoteWatermark=new ExperimentalAuditWatermark("N",DateTimeOffset.UtcNow);
        var byDeviceB=DeferredHistoryAuditWatermarkPrototype.Reconcile(remoteCurrent,remoteWatermark);
        Assert.True(published.AuditRequired);Assert.True(byDeviceB.Pending);Assert.Equal("N1",byDeviceB.TargetCommit);Assert.False(DeferredHistoryAuditWatermarkPrototype.MayCollectGarbage(remoteCurrent,remoteWatermark));
    }

    [Fact]
    public async Task PendingAuditBlocksGcCoalescesAndRemainsDurableAfterHistoricalFailure()
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-deferred-audit-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try
        {
            var game=Guid.NewGuid();var set=Guid.NewGuid();var parent=new RemoteCommit{GameId=game,CommitId="N",PackageId="pkg-n"};var next=new RemoteCommit{GameId=game,CommitId="N1",ParentCommitId="N",PackageId="pkg-n1"};var newer=new RemoteCommit{GameId=game,CommitId="N2",ParentCommitId="N1",PackageId="pkg-n2"};var store=new AuditStore([parent,next]);var audit=new DeferredHistoryAuditPrototype(store,root);
            await audit.ScheduleAsync(game,set,next,"pkg-n");Assert.False(await audit.MayCollectGarbageAsync(game));
            await audit.ScheduleAsync(game,set,newer,"pkg-n1");Assert.False(await audit.MayCollectGarbageAsync(game));
            store.Fail=true;var failed=await audit.AuditAsync(game);Assert.Equal("Pending",failed!.State);Assert.False(await audit.MayCollectGarbageAsync(game));
            store.Fail=false;store.Commits=[parent,next,newer];var completed=await audit.AuditAsync(game);Assert.Equal("Completed",completed!.State);Assert.Equal("N2",completed.PublishedCommitId);Assert.True(await audit.MayCollectGarbageAsync(game));
        }
        finally{Directory.Delete(root,true);}
    }

    private sealed class AuditStore(IReadOnlyList<RemoteCommit> commits):IImmutableCloudStore
    {
        public IReadOnlyList<RemoteCommit> Commits=commits;public bool Fail;
        public Task<RemoteCloudState?> ReadStateAsync(Guid gameId,CancellationToken ct=default)=>Task.FromResult<RemoteCloudState?>(null);
        public Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid gameId,CancellationToken ct=default){if(Fail)throw new InvalidDataException("corrupt historical commit");return Task.FromResult(Commits);}
        public Task PutPackageAsync(SavePackageRecord package,CancellationToken ct=default)=>Task.CompletedTask;
        public Task<Stream> OpenPackageAsync(Guid gameId,string packageId,CancellationToken ct=default)=>Task.FromResult<Stream>(new MemoryStream());
        public Task PutCommitAsync(RemoteCommit commit,CancellationToken ct=default)=>Task.CompletedTask;
        public Task WriteStateAsync(RemoteCloudState state,CancellationToken ct=default)=>Task.CompletedTask;
        public Task<SessionLease?> ReadLeaseAsync(Guid gameId,CancellationToken ct=default)=>Task.FromResult<SessionLease?>(null);
        public Task WriteLeaseAsync(SessionLease lease,CancellationToken ct=default)=>Task.CompletedTask;
        public Task<IReadOnlyList<string>> CollectGarbageAsync(Guid gameId,IReadOnlySet<string> retained,DateTimeOffset olderThan,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<string>>([]);
    }
}
