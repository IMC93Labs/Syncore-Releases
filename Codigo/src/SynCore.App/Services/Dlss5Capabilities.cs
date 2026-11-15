using System.Text.RegularExpressions;

namespace SynCore.App.Services;

internal sealed record Dlss5Gpu(string Luid,uint Vendor,uint Device,uint Subsystem,string Model,uint? Architecture,string? Driver)
{
    internal bool IsLaptop=>Model.Contains("Laptop",StringComparison.OrdinalIgnoreCase);
    public string ArchitectureName=>Architecture switch{6=>"Turing",7=>"Ampere",8=>"Ada Lovelace",9=>"Hopper",10=>"Blackwell",_=>"No identificada"};
}
internal sealed record Dlss5HardwareObservation(IReadOnlyList<Dlss5Gpu> Adapters,string? RenderingLuid=null,string? Executable=null,bool SessionAlive=false);
internal sealed record Dlss5Session(int Pid,DateTimeOffset Started,string Executable);
internal interface IDlss5HardwareProbe
{
    Task<Dlss5HardwareObservation> ReadAsync(int? pid,DateTimeOffset? started,CancellationToken ct);
}
internal static class Dlss5Capabilities
{
    // Product policy, independent of the UI and of any test or user preference.
    // Blackwell alone is insufficient: RTX PRO and datacenter boards are not GeForce RTX 50.
    internal static bool SupportsFamily(Dlss5Gpu gpu)=>gpu.Vendor==0x10de&&
        Regex.IsMatch(gpu.Model,@"\bGeForce\s+RTX\s+50\d{2}(?:\s+(?:Ti|SUPER))*(?:\s+Laptop)?(?:\s+GPU)?$",RegexOptions.IgnoreCase);
    internal static bool Supports(Dlss5Gpu gpu)=>SupportsFamily(gpu)&&gpu.Architecture==10&&!string.IsNullOrWhiteSpace(gpu.Driver);
    internal static bool ExperimentalSwapper(Dlss5Gpu gpu)=>gpu.Vendor==0x10de&&gpu.Architecture==8&&!string.IsNullOrWhiteSpace(gpu.Driver)&&
        Regex.IsMatch(gpu.Model,@"\bGeForce\s+RTX\s+40\d{2}(?:\s+(?:Ti|SUPER))*(?:\s+Laptop)?(?:\s+GPU)?$",RegexOptions.IgnoreCase);
    internal static bool SupportsSwapper(Dlss5Gpu gpu)=>Supports(gpu)||ExperimentalSwapper(gpu);
    internal static Dlss5Gpu? RenderingGpu(Dlss5HardwareObservation hardware)=>hardware.RenderingLuid is null?null:
        hardware.Adapters.SingleOrDefault(g=>string.Equals(g.Luid,hardware.RenderingLuid,StringComparison.OrdinalIgnoreCase));
    // No default/most powerful/system-wide GPU guess on hybrid laptops.
    internal static string? RenderingLuid(IEnumerable<(int Pid,string Luid,string Engine,double Usage)> samples,int pid)
    {
        var ids=samples.Where(s=>s.Pid==pid&&(s.Engine is "3D" or "Graphics")&&double.IsFinite(s.Usage)&&s.Usage>0)
            .Select(s=>s.Luid).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        return ids.Length==1?ids[0]:null;
    }
}
