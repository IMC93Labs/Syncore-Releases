using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class SaveRepairOperationCoordinatorTests
{
    [Fact]
    public async Task RepeatedRepairRequestsShareOneActiveOperation()
    {
        var coordinator=new SaveRepairOperationCoordinator();var game=Guid.NewGuid();var calls=0;var completion=new TaskCompletionSource<CloudEngineResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<CloudEngineResult> Start(){calls++;return completion.Task;}
        var first=coordinator.JoinOrStartAsync(game,Start);var second=coordinator.JoinOrStartAsync(game,Start);
        Assert.Same(first,second);Assert.Equal(1,calls);
        completion.SetResult(new(true,CloudEngineState.Synced,"OK",true));
        Assert.True((await first).Success);
    }

    [Fact]
    public async Task FailedRepairCanBeRetriedButPresentationIsSingle()
    {
        var coordinator=new SaveRepairOperationCoordinator();var game=Guid.NewGuid();
        Assert.True(coordinator.TryBeginPresentation(game));Assert.False(coordinator.TryBeginPresentation(game));coordinator.EndPresentation(game);Assert.True(coordinator.TryBeginPresentation(game));coordinator.EndPresentation(game);
        var first=await coordinator.JoinOrStartAsync(game,()=>Task.FromResult(new CloudEngineResult(false,CloudEngineState.NeedsAttention,"Error real",false)));
        Assert.False(first.Success);
        var retry=await coordinator.JoinOrStartAsync(game,()=>Task.FromResult(new CloudEngineResult(true,CloudEngineState.Synced,"OK",true)));
        Assert.True(retry.Success);
    }
}
