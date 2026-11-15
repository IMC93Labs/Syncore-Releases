using System.Collections;
using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class FinalAuditRecoveryTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-final-recovery-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExactLocalPackageReappearingAfterRestartResumesWithoutFreshDetection(bool persistedUnavailableSource)
    {
        var f=await Create();File.Delete(f.Package.LocalPath);
        var request=f.MissingSource(persistedUnavailableSource);
        var first=await f.Service().RepairAsync(request);Assert.Equal(AutoRepairDisposition.NoGoodSource,first.Disposition);Assert.True(first.RepairRequired);
        var before=await f.Journal();Assert.Equal(AutoRepairJournalStage.RepairRequired,before.Stage);Assert.Equal(0,f.Api.Writes);
        Assert.False(Directory.Exists(Path.Combine(f.Jobs,"retry-policy")));
        await File.WriteAllBytesAsync(f.Package.LocalPath,f.Exact);
        var inspections=f.Provider.Inspections;
        Assert.Empty(await f.Service().ResumePendingAsync());Assert.Equal(inspections,f.Provider.Inspections);
        f.Clock.Advance(TimeSpan.FromSeconds(30));Assert.Empty(await f.Service().ResumePendingAsync());Assert.Equal(inspections,f.Provider.Inspections);
        f.Clock.Advance(TimeSpan.FromSeconds(91));
        var repaired=Assert.Single(await f.Service().ResumePendingAsync());
        Assert.True(repaired.Repaired);Assert.True(repaired.AuditCompleted);Assert.False(repaired.RepairRequired);
        Assert.Equal(1,f.Api.Writes);Assert.Equal(f.Exact,await f.RemoteBytes());Assert.Equal(f.Exact,await File.ReadAllBytesAsync(f.Package.LocalPath));
        var completed=await f.Journal();Assert.Equal(AutoRepairJournalStage.Completed,completed.Stage);Assert.NotEqual(before.WorkRevision,completed.WorkRevision);
        Assert.Equal(before.Request.Target,completed.Request.Target);Assert.Equal(before.Request.PackageTarget,completed.Request.PackageTarget);
        Assert.Equal(before.AuthorizationEpoch,completed.AuthorizationEpoch);Assert.False(Directory.Exists(Path.Combine(f.Jobs,"retry-policy")));
        Assert.Empty(await f.Service().ResumePendingAsync());Assert.Equal(1,f.Api.Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DifferentValidPackageAtTheExpectedLocalPathCannotRefreshSourceEvidence(bool persistedUnavailableSource)
    {
        var f=await Create();File.Delete(f.Package.LocalPath);var request=f.MissingSource(persistedUnavailableSource);
        Assert.True((await f.Service().RepairAsync(request)).RepairRequired);var before=await f.Journal();var corrupt=await f.RemoteBytes();
        var otherSource=Directory.CreateDirectory(Path.Combine(root,"other-source-"+Guid.NewGuid().ToString("N"))).FullName;
        await File.WriteAllTextAsync(Path.Combine(otherSource,"slot.sav"),"different valid progress");
        var other=await new SavePackageCodec().CreateAsync(otherSource,Path.Combine(root,Guid.NewGuid().ToString("N")+".gshpack"),f.Package.GameId,f.Package.SaveSetId,f.Package.DeviceId,null,Guid.NewGuid());
        var wrong=await File.ReadAllBytesAsync(other.LocalPath);await File.WriteAllBytesAsync(f.Package.LocalPath,wrong);
        f.Clock.Advance(TimeSpan.FromMinutes(3));var inspections=f.Provider.Inspections;
        Assert.Empty(await f.Service().ResumePendingAsync());Assert.Equal(inspections+1,f.Provider.Inspections);
        var after=await f.Journal();Assert.Equal(before.Stage,after.Stage);Assert.Equal(before.WorkRevision,after.WorkRevision);
        Assert.Equal(JsonSerializer.Serialize(before.Request),JsonSerializer.Serialize(after.Request));
        Assert.Equal(0,f.Api.Writes);Assert.Equal(corrupt,await f.RemoteBytes());Assert.Equal(wrong,await File.ReadAllBytesAsync(f.Package.LocalPath));
        Assert.False(Directory.Exists(Path.Combine(f.Jobs,"retry-policy")));
        f.Clock.Advance(TimeSpan.FromSeconds(30));Assert.Empty(await f.Service().ResumePendingAsync());Assert.Equal(inspections+1,f.Provider.Inspections);
    }

    [Fact]
    public async Task ReturningExactSourceCannotResetAnUnchangedAuthorizationFailureBudget()
    {
        var f=await Create();File.Delete(f.Package.LocalPath);var request=f.MissingSource(false);
        f.Provider.InspectionError=new GoogleDriveApiException(SaveSyncErrorCode.AccessRevoked,"synthetic revoked authorization",HttpStatusCode.Forbidden);
        Assert.True((await f.Service().RepairAsync(request)).RepairRequired);var before=await f.Journal();Assert.True(before.AuthorizationBlocked);
        var budget=Assert.Single(Directory.GetFiles(Path.Combine(f.Jobs,"retry-policy"),"*.json"));var bytes=await File.ReadAllBytesAsync(budget);
        await File.WriteAllBytesAsync(f.Package.LocalPath,f.Exact);f.Provider.InspectionError=null;f.Clock.Advance(TimeSpan.FromMinutes(3));
        var corrupt=await f.RemoteBytes();Assert.Empty(await f.Service().ResumePendingAsync());
        var after=await f.Journal();Assert.Equal(before.Stage,after.Stage);Assert.Equal(before.WorkRevision,after.WorkRevision);
        Assert.Equal(JsonSerializer.Serialize(before.Request),JsonSerializer.Serialize(after.Request));
        Assert.Equal(bytes,await File.ReadAllBytesAsync(budget));Assert.Equal(0,f.Api.Writes);Assert.Equal(corrupt,await f.RemoteBytes());
    }

    [Fact]
    public async Task SourceReappearedAliasRepairsItsExactPhysicalPackageWithoutConfusingLogicalParents()
    {
        var f=await Create();var alias=new AutoRepairIdentity(f.Package.GameId,f.Package.SaveSetId,Guid.NewGuid().ToString("N"),Guid.NewGuid().ToString("N"));
        await f.Repository.UpsertCommitAsync(new(){GameId=alias.GameId,SaveSetId=alias.SaveSetId,CommitId=alias.RevisionId,ParentCommitId=alias.ParentRevisionId,ContentCommitId=f.Package.CommitId,
            PackageId=f.Package.PackageId,PackageHash=f.Package.PackageHash,ManifestHash=f.Package.ManifestHash,DeviceId=f.Package.DeviceId,OperationId=Guid.NewGuid()});
        var request=f.Request with{Target=alias,Sources=[],PackageTarget=f.Request.PackageTarget! with{RevisionId=alias.RevisionId,ParentRevisionId=alias.ParentRevisionId}};
        File.Delete(f.Package.LocalPath);Assert.Equal(AutoRepairDisposition.NoGoodSource,(await f.Service().RepairAsync(request)).Disposition);
        var before=await f.Journal();await File.WriteAllBytesAsync(f.Package.LocalPath,f.Exact);f.Clock.Advance(TimeSpan.FromMinutes(3));
        var repaired=Assert.Single(await f.Service().ResumePendingAsync());Assert.True(repaired.Repaired);Assert.True(repaired.AuditCompleted);Assert.False(repaired.RepairRequired);
        var completed=await f.Journal();Assert.Equal(AutoRepairJournalStage.Completed,completed.Stage);Assert.Equal(alias,completed.Request.Target);
        Assert.Equal(before.Request.PackageTarget,completed.Request.PackageTarget);Assert.Equal(alias,Assert.Single(completed.Request.Sources).Identity);
        Assert.NotEqual(before.WorkRevision,completed.WorkRevision);Assert.Equal(1,f.Api.Writes);Assert.Equal(f.Exact,await f.RemoteBytes());Assert.Equal(f.Exact,await File.ReadAllBytesAsync(f.Package.LocalPath));
        Assert.False(Directory.Exists(Path.Combine(f.Jobs,"retry-policy")));
        var physical=await new SavePackageCodec().ValidateAsync(f.Package.LocalPath,alias.GameId,alias.SaveSetId);
        Assert.Equal(f.Package.CommitId,physical.Manifest.CommitId);Assert.Equal("revision-N-1",physical.Manifest.ParentCommitId);
        Assert.Empty(await f.Service().ResumePendingAsync());Assert.Equal(1,f.Api.Writes);
    }

    private async Task<Fixture> Create()
    {
        var game=Guid.NewGuid();var paths=new AppPaths(false,Path.Combine(root,Guid.NewGuid().ToString("N")),deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();
        var database=new SqliteDatabase(paths);await database.InitializeAsync();var repository=new CloudStateRepository(database);var codec=new SavePackageCodec();
        var source=Directory.CreateDirectory(Path.Combine(paths.TempDirectory,"sealed-source")).FullName;await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),"valuable exact progress N");
        var package=await codec.CreateAsync(source,Path.Combine(paths.CloudPackageDirectory,"exact.gshpack"),game,CloudIdentity.SaveSetId(game),paths.CurrentDeviceId,"revision-N-1",Guid.NewGuid());
        await repository.UpsertPackageAsync(package);
        var api=DispatchProxy.Create<IGoogleDriveApi,RepairApi>();var proxy=(RepairApi)(object)api;var store=new GoogleDriveImmutableCloudStore(api,null!,codec,paths);
        var cache=typeof(GoogleDriveImmutableCloudStore).GetField("cache",BindingFlags.NonPublic|BindingFlags.Instance)!;
        ((IDictionary)cache.GetValue(store)!)[game]=Activator.CreateInstance(cache.FieldType.GetGenericArguments()[1],new object[]{"data","state","commits","recovery","saves"})!;
        await store.PutPackageAsync(package);var file=proxy.Inner.Items.Single(value=>value.AppProperties.GetValueOrDefault("gshType")=="package");
        var exact=await File.ReadAllBytesAsync(package.LocalPath);var corrupt=exact.ToArray();corrupt[corrupt.Length/2]^=0x5a;
        await proxy.Inner.UpdateContentAsync(file.Id,corrupt,file.MimeType,null);
        var observed=(await store.InspectPackageAsync(game,package.PackageId))!;var identity=new AutoRepairIdentity(game,package.SaveSetId,package.CommitId,"revision-N-1");
        var request=new AutoRepairRequest(Guid.NewGuid(),AutoRepairTargetKind.Current,identity,[new(package.PackageId,identity,package.PackageHash,true,LocalPath:package.LocalPath)],
            PackageTarget:new(game,package.SaveSetId,package.PackageId,identity.RevisionId,identity.ParentRevisionId,package.PackageHash,package.Size,observed.FileId,observed.ETag,observed.Sha256));
        return new(repository,new(store),proxy,request,package,exact,Path.Combine(paths.CloudJournalDirectory,"auto-repair"));
    }

    private sealed record Fixture(CloudStateRepository Repository,Provider Provider,RepairApi Api,AutoRepairRequest Request,SavePackageRecord Package,byte[] Exact,string Jobs)
    {
        public RepairTestClock Clock{get;}=new();
        public AutoRepairRequest MissingSource(bool persistedUnavailableSource)=>Request with{Sources=persistedUnavailableSource?[Request.Sources[0] with{Available=false}]:[]};
        public RecoverableCorruptionAutoRepairService Service()=>new(Jobs,new CloudPackageAutoRepairBackend(Repository,Provider),Clock);
        public async Task<AutoRepairJournal> Journal()=>JsonSerializer.Deserialize<AutoRepairJournal>(await File.ReadAllTextAsync(Path.Combine(Jobs,Request.RepairId.ToString("N")+".json")))!;
        public Task<byte[]> RemoteBytes()=>Api.Inner.DownloadAsync(Request.PackageTarget!.FileId);
    }
    private sealed class Provider(GoogleDriveImmutableCloudStore store):ICloudPackageRepairStore,ICloudRepairAuthorizationEpoch
    {
        public Exception? InspectionError;public int Inspections;
        public Task<string> GetRepairAuthorizationEpochAsync(CancellationToken ct=default)=>Task.FromResult("confirmed-authorization-A");
        public Task<CloudPackageObservation?> InspectPackageAsync(Guid gameId,string packageId,CancellationToken ct=default)
        {Inspections++;return InspectionError is null?store.InspectPackageAsync(gameId,packageId,ct):Task.FromException<CloudPackageObservation?>(InspectionError);}
        public Task<CloudPackageRepairResult> RepairCorruptPackageAsync(CloudPackageRepairTarget target,SavePackageRecord replacement,CancellationToken ct=default)=>store.RepairCorruptPackageAsync(target,replacement,ct);
    }
    public class RepairApi:DispatchProxy,IGoogleDriveCasApi
    {
        internal FakeGoogleDriveApi Inner{get;}=new();public int Writes;
        protected override object? Invoke(MethodInfo? method,object?[]? args)
        {
            try{return method!.Invoke(Inner,args);}catch(TargetInvocationException error)when(error.InnerException is not null){System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw();throw;}
        }
        public async Task<string> ReadETagAsync(string id,CancellationToken ct)=>(await Inner.GetAsync(id,ct))!.ETag!;
        public async Task WriteConditionalAsync(string id,byte[] bytes,IReadOnlyDictionary<string,string> metadata,string etag,CancellationToken ct)
        {var current=(await Inner.GetAsync(id,ct))!;await Inner.UpdateContentAsync(id,bytes,current.MimeType,etag,ct);await Inner.UpdateMetadataAsync(id,metadata,ct);Writes++;}
        public Task<GoogleDriveItem> EnsureStateSlotAsync(string folder,IReadOnlyDictionary<string,string> metadata,CancellationToken ct)=>throw new NotSupportedException();
    }
}
