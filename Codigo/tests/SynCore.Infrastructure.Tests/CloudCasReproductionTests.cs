using System.Collections;
using System.Reflection;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class CloudCasReproductionTests
{
    [Fact]
    public async Task EnginePreservesLocalGenerationAndReportsConflictWhenOtherPcWinsInsidePublication()
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-cas-engine-"+Guid.NewGuid().ToString("N"));
        try
        {
            var paths=new AppPaths(false,explicitDataRoot:root);paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var repo=new CloudStateRepository(db);
            var game=Guid.NewGuid();var active=Path.Combine(root,"active");Directory.CreateDirectory(active);await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"N");
            var set=new GameSaveSet{Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new SaveSource{SaveSetId=CloudIdentity.SaveSetId(game),ActivePath=active,OriginalPath="%APPDATA%\\CAS-SYNTHETIC",Verified=true}]};await repo.UpsertSaveSetAsync(set);
            var api=new FakeGoogleDriveApi();var store=Store(api,game);var codec=new SavePackageCodec();
            var remote=DispatchProxy.Create<IImmutableCloudStore,StateRaceProxy>();var proxy=(StateRaceProxy)(object)remote;proxy.Inner=store;
            var engine=new ResilientCloudEngine(repo,new DurableCloudJournalStore(paths),new StableSnapshotService(),codec,remote,paths,new AuditTrailService(paths,db));
            Assert.True((await engine.ProtectInitialAsync(game)).Success);Assert.True((await engine.PrepareForPlayLocalAsync(game)).Success);
            await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"A-progress");var session=(await repo.GetSaveSetAsync(game,paths.CurrentDeviceId))!.ActiveSessionId!.Value;Assert.True((await engine.SealSessionForBackgroundAsync(game,session)).Success);
            string? winner=null;
            proxy.BeforeWrite=async()=>
            {
                var prior=(await store.ReadStateAsync(game))!;var source=Path.Combine(root,"B");Directory.CreateDirectory(source);await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),"B-progress");
                var package=await codec.CreateAsync(source,Path.Combine(root,"B.gshpack"),game,set.Id,Guid.NewGuid(),prior.CurrentCommitId,Guid.NewGuid());
                var commit=new RemoteCommit{GameId=game,SaveSetId=set.Id,CommitId=package.CommitId,ParentCommitId=prior.CurrentCommitId,PackageId=package.PackageId,PackageHash=package.PackageHash,ManifestHash=package.ManifestHash,OperationId=package.OperationId};
                await store.PutPackageAsync(package);await store.PutCommitAsync(commit);var state=State(game,commit.CommitId,prior.CurrentCommitId,prior.Sequence+1);state.CurrentPackageId=package.PackageId;state.PreviousPackageId=prior.CurrentPackageId;state.Revision=prior.Revision;await store.WriteStateAsync(state);winner=commit.CommitId;
            };
            var queued=Assert.Single(await repo.GetIncompleteOperationsAsync());
            var results=await engine.ProcessRemoteQueueAsync();Assert.Contains(results,r=>r.State==CloudEngineState.Conflict);
            Assert.Equal(winner,(await store.ReadStateAsync(game))!.CurrentCommitId);Assert.Equal("A-progress",await File.ReadAllTextAsync(Path.Combine(active,"slot.sav")));
            Assert.Equal(CloudOperationStage.Blocked,(await repo.GetOperationAsync(queued.OperationId))!.Stage);Assert.False((await engine.CanLaunchGameAsync(game)).CanLaunch);
        }
        finally{Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    public class StateRaceProxy:DispatchProxy
    {
        public IImmutableCloudStore Inner=null!;public Func<Task>? BeforeWrite;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(method!.Name==nameof(IImmutableCloudStore.WriteStateAsync)&&BeforeWrite is not null)return Write((RemoteCloudState)args![0]!, (CancellationToken)args[1]!);
            try{return method.Invoke(Inner,args);}catch(TargetInvocationException e)when(e.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();throw;}
        }
        private async Task Write(RemoteCloudState state,CancellationToken ct){var before=BeforeWrite;BeforeWrite=null;await before!();await Inner.WriteStateAsync(state,ct);}
    }

    [Fact]
    public async Task StaleClientMustNotReplaceAlreadyPublishedSuccessor()
    {
        var api=new FakeGoogleDriveApi();var game=Guid.NewGuid();var store=Store(api,game);
        await store.WriteStateAsync(State(game,"N",null,1));
        var observed=await store.ReadStateAsync(game);
        var b=State(game,"B",observed!.CurrentCommitId,2);b.Revision=observed.Revision;await store.WriteStateAsync(b);
        var a=State(game,"A",observed.CurrentCommitId,2);a.Revision=observed.Revision;
        var failure=await Record.ExceptionAsync(()=>store.WriteStateAsync(a));
        Assert.NotNull(failure);
        Assert.Equal("B",(await store.ReadStateAsync(game))!.CurrentCommitId);
    }

    internal static GoogleDriveImmutableCloudStore Store(IGoogleDriveApi api,Guid game)
    {
        var store=new GoogleDriveImmutableCloudStore(api,null!,new SavePackageCodec(),new AppPaths(false,Path.Combine(Path.GetTempPath(),"syncore-cas-no-io")));
        var field=typeof(GoogleDriveImmutableCloudStore).GetField("cache",BindingFlags.NonPublic|BindingFlags.Instance)!;
        ((IDictionary)field.GetValue(store)!)[game]=Activator.CreateInstance(field.FieldType.GetGenericArguments()[1],new object[]{"data","state","commits","recovery","saves"})!;
        return store;
    }
    internal static RemoteCloudState State(Guid game,string current,string? previous,long sequence)=>new(){GameId=game,SaveSetId=CloudIdentity.SaveSetId(game),CurrentCommitId=current,CurrentPackageId=current+"-package",PreviousCommitId=previous,PreviousPackageId=previous is null?null:previous+"-package",Sequence=sequence,OperationId=Guid.NewGuid()};
}
