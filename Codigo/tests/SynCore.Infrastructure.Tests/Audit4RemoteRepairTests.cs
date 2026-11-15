using System.Collections;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class Audit4RemoteRepairTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-audit4-remote-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory]
    [InlineData("game")]
    [InlineData("package")]
    [InlineData("parent")]
    public async Task StrongInspectionRejectsIdentityChangedBetweenMetadataAndRevision(string change)
    {
        var f=await Create();
        f.Api.AfterGet=async item=>
        {
            var metadata=new Dictionary<string,string>(item.AppProperties);
            if(change=="parent")await f.Api.Inner.MoveAsync(item.Id,"user-folder",item.Name,metadata);
            else{metadata[change=="game"?"gshGame":"gshPackage"]=Guid.NewGuid().ToString("N");await f.Api.Inner.UpdateMetadataAsync(item.Id,metadata);}
        };
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.InspectPackageAsync(f.Game,f.Package.PackageId));
        Assert.Equal(0,f.Api.Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RevisionAndInspectionRejectPackageMovedOutsideManagedLocation(bool revisionOnly)
    {
        var f=await Create();
        f.Api.BeforeGet=async id=>
        {
            var item=(await f.Api.Inner.GetAsync(id))!;
            await f.Api.Inner.MoveAsync(id,"user-folder",item.Name,item.AppProperties);
        };
        if(revisionOnly)await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.ReadPackageRevisionAsync(f.Game,f.Package.PackageId));
        else await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.InspectPackageAsync(f.Game,f.Package.PackageId));
        Assert.Equal(0,f.Api.Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalSourceChangedAfterValidationNeverReachesConditionalWrite(bool truncate)
    {
        var f=await Create();await f.CorruptPackage();var before=(await f.Store.InspectPackageAsync(f.Game,f.Package.PackageId))!;
        var remote=await f.Api.Inner.DownloadAsync(before.FileId);var original=await File.ReadAllBytesAsync(f.Package.LocalPath);
        f.Api.BeforeDownload=_=>File.WriteAllBytesAsync(f.Package.LocalPath,truncate?original[..^1]:"changed local source"u8.ToArray());
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.RepairCorruptPackageAsync(f.Target(before),f.Package));
        Assert.Equal(0,f.Api.Writes);Assert.Equal(remote,await f.Api.Inner.DownloadAsync(before.FileId));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HistoricalCommitReassignedAfterMetadataReadIsNeverRewritten(bool move)
    {
        var f=await Create();var commit=f.Commit();await f.Repository.UpsertCommitAsync(commit);await f.Store.PutCommitAsync(commit);
        var item=f.Api.Inner.Items.Single(x=>x.AppProperties.GetValueOrDefault("gshType")=="commit");
        await f.Api.Inner.UpdateContentAsync(item.Id,"{"u8.ToArray(),item.MimeType,null);
        f.Api.GetTarget=item.Id;
        f.Api.AfterGet=async snapshot=>
        {
            if(move)await f.Api.Inner.MoveAsync(snapshot.Id,"user-folder",snapshot.Name,snapshot.AppProperties);
            else{var metadata=new Dictionary<string,string>(snapshot.AppProperties){["gshCommit"]="other-commit"};await f.Api.Inner.UpdateMetadataAsync(snapshot.Id,metadata);}
        };
        Assert.False(await f.Store.RepairHistoricalCommitsAsync(f.Game,f.Repository));
        Assert.Equal(0,f.Api.Writes);Assert.Equal("{"u8.ToArray(),await f.Api.Inner.DownloadAsync(item.Id));
        var after=(await f.Api.Inner.GetAsync(item.Id))!;
        if(move)Assert.Equal("user-folder",Assert.Single(after.Parents));else Assert.Equal("other-commit",after.AppProperties["gshCommit"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConditionalRacePreservesWinnerAndConvergesOnlyForExactContent(bool exactWinner)
    {
        var f=await Create();var bytes=await File.ReadAllBytesAsync(f.Package.LocalPath);await f.CorruptPackage();var before=(await f.Store.InspectPackageAsync(f.Game,f.Package.PackageId))!;
        var winner=exactWinner?bytes:"other PC has different bytes"u8.ToArray();
        f.Api.BeforeWrite=async id=>{var item=(await f.Api.Inner.GetAsync(id))!;await f.Api.Inner.UpdateContentAsync(id,winner,item.MimeType,null);};
        var result=await f.Store.RepairCorruptPackageAsync(f.Target(before),f.Package);
        Assert.Equal(exactWinner?CloudPackageRepairStatus.AlreadyHealthy:CloudPackageRepairStatus.StaleTarget,result.Status);
        Assert.Equal(0,f.Api.Writes);Assert.Equal(winner,await f.Api.Inner.DownloadAsync(before.FileId));
    }

    [Fact]
    public async Task LostRepairResponseReconcilesAgainstRealStoreWithoutSecondWrite()
    {
        var f=await Create();await f.CorruptPackage();var observed=(await f.Store.InspectPackageAsync(f.Game,f.Package.PackageId))!;
        var target=f.Target(observed);var identity=new AutoRepairIdentity(f.Game,f.Package.SaveSetId,f.Package.CommitId,null);
        var request=new AutoRepairRequest(Guid.NewGuid(),AutoRepairTargetKind.Current,identity,[new(f.Package.PackageId,identity,f.Package.PackageHash,true,LocalPath:f.Package.LocalPath)],PackageTarget:target);
        var service=new RecoverableCorruptionAutoRepairService(Path.Combine(root,"repair-journal"),new CloudPackageAutoRepairBackend(f.Repository,f.Store));
        f.Api.LoseResponse=true;var result=await service.RepairAsync(request);
        Assert.True(result.AuditCompleted);Assert.False(result.RepairRequired);Assert.Equal(1,f.Api.Writes);
        Assert.Equal(f.Package.PackageHash,Hash(await f.Api.Inner.DownloadAsync(observed.FileId)));
        Assert.True((await service.RepairAsync(request)).AuditCompleted);Assert.Equal(1,f.Api.Writes);
    }

    [Fact]
    public async Task RepeatedChangesDuringInspectionStopAfterThreeAttemptsWithoutWrite()
    {
        var f=await Create();f.Api.RepeatAfterGet=true;
        f.Api.AfterGet=item=>f.Api.Inner.UpdateMetadataAsync(item.Id,item.AppProperties);
        await Assert.ThrowsAsync<IOException>(()=>f.Store.InspectPackageAsync(f.Game,f.Package.PackageId));
        Assert.Equal(3,f.Api.TargetGets);Assert.Equal(0,f.Api.Writes);
    }

    [Fact]
    public async Task ConcurrentLegitimateArchiveReturnsOnlyTheNewConsistentObservation()
    {
        var f=await Create();f.Api.AfterGet=async item=>
        {
            var metadata=new Dictionary<string,string>(item.AppProperties){["gshType"]="orphan-package",["gshArchivedUtc"]=DateTimeOffset.UtcNow.ToString("O")};
            await f.Api.Inner.MoveAsync(item.Id,"recovery",item.Name,metadata);
        };
        var observed=(await f.Store.InspectPackageAsync(f.Game,f.Package.PackageId))!;
        Assert.Equal("orphan-package",observed.Metadata["gshType"]);
        Assert.Equal((await f.Api.Inner.GetAsync(observed.FileId))!.ETag,observed.ETag);
        Assert.Equal(f.Package.PackageHash,observed.Sha256);Assert.Equal(0,f.Api.Writes);
    }

    [Fact]
    public async Task SourceChangesAfterBufferCaptureCannotChangeTheUploadedBytes()
    {
        var f=await Create();var exact=await File.ReadAllBytesAsync(f.Package.LocalPath);await f.CorruptPackage();var before=(await f.Store.InspectPackageAsync(f.Game,f.Package.PackageId))!;
        f.Api.BeforeWrite=_=>File.WriteAllBytesAsync(f.Package.LocalPath,"late unrelated bytes"u8.ToArray());
        Assert.Equal(CloudPackageRepairStatus.Repaired,(await f.Store.RepairCorruptPackageAsync(f.Target(before),f.Package)).Status);
        Assert.Equal(1,f.Api.Writes);Assert.Equal(exact,await f.Api.Inner.DownloadAsync(before.FileId));
    }

    [Fact]
    public async Task DuplicatePhysicalIdentityNeverChoosesOneForRepair()
    {
        var f=await Create();await f.CorruptPackage();var before=(await f.Store.InspectPackageAsync(f.Game,f.Package.PackageId))!;
        var item=(await f.Api.Inner.GetAsync(before.FileId))!;
        await f.Api.Inner.UploadAsync(new(Guid.NewGuid(),"data",item.Name,f.Package.LocalPath,item.MimeType,item.AppProperties));
        await Assert.ThrowsAsync<InvalidDataException>(()=>f.Store.RepairCorruptPackageAsync(f.Target(before),f.Package));
        Assert.Equal(0,f.Api.Writes);Assert.Equal(2,(await f.Api.Inner.ListAsync("data",new Dictionary<string,string>{{"gshPackage",f.Package.PackageId}})).Count);
    }

    [Fact]
    public async Task MetadataOnlyCorruptionStillRepairsExactContentWithoutChangingIdentity()
    {
        var f=await Create();var item=(await f.Api.Inner.GetAsync(f.Api.GetTarget))!;
        var metadata=new Dictionary<string,string>(item.AppProperties){["gshSha256"]=new string('0',64)};
        await f.Api.Inner.UpdateMetadataAsync(item.Id,metadata);var before=(await f.Store.InspectPackageAsync(f.Game,f.Package.PackageId))!;
        var result=await f.Store.RepairCorruptPackageAsync(f.Target(before),f.Package);
        Assert.Equal(CloudPackageRepairStatus.Repaired,result.Status);Assert.Equal(item.Id,result.Observation!.FileId);
        Assert.Equal(f.Package.PackageHash,result.Observation.Metadata["gshSha256"]);Assert.Equal(1,f.Api.Writes);
    }

    private async Task<Fixture> Create()
    {
        var game=Guid.NewGuid();var paths=new AppPaths(false,Path.Combine(root,Guid.NewGuid().ToString("N")),deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();
        var db=new SqliteDatabase(paths);await db.InitializeAsync();var repository=new CloudStateRepository(db);var codec=new SavePackageCodec();
        var active=Directory.CreateDirectory(Path.Combine(paths.TempDirectory,"active")).FullName;await File.WriteAllTextAsync(Path.Combine(active,"slot.sav"),"valuable progress");
        var package=await codec.CreateAsync(active,Path.Combine(paths.CloudPackageDirectory,"exact.gshpack"),game,CloudIdentity.SaveSetId(game),paths.CurrentDeviceId,null,Guid.NewGuid());await repository.UpsertPackageAsync(package);
        var api=DispatchProxy.Create<IGoogleDriveApi,RaceApi>();var proxy=(RaceApi)(object)api;var store=new GoogleDriveImmutableCloudStore(api,null!,codec,paths);
        var field=typeof(GoogleDriveImmutableCloudStore).GetField("cache",BindingFlags.NonPublic|BindingFlags.Instance)!;
        ((IDictionary)field.GetValue(store)!)[game]=Activator.CreateInstance(field.FieldType.GetGenericArguments()[1],new object[]{"data","state","commits","recovery","saves"})!;
        await store.PutPackageAsync(package);proxy.GetTarget=proxy.Inner.Items.Single(x=>x.AppProperties.GetValueOrDefault("gshType")=="package").Id;
        return new(game,package,repository,store,proxy);
    }

    private static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    private sealed record Fixture(Guid Game,SavePackageRecord Package,CloudStateRepository Repository,GoogleDriveImmutableCloudStore Store,RaceApi Api)
    {
        public CloudPackageRepairTarget Target(CloudPackageObservation value)=>new(Game,Package.SaveSetId,Package.PackageId,Package.CommitId,null,Package.PackageHash,Package.Size,value.FileId,value.ETag,value.Sha256);
        public RemoteCommit Commit()=>new(){GameId=Game,SaveSetId=Package.SaveSetId,DeviceId=Package.DeviceId,CommitId=Package.CommitId,PackageId=Package.PackageId,PackageHash=Package.PackageHash,ManifestHash=Package.ManifestHash,OperationId=Package.OperationId};
        public async Task CorruptPackage(){var item=(await Api.Inner.GetAsync(Api.GetTarget))!;var bytes=await Api.Inner.DownloadAsync(item.Id);bytes[bytes.Length/2]^=0x5a;await Api.Inner.UpdateContentAsync(item.Id,bytes,item.MimeType,null);}
    }

    public class RaceApi:DispatchProxy,IGoogleDriveCasApi
    {
        internal FakeGoogleDriveApi Inner{get;}=new();public string GetTarget="";public Func<string,Task>? BeforeGet,BeforeDownload,BeforeWrite;public Func<GoogleDriveItem,Task>? AfterGet;public bool RepeatAfterGet,LoseResponse;public int Writes,TargetGets;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            if(method!.Name==nameof(IGoogleDriveApi.GetAsync)&&args![0] is string id&&id==GetTarget)return GetAsync(id,(CancellationToken)args[1]!);
            if(method.Name==nameof(IGoogleDriveApi.DownloadAsync)&&args![0] is string file&&file==GetTarget)return DownloadAsync(file,(CancellationToken)args[1]!);
            try{return method.Invoke(Inner,args);}catch(TargetInvocationException ex)when(ex.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();throw;}
        }
        private async Task<GoogleDriveItem?> GetAsync(string id,CancellationToken ct)
        {
            TargetGets++;var before=BeforeGet;BeforeGet=null;if(before is not null)await before(id);
            var item=await Inner.GetAsync(id,ct);var after=AfterGet;if(!RepeatAfterGet)AfterGet=null;if(after is not null&&item is not null)await after(item);return item;
        }
        private async Task<byte[]> DownloadAsync(string id,CancellationToken ct){var hook=BeforeDownload;BeforeDownload=null;if(hook is not null)await hook(id);return await Inner.DownloadAsync(id,ct);}
        public async Task<string> ReadETagAsync(string id,CancellationToken ct)=>(await Inner.GetAsync(id,ct))!.ETag!;
        public async Task WriteConditionalAsync(string id,byte[] bytes,IReadOnlyDictionary<string,string> metadata,string etag,CancellationToken ct)
        {
            var hook=BeforeWrite;BeforeWrite=null;if(hook is not null)await hook(id);
            var current=(await Inner.GetAsync(id,ct))!;await Inner.UpdateContentAsync(id,bytes,current.MimeType,etag,ct);await Inner.UpdateMetadataAsync(id,metadata,ct);Writes++;
            if(LoseResponse){LoseResponse=false;throw new HttpRequestException("Synthetic response lost after repair CAS.");}
        }
        public Task<GoogleDriveItem> EnsureStateSlotAsync(string folder,IReadOnlyDictionary<string,string> metadata,CancellationToken ct)=>throw new NotSupportedException();
    }
}
