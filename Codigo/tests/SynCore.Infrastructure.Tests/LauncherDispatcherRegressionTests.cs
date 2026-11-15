using SynCore.Core;
using System.Collections.Concurrent;
using System.Windows.Threading;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed partial class LauncherPhase3Tests
{
    [Fact] public void HeartbeatDoesNotRefreshTheWholeLibraryButHandoffAndCompletionDo()=>WpfTestHost.Run(()=>
    {
        var view=new SynCore.App.MainViewModel(true);
        var session=new GameSession{GameId=Guid.NewGuid(),TrackedProcessId=111,TrackedProcessStartUtc=DateTimeOffset.UtcNow};
        Assert.True(view.ShouldRefreshSession(session));Assert.False(view.ShouldRefreshSession(session));
        session.TrackedProcessId=222;Assert.True(view.ShouldRefreshSession(session));Assert.False(view.ShouldRefreshSession(session));
        session.TrackedProcessStartUtc=DateTimeOffset.UtcNow.AddSeconds(1);Assert.True(view.ShouldRefreshSession(session));
        session.EndUtc=DateTimeOffset.UtcNow;Assert.True(view.ShouldRefreshSession(session));
    });
    [Fact] public void ProcessDetectionAndTrackingDoNotRunOnTheUiThread()=>WpfTestHost.Run(async()=>
    {
        var context=await CreateAsync();var pair=await AddGameAsync(context,"Dispatcher regression");await TrustAsync(context,pair);
        var ui=Environment.CurrentManagedThreadId;var reads=new ConcurrentQueue<int>();
        context.Runtime.Reading=()=>{reads.Enqueue(Environment.CurrentManagedThreadId);Thread.Sleep(25);};
        try
        {
            var result=await context.Launcher.LaunchAsync(pair.Game,pair.Installation);Assert.True(result.Success,result.Message);
            await Dispatcher.Yield(DispatcherPriority.Render);await Task.Delay(100);
            Assert.NotEmpty(reads);Assert.DoesNotContain(ui,reads);
            context.Runtime.End(result.LaunchedProcessId!.Value);
            await WaitForAsync(async()=> (await context.Sessions.GetAsync(result.SessionId!.Value)) is {EndUtc:not null} value?value:null);
            Assert.DoesNotContain(ui,reads);
        }
        finally{await context.Launcher.PrepareForShutdownAsync();}
    });
}
