using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SavePackageCorruptionRecoveryTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-package-corruption-"+Guid.NewGuid().ToString("N"));
    private readonly Guid game=Guid.NewGuid(),set=Guid.NewGuid(),device=Guid.NewGuid();
    private readonly SavePackageCodec codec=new();
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}

    [Theory]
    [InlineData("null-entries")]
    [InlineData("null-entry")]
    [InlineData("overflow-sizes")]
    [InlineData("duplicate-zip-entry")]
    [InlineData("different-entry-case")]
    public async Task MalformedPackagesRemainRecoverableFromExactVerifiedCopy(string damage)
    {
        var source=Directory.CreateDirectory(Path.Combine(root,"active")).FullName;
        var activeFile=Path.Combine(source,"slot.sav");await File.WriteAllTextAsync(activeFile,"valuable progress");
        var package=await codec.CreateAsync(source,Path.Combine(root,"original.gshpack"),game,set,device,null,Guid.NewGuid());
        var history=new ProtectedSaveHistoryStore(Path.Combine(root,"history"),codec);
        var version=await history.PreservePackageAsync(package.LocalPath,game,set,"PC","Original");
        using(var archive=ZipFile.Open(version.BlobPath,ZipArchiveMode.Update))
        {
            if(damage=="duplicate-zip-entry")
            {
                using var duplicate=archive.CreateEntry("data/slot.sav").Open();duplicate.Write(Encoding.UTF8.GetBytes("damaged duplicate"));
            }
            else if(damage=="different-entry-case")
            {
                archive.GetEntry("data/slot.sav")!.Delete();using var renamed=archive.CreateEntry("data/SLOT.sav").Open();renamed.Write(Encoding.UTF8.GetBytes("valuable progress"));
            }
            else
            {
                var entry=archive.GetEntry("manifest.json")!;JsonObject manifest;
                using(var reader=new StreamReader(entry.Open()))manifest=JsonNode.Parse(reader.ReadToEnd())!.AsObject();
                if(damage=="null-entries")manifest["entries"]=null;
                else if(damage=="null-entry")manifest["entries"]!.AsArray()[0]=null;
                else
                {
                    var first=manifest["entries"]!.AsArray()[0]!.AsObject();first["size"]=long.MaxValue;
                    var second=first.DeepClone().AsObject();second["relativePath"]="slot2.sav";manifest["entries"]!.AsArray().Add(second);
                }
                entry.Delete();using var writer=new StreamWriter(archive.CreateEntry("manifest.json").Open());writer.Write(manifest.ToJsonString());
            }
        }
        var damagedBytes=await File.ReadAllBytesAsync(version.BlobPath);
        await Assert.ThrowsAsync<InvalidDataException>(()=>codec.ValidateAsync(version.BlobPath,game,set));
        var problem=Assert.Single(await history.InspectCorruptionAsync(game,set,default));Assert.Equal(package.PackageHash,problem.PackageHash);
        await history.RepairPackageAsync(package.LocalPath,game,set,package.PackageHash,default);
        Assert.Equal(version.Id,Assert.Single(await history.ListAsync(game)).Id);
        Assert.Equal(package.PackageHash,(await codec.ValidateAsync(version.BlobPath,game,set)).PackageHash);
        Assert.Equal("valuable progress",await File.ReadAllTextAsync(activeFile));
        var diagnostic=Assert.Single(Directory.GetFiles(Path.Combine(Path.GetDirectoryName(version.BlobPath)!,"CorruptHistory")));
        Assert.Equal(damagedBytes,await File.ReadAllBytesAsync(diagnostic));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(long.MaxValue)]
    public void ManifestRejectsUnsafeSizesBeforeSumming(long size)
    {
        var manifest=Manifest([new("slot.sav",size,Hash([])),new("slot2.sav",size,Hash([]))]);
        manifest.TotalBytes=0;manifest.ManifestHash=SavePackageCodec.CalculateManifestHash(manifest);
        Assert.Throws<InvalidDataException>(()=>SavePackageCodec.ValidateManifest(manifest));
    }

    [Fact]
    public void ManifestRejectsFileUsedAsParentDirectory()
    {
        var manifest=Manifest([new("slot.sav",0,Hash([])),new("slot.sav/child",0,Hash([]))]);
        manifest.ManifestHash=SavePackageCodec.CalculateManifestHash(manifest);
        Assert.Throws<InvalidDataException>(()=>SavePackageCodec.ValidateManifest(manifest));
    }

    private SavePackageManifest Manifest(List<SavePackageEntry> entries)=>new(){GameId=game,SaveSetId=set,DeviceId=device,OperationId=Guid.NewGuid(),PackageId=Guid.NewGuid().ToString("N"),CommitId=Guid.NewGuid().ToString("N"),Entries=entries,FileCount=entries.Count};
    private static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
}
