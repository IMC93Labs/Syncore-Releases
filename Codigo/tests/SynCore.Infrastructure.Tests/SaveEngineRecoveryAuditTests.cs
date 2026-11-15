using System.Text.Json;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

// Synthetic local saves and a filesystem remote only; no production credentials.
public sealed class SaveEngineRecoveryAuditTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-save-engine-audit-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact]
    public async Task RestartAfterDownloadCleanupUsesDurablePackageWithoutUserIntervention()
    {
        var client=await Client.Create(root);var game=await client.AddGame();
        var journal=await Interrupt(client,game,CloudFaultPoint.AfterLocalCommit);
        Assert.Equal(LocalApplyStage.MetadataCommitted,journal.Stage);
        File.Delete(journal.DownloadPath);Assert.False(File.Exists(journal.DownloadPath));

        var results=await client.Engine().RecoverAsync();
        Assert.Contains(results,result=>result.Success&&result.CommitId==game.Current.CommitId);
        await AssertRecovered(client,game);
        Assert.Equal("A",await File.ReadAllTextAsync(Path.Combine(journal.PreviousPath,"slot.sav")));
    }

    [Fact]
    public async Task TruncatedLatestApplyJournalFallsBackToPreviousAndChecksPromotedBytes()
    {
        var client=await Client.Create(root);var game=await client.AddGame();
        var journal=await Interrupt(client,game,CloudFaultPoint.AfterLocalSwap);
        var file=client.JournalPath(game);var previous=await File.ReadAllBytesAsync(file+".previous");Assert.NotEmpty(previous);
        await File.WriteAllTextAsync(file,"{truncated");

        var results=await client.Engine().RecoverAsync();
        Assert.Contains(results,result=>result.Success&&result.CommitId==game.Current.CommitId);
        await AssertRecovered(client,game);
        Assert.Equal("A",await File.ReadAllTextAsync(Path.Combine(journal.PreviousPath,"slot.sav")));
    }

    [Fact]
    public async Task UnreadableJournalBlocksOnlyItsGameAndPreservesAllExistingEvidence()
    {
        var client=await Client.Create(root);var damaged=await client.AddGame();var healthy=await client.AddGame();
        var damagedApply=await Interrupt(client,damaged,CloudFaultPoint.AfterLocalSwap);
        await Interrupt(client,healthy,CloudFaultPoint.AfterLocalSwap);
        await File.WriteAllTextAsync(client.JournalPath(damaged),"{damaged primary");await File.WriteAllTextAsync(client.JournalPath(damaged)+".previous","{damaged previous");
        var evidence=Directory.GetFiles(Path.GetDirectoryName(damaged.Active)!,"*",SearchOption.AllDirectories)
            .Concat(new[]{client.JournalPath(damaged),client.JournalPath(damaged)+".previous"}).ToDictionary(path=>path,path=>File.ReadAllBytes(path));

        await client.Engine().RecoverAsync();
        var state=await client.Repository.GetSaveSetAsync(damaged.Id,client.Paths.CurrentDeviceId);Assert.Equal(CloudEngineState.RecoveryRequired,state!.State);
        foreach(var item in evidence){Assert.True(File.Exists(item.Key),item.Key);Assert.Equal(item.Value,await File.ReadAllBytesAsync(item.Key));}
        Assert.Equal("B",await File.ReadAllTextAsync(Path.Combine(damaged.Active,"slot.sav")));Assert.Equal("A",await File.ReadAllTextAsync(Path.Combine(damagedApply.PreviousPath,"slot.sav")));
        await AssertRecovered(client,healthy);
        Assert.False((await client.Engine().PrepareForPlayAsync(damaged.Id)).CanPlay);
    }

    [Fact]
    public async Task JournalWithForeignGameIdentityNeverPromotesOrDeletesAnySaveBytes()
    {
        var client=await Client.Create(root);var game=await client.AddGame();
        var journal=await Interrupt(client,game,CloudFaultPoint.BeforeLocalSwap);
        var forged=journal with{GameId=Guid.NewGuid()};var file=client.JournalPath(game);
        await File.WriteAllTextAsync(file,JsonSerializer.Serialize(forged));await File.WriteAllTextAsync(file+".previous",JsonSerializer.Serialize(forged));
        var paths=Directory.GetFiles(Path.GetDirectoryName(game.Active)!,"*",SearchOption.AllDirectories).Concat(new[]{file,file+".previous"});
        var evidence=paths.ToDictionary(path=>path,path=>File.ReadAllBytes(path));

        await client.Engine().RecoverAsync();
        var state=await client.Repository.GetSaveSetAsync(game.Id,client.Paths.CurrentDeviceId);Assert.Equal(CloudEngineState.RecoveryRequired,state!.State);
        Assert.Equal("A",await File.ReadAllTextAsync(Path.Combine(game.Active,"slot.sav")));
        foreach(var item in evidence){Assert.True(File.Exists(item.Key),item.Key);Assert.Equal(item.Value,await File.ReadAllBytesAsync(item.Key));}
    }

    [Theory]
    [InlineData("staging-is-active")]
    [InlineData("previous-is-active")]
    [InlineData("staging-is-previous")]
    [InlineData("staging-under-active")]
    public async Task OverlappingJournalPathsCannotPromoteOrCleanUpAnySaveBytes(string overlap)
    {
        var client=await Client.Create(root);var game=await client.AddGame();
        var journal=await Interrupt(client,game,CloudFaultPoint.BeforeLocalSwap);
        var forged=overlap switch
        {
            "staging-is-active"=>journal with{StagingPath=journal.ActivePath},
            "previous-is-active"=>journal with{PreviousPath=journal.ActivePath},
            "staging-is-previous"=>journal with{StagingPath=journal.PreviousPath},
            _=>journal with{StagingPath=Path.Combine(journal.ActivePath,"nested-staging")}
        };
        var file=client.JournalPath(game);await File.WriteAllTextAsync(file,JsonSerializer.Serialize(forged));await File.WriteAllTextAsync(file+".previous",JsonSerializer.Serialize(forged));
        var gameRoot=Path.GetDirectoryName(game.Active)!;
        var directories=Directory.GetDirectories(gameRoot,"*",SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();
        var evidence=Directory.GetFiles(gameRoot,"*",SearchOption.AllDirectories).Concat(new[]{file,file+".previous"}).ToDictionary(path=>path,path=>File.ReadAllBytes(path));

        await client.Engine().RecoverAsync();
        var state=await client.Repository.GetSaveSetAsync(game.Id,client.Paths.CurrentDeviceId);Assert.Equal(CloudEngineState.RecoveryRequired,state!.State);
        Assert.Equal(directories,Directory.GetDirectories(gameRoot,"*",SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(evidence.Keys.Order(StringComparer.Ordinal),Directory.GetFiles(gameRoot,"*",SearchOption.AllDirectories).Concat(new[]{file,file+".previous"}).Order(StringComparer.Ordinal));
        foreach(var item in evidence){Assert.True(File.Exists(item.Key),item.Key);Assert.Equal(item.Value,await File.ReadAllBytesAsync(item.Key));}
        Assert.Equal("A",await File.ReadAllTextAsync(Path.Combine(game.Active,"slot.sav")));
    }

    [Fact]
    public async Task PromotedSaveRecoversWithoutDownloadOrSqlitePackageUsingProtectedHistory()
    {
        var client=await Client.Create(root);var game=await client.AddGame();
        var journal=await Interrupt(client,game,CloudFaultPoint.AfterLocalSwap);Assert.Equal(LocalApplyStage.ActivePromoted,journal.Stage);
        Assert.Null(await client.Repository.GetPackageAsync(game.Current.PackageId));
        var history=new ProtectedSaveHistoryStore(Path.Combine(client.Paths.Root,"ProtectedSaveHistory"),new SavePackageCodec());
        Assert.NotNull(await history.FindVerifiedPackageAsync(game.Id,CloudIdentity.SaveSetId(game.Id),game.Current.PackageHash));
        File.Delete(journal.DownloadPath);

        var results=await client.Engine().RecoverAsync();
        Assert.Contains(results,result=>result.Success&&result.CommitId==game.Current.CommitId);await AssertRecovered(client,game);
        Assert.NotNull(await client.Repository.GetPackageAsync(game.Current.PackageId));
        Assert.Equal("A",await File.ReadAllTextAsync(Path.Combine(journal.PreviousPath,"slot.sav")));
    }

    [Fact]
    public async Task InterruptedDownloadWithUnresolvableRemoteCurrentNeverClaimsSynchronization()
    {
        var client=await Client.Create(root);var game=await client.AddGame();
        var state=(await client.Repository.GetSaveSetAsync(game.Id,client.Paths.CurrentDeviceId))!;state.State=CloudEngineState.DownloadPending;await client.Repository.UpsertSaveSetAsync(state);
        var remote=(await client.Remote.ReadStateAsync(game.Id))!;remote.CurrentCommitId=Guid.NewGuid().ToString("N");await client.Remote.WriteStateAsync(remote);
        Assert.False(File.Exists(client.JournalPath(game)));var before=await File.ReadAllBytesAsync(Path.Combine(game.Active,"slot.sav"));

        await client.Engine().RecoverAsync();
        state=(await client.Repository.GetSaveSetAsync(game.Id,client.Paths.CurrentDeviceId))!;Assert.Equal(CloudEngineState.RecoveryRequired,state.State);
        Assert.Equal(before,await File.ReadAllBytesAsync(Path.Combine(game.Active,"slot.sav")));
        Assert.Equal(remote.CurrentCommitId,(await client.Remote.ReadStateAsync(game.Id))!.CurrentCommitId);
        Assert.False(File.Exists(client.JournalPath(game)));Assert.False((await client.Engine().PrepareForPlayAsync(game.Id)).CanPlay);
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
