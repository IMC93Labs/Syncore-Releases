using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

// Fictitious saves and local remote emulator only; never opens production credentials.
public sealed class ProtectedHistoryRecoveryTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-history-recovery-"+Guid.NewGuid().ToString("N"));
    private readonly Guid game=Guid.NewGuid(),set=Guid.NewGuid(),device=Guid.NewGuid();
    private readonly SavePackageCodec codec=new();
    private ProtectedSaveHistoryStore Store=>new(Path.Combine(root,"history"),codec);
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}
    private async Task<SavePackageRecord> Package(string content)
    {
        var source=Directory.CreateDirectory(Path.Combine(root,Guid.NewGuid().ToString("N"))).FullName;
        await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),content);
        return await codec.CreateAsync(source,Path.Combine(root,Guid.NewGuid()+".gshpack"),game,set,device,null,Guid.NewGuid());
    }
    [Theory]
    [InlineData("BackupVerified")]
    [InlineData("BlobReplaced")]
    [InlineData("IndexReplaced")]
    public async Task AtomicRepairResumesAtEveryDurableBoundaryWithoutDuplicates(string boundary)
    {
        var p=await Package("verified save");var store=Store;
        var v=await store.PreservePackageAsync(p.LocalPath,game,set,"PC-A","Original");
        var index=Path.Combine(Path.GetDirectoryName(v.BlobPath)!,v.Id+".json");
        await File.WriteAllTextAsync(v.BlobPath,"damaged blob");await File.WriteAllTextAsync(index,JsonSerializer.Serialize(v with{Size=-1}));
        store.RecoveryCheckpoint=(step,_)=>step==boundary?Task.FromException(new IOException("simulated process stop")):Task.CompletedTask;
        await Assert.ThrowsAsync<IOException>(()=>store.RepairPackageAsync(p.LocalPath,game,set,p.PackageHash,default));
        var restarted=Store;await restarted.RepairPackageAsync(p.LocalPath,game,set,p.PackageHash,default);
        var recovered=Assert.Single(await restarted.ListAsync(game));Assert.Equal(p.PackageHash,recovered.PackageHash);Assert.Equal(v.CommitId,recovered.CommitId);Assert.Equal(v.DeviceId,recovered.DeviceId);
        var diagnostics=Directory.GetFiles(Path.Combine(Path.GetDirectoryName(v.BlobPath)!,"CorruptHistory"));Assert.Equal(2,diagnostics.Length);
        Assert.Contains(diagnostics,f=>File.ReadAllText(f)=="damaged blob");
        await restarted.RepairPackageAsync(p.LocalPath,game,set,p.PackageHash,default);
        Assert.Equal(diagnostics.Order(),Directory.GetFiles(Path.GetDirectoryName(diagnostics[0])!).Order());
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(v.BlobPath)!,"*.repair.tmp"));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(v.BlobPath)!,"*.displaced-*"));
    }
    [Fact] public async Task CancellationBeforeReplacementKeepsBothSourceAndDamagedBytes()
    {
        var p=await Package("verified");var store=Store;var v=await store.PreservePackageAsync(p.LocalPath,game,set,"PC","Original");await File.WriteAllTextAsync(v.BlobPath,"damaged");
        using var cancellation=new CancellationTokenSource();store.RecoveryCheckpoint=(_,_)=>{cancellation.Cancel();return Task.CompletedTask;};
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>store.RepairPackageAsync(p.LocalPath,game,set,p.PackageHash,cancellation.Token));
        Assert.Equal("damaged",await File.ReadAllTextAsync(v.BlobPath));Assert.True(File.Exists(p.LocalPath));
        var source=await Store.VerifiedRecoverySourceAsync(game,set,p.PackageHash,default);Assert.Equal(v.BlobPath+".repair.tmp",source);
        await Store.RepairPackageAsync(source!,game,set,p.PackageHash,default);Assert.Single(await Store.ListAsync(game));
    }
    [Fact] public async Task DifferentVerifiedPackageNeverReplacesTarget()
    {
        var p=await Package("original");var other=await Package("different");var v=await Store.PreservePackageAsync(p.LocalPath,game,set,"PC","Original");await File.WriteAllTextAsync(v.BlobPath,"damaged");
        await Assert.ThrowsAsync<InvalidDataException>(()=>Store.RepairPackageAsync(other.LocalPath,game,set,p.PackageHash,default));
        Assert.Equal("damaged",await File.ReadAllTextAsync(v.BlobPath));Assert.False(Directory.Exists(Path.Combine(Path.GetDirectoryName(v.BlobPath)!,"CorruptHistory")));
    }
    [Fact] public async Task MalformedIndexIsRecoveredOnlyFromMatchingVerifiedManifest()
    {
        var p=await Package("original");var v=await Store.PreservePackageAsync(p.LocalPath,game,set,"PC","Original");var index=Path.Combine(Path.GetDirectoryName(v.BlobPath)!,v.Id+".json");await File.WriteAllTextAsync(index,"{broken json");
        var damage=Assert.Single(await Store.InspectCorruptionAsync(game,set,default));Assert.Equal(p.PackageHash,damage.PackageHash);
        await Store.RepairPackageAsync(p.LocalPath,game,set,p.PackageHash,default);Assert.Equal(v.Id,Assert.Single(await Store.ListAsync(game)).Id);
        Assert.Equal("{broken json",await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(Path.Combine(Path.GetDirectoryName(index)!,"CorruptHistory")))));
    }

    private sealed record Pc(AppPaths Paths,SqliteDatabase Db,CloudStateRepository Repo,ResilientCloudEngine Engine,string Active);
    private async Task<Pc> CreatePc(string name,Guid id,IImmutableCloudStore remote)
    {
        var paths=new AppPaths(false,Path.Combine(root,name),deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var repo=new CloudStateRepository(db);
        var active=Directory.CreateDirectory(Path.Combine(paths.Root,"active")).FullName;await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"seed");
        await repo.UpsertSaveSetAsync(new(){Id=CloudIdentity.SaveSetId(id),GameId=id,DeviceId=paths.CurrentDeviceId,HasValidLocalCopy=true,State=CloudEngineState.LocalReady,Sources=[new(){SaveSetId=CloudIdentity.SaveSetId(id),ActivePath=active,OriginalPath=active,Verified=true}]});
        return new(paths,db,repo,Engine(paths,db,repo,remote),active);
    }
    private static ResilientCloudEngine Engine(AppPaths p,SqliteDatabase db,CloudStateRepository repo,IImmutableCloudStore remote)=>new(repo,new(p),new(),new(),remote,p,new AuditTrailService(p,db));
    private static ProtectedSaveHistoryStore History(Pc pc)=>new(Path.Combine(pc.Paths.Root,"ProtectedSaveHistory"),new());
    private static async Task Finish(Pc pc,Guid id){var s=(await pc.Repo.GetSaveSetAsync(id,pc.Paths.CurrentDeviceId))!;var r=await pc.Engine.CompleteSessionAsync(id,s.ActiveSessionId!.Value);Assert.True(r.Success,r.Message);}
    private async Task<(Guid Game,Pc A,Pc B,IImmutableCloudStore Remote,RemoteSwitch Switch,ProtectedSaveVersion Cached)> Setup()
    {
        var id=Guid.NewGuid();var remote=DispatchProxy.Create<IImmutableCloudStore,RemoteSwitch>();var control=(RemoteSwitch)(object)remote;control.Inner=new FileImmutableCloudStore(Path.Combine(root,"remote"),codec);
        var a=await CreatePc("PC-A",id,remote);var b=await CreatePc("PC-B",id,remote);
        Assert.True((await a.Engine.PrepareForPlayAsync(id)).Success);await Finish(a,id);var head=(await remote.ReadStateAsync(id))!;
        Assert.True((await b.Engine.PrepareForPlayAsync(id)).Success);await Finish(b,id);
        var v=(await History(b).ListAsync(id)).Single(v=>v.PackageId==head.CurrentPackageId);
        return(id,a,b,remote,control,v);
    }
    private static async Task Advance(Pc pc,Guid id,string content){Assert.True((await pc.Engine.PrepareForPlayAsync(id)).Success);await File.WriteAllTextAsync(Path.Combine(pc.Active,"slot.sav"),content);await Finish(pc,id);}
    private async Task RemoveOtherLocalSource(Pc pc,ProtectedSaveVersion v)
    {
        var local=await pc.Repo.GetPackageAsync(v.PackageId);if(local is not null&&local.LocalPath!=v.BlobPath&&File.Exists(local.LocalPath))File.Delete(local.LocalPath);
    }
    private static string[] SafetyPackages(Pc pc,Guid id)=>Directory.GetFiles(Path.Combine(pc.Paths.CloudGamesDirectory,id.ToString("N"),"HistoryStaging"),"current.gshpack",SearchOption.AllDirectories);
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptedEngineRepairsOnRestartUsingExactStagingAlsoOffline(bool offline)
    {
        var f=await Setup();await RemoveOtherLocalSource(f.B,f.Cached);await File.WriteAllTextAsync(f.Cached.BlobPath,"broken");
        var engineStore=(ProtectedSaveHistoryStore)typeof(ResilientCloudEngine).GetField("protectedHistory",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(f.B.Engine)!;
        engineStore.RecoveryCheckpoint=(step,_)=>step=="BackupVerified"?Task.FromException(new IOException("process interrupted")):Task.CompletedTask;
        var stopped=await f.B.Engine.PrepareForPlayAsync(f.Game);Assert.False(stopped.Success);Assert.Equal(CloudEngineState.NeedsAttention,stopped.State);Assert.Equal("broken",await File.ReadAllTextAsync(f.Cached.BlobPath));
        f.Switch.Offline=offline;var restarted=Engine(f.B.Paths,f.B.Db,f.B.Repo,f.Remote);
        await restarted.RecoverAsync();var resumed=await restarted.PrepareForPlayAsync(f.Game);Assert.True(resumed.Success,resumed.Message);
        Assert.Equal(f.Cached.PackageHash,(await codec.ValidateAsync(f.Cached.BlobPath,f.Game,f.Cached.SaveSetId)).PackageHash);
        Assert.False((await f.B.Repo.GetSaveSetAsync(f.Game,f.B.Paths.CurrentDeviceId))!.ProtectedHistoryRecoveryPending);
        Assert.Single(SafetyPackages(f.B,f.Game));Assert.Equal("seed",await File.ReadAllTextAsync(Path.Combine(f.B.Active,"slot.sav")));
        Assert.Single(Directory.GetFiles(Path.Combine(Path.GetDirectoryName(f.Cached.BlobPath)!,"CorruptHistory")));
    }
    [Fact] public async Task OfflineWithoutExactSourceStopsWithoutFalseSynchronization()
    {
        var f=await Setup();await RemoveOtherLocalSource(f.B,f.Cached);await File.WriteAllTextAsync(f.Cached.BlobPath,"broken");f.Switch.Offline=true;
        var result=await f.B.Engine.PrepareForPlayAsync(f.Game);Assert.False(result.Success);Assert.Equal(CloudEngineState.NeedsAttention,result.State);
        var state=(await f.B.Repo.GetSaveSetAsync(f.Game,f.B.Paths.CurrentDeviceId))!;Assert.True(state.ProtectedHistoryRecoveryPending);Assert.Null(state.ActiveSessionId);
        Assert.Equal("seed",await File.ReadAllTextAsync(Path.Combine(f.B.Active,"slot.sav")));Assert.Equal("broken",await File.ReadAllTextAsync(f.Cached.BlobPath));
    }
    [Fact] public async Task MismatchingRemoteSourceBlocksAllReplacementsAndPreservesAlternatives()
    {
        var f=await Setup();await RemoveOtherLocalSource(f.B,f.Cached);await File.WriteAllTextAsync(f.Cached.BlobPath,"broken");
        var source=Directory.CreateDirectory(Path.Combine(root,"foreign-content")).FullName;await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),"not same version");
        var wrong=await codec.CreateAsync(source,Path.Combine(root,"different.gshpack"),f.Game,f.Cached.SaveSetId,f.A.Paths.CurrentDeviceId,null,Guid.NewGuid());
        File.Copy(wrong.LocalPath,Path.Combine(root,"remote","Games",f.Game.ToString("N"),"Packages",f.Cached.PackageId+".gshpack"),true);
        for(var boot=0;boot<2;boot++)
        {
            var restarted=Engine(f.B.Paths,f.B.Db,f.B.Repo,f.Remote);var result=await restarted.PrepareForPlayAsync(f.Game);Assert.False(result.Success);Assert.Equal(CloudEngineState.NeedsAttention,result.State);
            Assert.Equal("broken",await File.ReadAllTextAsync(f.Cached.BlobPath));Assert.Equal("seed",await File.ReadAllTextAsync(Path.Combine(f.B.Active,"slot.sav")));
        }
        Assert.True((await f.B.Repo.GetSaveSetAsync(f.Game,f.B.Paths.CurrentDeviceId))!.ProtectedHistoryRecoveryPending);
        Assert.False(Directory.Exists(Path.Combine(Path.GetDirectoryName(f.Cached.BlobPath)!,"CorruptHistory")));
        var stage=Path.Combine(f.B.Paths.CloudGamesDirectory,f.Game.ToString("N"),"HistoryStaging");Assert.Equal(2,Directory.GetFiles(stage,"*.gshpack").Length);
    }
    [Fact] public async Task UnpublishedActiveChangesRemainProtectedAndDivergenceRequiresChoice()
    {
        var f=await Setup();await Advance(f.A,f.Game,"remote branch");await File.WriteAllTextAsync(f.Cached.BlobPath,"broken");await File.WriteAllTextAsync(Path.Combine(f.B.Active,"slot.sav"),"unpublished local branch");
        var result=await f.B.Engine.PrepareForPlayAsync(f.Game);Assert.False(result.Success);Assert.Equal(CloudEngineState.Conflict,result.State);
        Assert.Equal("unpublished local branch",await File.ReadAllTextAsync(Path.Combine(f.B.Active,"slot.sav")));Assert.Equal("remote branch",await File.ReadAllTextAsync(Path.Combine(f.A.Active,"slot.sav")));
        Assert.NotEmpty(await f.B.Repo.GetOpenConflictsAsync(f.Game));
        var safety=Assert.Single(SafetyPackages(f.B,f.Game));var recovered=Path.Combine(root,"recover-unpublished");await codec.ExtractVerifiedAsync(safety,recovered,f.Game,f.Cached.SaveSetId);
        Assert.Equal("unpublished local branch",await File.ReadAllTextAsync(Path.Combine(recovered,"slot.sav")));
        Assert.Equal(f.Cached.PackageHash,(await codec.ValidateAsync(f.Cached.BlobPath,f.Game,f.Cached.SaveSetId)).PackageHash);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MultipleCorruptedReferencesAreValidatedTogetherAndRepairOnce(bool mismatchingSource)
    {
        var f=await Setup();await Advance(f.A,f.Game,"second");Assert.True((await f.B.Engine.PrepareForPlayAsync(f.Game)).Success);await Finish(f.B,f.Game);
        var versions=(await History(f.B).ListAsync(f.Game)).Where(v=>v.DeviceId==f.A.Paths.CurrentDeviceId).ToArray();Assert.Equal(2,versions.Length);
        foreach(var v in versions){await RemoveOtherLocalSource(f.B,v);await File.WriteAllTextAsync(v.BlobPath,"damaged "+v.PackageId);}
        await Advance(f.A,f.Game,"third");
        if(mismatchingSource)
        {
            var remoteDir=Path.Combine(root,"remote","Games",f.Game.ToString("N"),"Packages");File.Copy(Path.Combine(remoteDir,versions[0].PackageId+".gshpack"),Path.Combine(remoteDir,versions[1].PackageId+".gshpack"),true);
        }
        var result=await f.B.Engine.PrepareForPlayAsync(f.Game);
        if(mismatchingSource)
        {
            Assert.False(result.Success);foreach(var v in versions)Assert.Equal("damaged "+v.PackageId,await File.ReadAllTextAsync(v.BlobPath));
            Assert.False(Directory.Exists(Path.Combine(Path.GetDirectoryName(f.Cached.BlobPath)!,"CorruptHistory")));Assert.Equal("second",await File.ReadAllTextAsync(Path.Combine(f.B.Active,"slot.sav")));return;
        }
        Assert.True(result.Success,result.Message);await Finish(f.B,f.Game);
        foreach(var v in versions)Assert.Equal(v.PackageHash,(await codec.ValidateAsync(v.BlobPath,f.Game,v.SaveSetId)).PackageHash);
        Assert.Equal("third",await File.ReadAllTextAsync(Path.Combine(f.B.Active,"slot.sav")));
        var count=(await History(f.B).ListAsync(f.Game)).Count;var diagnostics=Directory.GetFiles(Path.Combine(Path.GetDirectoryName(f.Cached.BlobPath)!,"CorruptHistory"));Assert.Equal(2,diagnostics.Length);
        var restarted=Engine(f.B.Paths,f.B.Db,f.B.Repo,f.Remote);await restarted.RecoverAsync();Assert.True((await restarted.PrepareForPlayAsync(f.Game)).Success);await Finish(f.B with{Engine=restarted},f.Game);
        Assert.Equal(count,(await History(f.B).ListAsync(f.Game)).Count);Assert.Equal(2,Directory.GetFiles(Path.GetDirectoryName(diagnostics[0])!).Length);Assert.Single(SafetyPackages(f.B,f.Game));
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptedActiveBackupIsReusedOrPreservedBeforeHistoryReplacement(bool partial)
    {
        var f=await Setup();await File.WriteAllTextAsync(f.Cached.BlobPath,"broken");
        var hash=await new StableSnapshotService().CalculateContentHashAsync(f.B.Active);var safety=Path.Combine(f.B.Paths.CloudGamesDirectory,f.Game.ToString("N"),"HistoryStaging","current-before-repair-"+hash);
        var interrupted=Directory.CreateDirectory(Path.Combine(safety,"snapshot")).FullName;await File.WriteAllTextAsync(Path.Combine(interrupted,"slot.sav"),partial?"partial bytes":"seed");
        var result=await f.B.Engine.PrepareForPlayAsync(f.Game);Assert.True(result.Success,result.Message);var backup=Assert.Single(SafetyPackages(f.B,f.Game));
        var restored=Path.Combine(root,"safety-readback");await codec.ExtractVerifiedAsync(backup,restored,f.Game,f.Cached.SaveSetId);Assert.Equal("seed",await File.ReadAllTextAsync(Path.Combine(restored,"slot.sav")));
        var preserved=Directory.GetDirectories(safety,"snapshot.interrupted-*");Assert.Equal(partial?1:0,preserved.Length);if(partial)Assert.Equal("partial bytes",await File.ReadAllTextAsync(Path.Combine(preserved[0],"slot.sav")));
    }
    [Fact] public async Task HistoryRecoveryCannotClearAnIndependentRemoteRepair()
    {
        var f=await Setup();var state=(await f.B.Repo.GetSaveSetAsync(f.Game,f.B.Paths.CurrentDeviceId))!;
        state.RemoteRepairPending=true;state.RemoteRepairMessage="Independent remote reference pending";await f.B.Repo.UpsertSaveSetAsync(state);
        await File.WriteAllTextAsync(f.Cached.BlobPath,"broken");
        var engineStore=(ProtectedSaveHistoryStore)typeof(ResilientCloudEngine).GetField("protectedHistory",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(f.B.Engine)!;
        engineStore.RecoveryCheckpoint=(step,_)=>step=="BackupVerified"?Task.FromException(new IOException("interrupted")):Task.CompletedTask;
        Assert.False((await f.B.Engine.PrepareForPlayAsync(f.Game)).Success);
        state=(await f.B.Repo.GetSaveSetAsync(f.Game,f.B.Paths.CurrentDeviceId))!;Assert.True(state.ProtectedHistoryRecoveryPending);Assert.True(state.RemoteRepairPending);Assert.Equal("Independent remote reference pending",state.RemoteRepairMessage);
        var restarted=Engine(f.B.Paths,f.B.Db,f.B.Repo,f.Remote);var result=await restarted.PrepareForPlayAsync(f.Game);Assert.True(result.Success,result.Message);
        state=(await f.B.Repo.GetSaveSetAsync(f.Game,f.B.Paths.CurrentDeviceId))!;Assert.False(state.ProtectedHistoryRecoveryPending);Assert.Null(state.ProtectedHistoryRecoveryMessage);Assert.True(state.RemoteRepairPending);Assert.Equal("Independent remote reference pending",state.RemoteRepairMessage);
    }
    [Fact] public async Task PendingHistoryCannotReportEverythingSynchronized()
    {
        var f=await Setup();var games=new GameRepository(f.B.Db);await games.UpsertAsync(new(){Id=f.Game,Name="Fictitious history",IsStorageOnly=true});
        await f.B.Repo.UpsertPackageAsync((await History(f.B).FindVerifiedPackageAsync(f.Game,f.Cached.SaveSetId,f.Cached.PackageHash))!);
        var state=(await f.B.Repo.GetSaveSetAsync(f.Game,f.B.Paths.CurrentDeviceId))!;state.RemoteProtocolVersion=RemoteProtocolVersion.ResilientPackageV2;state.LegacyMigrationState=LegacyMigrationState.ResilientActive;state.ResilientActivationVerified=true;await f.B.Repo.UpsertSaveSetAsync(state);
        var status=new GameCloudStatusService(games,new GameInstallationRepository(f.B.Db),new SaveProfileRepository(f.B.Db),f.B.Repo,f.B.Paths);
        Assert.Equal("Todo sincronizado",Assert.Single(await status.GetAllAsync()).Overall);
        state=(await f.B.Repo.GetSaveSetAsync(f.Game,f.B.Paths.CurrentDeviceId))!;state.ProtectedHistoryRecoveryPending=true;state.ProtectedHistoryRecoveryMessage="history not verified";await f.B.Repo.UpsertSaveSetAsync(state);
        Assert.Equal("Recuperación de historial pendiente",Assert.Single(await status.GetAllAsync()).Overall);
        var restarted=(await new CloudStateRepository(new SqliteDatabase(f.B.Paths)).GetSaveSetAsync(f.Game,f.B.Paths.CurrentDeviceId))!;Assert.True(restarted.ProtectedHistoryRecoveryPending);
    }
    public class RemoteSwitch:DispatchProxy,IConditionalSessionLeaseStore
    {
        public IImmutableCloudStore Inner=null!;public bool Offline;
        public Task<bool> TryCompleteLeaseAsync(SessionLease expected,string completedCommitId,CancellationToken ct=default)
        {
            if(Offline)throw new HttpRequestException("offline");
            return ((IConditionalSessionLeaseStore)Inner).TryCompleteLeaseAsync(expected,completedCommitId,ct);
        }
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(Offline)throw new HttpRequestException("offline");
            try{return method!.Invoke(Inner,args);}catch(TargetInvocationException e)when(e.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();throw;}
        }
    }
}
