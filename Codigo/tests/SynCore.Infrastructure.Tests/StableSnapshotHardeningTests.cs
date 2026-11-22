using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class StableSnapshotHardeningTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-snapshot-hardening-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){try{Directory.Delete(root,true);}catch{}}
    private string Save(params (string Name,string Text)[] files){var dir=Directory.CreateDirectory(Path.Combine(root,"save-"+Guid.NewGuid().ToString("N"))).FullName;foreach(var (name,text) in files){var path=Path.Combine(dir,name);Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllText(path,text);}return dir;}

    [Fact]
    public async Task Snapshot_preserves_original_modification_times()
    {
        var save=Save(("a.sav","A"),("sub/b.sav","B"));var stamp=new DateTime(2024,3,5,10,20,30,DateTimeKind.Utc);File.SetLastWriteTimeUtc(Path.Combine(save,"a.sav"),stamp);File.SetLastWriteTimeUtc(Path.Combine(save,"sub","b.sav"),stamp.AddDays(3));
        var snapshot=await new StableSnapshotService().CreateAsync(save,Path.Combine(root,"snap"),2,TimeSpan.FromMilliseconds(5));
        Assert.Equal(stamp,File.GetLastWriteTimeUtc(Path.Combine(snapshot.Path,"a.sav")));Assert.Equal(stamp.AddDays(3),File.GetLastWriteTimeUtc(Path.Combine(snapshot.Path,"sub","b.sav")));
    }

    [Fact]
    public async Task Snapshot_waits_for_a_file_briefly_locked_by_another_program()
    {
        var save=Save(("a.sav","A"),("locked.sav","B"));
        using var held=new FileStream(Path.Combine(save,"locked.sav"),FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        var release=Task.Run(async()=>{await Task.Delay(500);held.Dispose();});
        var snapshot=await new StableSnapshotService().CreateAsync(save,Path.Combine(root,"snap"),2,TimeSpan.FromMilliseconds(5));await release;
        Assert.Equal("B",await File.ReadAllTextAsync(Path.Combine(snapshot.Path,"locked.sav")));
    }

    [Fact]
    public async Task Snapshot_of_a_file_locked_for_good_fails_naming_the_file()
    {
        var save=Save(("locked.sav","B"));using var held=new FileStream(Path.Combine(save,"locked.sav"),FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        var error=await Assert.ThrowsAsync<IOException>(()=>new StableSnapshotService().CreateAsync(save,Path.Combine(root,"snap"),2,TimeSpan.FromMilliseconds(5)));
        Assert.Contains("locked.sav",error.Message);Assert.False(Directory.Exists(Path.Combine(root,"snap")));
    }

    [Fact]
    public async Task Snapshot_with_a_file_that_keeps_changing_times_out()
    {
        var save=Save(("a.sav","A"));using var cts=new CancellationTokenSource();
        var writer=Task.Run(async()=>{var n=0;while(!cts.IsCancellationRequested){try{File.WriteAllText(Path.Combine(save,"a.sav"),(n++).ToString());File.SetLastWriteTimeUtc(Path.Combine(save,"a.sav"),DateTime.UtcNow.AddSeconds(n));}catch(IOException){}await Task.Delay(5);}});
        try{await Assert.ThrowsAsync<TimeoutException>(()=>new StableSnapshotService().CreateAsync(save,Path.Combine(root,"snap"),3,TimeSpan.FromMilliseconds(20),timeout:TimeSpan.FromMilliseconds(600)));}
        finally{cts.Cancel();await writer;}
    }

    [Fact]
    public void Unsafe_package_paths_are_reported_with_the_offending_name()
    {
        var error=Assert.Throws<InvalidDataException>(()=>SavePackageCodec.ValidateRelativePath("Profile/trailing.dot."));Assert.Contains("Profile/trailing.dot.",error.Message);
    }
}

public sealed class PackageTimestampTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"syncore-package-timestamps-"+Guid.NewGuid().ToString("N"));
    public void Dispose(){try{Directory.Delete(root,true);}catch{}}

    [Fact]
    public async Task Package_round_trip_restores_modification_times_without_changing_verified_content()
    {
        var save=Directory.CreateDirectory(Path.Combine(root,"save")).FullName;File.WriteAllText(Path.Combine(save,"slot.sav"),"A");var stamp=new DateTime(2025,6,7,8,10,12,DateTimeKind.Utc);File.SetLastWriteTimeUtc(Path.Combine(save,"slot.sav"),stamp);
        var game=Guid.NewGuid();var set=SynCore.Core.CloudIdentity.SaveSetId(game);var codec=new SavePackageCodec();
        var package=await codec.CreateAsync(save,Path.Combine(root,"p.gshpack"),game,set,Guid.NewGuid(),null,Guid.NewGuid());
        await codec.ExtractVerifiedAsync(package.LocalPath,Path.Combine(root,"out"),game,set);
        Assert.Equal(stamp,File.GetLastWriteTimeUtc(Path.Combine(root,"out","slot.sav")));Assert.Equal("A",await File.ReadAllTextAsync(Path.Combine(root,"out","slot.sav")));
    }
}
