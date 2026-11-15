using SynCore.Core;
using Xunit;

namespace SynCore.Core.Tests;

public sealed class SafeSaveRepairTests
{
    [Theory]
    [InlineData(SaveHealthRepairKind.MissingJunction)]
    [InlineData(SaveHealthRepairKind.BrokenJunction)]
    public async Task MissingOrBrokenJunctionWithValidCacheIsRepaired(SaveHealthRepairKind kind)
    {
        var platform=new FakePlatform();var service=new SafeSaveRepairService(platform);var health=Repairable(Guid.NewGuid(),kind);
        var result=await service.RepairAsync(health);
        Assert.True(result.Success);Assert.Equal(kind,platform.LastKind);Assert.Equal("save-content",platform.CacheContent);
    }

    [Theory]
    [InlineData(SaveHealthState.RequiresAttention,SaveHealthRepairKind.None)]
    [InlineData(SaveHealthState.RequiresAttention,SaveHealthRepairKind.MissingJunction)]
    public async Task RedCasesNeverReachRepairPlatform(SaveHealthState state,SaveHealthRepairKind kind)
    {
        var platform=new FakePlatform();var service=new SafeSaveRepairService(platform);var health=new SaveHealthResult(Guid.NewGuid(),state,"Bloqueado",@"C:\Saves",@"C:\Cache",null,false,"No disponible",kind);
        Assert.False((await service.RepairAsync(health)).Success);Assert.Equal(0,platform.Calls);
    }

    [Fact] public async Task BatchOnlyRepairsSafeYellowCases()
    {
        var platform=new FakePlatform();var service=new SafeSaveRepairService(platform);var safe1=Repairable(Guid.NewGuid(),SaveHealthRepairKind.MissingJunction);var safe2=Repairable(Guid.NewGuid(),SaveHealthRepairKind.BrokenJunction);var realFolder=new SaveHealthResult(Guid.NewGuid(),SaveHealthState.RequiresAttention,"Carpeta real",@"C:\Real",@"C:\Cache",null,false,"No disponible");var missingCache=new SaveHealthResult(Guid.NewGuid(),SaveHealthState.RequiresAttention,"Sin cache",@"C:\Saves",null,null,false,"No disponible");
        var result=await service.RepairAllAsync([safe1,realFolder,safe2,missingCache]);
        Assert.Equal(2,result.Count);Assert.Equal(2,platform.Calls);Assert.Equal("save-content",platform.CacheContent);
    }

    private static SaveHealthResult Repairable(Guid id,SaveHealthRepairKind kind)=>new(id,SaveHealthState.Repairable,"Seguro",@"C:\Saves",@"C:\Cache",@"C:\Cache",false,"No disponible",kind);
    private sealed class FakePlatform:ISafeJunctionRepairPlatform
    {
        public int Calls{get;private set;}public SaveHealthRepairKind LastKind{get;private set;}public string CacheContent{get;}="save-content";
        public Task<SafeSaveRepairResult> RecreateAsync(string savePath,string saveCachePath,SaveHealthRepairKind kind,CancellationToken ct=default){Calls++;LastKind=kind;return Task.FromResult(new SafeSaveRepairResult(true,"Reparado"));}
    }
}
