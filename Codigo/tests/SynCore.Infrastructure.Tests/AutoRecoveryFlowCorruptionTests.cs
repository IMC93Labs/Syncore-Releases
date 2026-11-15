using System.Collections;
using System.Net;
using System.Reflection;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class AutoRecoveryFlowCorruptionTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-flow-corruption-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){SqliteConnection.ClearAllPools();if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory]
    [InlineData("disconnected")]
    [InlineData("")]
    [InlineData("unreadable")]
    public async Task FirstConfirmedAuthorizationResumesModernIntentCreatedWithoutCredentialEvidence(string initialEpoch)
    {
        var f=await Create();f.Provider.Epoch=initialEpoch;f.Provider.InspectionError=Revoked();
        var first=await f.Service().RepairAsync(f.Request);
        Assert.True(first.RepairRequired);Assert.Equal(0,f.Api.Writes);
        var blocked=await f.Journal();Assert.Null(blocked.AuthorizationEpoch);Assert.NotNull(blocked.WorkRevision);Assert.True(blocked.AuthorizationBlocked);
        var budget=Assert.Single(Directory.GetFiles(Path.Combine(f.Jobs,"retry-policy"),"*.json"));var before=await File.ReadAllBytesAsync(budget);
        f.Provider.Epoch="confirmed-authorization-B";f.Provider.InspectionError=null;
        var resumed=Assert.Single(await f.Service().ResumePendingAsync());
        Assert.True(resumed.Repaired);Assert.True(resumed.AuditCompleted);Assert.Equal(1,f.Api.Writes);
        Assert.Equal(f.Exact,await f.RemoteBytes());Assert.Equal(before,await File.ReadAllBytesAsync(budget));
        Assert.Equal(AutoRepairJournalStage.Completed,(await f.Journal()).Stage);
        Assert.Empty(await f.Service().ResumePendingAsync());Assert.Equal(1,f.Api.Writes);
    }

    [Fact]
    public async Task FirstCredentialEvidenceDoesNotReopenTerminalLocalPermissionFailure()
    {
        var f=await Create();f.Provider.Epoch="disconnected";f.Provider.InspectionError=new UnauthorizedAccessException("synthetic local permission denied");
        Assert.True((await f.Service().RepairAsync(f.Request)).RepairRequired);
        var journal=await File.ReadAllBytesAsync(f.JournalPath);var remote=await f.RemoteBytes();
        var budget=Assert.Single(Directory.GetFiles(Path.Combine(f.Jobs,"retry-policy"),"*.json"));var before=await File.ReadAllBytesAsync(budget);
        f.Provider.Epoch="confirmed-authorization-B";f.Provider.InspectionError=null;
        Assert.Empty(await f.Service().ResumePendingAsync());Assert.Equal(0,f.Api.Writes);
        Assert.Equal(journal,await File.ReadAllBytesAsync(f.JournalPath));Assert.Equal(before,await File.ReadAllBytesAsync(budget));Assert.Equal(remote,await f.RemoteBytes());
    }

    [Fact]
    public async Task RestartReconcilesOtherPcExactRepairAfterTerminalReadbackDelay()
    {
        var f=await Create();f.Provider.InspectionError=Revoked();
        Assert.True((await f.Service().RepairAsync(f.Request)).RepairRequired);
        var budget=Assert.Single(Directory.GetFiles(Path.Combine(f.Jobs,"retry-policy"),"*.json"));var before=await File.ReadAllBytesAsync(budget);
        await f.ExternalReplace(f.Exact);f.Provider.InspectionError=null;f.Clock.Advance(TimeSpan.FromMinutes(3));
        var resumed=Assert.Single(await f.Service().ResumePendingAsync());
        Assert.Equal(AutoRepairDisposition.AlreadyHealthy,resumed.Disposition);Assert.True(resumed.AuditCompleted);Assert.False(resumed.RepairRequired);
        Assert.Equal(0,f.Api.Writes);Assert.Equal(f.Exact,await f.RemoteBytes());Assert.Equal(before,await File.ReadAllBytesAsync(budget));
        Assert.Equal(AutoRepairJournalStage.Completed,(await f.Journal()).Stage);Assert.Empty(await f.Service().ResumePendingAsync());
    }

    [Theory]
    [InlineData(-3)]
    [InlineData(-720)]
    public async Task ClockCorrectionCannotStrandAnExternallyRepairedTerminalIntent(int hours)
    {
        var f=await Create();f.Provider.InspectionError=Revoked();Assert.True((await f.Service().RepairAsync(f.Request)).RepairRequired);
        var budget=Assert.Single(Directory.GetFiles(Path.Combine(f.Jobs,"retry-policy"),"*.json"));var before=await File.ReadAllBytesAsync(budget);
        await f.ExternalReplace(f.Exact);f.Provider.InspectionError=null;
        f.Clock.Advance(TimeSpan.FromHours(hours));f.Clock.Advance(TimeSpan.FromMinutes(121));
        var inspections=f.Provider.Inspections;var resumed=Assert.Single(await f.Service().ResumePendingAsync());
        Assert.Equal(AutoRepairDisposition.AlreadyHealthy,resumed.Disposition);Assert.True(resumed.AuditCompleted);Assert.False(resumed.RepairRequired);
        Assert.Equal(inspections+1,f.Provider.Inspections);Assert.Equal(0,f.Api.Writes);Assert.Equal(f.Exact,await f.RemoteBytes());
        Assert.Equal(before,await File.ReadAllBytesAsync(budget));Assert.Equal(AutoRepairJournalStage.Completed,(await f.Journal()).Stage);
    }

    [Fact]
    public async Task ClockCorrectedReadbackRetainsItsTwoMinuteThrottleWithoutResettingTerminalBudget()
    {
        var f=await Create();f.Provider.InspectionError=Revoked();await f.Service().RepairAsync(f.Request);f.Provider.InspectionError=null;
        var budget=Assert.Single(Directory.GetFiles(Path.Combine(f.Jobs,"retry-policy"),"*.json"));var before=await File.ReadAllBytesAsync(budget);var corrupt=await f.RemoteBytes();
        f.Clock.Advance(TimeSpan.FromHours(-3));f.Clock.Advance(TimeSpan.FromMinutes(121));var inspections=f.Provider.Inspections;
        Assert.Empty(await f.Service().ResumePendingAsync());Assert.Equal(inspections+1,f.Provider.Inspections);
        f.Clock.Advance(TimeSpan.FromSeconds(30));Assert.Empty(await f.Service().ResumePendingAsync());Assert.Equal(inspections+1,f.Provider.Inspections);
        f.Clock.Advance(TimeSpan.FromSeconds(90));Assert.Empty(await f.Service().ResumePendingAsync());Assert.Equal(inspections+2,f.Provider.Inspections);
        Assert.Equal(0,f.Api.Writes);Assert.Equal(corrupt,await f.RemoteBytes());Assert.Equal(before,await File.ReadAllBytesAsync(budget));
    }

    [Theory]
    [InlineData(AutoRepairJournalStage.Prepared)]
    [InlineData(AutoRepairJournalStage.Repairing)]
    [InlineData(AutoRepairJournalStage.RetryPending)]
    public async Task TerminalBudgetPublishedBeforeJournalCheckpointStillReconcilesExactExternalRepair(AutoRepairJournalStage interruptedStage)
    {
        var f=await Create();await f.Service().EnqueueAsync(f.Request);var journal=await f.Journal();
        journal.Stage=interruptedStage;if(interruptedStage==AutoRepairJournalStage.Repairing)journal.SourceId=f.Request.Sources[0].SourceId;
        await File.WriteAllTextAsync(f.JournalPath,JsonSerializer.Serialize(journal));
        await new CloudRepairRetryJournal(Path.Combine(f.Jobs,"retry-policy"),f.Clock).FailedAsync(f.Request.RepairId.ToString("N"),journal.WorkRevision!,Revoked());
        var budget=Assert.Single(Directory.GetFiles(Path.Combine(f.Jobs,"retry-policy"),"*.json"));var before=await File.ReadAllBytesAsync(budget);
        await f.ExternalReplace(f.Exact);f.Clock.Advance(TimeSpan.FromMinutes(3));var inspections=f.Provider.Inspections;
        var resumed=Assert.Single(await f.Service().ResumePendingAsync());
        Assert.Equal(AutoRepairDisposition.AlreadyHealthy,resumed.Disposition);Assert.True(resumed.AuditCompleted);Assert.False(resumed.RepairRequired);
        Assert.Equal(inspections+1,f.Provider.Inspections);Assert.Equal(0,f.Api.Writes);Assert.Equal(f.Exact,await f.RemoteBytes());
        Assert.Equal(before,await File.ReadAllBytesAsync(budget));Assert.Equal(AutoRepairJournalStage.Completed,(await f.Journal()).Stage);
    }

    [Fact]
    public async Task RestartReadOnlyRevalidationNeverWritesDifferentOtherPcBytesOrResetsTerminalBudget()
    {
        var f=await Create();f.Provider.InspectionError=Revoked();
        await f.Service().RepairAsync(f.Request);
        var journal=await File.ReadAllBytesAsync(f.JournalPath);
        var budget=Assert.Single(Directory.GetFiles(Path.Combine(f.Jobs,"retry-policy"),"*.json"));var before=await File.ReadAllBytesAsync(budget);
        var winner="new unrelated progress from the other PC"u8.ToArray();await f.ExternalReplace(winner);f.Provider.InspectionError=null;
        f.Clock.Advance(TimeSpan.FromMinutes(3));var beforeInspection=f.Provider.Inspections;
        Assert.Empty(await f.Service().ResumePendingAsync());Assert.Equal(beforeInspection+1,f.Provider.Inspections);Assert.Equal(0,f.Api.Writes);
        var blocked=JsonSerializer.Deserialize<AutoRepairJournal>(journal)!;var after=await f.Journal();
        Assert.Equal(blocked.Stage,after.Stage);Assert.Equal(blocked.WorkRevision,after.WorkRevision);Assert.Equal(JsonSerializer.Serialize(blocked.Request),JsonSerializer.Serialize(after.Request));
        Assert.Equal(winner,await f.RemoteBytes());Assert.Equal(before,await File.ReadAllBytesAsync(budget));
        var inspections=f.Provider.Inspections;Assert.Empty(await f.Service().ResumePendingAsync());Assert.Equal(inspections,f.Provider.Inspections);Assert.Equal(0,f.Api.Writes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RestartRespectsReadbackCooldownEvenIfOtherPcHasAlreadyRepairedThePackage(bool terminal)
    {
        var f=await Create();f.Provider.InspectionError=terminal?Revoked():new TimeoutException("synthetic provider unavailable");
        await f.Service().RepairAsync(f.Request);await f.ExternalReplace(f.Exact);f.Provider.InspectionError=null;
        var journal=await File.ReadAllBytesAsync(f.JournalPath);var inspections=f.Provider.Inspections;
        Assert.Empty(await f.Service().ResumePendingAsync());Assert.Equal(inspections,f.Provider.Inspections);Assert.Equal(0,f.Api.Writes);
        Assert.Equal(journal,await File.ReadAllBytesAsync(f.JournalPath));Assert.Equal(f.Exact,await f.RemoteBytes());
    }

    [Fact]
    public async Task PendingIntentRestartsWithoutFreshDetectionAndRepairsOnlyThePersistedExactPackage()
    {
        var f=await Create();await f.Service().EnqueueAsync(f.Request);
        var resumed=Assert.Single(await f.Service().ResumePendingAsync());
        Assert.True(resumed.Repaired);Assert.True(resumed.AuditCompleted);Assert.Equal(1,f.Api.Writes);Assert.Equal(f.Exact,await f.RemoteBytes());
        Assert.Equal(f.Exact,await File.ReadAllBytesAsync(f.Package.LocalPath));Assert.Empty(await f.Service().ResumePendingAsync());
    }

    [Fact]
    public async Task IntentWithoutLocalSourceReconcilesOtherPcExactRepairAfterReadbackDelay()
    {
        var f=await Create();var request=f.Request with{Sources=[]};
        var first=await f.Service().RepairAsync(request);Assert.Equal(AutoRepairDisposition.NoGoodSource,first.Disposition);Assert.True(first.RepairRequired);
        Assert.False(Directory.Exists(Path.Combine(f.Jobs,"retry-policy")));
        await f.ExternalReplace(f.Exact);var inspections=f.Provider.Inspections;
        Assert.Empty(await f.Service().ResumePendingAsync());Assert.Equal(inspections,f.Provider.Inspections);
        f.Clock.Advance(TimeSpan.FromMinutes(3));
        var resumed=Assert.Single(await f.Service().ResumePendingAsync());
        Assert.Equal(AutoRepairDisposition.AlreadyHealthy,resumed.Disposition);Assert.True(resumed.AuditCompleted);Assert.False(resumed.RepairRequired);
        Assert.Equal(0,f.Api.Writes);Assert.Equal(f.Exact,await f.RemoteBytes());Assert.Equal(AutoRepairJournalStage.Completed,(await f.Journal()).Stage);
        Assert.False(Directory.Exists(Path.Combine(f.Jobs,"retry-policy")));
    }

    private static GoogleDriveApiException Revoked()=>new(SaveSyncErrorCode.AuthenticationRequired,"synthetic credentials unavailable",HttpStatusCode.Unauthorized);

    private async Task<Fixture> Create()
    {
        var game=Guid.NewGuid();var paths=new AppPaths(false,Path.Combine(root,Guid.NewGuid().ToString("N")),deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();
        var database=new SqliteDatabase(paths);await database.InitializeAsync();var repository=new CloudStateRepository(database);var codec=new SavePackageCodec();
        var source=Directory.CreateDirectory(Path.Combine(paths.TempDirectory,"sealed-source")).FullName;await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),"valuable exact progress N");
        var package=await codec.CreateAsync(source,Path.Combine(paths.CloudPackageDirectory,"exact.gshpack"),game,CloudIdentity.SaveSetId(game),paths.CurrentDeviceId,"revision-N-1",Guid.NewGuid());
        await repository.UpsertPackageAsync(package);
        var api=DispatchProxy.Create<IGoogleDriveApi,FlowApi>();var proxy=(FlowApi)(object)api;var store=new GoogleDriveImmutableCloudStore(api,null!,codec,paths);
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

    private sealed record Fixture(CloudStateRepository Repository,Provider Provider,FlowApi Api,AutoRepairRequest Request,SavePackageRecord Package,byte[] Exact,string Jobs)
    {
        public RepairTestClock Clock{get;}=new();
        public string JournalPath=>Path.Combine(Jobs,Request.RepairId.ToString("N")+".json");
        public RecoverableCorruptionAutoRepairService Service()=>new(Jobs,new CloudPackageAutoRepairBackend(Repository,Provider),Clock);
        public async Task<AutoRepairJournal> Journal()=>JsonSerializer.Deserialize<AutoRepairJournal>(await File.ReadAllTextAsync(JournalPath))!;
        public Task<byte[]> RemoteBytes()=>Api.Inner.DownloadAsync(Request.PackageTarget!.FileId);
        public async Task ExternalReplace(byte[] bytes){var item=(await Api.Inner.GetAsync(Request.PackageTarget!.FileId))!;await Api.Inner.UpdateContentAsync(item.Id,bytes,item.MimeType,null);}
    }

    private sealed class Provider(GoogleDriveImmutableCloudStore store):ICloudPackageRepairStore,ICloudRepairAuthorizationEpoch
    {
        public string Epoch="confirmed-authorization-A";public Exception? InspectionError;public int Inspections;
        public Task<string> GetRepairAuthorizationEpochAsync(CancellationToken ct=default)=>Epoch=="unreadable"?Task.FromException<string>(new IOException("synthetic locked credential store")):Task.FromResult(Epoch);
        public Task<CloudPackageObservation?> InspectPackageAsync(Guid gameId,string packageId,CancellationToken ct=default)
        {Inspections++;return InspectionError is null?store.InspectPackageAsync(gameId,packageId,ct):Task.FromException<CloudPackageObservation?>(InspectionError);}
        public Task<CloudPackageRepairResult> RepairCorruptPackageAsync(CloudPackageRepairTarget target,SavePackageRecord replacement,CancellationToken ct=default)=>store.RepairCorruptPackageAsync(target,replacement,ct);
    }

    public class FlowApi:DispatchProxy,IGoogleDriveCasApi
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
