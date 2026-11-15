using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class CloudCurrentVerificationTests
{
    [Theory]
    [InlineData(null,false)]
    [InlineData(CloudFaultPoint.AfterLocalSwap,false)]
    [InlineData(CloudFaultPoint.AfterLocalCommit,false)]
    [InlineData(null,true)]
    [InlineData(CloudFaultPoint.AfterLocalSwap,true)]
    public async Task RemoteSuccessorRecordsDurableVerifiedPackageAfterApplyAndRestart(CloudFaultPoint? interruption,bool sameContent)
    {
        var f=await CreateAsync();await f.Remote.PutPackageAsync(f.Package);await f.Remote.PutCommitAsync(f.Commit);
        var nextRoot=Directory.CreateDirectory(Path.Combine(f.Paths.Root,"successor")).FullName;await File.WriteAllTextAsync(Path.Combine(nextRoot,"slot.sav"),sameContent?"partida":"partida nueva");
        var next=await f.Codec.CreateAsync(nextRoot,Path.Combine(f.Paths.Root,"successor.gshpack"),f.Game.Id,f.Set.Id,sameContent?f.Package.DeviceId:Guid.NewGuid(),f.Commit.CommitId,Guid.NewGuid());
        var commit=new RemoteCommit{GameId=f.Game.Id,SaveSetId=f.Set.Id,DeviceId=next.DeviceId,CommitId=next.CommitId,ParentCommitId=f.Commit.CommitId,PackageId=next.PackageId,PackageHash=next.PackageHash,ManifestHash=next.ManifestHash,OperationId=next.OperationId};
        await f.Remote.PutPackageAsync(next);await f.Remote.PutCommitAsync(commit);await f.Remote.WriteStateAsync(new RemoteCloudState{GameId=f.Game.Id,SaveSetId=f.Set.Id,CurrentCommitId=next.CommitId,CurrentPackageId=next.PackageId,PreviousCommitId=f.Commit.CommitId,PreviousPackageId=f.Package.PackageId});
        ResilientCloudEngine Engine(ICloudFaultInjector? faults=null)=>new(f.Cloud,new(f.Paths),new(),f.Codec,f.Remote,f.Paths,new AuditTrailService(f.Paths,f.Database),faults);
        var engine=Engine(interruption is {} point?new InterruptAt(point):null);var result=await engine.PrepareForPlayAsync(f.Game.Id);
        if(interruption is not null){Assert.False(result.Success);engine=Engine();await engine.RecoverAsync();}
        else {Assert.True(result.Success);var playing=(await f.Cloud.GetSaveSetAsync(f.Game.Id,f.Paths.CurrentDeviceId))!;Assert.True((await engine.CompleteSessionAsync(f.Game.Id,playing.ActiveSessionId!.Value)).Success);}
        var recorded=await new CloudStateRepository(new SqliteDatabase(f.Paths)).GetPackageAsync(next.PackageId);
        Assert.NotNull(recorded);Assert.True(recorded!.Verified);Assert.True(File.Exists(recorded.LocalPath));Assert.Equal(next.PackageHash,(await f.Codec.ValidateAsync(recorded.LocalPath,f.Game.Id,f.Set.Id)).PackageHash);
        Assert.Empty(await new DurableCloudJournalStore(f.Paths).ReadLocalAppliesAsync());
        Assert.Equal(sameContent?"partida":"partida nueva",await File.ReadAllTextAsync(f.ActiveSave));
        var history=await new ProtectedSaveHistoryStore(Path.Combine(f.Paths.Root,"ProtectedSaveHistory"),f.Codec).ListAsync(f.Game.Id);Assert.Contains(history,v=>v.CommitId==f.Commit.CommitId);
        Assert.Empty(await new CloudCurrentVerificationService(f.Cloud,f.Remote,f.Codec,f.Games,f.Paths).VerifyPendingAsync());
        await engine.RecoverAsync();Assert.Equal(recorded.PackageHash,(await f.Cloud.GetPackageAsync(next.PackageId))!.PackageHash);
    }
    private sealed class InterruptAt(CloudFaultPoint target):ICloudFaultInjector
    {public Task HitAsync(CloudFaultPoint point,Guid operationId,CancellationToken ct=default)=>point==target?Task.FromException(new IOException("Interrupción simulada")):Task.CompletedTask;}

    [Fact] public async Task VerifiedRemoteCurrentIsRecordedAndRestoredWithoutChangingSaves()
    {
        var fixture=await CreateAsync();
        await fixture.Remote.PutPackageAsync(fixture.Package);
        await fixture.Remote.PutCommitAsync(fixture.Commit);
        await fixture.Remote.WriteStateAsync(new RemoteCloudState{GameId=fixture.Game.Id,SaveSetId=fixture.Set.Id,CurrentCommitId=fixture.Commit.CommitId,CurrentPackageId=fixture.Package.PackageId});
        var verifier=new CloudCurrentVerificationService(fixture.Cloud,fixture.Remote,fixture.Codec,fixture.Games,fixture.Paths);
        Assert.True(Assert.Single(await verifier.VerifyPendingAsync()).Verified);
        Assert.Empty(await verifier.VerifyPendingAsync());
        var recorded=await new CloudStateRepository(new SqliteDatabase(fixture.Paths)).GetPackageAsync(fixture.Package.PackageId);
        Assert.True(recorded?.Verified);Assert.Equal(fixture.Package.PackageHash,recorded!.PackageHash);
        Assert.Equal("Todo sincronizado",Assert.Single(await new GameCloudStatusService(fixture.Games,fixture.Installations,new SaveProfileRepository(fixture.Database),fixture.Cloud,fixture.Paths).GetAllAsync()).Overall);
        Assert.Equal("partida",await File.ReadAllTextAsync(fixture.ActiveSave));
    }

    [Fact] public async Task RemoteCurrentMismatchLeavesLocalStateAndPackageRecordUntouched()
    {
        var fixture=await CreateAsync();
        await fixture.Remote.PutPackageAsync(fixture.Package);
        await fixture.Remote.PutCommitAsync(fixture.Commit);
        await fixture.Remote.WriteStateAsync(new RemoteCloudState{GameId=fixture.Game.Id,SaveSetId=fixture.Set.Id,CurrentCommitId="otro-commit",CurrentPackageId=fixture.Package.PackageId});
        var result=Assert.Single(await new CloudCurrentVerificationService(fixture.Cloud,fixture.Remote,fixture.Codec,fixture.Games,fixture.Paths).VerifyPendingAsync());
        Assert.False(result.Verified);Assert.Contains("no coincide",result.Message);
        Assert.Null(await fixture.Cloud.GetPackageAsync(fixture.Package.PackageId));
        Assert.Equal(CloudEngineState.Synced,(await fixture.Cloud.GetSaveSetAsync(fixture.Game.Id,fixture.Paths.CurrentDeviceId))!.State);
        Assert.Equal("partida",await File.ReadAllTextAsync(fixture.ActiveSave));
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task DamagedLocalCacheIsRepairedFromExactRemoteBytesAndPreserved(bool previouslyVerified)
    {
        var f=await CreateAsync();await f.Remote.PutPackageAsync(f.Package);await f.Remote.PutCommitAsync(f.Commit);
        await f.Remote.WriteStateAsync(new RemoteCloudState{GameId=f.Game.Id,SaveSetId=f.Set.Id,CurrentCommitId=f.Commit.CommitId,CurrentPackageId=f.Package.PackageId});
        var cached=Path.Combine(f.Paths.CloudPackageDirectory,f.Package.PackageId+".gshpack");Directory.CreateDirectory(f.Paths.CloudPackageDirectory);
        await File.WriteAllTextAsync(cached,"interrupted cache");
        if(previouslyVerified){f.Package.LocalPath=cached;await f.Cloud.UpsertPackageAsync(f.Package);}
        var verifier=new CloudCurrentVerificationService(f.Cloud,f.Remote,f.Codec,f.Games,f.Paths);
        Assert.True(Assert.Single(await verifier.VerifyPendingAsync()).Verified);
        Assert.Equal(f.Package.PackageHash,(await f.Codec.ValidateAsync(cached,f.Game.Id,f.Set.Id)).PackageHash);
        Assert.Equal("interrupted cache",await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(f.Paths.CloudPackageDirectory,"*.rejected-*"))));
        Assert.Empty(await verifier.VerifyPendingAsync());Assert.Equal("partida",await File.ReadAllTextAsync(f.ActiveSave));
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task InvalidRemoteReplacementNeverOverwritesDamagedLocalEvidence(bool previouslyVerified)
    {
        var f=await CreateAsync();await f.Remote.PutPackageAsync(f.Package);await f.Remote.PutCommitAsync(f.Commit);
        await f.Remote.WriteStateAsync(new RemoteCloudState{GameId=f.Game.Id,SaveSetId=f.Set.Id,CurrentCommitId=f.Commit.CommitId,CurrentPackageId=f.Package.PackageId});
        var cached=Path.Combine(f.Paths.CloudPackageDirectory,f.Package.PackageId+".gshpack");Directory.CreateDirectory(f.Paths.CloudPackageDirectory);await File.WriteAllTextAsync(cached,"local evidence");
        if(previouslyVerified){f.Package.LocalPath=cached;await f.Cloud.UpsertPackageAsync(f.Package);}
        var remotePackage=Path.Combine(Path.GetDirectoryName(f.Paths.Root)!,"remote","Games",f.Game.Id.ToString("N"),"Packages",f.Package.PackageId+".gshpack");await File.WriteAllTextAsync(remotePackage,"remote damaged");
        var result=Assert.Single(await new CloudCurrentVerificationService(f.Cloud,f.Remote,f.Codec,f.Games,f.Paths).VerifyPendingAsync());
        Assert.False(result.Verified);var recorded=await f.Cloud.GetPackageAsync(f.Package.PackageId);
        if(previouslyVerified)Assert.False(recorded!.Verified);else Assert.Null(recorded);
        Assert.NotEqual("Todo sincronizado",Assert.Single(await new GameCloudStatusService(f.Games,f.Installations,new SaveProfileRepository(f.Database),f.Cloud,f.Paths).GetAllAsync()).Overall);
        Assert.Equal("local evidence",await File.ReadAllTextAsync(cached));Assert.Equal("partida",await File.ReadAllTextAsync(f.ActiveSave));
        Assert.Empty(Directory.GetFiles(f.Paths.CloudPackageDirectory,"*.tmp"));
    }

    [Fact] public async Task RestoredCurrentUsesItsContentCommitIdentity()
    {
        var f=await CreateAsync();await f.Remote.PutPackageAsync(f.Package);
        var original=f.Commit.CommitId;f.Commit.CommitId=Guid.NewGuid().ToString("N");f.Commit.ContentCommitId=original;
        f.Set.BaseCommitId=f.Set.CurrentCommitId=f.Commit.CommitId;await f.Cloud.UpsertSaveSetAsync(f.Set);await f.Remote.PutCommitAsync(f.Commit);
        await f.Remote.WriteStateAsync(new RemoteCloudState{GameId=f.Game.Id,SaveSetId=f.Set.Id,CurrentCommitId=f.Commit.CommitId,CurrentPackageId=f.Package.PackageId});
        Assert.True(Assert.Single(await new CloudCurrentVerificationService(f.Cloud,f.Remote,f.Codec,f.Games,f.Paths).VerifyPendingAsync()).Verified);
        Assert.Equal(f.Commit.CommitId,(await f.Cloud.GetPackageAsync(f.Package.PackageId))!.CommitId);
        Assert.Equal(original,(await f.Cloud.GetCommitAsync(f.Commit.CommitId))!.ContentCommitId);
        var operation=new CloudSyncOperation{GameId=f.Game.Id,SaveSetId=f.Set.Id,PackageId=f.Package.PackageId,CommitId=f.Commit.CommitId,Stage=CloudOperationStage.Interrupted};
        await f.Cloud.UpsertOperationAsync(operation);operation.Stage=CloudOperationStage.Completed;
        await new DurableCloudJournalStore(f.Paths).WriteOperationAsync(operation);
        f.Set.State=CloudEngineState.NeedsAttention;await f.Cloud.UpsertSaveSetAsync(f.Set);
        var engine=new ResilientCloudEngine(f.Cloud,new(f.Paths),new(),f.Codec,f.Remote,f.Paths,new AuditTrailService(f.Paths,f.Database));
        Assert.Contains(f.Game.Id,await engine.ReconcileDurableStateAsync());
        Assert.Equal(CloudEngineState.Synced,(await f.Cloud.GetSaveSetAsync(f.Game.Id,f.Paths.CurrentDeviceId))!.State);
        Assert.True((await engine.PrepareForPlayLocalAsync(f.Game.Id)).Success);
        Assert.Equal("partida",await File.ReadAllTextAsync(f.ActiveSave));
    }

    [Theory]
    [InlineData(true,false,"Reparación de nube pendiente")]
    [InlineData(false,true,"Partidas protegidas · Recuperación manual pendiente")]
    [InlineData(true,true,"Reparación de nube pendiente")]
    public async Task PendingRepairNeverReportsEverythingSynchronized(bool remotePending,bool auxiliaryPending,string expected)
    {
        var f=await CreateAsync();await f.Cloud.UpsertPackageAsync(f.Package);
        f.Set.RemoteRepairPending=remotePending;f.Set.ManualRecoveryPending=auxiliaryPending;await f.Cloud.UpsertSaveSetAsync(f.Set);
        var status=new GameCloudStatusService(f.Games,f.Installations,new SaveProfileRepository(f.Database),f.Cloud,f.Paths);
        Assert.Equal(expected,Assert.Single(await status.GetAllAsync()).Overall);
        Assert.Equal("partida",await File.ReadAllTextAsync(f.ActiveSave));
        f.Set.RemoteRepairPending=false;f.Set.ManualRecoveryPending=false;await f.Cloud.UpsertSaveSetAsync(f.Set);
        Assert.Equal("Todo sincronizado",Assert.Single(await status.GetAllAsync()).Overall);
    }

    [Theory] [InlineData(true)] [InlineData(false)]
    public async Task ConnectingSchedulesVerifiedCurrentInBackgroundWithoutTouchingSaves(bool matching)
    {
        var f=await CreateAsync();await f.Remote.PutPackageAsync(f.Package);await f.Remote.PutCommitAsync(f.Commit);
        await f.Remote.WriteStateAsync(new RemoteCloudState{GameId=f.Game.Id,SaveSetId=f.Set.Id,CurrentCommitId=matching?f.Commit.CommitId:"otro-commit",CurrentPackageId=f.Package.PackageId});
        var vm=new SynCore.App.MainViewModel(true);var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
        typeof(SynCore.App.MainViewModel).GetField("googleDrive",flags)!.SetValue(vm,System.Reflection.DispatchProxy.Create<IGoogleDriveAccountService,ConnectedAccountProxy>());
        typeof(SynCore.App.MainViewModel).GetField("currentVerifier",flags)!.SetValue(vm,new CloudCurrentVerificationService(f.Cloud,f.Remote,f.Codec,f.Games,f.Paths));
        typeof(SynCore.App.MainViewModel).GetField("cloudStatus",flags)!.SetValue(vm,new GameCloudStatusService(f.Games,f.Installations,new SaveProfileRepository(f.Database),f.Cloud,f.Paths));
        await (Task)typeof(SynCore.App.MainViewModel).GetMethod("RefreshGoogleDriveStatusAsync",flags)!.Invoke(vm,null)!;
        var work=Assert.IsAssignableFrom<Task<IReadOnlyList<CloudCurrentVerificationResult>>>(typeof(SynCore.App.MainViewModel).GetField("currentVerificationWork",flags)!.GetValue(vm));
        var result=Assert.Single(await work);Assert.Equal(matching,result.Verified);
        var state=Assert.Single(vm.CloudGames);
        if(matching){Assert.Equal("Todo sincronizado",state.Overall);Assert.True((await f.Cloud.GetPackageAsync(f.Package.PackageId))!.Verified);Assert.Empty(await vm.VerifyPendingCloudPackagesAsync());}
        else{Assert.NotEqual("Todo sincronizado",state.Overall);Assert.Contains("no coincide",state.StatusDetails);Assert.Null(await f.Cloud.GetPackageAsync(f.Package.PackageId));}
        Assert.Equal("partida",await File.ReadAllTextAsync(f.ActiveSave));
    }
    public class ConnectedAccountProxy:System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? method,object?[]? args)=>method?.Name==nameof(IGoogleDriveAccountService.GetStatusAsync)
            ? Task.FromResult(new GoogleDriveAccountStatus(GoogleDriveConnectionState.Connected,"Conexión ficticia")) : throw new NotSupportedException();
    }

    private static async Task<Fixture> CreateAsync()
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-current-verification-"+Guid.NewGuid().ToString("N"));
        var paths=new AppPaths(false,root);paths.EnsureDirectories();
        var database=new SqliteDatabase(paths);await database.InitializeAsync();
        var games=new GameRepository(database);var installations=new GameInstallationRepository(database);var cloud=new CloudStateRepository(database);
        var game=new Game{Name="Juego verificado"};await games.UpsertAsync(game);
        var executable=Path.Combine(root,"game.exe");await File.WriteAllBytesAsync(executable,[0x4d,0x5a]);
        await installations.UpsertAsync(new GameInstallation{GameId=game.Id,DeviceId=paths.CurrentDeviceId,IsInstalled=true,ExecutablePath=executable,ExecutableExists=true});
        var active=Directory.CreateDirectory(Path.Combine(root,"active")).FullName;var save=Path.Combine(active,"slot.sav");await File.WriteAllTextAsync(save,"partida");
        var set=new GameSaveSet{Id=CloudIdentity.SaveSetId(game.Id),GameId=game.Id,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.Synced,RemoteProtocolVersion=RemoteProtocolVersion.ResilientPackageV2,LegacyMigrationState=LegacyMigrationState.LegacyUnknown,ResilientActivationVerified=true,HasValidLocalCopy=true,Sources=[new SaveSource{OriginalPath=active,ActivePath=active,Verified=true}]};
        var codec=new SavePackageCodec();var package=await codec.CreateAsync(active,Path.Combine(root,"remote-package.gshpack"),game.Id,set.Id,paths.CurrentDeviceId,null,Guid.NewGuid());
        set.CurrentCommitId=package.CommitId;set.CurrentPackageId=package.PackageId;await cloud.UpsertSaveSetAsync(set);
        var commit=new RemoteCommit{CommitId=package.CommitId,PackageId=package.PackageId,PackageHash=package.PackageHash,ManifestHash=package.ManifestHash,GameId=game.Id,SaveSetId=set.Id,DeviceId=paths.CurrentDeviceId,OperationId=package.OperationId};
        return new(paths,database,games,installations,cloud,codec,new FileImmutableCloudStore(Path.Combine(root,"remote"),codec),game,set,package,commit,save);
    }
    private sealed record Fixture(AppPaths Paths,SqliteDatabase Database,GameRepository Games,GameInstallationRepository Installations,CloudStateRepository Cloud,SavePackageCodec Codec,FileImmutableCloudStore Remote,Game Game,GameSaveSet Set,SavePackageRecord Package,RemoteCommit Commit,string ActiveSave);
}
