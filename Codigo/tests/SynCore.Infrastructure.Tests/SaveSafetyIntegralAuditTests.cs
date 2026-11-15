using System.IO.Compression;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SaveSafetyIntegralAuditTests:IDisposable
{
    private readonly string root=Path.Combine(Environment.GetEnvironmentVariable("GSH_CHAOS_ROOT")??Path.Combine(Path.GetTempPath(),"GameSyncHub_Test"),"SaveSafety","Integral-"+Guid.NewGuid().ToString("N"));

    [Theory]
    [InlineData(CloudFaultPoint.BeforeSnapshot)]
    [InlineData(CloudFaultPoint.AfterSnapshot)]
    [InlineData(CloudFaultPoint.BeforePackage)]
    public async Task SnapshotAndPackageInterruptionsKeepLocalAndRemoteValid(CloudFaultPoint point)
    {
        var game=Guid.NewGuid();var remoteRoot=Path.Combine(root,"remote-"+point);var f=await Fixture.Create(root,"writer-"+point,game,remoteRoot,"A");Assert.True((await f.Engine.PrepareForPlayAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(f.Active,"slot.sav"),"B");var before=Hash(Path.Combine(f.Active,"slot.sav"));var broken=f.EngineWith(new ThrowAt(point));var result=await broken.CompleteSessionAsync(game,f.SessionId);
        Assert.False(result.Success);Assert.Equal(before,Hash(Path.Combine(f.Active,"slot.sav")));var remote=new FileImmutableCloudStore(remoteRoot,new SavePackageCodec());Assert.Null(await remote.ReadStateAsync(game));Assert.Empty(await remote.ListCommitsAsync(game));
    }

    [Theory]
    [InlineData(CloudFaultPoint.BeforeSnapshot)]
    [InlineData(CloudFaultPoint.AfterSnapshot)]
    [InlineData(CloudFaultPoint.BeforePackage)]
    [InlineData(CloudFaultPoint.AfterPackage)]
    [InlineData(CloudFaultPoint.DuringUpload)]
    [InlineData(CloudFaultPoint.AfterUpload)]
    [InlineData(CloudFaultPoint.AfterRemoteVerify)]
    [InlineData(CloudFaultPoint.BeforePublish)]
    [InlineData(CloudFaultPoint.AfterPublish)]
    [InlineData(CloudFaultPoint.BeforeCleanup)]
    public async Task UploadCrashMatrixKeepsOldCurrentUntilVerifiedAndConvergesFromSameImmutablePackage(CloudFaultPoint point)
    {
        var game=Guid.NewGuid();var remoteRoot=Path.Combine(root,"upload-matrix-"+point);var f=await Fixture.Create(root,"upload-matrix-local-"+point,game,remoteRoot,"A");Assert.True((await f.Engine.ProtectInitialAsync(game)).Success);var remote=new FileImmutableCloudStore(remoteRoot,new SavePackageCodec());var old=(await remote.ReadStateAsync(game))!;Assert.True((await f.Engine.PrepareForPlayAsync(game)).Success);await WriteVersionAsync(f.Active,"B");var interrupted=await f.EngineWith(new ThrowAt(point)).CompleteSessionAsync(game,f.SessionId);Assert.False(interrupted.Success);var visible=(await remote.ReadStateAsync(game))!;Assert.True(visible.CurrentCommitId==old.CurrentCommitId||visible.Sequence>old.Sequence);await AssertRemoteReferenceValidAsync(remote,game,visible);
        var restarted=f.EngineWith(new NoCloudFaultInjector());Assert.Contains(await restarted.RecoverAsync(),value=>value.Success);var final=(await remote.ReadStateAsync(game))!;Assert.NotEqual(old.CurrentCommitId,final.CurrentCommitId);Assert.Equal(old.CurrentPackageId,final.PreviousPackageId);await AssertRemoteReferenceValidAsync(remote,game,final);Assert.Equal(VersionHash("B"),TreeHash(f.Active));Assert.Empty(await new CloudStateRepository(f.Database).GetIncompleteOperationsAsync());
    }

    [Theory]
    [InlineData(CloudFaultPoint.DuringDownload)]
    [InlineData(CloudFaultPoint.AfterDownload)]
    [InlineData(CloudFaultPoint.DuringExtraction)]
    [InlineData(CloudFaultPoint.BeforeLocalSwap)]
    [InlineData(CloudFaultPoint.DuringLocalSwap)]
    [InlineData(CloudFaultPoint.AfterLocalSwap)]
    [InlineData(CloudFaultPoint.AfterLocalCommit)]
    [InlineData(CloudFaultPoint.DuringLocalCleanup)]
    public async Task DownloadInterruptionsNeverDamageRemoteCurrentAndLeaveAValidLocalCopy(CloudFaultPoint point)
    {
        var game=Guid.NewGuid();var remoteRoot=Path.Combine(root,"download-"+point);var writer=await Fixture.Create(root,"source-"+point,game,remoteRoot,"A");Assert.True((await writer.Engine.PrepareForPlayAsync(game)).Success);await WriteVersionAsync(writer.Active,"B");Assert.True((await writer.Engine.CompleteSessionAsync(game,writer.SessionId)).Success);var remote=new FileImmutableCloudStore(remoteRoot,new SavePackageCodec());var state=(await remote.ReadStateAsync(game))!;var current=state.CurrentCommitId;
        var reader=await Fixture.Create(root,"reader-"+point,game,remoteRoot,"A");var interrupted=await reader.EngineWith(new ThrowAt(point)).PrepareForPlayAsync(game);Assert.False(interrupted.Success);Assert.Equal(current,(await remote.ReadStateAsync(game))!.CurrentCommitId);foreach(var candidate in Directory.EnumerateDirectories(Path.GetDirectoryName(reader.Active)!,"*",SearchOption.TopDirectoryOnly).Where(path=>(Path.GetFileName(path)=="ActiveSave"||Path.GetFileName(path).StartsWith(".gsh-",StringComparison.Ordinal))&&Directory.EnumerateFiles(path,"*",SearchOption.AllDirectories).Any()))Assert.Contains(TreeHash(candidate),new[]{VersionHash("A"),VersionHash("B")});var restarted=reader.EngineWith(new NoCloudFaultInjector());var recovered=await restarted.RecoverAsync();Assert.Contains(recovered,value=>value.Success);Assert.Equal(VersionHash("B"),TreeHash(reader.Active));Assert.Empty(await new DurableCloudJournalStore(reader.Paths).ReadLocalAppliesAsync());var set=await new CloudStateRepository(reader.Database).GetSaveSetAsync(game,reader.Paths.CurrentDeviceId);Assert.Equal(CloudEngineState.Synced,set!.State);Assert.Equal(current,set.CurrentCommitId);
    }

    [Fact]
    public async Task RecoveryPublishesChangedGameImmediatelyAfterDurableConvergence()
    {
        var game=Guid.NewGuid();var remoteRoot=Path.Combine(root,"recovery-event");var f=await Fixture.Create(root,"event",game,remoteRoot,"A");Assert.True((await f.Engine.PrepareForPlayAsync(game)).Success);await WriteVersionAsync(f.Active,"B");Assert.False((await f.EngineWith(new ThrowAt(CloudFaultPoint.AfterPackage)).CompleteSessionAsync(game,f.SessionId)).Success);IReadOnlyList<Guid>? changed=null;var restarted=f.EngineWith(new NoCloudFaultInjector());restarted.RecoveryStateChanged+=ids=>changed=ids;Assert.Contains(await restarted.RecoverAsync(),value=>value.Success);Assert.NotNull(changed);Assert.Contains(game,changed!);Assert.Equal(VersionHash("B"),TreeHash(f.Active));
    }

    [Fact]
    public async Task SnapshotAndPackageUseTheSameOrderingForMixedCaseSaveNames()
    {
        var game=Guid.NewGuid();var source=Directory.CreateDirectory(Path.Combine(root,"mixed-case")).FullName;Directory.CreateDirectory(Path.Combine(source,"profile"));await File.WriteAllTextAsync(Path.Combine(source,"profile","Player"),"player");await File.WriteAllTextAsync(Path.Combine(source,"profile","cfg.dat"),"cfg");await File.WriteAllTextAsync(Path.Combine(source,"profile","SRDR30000"),"save");var snapshot=await new StableSnapshotService().CreateAsync(source,Path.Combine(root,"mixed-snapshot"),2,TimeSpan.FromMilliseconds(1));var package=await new SavePackageCodec().CreateAsync(snapshot.Path,Path.Combine(root,"mixed.gshpack"),game,CloudIdentity.SaveSetId(game),Guid.NewGuid(),null,Guid.NewGuid());var manifest=(await new SavePackageCodec().ValidateAsync(package.LocalPath,game,CloudIdentity.SaveSetId(game))).Manifest;
        Assert.Equal(snapshot.ContentHash,StableSnapshotService.CalculateManifestContentHash(manifest));
    }

    [Fact]
    public async Task LaterInterruptedCheckpointCannotOverridePreviousTerminalJournal()
    {
        var paths=new AppPaths(false,Path.Combine(root,"terminal-journal"),deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var store=new DurableCloudJournalStore(paths);var operation=new CloudSyncOperation{OperationId=Guid.NewGuid(),GameId=Guid.NewGuid(),SaveSetId=Guid.NewGuid(),Stage=CloudOperationStage.Superseded,Error="preserved"};await store.WriteOperationAsync(operation);operation.Stage=CloudOperationStage.Interrupted;operation.Error="A task was canceled.";await store.WriteOperationAsync(operation);var recovered=await store.ReadOperationAsync(operation.OperationId);
        Assert.NotNull(recovered);Assert.Equal(CloudOperationStage.Superseded,recovered!.Stage);Assert.Equal("preserved",recovered.Error);
    }

    [Fact]
    public async Task InterruptionAfterTerminalPersistNeverRegressesCompletedOperation()
    {
        var game=Guid.NewGuid();var remoteRoot=Path.Combine(root,"post-terminal-remote");var f=await Fixture.Create(root,"post-terminal-local",game,remoteRoot,"A");Assert.True((await f.Engine.ProtectInitialAsync(game)).Success);Assert.True((await f.Engine.PrepareForPlayAsync(game)).Success);await WriteVersionAsync(f.Active,"B");var result=await f.EngineWith(new ThrowAt(CloudFaultPoint.AfterTerminalPersist)).CompleteSessionAsync(game,f.SessionId);Assert.True(result.Success,result.Message);var repository=new CloudStateRepository(f.Database);Assert.Empty(await repository.GetIncompleteOperationsAsync());Assert.Equal(CloudEngineState.Synced,(await repository.GetSaveSetAsync(game,f.Paths.CurrentDeviceId))!.State);await AssertRemoteReferenceValidAsync(new FileImmutableCloudStore(remoteRoot,new SavePackageCodec()),game,(await new FileImmutableCloudStore(remoteRoot,new SavePackageCodec()).ReadStateAsync(game))!);
    }

    [Fact]
    public async Task PreUploadRestartReusesIdenticalMixedCasePackageWithoutFalseSupersede()
    {
        var game=Guid.NewGuid();var remoteRoot=Path.Combine(root,"preupload-real-remote");var f=await Fixture.Create(root,"preupload-real-local",game,remoteRoot,"A");Directory.CreateDirectory(Path.Combine(f.Active,"profile"));await File.WriteAllTextAsync(Path.Combine(f.Active,"profile","Player"),"A-player");await File.WriteAllTextAsync(Path.Combine(f.Active,"profile","cfg.dat"),"A-cfg");Assert.True((await f.Engine.ProtectInitialAsync(game)).Success);Assert.True((await f.Engine.PrepareForPlayAsync(game)).Success);await File.WriteAllTextAsync(Path.Combine(f.Active,"profile","Player"),"B-player");var activeBefore=TreeHash(f.Active);Assert.False((await f.EngineWith(new ThrowAt(CloudFaultPoint.AfterPackage)).CompleteSessionAsync(game,f.SessionId)).Success);var repository=new CloudStateRepository(f.Database);var interrupted=Assert.Single(await repository.GetIncompleteOperationsAsync());Assert.NotNull(interrupted.PackageId);Assert.Contains(await f.EngineWith(new NoCloudFaultInjector()).RecoverAsync(),value=>value.Success&&value.State==CloudEngineState.Synced);var terminal=(await repository.GetOperationAsync(interrupted.OperationId))!;
        Assert.Equal(CloudOperationStage.Completed,terminal.Stage);Assert.Equal(interrupted.PackageId,terminal.PackageId);Assert.Equal(activeBefore,TreeHash(f.Active));Assert.Empty(await repository.GetIncompleteOperationsAsync());Assert.Equal(interrupted.CommitId,(await new FileImmutableCloudStore(remoteRoot,new SavePackageCodec()).ReadStateAsync(game))!.CurrentCommitId);
    }

    [Fact]
    public async Task RepairRecognizesPreviousCompletedJournalAfterCancellationRegression()
    {
        var game=Guid.NewGuid();var remoteRoot=Path.Combine(root,"repair-terminal-remote");var f=await Fixture.Create(root,"repair-terminal-local",game,remoteRoot,"A");Assert.True((await f.Engine.ProtectInitialAsync(game)).Success);Assert.True((await f.Engine.PrepareForPlayAsync(game)).Success);var sessionId=f.SessionId;await WriteVersionAsync(f.Active,"B");Assert.True((await f.Engine.CompleteSessionAsync(game,sessionId)).Success);var journals=new DurableCloudJournalStore(f.Paths);var session=(await journals.ReadSessionAsync(sessionId))!;var repository=new CloudStateRepository(f.Database);var operation=(await repository.GetOperationAsync(session.OperationId!.Value))!;Assert.Equal(CloudOperationStage.Completed,operation.Stage);operation.Stage=CloudOperationStage.Interrupted;operation.Error="The operation was canceled.";await journals.WriteOperationAsync(operation);await repository.UpsertOperationAsync(operation);session.State=CloudEngineState.InterruptedSession;session.WasInterrupted=true;await journals.WriteSessionAsync(session);await repository.UpsertSessionAsync(session);var set=(await repository.GetSaveSetAsync(game,f.Paths.CurrentDeviceId))!;set.State=CloudEngineState.NeedsAttention;set.HasLocalChanges=true;set.ActiveSessionId=session.SessionId;await repository.UpsertSaveSetAsync(set);
        var repaired=await f.Engine.RepairSynchronizationAsync(game);Assert.True(repaired.Success,repaired.Message);Assert.Equal(CloudEngineState.Synced,(await repository.GetSaveSetAsync(game,f.Paths.CurrentDeviceId))!.State);Assert.Empty(await repository.GetIncompleteOperationsAsync());Assert.Empty(await repository.GetInterruptedSessionsAsync());
    }

    [Fact]
    public async Task CorruptCurrentLeavesPreviousValidAndBothInvalidAreRejected()
    {
        var codec=new SavePackageCodec();var game=Guid.NewGuid();var set=Guid.NewGuid();var device=Guid.NewGuid();var aDir=Directory.CreateDirectory(Path.Combine(root,"package-a")).FullName;var bDir=Directory.CreateDirectory(Path.Combine(root,"package-b")).FullName;await File.WriteAllTextAsync(Path.Combine(aDir,"slot.sav"),"A");await File.WriteAllTextAsync(Path.Combine(bDir,"slot.sav"),"B");var a=await codec.CreateAsync(aDir,Path.Combine(root,"Previous.gshpack"),game,set,device,null,Guid.NewGuid());var b=await codec.CreateAsync(bDir,Path.Combine(root,"Current.gshpack"),game,set,device,a.CommitId,Guid.NewGuid());var previousBytes=await File.ReadAllBytesAsync(a.LocalPath);var currentBytes=await File.ReadAllBytesAsync(b.LocalPath);await File.WriteAllBytesAsync(b.LocalPath,currentBytes[..(currentBytes.Length/2)]);await Assert.ThrowsAnyAsync<InvalidDataException>(()=>codec.ValidateAsync(b.LocalPath,game,set));var validPrevious=await codec.ValidateAsync(a.LocalPath,game,set);Assert.Equal(a.PackageHash,validPrevious.PackageHash);Assert.Equal(previousBytes,await File.ReadAllBytesAsync(a.LocalPath));await File.WriteAllBytesAsync(a.LocalPath,previousBytes[..(previousBytes.Length/2)]);await Assert.ThrowsAnyAsync<InvalidDataException>(()=>codec.ValidateAsync(a.LocalPath,game,set));Assert.True(File.Exists(a.LocalPath)&&File.Exists(b.LocalPath));
    }

    [Fact]
    public async Task InconsistentMetadataIsRejectedWithoutChangingPackage()
    {
        var codec=new SavePackageCodec();var game=Guid.NewGuid();var set=Guid.NewGuid();var source=Directory.CreateDirectory(Path.Combine(root,"metadata")).FullName;await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),"VALID");var package=await codec.CreateAsync(source,Path.Combine(root,"metadata.gshpack"),game,set,Guid.NewGuid(),null,Guid.NewGuid());var before=await File.ReadAllBytesAsync(package.LocalPath);using(var zip=ZipFile.Open(package.LocalPath,ZipArchiveMode.Update)){var entry=zip.GetEntry("manifest.json")!;entry.Delete();var replacement=zip.CreateEntry("manifest.json");await using var stream=replacement.Open();await using var writer=new StreamWriter(stream);await writer.WriteAsync("{\"gameId\":\"00000000-0000-0000-0000-000000000000\"}");}await Assert.ThrowsAnyAsync<InvalidDataException>(()=>codec.ValidateAsync(package.LocalPath,game,set));Assert.NotEmpty(before);Assert.True(File.Exists(package.LocalPath));
    }

    private static string Hash(string file)=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)));
    private static async Task WriteVersionAsync(string directory,string version){Directory.CreateDirectory(directory);await File.WriteAllTextAsync(Path.Combine(directory,"slot.sav"),version+"-slot");await File.WriteAllTextAsync(Path.Combine(directory,"profile.bin"),version+"-profile");}
    private static async Task AssertRemoteReferenceValidAsync(IImmutableCloudStore remote,Guid game,RemoteCloudState state){Assert.False(string.IsNullOrWhiteSpace(state.CurrentPackageId));await using var stream=await remote.OpenPackageAsync(game,state.CurrentPackageId!);using var memory=new MemoryStream();await stream.CopyToAsync(memory);Assert.True(memory.Length>0);Assert.Equal('P',(char)memory.GetBuffer()[0]);Assert.Equal('K',(char)memory.GetBuffer()[1]);}
    private static string TreeHash(string directory){var canonical=string.Join("\n",Directory.EnumerateFiles(directory,"*",SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase).Select(file=>Path.GetRelativePath(directory,file).Replace('\\','/')+"|"+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)))));return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(canonical)));}
    private static string VersionHash(string version){var root=Path.Combine(Path.GetTempPath(),"gsh-hash-"+Guid.NewGuid().ToString("N"));try{WriteVersionAsync(root,version).GetAwaiter().GetResult();return TreeHash(root);}finally{try{Directory.Delete(root,true);}catch{}}}
    private sealed class ThrowAt(CloudFaultPoint target):ICloudFaultInjector{private bool thrown;public Task HitAsync(CloudFaultPoint point,Guid operationId,CancellationToken ct=default){if(!thrown&&point==target){thrown=true;throw new IOException("corte sintético "+point);}return Task.CompletedTask;}}
    private sealed record Fixture(AppPaths Paths,SqliteDatabase Database,ResilientCloudEngine Engine,string Active,Guid Game,string RemoteRoot)
    {
        public Guid SessionId=>new CloudStateRepository(Database).GetSaveSetAsync(Game,Paths.CurrentDeviceId).GetAwaiter().GetResult()!.ActiveSessionId!.Value;
        public ResilientCloudEngine EngineWith(ICloudFaultInjector fault)=>new(new CloudStateRepository(Database),new DurableCloudJournalStore(Paths),new StableSnapshotService(),new SavePackageCodec(),new FileImmutableCloudStore(RemoteRoot,new SavePackageCodec()),Paths,new AuditTrailService(Paths,Database),fault);
        public static async Task<Fixture> Create(string root,string name,Guid game,string remoteRoot,string content){var paths=new AppPaths(false,Path.Combine(root,name),deviceIdOverride:Guid.NewGuid());var db=new SqliteDatabase(paths);await db.InitializeAsync();var active=Directory.CreateDirectory(Path.Combine(paths.CloudGamesDirectory,game.ToString("N"),"ActiveSave")).FullName;await WriteVersionAsync(active,content);await new CloudStateRepository(db).UpsertSaveSetAsync(new GameSaveSet{Id=CloudIdentity.SaveSetId(game),GameId=game,DeviceId=paths.CurrentDeviceId,State=CloudEngineState.LocalReady,HasValidLocalCopy=true,Sources=[new SaveSource{SaveSetId=CloudIdentity.SaveSetId(game),ActivePath=active,OriginalPath=active,Verified=true}]});var engine=new ResilientCloudEngine(new CloudStateRepository(db),new DurableCloudJournalStore(paths),new StableSnapshotService(),new SavePackageCodec(),new FileImmutableCloudStore(remoteRoot,new SavePackageCodec()),paths,new AuditTrailService(paths,db));return new(paths,db,engine,active,game,remoteRoot);}
    }
    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}
}
