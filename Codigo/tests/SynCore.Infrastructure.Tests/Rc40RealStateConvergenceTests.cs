using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class Rc40RealStateConvergenceTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"GameSyncHub_Test","Rc40RealState-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task SupersededJournalCannotRemainInterruptedInSqliteOrTransferCenter()
    {
        var fixture=await CreateAsync();
        var center=new TransferCenterService();await fixture.NewEngine(center).RecoverAsync();
        await center.RestorePendingAsync(fixture.Repository,fixture.Games,fixture.Paths.CurrentDeviceId);
        Assert.Empty(await fixture.Repository.GetIncompleteOperationsAsync());
        Assert.Equal(CloudOperationStage.Superseded,(await fixture.Repository.GetOperationAsync(fixture.StaleOperationId))!.Stage);
        Assert.Empty(center.Current.Operations);
        Assert.False(center.Current.HasBlockingWork);
    }

    [Fact]
    public async Task ExactRc40StateConvergesOnceAndRemainsHealthyAcrossThreeRestarts()
    {
        var fixture=await CreateAsync();
        for(var boot=1;boot<=3;boot++)
        {
            var center=new TransferCenterService();var recovered=await fixture.NewEngine(center).RecoverAsync();await center.RestorePendingAsync(fixture.Repository,fixture.Games,fixture.Paths.CurrentDeviceId);var set=(await fixture.Repository.GetSaveSetAsync(fixture.GameId,fixture.Paths.CurrentDeviceId))!;
            Assert.Equal(CloudEngineState.Synced,set.State);Assert.True(set.HasValidLocalCopy);Assert.False(set.HasLocalChanges);Assert.Empty(await fixture.Repository.GetIncompleteOperationsAsync());Assert.Empty(await fixture.Repository.GetOpenConflictsAsync(fixture.GameId));Assert.Empty(center.Current.Operations);Assert.False(center.Current.HasBlockingWork);if(boot>1)Assert.Empty(recovered);
        }
    }

    [Fact]
    public async Task RepairUsesTheSameReconciliationAndClearsTheExistingProjection()
    {
        var fixture=await CreateAsync();var center=new TransferCenterService();await center.RestorePendingAsync(fixture.Repository,fixture.Games,fixture.Paths.CurrentDeviceId);Assert.Single(center.Current.Operations);var repaired=await fixture.NewEngine(center).RepairSynchronizationAsync(fixture.GameId);Assert.True(repaired.Success,repaired.Message);Assert.Equal(CloudEngineState.Synced,(await fixture.Repository.GetSaveSetAsync(fixture.GameId,fixture.Paths.CurrentDeviceId))!.State);Assert.Empty(await fixture.Repository.GetIncompleteOperationsAsync());Assert.Empty(center.Current.Operations);
    }

    private async Task<Fixture> CreateAsync()
    {
        var data=JsonSerializer.Deserialize<FixtureData>(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,"Fixtures","rc40-rdr2-stale-operation.json")),new JsonSerializerOptions{PropertyNameCaseInsensitive=true})!;
        var paths=new AppPaths(false,root,deviceIdOverride:Guid.NewGuid());var database=new SqliteDatabase(paths);await database.InitializeAsync();var repository=new CloudStateRepository(database);var games=new GameRepository(database);var gameId=Guid.Parse(data.GameId);var saveSetId=Guid.Parse(data.SaveSetId);var staleId=Guid.Parse(data.StaleOperationId);var currentId=Guid.Parse(data.CurrentOperationId);var active=Directory.CreateDirectory(Path.Combine(paths.CloudGamesDirectory,gameId.ToString("N"),"ActiveSave")).FullName;await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"RDR2 verified current bytes");await games.UpsertAsync(new Game{Id=gameId,Name="Red Dead Redemption 2"});
        var codec=new SavePackageCodec();var stalePackage=await codec.CreateAsync(active,Path.Combine(paths.CloudPackageDirectory,staleId.ToString("N")+".gshpack"),gameId,saveSetId,paths.CurrentDeviceId,null,staleId);var currentPackage=await codec.CreateAsync(active,Path.Combine(paths.CloudPackageDirectory,currentId.ToString("N")+".gshpack"),gameId,saveSetId,paths.CurrentDeviceId,stalePackage.CommitId,currentId);await repository.UpsertPackageAsync(stalePackage);await repository.UpsertPackageAsync(currentPackage);
        var currentCommit=new RemoteCommit{CommitId=currentPackage.CommitId,ParentCommitId=stalePackage.CommitId,PackageId=currentPackage.PackageId,PackageHash=currentPackage.PackageHash,ManifestHash=currentPackage.ManifestHash,GameId=gameId,SaveSetId=saveSetId,DeviceId=paths.CurrentDeviceId,OperationId=currentId,FileCount=1,TotalBytes=new FileInfo(Path.Combine(active,"slot.sav")).Length,CreatedUtc=DateTimeOffset.UtcNow};var remoteRoot=Path.Combine(root,"Remote");var remote=new FileImmutableCloudStore(remoteRoot,codec);await remote.PutPackageAsync(currentPackage);await remote.PutCommitAsync(currentCommit);await remote.WriteStateAsync(new RemoteCloudState{SchemaVersion=2,GameId=gameId,SaveSetId=saveSetId,CurrentCommitId=currentCommit.CommitId,CurrentPackageId=currentPackage.PackageId,PreviousCommitId=stalePackage.CommitId,PreviousPackageId=stalePackage.PackageId,OperationId=currentId,Sequence=2,UpdatedUtc=DateTimeOffset.UtcNow});await repository.UpsertCommitAsync(currentCommit);
        await repository.UpsertSaveSetAsync(new GameSaveSet{Id=saveSetId,GameId=gameId,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.Synced,CurrentCommitId=currentCommit.CommitId,BaseCommitId=currentCommit.CommitId,CurrentPackageId=currentPackage.PackageId,PreviousPackageId=stalePackage.PackageId,HasValidLocalCopy=true,HasLocalChanges=false,ResilientActivationVerified=true,RemoteProtocolVersion=RemoteProtocolVersion.ResilientPackageV2,LegacyMigrationState=LegacyMigrationState.ResilientActive,Sources=[new SaveSource{SaveSetId=saveSetId,ActivePath=active,OriginalPath=active,Verified=true}]});
        var journals=new DurableCloudJournalStore(paths);var stale=new CloudSyncOperation{OperationId=staleId,SaveSetId=saveSetId,GameId=gameId,Kind=CloudOperationKind.Upload,Stage=CloudOperationStage.Superseded,PackageId=stalePackage.PackageId,CommitId=stalePackage.CommitId,Error="Paquete anterior preservado fuera de cola."};for(var i=0;i<6;i++)await journals.WriteOperationAsync(stale);stale.Stage=CloudOperationStage.Interrupted;stale.Error="A task was canceled.";await journals.WriteOperationAsync(stale);await repository.UpsertOperationAsync(stale);var current=new CloudSyncOperation{OperationId=currentId,SaveSetId=saveSetId,GameId=gameId,Kind=CloudOperationKind.Publish,Stage=CloudOperationStage.Completed,PackageId=currentPackage.PackageId,CommitId=currentPackage.CommitId,Sequence=12};await repository.UpsertOperationAsync(current);await journals.WriteOperationAsync(current);
        return new(paths,database,repository,games,remote,staleId,gameId);
    }

    private sealed record Fixture(AppPaths Paths,SqliteDatabase Database,CloudStateRepository Repository,GameRepository Games,IImmutableCloudStore Remote,Guid StaleOperationId,Guid GameId)
    {
        public ResilientCloudEngine NewEngine(TransferCenterService center)=>new(Repository,new DurableCloudJournalStore(Paths),new StableSnapshotService(),new SavePackageCodec(),Remote,Paths,new AuditTrailService(Paths,Database),games:Games,transfers:center);
    }
    private sealed record FixtureData(string GameId,string SaveSetId,string StaleOperationId,string CurrentOperationId);
    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}
}
