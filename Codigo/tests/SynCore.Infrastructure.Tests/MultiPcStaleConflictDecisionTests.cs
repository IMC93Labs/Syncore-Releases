using System.Collections;
using System.Reflection;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class MultiPcStaleConflictDecisionTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-stale-choice-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChoosingOldConflictCannotOverwriteUnreviewedProgressFromOtherPc(bool chooseRemote)
    {
        var f=await Create();var before=(await f.Store.ReadStateAsync(f.Game))!;var ids=(await f.Store.ListCommitsAsync(f.Game)).Select(value=>value.CommitId).Order().ToArray();
        var selected=chooseRemote?f.Remote.CommitId:f.Local.CommitId;
        var result=await f.Engine.ResolveConflictAsync(f.Conflict.ConflictId,selected);
        Assert.False(result.Success);Assert.Equal(CloudEngineState.Conflict,result.State);Assert.Equal(f.Successor.CommitId,(await f.Store.ReadStateAsync(f.Game))!.CurrentCommitId);
        Assert.Equal(before.Revision,(await f.Store.ReadStateAsync(f.Game))!.Revision);Assert.Equal(ids,(await f.Store.ListCommitsAsync(f.Game)).Select(value=>value.CommitId).Order().ToArray());
        Assert.Equal("local-A",await File.ReadAllTextAsync(f.ActiveSave));Assert.Null((await f.Repository.GetConflictAsync(f.Conflict.ConflictId))!.ResolvedUtc);
        Assert.Equal(f.Local.CommitId,(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!.CurrentCommitId);
        foreach(var package in f.Packages)
        {await using var stream=await f.Store.OpenPackageAsync(f.Game,package.PackageId);Assert.Equal(await File.ReadAllBytesAsync(package.LocalPath),await ReadAll(stream));}
    }

    [Fact]
    public async Task ReviewedPreparedBranchesCanStillResolveWhenPublishedHeadIsTheirSharedBase()
    {
        var f=await Create();var actual=(await f.Store.ReadStateAsync(f.Game))!;
        actual.CurrentCommitId=f.Base.CommitId;actual.CurrentPackageId=f.Base.PackageId;actual.PreviousCommitId=null;actual.PreviousPackageId=null;
        await f.Store.WriteStateAsync(actual);
        var result=await f.Engine.ResolveConflictAsync(f.Conflict.ConflictId,f.Local.CommitId);
        Assert.True(result.Success,result.Message);Assert.Equal(result.CommitId,(await f.Store.ReadStateAsync(f.Game))!.CurrentCommitId);Assert.Equal("local-A",await File.ReadAllTextAsync(f.ActiveSave));
    }

    [Fact]
    public async Task RepeatedDetectionKeepsOnePendingDecisionForTheSameBranches()
    {
        var f=await Create();
        await f.Repository.UpsertConflictAsync(new CloudConflict
        {
            GameId=f.Game,SaveSetId=f.Conflict.SaveSetId,BaseCommitId=f.Base.CommitId,
            LocalCommitId=f.Local.CommitId,RemoteCommitId=f.Remote.CommitId
        });
        Assert.Equal(f.Conflict.ConflictId,Assert.Single(await f.Repository.GetOpenConflictsAsync(f.Game)).ConflictId);
    }

    [Fact]
    public async Task ResolvingOneLegacyDuplicateClosesThatDecisionButKeepsOtherConflicts()
    {
        var f=await Create();
        var duplicateId=Guid.NewGuid();
        await using(var connection=new SqliteDatabase(f.Paths).CreateConnection())
        {
            await connection.OpenAsync();
            await using var command=connection.CreateCommand();
            command.CommandText="""
                INSERT INTO CloudConflicts(ConflictId,GameId,SaveSetId,BaseCommitId,CreatedUtc,ResolvedUtc,Json)
                SELECT $duplicate,GameId,SaveSetId,BaseCommitId,CreatedUtc,NULL,json_set(Json,'$.ConflictId',$duplicate)
                FROM CloudConflicts WHERE ConflictId=$original
                """;
            command.Parameters.AddWithValue("$duplicate",duplicateId.ToString());
            command.Parameters.AddWithValue("$original",f.Conflict.ConflictId.ToString());
            Assert.Equal(1,await command.ExecuteNonQueryAsync());
        }

        var state=(await f.Store.ReadStateAsync(f.Game))!;
        state.CurrentCommitId=f.Remote.CommitId;
        state.CurrentPackageId=f.Remote.PackageId;
        await f.Store.WriteStateAsync(state);
        var result=await f.Engine.ResolveConflictAsync(f.Conflict.ConflictId,f.Remote.CommitId);

        Assert.True(result.Success,result.Message);
        Assert.Empty(await f.Repository.GetOpenConflictsAsync(f.Game));
        Assert.Equal("remote-B",await File.ReadAllTextAsync(f.ActiveSave));
        Assert.Equal(f.Local.CommitId,(await f.Repository.GetConflictAsync(f.Conflict.ConflictId))!.DiscardedCommitId);
        Assert.NotNull(await f.Repository.GetConflictAsync(duplicateId));

        var different=new CloudConflict
        {
            GameId=f.Game,SaveSetId=f.Conflict.SaveSetId,BaseCommitId=f.Base.CommitId,
            LocalCommitId=f.Local.CommitId,RemoteCommitId=f.Successor.CommitId
        };
        await f.Repository.UpsertConflictAsync(different);
        Assert.Equal(different.ConflictId,Assert.Single(await f.Repository.GetOpenConflictsAsync(f.Game)).ConflictId);
    }

    [Fact]
    public async Task SyntheticEqualBranchesCannotRollBackNewerDifferentRemoteProgress()
    {
        var f=await Create(true);var before=(await f.Store.ListCommitsAsync(f.Game)).Select(value=>value.CommitId).Order().ToArray();
        var result=await f.Engine.AutoResolveSyntheticConflictAsync(f.Conflict.ConflictId);
        Assert.False(result.Success);Assert.Equal(CloudEngineState.Conflict,result.State);
        Assert.Equal(f.Successor.CommitId,(await f.Store.ReadStateAsync(f.Game))!.CurrentCommitId);
        Assert.Equal(before,(await f.Store.ListCommitsAsync(f.Game)).Select(value=>value.CommitId).Order().ToArray());
        Assert.Equal("local-A",await File.ReadAllTextAsync(f.ActiveSave));Assert.Null((await f.Repository.GetConflictAsync(f.Conflict.ConflictId))!.ResolvedUtc);
    }

    [Fact]
    public async Task RestoreRequiresReviewWhenAnotherPcAdvancedBeyondTheLocalHead()
    {
        var f=await Create();var package=f.Packages.Single(value=>value.PackageId==f.Local.PackageId);
        var history=new ProtectedSaveHistoryStore(Path.Combine(f.Paths.Root,"ProtectedSaveHistory"),new SavePackageCodec());
        var version=await history.PreservePackageAsync(package.LocalPath,f.Game,CloudIdentity.SaveSetId(f.Game),"PC-A","version");
        var result=await f.Engine.RestoreProtectedVersionAsync(f.Game,version.Id);
        Assert.False(result.Success);Assert.Equal(f.Successor.CommitId,(await f.Store.ReadStateAsync(f.Game))!.CurrentCommitId);
        Assert.Equal("local-A",await File.ReadAllTextAsync(f.ActiveSave));
    }

    private async Task<Fixture> Create(bool equalBranches=false)
    {
        var paths=new AppPaths(false,root,deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var repository=new CloudStateRepository(db);
        var game=Guid.NewGuid();var set=CloudIdentity.SaveSetId(game);var active=Directory.CreateDirectory(Path.Combine(root,"active")).FullName;var activeSave=Path.Combine(active,"slot.sav");await File.WriteAllTextAsync(activeSave,"local-A");
        var api=new FakeGoogleDriveApi();var codec=new SavePackageCodec();var store=new GoogleDriveImmutableCloudStore(api,null!,codec,paths);var field=typeof(GoogleDriveImmutableCloudStore).GetField("cache",BindingFlags.NonPublic|BindingFlags.Instance)!;
        ((IDictionary)field.GetValue(store)!)[game]=Activator.CreateInstance(field.FieldType.GetGenericArguments()[1],new object[]{"data","state","commits","recovery","saves"})!;
        var packages=new List<SavePackageRecord>();
        async Task<RemoteCommit> Publish(string name,string bytes,string? parent)
        {
            var source=Directory.CreateDirectory(Path.Combine(root,name)).FullName;await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),bytes);
            var package=await codec.CreateAsync(source,Path.Combine(root,name+".gshpack"),game,set,paths.CurrentDeviceId,parent,Guid.NewGuid());packages.Add(package);await repository.UpsertPackageAsync(package);
            var commit=new RemoteCommit{GameId=game,SaveSetId=set,DeviceId=paths.CurrentDeviceId,CommitId=package.CommitId,ParentCommitId=parent,PackageId=package.PackageId,PackageHash=package.PackageHash,ManifestHash=package.ManifestHash,OperationId=package.OperationId};
            await store.PutPackageAsync(package);await store.PutCommitAsync(commit);await repository.UpsertCommitAsync(commit);return commit;
        }
        var baseline=await Publish("base","base",null);var local=await Publish("local","local-A",baseline.CommitId);var remote=await Publish("remote",equalBranches?"local-A":"remote-B",baseline.CommitId);var successor=await Publish("successor","remote-C",remote.CommitId);
        await store.WriteStateAsync(new(){GameId=game,SaveSetId=set,CurrentCommitId=successor.CommitId,CurrentPackageId=successor.PackageId,PreviousCommitId=remote.CommitId,PreviousPackageId=remote.PackageId,Sequence=3});
        await repository.UpsertSaveSetAsync(new(){Id=set,GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.Conflict,BaseCommitId=baseline.CommitId,CurrentCommitId=local.CommitId,CurrentPackageId=local.PackageId,HasValidLocalCopy=true,Sources=[new(){SaveSetId=set,ActivePath=active,OriginalPath=active,Verified=true}]});
        var conflict=new CloudConflict{GameId=game,SaveSetId=set,BaseCommitId=baseline.CommitId,LocalCommitId=local.CommitId,RemoteCommitId=remote.CommitId};await repository.UpsertConflictAsync(conflict);
        var engine=new ResilientCloudEngine(repository,new(paths),new(),codec,store,paths,new AuditTrailService(paths,db));
        return new(game,paths,repository,store,engine,conflict,baseline,local,remote,successor,packages,activeSave);
    }
    private static async Task<byte[]> ReadAll(Stream stream){using var output=new MemoryStream();await stream.CopyToAsync(output);return output.ToArray();}
    private sealed record Fixture(Guid Game,AppPaths Paths,CloudStateRepository Repository,GoogleDriveImmutableCloudStore Store,ResilientCloudEngine Engine,CloudConflict Conflict,RemoteCommit Base,RemoteCommit Local,RemoteCommit Remote,RemoteCommit Successor,List<SavePackageRecord> Packages,string ActiveSave);
}
