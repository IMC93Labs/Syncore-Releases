using Microsoft.Data.Sqlite;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SaveSetPathMigrationTests
{
    [Fact]
    public async Task CompletedMigrationPublishesConfirmedPathOnceWithoutAnotherCurrent()
    {
        using var fixture=await Fixture.CreateAsync();
        var store=new FileRemoteLibraryCatalogStore(Path.Combine(fixture.Paths.Root,"synthetic-catalog"));
        var remoteLibrary=new RemoteLibraryService(store,new GameRepository(fixture.Database),new GameInstallationRepository(fixture.Database),fixture.Repository,fixture.Paths,profiles:fixture.Profiles);
        var service=fixture.RestartedService(remoteLibrary:remoteLibrary);
        var result=await service.StartAsync(fixture.Game,fixture.OldProfile.Id,fixture.NewPath,true,true);
        Assert.True(result.Completed,result.Message);
        var first=(await fixture.Remote.ReadStateAsync(fixture.Game))!.CurrentCommitId;
        var entry=Assert.Single((await store.ReadAsync())!.Games);
        Assert.Equal(fixture.NewPath,entry.LastKnownSavePathHint);
        await service.RecoverIncompleteAsync();
        Assert.Equal(first,(await fixture.Remote.ReadStateAsync(fixture.Game))!.CurrentCommitId);
        Assert.Equal(fixture.NewPath,Assert.Single((await store.ReadAsync())!.Games).LastKnownSavePathHint);
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Different_trees_replace_Current_without_mixing_or_changing_identity(bool keepRecovery)
    {
        using var fixture=await Fixture.CreateAsync();
        var result=await fixture.Service.StartAsync(fixture.Game,fixture.OldProfile.Id,fixture.NewPath,true,keepRecovery);
        Assert.True(result.Completed,result.Message);
        var state=(await fixture.Remote.ReadStateAsync(fixture.Game))!;
        Assert.Equal(fixture.Before.CurrentCommitId,state.PreviousCommitId);
        Assert.Equal(fixture.Before.CurrentPackageId,state.PreviousPackageId);
        Assert.Equal(CloudIdentity.SaveSetId(fixture.Game),state.SaveSetId);
        Assert.NotEqual(fixture.Before.CurrentCommitId,state.CurrentCommitId);
        var set=(await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!;
        Assert.Null(set.PathMigrationOperationId);
        Assert.Equal(state.CurrentCommitId,set.CurrentCommitId);
        Assert.Single(set.Sources);
        Assert.True(File.Exists(Path.Combine(set.Sources[0].ActivePath,"remote","new.es3")));
        Assert.False(File.Exists(Path.Combine(set.Sources[0].ActivePath,"old.sav")));
        Assert.Equal("old progress",await File.ReadAllTextAsync(Path.Combine(fixture.OldPath,"old.sav")));
        Assert.Equal("sibling",await File.ReadAllTextAsync(fixture.Sibling));
        Assert.Single(await fixture.Profiles.GetByGameAsync(fixture.Game),x=>x.DeviceId==fixture.Paths.CurrentDeviceId);
        Assert.Equal(keepRecovery,result.RecoveryPath is not null);
        if(keepRecovery)Assert.Equal("old progress",await File.ReadAllTextAsync(Path.Combine(result.RecoveryPath!,"old.sav")));
        Assert.Empty(await fixture.Service.RecoverIncompleteAsync());
    }

    [Fact]
    public async Task Mandatory_choice_unchecked_never_starts_an_operation()
    {
        using var fixture=await Fixture.CreateAsync();
        var result=await fixture.Service.StartAsync(fixture.Game,fixture.OldProfile.Id,fixture.NewPath,false,true);
        Assert.False(result.Completed);Assert.Null((await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!.PathMigrationOperationId);
        Assert.Equal(fixture.Before.CurrentCommitId,(await fixture.Remote.ReadStateAsync(fixture.Game))!.CurrentCommitId);
        Assert.True(fixture.Junctions.IsLinked(fixture.OldPath));
    }

    [Theory]
    [InlineData(CloudFaultPoint.BeforePublish)]
    [InlineData(CloudFaultPoint.AfterPublish)]
    public async Task Remote_interruption_resumes_without_second_Current(CloudFaultPoint point)
    {
        using var fixture=await Fixture.CreateAsync(point);
        var first=await fixture.Service.StartAsync(fixture.Game,fixture.OldProfile.Id,fixture.NewPath,true,true);
        var resumed=await fixture.RestartedService().RecoverIncompleteAsync();
        Assert.True(first.Completed||resumed.Any(x=>x.Completed),first.Message+" "+string.Join("; ",resumed.Select(x=>x.Message)));
        var state=(await fixture.Remote.ReadStateAsync(fixture.Game))!;
        Assert.Equal(fixture.Before.CurrentCommitId,state.PreviousCommitId);
        Assert.Equal(2,(await fixture.Remote.ListCommitsAsync(fixture.Game)).Count);
    }

    [Fact]
    public async Task Junction_interruption_and_changed_target_leave_both_copies_and_pending_marker()
    {
        using var fixture=await Fixture.CreateAsync();fixture.Junctions.FailPrepareOnce=true;
        var first=await fixture.Service.StartAsync(fixture.Game,fixture.OldProfile.Id,fixture.NewPath,true,true);
        Assert.False(first.Completed);Assert.True(fixture.Junctions.IsLinked(fixture.OldPath));
        await File.WriteAllTextAsync(Path.Combine(fixture.NewPath,"new-concurrent.dat"),"changed");
        var retry=await fixture.RestartedService().RecoverIncompleteAsync();
        Assert.Contains(retry,x=>!x.Completed);
        Assert.True(fixture.Junctions.IsLinked(fixture.OldPath));
        Assert.NotNull((await fixture.Profiles.GetByGameAsync(fixture.Game)).Single(x=>x.Id==fixture.OldProfile.Id).ActiveJunctionOperationId);
        Assert.NotNull((await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!.PathMigrationOperationId);
        Assert.Equal("changed",await File.ReadAllTextAsync(Path.Combine(fixture.NewPath,"new-concurrent.dat")));
    }

    [Fact]
    public async Task Junction_removal_failure_recovers_without_duplicate_profiles()
    {
        using var fixture=await Fixture.CreateAsync();fixture.Junctions.FailUnlinkOnce=true;
        Assert.False((await fixture.Service.StartAsync(fixture.Game,fixture.OldProfile.Id,fixture.NewPath,true,true)).Completed);
        Assert.True(fixture.Junctions.IsLinked(fixture.OldPath));Assert.True(fixture.Junctions.IsLinked(fixture.NewPath));
        var retry=await fixture.RestartedService().RecoverIncompleteAsync();Assert.Contains(retry,x=>x.Completed);
        Assert.False(fixture.Junctions.IsLinked(fixture.OldPath));Assert.True(fixture.Junctions.IsLinked(fixture.NewPath));
        Assert.Single(await fixture.Profiles.GetByGameAsync(fixture.Game));
    }

    [Fact]
    public async Task Old_progress_changed_before_unlink_keeps_original_junction_and_blocks_completion()
    {
        using var fixture=await Fixture.CreateAsync();
        fixture.Junctions.AfterPrepare=()=>File.WriteAllText(Path.Combine(fixture.OldProfile.JunctionTarget!,"old.sav"),"late progress");
        var result=await fixture.Service.StartAsync(fixture.Game,fixture.OldProfile.Id,fixture.NewPath,true,true);
        Assert.False(result.Completed);Assert.True(fixture.Junctions.IsLinked(fixture.OldPath));
        Assert.Equal("late progress",await File.ReadAllTextAsync(Path.Combine(fixture.OldProfile.JunctionTarget!,"old.sav")));
        Assert.NotNull((await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!.PathMigrationOperationId);
    }

    [Fact]
    public async Task Shared_parent_overlapping_another_profile_is_rejected()
    {
        using var fixture=await Fixture.CreateAsync();
        var other=Path.Combine(fixture.NewPath,"other-game");Directory.CreateDirectory(other);
        await fixture.Profiles.UpsertAsync(new SaveProfile{GameId=Guid.NewGuid(),DeviceId=fixture.Paths.CurrentDeviceId,NormalizedPath=other,ExpandedOriginalPath=other,OriginalPathTemplate=other});
        await Assert.ThrowsAsync<IOException>(()=>fixture.Service.StartAsync(fixture.Game,fixture.OldProfile.Id,fixture.NewPath,true,true));
        Assert.True(fixture.Junctions.IsLinked(fixture.OldPath));
        Assert.Equal(fixture.Before.CurrentCommitId,(await fixture.Remote.ReadStateAsync(fixture.Game))!.CurrentCommitId);
    }

    [Fact]
    public async Task Pending_migration_blocks_legacy_profile_sync_and_game_launch()
    {
        using var fixture=await Fixture.CreateAsync();fixture.Junctions.FailPrepareOnce=true;
        Assert.False((await fixture.Service.StartAsync(fixture.Game,fixture.OldProfile.Id,fixture.NewPath,true,true)).Completed);
        var check=await fixture.LegacySync().CheckAsync(fixture.OldProfile.Id);
        Assert.Equal(SaveSyncErrorCode.Busy,check.ErrorCode);
        var decision=await fixture.Engine().CanLaunchGameAsync(fixture.Game);
        Assert.False(decision.CanLaunch);
    }

    [Fact]
    public async Task Restart_after_completed_journal_clears_a_late_durable_marker()
    {
        using var fixture=await Fixture.CreateAsync();
        Assert.True((await fixture.Service.StartAsync(fixture.Game,fixture.OldProfile.Id,fixture.NewPath,true,true)).Completed);
        var journal=Path.Combine(fixture.Paths.CloudGamesDirectory,fixture.Game.ToString("N"),"PathMigration","migration.json");
        using var document=System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(journal));
        var operation=document.RootElement.GetProperty("OperationId").GetGuid();
        var set=(await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!;
        set.PathMigrationOperationId=operation;await fixture.Repository.UpsertSaveSetAsync(set);
        await fixture.RestartedService().RecoverIncompleteAsync();
        Assert.Null((await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!.PathMigrationOperationId);
        Assert.Single(await fixture.Profiles.GetByGameAsync(fixture.Game));
    }

    [Theory]
    [InlineData(@"Steam\RUNE\2163330")]
    [InlineData(@"Studio\Profiles\SlotA")]
    [InlineData(@"Saves")]
    public async Task Completed_migration_repairs_manual_recovery_without_republishing_Current(string newRelative)
    {
        using var fixture=await Fixture.CreateAsync(newRelative:newRelative);
        Assert.True((await fixture.Service.StartAsync(fixture.Game,fixture.OldProfile.Id,fixture.NewPath,true,true)).Completed);
        var state=(await fixture.Remote.ReadStateAsync(fixture.Game))!;
        var ops=await fixture.Repository.GetOperationsForGameAsync(fixture.Game);
        Assert.Contains(ops,op=>op.Stage==CloudOperationStage.Completed);
        var currentSet=(await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!;
        Assert.True(state.PreviousCommitId==fixture.Before.CurrentCommitId&&state.PreviousPackageId==fixture.Before.CurrentPackageId
            &&currentSet.CurrentCommitId==state.CurrentCommitId&&currentSet.CurrentPackageId==state.CurrentPackageId
            &&currentSet.PathMigrationOperationId is null&&currentSet.Sources.Count==1
            &&Path.GetFullPath(currentSet.Sources[0].OriginalPath)==Path.GetFullPath(fixture.NewPath),
            $"previous={state.PreviousCommitId}/{state.PreviousPackageId}; local={currentSet.CurrentCommitId}/{currentSet.CurrentPackageId}; marker={currentSet.PathMigrationOperationId}; source={currentSet.Sources.FirstOrDefault()?.OriginalPath}");
        var recovery=Path.Combine(fixture.RemoteRoot,"Games",fixture.Game.ToString("N"),"Recuperación manual");
        Assert.False(currentSet.ManualRecoveryPending,currentSet.ManualRecoveryMessage);
        Assert.True(Directory.Exists(recovery),await File.ReadAllTextAsync(Path.Combine(fixture.Paths.CloudGamesDirectory,fixture.Game.ToString("N"),"PathMigration","migration.json")));
        Assert.Contains(Directory.EnumerateFiles(recovery,"new.es3",SearchOption.AllDirectories),path=>!path.Contains("Anterior"));
        Assert.Contains(Directory.EnumerateFiles(recovery,"old.sav",SearchOption.AllDirectories),path=>path.Contains("Anterior"));
        var marker=Path.Combine(fixture.RemoteRoot,"Games",fixture.Game.ToString("N"),"ManualRecovery.state");
        await File.WriteAllTextAsync(marker,"stale\n\nold path\n2");
        var remotePackages=Path.Combine(fixture.RemoteRoot,"Games",fixture.Game.ToString("N"),"Packages");
        File.Move(Path.Combine(remotePackages,state.CurrentPackageId+".gshpack"),Path.Combine(remotePackages,state.CurrentPackageId+".hold"));
        File.Move(Path.Combine(remotePackages,state.PreviousPackageId+".gshpack"),Path.Combine(remotePackages,state.PreviousPackageId+".hold"));
        await fixture.RestartedService().RecoverIncompleteAsync();
        Assert.Equal(state.CurrentCommitId,(await fixture.Remote.ReadStateAsync(fixture.Game))!.CurrentCommitId);
        Assert.Equal(2,(await fixture.Remote.ListCommitsAsync(fixture.Game)).Count);
        Assert.Equal(state.CurrentPackageId,(await File.ReadAllLinesAsync(marker))[0]);
        Assert.False((await fixture.Repository.GetSaveSetAsync(fixture.Game,fixture.Paths.CurrentDeviceId))!.ManualRecoveryPending);
    }

    private sealed class Fixture:IDisposable
    {
        private readonly string root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Temp","syncore-path-migration-"+Guid.NewGuid().ToString("N"));
        private readonly SqliteDatabase db;public SqliteDatabase Database=>db;private readonly SavePackageCodec codec=new();private readonly ICloudFaultInjector? fault;
        public AppPaths Paths{get;} public Guid Game{get;}=Guid.NewGuid();public CloudStateRepository Repository{get;}
        public SaveProfileRepository Profiles{get;} public FileImmutableCloudStore Remote{get;} public FakeJunctions Junctions{get;}=new();
        public string RemoteRoot=>Path.Combine(root,"remote-store");
        public SaveSetPathMigrationService Service{get;private set;}=null!;public SaveProfile OldProfile{get;private set;}=null!;
        public RemoteCloudState Before{get;private set;}=null!;public string OldPath{get;}public string NewPath{get;}public string Sibling{get;}
        private Fixture(ICloudFaultInjector? fault,string? newRelative=null)
        {
            this.fault=fault;Paths=new AppPaths(false,Path.Combine(root,"data"),deviceIdOverride:Guid.NewGuid());Paths.EnsureDirectories();
            db=new SqliteDatabase(Paths);Repository=new CloudStateRepository(db);Profiles=new SaveProfileRepository(db);
            Remote=new FileImmutableCloudStore(Path.Combine(root,"remote-store"),codec);
            OldPath=Path.Combine(root,"old","2163330");NewPath=Path.Combine(root,"new",newRelative??@"Steam\RUNE\2163330");Sibling=Path.Combine(root,"new","other-game.txt");
        }
        public static async Task<Fixture> CreateAsync(CloudFaultPoint? point=null,string? newRelative=null)
        {
            var fixture=new Fixture(point is null?null:new ThrowOnce(point.Value),newRelative);await fixture.InitializeAsync();return fixture;
        }
        private async Task InitializeAsync()
        {
            await db.InitializeAsync();Directory.CreateDirectory(OldPath);Directory.CreateDirectory(Path.Combine(NewPath,"remote"));Directory.CreateDirectory(Path.Combine(NewPath,"local"));
            await File.WriteAllTextAsync(Path.Combine(OldPath,"old.sav"),"old progress");
            await File.WriteAllTextAsync(Path.Combine(NewPath,"achievements.ini"),"new achievements");
            await File.WriteAllTextAsync(Path.Combine(NewPath,"remote","new.es3"),"new progress");
            await File.WriteAllTextAsync(Sibling,"sibling");
            var cache=Path.Combine(Paths.SaveCacheDirectory,"old-cache");Directory.CreateDirectory(cache);File.Copy(Path.Combine(OldPath,"old.sav"),Path.Combine(cache,"old.sav"));
            var oldOperation=Junctions.Register(OldPath,cache);
            OldProfile=new SaveProfile{GameId=Game,DeviceId=Paths.CurrentDeviceId,NormalizedPath=OldPath,ExpandedOriginalPath=OldPath,OriginalPathTemplate=OldPath,
                JunctionTarget=cache,LocalCachePath=cache,ActiveJunctionOperationId=oldOperation,JunctionStatus="Active",SnapshotStatus="Verified"};
            await Profiles.UpsertAsync(OldProfile);
            var games=new GameRepository(db);await games.UpsertAsync(new Game{Id=Game,Name="Synthetic game"});
            await Repository.UpsertSaveSetAsync(new GameSaveSet{Id=CloudIdentity.SaveSetId(Game),GameId=Game,DeviceId=Paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,
                Sources=[new SaveSource{SaveSetId=CloudIdentity.SaveSetId(Game),LegacySaveProfileId=OldProfile.Id,OriginalPath=OldPath,ActivePath=cache,Verified=true}]});
            var initial=new ResilientCloudEngine(Repository,new DurableCloudJournalStore(Paths),new StableSnapshotService(),codec,Remote,Paths,new AuditTrailService(Paths,db));
            Assert.True((await initial.ProtectInitialAsync(Game)).Success);Before=(await Remote.ReadStateAsync(Game))!;
            Service=RestartedService(fault);
        }
        public SaveSetPathMigrationService RestartedService(ICloudFaultInjector? injected=null,IRemoteLibraryService? remoteLibrary=null)
        {
            var audit=new AuditTrailService(Paths,db);var engine=Engine(injected);
            var library=new LibraryService(new GameRepository(db),new GameInstallationRepository(db),new CategoryRepository(db),Profiles,new PathSafetyService(),audit,db,Paths);
            var sync=LegacySync();
            return new SaveSetPathMigrationService(Repository,Remote,engine,new DurableCloudJournalStore(Paths),new StableSnapshotService(),codec,Junctions,new JunctionOperationRepository(db),Profiles,library,sync,new GameRepository(db),Paths,remoteLibrary);
        }
        public ResilientCloudEngine Engine(ICloudFaultInjector? injected=null)=>new(Repository,new DurableCloudJournalStore(Paths),new StableSnapshotService(),codec,Remote,Paths,new AuditTrailService(Paths,db),injected);
        public LocalFirstSaveSyncService LegacySync()=>new(Paths,new SaveSyncRepository(db),Profiles,new LocalFolderSyncProvider(),new AuditTrailService(Paths,db),cloudState:Repository);
        public void Dispose(){SqliteConnection.ClearAllPools();try{Directory.Delete(root,true);}catch{}}
    }

    private sealed class ThrowOnce(CloudFaultPoint target):ICloudFaultInjector
    {
        private int fired;public Task HitAsync(CloudFaultPoint point,Guid operationId,CancellationToken ct=default)
        {if(point==target&&Interlocked.Exchange(ref fired,1)==0)throw new IOException("Synthetic interruption "+point);return Task.CompletedTask;}
    }

    private sealed class FakeJunctions:IJunctionService
    {
        private readonly Dictionary<Guid,(string Source,string Target)> operations=[];
        public bool FailPrepareOnce{get;set;}public bool FailUnlinkOnce{get;set;}public Action? AfterPrepare{get;set;}
        public Guid Register(string source,string target){var id=Guid.NewGuid();operations[id]=(source,target);return id;}
        public bool IsLinked(string source)=>operations.Values.Any(x=>Same(x.Source,source));
        private static bool Same(string a,string b)=>Path.GetFullPath(a).Equals(Path.GetFullPath(b),StringComparison.OrdinalIgnoreCase);
        private static JunctionResult Result(bool okay,string source,string? target,Guid id=default)=>new(okay,okay?JunctionErrorCode.None:JunctionErrorCode.RecoveryBlocked,okay?"verified":"synthetic failure",source,target,null,okay,id,[]);
        public Task<JunctionResult> InspectAsync(string path,string? expectedTarget=null,CancellationToken ct=default){var found=operations.FirstOrDefault(x=>Same(x.Value.Source,path)&&(expectedTarget is null||Same(x.Value.Target,expectedTarget)));return Task.FromResult(Result(found.Key!=Guid.Empty,path,found.Value.Target,found.Key));}
        public Task<JunctionResult> VerifyAsync(Guid operationId,CancellationToken ct=default)=>Task.FromResult(operations.TryGetValue(operationId,out var x)?Result(true,x.Source,x.Target,operationId):Result(false,"",null,operationId));
        public Task<JunctionResult> PrepareAsync(JunctionPreparationRequest request,CancellationToken ct=default)
        {
            if(FailPrepareOnce){FailPrepareOnce=false;return Task.FromResult(Result(false,request.SourcePath,request.TargetPath));}
            Directory.CreateDirectory(request.TargetPath);foreach(var directory in Directory.EnumerateDirectories(request.SourcePath,"*",SearchOption.AllDirectories))Directory.CreateDirectory(Path.Combine(request.TargetPath,Path.GetRelativePath(request.SourcePath,directory)));
            foreach(var file in Directory.EnumerateFiles(request.SourcePath,"*",SearchOption.AllDirectories)){var target=Path.Combine(request.TargetPath,Path.GetRelativePath(request.SourcePath,file));Directory.CreateDirectory(Path.GetDirectoryName(target)!);File.Copy(file,target);}
            var id=Register(request.SourcePath,request.TargetPath);AfterPrepare?.Invoke();return Task.FromResult(Result(true,request.SourcePath,request.TargetPath,id));
        }
        public Task<JunctionResult> UnlinkKeepingProgressAsync(Guid operationId,CancellationToken ct=default)
        {
            if(!operations.TryGetValue(operationId,out var x))return Task.FromResult(Result(false,"",null,operationId));
            if(FailUnlinkOnce){FailUnlinkOnce=false;return Task.FromResult(Result(false,x.Source,x.Target,operationId));}
            operations.Remove(operationId);return Task.FromResult(Result(true,x.Source,x.Target,operationId));
        }
        public Task<JunctionResult> UnlinkLegacyManagedAsync(Guid gameId,Guid saveProfileId,string sourcePath,string targetPath,CancellationToken ct=default)=>Task.FromResult(Result(false,sourcePath,targetPath));
        public Task<IReadOnlyList<JunctionResult>> RecoverIncompleteAsync(CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<JunctionResult>>([]);
        public Task<JunctionResult> CleanupRedundantBackupAsync(Guid id,CancellationToken ct=default)=>VerifyAsync(id,ct);
        public Task<JunctionResult> ReprotectAfterUnlinkAsync(Guid id,CancellationToken ct=default)=>VerifyAsync(id,ct);
        public Task<JunctionResult> RestorePreviousStateAsync(Guid id,CancellationToken ct=default)=>VerifyAsync(id,ct);
        public Task<JunctionResult> CheckLaunchSafetyAsync(Guid id,CancellationToken ct=default)=>Task.FromResult(Result(true,"",null));
        public Task<IReadOnlyList<JunctionResult>> CreatePostSessionSnapshotsAsync(Guid id,CancellationToken ct=default)=>Task.FromResult<IReadOnlyList<JunctionResult>>([]);
        public Task<OperationResult> AnalyzeAsync(string path,CancellationToken ct=default)=>Task.FromResult(new OperationResult(true,FeatureState.Real,"synthetic"));
        public Task<OperationResult> CreateAsync(string a,string b,CancellationToken ct=default)=>AnalyzeAsync(a,ct);
        public Task<OperationResult> ValidateAsync(string a,CancellationToken ct=default)=>AnalyzeAsync(a,ct);
        public Task<OperationResult> RepairAsync(string a,CancellationToken ct=default)=>AnalyzeAsync(a,ct);
        public Task<OperationResult> RemoveAsync(string a,CancellationToken ct=default)=>AnalyzeAsync(a,ct);
        public Task<OperationResult> RollbackAsync(string a,CancellationToken ct=default)=>AnalyzeAsync(a,ct);
    }
}
