using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class DurableQueueReplicaRecoveryTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-queue-replicas-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task MissingOrCorruptDurablePackageRecoversExactRemoteReplica(bool corrupt)
    {
        var f=await Fixture.Create(root);var operation=await f.Seal("B");var package=(await f.Repository.GetPackageAsync(operation.PackageId!))!;
        await f.Publish(package);var hash=package.PackageHash;
        if(corrupt)await File.WriteAllTextAsync(package.LocalPath,"interrupted durable package");else File.Delete(package.LocalPath);
        var result=await f.Engine().ProcessRemoteQueueAsync();
        Assert.Contains(result,value=>value.Success);Assert.Equal(CloudOperationStage.Completed,(await f.Repository.GetOperationAsync(operation.OperationId))!.Stage);
        Assert.Equal(hash,(await f.Codec.ValidateAsync(package.LocalPath,f.Game,f.Set)).PackageHash);Assert.Equal("B",await File.ReadAllTextAsync(f.Save));
        Assert.Equal(package.CommitId,(await f.Store.ReadStateAsync(f.Game))!.CurrentCommitId);
        if(corrupt)Assert.Equal("interrupted durable package",await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(f.Paths.CloudPackageDirectory,"*.rejected-*"))));
    }

    [Fact]
    public async Task ExactProtectedHistoryRestoresDurableBytesOfflineAndQueueResumesWhenOnline()
    {
        var f=await Fixture.Create(root);var operation=await f.Seal("B");var package=(await f.Repository.GetPackageAsync(operation.PackageId!))!;
        await new ProtectedSaveHistoryStore(Path.Combine(f.Paths.Root,"ProtectedSaveHistory"),f.Codec).PreservePackageAsync(package.LocalPath,f.Game,f.Set,"PC-A","replica");
        File.Delete(package.LocalPath);f.Network.Offline=true;
        await f.Engine().ProcessRemoteQueueAsync();
        Assert.Equal(package.PackageHash,(await f.Codec.ValidateAsync(package.LocalPath,f.Game,f.Set)).PackageHash);
        Assert.Equal(CloudOperationStage.Interrupted,(await f.Repository.GetOperationAsync(operation.OperationId))!.Stage);Assert.Equal("B",await File.ReadAllTextAsync(f.Save));
        f.Network.Offline=false;f.Clock.Advance(TimeSpan.FromMinutes(121));
        await f.Engine().ProcessRemoteQueueAsync();Assert.Equal(CloudOperationStage.Completed,(await f.Repository.GetOperationAsync(operation.OperationId))!.Stage);
        Assert.Equal(package.CommitId,(await f.Store.ReadStateAsync(f.Game))!.CurrentCommitId);
    }

    [Fact]
    public async Task AlternateVerifiedPackageLocationRestoresCanonicalDurableFileWithoutNetwork()
    {
        var f=await Fixture.Create(root);var operation=await f.Seal("B");var package=(await f.Repository.GetPackageAsync(operation.PackageId!))!;var original=package.LocalPath;
        package.LocalPath=Path.Combine(f.Paths.Root,"alternate.gshpack");File.Copy(original,package.LocalPath);await f.Repository.UpsertPackageAsync(package);File.Delete(original);f.Network.Offline=true;
        await f.Engine().ProcessRemoteQueueAsync();
        Assert.Equal(package.PackageHash,(await f.Codec.ValidateAsync(original,f.Game,f.Set)).PackageHash);
        Assert.Equal(CloudOperationStage.Interrupted,(await f.Repository.GetOperationAsync(operation.OperationId))!.Stage);
        Assert.Equal(package.PackageHash,(await f.Codec.ValidateAsync(package.LocalPath,f.Game,f.Set)).PackageHash);Assert.Equal("B",await File.ReadAllTextAsync(f.Save));
    }

    [Fact]
    public async Task VerifiedDurableManifestRepairsStalePackageDatabaseMetadata()
    {
        var f=await Fixture.Create(root);var operation=await f.Seal("B");var package=(await f.Repository.GetPackageAsync(operation.PackageId!))!;
        var exact=await f.Codec.ValidateAsync(package.LocalPath,f.Game,f.Set);package.PackageHash=new('A',64);package.ManifestHash=new('B',64);package.CommitId="stale-record";package.Verified=false;await f.Repository.UpsertPackageAsync(package);
        await f.Engine().ProcessRemoteQueueAsync();
        var repaired=(await f.Repository.GetPackageAsync(operation.PackageId!))!;
        Assert.Equal(exact.PackageHash,repaired.PackageHash);Assert.Equal(exact.Manifest.ManifestHash,repaired.ManifestHash);Assert.Equal(exact.Manifest.CommitId,repaired.CommitId);Assert.True(repaired.Verified);
        Assert.Equal(CloudOperationStage.Completed,(await f.Repository.GetOperationAsync(operation.OperationId))!.Stage);Assert.Equal("B",await File.ReadAllTextAsync(f.Save));
    }

    [Fact]
    public async Task ShutdownAfterPackageBeforeDatabaseRegistrationResumesTheOriginalImmutableBytes()
    {
        var f=await Fixture.Create(root);Assert.True((await f.Engine().PrepareForPlayLocalAsync(f.Game)).Success);await File.WriteAllTextAsync(f.Save,"B");
        var session=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;
        Assert.False((await f.Engine(new ThrowAt(CloudFaultPoint.AfterPackage)).CompleteSessionAsync(f.Game,session)).Success);
        var operation=Assert.Single(await f.Repository.GetIncompleteOperationsAsync(),value=>value.PackageId is not null);Assert.Null(await f.Repository.GetPackageAsync(operation.PackageId!));
        var path=Path.Combine(f.Paths.CloudPackageDirectory,operation.OperationId.ToString("N")+".gshpack");var hash=Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path)));
        await f.Engine().RecoverAsync();
        Assert.Equal(CloudOperationStage.Completed,(await f.Repository.GetOperationAsync(operation.OperationId))!.Stage);Assert.Equal(hash,(await f.Repository.GetPackageAsync(operation.PackageId!))!.PackageHash);
        Assert.Equal(hash,Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(path))));Assert.Equal("B",await File.ReadAllTextAsync(f.Save));
    }

    [Fact]
    public async Task MissingUnregisteredBytesNeverRebuildFromAMutableOrUnprovenSave()
    {
        var f=await Fixture.Create(root);var before=(await f.Store.ReadStateAsync(f.Game))!.CurrentCommitId;
        Assert.True((await f.Engine().PrepareForPlayLocalAsync(f.Game)).Success);await File.WriteAllTextAsync(f.Save,"B");var session=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!.ActiveSessionId!.Value;
        await f.Engine(new ThrowAt(CloudFaultPoint.AfterPackage)).CompleteSessionAsync(f.Game,session);
        var operation=Assert.Single(await f.Repository.GetIncompleteOperationsAsync(),value=>value.PackageId is not null);File.Delete(Path.Combine(f.Paths.CloudPackageDirectory,operation.OperationId.ToString("N")+".gshpack"));await File.WriteAllTextAsync(f.Save,"C-new-local-progress");
        await f.Engine().RecoverAsync();
        Assert.Equal(CloudOperationStage.Blocked,(await f.Repository.GetOperationAsync(operation.OperationId))!.Stage);Assert.Equal(before,(await f.Store.ReadStateAsync(f.Game))!.CurrentCommitId);
        Assert.Equal("C-new-local-progress",await File.ReadAllTextAsync(f.Save));
    }

    [Fact]
    public async Task RemoteReplicaWithDifferentImmutableIdentityIsNeverSubstitutedOrPublished()
    {
        var f=await Fixture.Create(root);var initial=(await f.Store.ReadStateAsync(f.Game))!.CurrentCommitId;var operation=await f.Seal("B");var package=(await f.Repository.GetPackageAsync(operation.PackageId!))!;
        await f.Store.PutPackageAsync(package);await f.Store.PutCommitAsync(await f.Commit(package));
        var foreign=await f.Package("unrelated",initial,Guid.NewGuid());var remotePath=Path.Combine(f.Paths.Root,"remote","Games",f.Game.ToString("N"),"Packages",package.PackageId+".gshpack");File.Copy(foreign.LocalPath,remotePath,true);File.Delete(package.LocalPath);
        await f.Engine().ProcessRemoteQueueAsync();
        Assert.NotEqual(CloudOperationStage.Completed,(await f.Repository.GetOperationAsync(operation.OperationId))!.Stage);Assert.Equal(initial,(await f.Store.ReadStateAsync(f.Game))!.CurrentCommitId);
        Assert.False(File.Exists(package.LocalPath));Assert.Equal("B",await File.ReadAllTextAsync(f.Save));Assert.Equal(foreign.PackageHash,(await f.Codec.ValidateAsync(remotePath,f.Game,f.Set)).PackageHash);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task AnotherPcSuccessorReconcilesConsumedGenerationWithoutFalseConflict(bool furtherLocalGeneration)
    {
        var f=await Fixture.Create(root);var first=await f.Seal("B");var b=(await f.Repository.GetPackageAsync(first.PackageId!))!;
        await f.Publish(b);var c=await f.Package("C-from-other-PC",b.CommitId,Guid.NewGuid());await f.Publish(c);
        CloudSyncOperation? next=null;if(furtherLocalGeneration)next=await f.Seal("D-local-pending");
        var remoteBytes=await File.ReadAllBytesAsync(Path.Combine(f.Paths.Root,"remote","Games",f.Game.ToString("N"),"State","current.json"));
        await f.Engine().ProcessRemoteQueueAsync();
        Assert.Equal(CloudOperationStage.Completed,(await f.Repository.GetOperationAsync(first.OperationId))!.Stage);Assert.Empty(await f.Repository.GetOpenConflictsAsync(f.Game));
        Assert.Equal(remoteBytes,await File.ReadAllBytesAsync(Path.Combine(f.Paths.Root,"remote","Games",f.Game.ToString("N"),"State","current.json")));
        Assert.Equal(furtherLocalGeneration?"D-local-pending":"B",await File.ReadAllTextAsync(f.Save));
        if(furtherLocalGeneration)
        {
            Assert.Equal(first.OperationId,next!.PredecessorOperationId);await f.Engine().ProcessRemoteQueueAsync();
            Assert.Equal(CloudOperationStage.Blocked,(await f.Repository.GetOperationAsync(next.OperationId))!.Stage);Assert.Single(await f.Repository.GetOpenConflictsAsync(f.Game));
            Assert.Equal(c.CommitId,(await f.Store.ReadStateAsync(f.Game))!.CurrentCommitId);Assert.Equal("D-local-pending",await File.ReadAllTextAsync(f.Save));
        }
        else
        {
            var play=await f.Engine().PrepareForPlayAsync(f.Game);Assert.True(play.Success,play.Message);Assert.Equal("C-from-other-PC",await File.ReadAllTextAsync(f.Save));
        }
    }

    [Fact]
    public async Task MissingLocalPackageRecoversItsAncestorReplicaWithoutDownloadingAnotherPcsProgressAsItsOwn()
    {
        var f=await Fixture.Create(root);var operation=await f.Seal("B");var b=(await f.Repository.GetPackageAsync(operation.PackageId!))!;await f.Publish(b);
        var c=await f.Package("C-from-other-PC",b.CommitId,Guid.NewGuid());await f.Publish(c);File.Delete(b.LocalPath);
        await f.Engine().ProcessRemoteQueueAsync();
        Assert.Equal(CloudOperationStage.Completed,(await f.Repository.GetOperationAsync(operation.OperationId))!.Stage);Assert.Empty(await f.Repository.GetOpenConflictsAsync(f.Game));
        Assert.Equal(b.PackageHash,(await f.Codec.ValidateAsync(b.LocalPath,f.Game,f.Set)).PackageHash);Assert.Equal(c.CommitId,(await f.Store.ReadStateAsync(f.Game))!.CurrentCommitId);Assert.Equal("B",await File.ReadAllTextAsync(f.Save));
    }

    [Fact]
    public async Task LostPublicationResponseFollowedByAnotherPcAdvanceNeverFreezesQueueOnCasFailure()
    {
        var f=await Fixture.Create(root);var operation=await f.Seal("B");var b=(await f.Repository.GetPackageAsync(operation.PackageId!))!;
        var c=await f.Package("C-from-other-PC",b.CommitId,Guid.NewGuid());
        f.Network.BeforeStateWrite=async _=>
        {
            await f.Publish(b);await f.Publish(c);
            throw new GoogleDriveApiException(SaveSyncErrorCode.GenerationMismatch,"response lost after another PC advanced",System.Net.HttpStatusCode.PreconditionFailed);
        };
        await f.Engine().ProcessRemoteQueueAsync();Assert.Empty(await f.Repository.GetOpenConflictsAsync(f.Game));
        Assert.Equal(CloudOperationStage.Interrupted,(await f.Repository.GetOperationAsync(operation.OperationId))!.Stage);
        Assert.Equal(c.CommitId,(await f.Store.ReadStateAsync(f.Game))!.CurrentCommitId);
        f.Network.BeforeStateWrite=null;await f.Engine().ProcessRemoteQueueAsync();
        Assert.Equal(CloudOperationStage.Completed,(await f.Repository.GetOperationAsync(operation.OperationId))!.Stage);Assert.Empty(await f.Repository.GetOpenConflictsAsync(f.Game));
        Assert.Equal(c.CommitId,(await f.Store.ReadStateAsync(f.Game))!.CurrentCommitId);Assert.Equal("B",await File.ReadAllTextAsync(f.Save));
    }

    private sealed class ThrowAt(CloudFaultPoint target):ICloudFaultInjector
    {public Task HitAsync(CloudFaultPoint point,Guid operationId,CancellationToken ct=default)=>point==target?Task.FromException(new IOException("shutdown at "+point)):Task.CompletedTask;}
    public class NetworkProxy:DispatchProxy
    {
        public IImmutableCloudStore Inner=null!;public bool Offline;public Func<RemoteCloudState,Task>? BeforeStateWrite;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(Offline)throw new HttpRequestException("network disconnected");
            if(method!.Name==nameof(IImmutableCloudStore.WriteStateAsync)&&BeforeStateWrite is not null)return BeforeStateWrite((RemoteCloudState)args![0]!);
            try{return method!.Invoke(Inner,args);}catch(TargetInvocationException error)when(error.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();throw;}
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
