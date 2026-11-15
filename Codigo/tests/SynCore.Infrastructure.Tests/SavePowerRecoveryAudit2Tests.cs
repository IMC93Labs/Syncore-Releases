using Microsoft.Data.Sqlite;
using System.Reflection;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SavePowerRecoveryAudit2Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-save-power-audit2-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory]
    [InlineData(CloudFaultPoint.BeforeLocalSwap)]
    [InlineData(CloudFaultPoint.AfterLocalSwap)]
    public async Task DamagedDownloadIsRecoveredFromExactHistoryWithoutLosingRejectedBytes(CloudFaultPoint point)
    {
        var client=await Client.Create(root);var game=await client.AddGame();
        var journal=await Interrupt(client,game,point);
        await File.WriteAllTextAsync(journal.DownloadPath,"interrupted download");
        var results=await client.Engine().RecoverAsync();
        Assert.Contains(results,value=>value.Success&&value.CommitId==game.Current.CommitId);
        await AssertRecovered(client,game);
        var rejected=Assert.Single(Directory.GetFiles(Path.GetDirectoryName(journal.DownloadPath)!,"*.rejected-*"));
        Assert.Equal("interrupted download",await File.ReadAllTextAsync(rejected));
    }

    [Fact]
    public async Task DamagedStagingIsRebuiltFromVerifiedPackageBeforePromotion()
    {
        var client=await Client.Create(root);var game=await client.AddGame();
        var journal=await Interrupt(client,game,CloudFaultPoint.DuringLocalSwap);
        await File.WriteAllTextAsync(Path.Combine(journal.StagingPath,"slot.sav"),"partial extraction");
        await client.Engine().RecoverAsync();await AssertRecovered(client,game);
        var rejected=Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(game.Active)!,".gsh-apply-*.interrupted-*"));
        Assert.Equal("partial extraction",await File.ReadAllTextAsync(Path.Combine(rejected,"slot.sav")));
        Assert.Equal("A",await File.ReadAllTextAsync(Path.Combine(journal.PreviousPath,"slot.sav")));
    }

    [Fact]
    public async Task DamagedPreviousCopyIsNeverMarkedAsHealthyOnRollback()
    {
        var client=await Client.Create(root);var game=await client.AddGame();
        var journal=await Interrupt(client,game,CloudFaultPoint.DuringLocalSwap);
        await File.WriteAllTextAsync(Path.Combine(journal.StagingPath,"slot.sav"),"partial extraction");
        await File.WriteAllTextAsync(Path.Combine(journal.PreviousPath,"slot.sav"),"unknown changed previous");
        await client.Engine().RecoverAsync();
        var state=await client.Repository.GetSaveSetAsync(game.Id,client.Paths.CurrentDeviceId);
        Assert.Equal(CloudEngineState.RecoveryRequired,state!.State);
        Assert.False(Directory.Exists(game.Active));
        Assert.Equal("unknown changed previous",await File.ReadAllTextAsync(Path.Combine(journal.PreviousPath,"slot.sav")));
    }

    [Fact]
    public async Task LockedDownloadRemainsRetryableAndBackgroundRecoveryCompletesAfterRelease()
    {
        var client=await Client.Create(root);var game=await client.AddGame();
        var journal=await Interrupt(client,game,CloudFaultPoint.BeforeLocalSwap);
        await using(var held=new FileStream(journal.DownloadPath,FileMode.Open,FileAccess.Read,FileShare.None))
        {
            await client.Engine().RecoverAsync();
            Assert.Equal(CloudEngineState.DownloadPending,(await client.Repository.GetSaveSetAsync(game.Id,client.Paths.CurrentDeviceId))!.State);
            Assert.Equal("A",await File.ReadAllTextAsync(Path.Combine(game.Active,"slot.sav")));
        }
        var results=await client.Engine().RecoverPendingDownloadsAsync();
        Assert.Contains(results,value=>value.Success&&value.CommitId==game.Current.CommitId);
        await AssertRecovered(client,game);
    }

    [Fact]
    public async Task BackgroundRecoveryDoesNotRevisitAmbiguousProtectedVariants()
    {
        var client=await Client.Create(root);var game=await client.AddGame();
        var journal=await Interrupt(client,game,CloudFaultPoint.AfterLocalSwap);
        await File.WriteAllTextAsync(Path.Combine(game.Active,"slot.sav"),"new local progress");
        await client.Engine().RecoverAsync();
        var before=Directory.GetFiles(Path.GetDirectoryName(game.Active)!,"*",SearchOption.AllDirectories).ToDictionary(p=>p,p=>File.ReadAllBytes(p));
        Assert.Empty(await client.Engine().RecoverPendingDownloadsAsync());
        foreach(var row in before)Assert.Equal(row.Value,await File.ReadAllBytesAsync(row.Key));
        Assert.Equal(CloudEngineState.RecoveryRequired,(await client.Repository.GetSaveSetAsync(game.Id,client.Paths.CurrentDeviceId))!.State);
    }
    [Fact]
    public async Task MissingLocalReplicasAreRecoveredFromTheExactRemotePackage()
    {
        var client=await Client.Create(root);var game=await client.AddGame();
        var journal=await Interrupt(client,game,CloudFaultPoint.AfterLocalSwap);
        File.Delete(journal.DownloadPath);
        foreach(var file in Directory.GetFiles(Path.Combine(client.Paths.Root,"ProtectedSaveHistory"),"*.gshpack",SearchOption.AllDirectories))File.Delete(file);
        await client.Engine().RecoverAsync();await AssertRecovered(client,game);
    }

    [Fact]
    public async Task OfflineInterruptedDownloadIsRetriedInBackgroundWhenTheNetworkReturns()
    {
        var client=await Client.Create(root);var game=await client.AddGame();
        Assert.False((await client.Engine(new ThrowAt(CloudFaultPoint.DuringDownload)).PrepareForPlayAsync(game.Id)).Success);
        Assert.False(File.Exists(client.JournalPath(game)));
        var remote=DispatchProxy.Create<IImmutableCloudStore,OfflineProxy>();var proxy=(OfflineProxy)(object)remote;proxy.Inner=client.Remote;proxy.Offline=true;
        var engine=new ResilientCloudEngine(client.Repository,new(client.Paths),new(),new(),remote,client.Paths,new AuditTrailService(client.Paths,client.Database));
        await engine.RecoverPendingDownloadsAsync();
        Assert.Equal(CloudEngineState.DownloadPending,(await client.Repository.GetSaveSetAsync(game.Id,client.Paths.CurrentDeviceId))!.State);
        Assert.Equal("A",await File.ReadAllTextAsync(Path.Combine(game.Active,"slot.sav")));
        proxy.Offline=false;await engine.RecoverPendingDownloadsAsync();await AssertRecovered(client,game);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptedPreflightResumesOnlyWithoutAnOpenGameSession(bool openSession)
    {
        var client=await Client.Create(root);var game=await client.AddGame();
        if(openSession)Assert.True((await client.Engine().PrepareForPlayLocalAsync(game.Id)).Success);
        var state=(await client.Repository.GetSaveSetAsync(game.Id,client.Paths.CurrentDeviceId))!;state.State=CloudEngineState.PreflightChecking;await client.Repository.UpsertSaveSetAsync(state);
        var results=await client.Engine().RecoverPendingDownloadsAsync();
        if(openSession){Assert.Empty(results);Assert.Equal("A",await File.ReadAllTextAsync(Path.Combine(game.Active,"slot.sav")));}
        else await AssertRecovered(client,game);
    }

    public class OfflineProxy:DispatchProxy
    {
        public IImmutableCloudStore Inner=null!;public bool Offline;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(Offline)throw new HttpRequestException("synthetic network outage");
            try{return method!.Invoke(Inner,args);}catch(TargetInvocationException error)when(error.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();throw;}
        }
    }

    private static async Task<LocalApplyJournal> Interrupt(Client client,Scenario game,CloudFaultPoint point)
    {
        var result=await client.Engine(new ThrowAt(point)).PrepareForPlayAsync(game.Id);Assert.False(result.Success,result.Message);
        var journal=Assert.Single(await new DurableCloudJournalStore(client.Paths).ReadLocalAppliesAsync(),value=>value.GameId==game.Id);
        Assert.Equal(game.Current.CommitId,journal.CommitId);return journal;
    }
    private static async Task AssertRecovered(Client client,Scenario game)
    {
        var state=await client.Repository.GetSaveSetAsync(game.Id,client.Paths.CurrentDeviceId);
        Assert.Equal(CloudEngineState.Synced,state!.State);Assert.True(state.HasValidLocalCopy);Assert.False(state.HasLocalChanges);Assert.Equal(game.Current.CommitId,state.CurrentCommitId);
        Assert.Equal("B",await File.ReadAllTextAsync(Path.Combine(game.Active,"slot.sav")));
        Assert.False(File.Exists(client.JournalPath(game)));Assert.False(File.Exists(client.JournalPath(game)+".previous"));
        var remote=await client.Remote.ReadStateAsync(game.Id);Assert.Equal(game.Current.CommitId,remote!.CurrentCommitId);Assert.Equal(game.Current.PackageId,remote.CurrentPackageId);
    }
    private sealed record Scenario(Guid Id,string Active,SavePackageRecord Current);
    private sealed class ThrowAt(CloudFaultPoint target):ICloudFaultInjector
    {
        public Task HitAsync(CloudFaultPoint point,Guid operationId,CancellationToken ct=default)=>point==target?Task.FromException(new IOException("simulated process stop at "+point)):Task.CompletedTask;
    }
    private sealed record Client(AppPaths Paths,SqliteDatabase Database,CloudStateRepository Repository,FileImmutableCloudStore Remote)
    {
        public ResilientCloudEngine Engine(ICloudFaultInjector? fault=null)=>new(Repository,new DurableCloudJournalStore(Paths),new StableSnapshotService(),new SavePackageCodec(),Remote,Paths,new AuditTrailService(Paths,Database),fault);
        public string JournalPath(Scenario game)=>Path.Combine(Paths.CloudJournalDirectory,"local-apply",CloudIdentity.SaveSetId(game.Id).ToString("N")+".json");
        public static async Task<Client> Create(string root)
        {
            var paths=new AppPaths(false,Path.Combine(root,"client"),deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();
            return new(paths,db,new CloudStateRepository(db),new FileImmutableCloudStore(Path.Combine(root,"remote"),new SavePackageCodec()));
        }
        public async Task<Scenario> AddGame()
        {
            var game=Guid.NewGuid();var set=CloudIdentity.SaveSetId(game);var codec=new SavePackageCodec();
            var active=Directory.CreateDirectory(Path.Combine(Paths.CloudGamesDirectory,game.ToString("N"),"ActiveSave")).FullName;await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"A");
            var baseline=await codec.CreateAsync(active,Path.Combine(Paths.CloudPackageDirectory,game.ToString("N")+"-A.gshpack"),game,set,Paths.CurrentDeviceId,null,Guid.NewGuid());
            await Repository.UpsertPackageAsync(baseline);await Remote.PutPackageAsync(baseline);await Repository.UpsertCommitAsync(Commit(baseline,null));await Remote.PutCommitAsync(Commit(baseline,null));
            await Repository.UpsertSaveSetAsync(new(){Id=set,GameId=game,DeviceId=Paths.CurrentDeviceId,State=CloudEngineState.Synced,BaseCommitId=baseline.CommitId,CurrentCommitId=baseline.CommitId,CurrentPackageId=baseline.PackageId,HasValidLocalCopy=true,RemoteProtocolVersion=RemoteProtocolVersion.ResilientPackageV2,LegacyMigrationState=LegacyMigrationState.ResilientActive,ResilientActivationVerified=true,Sources=[new(){SaveSetId=set,ActivePath=active,OriginalPath=active,Verified=true}]});
            var successor=Directory.CreateDirectory(Path.Combine(Paths.TempDirectory,game.ToString("N"))).FullName;await File.WriteAllTextAsync(Path.Combine(successor,"slot.sav"),"B");
            var current=await codec.CreateAsync(successor,Path.Combine(Paths.TempDirectory,game.ToString("N")+"-B.gshpack"),game,set,Guid.NewGuid(),baseline.CommitId,Guid.NewGuid());
            await Remote.PutPackageAsync(current);await Remote.PutCommitAsync(Commit(current,baseline.CommitId));
            await Remote.WriteStateAsync(new(){GameId=game,SaveSetId=set,CurrentCommitId=current.CommitId,CurrentPackageId=current.PackageId,PreviousCommitId=baseline.CommitId,PreviousPackageId=baseline.PackageId,Sequence=2,OperationId=current.OperationId,UpdatedUtc=DateTimeOffset.UtcNow});
            return new(game,active,current);
        }
        private static RemoteCommit Commit(SavePackageRecord package,string? parent)=>new(){GameId=package.GameId,SaveSetId=package.SaveSetId,DeviceId=package.DeviceId,CommitId=package.CommitId,ParentCommitId=parent,PackageId=package.PackageId,PackageHash=package.PackageHash,ManifestHash=package.ManifestHash,OperationId=package.OperationId,CreatedUtc=package.CreatedUtc,FileCount=1,TotalBytes=1};
    }
}
