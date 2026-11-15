namespace SynCore.ControllerVirtualization.Shared;
internal sealed record CpuTemperatureReading(DateTimeOffset Timestamp,double? Celsius,string? Sensor=null,string? Identifier=null,string? Error=null)
{
    public static bool IsPackage(string name)=>name.Contains("Package",StringComparison.OrdinalIgnoreCase)||name.Contains("Tctl",StringComparison.OrdinalIgnoreCase)||name.Contains("Tdie",StringComparison.OrdinalIgnoreCase);
    public double? FreshValue(DateTimeOffset now)=>Celsius is {} value&&double.IsFinite(value)&&value is >=0 and <=150&&now-Timestamp>=TimeSpan.FromSeconds(-1)&&now-Timestamp<=TimeSpan.FromSeconds(5)&&Sensor is {} name&&IsPackage(name)&&Identifier is {} id&&(id.StartsWith("/intelcpu/",StringComparison.OrdinalIgnoreCase)||id.StartsWith("/amdcpu/",StringComparison.OrdinalIgnoreCase))?value:null;
}
