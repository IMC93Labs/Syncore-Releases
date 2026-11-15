using System.IO;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;

namespace SynCore.App.Services;

internal enum Dlss5AdapterKind { NativeBridge, OptiScaler, Feeder }
internal sealed record Dlss5GameCapabilities(string Executable,string ExecutableHash,string Api,bool X64,bool HasDlss,
    string ComponentsFingerprint,bool HasAntiCheat,bool ApiConfirmed);
// Reviewed compatibility entries are shipped by SYNCORE, never supplied through preferences.
internal sealed record Dlss5Compatibility(string ExecutableHash,string Api,Dlss5AdapterKind Adapter,string RecipeId,
    Version MinimumDriver,Version? MaximumDriver,bool OfflineOnly,bool InputsValidated);
internal sealed class Dlss5RouteResolver(IReadOnlyList<Dlss5Compatibility> compatibility)
{
    internal Dlss5Compatibility? Resolve(Dlss5GameCapabilities game,Dlss5Gpu gpu,IReadOnlySet<Dlss5AdapterKind> installedAdapters)
    {
        if(!Dlss5Capabilities.Supports(gpu)||!game.X64||game.HasAntiCheat||!game.ApiConfirmed||!Version.TryParse(gpu.Driver,out var driver))return null;
        return compatibility.Where(c=>c.ExecutableHash.Equals(game.ExecutableHash,StringComparison.OrdinalIgnoreCase)&&
            c.Api==game.Api&&c.OfflineOnly&&c.InputsValidated&&driver>=c.MinimumDriver&&(c.MaximumDriver is null||driver<=c.MaximumDriver)&&
            installedAdapters.Contains(c.Adapter)&&((c.Adapter==Dlss5AdapterKind.Feeder&&!game.HasDlss)||
            (c.Adapter!=Dlss5AdapterKind.Feeder&&game.HasDlss)))
            .OrderBy(c=>c.Adapter).FirstOrDefault();
    }
}
internal static class Dlss5GameAnalyzer
{
    private static readonly string[] AntiCheat=["easyanticheat","eac_launcher","battleye","beservice","vgc","vanguard","ricochet","randgrid","faceit","xigncode","gameguard","javelin","anticheat","anti-cheat","anti_cheat","denuvoac","punkbuster","hoyokprotect","ace-base"];
    internal static string Hash(string path){using var stream=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(stream));}
    internal static Dlss5GameCapabilities Analyze(string executable,string? arguments=null)
    {
        executable=Path.GetFullPath(executable);var root=Path.GetDirectoryName(executable)!;
        Dlss5Paths.RejectLinks(executable);
        using var stream=File.OpenRead(executable);using var pe=new PEReader(stream);
        bool x64=pe.PEHeaders.CoffHeader.Machine==System.Reflection.PortableExecutable.Machine.Amd64;
        var imports=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var directory=pe.PEHeaders.PEHeader?.ImportTableDirectory;
        if(directory is {RelativeVirtualAddress:>0})
        {
            var entries=pe.GetSectionData(directory.Value.RelativeVirtualAddress).GetReader();
            for(int i=0;i<256&&entries.RemainingBytes>=20;i++)
            {
                var first=entries.ReadUInt32();entries.ReadUInt32();entries.ReadUInt32();int name=entries.ReadInt32();var thunk=entries.ReadUInt32();
                if(first==0&&name==0&&thunk==0)break;
                if(name<=0)continue;var reader=pe.GetSectionData(name).GetReader();var bytes=new List<byte>();
                while(reader.RemainingBytes>0&&bytes.Count<260){var b=reader.ReadByte();if(b==0)break;bytes.Add(b);}imports.Add(Encoding.ASCII.GetString(bytes.ToArray()));
            }
        }
        var candidates=new List<string>();
        foreach(var api in new[]{("d3d11.dll","D3D11"),("d3d12.dll","D3D12"),("vulkan-1.dll","Vulkan"),("opengl32.dll","OpenGL")})if(imports.Contains(api.Item1))candidates.Add(api.Item2);
        var apiName=candidates.Count==1?candidates[0]:"Unknown";
        if(File.Exists(Path.Combine(root,"UnityPlayer.dll")))
            apiName=arguments?.Contains("-force-vulkan",StringComparison.OrdinalIgnoreCase)==true?"Vulkan":
                arguments?.Contains("-force-d3d12",StringComparison.OrdinalIgnoreCase)==true?"D3D12":
                string.IsNullOrWhiteSpace(arguments)?"D3D11":"Unknown";
        var files=Directory.EnumerateFiles(root,"*",new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=false,AttributesToSkip=FileAttributes.ReparsePoint,MaxRecursionDepth=6}).Take(20001).ToArray();
        bool unbounded=files.Length>20000;
        bool protection=unbounded||files.Any(f=>AntiCheat.Any(a=>Path.GetRelativePath(root,f).Contains(a,StringComparison.OrdinalIgnoreCase)))||imports.Any(f=>AntiCheat.Any(a=>f.Contains(a,StringComparison.OrdinalIgnoreCase)));
        var dlss=files.Where(f=>Path.GetFileName(f).Equals("nvngx_dlss.dll",StringComparison.OrdinalIgnoreCase)||Path.GetFileName(f).StartsWith("sl.dlss",StringComparison.OrdinalIgnoreCase)).OrderBy(f=>f,StringComparer.OrdinalIgnoreCase).ToArray();
        return new(executable,Hash(executable),apiName,x64,dlss.Any(f=>Path.GetFileName(f).Equals("nvngx_dlss.dll",StringComparison.OrdinalIgnoreCase)),
            ComponentFingerprint(root,[]),protection,apiName!="Unknown");
    }
    internal static string ComponentFingerprint(string root,IEnumerable<string> excluded)
    {
        var skip=new HashSet<string>(excluded,StringComparer.OrdinalIgnoreCase);
        var files=Directory.EnumerateFiles(root,"*",new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=false,AttributesToSkip=FileAttributes.ReparsePoint,MaxRecursionDepth=6}).Take(20001).ToArray();
        if(files.Length>20000)throw new IOException("Inventario demasiado extenso");
        var components=string.Join("\n",files.Where(f=>!skip.Contains(Path.GetRelativePath(root,f))&&
            (Path.GetFileName(f).Equals("nvngx_dlss.dll",StringComparison.OrdinalIgnoreCase)||Path.GetFileName(f).StartsWith("sl.dlss",StringComparison.OrdinalIgnoreCase)))
            .OrderBy(f=>f,StringComparer.OrdinalIgnoreCase).Select(f=>Path.GetRelativePath(root,f)+":"+Hash(f)));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(components)));
    }
    internal static bool HasProtection(string root)
    {
        var files=Directory.EnumerateFiles(root,"*",new EnumerationOptions{RecurseSubdirectories=true,IgnoreInaccessible=false,AttributesToSkip=FileAttributes.ReparsePoint,MaxRecursionDepth=6}).Take(20001).ToArray();
        return files.Length>20000||files.Any(f=>AntiCheat.Any(a=>Path.GetRelativePath(root,f).Contains(a,StringComparison.OrdinalIgnoreCase)));
    }
}
