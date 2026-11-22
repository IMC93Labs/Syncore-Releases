using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class Dlss5SwapperBackendTests
{
    private static string Backend
    {
        get
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            { var file = Path.Combine(dir.FullName, "tools", "Dlss5SwapperBackend", "index.js"); if (File.Exists(file)) return Path.GetDirectoryName(file)!; }
            throw new DirectoryNotFoundException("Backend source fixture");
        }
    }
    [Dlss5BackendFact]
    public async Task RealClientRunsOriginalCoreVerticalSliceWithoutElectron()
    {
        using var client = new Dlss5SwapperClient(Backend, "tests/fixture-host.js", sandbox: true);
        var version = await client.CallAsync("GetVersion"); Assert.False(version.GetProperty("electron").GetBoolean());
        var location = await client.CallAsync("FixtureLocation"); var args = new { gameDir = location.GetProperty("gameDir").GetString() };
        Assert.NotEqual(JsonValueKind.Null, (await client.CallAsync("AnalyzeGame", args)).GetProperty("chosen").ValueKind);
        Assert.Equal("Ready", (await client.CallAsync("PrepareGame", args)).GetProperty("state").GetString());
        Assert.True((await client.CallAsync("PrepareGame", args)).GetProperty("reused").GetBoolean());
        Assert.True((await client.CallAsync("ValidatePreparation", args)).GetProperty("valid").GetBoolean());
        // A rejected operation must preserve the same backend/session, not
        // restart its fixture (or force the real renderer OFF on disconnect).
        await Assert.ThrowsAsync<IOException>(() => client.CallAsync("InvalidOperationForRegression"));
        Assert.Equal(args.gameDir, (await client.CallAsync("FixtureLocation")).GetProperty("gameDir").GetString());
        foreach (var enabled in new[] { true, false, true, false })
        {
            var state = await client.CallAsync("SetNeuralRendering", new { args.gameDir, enabled });
            Assert.Equal(enabled, state.GetProperty("requested").GetBoolean()); Assert.False(state.GetProperty("active").GetBoolean());
        }
        Assert.True((await client.CallAsync("RestoreOriginals", args)).GetProperty("restored").GetBoolean());
    }
    [Fact]
    public void MissingRendererHeartbeatDoesNotProveCurrentProcessExited()
    {
        Assert.False(Dlss5SwapperRuntimeAdapter.ProcessExited(Environment.ProcessId));
        Assert.True(Dlss5SwapperRuntimeAdapter.ProcessExited(int.MaxValue));
    }
    [Dlss5BackendFact]
    public async Task ProductionRejectsSandboxAndNeverClaimsRealNr()
    {
        using var production = new Dlss5SwapperClient(Backend);
        Assert.False((await production.CallAsync("GetRuntimeStatus")).GetProperty("active").GetBoolean());
        await Assert.ThrowsAsync<IOException>(() => production.CallAsync("PrepareGame", new { gameDir = Backend, sandbox = true }));
        using var wrong = new Dlss5SwapperClient(Backend, "tests/fixture-host.js");
        await Assert.ThrowsAsync<IOException>(() => wrong.CallAsync("GetVersion"));
    }
    [Fact]
    public async Task TimeoutInvalidJsonAndIncompatibleBackendFailClosed()
    {
        var dir = Path.Combine(Path.GetTempPath(), "syncore-swapper-client-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        try
        {
            var script = Path.Combine(dir, "bad.js");
            await File.WriteAllTextAsync(script, "process.stdin.resume();setInterval(()=>{},1000);");
            using (var client = new Dlss5SwapperClient(Backend, script, timeout: TimeSpan.FromMilliseconds(500)))
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.CallAsync("GetVersion"));
            await File.WriteAllTextAsync(script, "process.stdin.on('data',()=>process.stdout.write('invalid JSON\\n'));");
            using (var client = new Dlss5SwapperClient(Backend, script)) await Assert.ThrowsAnyAsync<JsonException>(() => client.CallAsync("GetVersion"));
            await File.WriteAllTextAsync(script, "process.stdin.on('data',x=>{const r=JSON.parse(x); console.log(JSON.stringify({id:r.id,protocol:1,result:{protocol:2,commit:'wrong',simulated:false,electron:false}}))});");
            using (var client = new Dlss5SwapperClient(Backend, script)) await Assert.ThrowsAsync<IOException>(() => client.CallAsync("GetVersion"));
        }
        finally { Directory.Delete(dir, true); }
    }
    [Dlss5BackendFact]
    public async Task ServerRecoversAfterMalformedRequestAndClosesOnEof()
    {
        var start = new ProcessStartInfo(Path.Combine(Backend, "runtime/node.exe")) { UseShellExecute=false, CreateNoWindow=true, RedirectStandardInput=true, RedirectStandardOutput=true };
        start.ArgumentList.Add(Path.Combine(Backend,"index.js")); using var process=Process.Start(start)!;
        await process.StandardInput.WriteLineAsync("not json"); await process.StandardInput.FlushAsync();
        using var bad=JsonDocument.Parse((await process.StandardOutput.ReadLineAsync())!); Assert.True(bad.RootElement.TryGetProperty("error",out _));
        await process.StandardInput.WriteLineAsync("{\"id\":1,\"protocol\":1,\"method\":\"GetVersion\"}"); await process.StandardInput.FlushAsync();
        using var good=JsonDocument.Parse((await process.StandardOutput.ReadLineAsync())!); Assert.Equal(1,good.RootElement.GetProperty("id").GetInt32());
        process.StandardInput.Close(); using var ct=new CancellationTokenSource(TimeSpan.FromSeconds(5)); await process.WaitForExitAsync(ct.Token); Assert.Equal(0,process.ExitCode);
    }
    [Dlss5BackendFact]
    public async Task ReviewedUpdateChecksHashAndHandshakeBeforeReplacingPointer()
    {
        var root = Path.Combine(Path.GetTempPath(),"syncore-swapper-update-"+Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            var bundle=Path.Combine(root,"backend.zip");
            using(var zip=ZipFile.Open(bundle,ZipArchiveMode.Create))
                foreach(var file in Directory.EnumerateFiles(Backend,"*",SearchOption.AllDirectories).Where(f=>!Path.GetRelativePath(Backend,f).StartsWith("tests"+Path.DirectorySeparatorChar)))
                    zip.CreateEntryFromFile(file,Path.GetRelativePath(Backend,file).Replace('\\','/'),CompressionLevel.Fastest);
            var release=new Dlss5SwapperRelease("2.2.9",Dlss5SwapperClient.ReviewedCommit,1,Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(bundle))),new Uri("https://example.invalid/reviewed.zip"));
            var updates=Path.Combine(root,"versions");var updater=new Dlss5SwapperBackendUpdater(updates);
            var active=await updater.ActivateVerifiedPackageAsync(bundle,release);Assert.True(File.Exists(Path.Combine(active,"index.js")));
            using (var selected = Dlss5SwapperBackendUpdater.CreateActiveClient(Backend, updates))
                Assert.Equal("2.2.9", (await selected.CallAsync("GetVersion")).GetProperty("version").GetString());
            var pointer=await File.ReadAllTextAsync(Path.Combine(updates,"current.json"));
            foreach(var invalid in new[]{release with{Protocol=2},release with{Sha256=new string('0',64)},release with{Version="incompatible"},release with{Commit=new string('0',40)},release with{ConsumerSha256=new string('0',64)},release with{BridgeProtocol=2},release with{BridgeSha256=new string('0',64)}})
                await Assert.ThrowsAsync<IOException>(()=>updater.ActivateVerifiedPackageAsync(bundle,invalid));
            Assert.Equal(pointer,await File.ReadAllTextAsync(Path.Combine(updates,"current.json")));
            var second=await updater.ActivateVerifiedPackageAsync(bundle,release);
            using(var prior=JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(updates,"previous.json"))))
                Assert.Equal(active,prior.RootElement.GetProperty("directory").GetString());
            await File.WriteAllTextAsync(Path.Combine(second,"index.js"),"throw Error('tampered candidate');");
            using(var fallback=Dlss5SwapperBackendUpdater.CreateActiveClient(Backend,updates))
                Assert.Equal("2.2.9",(await fallback.CallAsync("GetVersion")).GetProperty("version").GetString());
        }
        finally { Directory.Delete(root,true); }
    }
}
