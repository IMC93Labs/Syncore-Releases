using System.Text.Json;
using SynCore.App.Services;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class Dlss5SwapperLaunchTests
{
    [Fact]
    public void SingleFileBackendIsResolvedBesideExecutableNotExtractedAssembly()
    {
        var release=Path.Combine(Path.GetTempPath(),"release");
        var extraction=Path.Combine(Path.GetTempPath(),".net","SynCore","bundle");
        Assert.Equal(Path.Combine(release,"Dlss5SwapperBackend"),Dlss5SwapperBackend.BundledDirectory(Path.Combine(release,"SynCore.exe"),extraction));
        Assert.Equal(Path.Combine(extraction,"Dlss5SwapperBackend"),Dlss5SwapperBackend.BundledDirectory(null,extraction));
    }
    private sealed class Hardware(bool eligible):IDlss5HardwareProbe
    {public Task<Dlss5HardwareObservation> ReadAsync(int? pid,DateTimeOffset? started,CancellationToken ct)=>Task.FromResult(new Dlss5HardwareObservation([new("test",0x10de,0,0,eligible?"NVIDIA GeForce RTX 5090":"NVIDIA GeForce RTX 3070 Laptop GPU",eligible?10u:7u,"617.14")]));}
    private static string Backend{
        get{for(var d=new DirectoryInfo(AppContext.BaseDirectory);d is not null;d=d.Parent){var p=Path.Combine(d.FullName,"tools","Dlss5SwapperBackend");if(File.Exists(Path.Combine(p,"index.js")))return p;}throw new DirectoryNotFoundException();}}
    [Theory]
    [InlineData("crash")][InlineData("timeout")][InlineData("json")][InlineData("analyze-error")][InlineData("anti-cheat")][InlineData("ready")][InlineData("prepare")]
    public async Task DlssFailureNeverBlocksNormalLaunch(string scenario)
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-launch-test-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
        try{
            var exe=Path.Combine(root,"test.exe");await File.WriteAllTextAsync(exe,"inert");var entry=Path.Combine(root,"host.js");
            var script="const readline=require('readline');const scenario="+JsonSerializer.Serialize(scenario)+";let prepared=false;readline.createInterface({input:process.stdin}).on('line',line=>{const r=JSON.parse(line);if(scenario==='timeout')return;if(scenario==='crash')process.exit(1);if(scenario==='json'){console.log('bad json');return;}let result;if(r.method==='GetVersion')result={protocol:1,commit:'"+Dlss5SwapperClient.ReviewedCommit+"',adapterRevision:"+Dlss5SwapperClient.AdapterRevision+",consumerSha256:'342341f669f1d64e0c70c8593a07a2fab5075e073dfae97c331c9a6776260a0a',bridgeProtocol:1,bridgeSha256:'"+Dlss5SwapperClient.BridgeHash+"',electron:false,simulated:false};else if(r.method==='AnalyzeGame'){if(scenario==='analyze-error'){console.log(JSON.stringify({id:r.id,protocol:1,error:{code:'AnalysisFailed',message:'test'}}));return;}result={gameDir:"+JsonSerializer.Serialize(root)+",antiCheat:scenario==='anti-cheat',recommendedRoute:'feeder',conflict:null};}else if(r.method==='ValidatePreparation')result={state:scenario==='ready'||prepared?'Ready':'NotPrepared',valid:scenario==='ready'||prepared};else if(r.method==='PrepareGame'){prepared=true;result={state:'Ready',valid:true};}console.log(JSON.stringify({id:r.id,protocol:1,result}));});";
            await File.WriteAllTextAsync(entry,script);using var client=new Dlss5SwapperClient(Backend,entry,timeout:TimeSpan.FromMilliseconds(500));
            var backend=new Dlss5SwapperBackend(new Hardware(true),client);Assert.True(await backend.PrepareForLaunchAsync(exe));
            Assert.Equal(scenario is "ready" or "prepare"?Dlss5PreparationPhase.Ready:scenario=="anti-cheat"?Dlss5PreparationPhase.Unsupported:Dlss5PreparationPhase.Failed,backend.PreparationPhase);
        }finally{Directory.Delete(root,true);}
    }
    [Fact]
    public async Task Rtx30DoesNotEvenStartMissingBackend()
    {
        using var client=new Dlss5SwapperClient("C:\\not-a-backend");var backend=new Dlss5SwapperBackend(new Hardware(false),client);
        Assert.True(await backend.PrepareForLaunchAsync(Path.Combine(Backend,"runtime","node.exe")));Assert.Equal(Dlss5PreparationPhase.Unsupported,backend.PreparationPhase);
    }
    [Fact]
    public void Rtx40IsExperimentalOnlyForSwapperAndOlderFamiliesRemainBlocked()
    {
        var gpu=new Dlss5Gpu("test",0x10de,0,0,"NVIDIA GeForce RTX 4070 Laptop GPU",8,"617.14");
        Assert.True(Dlss5Capabilities.ExperimentalSwapper(gpu));Assert.True(Dlss5Capabilities.SupportsSwapper(gpu));Assert.False(Dlss5Capabilities.Supports(gpu));
        Assert.False(Dlss5Capabilities.SupportsSwapper(gpu with{Model="NVIDIA GeForce RTX 3070",Architecture=7}));
        Assert.False(Dlss5Capabilities.SupportsSwapper(gpu with{Model="NVIDIA GeForce RTX 2080",Architecture=6}));
        Assert.False(Dlss5Capabilities.SupportsSwapper(gpu with{Vendor=0x1002}));Assert.False(Dlss5Capabilities.SupportsSwapper(gpu with{Driver=null}));
    }
    [Fact]
    public void LatestCompatibleOnlyUsesReviewedProtocolAndAdapter()
    {
        var current=new Dlss5SwapperRelease("2.2.9",Dlss5SwapperClient.ReviewedCommit,1,new string('0',64),new Uri("https://example.invalid/reviewed.zip"));
        Assert.Equal(current,Dlss5SwapperBackendUpdater.LatestCompatible([current,current with{Version="9.0.0",Protocol=2},current with{Version="8.0.0",AdapterRevision=1},current with{Version="8.1.0",AdapterRevision=4},current with{Version="7.0.0",ConsumerSha256=new string('0',64)},current with{Version="6.0.0",BridgeProtocol=2},current with{Version="5.0.0",BridgeSha256=new string('0',64)}]));
    }
}


