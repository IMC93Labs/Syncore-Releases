using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ApplySessionRecoveryAudit3Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-apply-session-audit3-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory]
    [InlineData(CloudFaultPoint.BeforeLocalSwap)]
    [InlineData(CloudFaultPoint.AfterLocalSwap)]
    public async Task RecoveryNeverReplaysAnUnfinishedApplyWhileAGameIsAlive(CloudFaultPoint point)
    {
        var client=await Client.Create(root);var game=await client.AddGame();var journal=await Interrupt(client,game,point);
        var state=(await client.Repository.GetSaveSetAsync(game.Id,client.Paths.CurrentDeviceId))!;
        var session=new CloudSessionJournal{GameId=game.Id,SaveSetId=state.Id,DeviceId=client.Paths.CurrentDeviceId,State=CloudEngineState.Playing,BaseCommitId=state.BaseCommitId};
        using var process=System.Diagnostics.Process.GetCurrentProcess();session.MainProcessId=process.Id;session.MainProcessPath=process.MainModule!.FileName;session.ProcessStartUtc=new DateTimeOffset(process.StartTime);
        await new DurableCloudJournalStore(client.Paths).WriteSessionAsync(session);await client.Repository.UpsertSessionAsync(session);
        state.State=CloudEngineState.Playing;state.ActiveSessionId=session.SessionId;await client.Repository.UpsertSaveSetAsync(state);
        await File.WriteAllTextAsync(Path.Combine(game.Active,"slot.sav"),"live progress");var journalFile=client.JournalPath(game);var bytes=await File.ReadAllBytesAsync(journalFile);
        Assert.Empty(await client.Engine().RecoverAsync());
        var after=(await client.Repository.GetSaveSetAsync(game.Id,client.Paths.CurrentDeviceId))!;Assert.Equal(CloudEngineState.Playing,after.State);Assert.Equal(session.SessionId,after.ActiveSessionId);
        Assert.Equal("live progress",await File.ReadAllTextAsync(Path.Combine(game.Active,"slot.sav")));Assert.Equal(bytes,await File.ReadAllBytesAsync(journalFile));
    }

    [Fact]
    public async Task ConfirmedOldApplyJournalIsRemovedWithoutReplacingNewLiveProgress()
    {
        var client=await Client.Create(root);var game=await client.AddGame();var journal=await Interrupt(client,game,CloudFaultPoint.AfterLocalCommit);
        var committed=(await client.Repository.GetSaveSetAsync(game.Id,client.Paths.CurrentDeviceId))!;committed.State=CloudEngineState.ReadyToPlay;await client.Repository.UpsertSaveSetAsync(committed);
        Assert.True((await client.Engine().PrepareForPlayLocalAsync(game.Id)).Success);
        var state=(await client.Repository.GetSaveSetAsync(game.Id,client.Paths.CurrentDeviceId))!;
        using var process=System.Diagnostics.Process.GetCurrentProcess();await client.Engine().UpdateSessionProcessAsync(game.Id,state.ActiveSessionId!.Value,"GameSyncHub",process.MainModule!.FileName,process.Id,new DateTimeOffset(process.StartTime));
        await File.WriteAllTextAsync(Path.Combine(game.Active,"slot.sav"),"live progress after B");
        await client.Engine().RecoverAsync();
        var after=(await client.Repository.GetSaveSetAsync(game.Id,client.Paths.CurrentDeviceId))!;Assert.Equal(CloudEngineState.Playing,after.State);Assert.Equal(state.ActiveSessionId,after.ActiveSessionId);
        Assert.False(File.Exists(client.JournalPath(game)));Assert.Equal("live progress after B",await File.ReadAllTextAsync(Path.Combine(game.Active,"slot.sav")));
        Assert.Equal("A",await File.ReadAllTextAsync(Path.Combine(journal.PreviousPath,"slot.sav")));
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
