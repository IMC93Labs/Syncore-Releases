using System.Collections;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class Audit4DecisionConcurrencyTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-decisions-audit4-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory]
    [InlineData("resolve",false)]
    [InlineData("resolve",true)]
    [InlineData("synthetic",false)]
    [InlineData("synthetic",true)]
    [InlineData("restore",false)]
    [InlineData("restore",true)]
    public async Task DecisionCannotTouchASessionStartedAfterItsInitialRead(string action,bool onlySessionId)
    {
        var f=await Create(action=="synthetic");
        if(action=="restore")await MakeRestorable(f);
        var before=(await f.Store.ReadStateAsync(f.Game))!;
        var commits=(await f.Store.ListCommitsAsync(f.Game)).Select(x=>x.CommitId).Order().ToArray();
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine=Intercept(f,entered,release);
        var task=Run(engine,action,f);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var id=Guid.NewGuid();
        try
        {
            var set=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;
            set.ActiveSessionId=id;if(!onlySessionId)set.State=CloudEngineState.Playing;
            await f.Repository.UpsertSaveSetAsync(set);
            await File.WriteAllTextAsync(f.ActiveSave,"new live progress");
        }
        finally{release.TrySetResult();}
        var result=await task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(result.Success);Assert.Equal("new live progress",await File.ReadAllTextAsync(f.ActiveSave));
        var after=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;
        Assert.Equal(id,after.ActiveSessionId);
        if(!onlySessionId)Assert.Equal(CloudEngineState.Playing,after.State);
        Assert.Equal(before.Revision,(await f.Store.ReadStateAsync(f.Game))!.Revision);
        Assert.Equal(commits,(await f.Store.ListCommitsAsync(f.Game)).Select(x=>x.CommitId).Order().ToArray());
    }

    [Fact]
    public async Task AnAlreadyResolvedConflictCannotBeResolvedAgainFromAnOlderSnapshot()
    {
        var f=await Create();var before=(await f.Store.ReadStateAsync(f.Game))!;
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task=Intercept(f,entered,release).ResolveConflictAsync(f.Conflict.ConflictId,f.Local.CommitId);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try{var conflict=(await f.Repository.GetConflictAsync(f.Conflict.ConflictId))!;conflict.ResolvedUtc=DateTimeOffset.UtcNow;await f.Repository.UpsertConflictAsync(conflict);}
        finally{release.TrySetResult();}
        Assert.False((await task.WaitAsync(TimeSpan.FromSeconds(10))).Success);
        Assert.Equal(before.Revision,(await f.Store.ReadStateAsync(f.Game))!.Revision);
    }

    [Fact]
    public async Task AChangedDiscardedBranchCannotBeRestoredFromAnOlderSnapshot()
    {
        var f=await Create();await MakeRestorable(f);var before=(await f.Store.ReadStateAsync(f.Game))!;
        var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var task=Intercept(f,entered,release).RestoreConflictRecoveryAsync(f.Conflict.ConflictId);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try{var conflict=(await f.Repository.GetConflictAsync(f.Conflict.ConflictId))!;conflict.DiscardedCommitId=f.Base.CommitId;await f.Repository.UpsertConflictAsync(conflict);}
        finally{release.TrySetResult();}
        Assert.False((await task.WaitAsync(TimeSpan.FromSeconds(10))).Success);
        Assert.Equal(before.Revision,(await f.Store.ReadStateAsync(f.Game))!.Revision);
        Assert.Equal("local-A",await File.ReadAllTextAsync(f.ActiveSave));
    }

    [Theory]
    [InlineData("resolve",false)]
    [InlineData("synthetic",false)]
    [InlineData("restore",false)]
    [InlineData("resolve",true)]
    [InlineData("synthetic",true)]
    [InlineData("restore",true)]
    public async Task ReviewedDecisionStillCompletesWithoutANewerSession(string action,bool closedSession)
    {
        var f=await Create(action=="synthetic");if(action=="restore")await MakeRestorable(f);
        if(closedSession)
        {
            var session=new CloudSessionJournal{SessionId=Guid.NewGuid(),GameId=f.Game,SaveSetId=CloudIdentity.SaveSetId(f.Game),DeviceId=f.Paths.CurrentDeviceId,State=CloudEngineState.Conflict,EndedUtc=DateTimeOffset.UtcNow};
            await new DurableCloudJournalStore(f.Paths).WriteSessionAsync(session);await f.Repository.UpsertSessionAsync(session);
            var set=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;set.ActiveSessionId=session.SessionId;await f.Repository.UpsertSaveSetAsync(set);
        }
        var result=await Run(f.Engine,action,f);Assert.True(result.Success,result.Message);
        Assert.Equal(result.CommitId,(await f.Store.ReadStateAsync(f.Game))!.CurrentCommitId);
        Assert.Equal(action=="resolve"?"remote-B":"local-A",await File.ReadAllTextAsync(f.ActiveSave));
        Assert.Null((await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!.ActiveSessionId);
    }

    [Theory]
    [InlineData("package-absolute")]
    [InlineData("package-traversal")]
    [InlineData("package-mismatch")]
    [InlineData("commit-traversal")]
    public async Task RemoteIdentifiersCannotEscapeManagedPathsOrMismatchTheManifest(string change)
    {
        var f=await Create();var set=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;set.State=CloudEngineState.Synced;
        var commit=JsonSerializer.Deserialize<RemoteCommit>(JsonSerializer.Serialize(f.Remote))!;
        var outside=Directory.CreateDirectory(Path.Combine(root,"outside")).FullName;var sentinel=Path.Combine(outside,"keep.gshpack");await File.WriteAllTextAsync(sentinel,"unrelated file");
        switch(change)
        {
            case "package-absolute":commit.PackageId=Path.Combine(outside,"keep");break;
            case "package-traversal":commit.PackageId="../../../../outside/keep";break;
            case "package-mismatch":commit.PackageId=Guid.NewGuid().ToString("N");break;
            default:commit.ContentCommitId=commit.CommitId;commit.CommitId="../../../outside/apply";break;
        }
        var remote=DispatchProxy.Create<IImmutableCloudStore,PackageAliasStore>();var alias=(PackageAliasStore)(object)remote;alias.Inner=f.Store;alias.PackageId=f.Remote.PackageId;
        var engine=new ResilientCloudEngine(f.Repository,new(f.Paths),new(),new(),remote,f.Paths,new AuditTrailService(f.Paths,new SqliteDatabase(f.Paths)));
        var method=typeof(ResilientCloudEngine).GetMethod("ApplyRemoteAsync",BindingFlags.NonPublic|BindingFlags.Instance)!;
        await Assert.ThrowsAsync<InvalidDataException>(()=>(Task)method.Invoke(engine,[set,commit,CancellationToken.None,null])!);
        Assert.Equal("unrelated file",await File.ReadAllTextAsync(sentinel));Assert.Equal("local-A",await File.ReadAllTextAsync(f.ActiveSave));
        Assert.Equal([sentinel],Directory.GetFiles(outside,"*",SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ManualExtractionRejectsAnAbsoluteRemotePackageIdentifier()
    {
        var f=await Create();var set=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;
        var outside=Path.Combine(root,"unexpected-package");var remote=DispatchProxy.Create<IImmutableCloudStore,PackageAliasStore>();var alias=(PackageAliasStore)(object)remote;alias.Inner=f.Store;alias.PackageId=f.Remote.PackageId;
        var engine=new ResilientCloudEngine(f.Repository,new(f.Paths),new(),new(),remote,f.Paths,new AuditTrailService(f.Paths,new SqliteDatabase(f.Paths)));
        var method=typeof(ResilientCloudEngine).GetMethod("ExtractRemotePackageAsync",BindingFlags.NonPublic|BindingFlags.Instance)!;
        await Assert.ThrowsAsync<InvalidDataException>(()=>(Task)method.Invoke(engine,[set,outside,Path.Combine(root,"manual-staging"),CancellationToken.None])!);
        Assert.False(File.Exists(outside+".gshpack"));
    }

    [Fact]
    public async Task AClosedSqliteSessionWithAnotherIdentityCannotClearTheActiveReference()
    {
        var f=await Create();var id=Guid.NewGuid();
        var session=new CloudSessionJournal{SessionId=id,GameId=f.Game,SaveSetId=CloudIdentity.SaveSetId(f.Game),DeviceId=f.Paths.CurrentDeviceId,State=CloudEngineState.Conflict,EndedUtc=DateTimeOffset.UtcNow};
        await f.Repository.UpsertSessionAsync(session);session.SessionId=Guid.NewGuid();
        await using(var connection=new SqliteDatabase(f.Paths).CreateConnection())
        {
            await connection.OpenAsync();await using var command=connection.CreateCommand();command.CommandText="UPDATE CloudSessionJournals SET Json=$json WHERE SessionId=$id";
            command.Parameters.AddWithValue("$json",JsonSerializer.Serialize(session));command.Parameters.AddWithValue("$id",id.ToString());Assert.Equal(1,await command.ExecuteNonQueryAsync());
        }
        var set=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;set.ActiveSessionId=id;await f.Repository.UpsertSaveSetAsync(set);
        var before=(await f.Store.ReadStateAsync(f.Game))!;Assert.False((await f.Engine.ResolveConflictAsync(f.Conflict.ConflictId,f.Remote.CommitId)).Success);
        Assert.Equal(id,(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!.ActiveSessionId);
        Assert.Equal(before.Revision,(await f.Store.ReadStateAsync(f.Game))!.Revision);Assert.Equal("local-A",await File.ReadAllTextAsync(f.ActiveSave));
    }

    public class PackageAliasStore:DispatchProxy
    {
        public IImmutableCloudStore Inner=null!;public string PackageId="";
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(method!.Name==nameof(IImmutableCloudStore.OpenPackageAsync))args![1]=PackageId;
            try{return method.Invoke(Inner,args);}catch(TargetInvocationException ex)when(ex.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();throw;}
        }
    }

    private static Task<CloudEngineResult> Run(ResilientCloudEngine engine,string action,Fixture f)=>action switch
    {
        "resolve"=>engine.ResolveConflictAsync(f.Conflict.ConflictId,f.Remote.CommitId),
        "synthetic"=>engine.AutoResolveSyntheticConflictAsync(f.Conflict.ConflictId),
        _=>engine.RestoreConflictRecoveryAsync(f.Conflict.ConflictId)
    };
    private static async Task MakeRestorable(Fixture f)
    {
        var conflict=(await f.Repository.GetConflictAsync(f.Conflict.ConflictId))!;
        conflict.ResolvedUtc=DateTimeOffset.UtcNow;conflict.DiscardedCommitId=f.Local.CommitId;await f.Repository.UpsertConflictAsync(conflict);
        var set=(await f.Repository.GetSaveSetAsync(f.Game,f.Paths.CurrentDeviceId))!;
        set.State=CloudEngineState.Synced;set.BaseCommitId=set.CurrentCommitId=f.Remote.CommitId;set.CurrentPackageId=f.Remote.PackageId;await f.Repository.UpsertSaveSetAsync(set);
    }
    private static ResilientCloudEngine Intercept(Fixture f,TaskCompletionSource entered,TaskCompletionSource release)
    {
        var repository=DispatchProxy.Create<ICloudStateRepository,ReadBarrier>();var barrier=(ReadBarrier)(object)repository;
        barrier.Inner=f.Repository;barrier.Entered=entered;barrier.Release=release;
        return new(repository,new(f.Paths),new(),new(),f.Store,f.Paths,new AuditTrailService(f.Paths,new SqliteDatabase(f.Paths)));
    }
    public class ReadBarrier:DispatchProxy
    {
        public ICloudStateRepository Inner=null!;public TaskCompletionSource Entered=null!,Release=null!;private int calls;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(method!.Name==nameof(ICloudStateRepository.GetSaveSetAsync)&&Interlocked.Increment(ref calls)==1)
                return Read((Guid)args![0]!, (Guid)args[1]!,args.Length>2?(CancellationToken)args[2]!:default);
            try{return method.Invoke(Inner,args);}catch(TargetInvocationException ex)when(ex.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();throw;}
        }
        private async Task<GameSaveSet?> Read(Guid game,Guid device,CancellationToken ct)
        {var snapshot=await Inner.GetSaveSetAsync(game,device,ct);Entered.TrySetResult();await Release.Task.WaitAsync(ct);return snapshot;}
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
        await store.WriteStateAsync(new(){GameId=game,SaveSetId=set,CurrentCommitId=remote.CommitId,CurrentPackageId=remote.PackageId,PreviousCommitId=baseline.CommitId,PreviousPackageId=baseline.PackageId,Sequence=3});
        await repository.UpsertSaveSetAsync(new(){Id=set,GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.Conflict,BaseCommitId=baseline.CommitId,CurrentCommitId=local.CommitId,CurrentPackageId=local.PackageId,HasValidLocalCopy=true,Sources=[new(){SaveSetId=set,ActivePath=active,OriginalPath=active,Verified=true}]});
        var conflict=new CloudConflict{GameId=game,SaveSetId=set,BaseCommitId=baseline.CommitId,LocalCommitId=local.CommitId,RemoteCommitId=remote.CommitId};await repository.UpsertConflictAsync(conflict);
        var engine=new ResilientCloudEngine(repository,new(paths),new(),codec,store,paths,new AuditTrailService(paths,db));
        return new(game,paths,repository,store,engine,conflict,baseline,local,remote,successor,packages,activeSave);
    }
    private static async Task<byte[]> ReadAll(Stream stream){using var output=new MemoryStream();await stream.CopyToAsync(output);return output.ToArray();}
    private sealed record Fixture(Guid Game,AppPaths Paths,CloudStateRepository Repository,GoogleDriveImmutableCloudStore Store,ResilientCloudEngine Engine,CloudConflict Conflict,RemoteCommit Base,RemoteCommit Local,RemoteCommit Remote,RemoteCommit Successor,List<SavePackageRecord> Packages,string ActiveSave);
}
