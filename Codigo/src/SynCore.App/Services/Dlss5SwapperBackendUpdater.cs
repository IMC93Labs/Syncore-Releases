using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace SynCore.App.Services;

// A reviewed backend package, not a second catalog/downloader of NR components.
internal sealed record Dlss5SwapperRelease(string Version, string Commit, int Protocol, string Sha256, Uri Download,int AdapterRevision=Dlss5SwapperClient.AdapterRevision,string ConsumerSha256=Dlss5SwapperClient.ConsumerHash,int BridgeProtocol=1,string BridgeSha256=Dlss5SwapperClient.BridgeHash);
internal sealed class Dlss5SwapperBackendUpdater(string root)
{
    internal static Dlss5SwapperRelease? LatestCompatible(IEnumerable<Dlss5SwapperRelease> reviewed)=>reviewed
        .Where(r=>Compatible(r)&&Version.TryParse(r.Version,out _))
        .OrderByDescending(r=>Version.Parse(r.Version)).FirstOrDefault();
    internal async Task<object> GetVersionsAsync(string bundled,IEnumerable<Dlss5SwapperRelease> reviewed,HttpClient http,CancellationToken ct=default)
    {
        using var client=CreateActiveClient(bundled,root);var installed=await client.CallAsync("GetVersion",ct:ct).ConfigureAwait(false);
        string? newestUpstream=null;
        try
        {
            using var request=new HttpRequestMessage(HttpMethod.Get,"https://api.github.com/repos/rakanki911/DLSS5-Swapper/releases/latest");request.Headers.UserAgent.ParseAdd("SYNCORE/2.1");
            using var response=await http.SendAsync(request,ct).ConfigureAwait(false);response.EnsureSuccessStatusCode();
            using var document=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));newestUpstream=document.RootElement.GetProperty("tag_name").GetString();
        }
        catch(Exception)when(!ct.IsCancellationRequested){} // Offline: retain installed/approved versions.
        return new{installed,latestCompatible=LatestCompatible(reviewed),newestUpstream};
    }
    internal static string DefaultRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SynCore", "Dlss5", "BackendVersions");
    internal static Dlss5SwapperClient CreateActiveClient(string bundled, string? versions = null)
    {
        var baseDir = Path.GetFullPath(versions ?? DefaultRoot);
        foreach (var name in new[] { "current.json", "previous.json" })
        {
          try
          {
            using var pointer = JsonDocument.Parse(File.ReadAllText(Path.Combine(baseDir, name)));
            var state = pointer.RootElement; var directory = Path.GetFullPath(state.GetProperty("directory").GetString()!);
            if (!directory.StartsWith(baseDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                (File.GetAttributes(baseDir) & FileAttributes.ReparsePoint) != 0 || (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) throw new IOException("Ruta no válida");
            foreach (var row in state.GetProperty("files").EnumerateObject())
            {
                var file = Path.GetFullPath(Path.Combine(directory, row.Name));
                if (!file.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                    (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0 ||
                    !Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).Equals(row.Value.GetString(), StringComparison.OrdinalIgnoreCase)) throw new IOException("Backend actualizado ha cambiado");
            }
            if(!state.GetProperty("release").TryGetProperty(nameof(Dlss5SwapperRelease.AdapterRevision),out _))throw new IOException("Revisión del adaptador ausente");
            var release = state.GetProperty("release").Deserialize<Dlss5SwapperRelease>()??throw new IOException("Release ausente");
            if (!Compatible(release)) throw new IOException("Protocolo/consumer/bridge incompatible");
            return new Dlss5SwapperClient(directory, expectedCommit: release.Commit);
          }
          catch (Exception) { } // A malformed optional backend pointer must never break application startup.
        }
        return new Dlss5SwapperClient(bundled);
    }
    private readonly SemaphoreSlim gate = new(1, 1);
    private static bool Compatible(Dlss5SwapperRelease r)=>r.Protocol==1&&r.AdapterRevision==Dlss5SwapperClient.AdapterRevision&&r.ConsumerSha256==Dlss5SwapperClient.ConsumerHash&&r.BridgeProtocol==1&&r.BridgeSha256==Dlss5SwapperClient.BridgeHash;
    internal async Task<string> DownloadAndActivateAsync(Dlss5SwapperRelease reviewed, HttpClient http, CancellationToken ct = default)
    {
        if (reviewed.Download.Scheme != "https") throw new IOException("La descarga revisada requiere HTTPS");
        var file = Path.Combine(Path.GetFullPath(root), Guid.NewGuid().ToString("N") + ".download");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        try
        {
            using var response = await http.GetAsync(reviewed.Download, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > 256 * 1024 * 1024) throw new IOException("Paquete demasiado grande");
            using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (var target = File.Create(file))
            {
                var bytes = new byte[81920]; long count = 0; int read;
                while ((read = await source.ReadAsync(bytes, ct).ConfigureAwait(false)) != 0)
                { count += read; if (count > 256 * 1024 * 1024) throw new IOException("Paquete demasiado grande"); await target.WriteAsync(bytes.AsMemory(0, read), ct).ConfigureAwait(false); }
            }
            return await ActivateVerifiedPackageAsync(file, reviewed, ct).ConfigureAwait(false);
        }
        finally { if (File.Exists(file)) File.Delete(file); }
    }
    internal async Task<string> ActivateVerifiedPackageAsync(string package, Dlss5SwapperRelease reviewed, CancellationToken ct = default)
    {
        if (!Compatible(reviewed) || reviewed.Commit.Length != 40 || !reviewed.Commit.All(Uri.IsHexDigit) || reviewed.Sha256.Length != 64)
            throw new IOException("Release/protocolo no compatible");
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var baseDir = Path.GetFullPath(root); Directory.CreateDirectory(baseDir);
            if ((File.GetAttributes(baseDir) & FileAttributes.ReparsePoint) != 0) throw new IOException("Ruta de actualización redirigida");
            await using (var stream = File.OpenRead(package))
                if (!Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false)).Equals(reviewed.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Hash de backend incorrecto");
            // Retain failed candidates and the last working version for inspection/recovery.
            var candidate = Path.Combine(baseDir, "candidate-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(candidate);
            using (var zip = ZipFile.OpenRead(package))
            {
                long expanded = 0; var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in zip.Entries)
                {
                    ct.ThrowIfCancellationRequested(); expanded += item.Length;
                    if (expanded > 512 * 1024 * 1024 || zip.Entries.Count > 10000) throw new IOException("Paquete demasiado grande");
                    var relative = item.FullName.Replace('/', Path.DirectorySeparatorChar);
                    var dest = Path.GetFullPath(Path.Combine(candidate, relative));
                    if (!dest.StartsWith(candidate + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || relative.Contains(':') || !seen.Add(dest) ||
                        ((item.ExternalAttributes >> 16) & 0xF000) == 0xA000) throw new IOException("Ruta de paquete no válida");
                    if (item.FullName.EndsWith('/')) { Directory.CreateDirectory(dest); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!); item.ExtractToFile(dest);
                }
            }
            using var client = new Dlss5SwapperClient(candidate, expectedCommit: reviewed.Commit);
            var handshake = await client.CallAsync("GetVersion", ct: ct).ConfigureAwait(false);
            if (handshake.GetProperty("version").GetString() != reviewed.Version||handshake.GetProperty("adapterRevision").GetInt32()!=reviewed.AdapterRevision) throw new IOException("Versión de backend incorrecta");
            var files = Directory.EnumerateFiles(candidate, "*", SearchOption.AllDirectories).ToDictionary(
                file => Path.GetRelativePath(candidate, file), file => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))));
            var pointer = Path.Combine(baseDir, "current.json"); var temporary = pointer + ".new";
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(new { directory = candidate, release = reviewed, files }), ct).ConfigureAwait(false);
            if (File.Exists(pointer))
            {
                var previous = Path.Combine(baseDir, "previous.json");
                File.Copy(pointer, previous + ".new", overwrite: true); File.Move(previous + ".new", previous, overwrite: true);
            }
            File.Move(temporary, pointer, overwrite: true);
            return candidate;
        }
        finally { gate.Release(); }
    }
}
