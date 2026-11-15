using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SynCore.App.Services;
using Xunit;
namespace SynCore.Infrastructure.Tests;

public sealed class LegacyDlss5RecoveryTests
{
    [Fact]public async Task RestartRestoresHistoricalPreparationWithoutAnApprovalFlagOrGpuBypass()
    {
        using var fixture=new Fixture();File.WriteAllText(Path.Combine(fixture.Game,"dlss5-feed.cfg"),"mode=2");
        await LegacyDlss5Recovery.RestorePendingAsync(fixture.Cache);
        Assert.Equal("original",File.ReadAllText(Path.Combine(fixture.Game,"original.dll")));Assert.False(File.Exists(Path.Combine(fixture.Game,"dlss5-feed.cfg")));
        Assert.False(File.Exists(Path.Combine(fixture.Game,".syncore-dlss5.json")));Assert.False(Directory.Exists(fixture.Backup));
        var journal=Assert.Single(Directory.GetDirectories(Path.Combine(fixture.Cache,"preparations")));Assert.True(File.Exists(Path.Combine(journal,"restored.json")));
        Assert.Equal("mode=2",File.ReadAllText(Path.Combine(journal,"dlss5-feed.cfg.runtime-evidence")));
    }
    [Fact]public async Task UnknownOriginalChangePreservesItAndTheRecoveryJournal()
    {
        using var fixture=new Fixture();File.WriteAllText(Path.Combine(fixture.Game,"original.dll"),"external change");
        await Assert.ThrowsAsync<IOException>(()=>LegacyDlss5Recovery.RestorePendingAsync(fixture.Cache));
        Assert.Equal("external change",File.ReadAllText(Path.Combine(fixture.Game,"original.dll")));Assert.True(File.Exists(Path.Combine(fixture.Backup,"manifest.json")));
    }
    private sealed class Fixture:IDisposable
    {
        private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-legacy-recovery-"+Guid.NewGuid());
        public string Game=>Path.Combine(root,"game");public string Cache=>Path.Combine(root,"cache");public string Backup=>Path.Combine(Cache,"preparations",Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Game.ToUpperInvariant()))));
        public Fixture()
        {
            Directory.CreateDirectory(Game);File.WriteAllText(Path.Combine(Game,"RDR2.exe"),"isolated non-executable fixture");File.WriteAllText(Path.Combine(Game,"original.dll"),"original");
            var bundle=Path.Combine(Cache,"payload");Directory.CreateDirectory(bundle);var source=Path.Combine(bundle,"original.dll");File.WriteAllText(source,"prepared");
            var metadata=Path.Combine(bundle,".syncore-dlss5.json");File.WriteAllText(metadata,JsonSerializer.Serialize(new{Executable="RDR2.exe",ExecutableHash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(Game,"RDR2.exe"))))}));
            var cfg=Path.Combine(bundle,"dlss5-feed.cfg");File.WriteAllText(cfg,"mode=0");
            var payload=new Dictionary<string,string>{{"original.dll",source},{".syncore-dlss5.json",metadata},{"dlss5-feed.cfg",cfg}};
            ExperimentalGameFileTransaction.Prepare(Game,Backup,payload,true);File.WriteAllText(Path.Combine(Backup,"payload.json"),JsonSerializer.Serialize(payload));
        }
        public void Dispose()=>Directory.Delete(root,true);
    }
}
