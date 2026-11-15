using System.Text.Json;
using SynCore.App.Services;
using Xunit;
namespace SynCore.Infrastructure.Tests;

public sealed class Dlss5CompanionTests
{
    private readonly Dlss5Session session=new(731,DateTimeOffset.UtcNow.AddSeconds(-2),@"C:\Isolated\Game32.exe");
    private readonly string host=@"C:\Isolated\host64\dlss5-feed-host64.exe";
    private static string Line(string text)=>DateTime.Now.ToString("HH:mm:ss.fff")+" "+text+"\n";
    private static Dlss5Recipe Recipe()=>new("fixture",new(0,0),[new("bridge","1",new Uri("https://example.invalid"),"","MIT",new Uri("https://example.invalid"),false,[new("control","syncore-renodx-control.addon64",new('C',64))])],new('A',64),"fixture",new('B',64),2,"");
    private JsonElement Proof(string consumer="",string feed="",bool wrongParent=false,bool wrongPath=false)=>JsonSerializer.SerializeToElement(new{sessionVerified=true,session=new{
        version=2,pid=session.Pid,startedUnixMs=session.Started.ToUnixTimeMilliseconds(),executable=session.Executable,
        transport=new{pid=123,parentPid=wrongParent?732:731,startedUnixMs=session.Started.AddSeconds(1).ToUnixTimeMilliseconds(),executable=host},
        components=new[]{new{name="renodx-dlss5.addon64",path=@"C:\Isolated\host64\renodx-dlss5.addon64",sha256=new string('B',64)},new{name="syncore-renodx-control.addon64",path=wrongPath?@"C:\Isolated\syncore-renodx-control.addon64":@"C:\Isolated\host64\syncore-renodx-control.addon64",sha256=new string('C',64)},new{name="nvngx_dlssnr.dll",path=@"C:\Isolated\host64\nvngx_dlssnr.dll",sha256=new string('A',64)}},
        consumerLog=Line("ReShade initialized into '"+host+"'")+consumer,
        feederLog=Line("Feeder log")+"host: "+session.Executable+"\n"+feed}});
    [Fact]public async Task CompanionStandbyIsOffAndOnStillRequiresItsOwnDeliveredFrames()
    {
        var inspector=new BridgeDlss5SessionInspector();var gpu=new Dlss5Gpu("gpu",0x10de,1,1,"NVIDIA GeForce RTX 4070",8,"617.14");
        var monitor=new Dlss5RuntimeMonitor(session,gpu,Recipe(),"D3D11",inspector,companion:true);
        inspector.Update(session,Proof(feed:Line("config: enabled=1 mode=1")));monitor.Command(false);monitor.ControlReadback(false);Assert.True(monitor.Read()!.ConfirmedOff);
        monitor.Command(true);monitor.ControlReadback(true);await Task.Delay(10);
        var consumer=Line("feature 18 created via the signed snippet")+Line("inline feature 18 evaluation succeeded (count=3, NR input 640x360)");
        var feed=Line("config: enabled=1 mode=2");inspector.Update(session,Proof(consumer,feed));Assert.False(monitor.Read()!.Enabled);
        await Task.Delay(10);inspector.Update(session,Proof(consumer,feed+Line("[feed] frame 3 delivered")));Assert.False(monitor.Read()!.Enabled);
        await Task.Delay(10);inspector.Update(session,Proof(consumer,feed+Line("[feed32] frame 3 delivered")));Assert.True(monitor.Read()!.Enabled);
    }
    [Fact]public void CompanionCannotUseAnotherParentOrGameRootControl()
    {
        var inspector=new BridgeDlss5SessionInspector();Assert.False(inspector.Update(session,Proof(wrongParent:true)));
        Assert.True(inspector.Update(session,Proof(wrongPath:true)));Assert.False(inspector.ControlLoaded(session,Recipe()));
        Assert.True(inspector.Update(session,Proof()));Assert.True(inspector.ComponentsLoaded(session,Recipe()));Assert.Equal(host,inspector.ConsumerExecutable(session));
    }
}
