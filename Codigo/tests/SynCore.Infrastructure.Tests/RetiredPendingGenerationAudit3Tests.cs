using System.Collections;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class RetiredPendingGenerationAudit3Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-retired-pending-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact]
    public async Task PendingGenerationReturningAfterRetirementStaysProtectedButCannotReuseRetiredId()
    {
        var now=DateTimeOffset.UtcNow;var game=Guid.NewGuid();var set=CloudIdentity.SaveSetId(game);
        var paths=new AppPaths(false,root,deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var database=new SqliteDatabase(paths);await database.InitializeAsync();
        var repository=new CloudStateRepository(database);var codec=new SavePackageCodec();var credentials=new MemoryCredentialStore();
        await credentials.SaveCredentialAsync(new(){ClientId="synthetic",RefreshToken="synthetic",AccountId="synthetic",RootFolderId="synthetic"});
        var api=DispatchProxy.Create<IGoogleDriveApi,RetiredApi>();var proxy=(RetiredApi)(object)api;
        var store=new GoogleDriveImmutableCloudStore(api,credentials,codec,paths,retentionClock:()=>now);
        var cache=typeof(GoogleDriveImmutableCloudStore).GetField("cache",BindingFlags.NonPublic|BindingFlags.Instance)!;
        ((IDictionary)cache.GetValue(store)!)[game]=Activator.CreateInstance(cache.FieldType.GetGenericArguments()[1],new object[]{"data","state","commits","recovery","saves"})!;
        var active=Directory.CreateDirectory(Path.Combine(paths.CloudGamesDirectory,game.ToString("N"),"ActiveSave")).FullName;var save=Path.Combine(active,"slot.sav");await File.WriteAllTextAsync(save,"A");
        var baseline=await codec.CreateAsync(active,Path.Combine(paths.CloudPackageDirectory,"baseline.gshpack"),game,set,paths.CurrentDeviceId,null,Guid.NewGuid());
        await repository.UpsertPackageAsync(baseline);await repository.UpsertCommitAsync(Commit(baseline));await store.PutPackageAsync(baseline);await store.PutCommitAsync(Commit(baseline));
        var state=new RemoteCloudState{GameId=game,SaveSetId=set,CurrentCommitId=baseline.CommitId,CurrentPackageId=baseline.PackageId,Sequence=1,HistoryAuditState=HistoryAuditStage.Pending,HistoryAuditTarget=baseline.CommitId};
        var stateFile=Path.Combine(root,"remote-state.json");await File.WriteAllTextAsync(stateFile,JsonSerializer.Serialize(state));
        await proxy.Inner.UploadAsync(new(Guid.NewGuid(),"state","state.json",stateFile,"application/json",new Dictionary<string,string>{{"gshType","cloud-state"},{"gshGame",game.ToString("N")},{"gshSaveSet",set.ToString("N")},{"gshSchema","12"}}));
        await repository.UpsertSaveSetAsync(new(){Id=set,GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.Synced,CurrentCommitId=baseline.CommitId,BaseCommitId=baseline.CommitId,CurrentPackageId=baseline.PackageId,HasValidLocalCopy=true,RemoteProtocolVersion=RemoteProtocolVersion.ResilientPackageV2,LegacyMigrationState=LegacyMigrationState.ResilientActive,ResilientActivationVerified=true,Sources=[new(){SaveSetId=set,ActivePath=active,OriginalPath=@"%APPDATA%\SYNCORE-RetiredPending-Synthetic",Verified=true}]});
        ResilientCloudEngine Engine()=>new(repository,new(paths),new(),codec,store,paths,new AuditTrailService(paths,database));
        Assert.True((await Engine().PrepareForPlayLocalAsync(game)).Success);await File.WriteAllTextAsync(save,"B-pending-on-PC-A");
        var session=(await repository.GetSaveSetAsync(game,paths.CurrentDeviceId))!.ActiveSessionId!.Value;
        Assert.True((await Engine().SealSessionForBackgroundAsync(game,session)).Success);
        var operation=Assert.Single(await repository.GetIncompleteOperationsAsync());var pending=(await repository.GetPackageAsync(operation.PackageId!))!;
        await store.PutPackageAsync(pending); // PC A uploaded immutable bytes but stopped before its commit.
        var audit=new DeferredHistoryAuditService(store,repository,Path.Combine(paths.CloudJournalDirectory,"history"));
        var gc=new RetentionGcService(store,audit,Path.Combine(paths.CloudJournalDirectory,"gc"),()=>now);
        now=now.AddDays(32);Assert.Equal(0,(await gc.RunAsync(game)).Deleted);
        Assert.Contains(await store.ListArchivedPackagesAsync(game),value=>value.PackageId==pending.PackageId);
        now=now.AddDays(32);Assert.Equal(1,(await gc.RunAsync(game)).Deleted);
        Assert.Contains(pending.PackageId,(await store.ReadStateAsync(game))!.GcRetiredPackageIds);
        Assert.Equal(pending.PackageHash,(await codec.ValidateAsync(pending.LocalPath,game,set)).PackageHash);

        await Engine().ProcessRemoteQueueAsync();
        Assert.NotEqual(CloudOperationStage.Completed,(await repository.GetOperationAsync(operation.OperationId))!.Stage);
        Assert.Equal(baseline.CommitId,(await store.ReadStateAsync(game))!.CurrentCommitId);
        Assert.Contains(pending.PackageId,(await store.ReadStateAsync(game))!.GcRetiredPackageIds);
        Assert.DoesNotContain(await store.ListCommitsAsync(game),value=>value.CommitId==pending.CommitId);
        await Assert.ThrowsAsync<FileNotFoundException>(()=>store.OpenPackageAsync(game,pending.PackageId));
        Assert.Equal("B-pending-on-PC-A",await File.ReadAllTextAsync(save));
        Assert.Equal(pending.PackageHash,(await codec.ValidateAsync(pending.LocalPath,game,set)).PackageHash);
    }

    private static RemoteCommit Commit(SavePackageRecord package)=>new(){CommitId=package.CommitId,PackageId=package.PackageId,PackageHash=package.PackageHash,ManifestHash=package.ManifestHash,GameId=package.GameId,SaveSetId=package.SaveSetId,DeviceId=package.DeviceId,OperationId=package.OperationId,CreatedUtc=package.CreatedUtc};

    public class RetiredApi:MultiPcHistoryAliasRecoveryTests.StrongAliasApi,IGoogleDriveConditionalDeleteApi
    {
        public async Task DeleteConditionalAsync(string id,string etag,CancellationToken ct)
        {
            Assert.Equal(etag,(await Inner.GetAsync(id,ct))!.ETag);await Inner.DeleteAsync(id,ct);
        }
    }
}
