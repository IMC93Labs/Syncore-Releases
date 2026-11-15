using System.Net;
using System.Text.Json;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class AutoRepairAuthorizationAudit3Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-auto-auth-audit3-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
    private static AutoRepairRequest Request()
    {
        var identity=new AutoRepairIdentity(Guid.NewGuid(),Guid.NewGuid(),"immutable-revision",null);
        return new(Guid.NewGuid(),AutoRepairTargetKind.Current,identity,[new("package",identity,"HASH",true,true,"exact-copy")],
            PackageTarget:new(identity.GameId,identity.SaveSetId,"package",identity.RevisionId,null,"HASH",10,"remote-file","E1","CORRUPT"));
    }
    private RecoverableCorruptionAutoRepairService Service(Backend backend,TimeProvider? clock=null)=>new(root,backend,clock);
    private static GoogleDriveApiException Revoked()=>new(SaveSyncErrorCode.AccessRevoked,"synthetic revoked authorization",HttpStatusCode.Forbidden);

    [Theory]
    [InlineData("resume")]
    [InlineData("enqueue")]
    [InlineData("direct")]
    public async Task NewConfirmedAuthorizationResumesTheSameExactRepairAfterRestart(string route)
    {
        var request=Request();var backend=new Backend{Error=Revoked()};
        Assert.True((await Service(backend).RepairAsync(request)).RepairRequired);Assert.Equal(1,backend.Writes);
        var budget=Assert.Single(Directory.GetFiles(Path.Combine(root,"retry-policy"),"*.json"));var before=await File.ReadAllBytesAsync(budget);
        backend.Epoch="authorization-B";backend.Error=null;
        var restarted=Service(backend);
        if(route=="enqueue")await restarted.EnqueueAsync(request);
        var result=route=="direct"?await restarted.RepairAsync(request):Assert.Single(await restarted.ResumePendingAsync());
        Assert.True(result.Repaired);Assert.True(result.AuditCompleted);Assert.Equal(2,backend.Writes);
        Assert.Equal(before,await File.ReadAllBytesAsync(budget));
        Assert.Empty(await restarted.ResumePendingAsync());
    }

    [Fact]
    public async Task UnchangedAuthorizationCannotResetTheTerminalBudget()
    {
        var request=Request();var backend=new Backend{Error=Revoked()};var service=Service(backend);
        Assert.True((await service.RepairAsync(request)).RepairRequired);var file=Assert.Single(Directory.GetFiles(Path.Combine(root,"retry-policy"),"*.json"));
        var before=await File.ReadAllBytesAsync(file);backend.Error=null;
        await service.EnqueueAsync(request);Assert.Empty(await service.ResumePendingAsync());Assert.False((await service.RepairAsync(request)).Repaired);
        Assert.Equal(1,backend.Writes);Assert.Equal(before,await File.ReadAllBytesAsync(file));
    }

    [Fact]
    public async Task DisconnectedOrUnreadableContextCannotBeUsedAsNewAuthorization()
    {
        var request=Request();var backend=new Backend{Error=Revoked()};Assert.True((await Service(backend).RepairAsync(request)).RepairRequired);
        backend.Error=null;backend.Epoch="disconnected";Assert.Empty(await Service(backend).ResumePendingAsync());
        backend.Epoch="authorization-B";backend.EpochError=new IOException("credential storage locked");Assert.Empty(await Service(backend).ResumePendingAsync());Assert.Equal(1,backend.Writes);
        backend.EpochError=null;Assert.True(Assert.Single(await Service(backend).ResumePendingAsync()).Repaired);Assert.Equal(2,backend.Writes);
    }

    [Theory]
    [InlineData("invalid-content")]
    [InlineData("local-permission")]
    [InlineData("missing-source")]
    public async Task ReauthorizationCannotReopenFailuresWithoutAnAuthorizationCause(string cause)
    {
        var request=Request();var backend=new Backend{Error=cause=="invalid-content"?new InvalidDataException("identity mismatch"):new UnauthorizedAccessException("local file denied")};
        if(cause=="missing-source")request=request with{Sources=[]};
        Assert.True((await Service(backend).RepairAsync(request)).RepairRequired);var writes=backend.Writes;
        backend.Epoch="authorization-B";backend.Error=null;
        await Service(backend).EnqueueAsync(request);Assert.Empty(await Service(backend).ResumePendingAsync());Assert.True((await Service(backend).RepairAsync(request)).RepairRequired);
        Assert.Equal(writes,backend.Writes);
    }

    [Fact]
    public async Task AuthorizationChangeCannotBypassRateLimitCooldown()
    {
        var request=Request();var clock=new RepairTestClock();var backend=new Backend{Error=new GoogleDriveApiException(SaveSyncErrorCode.RateLimited,"provider rate limit",HttpStatusCode.Forbidden)};
        Assert.False((await Service(backend,clock).RepairAsync(request)).RepairRequired);backend.Epoch="authorization-B";backend.Error=null;
        Assert.Empty(await Service(backend,clock).ResumePendingAsync());Assert.False((await Service(backend,clock).RepairAsync(request)).Repaired);Assert.Equal(1,backend.Writes);
        clock.Advance(TimeSpan.FromMinutes(121));Assert.True(Assert.Single(await Service(backend,clock).ResumePendingAsync()).Repaired);Assert.Equal(2,backend.Writes);
    }

    [Fact]
    public async Task LegacyIntentWithoutAuthorizationEvidenceKeepsItsTerminalBudget()
    {
        var request=Request();Directory.CreateDirectory(root);var file=Path.Combine(root,request.RepairId.ToString("N")+".json");
        await File.WriteAllTextAsync(file,JsonSerializer.Serialize(new AutoRepairJournal{RepairId=request.RepairId,Request=request,Stage=AutoRepairJournalStage.RepairRequired}));
        await new CloudRepairRetryJournal(Path.Combine(root,"retry-policy")).FailedAsync(request.RepairId.ToString("N"),request.Target.RevisionId,Revoked());
        var backend=new Backend{Epoch="authorization-B"};await Service(backend).EnqueueAsync(request);
        Assert.Empty(await Service(backend).ResumePendingAsync());Assert.False((await Service(backend).RepairAsync(request)).Repaired);Assert.Equal(0,backend.Writes);
    }

    [Fact]
    public async Task ModifiedAuthorizationContextCannotInventAValidWorkRevision()
    {
        var request=Request();var backend=new Backend{Error=Revoked()};Assert.True((await Service(backend).RepairAsync(request)).RepairRequired);
        var file=Path.Combine(root,request.RepairId.ToString("N")+".json");var journal=JsonSerializer.Deserialize<AutoRepairJournal>(await File.ReadAllTextAsync(file))!;
        journal.AuthorizationEpoch="authorization-B";var altered=JsonSerializer.Serialize(journal);await File.WriteAllTextAsync(file,altered);await File.WriteAllTextAsync(file+".previous",altered);
        backend.Epoch="authorization-B";backend.Error=null;
        Assert.True(Assert.Single(await Service(backend).ResumePendingAsync()).RepairRequired);Assert.Equal(1,backend.Writes);Assert.Equal(altered,await File.ReadAllTextAsync(file));
    }

    [Fact]
    public async Task PackageBackendReadsItsProvidersConfirmedAuthorizationEpoch()
    {
        var provider=new Provider();var backend=new CloudPackageAutoRepairBackend(null!,provider);
        Assert.Equal("provider-A",await backend.GetRepairAuthorizationEpochAsync());provider.Epoch="provider-B";
        Assert.Equal("provider-B",await backend.GetRepairAuthorizationEpochAsync());
    }

    private sealed class Backend:IRecoverableCorruptionRepairBackend,ICloudRepairAuthorizationEpoch
    {
        public string Epoch="authorization-A";public Exception? EpochError,Error;public bool Healthy;public int Writes;
        public Task<string> GetRepairAuthorizationEpochAsync(CancellationToken ct=default)=>EpochError is null?Task.FromResult(Epoch):Task.FromException<string>(EpochError);
        public Task<bool> IsTargetHealthyAsync(AutoRepairRequest request,CancellationToken ct=default)=>Task.FromResult(Healthy);
        public Task RepairFromSourceAsync(AutoRepairRequest request,AutoRepairSource source,CancellationToken ct=default)
        {Writes++;if(Error is not null)return Task.FromException(Error);Healthy=true;return Task.CompletedTask;}
        public Task<bool> ReauditAsync(AutoRepairRequest request,CancellationToken ct=default)=>Task.FromResult(true);
    }
    private sealed class Provider:ICloudPackageRepairStore,ICloudRepairAuthorizationEpoch
    {
        public string Epoch="provider-A";
        public Task<string> GetRepairAuthorizationEpochAsync(CancellationToken ct=default)=>Task.FromResult(Epoch);
        public Task<CloudPackageObservation?> InspectPackageAsync(Guid gameId,string packageId,CancellationToken ct=default)=>throw new NotSupportedException();
        public Task<CloudPackageRepairResult> RepairCorruptPackageAsync(CloudPackageRepairTarget target,SavePackageRecord replacement,CancellationToken ct=default)=>throw new NotSupportedException();
    }
}
