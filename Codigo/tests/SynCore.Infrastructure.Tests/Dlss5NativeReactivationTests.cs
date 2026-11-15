using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class Dlss5NativeReactivationTests
{
    [Theory]
    [InlineData("Vulkan")]
    [InlineData("D3D12")]
    public async Task RecreatedFeatureIsConfirmedByFreshSuccessfulTelemetryWithoutAnotherSparseInlineMessage(string api)
    {
        using var f=new Fixture(api);
        await f.ActivateFirstFeature();
        f.Monitor.Command(false);f.Monitor.ControlReadback(false,1);f.Monitor.ControlReadback(false,2);
        Assert.True(f.Monitor.Read()!.ConfirmedOff);
        f.Monitor.Command(true);f.Monitor.ControlReadback(true);
        await Task.Delay(10);f.Append("feature 18 created via the signed snippet");
        Assert.False(f.Monitor.Read()!.Enabled);
        // The real pinned consumer keeps its sparse inline logging counter across
        // feature recreation. Its regular telemetry still reports actual NR work.
        await Task.Delay(10);f.Append("telemetry t=330.14s win=0.001s presents=796 nr[evals=796 cpu_us_avg=200.66] features=1 slots=1");
        var proof=f.Monitor.Read()!;
        Assert.True(proof.Enabled);Assert.Equal(796,proof.Evaluations);
        Assert.Equal(0,proof.FramesProcessed);Assert.Equal(Dlss5RuntimeStatus.Active,f.Monitor.Status);
        Assert.Equal(proof,f.Monitor.Read()); // Re-reading the same report adds no work.
    }

    [Theory]
    [InlineData("features=0",796,"0.001")]
    [InlineData("features=1",0,"0.001")]
    [InlineData("features=1",796,"30.00")]
    public async Task UnconfirmedOrOverlappingTelemetryCannotPromoteRecreatedFeature(string features,int evaluations,string window)
    {
        using var f=new Fixture("Vulkan");
        await f.ActivateFirstFeature();
        f.Monitor.Command(true);f.Monitor.ControlReadback(true);
        await Task.Delay(10);f.Append("feature 18 created via the signed snippet");
        await Task.Delay(10);f.Append($"telemetry t=330.14s win={window}s presents=796 nr[evals={evaluations} cpu_us_avg=200.66] {features} slots=1");
        var proof=f.Monitor.Read()!;
        Assert.False(proof.Enabled);Assert.Equal(0,proof.Evaluations);
    }

    [Fact]
    public async Task TelemetryDoesNotBypassLoadedRuntimeAndReadbackChecks()
    {
        using var f=new Fixture("Vulkan");
        f.Monitor.Command(true);
        await Task.Delay(10);f.Append("feature 18 created via the signed snippet");
        await Task.Delay(10);f.Append("telemetry t=330.14s win=0.001s presents=796 nr[evals=796 cpu_us_avg=200.66] features=1 slots=1");
        Assert.False(f.Monitor.Read()!.Enabled);
        f.Monitor.ControlReadback(true);f.Inspector.Loaded=false;
        Assert.Null(f.Monitor.Read());
    }

    private sealed class Inspector:IDlss5SessionInspector
    {
        internal bool Loaded=true;
        public bool Running(Dlss5Session session)=>true;
        public bool ComponentsLoaded(Dlss5Session session,Dlss5Recipe recipe)=>Loaded;
        public bool ControlLoaded(Dlss5Session session,Dlss5Recipe recipe)=>true;
    }
    private sealed class Fixture:IDisposable
    {
        private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-native-reactivation-"+Guid.NewGuid().ToString("N"));
        internal readonly Inspector Inspector=new();
        internal readonly Dlss5RuntimeMonitor Monitor;
        internal Fixture(string api)
        {
            Directory.CreateDirectory(root);
            var session=new Dlss5Session(7,DateTimeOffset.UtcNow.AddSeconds(-2),Path.Combine(root,"Game.exe"));
            var gpu=new Dlss5Gpu("gpu",0x10de,1,1,"Fixture GPU",8,"617.42");
            var recipe=new Dlss5Recipe("fixture",new(0,0),[],new('A',64),"fixture",new('B',64),2,"");
            Append("ReShade initialized into '"+session.Executable+"'");
            Monitor=new(session,gpu,recipe,api,Inspector,true);
        }
        internal void Append(string text)=>File.AppendAllText(Path.Combine(root,"ReShade.log"),DateTime.Now.ToString("HH:mm:ss.fff")+" "+text+"\n");
        internal async Task ActivateFirstFeature()
        {
            Monitor.Command(true);Monitor.ControlReadback(true);
            await Task.Delay(10);Append("feature 18 created via the signed snippet");
            Append("inline feature 18 evaluation succeeded (count=600, NR input 2560x1440)");
            Assert.True(Monitor.Read()!.Enabled);
        }
        public void Dispose()=>Directory.Delete(root,true);
    }
}
