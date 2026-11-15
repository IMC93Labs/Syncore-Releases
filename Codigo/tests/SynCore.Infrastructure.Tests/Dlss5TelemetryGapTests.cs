using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class Dlss5TelemetryGapTests
{
    [Fact]
    public async Task MissingGpuCounterDoesNotDisableAlreadyVerifiedProcessing()
    {
        using var f=new Fixture();await f.Activate();
        f.Hardware.Observation=f.Hardware.Observation with{RenderingLuid=null};
        await f.Refresh();
        Assert.True(f.Service.Capture(7,f.Started).Active);
        Assert.Equal(0,f.Backend.OffRequests);
        Assert.Null(f.Service.Hardware!.RenderingLuid); // No fabricated GPU sample.
    }

    [Theory]
    [InlineData("stale")][InlineData("wrong-pid")][InlineData("wrong-hash")]
    public async Task MissingGpuCounterStillRequiresFreshVerifiedProcessing(string invalid)
    {
        using var f=new Fixture();await f.Activate();
        f.Hardware.Observation=f.Hardware.Observation with{RenderingLuid=null};f.Backend.Invalid=invalid;
        await f.Refresh();
        Assert.False(f.Service.Capture(7,f.Started).Active);Assert.True(f.Backend.OffRequests>0);
    }

    [Theory]
    [InlineData("gpu-removed")][InlineData("gpu-changed")][InlineData("gpu-ambiguous")][InlineData("driver-changed")][InlineData("process-ended")][InlineData("executable-changed")]
    public async Task ConfirmedIdentityChangesKeepTheExistingRollback(string change)
    {
        using var f=new Fixture();await f.Activate();
        var current=f.Hardware.Observation;
        f.Hardware.Observation=change switch
        {
            "gpu-removed"=>current with{Adapters=[],RenderingLuid=null},
            "gpu-changed"=>current with{Adapters=[f.Gpu,f.Gpu with{Luid="other"}],RenderingLuid="other"},
            "gpu-ambiguous"=>current with{Adapters=[f.Gpu,f.Gpu with{Luid="other"}],RenderingLuid=null},
            "driver-changed"=>current with{Adapters=[f.Gpu with{Driver="618.00"}],RenderingLuid=null},
            "process-ended"=>current with{SessionAlive=false,RenderingLuid=null},
            _=>current with{Executable="other.exe",RenderingLuid=null}
        };
        await f.Refresh();
        Assert.False(f.Service.Capture(7,f.Started).Active);Assert.True(f.Backend.OffRequests>0);
    }

    [Fact]
    public async Task MissingGpuCounterCannotEnableANewSession()
    {
        using var f=new Fixture();f.Hardware.Observation=f.Hardware.Observation with{RenderingLuid=null};
        await f.Service.RefreshAsync(7,f.Started);await f.Service.SetEnabledAsync(7,f.Started,true);
        Assert.False(f.Service.Capture(7,f.Started).Active);Assert.Equal(0,f.Backend.OnRequests);
    }

    private sealed class Hardware(Dlss5HardwareObservation observation):IDlss5HardwareProbe
    {
        internal Dlss5HardwareObservation Observation=observation;
        public Task<Dlss5HardwareObservation> ReadAsync(int? pid,DateTimeOffset? started,CancellationToken ct)=>Task.FromResult(Observation);
    }
    private sealed class Backend(Dlss5Gpu gpu):IDlss5Backend,IDlss5BackendCatalog
    {
        private bool enabled;private long evaluations;
        internal int OffRequests,OnRequests;internal string? Invalid;
        public IDlss5Backend? Find(Dlss5Session session,Dlss5Gpu value)=>this;
        public Task<Dlss5Route?> AnalyzeAsync(Dlss5Session session,Dlss5Gpu value,CancellationToken ct)=>Task.FromResult<Dlss5Route?>(new(Dlss5RouteKind.Native,new('A',64),new(600,0),true));
        public Task PrepareAsync(Dlss5Session session,Dlss5Route route,CancellationToken ct)=>Task.CompletedTask;
        public Task SetEnabledAsync(Dlss5Session session,bool value,CancellationToken ct){enabled=value;if(value)OnRequests++;else OffRequests++;return Task.CompletedTask;}
        public Task<Dlss5Evidence?> ReadEvidenceAsync(Dlss5Session session,CancellationToken ct)=>Task.FromResult<Dlss5Evidence?>(new(Invalid=="wrong-pid"?8:session.Pid,session.Started,gpu.Luid,new(Invalid=="wrong-hash"?'B':'A',64),"Vulkan",true,true,++evaluations,evaluations,enabled,!enabled,DateTimeOffset.UtcNow.AddSeconds(Invalid=="stale"?-10:0)));
        public Task RestoreAsync(Dlss5Session session,CancellationToken ct)=>Task.CompletedTask;
    }
    private sealed class Fixture:IDisposable
    {
        private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-nr-gap-"+Guid.NewGuid().ToString("N"));
        internal readonly DateTimeOffset Started=DateTimeOffset.UtcNow.AddMinutes(-1);
        internal readonly Dlss5Gpu Gpu=new("gpu",0x10de,1,1,"NVIDIA GeForce RTX 5070",10,"617.42");
        internal readonly Hardware Hardware;internal readonly Backend Backend;internal readonly Dlss5Service Service;
        internal Fixture(){Directory.CreateDirectory(root);Hardware=new(new([Gpu],Gpu.Luid,"fixture.exe",true));Backend=new(Gpu);Service=new(Hardware,Backend,Path.Combine(root,"events.jsonl"));}
        internal async Task Activate(){await Service.RefreshAsync(7,Started);await Service.SetEnabledAsync(7,Started,true);Assert.True(Service.Capture(7,Started).Active);}
        internal async Task Refresh(){await Task.Delay(1100);await Service.RefreshAsync(7,Started);}
        public void Dispose()=>Directory.Delete(root,true);
    }
}
