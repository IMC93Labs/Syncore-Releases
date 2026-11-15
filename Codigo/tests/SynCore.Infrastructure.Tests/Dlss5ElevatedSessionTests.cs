using System.Text.Json;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class Dlss5ElevatedSessionTests
{
    private readonly Dlss5Session session=new(731,DateTimeOffset.UtcNow.AddSeconds(-2),@"C:\Isolated\ElevatedGame.exe");
    private readonly Dlss5Gpu gpu=new("gpu",0x10de,1,1,"NVIDIA GeForce RTX 5070",10,"617.14");
    private static Dlss5Recipe Recipe(bool feeder=false)=>new("fixture",new(0,0),[new("bridge","1",new Uri("https://example.invalid/"),"","MIT",new Uri("https://example.invalid/"),false,[new(feeder?"dlss5-feed.addon64":"syncore-renodx-control.addon64",feeder?"dlss5-feed.addon64":"syncore-renodx-control.addon64",new('C',64))])],new('A',64),"fixture",new('B',64),2,"");
    private JsonElement Proof(string log="",string feed="",bool runtime=true,bool verified=true,int? pid=null,string? executable=null,bool feeder=false,string? consumerHash=null)
    {
        var components=new List<object>{new{name="renodx-dlss5.addon64",path=@"C:\Isolated\renodx-dlss5.addon64",sha256=consumerHash??new('B',64)},new{name=feeder?"dlss5-feed.addon64":"syncore-renodx-control.addon64",path=@"C:\Isolated\"+(feeder?"dlss5-feed.addon64":"syncore-renodx-control.addon64"),sha256=new string('C',64)}};
        if(runtime)components.Add(new{name="nvngx_dlssnr.dll",path=@"C:\Isolated\nvngx_dlssnr.dll",sha256=new string('A',64)});
        return JsonSerializer.SerializeToElement(new{sessionVerified=verified,session=new{pid=pid??session.Pid,startedUnixMs=session.Started.ToUnixTimeMilliseconds(),executable=executable??session.Executable,components,consumerLog=Line("ReShade initialized into '"+session.Executable+"'")+log,feederLog=feed}});
    }
    private static string Line(string text)=>DateTime.Now.ToString("HH:mm:ss.fff")+" "+text+"\n";
    [Fact]public void ElevatedRendererWorksWithoutAnyForeignProcessOrLocalLogFile()
    {
        var inspector=new BridgeDlss5SessionInspector();Assert.True(inspector.Update(session,Proof()));
        Assert.True(inspector.Running(session));Assert.True(inspector.ComponentsLoaded(session,Recipe()));Assert.NotNull(inspector.Logs(session));
        Assert.False(File.Exists(session.Executable));
    }
    [Theory][InlineData("pid")][InlineData("exe")][InlineData("unverified")][InlineData("hash")]
    public void IncorrectSessionAndLoadedComponentProofFailClosed(string kind)
    {
        var inspector=new BridgeDlss5SessionInspector();var accepted=inspector.Update(session,Proof(pid:kind=="pid"?732:null,executable:kind=="exe"?"other.exe":null,verified:kind!="unverified",consumerHash:kind=="hash"?new('D',64):null));
        if(kind=="hash"){Assert.True(accepted);Assert.False(inspector.ControlLoaded(session,Recipe()));}else Assert.False(accepted);
    }
    [Fact]public async Task NativeRelayedEvidenceRequiresRealEvaluationsAndConfirmsOffAfterZeroWindow()
    {
        var inspector=new BridgeDlss5SessionInspector();var monitor=new Dlss5RuntimeMonitor(session,gpu,Recipe(),"D3D12",inspector,true);
        inspector.Update(session,Proof(runtime:false));monitor.Command(false);monitor.ControlReadback(false);Assert.True(monitor.Read()!.ConfirmedOff);
        monitor.Command(true);monitor.ControlReadback(true);Assert.Null(monitor.Read());
        inspector.Update(session,Proof());Assert.False(monitor.Read()!.Enabled);
        await Task.Delay(10);var created=Line("feature 18 created via the signed snippet");var evaluated=Line("inline feature 18 evaluation succeeded (count=60, NR input 2560x1440)");
        inspector.Update(session,Proof(created+evaluated));var on=monitor.Read()!;Assert.True(on.Enabled);Assert.Equal(60,on.Evaluations);Assert.Equal(0,on.FramesProcessed);
        monitor.Command(false);monitor.ControlReadback(false);Assert.False(monitor.Read()!.ConfirmedOff);
        await Task.Delay(10);inspector.Update(session,Proof(created+evaluated+Line("telemetry t=60.01s win=0.001s presents=1 nr[evals=0 cpu_us_avg=0]")));Assert.True(monitor.Read()!.ConfirmedOff);
        inspector.Update(session,Proof(verified:false));Assert.Null(monitor.Read());
    }
    [Fact]public async Task NativeOffRequiresTwoDistinctAuthenticatedReportsAndDoesNotReuseThem()
    {
        var inspector=new BridgeDlss5SessionInspector();var monitor=new Dlss5RuntimeMonitor(session,gpu,Recipe(),"D3D12",inspector,true);
        inspector.Update(session,Proof());monitor.Command(true);monitor.ControlReadback(true,10);await Task.Delay(10);
        var log=Line("feature 18 created via the signed snippet")+Line("inline feature 18 evaluation succeeded (count=60, NR input 2560x1440)");
        inspector.Update(session,Proof(log));Assert.True(monitor.Read()!.Enabled);
        monitor.Command(false);monitor.ControlReadback(false,11);Assert.False(monitor.Read()!.ConfirmedOff);
        monitor.ControlReadback(false,11);Assert.False(monitor.Read()!.ConfirmedOff);
        monitor.ControlReadback(false,10);Assert.False(monitor.Read()!.ConfirmedOff);
        monitor.ControlReadback(false,12);Assert.True(monitor.Read()!.ConfirmedOff);Assert.False(monitor.Read()!.Enabled);
        await Task.Delay(10);inspector.Update(session,Proof(log+Line("inline feature 18 evaluation succeeded (count=600, NR input 2560x1440)")));
        Assert.False(monitor.Read()!.ConfirmedOff);monitor.ControlReadback(false,13);Assert.False(monitor.Read()!.ConfirmedOff);
        monitor.Command(true);monitor.ControlReadback(true,13);Assert.False(monitor.Read()!.Enabled);
        monitor.Command(false);monitor.ControlReadback(false,14);Assert.False(monitor.Read()!.ConfirmedOff);
        inspector.Update(session,Proof(verified:false));monitor.ControlReadback(false,15);Assert.Null(monitor.Read());
    }
    [Fact]public async Task FeederUsesTheSameAuthenticatedInspectorAndStillRequiresDeliveries()
    {
        var inspector=new BridgeDlss5SessionInspector();var monitor=new Dlss5RuntimeMonitor(session,gpu,Recipe(true),"D3D11",inspector);
        monitor.Command(true);await Task.Delay(10);
        var log=Line("feature 18 created via the signed snippet")+Line("inline feature 18 evaluation succeeded (count=3, NR input 1920x1080)");
        var feed=Line("Feeder log")+"host: "+session.Executable+"\n"+Line("config: enabled=1 mode=2")+Line("feature ready:");
        inspector.Update(session,Proof(log,feed,feeder:true));Assert.False(monitor.Read()!.Enabled);
        await Task.Delay(10);inspector.Update(session,Proof(log,feed+Line("[feed] frame 3 delivered"),feeder:true));Assert.True(monitor.Read()!.Enabled);
    }
    [Fact]public async Task StaleAuthenticatedStatusCannotKeepRuntimeAlive()
    {
        var inspector=new BridgeDlss5SessionInspector();inspector.Update(session,Proof());Assert.True(inspector.Running(session));await Task.Delay(3100);Assert.False(inspector.Running(session));Assert.Null(inspector.Logs(session));
    }
}
