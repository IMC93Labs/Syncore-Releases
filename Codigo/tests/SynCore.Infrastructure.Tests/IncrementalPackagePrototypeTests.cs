using System.Reflection;
using System.Security.Cryptography;
using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class IncrementalPackagePrototypeTests
{
    [Fact]
    public async Task PartialUploadRestartCorruptionAndRetentionNeverExposePartialPackage()
    {
        var root=Path.Combine(Path.GetTempPath(),"syncore-integral-chaos-"+Guid.NewGuid().ToString("N"));
        try
        {
            var paths=new AppPaths(false,explicitDataRoot:root);paths.EnsureDirectories();var api=new FakeGoogleDriveApi();var game=Guid.NewGuid();var set=CloudIdentity.SaveSetId(game);var codec=new SavePackageCodec();var inner=CloudCasReproductionTests.Store(api,game);
            (IImmutableCloudStore Store,IncrementalPackagePrototype Adapter) New()
            {
                var store=DispatchProxy.Create<IImmutableCloudStore,IncrementalPackagePrototype>();var adapter=(IncrementalPackagePrototype)(object)store;adapter.Inner=inner;adapter.Api=api;adapter.Paths=paths;adapter.Folder="synthetic-prototype";return(store,adapter);
            }
            var source=Path.Combine(root,"source");Directory.CreateDirectory(source);await File.WriteAllTextAsync(Path.Combine(source,"one.sav"),"one");await File.WriteAllTextAsync(Path.Combine(source,"two.sav"),"unchanged");
            var first=await codec.CreateAsync(source,Path.Combine(root,"first.gshpack"),game,set,Guid.NewGuid(),null,Guid.NewGuid());var prototype=New();await prototype.Store.PutPackageAsync(first);
            await using(var read=await prototype.Store.OpenPackageAsync(game,first.PackageId))Assert.Equal(first.PackageHash,Convert.ToHexString(await SHA256.HashDataAsync(read)));
            await File.WriteAllTextAsync(Path.Combine(source,"one.sav"),"second");var second=await codec.CreateAsync(source,Path.Combine(root,"second.gshpack"),game,set,Guid.NewGuid(),first.CommitId,Guid.NewGuid());
            prototype.Adapter.AfterObjects=()=>throw new IOException("Synthetic shutdown before manifest");await Assert.ThrowsAsync<IOException>(()=>prototype.Store.PutPackageAsync(second));
            Assert.DoesNotContain(api.Items,i=>i.AppProperties.GetValueOrDefault("prototypePackage")==second.PackageId);
            var count=api.Items.Count(i=>i.AppProperties.GetValueOrDefault("prototypeType")=="object");prototype=New();await prototype.Store.PutPackageAsync(second);Assert.Equal(count,api.Items.Count(i=>i.AppProperties.GetValueOrDefault("prototypeType")=="object"));
            await using(var read=await prototype.Store.OpenPackageAsync(game,second.PackageId))Assert.Equal(second.PackageHash,Convert.ToHexString(await SHA256.HashDataAsync(read)));
            var all=api.Items.Count;await prototype.Store.PutPackageAsync(second);Assert.Equal(all,api.Items.Count);
            Assert.Empty(await prototype.Store.CollectGarbageAsync(game,new HashSet<string>(),DateTimeOffset.MaxValue));Assert.Equal(all,api.Items.Count);
            var item=api.Items.First(i=>i.AppProperties.GetValueOrDefault("prototypeType")=="manifest"&&i.AppProperties.GetValueOrDefault("prototypePackage")==second.PackageId);
            var manifest=System.Text.Json.JsonSerializer.Deserialize<IncrementalPackagePrototype.Manifest>(await api.DownloadAsync(item.Id))!;
            var part=manifest.Parts[0];await api.UpdateContentAsync(part.Id,"bad"u8.ToArray(),"application/octet-stream",null);
            await Assert.ThrowsAsync<InvalidDataException>(()=>prototype.Store.OpenPackageAsync(game,second.PackageId));
            // Demonstrate repair from the verified local sealed package, not from live saves.
            var sealedBytes=await File.ReadAllBytesAsync(second.LocalPath);var correct=IncrementalPackagePrototype.Split(sealedBytes).Single(bytes=>Convert.ToHexString(SHA256.HashData(bytes))==part.Hash);
            await api.UpdateContentAsync(part.Id,correct,"application/octet-stream",null);
            await using(var repaired=await prototype.Store.OpenPackageAsync(game,second.PackageId))Assert.Equal(second.PackageHash,Convert.ToHexString(await SHA256.HashDataAsync(repaired)));
            await api.UpdateContentAsync(item.Id,"truncated{"u8.ToArray(),"application/json",null);await Assert.ThrowsAsync<System.Text.Json.JsonException>(()=>prototype.Store.OpenPackageAsync(game,second.PackageId));
            await using(var previous=await prototype.Store.OpenPackageAsync(game,first.PackageId))Assert.Equal(first.PackageHash,Convert.ToHexString(await SHA256.HashDataAsync(previous)));
            Assert.Equal(second.PackageHash,(await codec.ValidateAsync(second.LocalPath,game,set)).PackageHash);
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
