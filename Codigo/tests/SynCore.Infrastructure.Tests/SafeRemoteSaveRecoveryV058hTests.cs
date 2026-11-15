using SynCore.Core;
using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SafeRemoteSaveRecoveryV058hTests:IDisposable
{
    private readonly string root=Path.Combine(Path.GetTempPath(),"gsh-v058h-"+Guid.NewGuid().ToString("N"));

    [Fact] public async Task ProbeRecognizesOnlyStableCurrentForRequestedGame()
    {
        var f=await Fixture.CreateAsync(root);var game=Guid.NewGuid();var saveSet=CloudIdentity.SaveSetId(game);
        await f.Remote.WriteStateAsync(new(){GameId=game,SaveSetId=saveSet,CurrentCommitId="current",CurrentPackageId="package",PreviousCommitId="previous",PreviousPackageId="previous-package"});
        var result=await f.Service.ProbeAsync(game);
        Assert.True(result.HasValidCurrent);Assert.Equal("current",result.CurrentCommitId);Assert.Equal("package",result.CurrentPackageId);Assert.Equal("previous-package",result.PreviousPackageId);
    }

    [Fact] public async Task UnknownLocalSaveIsSnapshottedAndBlockedFromAutomaticPublication()
    {
        var f=await Fixture.CreateAsync(root);var game=Guid.NewGuid();var local=Directory.CreateDirectory(Path.Combine(root,"local-save")).FullName;await File.WriteAllTextAsync(Path.Combine(local,"slot.sav"),"local-branch");
        var before=await File.ReadAllTextAsync(Path.Combine(local,"slot.sav"));var health=new SaveHealthResult(game,SaveHealthState.RequiresAttention,"conflict",local,Path.Combine(root,"missing-cache"),null,false,"Current",SaveHealthRepairKind.UnknownLocalConflict,"remote-current","remote-package","remote-previous");
        var result=await f.Service.PreserveUnknownLocalAsync(health);var state=await f.Cloud.GetSaveSetAsync(game,f.Paths.CurrentDeviceId);
        Assert.True(result.Success);Assert.Equal(before,await File.ReadAllTextAsync(Path.Combine(local,"slot.sav")));Assert.Equal(CloudEngineState.NeedsAttention,state!.State);Assert.False(state.HasLocalChanges);Assert.Equal("remote-current",state.CurrentCommitId);Assert.Null(state.BaseCommitId);
        var snapshots=Directory.GetFiles(Path.Combine(f.Paths.RecoveryDirectory,game.ToString("N"),"unknown-local"),"slot.sav",SearchOption.AllDirectories);Assert.Single(snapshots);Assert.Equal("local-branch",await File.ReadAllTextAsync(snapshots[0]));
    }

    [Fact] public async Task PreservationDoesNotChangeRemoteCurrentOrPrevious()
    {
        var f=await Fixture.CreateAsync(root);var game=Guid.NewGuid();await f.Remote.WriteStateAsync(new(){GameId=game,SaveSetId=CloudIdentity.SaveSetId(game),CurrentCommitId="current",CurrentPackageId="current-package",PreviousCommitId="previous",PreviousPackageId="previous-package"});
        var local=Directory.CreateDirectory(Path.Combine(root,"branch")).FullName;await File.WriteAllTextAsync(Path.Combine(local,"save.bin"),"unknown");
        await f.Service.PreserveUnknownLocalAsync(new(game,SaveHealthState.RequiresAttention,"conflict",local,Path.Combine(root,"absent"),null,false,"Current",SaveHealthRepairKind.UnknownLocalConflict));
        var state=await f.Remote.ReadStateAsync(game);Assert.Equal("current",state!.CurrentCommitId);Assert.Equal("current-package",state.CurrentPackageId);Assert.Equal("previous",state.PreviousCommitId);Assert.Equal("previous-package",state.PreviousPackageId);
    }

    public void Dispose(){try{if(Directory.Exists(root))Directory.Delete(root,true);}catch{}}

    private sealed record Fixture(AppPaths Paths,CloudStateRepository Cloud,FileImmutableCloudStore Remote,SafeRemoteSaveRecoveryService Service)
    {
        public static async Task<Fixture> CreateAsync(string root)
        {
            var paths=new AppPaths(false,Path.Combine(root,"local"),deviceIdOverride:Guid.NewGuid());paths.EnsureDirectories();var database=new SqliteDatabase(paths);await database.InitializeAsync();var cloud=new CloudStateRepository(database);var remote=new FileImmutableCloudStore(Path.Combine(root,"fake-drive"),new SavePackageCodec());return new(paths,cloud,remote,new(remote,cloud,new StableSnapshotService(),paths));
        }
    }
}
