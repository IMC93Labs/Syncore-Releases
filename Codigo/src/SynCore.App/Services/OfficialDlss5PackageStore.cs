using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

namespace SynCore.App.Services;

// These entries must come from a reviewed catalog compiled into a supported backend.
// A downloaded manifest, certificate subject or user setting cannot authorize a package.
internal sealed record OfficialDlss5Package(Uri Download,string Sha256,string Version,Uri License,bool RedistributionReviewed);
internal sealed class OfficialDlss5PackageStore(HttpClient http,string cache,Func<string,bool>? verifySignature=null)
{
    private readonly Func<string,bool> signature=verifySignature??NvidiaSignature;
    internal static bool OfficialOrigin(Uri uri)=>uri.Scheme==Uri.UriSchemeHttps&&string.IsNullOrEmpty(uri.UserInfo)&&
        (uri.Host is "download.nvidia.com" or "developer.nvidia.com" or "international.download.nvidia.com"||
         uri.Host=="github.com"&&(uri.AbsolutePath.StartsWith("/NVIDIA/DLSS/releases/download/",StringComparison.Ordinal)||uri.AbsolutePath.StartsWith("/NVIDIA-RTX/Streamline/releases/download/",StringComparison.Ordinal)));
    internal async Task<string> GetAsync(OfficialDlss5Package package,CancellationToken ct)
    {
        if(!OfficialOrigin(package.Download)||!Regex.IsMatch(package.Sha256,@"\A[0-9a-fA-F]{64}\z")||string.IsNullOrWhiteSpace(package.Version)||
           !package.RedistributionReviewed||package.License.Scheme!="https"||!(package.License.Host is "nvidia.com" or "www.nvidia.com" or "developer.nvidia.com" or "github.com"))
            throw new InvalidOperationException("Paquete oficial no validado");
        Directory.CreateDirectory(cache);var target=Path.Combine(cache,package.Sha256.ToUpperInvariant()+".dll");
        if(File.Exists(target)&&await ValidAsync(target,package,ct).ConfigureAwait(false))return target;
        var temporary=target+"."+Guid.NewGuid().ToString("N")+".partial";
        try
        {
            using var response=await http.GetAsync(package.Download,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false);response.EnsureSuccessStatusCode();
            if(response.RequestMessage?.RequestUri?.Scheme!="https"||response.Content.Headers.ContentLength>256*1024*1024)throw new IOException("Descarga no válida");
            await using var source=await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using(var destination=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,true))
            {var buffer=new byte[81920];long total=0;int count;while((count=await source.ReadAsync(buffer,ct).ConfigureAwait(false))>0){total+=count;if(total>256*1024*1024)throw new IOException("Paquete demasiado grande");await destination.WriteAsync(buffer.AsMemory(0,count),ct).ConfigureAwait(false);}}
            if(!await ValidAsync(temporary,package,ct).ConfigureAwait(false))throw new IOException("Hash o firma NVIDIA no válidos");
            File.Move(temporary,target,true);return target;
        }finally{if(File.Exists(temporary))File.Delete(temporary);}
    }
    private async Task<bool> ValidAsync(string file,OfficialDlss5Package package,CancellationToken ct)
    {
        await using var stream=File.OpenRead(file);var hash=Convert.ToHexString(await SHA256.HashDataAsync(stream,ct).ConfigureAwait(false));
        return string.Equals(hash,package.Sha256,StringComparison.OrdinalIgnoreCase)&&signature(file);
    }
    internal static bool NvidiaSignature(string file)
    {
        var path=Marshal.StringToCoTaskMemUni(file);var info=new TrustFile{Size=(uint)Marshal.SizeOf<TrustFile>(),Path=path};var pointer=Marshal.AllocHGlobal(Marshal.SizeOf<TrustFile>());
        try
        {
            Marshal.StructureToPtr(info,pointer,false);var data=new TrustData{Size=(uint)Marshal.SizeOf<TrustData>(),Ui=2,Choice=1,File=pointer,Flags=0x1000};
            var action=new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");if(WinVerifyTrust(0,ref action,ref data)!=0)return false;
            using var certificate=new X509Certificate2(X509Certificate.CreateFromSignedFile(file));
            return Regex.IsMatch(certificate.Subject,@"(?:^|,\s*)O=NVIDIA Corporation(?:,|$)",RegexOptions.IgnoreCase);
        }
        catch(CryptographicException){return false;}
        finally{Marshal.FreeHGlobal(pointer);Marshal.FreeCoTaskMem(path);}
    }
    [StructLayout(LayoutKind.Sequential)]private struct TrustFile{public uint Size;public nint Path,Handle,Subject;}
    [StructLayout(LayoutKind.Sequential)]private struct TrustData{public uint Size;public nint Policy,Sip;public uint Ui,Revocation,Choice;public nint File;public uint State;public nint StateData,Url;public uint Flags,Context;public nint Settings;}
    [DllImport("wintrust.dll",ExactSpelling=true)]private static extern int WinVerifyTrust(nint window,ref Guid action,ref TrustData data);
}
