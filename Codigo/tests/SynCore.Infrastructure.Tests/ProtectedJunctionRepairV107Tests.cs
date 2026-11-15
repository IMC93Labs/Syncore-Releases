using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ProtectedJunctionRepairV107Tests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"GameSyncHub_Test","ProtectedJunctionRepair",Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task MissingParentTreeAndJunctionAreRecreatedFromIntactCache()
    {
        var cache=Directory.CreateDirectory(Path.Combine(root,"cache")).FullName;var save=Path.Combine(root,"missing","parents","game");await File.WriteAllTextAsync(Path.Combine(cache,"slot.sav"),"protected-content");
        var result=await new SafeJunctionRepairPlatform().RecreateAsync(save,cache,SaveHealthRepairKind.MissingJunction);
        Assert.True(result.Success,result.Message);Assert.Equal(SavePathEntryKind.ReparsePoint,new SaveHealthFileSystem().GetEntryKind(save));Assert.Equal(Path.GetFullPath(cache).TrimEnd(Path.DirectorySeparatorChar),new SaveHealthFileSystem().GetReparseTarget(save)?.TrimEnd(Path.DirectorySeparatorChar),ignoreCase:true);Assert.Equal("protected-content",await File.ReadAllTextAsync(Path.Combine(save,"slot.sav")));
    }

    [Fact]
    public async Task ExistingPhysicalFolderIsNeverReplacedBySafeRepair()
    {
        var cache=Directory.CreateDirectory(Path.Combine(root,"cache-physical")).FullName;var save=Directory.CreateDirectory(Path.Combine(root,"physical","game")).FullName;await File.WriteAllTextAsync(Path.Combine(save,"unknown.sav"),"unknown");
        var result=await new SafeJunctionRepairPlatform().RecreateAsync(save,cache,SaveHealthRepairKind.MissingJunction);
        Assert.False(result.Success);Assert.True(File.Exists(Path.Combine(save,"unknown.sav")));
    }

    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}
}
