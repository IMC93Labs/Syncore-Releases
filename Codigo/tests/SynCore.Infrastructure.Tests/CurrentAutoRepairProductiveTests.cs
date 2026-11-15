using System.Security.Cryptography;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class CurrentAutoRepairProductiveTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-current-repair-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}

    [Fact] public async Task Healthy_current_creates_no_job_and_no_repair_call()
    {
        var f=await Fixture.Create(root,"healthy",corruption:null);var result=await f.Engine.PrepareForPlayAsync(f.Game);Assert.True(result.Success,result.Message);Assert.Equal(0,f.Store.RepairWrites);Assert.False(Directory.Exists(f.Jobs));
    }

    [Theory][InlineData("same-size")][InlineData("size")][InlineData("metadata")][InlineData("missing")]
    public async Task Productive_detector_rejects_current_preserves_local_and_creates_one_durable_job(string corruption)
    {
        var f=await Fixture.Create(root,corruption,corruption);var before=await File.ReadAllBytesAsync(Path.Combine(f.Active,"slot.sav"));for(var i=0;i<3;i++){var result=await f.Engine.PrepareForPlayAsync(f.Game);Assert.True(result.CanPlay,result.Message);Assert.Equal(before,await File.ReadAllBytesAsync(Path.Combine(f.Active,"slot.sav")));await f.ClosePreparedSessionAsync();}Assert.Single(Directory.EnumerateFiles(f.Jobs,"*.json"));Assert.Equal(0,f.Store.RepairWrites);
    }

    [Theory][InlineData("same-size")][InlineData("metadata")] public async Task Exact_source_restart_recover_repairs_readback_and_normal_retry_installs_N(string corruption)
    {
        var f=await Fixture.Create(root,"full-"+corruption,corruption);var localBefore=await File.ReadAllBytesAsync(Path.Combine(f.Active,"slot.sav"));Assert.True((await f.Engine.PrepareForPlayAsync(f.Game)).CanPlay);Assert.Equal(localBefore,await File.ReadAllBytesAsync(Path.Combine(f.Active,"slot.sav")));await f.ClosePreparedSessionAsync();var restarted=f.NewEngine();await restarted.RecoverAsync();Assert.Equal(1,f.Store.RepairWrites);Assert.Equal(f.PackageBytes,f.Store.Bytes);var retry=await restarted.PrepareForPlayAsync(f.Game);Assert.True(retry.Success,retry.Message);Assert.Equal("N-exact",await File.ReadAllTextAsync(Path.Combine(f.Active,"slot.sav")));var journal=await File.ReadAllTextAsync(Assert.Single(Directory.EnumerateFiles(f.Jobs,"*.json")));Assert.Contains($"\"Stage\": {(int)AutoRepairJournalStage.Completed}",journal);
    }

    [Fact] public async Task Missing_package_is_durable_but_not_falsely_recreated_without_physical_identity()
    {
        var f=await Fixture.Create(root,"missing-safe","missing");Assert.True((await f.Engine.PrepareForPlayAsync(f.Game)).CanPlay);await f.ClosePreparedSessionAsync();await f.NewEngine().RecoverAsync();Assert.Equal(0,f.Store.RepairWrites);var journal=await File.ReadAllTextAsync(Assert.Single(Directory.EnumerateFiles(f.Jobs,"*.json")));Assert.Contains($"\"Stage\": {(int)AutoRepairJournalStage.RepairRequired}",journal);
    }

    [Fact] public async Task Stale_repairer_never_overwrites_and_converges_when_winner_is_exact()
    {
        var f=await Fixture.Create(root,"race","same-size");var observed=await f.Store.InspectPackageAsync(f.Game,f.Package.PackageId);var target=f.Target(observed!);f.Store.ExternalReplace(f.PackageBytes);var result=await f.Store.RepairCorruptPackageAsync(target,f.Package);Assert.Equal(CloudPackageRepairStatus.AlreadyHealthy,result.Status);Assert.Equal(0,f.Store.RepairWrites);f.Store.ExternalReplace([9,8,7]);result=await f.Store.RepairCorruptPackageAsync(target,f.Package);Assert.Equal(CloudPackageRepairStatus.StaleTarget,result.Status);Assert.Equal(0,f.Store.RepairWrites);
    }

    [Fact] public async Task Productive_offline_is_retry_later_then_restart_repairs_and_pull_installs_N()
    {
        var f=await Fixture.Create(root,"offline","same-size");var local=await File.ReadAllBytesAsync(Path.Combine(f.Active,"slot.sav"));Assert.True((await f.Engine.PrepareForPlayAsync(f.Game)).CanPlay);await f.ClosePreparedSessionAsync();Assert.Single(Directory.EnumerateFiles(f.Jobs,"*.json"));f.Store.OfflineBeforeWrite=true;await f.NewEngine().RecoverAsync();Assert.Equal(0,f.Store.SuccessfulWriteCount);Assert.Equal(local,await File.ReadAllBytesAsync(Path.Combine(f.Active,"slot.sav")));Assert.Equal(AutoRepairJournalStage.RetryPending,await f.JobStageAsync());f.Store.OfflineBeforeWrite=false;var restarted=f.NewEngine();var attempts=f.Store.RepairAttemptCount;await restarted.RecoverAsync();Assert.Equal(attempts,f.Store.RepairAttemptCount);Assert.Equal(AutoRepairJournalStage.RetryPending,await f.JobStageAsync());f.Clock.Advance(TimeSpan.FromMinutes(3));await restarted.RecoverAsync();Assert.Equal(1,f.Store.SuccessfulWriteCount);Assert.Equal(AutoRepairJournalStage.Completed,await f.JobStageAsync());Assert.True((await restarted.PrepareForPlayAsync(f.Game)).Success);Assert.Equal("N-exact",await File.ReadAllTextAsync(Path.Combine(f.Active,"slot.sav")));var writes=f.Store.SuccessfulWriteCount;await restarted.RecoverAsync();Assert.Equal(writes,f.Store.SuccessfulWriteCount);Assert.Single(Directory.EnumerateFiles(f.Jobs,"*.json"));
    }

    [Fact] public async Task Productive_lost_response_is_reconciled_after_restart_with_one_write_and_pull_installs_N()
    {
        var f=await Fixture.Create(root,"lost-response","same-size");Assert.True((await f.Engine.PrepareForPlayAsync(f.Game)).CanPlay);await f.ClosePreparedSessionAsync();var beforeEtag=f.Store.ETag;f.Store.LoseResponseAfterWrite=true;await f.NewEngine().RecoverAsync();Assert.Equal(1,f.Store.SuccessfulWriteCount);Assert.NotEqual(beforeEtag,f.Store.ETag);Assert.Equal(f.PackageBytes,f.Store.Bytes);Assert.Equal(AutoRepairJournalStage.RetryPending,await f.JobStageAsync());f.Store.LoseResponseAfterWrite=false;var restarted=f.NewEngine();var attempts=f.Store.RepairAttemptCount;await restarted.RecoverAsync();Assert.Equal(attempts,f.Store.RepairAttemptCount);Assert.Equal(AutoRepairJournalStage.RetryPending,await f.JobStageAsync());f.Clock.Advance(TimeSpan.FromMinutes(3));await restarted.RecoverAsync();Assert.Equal(1,f.Store.SuccessfulWriteCount);Assert.Equal(AutoRepairJournalStage.Completed,await f.JobStageAsync());Assert.True((await restarted.PrepareForPlayAsync(f.Game)).Success);Assert.Equal("N-exact",await File.ReadAllTextAsync(Path.Combine(f.Active,"slot.sav")));var writes=f.Store.SuccessfulWriteCount;await restarted.RecoverAsync();Assert.Equal(writes,f.Store.SuccessfulWriteCount);
    }

    private sealed class Fixture
    {
        public required Guid Game;public required AppPaths Paths;public required SqliteDatabase Db;public required string Active;public required RepairStore Store;public required ResilientCloudEngine Engine;public required SavePackageRecord Package;public required byte[] PackageBytes;public RepairTestClock Clock=new();
        public string Jobs=>Path.Combine(Paths.CloudJournalDirectory,"auto-repair");
        public static async Task<Fixture> Create(string root,string name,string? corruption)
        {
            var game=Guid.NewGuid();var paths=new AppPaths(false,Path.Combine(root,name),deviceIdOverride:Guid.NewGuid());var db=new SqliteDatabase(paths);await db.InitializeAsync();var active=Path.Combine(paths.CloudGamesDirectory,game.ToString("N"),"ActiveSave");Directory.CreateDirectory(active);await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"L-safe");var set=new GameSaveSet{Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.Synced,HasValidLocalCopy=true,Sources=[new(){SaveSetId=CloudIdentity.SaveSetId(game),ActivePath=active,OriginalPath=active,JunctionRequired=false,Verified=true}]};var repo=new CloudStateRepository(db);await repo.UpsertSaveSetAsync(set);var exact=Path.Combine(root,name+"-exact");Directory.CreateDirectory(exact);await File.WriteAllTextAsync(Path.Combine(exact,"slot.sav"),"N-exact");var clock=new RepairTestClock();var codec=new SavePackageCodec();var op=Guid.NewGuid();var package=await codec.CreateAsync(exact,Path.Combine(paths.CloudPackageDirectory,op.ToString("N")+".gshpack"),game,set.Id,paths.CurrentDeviceId,null,op);await repo.UpsertPackageAsync(package);var commit=new RemoteCommit{CommitId=package.CommitId,ParentCommitId=null,PackageId=package.PackageId,PackageHash=package.PackageHash,ManifestHash=package.ManifestHash,GameId=game,SaveSetId=set.Id,DeviceId=paths.CurrentDeviceId,OperationId=op,FileCount=1,TotalBytes=package.Size,CreatedUtc=DateTimeOffset.UtcNow};var bytes=await File.ReadAllBytesAsync(package.LocalPath);var store=new RepairStore(commit,new(){GameId=game,SaveSetId=set.Id,CurrentCommitId=commit.CommitId,CurrentPackageId=commit.PackageId,OperationId=op,Sequence=1,UpdatedUtc=DateTimeOffset.UtcNow},bytes,corruption);ResilientCloudEngine New()=>new(repo,new(paths),new(),codec,store,paths,new AuditTrailService(paths,db),repairClock:clock);var fixture=new Fixture{Game=game,Paths=paths,Db=db,Active=active,Store=store,Engine=New(),Package=package,PackageBytes=bytes,Clock=clock};return fixture;
        }
        public ResilientCloudEngine NewEngine()=>new(new CloudStateRepository(Db),new(Paths),new(),new(),Store,Paths,new AuditTrailService(Paths,Db),repairClock:Clock);
        public async Task ClosePreparedSessionAsync(){var repo=new CloudStateRepository(Db);var set=(await repo.GetSaveSetAsync(Game,Paths.CurrentDeviceId))!;if(set.ActiveSessionId is Guid id){var session=await repo.GetSessionAsync(id);if(session is not null){session.EndedUtc=DateTimeOffset.UtcNow;session.State=CloudEngineState.Synced;await repo.UpsertSessionAsync(session);}set.ActiveSessionId=null;set.State=CloudEngineState.Synced;await repo.UpsertSaveSetAsync(set);}}
        public async Task<AutoRepairJournalStage> JobStageAsync(){var json=await File.ReadAllTextAsync(Assert.Single(Directory.EnumerateFiles(Jobs,"*.json")));return System.Text.Json.JsonSerializer.Deserialize<AutoRepairJournal>(json)!.Stage;}
        public CloudPackageRepairTarget Target(CloudPackageObservation o)=>new(Game,CloudIdentity.SaveSetId(Game),Package.PackageId,Package.CommitId,null,Package.PackageHash,Package.Size,o.FileId,o.ETag,o.Sha256);
    }

    private sealed class RepairStore: IImmutableCloudStore,ICloudPackageRepairStore
    {
        private readonly RemoteCommit commit;private readonly RemoteCloudState state;private string etag="E1";private string? fault;private bool failReadBackOnce;public byte[] Bytes;public int RepairAttemptCount;public int SuccessfulWriteCount;public int ReadBackCount;public int RepairWrites=>SuccessfulWriteCount;public bool OfflineBeforeWrite;public bool LoseResponseAfterWrite;public string ETag=>etag;
        public RepairStore(RemoteCommit commit,RemoteCloudState state,byte[] bytes,string? fault){this.commit=commit;this.state=state;Bytes=bytes.ToArray();this.fault=fault;Corrupt(fault);}
        private void Corrupt(string? mode){if(mode=="same-size")Bytes=Bytes.Select((b,i)=>i==Bytes.Length/2?(byte)(b^0x5A):b).ToArray();else if(mode=="size")Bytes=Bytes[..^1];else if(mode=="missing")Bytes=[];}
        public void ExternalReplace(byte[] bytes){Bytes=bytes.ToArray();etag="E"+(int.Parse(etag[1..])+1);fault=null;}
        public Task<CloudPackageObservation?> InspectPackageAsync(Guid gameId,string packageId,CancellationToken ct=default){ReadBackCount++;if(failReadBackOnce){failReadBackOnce=false;throw new IOException("response lost before read-back");}if(fault=="missing")return Task.FromResult<CloudPackageObservation?>(null);IReadOnlyDictionary<string,string> metadata=fault=="metadata"?new Dictionary<string,string>{{"gshPackage","wrong"}}:new Dictionary<string,string>{{"gshPackage",packageId},{"gshGame",commit.GameId.ToString("N")},{"gshSaveSet",commit.SaveSetId.ToString("N")},{"gshSha256",commit.PackageHash}};return Task.FromResult<CloudPackageObservation?>(new("file-N",etag,Bytes.LongLength,Convert.ToHexString(SHA256.HashData(Bytes)),metadata));}
        public async Task<CloudPackageRepairResult> RepairCorruptPackageAsync(CloudPackageRepairTarget target,SavePackageRecord replacement,CancellationToken ct=default){RepairAttemptCount++;if(OfflineBeforeWrite)throw new IOException("offline before repair write");var before=await InspectPackageAsync(target.GameId,target.PackageId,ct);if(before is null)return new(CloudPackageRepairStatus.Missing);var metadataOk=before.Metadata.GetValueOrDefault("gshPackage")==target.PackageId&&before.Metadata.GetValueOrDefault("gshGame")==target.GameId.ToString("N")&&before.Metadata.GetValueOrDefault("gshSaveSet")==target.SaveSetId.ToString("N");if(before.Sha256==target.ExpectedSha256&&before.Size==target.ExpectedSize&&metadataOk)return new(CloudPackageRepairStatus.AlreadyHealthy,before);if(before.ETag!=target.ObservedETag||before.Sha256!=target.ObservedCorruptSha256)return new(CloudPackageRepairStatus.StaleTarget,before);Bytes=await File.ReadAllBytesAsync(replacement.LocalPath,ct);etag="E"+(int.Parse(etag[1..])+1);fault=null;SuccessfulWriteCount++;if(LoseResponseAfterWrite){failReadBackOnce=true;throw new TimeoutException("write applied; response lost");}return new(CloudPackageRepairStatus.Repaired,await InspectPackageAsync(target.GameId,target.PackageId,ct));}
        public Task<RemoteCloudState?> ReadStateAsync(Guid gameId,CancellationToken ct=default)=>Task.FromResult<RemoteCloudState?>(state);public Task<IReadOnlyList<RemoteCommit>> ListCommitsAsync(Guid gameId,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<RemoteCommit>>([commit]);public Task PutPackageAsync(SavePackageRecord package,CancellationToken ct=default)=>Task.CompletedTask;
        public Task<Stream> OpenPackageAsync(Guid gameId,string packageId,CancellationToken ct=default){if(fault=="missing")throw new FileNotFoundException();if(fault=="metadata")throw new InvalidDataException("Metadatos remotos inconsistentes.");return Task.FromResult<Stream>(new MemoryStream(Bytes,false));}public Task PutCommitAsync(RemoteCommit value,CancellationToken ct=default)=>Task.CompletedTask;public Task WriteStateAsync(RemoteCloudState value,CancellationToken ct=default)=>Task.CompletedTask;public Task<SessionLease?> ReadLeaseAsync(Guid gameId,CancellationToken ct=default)=>Task.FromResult<SessionLease?>(null);public Task WriteLeaseAsync(SessionLease lease,CancellationToken ct=default)=>Task.CompletedTask;public Task<IReadOnlyList<string>> CollectGarbageAsync(Guid gameId,IReadOnlySet<string> ids,DateTimeOffset olderThan,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<string>>([]);
    }
}
