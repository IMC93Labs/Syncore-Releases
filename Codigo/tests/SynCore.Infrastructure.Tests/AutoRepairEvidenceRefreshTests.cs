using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class AutoRepairEvidenceRefreshTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-repair-refresh-"+Guid.NewGuid().ToString("N"));
    private readonly AutoRepairIdentity identity=new(Guid.NewGuid(),Guid.NewGuid(),"revision",null);
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
    private AutoRepairRequest Request()=>new(Guid.NewGuid(),AutoRepairTargetKind.Current,identity,
        [new("package",identity,"HASH",true,true,"exact-package")],PackageTarget:new(identity.GameId,identity.SaveSetId,"package",identity.RevisionId,null,"HASH",10,"file","E1","BAD1"));
    private RecoverableCorruptionAutoRepairService Service(RepairBackend backend,RepairTestClock? clock=null)=>new(root,backend,clock);

    [Fact]
    public async Task LaterCorruptionOfSameImmutablePackageReopensCompletedRepair()
    {
        var backend=new RepairBackend();var request=Request();var service=Service(backend);
        await service.EnqueueAsync(request);Assert.True(Assert.Single(await service.ResumePendingAsync()).Repaired);
        backend.Healthy=false;
        var changed=request with{PackageTarget=request.PackageTarget! with{ObservedETag="E3",ObservedCorruptSha256="BAD2"}};
        await Service(backend).EnqueueAsync(changed);
        var resumed=Assert.Single(await Service(backend).ResumePendingAsync());
        Assert.True(resumed.Repaired);Assert.Equal(2,backend.Repairs);Assert.Equal(changed.PackageTarget,backend.LastRequest!.PackageTarget);
        Assert.Empty(await service.ResumePendingAsync());
    }

    [Fact]
    public async Task NewlyAvailableExactSourceRecoversPreviouslyUnrepairableIntent()
    {
        var backend=new RepairBackend();var request=Request();var missing=request with{Sources=[]};var service=Service(backend);
        await service.EnqueueAsync(missing);Assert.True(Assert.Single(await service.ResumePendingAsync()).RepairRequired);Assert.Equal(0,backend.Repairs);
        await Service(backend).EnqueueAsync(request);
        Assert.True(Assert.Single(await Service(backend).ResumePendingAsync()).Repaired);Assert.Equal(1,backend.Repairs);
    }

    [Fact]
    public async Task ChangedPhysicalEvidenceUsesNewBudgetWithoutDiscardingOldTerminalBudget()
    {
        var backend=new RepairBackend{RepairError=new UnauthorizedAccessException("denied")};var request=Request();var service=Service(backend);
        Assert.True((await service.RepairAsync(request)).RepairRequired);
        var retryDirectory=Path.Combine(root,"retry-policy");var retryFile=Assert.Single(Directory.GetFiles(retryDirectory,"*.json"));
        var oldBudget=await File.ReadAllTextAsync(retryFile);
        backend.RepairError=null;
        await service.EnqueueAsync(request with{PackageTarget=request.PackageTarget! with{ObservedETag="E2",ObservedCorruptSha256="BAD2"}});
        Assert.True(Assert.Single(await Service(backend).ResumePendingAsync()).Repaired);
        Assert.Equal(oldBudget,await File.ReadAllTextAsync(retryFile));Assert.Equal(2,backend.Repairs);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RepeatedDirectCallsCannotBypassCooldownOrTerminalBudget(bool terminal)
    {
        var clock=new RepairTestClock();var backend=new RepairBackend{RepairError=terminal?new UnauthorizedAccessException("denied"):new HttpRequestException("offline")};
        var request=Request();var service=Service(backend,clock);await service.RepairAsync(request);
        var retryFile=Assert.Single(Directory.GetFiles(Path.Combine(root,"retry-policy"),"*.json"));var bytes=await File.ReadAllBytesAsync(retryFile);
        backend.RepairError=null;
        await service.EnqueueAsync(request with{CurrentHealthy=true});
        Assert.False((await service.RepairAsync(request)).Repaired);Assert.Equal(1,backend.Repairs);
        Assert.Equal(bytes,await File.ReadAllBytesAsync(retryFile));
        clock.Advance(TimeSpan.FromMinutes(3));
        var next=await service.RepairAsync(request);
        Assert.Equal(!terminal,next.Repaired);Assert.Equal(terminal?1:2,backend.Repairs);
    }

    [Fact]
    public async Task FailedReadOnlyRevalidationDoesNotConsumeBlockedBudget()
    {
        var backend=new RepairBackend{RepairError=new UnauthorizedAccessException("denied")};var request=Request();var service=Service(backend);
        await service.RepairAsync(request);
        var retryFile=Assert.Single(Directory.GetFiles(Path.Combine(root,"retry-policy"),"*.json"));var bytes=await File.ReadAllBytesAsync(retryFile);
        backend.HealthError=new HttpRequestException("offline while blocked");
        Assert.True((await service.RepairAsync(request)).RepairRequired);
        Assert.Equal(1,backend.Repairs);Assert.Equal(bytes,await File.ReadAllBytesAsync(retryFile));
    }

    [Fact]
    public async Task ExternalRepairCanBeReadBackDespiteTerminalLocalBudget()
    {
        var backend=new RepairBackend{RepairError=new UnauthorizedAccessException("denied")};var request=Request();var service=Service(backend);
        await service.RepairAsync(request);backend.Healthy=true;
        var result=await service.RepairAsync(request);
        Assert.Equal(AutoRepairDisposition.AlreadyHealthy,result.Disposition);Assert.True(result.AuditCompleted);Assert.False(result.RepairRequired);Assert.Equal(1,backend.Repairs);
    }

    [Fact]
    public async Task SourceOrderAndUnavailableSourcesDoNotResetCooldown()
    {
        var backend=new RepairBackend{RepairError=new HttpRequestException("offline")};var request=Request();
        var second=request.Sources[0] with{SourceId="package-2",LocalPath="exact-package-2"};request=request with{Sources=[request.Sources[0],second]};
        var service=Service(backend);await service.RepairAsync(request);
        await service.EnqueueAsync(request with{Sources=[second,request.Sources[0],second with{SourceId="not-available",Available=false}]});
        Assert.Empty(await service.ResumePendingAsync());Assert.Equal(1,backend.Repairs);
    }

    [Theory]
    [InlineData("game")]
    [InlineData("hash")]
    [InlineData("kind")]
    public async Task RefreshCannotRepurposeExistingRepairIdentity(string change)
    {
        var backend=new RepairBackend();var request=Request();var service=Service(backend);await service.EnqueueAsync(request);
        var file=Path.Combine(root,request.RepairId.ToString("N")+".json");var original=await File.ReadAllBytesAsync(file);
        var changed=change switch{
            "game"=>request with{Target=identity with{GameId=Guid.NewGuid()}},
            "hash"=>request with{PackageTarget=request.PackageTarget! with{ExpectedSha256="OTHER"}},
            _=>request with{Kind=AutoRepairTargetKind.History}
        };
        await Assert.ThrowsAsync<InvalidDataException>(()=>service.EnqueueAsync(changed));
        Assert.Equal(original,await File.ReadAllBytesAsync(file));Assert.Equal(0,backend.Repairs);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnotherPcCanRestoreExactPackageUnderNewPhysicalIdWithoutOverwrite(bool wrongBytes)
    {
        var request=Request();var target=request.PackageTarget!;
        var store=new ObservationStore(new("other-pc-file","E9",target.ExpectedSize,wrongBytes?"OTHER":target.ExpectedSha256,
            new Dictionary<string,string>{{"gshPackage",target.PackageId},{"gshGame",target.GameId.ToString("N")},{"gshSaveSet",target.SaveSetId.ToString("N")},{"gshSha256",target.ExpectedSha256}}));
        var backend=new CloudPackageAutoRepairBackend(null!,store);
        Assert.Equal(!wrongBytes,await backend.IsTargetHealthyAsync(request));Assert.Equal(0,store.Writes);
        if(!wrongBytes)
        {
            var result=await new RecoverableCorruptionAutoRepairService(root,backend).RepairAsync(request);
            Assert.Equal(AutoRepairDisposition.AlreadyHealthy,result.Disposition);Assert.True(result.AuditCompleted);Assert.Equal(0,store.Writes);
        }
    }

    [Fact]
    public async Task LegacyIntentKeepsItsTerminalBudgetUntilPhysicalEvidenceChanges()
    {
        var request=Request();Directory.CreateDirectory(root);
        var file=Path.Combine(root,request.RepairId.ToString("N")+".json");
        await File.WriteAllTextAsync(file,JsonSerializer.Serialize(new AutoRepairJournal{RepairId=request.RepairId,Request=request,Stage=AutoRepairJournalStage.RetryPending}));
        await new CloudRepairRetryJournal(Path.Combine(root,"retry-policy")).FailedAsync(request.RepairId.ToString("N"),identity.RevisionId,new UnauthorizedAccessException("legacy denied"));
        var backend=new RepairBackend();var service=Service(backend);await service.EnqueueAsync(request);
        Assert.Empty(await service.ResumePendingAsync());Assert.False((await service.RepairAsync(request)).Repaired);Assert.Equal(0,backend.Repairs);
        await service.EnqueueAsync(request with{PackageTarget=request.PackageTarget! with{ObservedETag="E2",ObservedCorruptSha256="BAD2"}});
        Assert.True(Assert.Single(await service.ResumePendingAsync()).Repaired);Assert.Equal(1,backend.Repairs);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptedJournalRecoversFromPreviousCheckpointWithoutResettingItsIntent(bool missingPrimary)
    {
        var request=Request();var backend=new RepairBackend();var service=Service(backend);await service.EnqueueAsync(request);
        var file=Path.Combine(root,request.RepairId.ToString("N")+".json");
        File.Copy(file,file+".previous");
        if(missingPrimary)File.Delete(file);else await File.WriteAllTextAsync(file,"{power cut");
        Assert.True(Assert.Single(await Service(backend).ResumePendingAsync()).Repaired);Assert.Equal(1,backend.Repairs);
        Assert.Equal(AutoRepairJournalStage.Completed,JsonSerializer.Deserialize<AutoRepairJournal>(await File.ReadAllTextAsync(file))!.Stage);
        if(!missingPrimary)Assert.Equal("{power cut",await File.ReadAllTextAsync(Assert.Single(Directory.GetFiles(root,"*.corrupt-*"))));
    }

    [Fact]
    public async Task CorruptedWorkRevisionCannotResetTerminalBudget()
    {
        var request=Request();var backend=new RepairBackend{RepairError=new UnauthorizedAccessException("denied")};var service=Service(backend);
        Assert.True((await service.RepairAsync(request)).RepairRequired);var file=Path.Combine(root,request.RepairId.ToString("N")+".json");
        var journal=JsonSerializer.Deserialize<AutoRepairJournal>(await File.ReadAllTextAsync(file))!;journal.WorkRevision="invented budget";
        var bytes=JsonSerializer.Serialize(journal);await File.WriteAllTextAsync(file,bytes);await File.WriteAllTextAsync(file+".previous",bytes);
        var result=Assert.Single(await Service(backend).ResumePendingAsync());Assert.True(result.RepairRequired);Assert.Equal(1,backend.Repairs);
        Assert.Equal(bytes,await File.ReadAllTextAsync(file));
    }

    [Theory]
    [InlineData(32)]
    [InlineData(33)]
    public async Task SharingViolationsDoNotBecomePermanentAfterRepeatedFailures(int code)
    {
        var clock=new RepairTestClock();var retries=new CloudRepairRetryJournal(Path.Combine(root,"sharing"),clock);
        for(var i=0;i<10;i++)
        {
            var result=await retries.FailedAsync("package","exact-revision",new SharingFailure(code));
            Assert.False(result.RequiresAttention);Assert.True(result.Retryable);clock.Advance(TimeSpan.FromMinutes(121));
            Assert.True(await retries.CanAttemptAsync("package","exact-revision"));
        }
    }

    private sealed class SharingFailure:IOException
    {public SharingFailure(int code):base("file temporarily locked"){HResult=unchecked((int)0x80070000)|code;}}

    private sealed class RepairBackend:IRecoverableCorruptionRepairBackend
    {
        public bool Healthy;public int Repairs;public Exception? RepairError,HealthError;public AutoRepairRequest? LastRequest;
        public Task<bool> IsTargetHealthyAsync(AutoRepairRequest request,CancellationToken ct=default)=>HealthError is null?Task.FromResult(Healthy):Task.FromException<bool>(HealthError);
        public Task RepairFromSourceAsync(AutoRepairRequest request,AutoRepairSource source,CancellationToken ct=default)
        {Repairs++;LastRequest=request;if(RepairError is not null)return Task.FromException(RepairError);Healthy=true;return Task.CompletedTask;}
        public Task<bool> ReauditAsync(AutoRepairRequest request,CancellationToken ct=default)=>Task.FromResult(true);
    }
    private sealed class ObservationStore(CloudPackageObservation observation):ICloudPackageRepairStore
    {
        public int Writes;
        public Task<CloudPackageObservation?> InspectPackageAsync(Guid gameId,string packageId,CancellationToken ct=default)=>Task.FromResult<CloudPackageObservation?>(observation);
        public Task<CloudPackageRepairResult> RepairCorruptPackageAsync(CloudPackageRepairTarget target,SavePackageRecord replacement,CancellationToken ct=default)
        {Writes++;throw new InvalidOperationException("A read-back must not write.");}
    }
}
