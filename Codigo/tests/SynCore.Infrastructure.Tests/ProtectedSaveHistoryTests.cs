using SynCore.Core;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class ProtectedSaveHistoryTests : IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"SynCore-ProtectedHistory-"+Guid.NewGuid().ToString("N"));
    private readonly Guid game=Guid.NewGuid(),set=Guid.NewGuid(),device=Guid.NewGuid();
    private readonly SavePackageCodec codec=new();
    private ProtectedSaveHistoryStore Store=>new(Path.Combine(root,"history"),codec);
    public void Dispose(){if(Directory.Exists(root))Directory.Delete(root,true);}
    private async Task<SavePackageRecord> Package(string content)
    {var source=Path.Combine(root,Guid.NewGuid().ToString("N"));Directory.CreateDirectory(source);await File.WriteAllTextAsync(Path.Combine(source,"slot.sav"),content);return await codec.CreateAsync(source,Path.Combine(root,Guid.NewGuid()+".gshpack"),game,set,device,null,Guid.NewGuid());}
    [Fact] public async Task AlternativesAreImmutableAndAvailableAfterRestartWithoutRemote()
    {
        var a=await Package("local");var b=await Package("remote");var first=await Store.PreservePackageAsync(a.LocalPath,game,set,"PC-A","Actual");var second=await Store.PreservePackageAsync(b.LocalPath,game,set,"PC-B","Alternativa");
        File.Delete(a.LocalPath);File.Delete(b.LocalPath);
        var restarted=await Store.ListAsync(game);Assert.Equal(2,restarted.Count);Assert.Contains(restarted,v=>v.Id==first.Id&&v.DeviceName=="PC-A");Assert.Contains(restarted,v=>v.Id==second.Id&&v.DeviceName=="PC-B");
        Assert.Equal(first.Size+second.Size,await Store.UsedBytesAsync(game));
        var extracted=Path.Combine(root,"recovered");await codec.ExtractVerifiedAsync(first.BlobPath,extracted,game,set);Assert.Equal("local",await File.ReadAllTextAsync(Path.Combine(extracted,"slot.sav")));
    }
    [Fact] public async Task UnchangedContentDoesNotDuplicateAndDoesNotDeleteEarlierVersions()
    {
        var a=await Package("same");var b=await Package("same");var first=await Store.PreservePackageAsync(a.LocalPath,game,set,"PC","Actual");var again=await Store.PreservePackageAsync(b.LocalPath,game,set,"PC","Otra revisión");Assert.Equal(first.Id,again.Id);Assert.Single(await Store.ListAsync(game));Assert.Single(Directory.GetFiles(Path.Combine(root,"history",game.ToString("N")),"*.gshpack"));
        var changed=await Package("changed");await Store.PreservePackageAsync(changed.LocalPath,game,set,"PC","Nueva");Assert.Equal(2,(await Store.ListAsync(game)).Count);Assert.True(File.Exists(first.BlobPath));
    }
    [Fact] public async Task CorruptionBlocksRecoveryAndIsNeverReplaced()
    {
        var a=await Package("original");var v=await Store.PreservePackageAsync(a.LocalPath,game,set,"PC","Actual");await File.WriteAllTextAsync(v.BlobPath,"corrupted");await Assert.ThrowsAnyAsync<Exception>(()=>Store.ListAsync(game));await Assert.ThrowsAnyAsync<Exception>(()=>Store.PreservePackageAsync(a.LocalPath,game,set,"PC","Actual"));Assert.Equal("corrupted",await File.ReadAllTextAsync(v.BlobPath));
    }
    [Fact] public async Task InterruptedIndexPublicationReusesVerifiedBlobAfterRestart()
    {
        var a=await Package("original");var first=await Store.PreservePackageAsync(a.LocalPath,game,set,"PC","Actual");
        var dir=Path.Combine(root,"history",game.ToString("N"));File.Delete(Path.Combine(dir,first.Id+".json"));
        await File.WriteAllTextAsync(Path.Combine(dir,first.Id+".json.tmp-crash"),"unfinished");
        Assert.Empty(await Store.ListAsync(game));var resumed=await Store.PreservePackageAsync(a.LocalPath,game,set,"PC","Actual");Assert.Equal(first.Id,resumed.Id);Assert.Single(Directory.GetFiles(dir,"*.gshpack"));Assert.Single(await Store.ListAsync(game));
    }
    [Fact] public async Task TamperedOriginMetadataBlocksHistoryReadback()
    {
        var a=await Package("original");var v=await Store.PreservePackageAsync(a.LocalPath,game,set,"PC","Actual");var file=Path.Combine(root,"history",game.ToString("N"),v.Id+".json");var changed=v with {DeviceId=Guid.NewGuid()};await File.WriteAllTextAsync(file,System.Text.Json.JsonSerializer.Serialize(changed));await Assert.ThrowsAsync<InvalidDataException>(()=>Store.ListAsync(game));
    }
    [Fact] public async Task VerifiedPackageLookupSurvivesRestartWithoutRemoteOrDuplicateVersions()
    {
        var p=await Package("cached");var v=await Store.PreservePackageAsync(p.LocalPath,game,set,"PC","Actual");File.Delete(p.LocalPath);
        var found=await Store.FindVerifiedPackageAsync(game,set,p.PackageHash);Assert.NotNull(found);Assert.Equal(v.BlobPath,found!.LocalPath);Assert.Equal(p.CommitId,found.CommitId);
        Assert.Single(await Store.ListAsync(game));Assert.Null(await Store.FindVerifiedPackageAsync(game,set,new string('0',64)));
    }
    [Fact] public async Task VerifiedPackageLookupRejectsCorruptionForeignSetAndUnsafeKeys()
    {
        var p=await Package("cached");var v=await Store.PreservePackageAsync(p.LocalPath,game,set,"PC","Actual");
        await Assert.ThrowsAsync<InvalidDataException>(()=>Store.FindVerifiedPackageAsync(game,Guid.NewGuid(),p.PackageHash));
        await Assert.ThrowsAsync<InvalidDataException>(()=>Store.FindVerifiedPackageAsync(game,set,"../other"));
        await File.WriteAllTextAsync(v.BlobPath,"corrupt");await Assert.ThrowsAnyAsync<Exception>(()=>Store.FindVerifiedPackageAsync(game,set,p.PackageHash));
        Assert.Equal("corrupt",await File.ReadAllTextAsync(v.BlobPath));
    }
    [Fact] public async Task ForeignPackageAndCancellationDoNotPublish()
    {
        var a=await Package("original");await Assert.ThrowsAsync<InvalidDataException>(()=>Store.PreservePackageAsync(a.LocalPath,Guid.NewGuid(),set,"PC","Actual"));using var cancel=new CancellationTokenSource();cancel.Cancel();await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>Store.PreservePackageAsync(a.LocalPath,game,set,"PC","Actual",cancel.Token));Assert.Empty(await Store.ListAsync(game));
    }
}
