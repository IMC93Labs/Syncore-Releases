using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SynCore.App.Services;

internal sealed record Dlss5ComponentFile(string Entry,string Target,string Sha256,bool NvidiaRuntime=false);
internal sealed record Dlss5Component(string Project,string Version,Uri Download,string Sha256,string License,Uri LicenseUrl,
    bool DistributionReviewed,IReadOnlyList<Dlss5ComponentFile> Files);
internal sealed record Dlss5Recipe(string Id,Version MinimumDriver,IReadOnlyList<Dlss5Component> Components,
    string RuntimeHash,string RuntimeVersion,string ConsumerHash,int Provider,string ProviderTechnique);
internal sealed class Dlss5ComponentManager(HttpClient http,string cache,Func<string,bool>? nvidiaSignature=null)
{
    // Sources explicitly audited in this phase. No arbitrary URLs/manifests from preferences.
    private static readonly HashSet<string> Publishers=new(StringComparer.OrdinalIgnoreCase)
    {"jlrouzies-fr/DLSS5-Feeder","NIGos/dlss5-bridge","Dagherbou/OptiScaler_DLSSNR","crosire/reshade","crosire/reshade-shaders","vortigern11/vort_Shaders","umar-afzaal/LumeniteFX","RankFTW/rhi-repo"};
    internal static bool Origin(Dlss5Component component)=>component.Download.Scheme=="https"&&string.IsNullOrEmpty(component.Download.UserInfo)&&
        (component.Download.Host=="github.com"&&Publishers.Contains(component.Project)&&component.Download.AbsolutePath.StartsWith("/"+component.Project+"/releases/download/",StringComparison.OrdinalIgnoreCase)||
         component.Project=="crosire/reshade"&&component.Download.Host=="reshade.me"&&component.Download.AbsolutePath.StartsWith("/downloads/",StringComparison.Ordinal));
    private static bool Digest(string value)=>Regex.IsMatch(value,@"\A[0-9A-Fa-f]{64}\z");
    internal async Task<IReadOnlyDictionary<string,string>> GetAsync(Dlss5Component component,CancellationToken ct)
    {
        if(!Origin(component)||!Digest(component.Sha256)||string.IsNullOrWhiteSpace(component.Version)||!component.DistributionReviewed||
           string.IsNullOrWhiteSpace(component.License)||component.LicenseUrl.Scheme!="https"||component.Files.Count==0||
           component.Files.Any(f=>!Digest(f.Sha256)||!Safe(f.Entry)||!Safe(f.Target))||component.Files.Select(f=>f.Target).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=component.Files.Count)
            throw new IOException("Componente sin procedencia/licencia validada");
        var root=Path.Combine(cache,component.Sha256.ToUpperInvariant());Dlss5Paths.RejectLinks(root);Directory.CreateDirectory(root);
        var archive=Path.Combine(root,"package");
        Dlss5Paths.RejectLinks(archive);
        if(!File.Exists(archive)||!Dlss5GameAnalyzer.Hash(archive).Equals(component.Sha256,StringComparison.OrdinalIgnoreCase))
        {
            var partial=archive+"."+Guid.NewGuid().ToString("N")+".partial";
            try
            {
                using var response=await http.GetAsync(component.Download,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);response.EnsureSuccessStatusCode();
                if(response.RequestMessage?.RequestUri?.Scheme!="https"||response.Content.Headers.ContentLength>512L*1024*1024)throw new IOException("Descarga inválida");
                await using var input=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using(var output=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,true))
                {byte[] buffer=new byte[81920];long total=0;int count;while((count=await input.ReadAsync(buffer,ct).ConfigureAwait(false))!=0){total+=count;if(total>512L*1024*1024)throw new IOException("Componente demasiado grande");await output.WriteAsync(buffer.AsMemory(0,count),ct).ConfigureAwait(false);}}
                if(!Dlss5GameAnalyzer.Hash(partial).Equals(component.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("Hash del paquete incorrecto");
                File.Move(partial,archive,true);
            }
            finally{if(File.Exists(partial))File.Delete(partial);}
        }
        var files=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        using var zip=ZipFile.OpenRead(archive);
        foreach(var file in component.Files)
        {
            ct.ThrowIfCancellationRequested();var entry=zip.Entries.SingleOrDefault(e=>e.FullName.Replace('\\','/').Equals(file.Entry.Replace('\\','/'),StringComparison.OrdinalIgnoreCase))??throw new IOException("Archivo ausente en paquete");
            if(entry.Length>512L*1024*1024||((entry.ExternalAttributes>>16)&0xF000)==0xA000)throw new IOException("Entrada no válida");
            var target=Path.Combine(root,"files",file.Target);Dlss5Paths.RejectLinks(target);Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if(!File.Exists(target)||!Dlss5GameAnalyzer.Hash(target).Equals(file.Sha256,StringComparison.OrdinalIgnoreCase))
            {var partial=target+".partial";try{await using(var input=entry.Open())await using(var output=File.Create(partial))await input.CopyToAsync(output,ct).ConfigureAwait(false);if(!Dlss5GameAnalyzer.Hash(partial).Equals(file.Sha256,StringComparison.OrdinalIgnoreCase))throw new IOException("Hash de archivo incorrecto");File.Move(partial,target,true);}finally{if(File.Exists(partial))File.Delete(partial);}}
            if(file.NvidiaRuntime&&(nvidiaSignature??OfficialDlss5PackageStore.NvidiaSignature)(target)==false)throw new IOException("Firma NVIDIA no válida");
            files.Add(file.Target,target);
        }
        await File.WriteAllTextAsync(Path.Combine(root,"component.json"),JsonSerializer.Serialize(component),ct).ConfigureAwait(false);return files;
    }
    private static bool Safe(string path)=>!Path.IsPathRooted(path)&&!path.Contains(':')&&!path.Replace('\\','/').Split('/').Any(p=>p is ".." or "." or "")&&path.Length<240;
}
