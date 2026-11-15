using SynCore.App.Services;
using SynCore.Core;
using System.Windows.Threading;
using Xunit;
namespace SynCore.Infrastructure.Tests;
public sealed class LaunchTelemetryRegressionTests
{
    [Fact] public void SlowCollectorStartCannotBlockRenderingOrSnapshotReads()=>WpfTestHost.Run(async()=>
    {
        var frames=new BlockedFrames();using var provider=new RealOsdTelemetryProvider(new Hardware(),frames,TimeSpan.FromMilliseconds(5),TimeSpan.FromMilliseconds(5),TimeSpan.FromMilliseconds(5));
        Task? pending=null;
        try
        {
            pending=provider.StartAsync(primaryProcessId:123);await frames.Entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            await Dispatcher.Yield(DispatcherPriority.Render);Assert.False(pending.IsCompleted);
            Assert.Null(provider.CurrentSnapshot);Assert.NotEqual(Environment.CurrentManagedThreadId,frames.Thread);
            var stop=provider.StopAsync();Assert.False(stop.IsCompleted);
            frames.Release.Set();await pending;await stop;
            Assert.Equal(1,frames.Starts);Assert.Equal(1,frames.Stops);Assert.Null(provider.CurrentSnapshot);
        }
        finally{frames.Release.Set();if(pending is not null)await pending;await provider.StopAsync();}
    });
    [Fact] public void HiddenAuditDoesNotMaterializeRowsDuringGameLaunch()=>WpfTestHost.Run(async()=>
    {
        var model=new SynCore.App.MainViewModel(true);for(var i=0;i<1000;i++)model.AuditEntries.Add(new AuditEntry{Sequence=i+1,EventType="Fixture",Message="No user data"});
        var window=new SynCore.App.MainWindow(model,true);
        try
        {
            var rows=(System.Windows.Controls.ItemsControl)window.FindName("AuditEntryList");
            await Dispatcher.Yield(DispatcherPriority.DataBind);Assert.Empty(rows.Items);Assert.Equal(1000,model.AuditEntries.Count);
            model.CurrentPage="Audit";await Dispatcher.Yield(DispatcherPriority.DataBind);Assert.Equal(1000,rows.Items.Count);
            model.CurrentPage="Library";await Dispatcher.Yield(DispatcherPriority.DataBind);Assert.Empty(rows.Items);Assert.Equal(1000,model.AuditEntries.Count);
        }
        finally{window.Close();}
    });
    [Fact] public void PersistentCpuClientCannotRunInlineOnBrokerAcceptLoop()
    {
        var dir=new DirectoryInfo(AppContext.BaseDirectory);while(dir is not null&&!File.Exists(Path.Combine(dir.FullName,"VERSION")))dir=dir.Parent;
        var source=File.ReadAllText(Path.Combine(dir!.FullName,"src/SynCore.ControllerBroker/Program.cs"));
        Assert.Contains("clients.Add(Task.Run(()=>ServeAsync(pipe,ct)))",source);Assert.DoesNotContain("clients.Add(ServeAsync(pipe,ct))",source);
        Assert.Contains("BrokerAuthorization.ValidateClient",source);Assert.Contains("deviceGate.WaitAsync(0",source);
    }
    private sealed class BlockedFrames:IOsdFrameTelemetrySource
    {
        public readonly TaskCompletionSource Entered=new(TaskCreationOptions.RunContinuationsAsynchronously);public readonly ManualResetEventSlim Release=new();public int Thread,Starts,Stops;
        public Task StartAsync(IReadOnlyList<int> ids,CancellationToken ct=default){Starts++;Thread=Environment.CurrentManagedThreadId;Entered.TrySetResult();if(!Release.Wait(TimeSpan.FromSeconds(5),ct))throw new TimeoutException("Collector blocked UI");return Task.CompletedTask;}
        public Task StopAsync(CancellationToken ct=default){Stops++;return Task.CompletedTask;}
        public OsdFrameTelemetrySample Read(DateTimeOffset now)=>new(now,60,16.7,123,null,true);public void Dispose(){}
    }
    private sealed class Hardware:IOsdHardwareSampler
    {
        public double? ReadCpuUsagePercent()=>30;public double? ReadCpuTemperatureCelsius()=>60;public ulong? ReadRamUsageBytes()=>1024;public OsdGpuMetrics ReadGpu()=>new(40,55,1024,"fixture");public void Reset(){}public void Stop(){}public void Dispose(){}
    }
}
