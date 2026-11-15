using SynCore.App.Services;
using System.Text.Json;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class Dlss5ConsolidationTests
{
    private sealed class Hardware:IDlss5HardwareProbe
    {public Task<Dlss5HardwareObservation> ReadAsync(int? pid,DateTimeOffset? started,CancellationToken ct)=>Task.FromResult(new Dlss5HardwareObservation([new("gpu",0x10de,1,1,"NVIDIA GeForce RTX 5070",10,"617.14")]));}
    [Theory][InlineData(false,false)][InlineData(true,false)][InlineData(true,true)]
    public async Task PartialInstallationAllowsNormalLaunchOnlyAfterConfirmedRestore(bool recovered,bool nested)
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-launch-recovery-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try
        {
            string? directory=null;for(var parent=new DirectoryInfo(AppContext.BaseDirectory);parent is not null;parent=parent.Parent){var candidate=Path.Combine(parent.FullName,"tools","Dlss5SwapperBackend");if(File.Exists(Path.Combine(candidate,"index.js"))){directory=candidate;break;}}
            Assert.NotNull(directory);var exe=Path.Combine(root,nested?"renderer/test.exe":"test.exe");Directory.CreateDirectory(Path.GetDirectoryName(exe)!);await File.WriteAllTextAsync(exe,"original");var entry=Path.Combine(root,"host.js");
            if(nested){Directory.CreateDirectory(Path.Combine(root,"_DLSS5_Backup"));await File.WriteAllTextAsync(Path.Combine(root,"_DLSS5_Backup","manifest.json"),"owned fixture");}
            var version=JsonSerializer.Serialize(new{protocol=1,commit=Dlss5SwapperClient.ReviewedCommit,adapterRevision=Dlss5SwapperClient.AdapterRevision,consumerSha256=Dlss5SwapperClient.ConsumerHash,bridgeProtocol=1,bridgeSha256=Dlss5SwapperClient.BridgeHash,electron=false,simulated=false});
            var script="""
                const fs=require('fs'),path=require('path'),root=$ROOT$;
                const manifest=path.join(root,'_DLSS5_Backup','manifest.json');
                require('readline').createInterface({input:process.stdin}).on('line',line=>{
                  const r=JSON.parse(line);let result,error;
                  if(r.method==='GetVersion')result=$VERSION$;
                  else if(r.method==='AnalyzeGame'){fs.writeFileSync(path.join(root,'analyzed.json'),JSON.stringify(r.args.gameDir));result={gameDir:root,antiCheat:false,recommendedRoute:'native',conflict:null,productionPreparationAvailable:true};}
                  else if(r.method==='ValidatePreparation')result={state:'NotPrepared',valid:false};
                  else if(r.method==='PrepareGame'){fs.mkdirSync(path.dirname(manifest),{recursive:true});fs.writeFileSync(manifest,'owned fixture');error={code:'InjectedFailure',message:'after install'};}
                  else if(r.method==='RestoreOriginals'){if($RECOVERED$){fs.unlinkSync(manifest);result={restored:true};}else error={code:'ExternalChange',message:'preserve bytes'};}
                  console.log(JSON.stringify({id:r.id,protocol:1,result,error}));
                });
                """;
            await File.WriteAllTextAsync(entry,script.Replace("$ROOT$",JsonSerializer.Serialize(root)).Replace("$VERSION$",version).Replace("$RECOVERED$",JsonSerializer.Serialize(recovered)));
            using var client=new Dlss5SwapperClient(directory!,entry);var backend=new Dlss5SwapperBackend(new Hardware(),client);
            Assert.Equal(recovered,await backend.PrepareForLaunchAsync(exe));Assert.Equal(Dlss5PreparationPhase.Failed,backend.PreparationPhase);
            Assert.Equal(!recovered,File.Exists(Path.Combine(root,"_DLSS5_Backup","manifest.json")));Assert.Equal("original",await File.ReadAllTextAsync(exe));
            Assert.Equal(root,JsonSerializer.Deserialize<string>(await File.ReadAllTextAsync(Path.Combine(root,"analyzed.json"))));
        }
        finally{Directory.Delete(root,true);}
    }
    private sealed class Inspector:IDlss5SessionInspector
    {
        public bool Loaded=true;
        public bool Running(Dlss5Session session)=>true;
        public bool ComponentsLoaded(Dlss5Session session,Dlss5Recipe recipe)=>Loaded;
        public bool ControlLoaded(Dlss5Session session,Dlss5Recipe recipe)=>true;
    }
    private sealed class Logs:IDisposable
    {
        internal readonly string Root=Path.Combine(Path.GetTempPath(),"syncore-nr-consolidation-"+Guid.NewGuid().ToString("N"));
        internal readonly Dlss5Session Session;
        internal readonly Dlss5Gpu Gpu=new("gpu",0x10de,1,1,"NVIDIA GeForce RTX 5070",10,"617.14");
        internal readonly Dlss5Recipe Recipe=new("fixture",new(0,0),[],new('A',64),"fixture",new('B',64),2,"");
        internal Logs(){Directory.CreateDirectory(Root);Session=new(7,DateTimeOffset.UtcNow.AddSeconds(-2),Path.Combine(Root,"Game.exe"));Append("ReShade initialized into '"+Session.Executable+"'");}
        internal void Append(string text)=>File.AppendAllText(Path.Combine(Root,"ReShade.log"),DateTime.Now.ToString("HH:mm:ss.fff")+" "+text+"\n");
        public void Dispose()=>Directory.Delete(Root,true);
    }
    [Fact]
    public async Task NativePinnedInlineOffOnOffOnDoesNotInventPresentedFrames()
    {
        using var f=new Logs();var monitor=new Dlss5RuntimeMonitor(f.Session,f.Gpu,f.Recipe,"D3D12",new Inspector(),true);
        monitor.Command(false);monitor.ControlReadback(false);Assert.True(monitor.Read()!.ConfirmedOff);
        monitor.Command(true);monitor.ControlReadback(true);await Task.Delay(10);
        f.Append("DLSS5 Generic: feature 18 created via the signed snippet after DLSS/DLAA for NR input 2560x1440 -> output 2560x1440");
        f.Append("DLSS5 Generic: inline feature 18 evaluation succeeded (count=60, NR input 2560x1440)");
        var proof=monitor.Read()!;Assert.True(proof.Enabled);Assert.Equal(0,proof.FramesProcessed);Assert.Equal(60,proof.Evaluations);
        var route=new Dlss5Route(Dlss5RouteKind.Adapted,f.Recipe.RuntimeHash,new(0,0),true);
        Assert.False(Dlss5Service.Confirms(proof,f.Session,f.Gpu,route,0));
        Assert.True(Dlss5Service.Confirms(proof,f.Session,f.Gpu,route with{AllowsEvaluationEvidence=true},0));
        monitor.Command(false);monitor.ControlReadback(false);Assert.False(monitor.Read()!.ConfirmedOff);
        var offConfirmationAfter=DateTimeOffset.UtcNow;await Task.Delay(10);f.Append("DLSS5 Generic: telemetry t=60.01s win=0.001s presents=1 nr[evals=0 cpu_us_avg=0]");var off=monitor.Read()!;Assert.True(off.ConfirmedOff);Assert.True(off.Timestamp>=offConfirmationAfter);
        monitor.Command(true);monitor.ControlReadback(true);Assert.False(monitor.Read()!.Enabled);
        await Task.Delay(10);f.Append("DLSS5 Generic: inline feature 18 evaluation succeeded (count=600, NR input 2560x1440)");Assert.True(monitor.Read()!.Enabled);
    }
    [Fact]
    public async Task NativeTelemetryRequiresFeatureAndFreshWindowNotReadbackOrOldEvaluations()
    {
        using var f=new Logs();var monitor=new Dlss5RuntimeMonitor(f.Session,f.Gpu,f.Recipe,"D3D12",new Inspector(),true);
        monitor.Command(true);monitor.ControlReadback(true);await Task.Delay(10);
        f.Append("telemetry t=60.01s win=0.001s presents=2 nr[evals=2 cpu_us_avg=20]");Assert.False(monitor.Read()!.Enabled);
        f.Append("feature 18 created via the signed snippet");Assert.False(monitor.Read()!.Enabled);
        await Task.Delay(10);f.Append("telemetry t=80.01s win=0.001s presents=2 nr[evals=2 cpu_us_avg=20]");Assert.False(monitor.Read()!.Enabled);
        await Task.Delay(10);f.Append("inline feature 18 evaluation succeeded (count=1, NR input 2560x1440)");Assert.True(monitor.Read()!.Enabled);
        monitor.Command(true);monitor.ControlReadback(true);Assert.False(monitor.Read()!.Enabled);
        await Task.Delay(10);f.Append("telemetry t=90.01s win=30.00s presents=2 nr[evals=2 cpu_us_avg=20]");Assert.False(monitor.Read()!.Enabled);
        await Task.Delay(10);f.Append("telemetry t=120.01s win=0.001s presents=2 nr[evals=2 cpu_us_avg=20]");Assert.True(monitor.Read()!.Enabled);
    }
    [Fact]
    public async Task NativeOffBeforeLazyRuntimeLoadCannotBePromotedToOnWithoutLoadedRuntime()
    {
        using var f=new Logs();var inspector=new Inspector{Loaded=false};var monitor=new Dlss5RuntimeMonitor(f.Session,f.Gpu,f.Recipe,"D3D12",inspector,true);
        monitor.Command(false);monitor.ControlReadback(false);Assert.True(monitor.Read()!.ConfirmedOff);
        monitor.Command(true);monitor.ControlReadback(true);await Task.Delay(10);f.Append("feature 18 created via the signed snippet");f.Append("inline feature 18 evaluation succeeded (count=60, NR input 2560x1440)");
        Assert.Null(monitor.Read());inspector.Loaded=true;Assert.True(monitor.Read()!.Enabled);
        inspector.Loaded=false;Assert.Null(monitor.Read());
    }
}
