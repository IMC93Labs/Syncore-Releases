using System.IO;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

// Positive runtime records are isolated protocol fixtures, never GPU execution.
public sealed class Dlss5OrchestrationTests
{
    private static Dlss5Gpu Gpu(string model="NVIDIA GeForce RTX 5070",uint arch=10,string driver="617.14")=>new("gpu",0x10de,1,1,model,arch,driver);
    private static Dlss5Recipe Recipe=>new("fixture",new(600,0),[],new('A',64),"fixture",new('B',64),2,"Provider@Provider.fx");
    private static Dlss5Compatibility Rule(string hash="hash",Dlss5AdapterKind kind=Dlss5AdapterKind.Feeder)=>new(hash,"D3D12",kind,"fixture",new(600,0),new(620,0),true,true);
    private static readonly IReadOnlySet<Dlss5AdapterKind> Adapters=new HashSet<Dlss5AdapterKind>{Dlss5AdapterKind.Feeder};
    [Theory][InlineData("NVIDIA GeForce RTX 5070")][InlineData("NVIDIA GeForce RTX 5080")][InlineData("NVIDIA GeForce RTX 5090")][InlineData("NVIDIA GeForce RTX 5070 Laptop GPU")]
    public void ReviewedFeederRouteResolvesRtx50(string model)
    {var game=new Dlss5GameCapabilities("game.exe","hash","D3D12",true,false,"",false,true);Assert.NotNull(new Dlss5RouteResolver([Rule()]).Resolve(game,Gpu(model),Adapters));}
    [Fact]public void ResolverRejectsUnknownUnsafeAndUnimplementedRoutes()
    {
        var game=new Dlss5GameCapabilities("game.exe","hash","D3D12",true,false,"",false,true);var resolver=new Dlss5RouteResolver([Rule()]);
        foreach(var rejected in new[]{game with{X64=false},game with{HasAntiCheat=true},game with{ApiConfirmed=false},game with{Api="Vulkan"},game with{ExecutableHash="updated"},game with{HasDlss=true}})Assert.Null(resolver.Resolve(rejected,Gpu(),Adapters));
        Assert.Null(resolver.Resolve(game,Gpu("NVIDIA GeForce RTX 4070 Laptop GPU",8),Adapters));Assert.Null(resolver.Resolve(game,Gpu(driver:"599.0"),Adapters));Assert.Null(resolver.Resolve(game,Gpu(driver:"621.0"),Adapters));
        Assert.Null(new Dlss5RouteResolver([Rule() with{OfflineOnly=false}]).Resolve(game,Gpu(),Adapters));Assert.Null(new Dlss5RouteResolver([Rule() with{InputsValidated=false}]).Resolve(game,Gpu(),Adapters));
        Assert.Null(new Dlss5RouteResolver([Rule(kind:Dlss5AdapterKind.NativeBridge)]).Resolve(game with{HasDlss=true},Gpu(),Adapters));
    }
    [Fact]public async Task Rtx40PrelaunchDoesNotAnalyzeDownloadOrPrepare()
    {
        using var f=new Fixture();var handler=new Download([]);using var http=new HttpClient(handler);var probe=new Probe(Gpu("NVIDIA GeForce RTX 4070 Laptop GPU",8));
        var orchestration=new Dlss5Orchestration(probe,new(http,Path.Combine(f.Root,"cache")),f.Preparations,new Inspector(),[],new Dictionary<string,Dlss5Recipe>());
        Assert.True(await orchestration.PrepareForLaunchAsync(f.Executable));Assert.Equal(0,handler.Calls);Assert.Null(f.Preparations.Read(f.Executable));Assert.Equal("game-original",File.ReadAllText(f.Executable));
    }
    [Fact]public async Task ComponentArchiveAndFilesArePinnedAndCacheIsReused()
    {
        using var f=new Fixture();byte[] bytes=Archive("addon.dll","component");var handler=new Download(bytes);using var http=new HttpClient(handler);var manager=new Dlss5ComponentManager(http,Path.Combine(f.Root,"components"));var component=Component(bytes);
        var first=await manager.GetAsync(component,default);var second=await manager.GetAsync(component,default);Assert.Equal(1,handler.Calls);Assert.Equal(first["addon.dll"],second["addon.dll"]);Assert.Equal("component",File.ReadAllText(first["addon.dll"]));
        var componentRoot=Directory.GetParent(Path.GetDirectoryName(first["addon.dll"])!)!.FullName;
        Assert.True(File.Exists(Path.Combine(componentRoot,"component.json")));
    }
    [Fact]public async Task AuditedRealFeederArchiveCanBeManagedWithoutLoadingItsCode()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_TEST_AUDITED_FEEDER_ARCHIVE")!="1")return;
        using var f=new Fixture();var source=new DirectoryInfo(AppContext.BaseDirectory);
        while(source.Name!="Codigo")source=source.Parent??throw new IOException("Repositorio de auditoría ausente");
        var archive=Path.Combine(source.FullName,"artifacts","dlss5-orchestration-audit","DLSS5-Feeder-1.18.0-beta.1.zip");var bytes=File.ReadAllBytes(archive);
        var component=new Dlss5Component("jlrouzies-fr/DLSS5-Feeder","1.18.0-beta.1",new("https://github.com/jlrouzies-fr/DLSS5-Feeder/releases/download/v1.18.0-beta.1/DLSS5-Feeder-1.18.0-beta.1.zip"),
            "DF5E5DD5D15A88DE73885AD164FE6BF9E6CAFC728DB1133B9BE3FC8A25F5BBCB","MIT",new("https://github.com/jlrouzies-fr/DLSS5-Feeder/blob/7b41f5f3e57c260dec6012695c258e876fdfe6c5/LICENSE"),true,
            [new("dlss5-feed.addon64","dlss5-feed.addon64","0BA63410222478E5D17AB760763868D8D4AA25CA4C3D347B03FDE145D94A756D")]);
        using var http=new HttpClient(new Download(bytes));var files=await new Dlss5ComponentManager(http,Path.Combine(f.Root,"cache")).GetAsync(component,default);
        Assert.Equal(component.Files[0].Sha256,Dlss5GameAnalyzer.Hash(files["dlss5-feed.addon64"]));Assert.False(File.Exists(Path.Combine(f.Game,"dlss5-feed.addon64")));
    }
    [Theory][InlineData("license")][InlineData("origin")][InlineData("archive")][InlineData("file")][InlineData("traversal")]
    public async Task UnsafeComponentIsNotAccepted(string cause)
    {
        using var f=new Fixture();byte[] bytes=Archive("addon.dll","component");using var http=new HttpClient(new Download(bytes));var manager=new Dlss5ComponentManager(http,Path.Combine(f.Root,"cache"));var c=Component(bytes);
        c=cause switch{"license"=>c with{DistributionReviewed=false},"origin"=>c with{Download=new("https://example.com/package.zip")},"archive"=>c with{Sha256=new('A',64)},"file"=>c with{Files=[c.Files[0] with{Sha256=new('A',64)}]},_=>c with{Files=[c.Files[0] with{Target="../escape.dll"}]}};
        await Assert.ThrowsAsync<IOException>(()=>manager.GetAsync(c,default));Assert.False(File.Exists(Path.Combine(f.Root,"escape.dll")));
    }
    [Fact]public void PreparationStartsOffKeepsInfrastructureAndCanBeReusedAndRestored()
    {
        using var f=new Fixture();f.Prepare();var cfg=Path.Combine(f.Game,"dlss5-feed.cfg");Assert.Contains("enabled=1\nmode=0\n",File.ReadAllText(cfg));Assert.True(f.Preparations.Reusable(f.Executable,Gpu(),Recipe));
        f.Preparations.WriteMode(f.Executable,true);Assert.Contains("enabled=1\nmode=2\n",File.ReadAllText(cfg));Assert.True(f.Preparations.Reusable(f.Executable,Gpu(),Recipe));f.Preparations.WriteMode(f.Executable,false);
        Assert.False(f.Preparations.Reusable(f.Executable,Gpu(driver:"618.0"),Recipe));f.Preparations.Restore(f.Executable);Assert.Equal("game-original",File.ReadAllText(f.Executable));Assert.False(File.Exists(cfg));Assert.False(File.Exists(Path.Combine(f.Game,"addon.dll")));Assert.Null(f.Preparations.Read(f.Executable));
    }
    [Fact]public void ChangedGameAndDependencyInvalidateReuseWithoutOverwritingUpdates()
    {
        using var f=new Fixture();File.WriteAllText(Path.Combine(f.Game,"sl.dlss.dll"),"dependency");f.Prepare();File.WriteAllText(Path.Combine(f.Game,"sl.dlss.dll"),"steam-update");Assert.False(f.Preparations.Reusable(f.Executable,Gpu(),Recipe));
        File.WriteAllText(Path.Combine(f.Game,"addon.dll"),"steam-update");Assert.Throws<IOException>(()=>f.Preparations.Restore(f.Executable));Assert.Equal("steam-update",File.ReadAllText(Path.Combine(f.Game,"addon.dll")));Assert.NotNull(f.Preparations.Read(f.Executable));
    }
    [Fact]public void UnknownConfigurationIsPreservedRatherThanApprovedAsOwned()
    {
        using var f=new Fixture();f.Prepare();File.AppendAllText(Path.Combine(f.Game,"ReShade.ini"),"\nexternal-change=1\n");Assert.False(f.Preparations.Reusable(f.Executable,Gpu(),Recipe));Assert.Throws<IOException>(()=>f.Preparations.Restore(f.Executable));Assert.Contains("external-change",File.ReadAllText(Path.Combine(f.Game,"ReShade.ini")));
    }
    [Theory][InlineData(false)][InlineData(true)]public void ConfigRecoveryHandlesEitherSideOfRename(bool renameOccurred)
    {
        using var f=new Fixture();f.Prepare();var cfg=Path.Combine(f.Game,"dlss5-feed.cfg");string previous=Dlss5GameAnalyzer.Hash(cfg),content=File.ReadAllText(cfg).Replace("mode=0","mode=2");string next=Digest(Encoding.UTF8.GetBytes(content));
        File.WriteAllText(Path.Combine(f.Preparations.DirectoryFor(f.Executable),"config-intent.json"),JsonSerializer.Serialize(new{Previous=previous,Next=next,Content=content}));if(renameOccurred)File.WriteAllText(cfg,content,new UTF8Encoding(false));
        f.Preparations.RepairOwnIntent(f.Executable);Assert.True(f.Preparations.Reusable(f.Executable,Gpu(),Recipe));f.Preparations.WriteMode(f.Executable,false);f.Preparations.Restore(f.Executable);Assert.False(File.Exists(cfg));
    }
    [Fact]public void InterruptedPreparationRestoresFromTransactionBeforePublishingState()
    {
        using var f=new Fixture();f.Prepare();File.Delete(Path.Combine(f.Preparations.DirectoryFor(f.Executable),"preparation.json"));f.Preparations.RecoverInterrupted();Assert.False(File.Exists(Path.Combine(f.Game,"addon.dll")));Assert.Equal("game-original",File.ReadAllText(f.Executable));
    }
    [Fact]public async Task RuntimeConfirmsOffOnOffFromCurrentSessionRecordsOnly()
    {
        using var f=new Fixture();var session=new Dlss5Session(7,DateTimeOffset.UtcNow.AddSeconds(-2),f.Executable);var monitor=new Dlss5RuntimeMonitor(session,Gpu(),Recipe,"D3D12",new Inspector());
        f.Logs("feature 18 created via the signed snippet\nNR-VERDICT v3 state=DISABLED evals=0 submitted=0","config: enabled=1 mode=0\nfeature ready: synthetic DLAA");Assert.True(monitor.Read()!.ConfirmedOff);Assert.False(monitor.Read()!.Enabled);
        monitor.Command(true);await Task.Delay(10);f.Append("NR-VERDICT v3 state=ENGAGED evals=10 submitted=10","config: enabled=1 mode=2\n[feed] frame 10 delivered");Assert.True(monitor.Read()!.Enabled);Assert.Equal(Dlss5RuntimeStatus.Active,monitor.Status);
        monitor.Command(false);Assert.False(monitor.Read()!.ConfirmedOff);await Task.Delay(10);f.Append("NR-VERDICT v3 state=DISABLED evals=10 submitted=10","config: enabled=1 mode=0");Assert.True(monitor.Read()!.ConfirmedOff);Assert.False(monitor.Read()!.Enabled);
    }
    [Fact]public async Task CurrentSwapperInlineProcessingSurvivesReusedLogFilesAndRequiresFreshCycleEvidence()
    {
        using var f=new Fixture();var session=new Dlss5Session(7,DateTimeOffset.UtcNow.AddSeconds(-2),f.Executable);var monitor=new Dlss5RuntimeMonitor(session,Gpu(),Recipe,"D3D11",new Inspector());
        f.Logs("feature 18 created via the signed snippet","config: enabled=1 mode=0\nfeature ready: 2560x1440 DLAA");
        foreach(var name in new[]{"ReShade.log","dlss5-feed.log"})File.SetCreationTimeUtc(Path.Combine(f.Game,name),session.Started.UtcDateTime.AddMinutes(-5));
        Assert.True(monitor.Read()!.ConfirmedOff);
        monitor.Command(true);await Task.Delay(10);f.Append("inline feature 18 evaluation succeeded (count=1, NR input 2560x1440)","config: enabled=1 mode=2\n[feed] frame 2 delivered");
        Assert.True(monitor.Read()!.Enabled);Assert.Equal(2,monitor.Read()!.FramesProcessed);
        monitor.Command(false);await Task.Delay(10);f.Append("","config: enabled=1 mode=0");Assert.True(monitor.Read()!.ConfirmedOff);Assert.Equal(0,monitor.Read()!.Evaluations);
        monitor.Command(true);await Task.Delay(10);f.Append("","config: enabled=1 mode=2\n[feed] frame 3 delivered");Assert.False(monitor.Read()!.Enabled);
        await Task.Delay(10);f.Append("inline feature 18 evaluation succeeded (count=60, NR input 2560x1440)","[feed] frame 60 delivered");Assert.True(monitor.Read()!.Enabled);
    }
    [Theory][InlineData(true)][InlineData(false)]
    public async Task SecondOnTelemetryMayOverlapCommandOnlyWhenEarlierWindowWasConfirmedOff(bool offCoversWindow)
    {
        using var f=new Fixture();var start=DateTimeOffset.UtcNow.AddMinutes(-1);start=start.AddTicks(-(start.Ticks%TimeSpan.TicksPerMillisecond));var session=new Dlss5Session(7,start,f.Executable);var monitor=new Dlss5RuntimeMonitor(session,Gpu(),Recipe,"D3D11",new Inspector());
        string Stamp(DateTimeOffset at,string text)=>at.LocalDateTime.ToString("HH:mm:ss.fff")+" "+text+"\n";
        File.WriteAllText(Path.Combine(f.Game,"ReShade.log"),Stamp(start,"ReShade initialized into '"+f.Executable+"'")+Stamp(start.AddSeconds(5),"feature 18 created via the signed snippet"));
        var offAt=DateTimeOffset.UtcNow.AddSeconds(offCoversWindow?-40:-10);
        File.WriteAllText(Path.Combine(f.Game,"dlss5-feed.log"),Stamp(start,"dlss5-feed attached.")+Stamp(start,"host: "+f.Executable)+Stamp(offAt,"config: enabled=1 mode=0")+Stamp(offAt,"feature ready: DLAA")+Stamp(DateTimeOffset.UtcNow.AddSeconds(-1),"config: enabled=1 mode=0"));
        Assert.True(monitor.Read()!.ConfirmedOff);monitor.Command(true);await Task.Delay(10);
        f.Append("feature 18 created via the signed snippet","config: enabled=1 mode=2\n[feed] frame 3601 delivered");await Task.Delay(10);
        f.Append("telemetry t=90.01s win=30.00s nr[evals=10 cpu_us_avg=180]","");
        Assert.Equal(offCoversWindow,monitor.Read()!.Enabled);
        if(offCoversWindow){await Task.Delay(10);f.Append("telemetry t=120.01s win=30.00s nr[evals=1 cpu_us_avg=180]","");Assert.True(monitor.Read()!.Enabled);Assert.Equal(10,monitor.Read()!.Evaluations);}
    }
    [Theory][InlineData("only-sr")][InlineData("no-frames")][InlineData("old-evaluation")][InlineData("wrong-feeder-host")][InlineData("overlapping-telemetry")]
    public async Task CurrentInlinePartialOrStaleRecordsNeverConfirmNr(string cause)
    {
        using var f=new Fixture();var session=new Dlss5Session(7,DateTimeOffset.UtcNow.AddSeconds(-2),f.Executable);var monitor=new Dlss5RuntimeMonitor(session,Gpu(),Recipe,"D3D11",new Inspector());
        f.Logs((cause=="only-sr"?"feature 1":"feature 18")+" created via the signed snippet\ninline feature 18 evaluation succeeded (count=1, NR input 2560x1440)","feature ready: DLAA");
        monitor.Read();monitor.Command(true);await Task.Delay(10);
        f.Append(cause=="old-evaluation"?"":cause=="overlapping-telemetry"?"telemetry t=60.01s win=30.00s nr[evals=600 cpu_us_avg=188.58]":"inline feature 18 evaluation succeeded (count=60, NR input 2560x1440)","config: enabled=1 mode=2"+(cause=="no-frames"?"":"\n[feed] frame 60 delivered"));
        if(cause=="wrong-feeder-host"){var file=Path.Combine(f.Game,"dlss5-feed.log");File.WriteAllText(file,File.ReadAllText(file).Replace("host: "+f.Executable,"host: unrelated.exe"));}
        Assert.NotEqual(true,monitor.Read()?.Enabled);
    }
    [Theory][InlineData("wrong-owner")][InlineData("old-file")][InlineData("only-sr")][InlineData("no-frames")][InlineData("not-engaged")][InlineData("modules-missing")]
    public async Task InstallationRequestsOrPartialEvidenceNeverConfirmActive(string cause)
    {
        using var f=new Fixture();var session=new Dlss5Session(7,DateTimeOffset.UtcNow.AddSeconds(-2),f.Executable);var inspector=new Inspector{Loaded=cause!="modules-missing"};var monitor=new Dlss5RuntimeMonitor(session,Gpu(),Recipe,"D3D12",inspector);monitor.Command(true);await Task.Delay(10);
        f.Logs((cause=="only-sr"?"feature 1 created via the signed snippet":"feature 18 created via the signed snippet")+"\nNR-VERDICT v3 state="+(cause=="not-engaged"?"DISABLED":"ENGAGED")+" evals=10 submitted=10","config: enabled=1 mode=2\nfeature ready: synthetic DLAA"+(cause=="no-frames"?"":"\n[feed] frame 10 delivered"),cause=="wrong-owner"?"other.exe":null);
        if(cause=="old-file")File.WriteAllText(Path.Combine(f.Game,"ReShade.log"),session.Started.LocalDateTime.AddSeconds(-1).ToString("HH:mm:ss.fff")+" ReShade initialized into '"+f.Executable+"'\n");Assert.NotEqual(true,monitor.Read()?.Enabled);
    }
    [Fact]
    public async Task NativeReadbackAndEvaluationsWithoutOutputEvidenceNeverConfirmRuntimeActive()
    {
        using var f=new Fixture();var session=new Dlss5Session(7,DateTimeOffset.UtcNow.AddSeconds(-2),f.Executable);
        var monitor=new Dlss5RuntimeMonitor(session,Gpu(),Recipe,"D3D12",new Inspector(),true);
        f.Logs("feature 18 created via the signed snippet","");File.Delete(Path.Combine(f.Game,"dlss5-feed.log"));
        monitor.Command(true);await Task.Delay(10);monitor.ControlReadback(true);
        f.Append("pre-SR feature 18 evaluation succeeded (count=60, NR input 2560x1440)","");
        Assert.False(monitor.Read()!.Enabled);
        monitor.Command(false);monitor.ControlReadback(false);Assert.False(monitor.Read()!.ConfirmedOff);
        await Task.Delay(10);f.Append("telemetry t=60.01s win=0.001s nr[evals=0 cpu_us_avg=0]","");Assert.True(monitor.Read()!.ConfirmedOff);
    }
    [Fact]
    public async Task NativeOutputVerdictConfirmsOnlyCurrentFeatureAndCommandWithoutFeeder()
    {
        using var f=new Fixture();var session=new Dlss5Session(7,DateTimeOffset.UtcNow.AddSeconds(-2),f.Executable);
        var monitor=new Dlss5RuntimeMonitor(session,Gpu(),Recipe,"D3D12",new Inspector(),true);
        f.Logs("feature 18 created via the signed snippet","");File.Delete(Path.Combine(f.Game,"dlss5-feed.log"));
        monitor.Command(true);await Task.Delay(10);monitor.ControlReadback(true);
        f.Append("NR-VERDICT v3 state=ENGAGED evals=10 submitted=10","");Assert.True(monitor.Read()!.Enabled);
        monitor.Command(false);monitor.ControlReadback(false);Assert.False(monitor.Read()!.Enabled);
        monitor.Command(true);await Task.Delay(10);monitor.ControlReadback(true);Assert.False(monitor.Read()!.Enabled);
        f.Append("NR-VERDICT v3 state=ENGAGED evals=20 submitted=20","");Assert.True(monitor.Read()!.Enabled);
    }
    private static Dlss5Component Component(byte[] bytes)=>new("jlrouzies-fr/DLSS5-Feeder","fixture",new("https://github.com/jlrouzies-fr/DLSS5-Feeder/releases/download/fixture/package.zip"),Digest(bytes),"MIT",new("https://github.com/jlrouzies-fr/DLSS5-Feeder/blob/fixture/LICENSE"),true,[new("addon.dll","addon.dll",Digest(Encoding.UTF8.GetBytes("component")))]);
    private static string Digest(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    private static byte[] Archive(string name,string text){using var stream=new MemoryStream();using(var zip=new ZipArchive(stream,ZipArchiveMode.Create,true)){using var writer=new StreamWriter(zip.CreateEntry(name).Open());writer.Write(text);}return stream.ToArray();}
    private sealed class Download(byte[] bytes):HttpMessageHandler
    {internal int Calls;protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){Calls++;return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){RequestMessage=request,Content=new ByteArrayContent(bytes)});}}
    private sealed class Probe(Dlss5Gpu gpu):IDlss5HardwareProbe{public Task<Dlss5HardwareObservation> ReadAsync(int? pid,DateTimeOffset? started,CancellationToken ct)=>Task.FromResult(new Dlss5HardwareObservation([gpu]));}
    private sealed class Inspector:IDlss5SessionInspector{internal bool Loaded=true;public bool Running(Dlss5Session session)=>true;public bool ComponentsLoaded(Dlss5Session session,Dlss5Recipe recipe)=>Loaded;}
    private sealed class Fixture:IDisposable
    {
        internal readonly string Root=Path.Combine(Path.GetTempPath(),"syncore-dlss5-orchestration-"+Guid.NewGuid().ToString("N"));internal string Game=>Path.Combine(Root,"game");internal string Executable=>Path.Combine(Game,"fixture-never-running.exe");internal Dlss5PreparationManager Preparations{get;}
        internal Fixture(){Directory.CreateDirectory(Game);File.WriteAllText(Executable,"game-original");Preparations=new(Path.Combine(Root,"preparations"));}
        internal void Prepare(){var source=Path.Combine(Root,"addon-source");File.WriteAllText(source,"component");var game=new Dlss5GameCapabilities(Executable,Dlss5GameAnalyzer.Hash(Executable),"D3D12",true,false,Dlss5GameAnalyzer.ComponentFingerprint(Game,[]),false,true);Preparations.Prepare(game,Gpu(),Recipe,new Dictionary<string,string>{{"addon.dll",source}});}
        internal void Logs(string consumer,string feeder,string? owner=null){string at=DateTime.Now.ToString("HH:mm:ss.fff");File.WriteAllText(Path.Combine(Game,"ReShade.log"),at+" ReShade initialized into '"+(owner??Executable)+"'\n");File.WriteAllText(Path.Combine(Game,"dlss5-feed.log"),at+" dlss5-feed attached.\n"+at+" host: "+Executable+"\n");Append(consumer,feeder);}
        internal void Append(string consumer,string feeder){string Stamp(string value)=>string.Join("\n",value.Split('\n').Select(line=>DateTime.Now.ToString("HH:mm:ss.fff")+" "+line))+"\n";File.AppendAllText(Path.Combine(Game,"ReShade.log"),Stamp(consumer));File.AppendAllText(Path.Combine(Game,"dlss5-feed.log"),Stamp(feeder));}
        public void Dispose(){var resolved=Path.GetFullPath(Root);if(resolved.StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)&&Path.GetFileName(resolved).StartsWith("syncore-dlss5-orchestration-",StringComparison.Ordinal))Directory.Delete(resolved,true);}
    }
}
