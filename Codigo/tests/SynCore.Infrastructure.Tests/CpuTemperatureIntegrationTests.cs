using SynCore.App.Services;
using SynCore.Core;
using SynCore.ControllerVirtualization.Shared;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class CpuTemperatureIntegrationTests
{
    [Fact]public void OnlyFreshFiniteCpuPackageReadingsAreAccepted()
    {
        var now=DateTimeOffset.UtcNow;var reading=new CpuTemperatureReading(now,65,"CPU Package","/intelcpu/0/temperature/16");Assert.Equal(65,reading.FreshValue(now));
        foreach(var value in new double?[]{null,double.NaN,double.PositiveInfinity,-1,151})Assert.Null((reading with{Celsius=value}).FreshValue(now));
        Assert.Null(reading.FreshValue(now.AddSeconds(6)));Assert.Null((reading with{Timestamp=now.AddSeconds(2)}).FreshValue(now));Assert.Null((reading with{Sensor="Core #1"}).FreshValue(now));Assert.Null((reading with{Identifier="/gpu-nvidia/0"}).FreshValue(now));
        Assert.Equal(65,(reading with{Sensor="CPU (Tctl/Tdie)",Identifier="/amdcpu/0/temperature/0"}).FreshValue(now));
    }
    [Fact]public async Task StoppingTelemetryStopsHardwareResourcesWithoutChangingOtherMetrics()
    {
        var hardware=new Sampler();using var provider=new RealOsdTelemetryProvider(hardware,TimeSpan.FromMilliseconds(5),TimeSpan.FromMilliseconds(5),TimeSpan.FromMilliseconds(5));
        await provider.StartAsync();for(int i=0;i<200&&provider.CurrentSnapshot is null;i++)await Task.Delay(5);
        Assert.Equal(65,provider.CurrentSnapshot?.CpuTemperatureCelsius);Assert.Equal(49,provider.CurrentSnapshot?.GpuTemperatureCelsius);
        await provider.StopAsync();Assert.Equal(1,hardware.Stops);Assert.Null(provider.CurrentSnapshot);await provider.StopAsync();Assert.Equal(1,hardware.Stops);
        await provider.StartAsync();for(int i=0;i<200&&provider.CurrentSnapshot is null;i++)await Task.Delay(5);await provider.StopAsync();Assert.Equal(2,hardware.Stops);
    }
    [Fact]public void CpuRouteCannotElevateOrCreateVirtualDevices()
    {
        var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));var client=File.ReadAllText(Path.Combine(root,"src/SynCore.App/Services/CpuTemperatureBrokerSource.cs"));var relay=File.ReadAllText(Path.Combine(root,"src/SynCore.ControllerVirtualization/CpuTemperatureRelay.cs"));var server=File.ReadAllText(Path.Combine(root,"src/SynCore.ControllerBroker/CpuTemperatureSession.cs"));
        Assert.DoesNotContain("runas",client,StringComparison.OrdinalIgnoreCase);Assert.Contains("RuntimeStart",client);Assert.Contains("CpuTelemetry.version",client);Assert.DoesNotContain("CreateController",relay+server);Assert.DoesNotContain("HidHide",relay+server);Assert.Contains("IsCpuEnabled=true",server);Assert.DoesNotContain("IsGpuEnabled=true",server);Assert.Contains("computer?.Close()",server);
        var broker=File.ReadAllText(Path.Combine(root,"src/SynCore.ControllerBroker/Program.cs"));Assert.True(broker.IndexOf("BrokerAuthorization.ValidateClient",StringComparison.Ordinal)<broker.IndexOf("CpuTemperatureSession.Serve",StringComparison.Ordinal));Assert.True(broker.IndexOf("CpuTemperatureSession.Serve",StringComparison.Ordinal)<broker.IndexOf("deviceGate.WaitAsync(0",StringComparison.Ordinal));
    }
    [Fact]public async Task LiveCpuBrokerProbeWhenRequested()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_TEST_LIVE_CPU")!="1")return;
        var before=System.Diagnostics.Process.GetProcessesByName("SynCore.ControllerVirtualization").Select(p=>{using(p)return p.Id;}).ToHashSet();
        var readings=new List<double?>();using(var source=new CpuTemperatureBrokerSource()){for(int i=0;i<3;i++){readings.Add(source.Read());await Task.Delay(1100);}}
        var after=System.Diagnostics.Process.GetProcessesByName("SynCore.ControllerVirtualization").Select(p=>{using(p)return p.Id;}).ToHashSet();
        var output=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../artifacts/cpu-temperature-20261017/live-broker.json"));File.WriteAllText(output,System.Text.Json.JsonSerializer.Serialize(new{Elevated=new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator),Readings=readings,ExtraHelpers=after.Except(before).Count()}));
        Assert.All(readings,value=>Assert.InRange(value??double.NaN,0,150));Assert.Empty(after.Except(before));
    }
    private sealed class Sampler:IOsdHardwareSampler{public int Stops;public double? ReadCpuUsagePercent()=>20;public ulong? ReadRamUsageBytes()=>100;public double? ReadCpuTemperatureCelsius()=>65;public OsdGpuMetrics ReadGpu()=>new(30,49,100,"gpu");public void Reset(){}public void Stop()=>Stops++;public void Dispose(){}}
}
