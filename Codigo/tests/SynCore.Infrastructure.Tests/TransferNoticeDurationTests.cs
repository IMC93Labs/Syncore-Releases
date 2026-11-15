using SynCore.Infrastructure;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class TransferNoticeDurationTests
{
    private static Task<TransferCenterSnapshot> Next(TransferCenterService center,Func<TransferCenterSnapshot,bool> predicate)
    {
        var ready=new TaskCompletionSource<TransferCenterSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<TransferCenterSnapshot>? handler=null;
        handler=(_,value)=>{if(predicate(value)){center.Changed-=handler;ready.TrySetResult(value);}};
        center.Changed+=handler;
        return ready.Task.WaitAsync(TimeSpan.FromSeconds(12));
    }

    [Fact]
    public async Task ActivityExpiresWithoutCompletingWorkAndVerifiedCompletionAppearsSeparately()
    {
        var center=new TransferCenterService();var upload=Guid.NewGuid();var auxiliary=Guid.NewGuid();
        var visible=Next(center,s=>s.IsVisible&&s.HasBlockingWork);
        center.StartOrUpdate(upload,Guid.NewGuid(),"Juego ficticio","Current / Previous",TransferStage.Uploading,1,100);
        await visible;
        using(center.EnterBackgroundWork())center.StartOrUpdate(auxiliary,null,"","Recuperación manual",TransferStage.Queued);
        var hidden=Next(center,s=>!s.IsVisible&&s.HasBlockingWork);
        var start=System.Diagnostics.Stopwatch.StartNew();await hidden;
        Assert.True(start.Elapsed>=TimeSpan.FromSeconds(4));
        Assert.Equal(2,center.Current.PendingCount);Assert.False(center.Current.JustCompleted);
        center.Report(upload,TransferStage.Uploading,80,100);await Task.Delay(1200);
        Assert.False(center.Current.IsVisible);Assert.Equal(80,center.Current.Operations.Single(s=>s.OperationId==upload).BytesTransferred);
        center.Complete(upload);await Task.Delay(1400);
        Assert.True(center.Current.HasBlockingWork);Assert.False(center.Current.IsVisible);Assert.False(center.Current.JustCompleted);
        var completed=Next(center,s=>s.IsVisible&&s.JustCompleted&&!s.HasBlockingWork);
        center.Complete(auxiliary);await completed;
        Assert.Equal("Todo sincronizado",center.Current.CompactStatus);
        var dismissed=Next(center,s=>!s.IsVisible&&!s.HasBlockingWork);await dismissed;
        Assert.Empty(center.Current.Operations);
        var next=Guid.NewGuid();var nextVisible=Next(center,s=>s.IsVisible&&s.HasBlockingWork);
        center.StartOrUpdate(next,null,"","Siguiente partida",TransferStage.Uploading);await nextVisible;
        center.Complete(next);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ErrorOrOfflinePendingReappearsAfterActivityNoticeExpires(bool offline)
    {
        var center=new TransferCenterService();var operation=Guid.NewGuid();
        var shown=Next(center,s=>s.IsVisible);center.StartOrUpdate(operation,null,"","Current",TransferStage.Uploading);await shown;
        await Next(center,s=>!s.IsVisible&&s.HasBlockingWork);
        center.Fail(operation,"Se conserva la partida pendiente",offline);
        Assert.True(center.Current.IsVisible);Assert.True(center.Current.HasBlockingWork);Assert.False(center.Current.JustCompleted);
        await Task.Delay(5300);
        Assert.True(center.Current.IsVisible);Assert.Equal(offline,center.Current.Operations.Single().IsOffline);
        Assert.Equal(!offline,center.Current.HasError);
        center.Complete(operation);
    }

    [Fact]
    public async Task NewWorkDuringCompletionCancelsTheSuccessNotice()
    {
        var center=new TransferCenterService();var first=Guid.NewGuid();var second=Guid.NewGuid();
        var visible=Next(center,s=>s.IsVisible);center.StartOrUpdate(first,null,"","Current",TransferStage.Verifying);await visible;
        var complete=Next(center,s=>s.JustCompleted);center.Complete(first);await complete;
        center.StartOrUpdate(second,null,"","Otra operación",TransferStage.Verifying);
        await Task.Delay(3300);
        Assert.True(center.Current.HasBlockingWork);Assert.False(center.Current.JustCompleted);
        Assert.NotEqual("Todo sincronizado",center.Current.CompactStatus);
        center.Complete(second);
    }
}
