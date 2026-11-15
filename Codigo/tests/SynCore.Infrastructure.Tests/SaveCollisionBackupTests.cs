using System.Security.Cryptography;
using System.Text;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SaveCollisionBackupTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "SynCore-Collision-" + Guid.NewGuid().ToString("N"));
    private readonly Guid game = Guid.NewGuid(), set = Guid.NewGuid();
    private readonly CollisionDrive api = new();
    private SaveCollisionBackupStore Store => new(Path.Combine(root, "vault"));
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
    private static string Sha(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
    private async Task<SaveCollisionCandidate> Add(string name, string bytes, string relative)
    {
        Directory.CreateDirectory(root); var file = Path.Combine(root, Guid.NewGuid().ToString("N")); await File.WriteAllTextAsync(file, bytes);
        var item = await api.Inner.UploadAsync(new(Guid.NewGuid(), "aux-parent", name, file, "application/octet-stream", new Dictionary<string,string> { ["gshGame"] = game.ToString("N"), ["gshType"] = "manual-recovery-file", ["gshSha256"] = Sha(bytes), ["gshRelative"] = relative }));
        return new(item, relative);
    }
    private async Task<SaveCollisionCandidate[]> Pair(string second = "second") => [await Add("data.es3", "first", "Anterior/remote/data.es3"), await Add("Data.es3", second, "Anterior/remote/Data.es3")];
    private Task<SaveCollisionBackup> Preserve(SaveCollisionCandidate[] pair) => Store.PreserveAsync(game, set, "aux-root", pair, api);

    [Fact] public async Task DetectsWindowsCaseTrailingDotAndReservedNames()
    {
        var pair = await Pair(); Assert.Single(SaveCollisionBackupStore.Detect(pair));
        Assert.Single(SaveCollisionBackupStore.Detect([pair[0] with { RelativePath = "remote/data.es3" }, pair[1] with { RelativePath = "remote/data.es3. " }]));
        Assert.Single(SaveCollisionBackupStore.Detect([pair[0] with { RelativePath = "remote/CON.sav" }]));
        Assert.Empty(SaveCollisionBackupStore.Detect([pair[0]]));
    }
    [Fact] public async Task PreservesDifferentVariantsWithCompleteProvenanceWithoutRemoteMutations()
    {
        var pair = await Pair(); var backup = await Preserve(pair);
        Assert.True(backup.DecisionRequired); Assert.Equal(2, backup.Variants.Length);
        Assert.Equal(2, backup.Variants.Select(v => v.BackupId).Distinct().Count());
        foreach (var candidate in pair)
        {
            var v = backup.Variants.Single(v => v.Original.Id == candidate.Item.Id);
            Assert.Equal(candidate.RelativePath, v.RelativePath); Assert.Equal(candidate.Item.Version, v.Original.Version); Assert.Equal(candidate.Item.Name, v.Original.Name); Assert.NotEmpty(v.SourceETag);
            Assert.Equal(candidate.Item, await api.Inner.GetAsync(candidate.Item.Id));
            Assert.Equal(v.Sha256, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(root,"vault",backup.Id,v.BackupId+".bin")))));
        }
    }
    [Fact] public async Task RestartAndRepeatedChecksDoNotCreateDuplicateBackupsOrDownloads()
    {
        var pair = await Pair(); var first = await Preserve(pair); var reads = api.Downloads;
        var again = await Preserve(pair.Reverse().ToArray());
        Assert.Equal(first.Id, again.Id); Assert.Equal(reads, api.Downloads);
        Assert.Single(Directory.GetDirectories(Path.Combine(root, "vault")));
        Assert.Equal(2, Directory.GetFiles(Path.Combine(root, "vault", first.Id), "*.bin").Length);
    }
    [Fact] public async Task InterruptionNeverPublishesPartialGroupAndRestartResumes()
    {
        var pair = await Pair(); api.FailDownloadAt = 2;
        await Assert.ThrowsAsync<HttpRequestException>(() => Preserve(pair));
        Assert.DoesNotContain(Directory.GetDirectories(Path.Combine(root,"vault")), p => !p.EndsWith(".pending"));
        Assert.Single(Directory.GetFiles(Path.Combine(root,"vault"),"*.bin",SearchOption.AllDirectories));
        var pending=Assert.Single(Directory.GetDirectories(Path.Combine(root,"vault"),"*.pending"));
        await File.WriteAllTextAsync(Path.Combine(pending,new string('A',64)+".bin.tmp-"+Guid.NewGuid().ToString("N")),"unfinished write from crash");
        api.FailDownloadAt = 0; var backup = await Preserve(pair);
        Assert.Equal(2, backup.Variants.Length); Assert.Empty(Directory.GetDirectories(Path.Combine(root,"vault"),"*.pending"));
        Assert.Equal(3,Directory.GetFiles(Path.Combine(root,"vault",backup.Id)).Length);
        Assert.Equal(2, api.Inner.Items.Count);
    }
    [Fact] public async Task SourceChangeDuringReadPreventsCommit()
    {
        var pair = await Pair(); api.ChangeOnDownload = true;
        await Assert.ThrowsAsync<InvalidDataException>(() => Preserve(pair));
        Assert.Empty(Directory.GetFiles(Path.Combine(root,"vault"),"manifest.json",SearchOption.AllDirectories));
    }
    [Fact] public async Task CanonicalMetadataOrderDoesNotCreateAnotherGeneration()
    {
        var pair=await Pair();var first=await Preserve(pair);var count=api.Downloads;
        var reordered=pair.Select(c=>c with { Item=c.Item with { AppProperties=c.Item.AppProperties.Reverse().ToDictionary(p=>p.Key,p=>p.Value) } }).ToArray();
        Assert.Equal(first.Id,(await Preserve(reordered)).Id);Assert.Equal(count,api.Downloads);
    }
    [Fact] public async Task CancellationLeavesNoPublishedBackupAndRetryIsSafe()
    {
        var pair=await Pair();using var cancel=new CancellationTokenSource();cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>Store.PreserveAsync(game,set,"aux-root",pair,api,cancel.Token));
        Assert.Empty(Directory.GetFiles(Path.Combine(root,"vault"),"manifest.json",SearchOption.AllDirectories));
        Assert.Equal(2,(await Preserve(pair)).Variants.Length);
    }
    [Fact] public async Task IncorrectHashAndForeignIdentityAreNeverAdopted()
    {
        var pair = await Pair(); var bad = pair[0] with { Item = pair[0].Item with { AppProperties = new Dictionary<string,string>(pair[0].Item.AppProperties) { ["gshGame"] = Guid.NewGuid().ToString("N") } } };
        await Assert.ThrowsAsync<InvalidDataException>(() => Preserve([bad, pair[1]]));
        var p = new Dictionary<string,string>(pair[0].Item.AppProperties) { ["gshSha256"] = new string('0',64) }; await api.Inner.UpdateMetadataAsync(pair[0].Item.Id,p);
        pair[0] = pair[0] with { Item = (await api.Inner.GetAsync(pair[0].Item.Id))! };
        await Assert.ThrowsAsync<InvalidDataException>(() => Preserve(pair));
    }
    [Fact] public async Task EqualContentStillPreservesBothIdentitiesWithoutPendingWinner()
    {
        var backup = await Preserve(await Pair("first")); Assert.False(backup.DecisionRequired); Assert.Equal(2, backup.Variants.Length);
    }
    [Fact] public async Task CorruptBackupIsNotSilentlyReplacedAfterRestart()
    {
        var pair = await Pair(); var backup = await Preserve(pair);
        await File.WriteAllTextAsync(Path.Combine(root,"vault",backup.Id,backup.Variants[0].BackupId+".bin"),"tampered");
        await Assert.ThrowsAsync<InvalidDataException>(() => Preserve(pair));
        Assert.Equal("tampered",await File.ReadAllTextAsync(Path.Combine(root,"vault",backup.Id,backup.Variants[0].BackupId+".bin")));
    }
    private async Task<(SavePackageRecord Package, RemoteCloudState Head)> VerifiedRevision(string content)
    {
        var source = Directory.CreateDirectory(Path.Combine(root, "revision-"+Guid.NewGuid().ToString("N"))).FullName;
        Directory.CreateDirectory(Path.Combine(source, "remote")); await File.WriteAllTextAsync(Path.Combine(source,"remote","data.es3"),content);
        var p = await new SavePackageCodec().CreateAsync(source,Path.Combine(root,Guid.NewGuid()+".gshpack"),game,set,Guid.NewGuid(),null,Guid.NewGuid());
        return (p,new RemoteCloudState { GameId=game,SaveSetId=set,CurrentCommitId=p.CommitId,CurrentPackageId=p.PackageId });
    }
    [Fact] public async Task VerifiedCurrentRevisionRecoversExactVariantIntoEmptyDestination()
    {
        var b = await Preserve(await Pair()); var p = await VerifiedRevision("second"); var destination = Path.Combine(root,"restored");
        var result = await Store.RecoverFromVerifiedPackageAsync(b.Id,game,set,p.Package.LocalPath,p.Head,"remote/data.es3",destination);
        Assert.True(result.Restored); Assert.Equal("second",await File.ReadAllTextAsync(Path.Combine(destination,"remote","data.es3")));
        Assert.Equal(2,(await Store.ReadAsync(b.Id,game,set)).Variants.Length);
        Assert.True((await Store.RecoverFromVerifiedPackageAsync(b.Id,game,set,p.Package.LocalPath,p.Head,"remote/data.es3",destination)).Restored);
        Assert.Single(Directory.GetFiles(destination,"*",SearchOption.AllDirectories));
    }
    [Fact] public async Task UnknownRevisionAndDifferentExistingDestinationRemainPending()
    {
        var b = await Preserve(await Pair()); var p = await VerifiedRevision("third"); var destination = Path.Combine(root,"restored");
        Assert.False((await Store.RecoverFromVerifiedPackageAsync(b.Id,game,set,p.Package.LocalPath,p.Head,"remote/data.es3",destination)).Restored);
        Assert.False(Directory.Exists(destination));
        p = await VerifiedRevision("second"); Directory.CreateDirectory(Path.Combine(destination,"remote")); await File.WriteAllTextAsync(Path.Combine(destination,"remote","data.es3"),"user-save");
        Assert.False((await Store.RecoverFromVerifiedPackageAsync(b.Id,game,set,p.Package.LocalPath,p.Head,"remote/data.es3",destination)).Restored);
        Assert.Equal("user-save",await File.ReadAllTextAsync(Path.Combine(destination,"remote","data.es3")));
        p.Head.CurrentCommitId = Guid.NewGuid().ToString("N");
        Assert.False((await Store.RecoverFromVerifiedPackageAsync(b.Id,game,set,p.Package.LocalPath,p.Head,"remote/data.es3",Path.Combine(root,"other"))).Restored);
    }
    [Theory]
    [InlineData("Fixture Alpha", "data.es3", "Data.es3")]
    [InlineData("Fixture Beta", "slot.sav", "Slot.sav")]
    [InlineData("Fixture Gamma", "profile.dat", "Profile.dat")]
    public async Task ManualRecoveryIntegrationPreservesCollisionBeforeAnyMetadataMutation(string gameName, string firstName, string secondName)
    {
        var paths = new AppPaths(false,root); var credentials = new MemoryCredentialStore();
        var driveRoot = await api.Inner.CreateFolderAsync("root",gameName,new Dictionary<string,string>());
        await credentials.SaveCredentialAsync(new(){RootFolderId=driveRoot.Id,AccountId="fixture",RefreshToken="fixture"});
        var source=Directory.CreateDirectory(Path.Combine(root,"source")).FullName;await File.WriteAllTextAsync(Path.Combine(source,firstName),"first");
        var snapshot=new ManualRecoverySnapshot(game,set,gameName,source,source,"Save","%APPDATA%",Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Recovery","current","previous");
        var cloud=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);await cloud.PublishManualRecoveryAsync(snapshot);
        var existing=api.Inner.Items.Single(i=>i.Name==firstName&&i.AppProperties.GetValueOrDefault("gshRelative")!.StartsWith("Anterior/"));
        var other=Path.Combine(root,"other.bin");await File.WriteAllTextAsync(other,"second");
        await api.Inner.UploadAsync(new(Guid.NewGuid(),existing.Parents[0],secondName,other,"application/octet-stream",new Dictionary<string,string>(existing.AppProperties){["gshRelative"]=existing.AppProperties["gshRelative"].Replace(firstName,secondName),["gshSha256"]=Sha("second")}));
        var before=api.Inner.Items.Count;
        var error=await Assert.ThrowsAsync<InvalidDataException>(()=>cloud.PrepareManualRecoveryAsync(snapshot));
        Assert.Contains("CollisionBackups",error.Message); Assert.Equal(before,api.Inner.Items.Count);
        Assert.Single(Directory.GetDirectories(Path.Combine(paths.Root,"CollisionBackups")));
        var secondError=await Assert.ThrowsAsync<InvalidDataException>(()=>cloud.PrepareManualRecoveryAsync(snapshot));
        Assert.Equal(error.Message,secondError.Message);Assert.Single(Directory.GetDirectories(Path.Combine(paths.Root,"CollisionBackups")));
        var healthy=snapshot with { GameId=Guid.NewGuid(),SaveSetId=Guid.NewGuid() };
        await cloud.PublishManualRecoveryAsync(healthy);
        Assert.True(await cloud.IsManualRecoveryCurrentAsync(healthy.GameId,"current","previous"));
        Assert.NotNull(await api.Inner.GetAsync(existing.Id));
    }

    private async Task<(GoogleDriveImmutableCloudStore Cloud,ManualRecoverySnapshot Snapshot,AppPaths Paths,MemoryCredentialStore Credentials,GoogleDriveItem OldRoot,GoogleDriveItem[] OldItems)> RebuildFixture(string name)
    {
        var paths=new AppPaths(false,root);var credentials=new MemoryCredentialStore();
        var driveRoot=await api.Inner.CreateFolderAsync("root",name,new Dictionary<string,string>());
        await credentials.SaveCredentialAsync(new(){RootFolderId=driveRoot.Id,AccountId="fixture",RefreshToken="fixture"});
        var current=Directory.CreateDirectory(Path.Combine(root,"current")).FullName;var previous=Directory.CreateDirectory(Path.Combine(root,"previous")).FullName;
        await File.WriteAllTextAsync(Path.Combine(current,"slot.sav"),"current-progress");await File.WriteAllTextAsync(Path.Combine(previous,"slot.sav"),"previous-progress");
        var cloud=new GoogleDriveImmutableCloudStore(api,credentials,new SavePackageCodec(),paths);
        var old=new ManualRecoverySnapshot(game,set,name,previous,previous,"Save","%APPDATA%",root,"Recovery","old-current","old-previous",PortablePath:"%APPDATA%\\Save");
        await cloud.PublishManualRecoveryAsync(old);
        var oldRoot=api.Inner.Items.Single(i=>i.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");
        var existing=api.Inner.Items.Single(i=>i.Name=="slot.sav"&&i.AppProperties.GetValueOrDefault("gshRelative")!.StartsWith("Anterior/"));
        var other=Path.Combine(root,"variant.bin");await File.WriteAllTextAsync(other,"historical-alternative");
        await api.Inner.UploadAsync(new(Guid.NewGuid(),existing.Parents[0],"Slot.sav",other,"application/octet-stream",new Dictionary<string,string>(existing.AppProperties){["gshRelative"]=existing.AppProperties["gshRelative"].Replace("slot.sav","Slot.sav"),["gshSha256"]=Sha("historical-alternative")}));
        var oldItems=api.Inner.Items.Where(i=>i.AppProperties.GetValueOrDefault("gshType") is "manual-recovery-file" or "manual-recovery-folder").ToArray();
        var codec=new SavePackageCodec();var before=await codec.CreateAsync(previous,Path.Combine(root,"previous.gshpack"),game,set,paths.CurrentDeviceId,null,Guid.NewGuid());
        var now=await codec.CreateAsync(current,Path.Combine(root,"current.gshpack"),game,set,paths.CurrentDeviceId,before.CommitId,Guid.NewGuid());
        await cloud.PutPackageAsync(before);await cloud.PutPackageAsync(now);
        await cloud.WriteStateAsync(new(){GameId=game,SaveSetId=set,CurrentPackageId=now.PackageId,CurrentCommitId=now.CommitId,PreviousPackageId=before.PackageId,PreviousCommitId=before.CommitId,OperationId=Guid.NewGuid()});
        api.AllowArchive=true;
        return(cloud,old with{CurrentSource=current,PreviousSource=previous,CurrentPackageId=now.PackageId,PreviousPackageId=before.PackageId},paths,credentials,oldRoot,oldItems);
    }
    [Theory]
    [InlineData("Fictitious Alpha")]
    [InlineData("Fictitious Beta")]
    [InlineData("Fictitious Gamma")]
    public async Task PublishedExactPackagesRebuildAuxiliaryAndKeepEveryHistoricalItem(string name)
    {
        var f=await RebuildFixture(name);await f.Cloud.PublishManualRecoveryAsync(f.Snapshot);
        Assert.True(api.ArchiveWasScoped); // Existing transfer progress keeps the cloud watchdog informed.
        Assert.True(await f.Cloud.IsManualRecoveryCurrentAsync(game,f.Snapshot.CurrentPackageId!,f.Snapshot.PreviousPackageId,f.Snapshot.PortablePath));
        Assert.Equal("manual-recovery-archive",(await api.Inner.GetAsync(f.OldRoot.Id))!.AppProperties["gshType"]);
        foreach(var original in f.OldItems)Assert.Equal(original,await api.Inner.GetAsync(original.Id));
        Assert.Equal("current-progress",await File.ReadAllTextAsync(Path.Combine(f.Snapshot.CurrentSource,"slot.sav")));
        var count=api.Inner.Items.Count;
        var restarted=new GoogleDriveImmutableCloudStore(api,f.Credentials,new SavePackageCodec(),f.Paths);
        await restarted.PublishManualRecoveryAsync(f.Snapshot);await restarted.PublishManualRecoveryAsync(f.Snapshot);
        Assert.Equal(count,api.Inner.Items.Count);
        Assert.Single(api.Inner.Items,i=>i.AppProperties.GetValueOrDefault("gshType")=="manual-recovery");
        Assert.Single(Directory.GetDirectories(Path.Combine(f.Paths.Root,"CollisionBackups")));
    }
    [Fact] public async Task RebuildRefusesChangedLocalSourceWithoutArchivingOriginal()
    {
        var f=await RebuildFixture("changed-source");await File.WriteAllTextAsync(Path.Combine(f.Snapshot.CurrentSource,"slot.sav"),"unpublished-progress");
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Cloud.PublishManualRecoveryAsync(f.Snapshot));
        Assert.Equal(f.OldRoot,await api.Inner.GetAsync(f.OldRoot.Id));
        Assert.Equal("unpublished-progress",await File.ReadAllTextAsync(Path.Combine(f.Snapshot.CurrentSource,"slot.sav")));
    }
    [Fact] public async Task RebuildRequiresExactPublishedHead()
    {
        var f=await RebuildFixture("wrong-head");
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Cloud.PublishManualRecoveryAsync(f.Snapshot with{CurrentPackageId="not-published"}));
        Assert.Equal(f.OldRoot,await api.Inner.GetAsync(f.OldRoot.Id));
    }
    [Fact] public async Task FailedPromotionRollsBackRootIdentityAndRestartResumesSameStaging()
    {
        var f=await RebuildFixture("rollback");api.FailAfterArchive=true;
        await Assert.ThrowsAsync<HttpRequestException>(()=>f.Cloud.PublishManualRecoveryAsync(f.Snapshot));
        Assert.Equal("manual-recovery",(await api.Inner.GetAsync(f.OldRoot.Id))!.AppProperties["gshType"]);
        var stage=Assert.Single(api.Inner.Items,i=>i.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-staging");
        var restarted=new GoogleDriveImmutableCloudStore(api,f.Credentials,new SavePackageCodec(),f.Paths);await restarted.PublishManualRecoveryAsync(f.Snapshot);
        Assert.Equal("manual-recovery",(await api.Inner.GetAsync(stage.Id))!.AppProperties["gshType"]);
        foreach(var original in f.OldItems)Assert.Equal(original,await api.Inner.GetAsync(original.Id));
    }
    [Fact] public async Task InterruptionAfterArchivalResumesWithoutAnotherTreeOrLostFiles()
    {
        var f=await RebuildFixture("interruption");api.CancelAfterArchive=true;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>f.Cloud.PublishManualRecoveryAsync(f.Snapshot));
        Assert.Equal("manual-recovery-archive",(await api.Inner.GetAsync(f.OldRoot.Id))!.AppProperties["gshType"]);
        var stage=Assert.Single(api.Inner.Items,i=>i.AppProperties.GetValueOrDefault("gshType")=="manual-recovery-staging");
        var restarted=new GoogleDriveImmutableCloudStore(api,f.Credentials,new SavePackageCodec(),f.Paths);await restarted.PublishManualRecoveryAsync(f.Snapshot);
        Assert.Equal("manual-recovery",(await api.Inner.GetAsync(stage.Id))!.AppProperties["gshType"]);
        foreach(var original in f.OldItems)Assert.Equal(original,await api.Inner.GetAsync(original.Id));
    }
    [Fact] public async Task ConcurrentRootChangeStopsAtCasWithoutOverwritingIt()
    {
        var f=await RebuildFixture("concurrent");api.ChangeBeforeArchive=true;
        await Assert.ThrowsAsync<GoogleDriveApiException>(()=>f.Cloud.PublishManualRecoveryAsync(f.Snapshot));
        var rootItem=(await api.Inner.GetAsync(f.OldRoot.Id))!;Assert.Equal("changed",rootItem.AppProperties["external"]);Assert.Equal("manual-recovery",rootItem.AppProperties["gshType"]);
        foreach(var original in f.OldItems)Assert.Equal(original,await api.Inner.GetAsync(original.Id));
    }
    private sealed class CollisionDrive : IGoogleDriveApi, IGoogleDriveConditionalMetadataApi,IGoogleDriveTransferScopeApi
    {
        public FakeGoogleDriveApi Inner { get; } = new(); public int Downloads,FailDownloadAt; public bool ChangeOnDownload;
        public async Task<byte[]> DownloadAsync(string id,CancellationToken ct=default) { if (++Downloads==FailDownloadAt) throw new HttpRequestException("interrupted"); var b=await Inner.DownloadAsync(id,ct);if(ChangeOnDownload){ChangeOnDownload=false;var i=(await Inner.GetAsync(id,ct))!;await Inner.UpdateMetadataAsync(id,new Dictionary<string,string>(i.AppProperties){["edit"]="concurrent"},ct);}return b; }
        public async Task<string> ReadETagAsync(string id,CancellationToken ct) => (await Inner.GetAsync(id,ct))!.ETag!;
        public bool AllowArchive,FailAfterArchive,ChangeBeforeArchive,CancelAfterArchive,ArchiveWasScoped;
        private int scopeDepth;
        IDisposable IGoogleDriveTransferScopeApi.EnterTransferScope(Guid operation,Guid game,string name){scopeDepth++;return new Scope(()=>scopeDepth--);}
        private sealed class Scope(Action dispose):IDisposable{public void Dispose()=>dispose();}
        public async Task PatchMetadataConditionalAsync(string id,IReadOnlyDictionary<string,string?> p,string etag,CancellationToken ct)
        {
            if(!AllowArchive)throw new InvalidOperationException("Collision preservation must never mutate remote metadata");
            if(p.GetValueOrDefault("gshType")=="manual-recovery-archive")ArchiveWasScoped=scopeDepth>0;
            if(ChangeBeforeArchive){ChangeBeforeArchive=false;await Inner.UpdateMetadataAsync(id,new Dictionary<string,string>((await Inner.GetAsync(id,ct))!.AppProperties){["external"]="changed"},ct);}
            var item=(await Inner.GetAsync(id,ct))!;
            if(item.ETag!=etag)throw new GoogleDriveApiException(SaveSyncErrorCode.GenerationMismatch,"CAS conflict",System.Net.HttpStatusCode.PreconditionFailed);
            var props=new Dictionary<string,string>(item.AppProperties);foreach(var pair in p){if(pair.Value is null)props.Remove(pair.Key);else props[pair.Key]=pair.Value;}
            await Inner.UpdateMetadataAsync(id,props,ct);
            if(CancelAfterArchive&&p.GetValueOrDefault("gshType")=="manual-recovery-archive"){CancelAfterArchive=false;throw new OperationCanceledException("Simulated process interruption after durable archival");}
            if(FailAfterArchive&&p.GetValueOrDefault("gshType")=="manual-recovery-archive"){FailAfterArchive=false;Inner.FailNextMove();}
        }
        public Task<GoogleDriveIdentity> GetIdentityAsync(CancellationToken ct=default)=>Inner.GetIdentityAsync(ct);
        public Task<GoogleDriveItem?> GetAsync(string id,CancellationToken ct=default)=>Inner.GetAsync(id,ct);
        public Task<IReadOnlyList<GoogleDriveItem>> ListAsync(string? parent,IReadOnlyDictionary<string,string> p,CancellationToken ct=default)=>Inner.ListAsync(parent,p,ct);
        public Task<GoogleDriveItem> CreateFolderAsync(string p,string n,IReadOnlyDictionary<string,string> a,CancellationToken ct=default)=>Inner.CreateFolderAsync(p,n,a,ct);
        public Task<GoogleDriveItem> UploadAsync(GoogleDriveUploadRequest r,CancellationToken ct=default)=>Inner.UploadAsync(r,ct);
        public Task DeleteAsync(string id,CancellationToken ct=default)=>Inner.DeleteAsync(id,ct);
        public Task<GoogleDriveItem> UpdateContentAsync(string id,ReadOnlyMemory<byte> b,string m,string? e,CancellationToken ct=default)=>Inner.UpdateContentAsync(id,b,m,e,ct);
        public Task<GoogleDriveItem> UpdateMetadataAsync(string id,IReadOnlyDictionary<string,string> p,CancellationToken ct=default)=>Inner.UpdateMetadataAsync(id,p,ct);
        public Task<GoogleDriveItem> MoveAsync(string id,string p,string n,IReadOnlyDictionary<string,string> a,CancellationToken ct=default)=>Inner.MoveAsync(id,p,n,a,ct);
    }
}

