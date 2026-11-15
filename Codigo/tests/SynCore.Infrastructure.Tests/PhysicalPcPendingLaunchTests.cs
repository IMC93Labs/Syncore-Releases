using System.Reflection;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class PhysicalPcPendingLaunchTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-physical-pending-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Fact]
    public async Task InitialProtectionStillUploadingAllowsPlayOnlyAfterItsLocalPackageIsSealed()
    {
        var f=await Fixture.Create(root);var upload=new Barrier();f.Network.BeforeUpload=(_,ct)=>upload.Wait(ct);var engine=f.Engine();
        var protection=engine.ProtectInitialAsync(f.Game);await upload.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            var operation=Assert.Single(await f.Repository.GetIncompleteOperationsAsync());Assert.NotNull(operation.LocalSealCompletedUtc);
            var calls=f.Network.Calls;var result=await engine.PrepareForPlayAsync(f.Game);
            Assert.True(result.Success,result.Message);Assert.True(result.CanPlay);Assert.Equal(calls,f.Network.Calls);
            var active=await f.Set();Assert.Equal(CloudEngineState.Playing,active.State);Assert.NotEqual(operation.SessionId,active.ActiveSessionId);Assert.NotNull(active.ActiveSessionId);
            await File.WriteAllTextAsync(f.Save,"B");upload.Release.TrySetResult();Assert.True((await protection.WaitAsync(TimeSpan.FromSeconds(10))).Success);
            Assert.Equal(active.ActiveSessionId,(await f.Set()).ActiveSessionId);Assert.Equal(CloudEngineState.Playing,(await f.Set()).State);Assert.Equal("B",await File.ReadAllTextAsync(f.Save));
        }
        finally{upload.Release.TrySetResult();await protection.WaitAsync(TimeSpan.FromSeconds(10));}
    }

    [Fact]
    public async Task ADelayedRemoteBaseReadContinuesPublishingWithoutRewritingTheNewPlayingSession()
    {
        var f=await Fixture.Create(root);var read=new Barrier();var upload=new Barrier();f.Network.BeforeReadState=ct=>read.Wait(ct);f.Network.BeforeUpload=(_,ct)=>upload.Wait(ct);var engine=f.Engine();
        var protection=engine.ProtectInitialAsync(f.Game);await read.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            Assert.True((await engine.PrepareForPlayLocalAsync(f.Game)).Success);var active=(await f.Set()).ActiveSessionId!.Value;await File.WriteAllTextAsync(f.Save,"B");
            f.Network.BeforeReadState=null;read.Release.TrySetResult();await Task.WhenAny(upload.Entered.Task,protection).WaitAsync(TimeSpan.FromSeconds(10));Assert.False(protection.IsCompleted,"A newer local revision must not abort the older immutable upload.");
            Assert.Equal(CloudEngineState.Playing,(await f.Set()).State);Assert.Equal(active,(await f.Set()).ActiveSessionId);Assert.Equal("B",await File.ReadAllTextAsync(f.Save));
        }
        finally{read.Release.TrySetResult();upload.Release.TrySetResult();await protection.WaitAsync(TimeSpan.FromSeconds(10));}
    }

    [Fact]
    public async Task AnOlderUploadConflictPreservesBothBranchesAndTheNewPlayingSession()
    {
        var f=await Fixture.Create(root);var upload=new Barrier();f.Network.BeforeUpload=(_,ct)=>upload.Wait(ct);var engine=f.Engine();
        var protection=engine.ProtectInitialAsync(f.Game);await upload.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            Assert.True((await engine.PrepareForPlayLocalAsync(f.Game)).Success);var active=(await f.Set()).ActiveSessionId!.Value;await File.WriteAllTextAsync(f.Save,"B");
            var other=Directory.CreateDirectory(Path.Combine(f.Paths.TempDirectory,"other-pc")).FullName;await File.WriteAllTextAsync(Path.Combine(other,"slot.sav"),"C");
            var package=await f.Codec.CreateAsync(other,Path.Combine(f.Paths.TempDirectory,"other.gshpack"),f.Game,CloudIdentity.SaveSetId(f.Game),Guid.NewGuid(),null,Guid.NewGuid());
            var validated=await f.Codec.ValidateAsync(package.LocalPath,f.Game,CloudIdentity.SaveSetId(f.Game));var m=validated.Manifest;
            await f.Network.Inner.PutPackageAsync(package);await f.Network.Inner.PutCommitAsync(new(){CommitId=m.CommitId,ParentCommitId=m.ParentCommitId,PackageId=m.PackageId,PackageHash=validated.PackageHash,ManifestHash=m.ManifestHash,GameId=m.GameId,SaveSetId=m.SaveSetId,DeviceId=m.DeviceId,OperationId=m.OperationId,FileCount=m.FileCount,TotalBytes=m.TotalBytes,CreatedUtc=m.CreatedUtc});
            await f.Network.Inner.WriteStateAsync(new(){GameId=f.Game,SaveSetId=CloudIdentity.SaveSetId(f.Game),CurrentCommitId=m.CommitId,CurrentPackageId=m.PackageId,OperationId=m.OperationId,Sequence=1,UpdatedUtc=DateTimeOffset.UtcNow});
            upload.Release.TrySetResult();var result=await protection.WaitAsync(TimeSpan.FromSeconds(10));Assert.Equal(CloudEngineState.Conflict,result.State);
            Assert.Equal(CloudEngineState.Playing,(await f.Set()).State);Assert.Equal(active,(await f.Set()).ActiveSessionId);Assert.Equal("B",await File.ReadAllTextAsync(f.Save));
            Assert.Single(await f.Repository.GetOpenConflictsAsync(f.Game));Assert.Equal(2,(await f.Network.Inner.ListCommitsAsync(f.Game)).Count);
            Assert.Equal(m.CommitId,(await f.Network.Inner.ReadStateAsync(f.Game))!.CurrentCommitId);Assert.Equal(CloudEngineState.Playing,(await f.Repository.GetSessionAsync(active))!.State);
        }
        finally{upload.Release.TrySetResult();await protection.WaitAsync(TimeSpan.FromSeconds(10));}
    }

    [Theory]
    [InlineData(CloudEngineState.PackagePending)]
    [InlineData(CloudEngineState.Uploading)]
    [InlineData(CloudEngineState.VerifyingRemote)]
    [InlineData(CloudEngineState.Publishing)]
    [InlineData(CloudEngineState.CleanupPending)]
    [InlineData(CloudEngineState.OfflinePending)]
    public async Task FullLaunchPreservesTheSealedUnpublishedGenerationWithoutRemotePreflight(CloudEngineState pending)
    {
        var f=await Fixture.Create(root);var engine=f.Engine();Assert.True((await engine.ProtectInitialAsync(f.Game)).Success);
        Assert.True((await engine.PrepareForPlayLocalAsync(f.Game)).Success);await File.WriteAllTextAsync(f.Save,"B");
        var oldSession=(await f.Set()).ActiveSessionId!.Value;var sealedResult=await engine.SealSessionForBackgroundAsync(f.Game,oldSession);Assert.True(sealedResult.Success);
        var operation=Assert.Single(await f.Repository.GetIncompleteOperationsAsync());var package=(await f.Repository.GetPackageAsync(operation.PackageId!))!;var bytes=await File.ReadAllBytesAsync(package.LocalPath);
        var state=await f.Set();state.State=pending;await f.Repository.UpsertSaveSetAsync(state);var calls=f.Network.Calls;
        var launch=await engine.PrepareForPlayAsync(f.Game);Assert.True(launch.Success,launch.Message);Assert.True(launch.CanPlay);Assert.Equal(calls,f.Network.Calls);
        var active=await f.Set();Assert.Equal(CloudEngineState.Playing,active.State);Assert.NotEqual(oldSession,active.ActiveSessionId);Assert.NotNull(active.ActiveSessionId);
        Assert.Equal(bytes,await File.ReadAllBytesAsync(package.LocalPath));Assert.Equal("B",await File.ReadAllTextAsync(f.Save));
        await engine.ProcessRemoteQueueAsync();Assert.Equal(CloudOperationStage.Completed,(await f.Repository.GetOperationAsync(operation.OperationId))!.Stage);
        Assert.Equal(active.ActiveSessionId,(await f.Set()).ActiveSessionId);Assert.Equal(CloudEngineState.Playing,(await f.Set()).State);
    }

    [Fact]
    public async Task FullLaunchWaitsForAnUnsealedInitialPackageBeforeOpeningANewSession()
    {
        var f=await Fixture.Create(root);var package=new Barrier();var upload=new Barrier();f.Network.BeforeUpload=(_,ct)=>upload.Wait(ct);var engine=f.Engine(new HoldBeforePackage(package));
        var protection=engine.ProtectInitialAsync(f.Game);await package.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));Task<CloudEngineResult>? launch=null;
        try
        {
            Assert.Null(Assert.Single(await f.Repository.GetIncompleteOperationsAsync()).LocalSealCompletedUtc);
            launch=engine.PrepareForPlayAsync(f.Game);Assert.False(launch.IsCompleted);package.Release.TrySetResult();await upload.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var result=await launch.WaitAsync(TimeSpan.FromSeconds(10));Assert.True(result.Success,result.Message);Assert.Equal(CloudEngineState.Playing,(await f.Set()).State);
        }
        finally{package.Release.TrySetResult();upload.Release.TrySetResult();await protection.WaitAsync(TimeSpan.FromSeconds(10));if(launch is not null)try{await launch;}catch(InvalidOperationException){}}
    }

    [Theory]
    [InlineData("offline",false)]
    [InlineData("cancel",false)]
    [InlineData("storage",false)]
    [InlineData("offline",true)]
    [InlineData("cancel",true)]
    [InlineData("storage",true)]
    public async Task AFailureFromAnOlderInitialUploadCannotOverwriteTheNewPlayingSession(string failure,bool sealNewSession)
    {
        var f=await Fixture.Create(root);var upload=new Barrier();using var cancellation=new CancellationTokenSource();
        f.Network.BeforeUpload=async(_,ct)=>{await upload.Wait(ct);if(failure=="offline")throw new HttpRequestException("synthetic offline");if(failure=="storage")throw new IOException("synthetic provider failure");};
        var engine=f.Engine();var protection=engine.ProtectInitialAsync(f.Game,cancellation.Token);await upload.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            var operation=Assert.Single(await f.Repository.GetIncompleteOperationsAsync());Assert.True((await engine.PrepareForPlayLocalAsync(f.Game)).Success);
            var active=(await f.Set()).ActiveSessionId!.Value;await File.WriteAllTextAsync(f.Save,"B");
            if(sealNewSession)Assert.True((await engine.SealSessionForBackgroundAsync(f.Game,active)).Success);
            if(failure=="cancel")cancellation.Cancel();upload.Release.TrySetResult();await protection.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(sealNewSession?CloudEngineState.PackagePending:CloudEngineState.Playing,(await f.Set()).State);Assert.Equal(sealNewSession?(Guid?)null:active,(await f.Set()).ActiveSessionId);Assert.Equal("B",await File.ReadAllTextAsync(f.Save));
            Assert.Equal(sealNewSession?CloudEngineState.PackagePending:CloudEngineState.Playing,(await f.Repository.GetSessionAsync(active))!.State);Assert.DoesNotContain(await f.Repository.GetInterruptedSessionsAsync(),value=>value.SessionId==operation.SessionId);
            Assert.Equal(CloudOperationStage.Interrupted,(await f.Repository.GetOperationAsync(operation.OperationId))!.Stage);
            f.Network.BeforeUpload=null;await engine.ProcessRemoteQueueAsync();Assert.Equal(CloudOperationStage.Completed,(await f.Repository.GetOperationAsync(operation.OperationId))!.Stage);
            if(sealNewSession){await engine.ProcessRemoteQueueAsync();Assert.Empty(await f.Repository.GetIncompleteOperationsAsync());}
            Assert.Equal(sealNewSession?CloudEngineState.Synced:CloudEngineState.Playing,(await f.Set()).State);Assert.Equal(sealNewSession?(Guid?)null:active,(await f.Set()).ActiveSessionId);Assert.Equal("B",await File.ReadAllTextAsync(f.Save));
        }
        finally{upload.Release.TrySetResult();await protection.WaitAsync(TimeSpan.FromSeconds(10));}
    }

    private sealed class Barrier
    {
        public TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously),Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task Wait(CancellationToken ct){Entered.TrySetResult();await Release.Task.WaitAsync(ct);}
    }
    private sealed class HoldBeforePackage(Barrier barrier):ICloudFaultInjector
    {public Task HitAsync(CloudFaultPoint point,Guid operationId,CancellationToken ct=default)=>point==CloudFaultPoint.BeforePackage?barrier.Wait(ct):Task.CompletedTask;}
    public class NetworkProxy:DispatchProxy
    {
        public IImmutableCloudStore Inner=null!;public Func<SavePackageRecord,CancellationToken,Task>? BeforeUpload;public Func<CancellationToken,Task>? BeforeReadState;public int Calls;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            Interlocked.Increment(ref Calls);
            if(method!.Name==nameof(IImmutableCloudStore.PutPackageAsync))return Upload((SavePackageRecord)args![0]!,args.Length>1?(CancellationToken)args[1]!:default);
            if(method.Name==nameof(IImmutableCloudStore.ReadStateAsync))return ReadState((Guid)args![0]!,args.Length>1?(CancellationToken)args[1]!:default);
            try{return method.Invoke(Inner,args);}catch(TargetInvocationException error)when(error.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();throw;}
        }
        private async Task Upload(SavePackageRecord package,CancellationToken ct){if(BeforeUpload is not null)await BeforeUpload(package,ct);await Inner.PutPackageAsync(package,ct);}
        private async Task<RemoteCloudState?> ReadState(Guid game,CancellationToken ct){if(BeforeReadState is not null)await BeforeReadState(ct);return await Inner.ReadStateAsync(game,ct);}
    }
    private sealed record Fixture(AppPaths Paths,CloudStateRepository Repository,SqliteDatabase Database,SavePackageCodec Codec,IImmutableCloudStore Remote,NetworkProxy Network,Guid Game,string Active)
    {
        public string Save=>Path.Combine(Active,"slot.sav");
        public Task<GameSaveSet?> ReadSet()=>Repository.GetSaveSetAsync(Game,Paths.CurrentDeviceId);
        public async Task<GameSaveSet> Set()=>(await ReadSet())!;
        public ResilientCloudEngine Engine(ICloudFaultInjector? fault=null)=>new(Repository,new(Paths),new(),Codec,Remote,Paths,new AuditTrailService(Paths,Database),fault);
        public static async Task<Fixture> Create(string root)
        {
            var paths=new AppPaths(false,Path.Combine(root,Guid.NewGuid().ToString("N")),deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var db=new SqliteDatabase(paths);await db.InitializeAsync();var repository=new CloudStateRepository(db);var codec=new SavePackageCodec();
            var remote=DispatchProxy.Create<IImmutableCloudStore,NetworkProxy>();var network=(NetworkProxy)(object)remote;network.Inner=new FileImmutableCloudStore(Path.Combine(paths.Root,"remote"),codec);var game=Guid.NewGuid();var id=CloudIdentity.SaveSetId(game);var active=Directory.CreateDirectory(Path.Combine(paths.CloudGamesDirectory,game.ToString("N"),"ActiveSave")).FullName;
            await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"A");await repository.UpsertSaveSetAsync(new(){Id=id,GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new(){SaveSetId=id,ActivePath=active,OriginalPath=Path.Combine(paths.Root,"synthetic-original"),Verified=true}]});
            return new(paths,repository,db,codec,remote,network,game,active);
        }
    }
}
