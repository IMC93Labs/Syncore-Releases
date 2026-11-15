using SynCore.Core;
using SynCore.Infrastructure;
using System.Windows.Threading;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed partial class CloudEnginePhase312Tests
{
    [Fact] public void BackgroundSealKeepsDispatcherResponsiveAndSingleOperationProtected()=>WpfTestHost.Run(async()=>
    {
        var game=Guid.NewGuid();var remote=Path.Combine(root,"background-seal-drive");var fixture=await CreateEngineAsync("background-seal",game,remote,Guid.NewGuid(),"base");
        var faults=new BlockingSnapshot();var repository=new CloudStateRepository(fixture.Database);
        var engine=new ResilientCloudEngine(repository,new DurableCloudJournalStore(fixture.Paths),new StableSnapshotService(),new SavePackageCodec(),new FileImmutableCloudStore(remote,new SavePackageCodec()),fixture.Paths,new AuditTrailService(fixture.Paths,fixture.Database),faults);
        var coordinator=new ProtectedGameLaunchCoordinator(new GameRepository(fixture.Database),new GameInstallationRepository(fixture.Database),new HistoryLauncher(),repository,engine,new HistoryGuard(),fixture.Paths);
        Assert.True((await coordinator.RegisterDirectAsync(game)).Success);
        await File.WriteAllTextAsync(Path.Combine(fixture.Active,"slot.sav"),"verified progress");
        faults.Armed=true;var ui=Environment.CurrentManagedThreadId;
        Task<CloudEngineResult?>? completion=null;
        try
        {
            completion=coordinator.CompleteDirectAsync(game);await faults.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotEqual(ui,faults.Thread);Assert.False(completion.IsCompleted);
            await Dispatcher.Yield(DispatcherPriority.Render);
            Assert.False(coordinator.WaitForLocalProtectionAsync(game).IsCompleted);
            Assert.Null(await coordinator.CompleteDirectAsync(game));
        }
        finally{faults.Release.Set();if(completion is not null)Assert.True((await completion)!.Success);}
        Assert.True(await coordinator.WaitForLocalProtectionAsync(game));
        Assert.Equal("verified progress",await File.ReadAllTextAsync(Path.Combine(fixture.Active,"slot.sav")));
    });
    private sealed class BlockingSnapshot:ICloudFaultInjector
    {
        public bool Armed;public int Thread;public readonly ManualResetEventSlim Release=new();public readonly TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task HitAsync(CloudFaultPoint point,Guid operationId,CancellationToken ct=default)
        {
            if(Armed&&point==CloudFaultPoint.BeforeSnapshot){Thread=Environment.CurrentManagedThreadId;Entered.TrySetResult();if(!Release.Wait(TimeSpan.FromSeconds(8),ct))throw new TimeoutException("Snapshot not released by UI regression test");}
            return Task.CompletedTask;
        }
    }
}
