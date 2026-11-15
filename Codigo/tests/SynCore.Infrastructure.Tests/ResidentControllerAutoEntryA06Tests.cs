using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ResidentControllerAutoEntryA06Tests
{
    [Fact]
    public void StartMinimizedWithoutMainWindowConnectRequestsConsole()
    {
        var source=new Presence();var queue=new Queue<Action>();var mainWindowCreated=false;var requests=0;
        using var resident=Create(source,queue,()=>{Assert.False(mainWindowCreated);requests++;mainWindowCreated=true;});
        resident.Start();Drain(queue);Assert.False(mainWindowCreated);
        source.Connect();Assert.False(mainWindowCreated);Drain(queue);
        Assert.Equal(1,requests);Assert.Equal(1,source.Subscribers);Assert.Equal(0,source.Polls);
        var startup=ReadAppFile("App.xaml.cs");
        Assert.Contains("()=>shellState.State==ShellSessionState.ConsoleVisible",startup);
        Assert.True(startup.IndexOf("residentControllerAutoEntry.Start();",StringComparison.Ordinal)<startup.IndexOf("if(agentOnly&&!startVisible)return;",StringComparison.Ordinal));
    }

    [Fact]
    public void AlreadyConnectedAtResidentStartupReconcilesExactlyOnce()
    {
        var source=new Presence();source.Connect();var queue=new Queue<Action>();var requests=0;
        using var resident=Create(source,queue,()=>requests++);
        resident.Start();source.Connect();resident.Start();Drain(queue);
        Assert.Equal(1,requests);Assert.Equal(1,source.Subscribers);Assert.Equal(0,source.Polls);
    }

    [Fact]
    public void LaterMainWindowCreationDoesNotAddSubscriptionOrDuplicateEntry()
    {
        var source=new Presence();var queue=new Queue<Action>();var requests=0;
        using var resident=Create(source,queue,()=>requests++);
        resident.Start();source.Connect();Drain(queue);Assert.Equal(1,requests);
        // The window no longer owns any presence subscription or Loaded replay.
        var window=ReadAppFile("MainWindow.xaml.cs");
        Assert.DoesNotContain("ConnectionChanged+=",window);Assert.DoesNotContain("ReplayControllerPresence",window);
        Assert.DoesNotContain("new ControllerAutoModeCoordinator",window);
        resident.Start();source.Connect();Drain(queue);
        Assert.Equal(1,source.Subscribers);Assert.Equal(1,requests);
    }

    [Fact]
    public void ShutdownUnsubscribesAndDiscardsAlreadyQueuedCallbacks()
    {
        var source=new Presence();var queue=new Queue<Action>();var requests=0;
        var resident=Create(source,queue,()=>requests++);resident.Start();source.Connect();
        resident.Dispose();resident.Dispose();Assert.Equal(0,source.Subscribers);
        Drain(queue);source.Connect();resident.Start();Drain(queue);
        Assert.Equal(0,requests);Assert.Equal(0,source.Subscribers);
        var startup=ReadAppFile("App.xaml.cs");var exit=startup[startup.IndexOf("protected override void OnExit",StringComparison.Ordinal)..];
        Assert.True(exit.IndexOf("residentControllerAutoEntry?.Dispose()",StringComparison.Ordinal)<exit.IndexOf("provider?.Dispose()",StringComparison.Ordinal));
    }

    private static ResidentControllerAutoEntry Create(Presence source,Queue<Action> queue,Action enter)
        =>new(source,queue.Enqueue,()=>true,()=>false,enter,()=>{},()=>{});
    private static void Drain(Queue<Action> queue){while(queue.TryDequeue(out var action))action();}
    private static string ReadAppFile(string name)
    {
        var directory=new DirectoryInfo(AppContext.BaseDirectory);
        while(directory is not null&&!File.Exists(Path.Combine(directory.FullName,"SynCore.sln")))directory=directory.Parent;
        return File.ReadAllText(Path.Combine(directory!.FullName,"src","SynCore.App",name));
    }
    private sealed class Presence:IGamepadInputProvider
    {
        private EventHandler<bool>? changed;
        public int Subscribers=>changed?.GetInvocationList().Length??0;
        public int Polls{get;private set;}
        public bool IsConnected{get;private set;}
        public bool IsPhysicalDevice=>true;
        public ConsoleControllerFamily ControllerFamily=>ConsoleControllerFamily.Unknown;
        public int? BatteryPercent=>throw new InvalidOperationException("Battery is not presence");
        public event EventHandler<bool>? ConnectionChanged{add=>changed+=value;remove=>changed-=value;}
        public event EventHandler<ConsoleControllerFamily>? ControllerFamilyChanged{add{}remove{}}
        public event EventHandler<int?>? BatteryChanged{add{}remove{}}
        public event EventHandler<ConsoleAction>? ActionPressed{add{}remove{}}
        public void Connect(){IsConnected=true;changed?.Invoke(this,true);}
        public void Poll(){Polls++;throw new InvalidOperationException("Presence must not require polling");}
        public void Configure(int deadZonePercent,string repeatSpeed){}
        public Task<bool> TryPowerOffAsync(CancellationToken ct=default)=>throw new NotSupportedException();
    }
}
