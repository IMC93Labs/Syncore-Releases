using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ControllerResponsivenessV0427Tests
{
    private static readonly string Codigo=FindCodigo();
    private sealed class FakeClock:IMonotonicGamepadClock
    {public TimeSpan Now{get;private set;}public void Advance(int milliseconds)=>Now+=TimeSpan.FromMilliseconds(milliseconds);}

    [Theory]
    [InlineData(GamepadStateProcessor.DPadUp,ConsoleAction.Up)]
    [InlineData(GamepadStateProcessor.DPadDown,ConsoleAction.Down)]
    [InlineData(GamepadStateProcessor.DPadLeft,ConsoleAction.Left)]
    [InlineData(GamepadStateProcessor.DPadRight,ConsoleAction.Right)]
    public void DigitalDPadMovesExactlyOnceInEveryDirection(ushort buttons,ConsoleAction expected)
    {
        var processor=new GamepadStateProcessor(new FakeClock());
        Assert.Equal([expected],processor.Process(new(buttons,0,0)));
        Assert.Empty(processor.Process(new(buttons,0,0)));
        Assert.Empty(processor.Process(new(0,0,0)));
    }

    [Theory]
    [InlineData(0,ConsoleAction.Up)][InlineData(9000,ConsoleAction.Right)]
    [InlineData(18000,ConsoleAction.Down)][InlineData(27000,ConsoleAction.Left)]
    public void PovHatUsesTheSameFourNavigationActions(int pov,ConsoleAction expected)
    {
        var processor=new GamepadStateProcessor(new FakeClock());
        Assert.Equal([expected],processor.Process(new(0,0,0,pov)));
    }

    [Fact] public void HeldDirectionRepeatsPredictablyAndReleaseCancelsImmediately()
    {
        var clock=new FakeClock();var processor=new GamepadStateProcessor(clock);processor.Configure(20,"Normal");
        Assert.Equal([ConsoleAction.Right],processor.Process(new(GamepadStateProcessor.DPadRight,0,0)));
        clock.Advance(239);Assert.Empty(processor.Process(new(GamepadStateProcessor.DPadRight,0,0)));
        clock.Advance(1);Assert.Equal([ConsoleAction.Right],processor.Process(new(GamepadStateProcessor.DPadRight,0,0)));
        Assert.Empty(processor.Process(new(0,0,0)));clock.Advance(1000);Assert.Empty(processor.Process(new(0,0,0)));
    }

    [Fact] public void StickFiltersDriftUsesHysteresisAndReleasesAtNeutral()
    {
        var clock=new FakeClock();var processor=new GamepadStateProcessor(clock);processor.Configure(20,"Rápida");
        Assert.Empty(processor.Process(new(0,6000,-5000)));
        Assert.Equal([ConsoleAction.Right],processor.Process(new(0,18000,2000)));
        Assert.Empty(processor.Process(new(0,13000,1000)));
        Assert.Empty(processor.Process(new(0,0,0)));clock.Advance(500);Assert.Empty(processor.Process(new(0,0,0)));
        Assert.Equal([ConsoleAction.Up],processor.Process(new(0,14000,23000)));
    }

    [Fact] public void DPadAndStickAreNormalizedToOneActionPerCycle()
    {
        var processor=new GamepadStateProcessor(new FakeClock());processor.Configure(20,"Normal");
        Assert.Equal([ConsoleAction.Left],processor.Process(new(GamepadStateProcessor.DPadLeft,-25000,0)));
        Assert.Empty(processor.Process(new(GamepadStateProcessor.DPadLeft,-25000,0)));
        Assert.Empty(processor.Process(new(0,6000,0)));
    }

    [Fact] public void ExistingAcceptAndBackMappingsRemainEdgeTriggered()
    {
        var processor=new GamepadStateProcessor(new FakeClock());
        Assert.Equal([ConsoleAction.Accept],processor.Process(new(0x1000,0,0)));
        Assert.Empty(processor.Process(new(0x1000,0,0)));processor.Process(new(0,0,0));
        Assert.Equal([ConsoleAction.Back],processor.Process(new(0x2000,0,0)));
    }

    [Fact] public async Task AutoModeEntersOnceAndQuickReconnectCancelsPendingExit()
    {
        var open=false;var enters=0;var exits=0;TaskCompletionSource? pending=null;var exited=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task Delay(TimeSpan _,CancellationToken ct){pending=new(TaskCreationOptions.RunContinuationsAsynchronously);ct.Register(()=>pending.TrySetCanceled(ct));return pending.Task;}
        using var coordinator=new ControllerAutoModeCoordinator(()=>true,()=>open,()=>{enters++;open=true;},()=>{exits++;open=false;exited.TrySetResult();},Delay);
        coordinator.HandleConnectionChanged(true);coordinator.HandleConnectionChanged(true);Assert.Equal(1,enters);
        coordinator.HandleConnectionChanged(false);Assert.NotNull(pending);coordinator.HandleConnectionChanged(true);await Task.Yield();Assert.Equal(0,exits);
        coordinator.HandleConnectionChanged(false);pending!.SetResult();await exited.Task.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(1,exits);Assert.True(ControllerAutoModeCoordinator.DisconnectDebounce<TimeSpan.FromSeconds(1));
    }

    [Fact] public void MultipleControllersKeepTheAggregateConnectionActive()
    {
        var provider=new SimulatedGamepadInputProvider{IsPhysicalDevice=true};var changes=new List<bool>();provider.ConnectionChanged+=(_,value)=>changes.Add(value);
        provider.SetConnectedControllers(2);provider.SetConnectedControllers(1);Assert.True(provider.IsConnected);
        provider.SetConnectedControllers(0);Assert.False(provider.IsConnected);Assert.Equal([true,false],changes);
    }

    [Fact] public async Task AutoModeDoesNotExitTwiceAndDisposesItsPendingWork()
    {
        var open=true;var exits=0;TaskCompletionSource? pending=null;var exited=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task Delay(TimeSpan _,CancellationToken ct){pending=new(TaskCreationOptions.RunContinuationsAsynchronously);ct.Register(()=>pending.TrySetCanceled(ct));return pending.Task;}
        var coordinator=new ControllerAutoModeCoordinator(()=>true,()=>open,()=>{},()=>{exits++;exited.TrySetResult();},Delay);
        coordinator.HandleConnectionChanged(false);coordinator.HandleConnectionChanged(false);pending!.SetResult();await exited.Task.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(1,exits);coordinator.Dispose();coordinator.HandleConnectionChanged(true);Assert.Equal(1,exits);
    }

    [Fact] public async Task SinglePollingLoopIsResponsiveAndStopsCleanly()
    {
        var provider=new SimulatedGamepadInputProvider();var loop=new GamepadPollingLoop(provider);
        Assert.True(GamepadPollingLoop.DefaultInterval<=TimeSpan.FromMilliseconds(50));loop.Dispose();
        await loop.Completion.WaitAsync(TimeSpan.FromSeconds(1));Assert.True(loop.IsStopped);
    }

    [Fact] public void PollingAndNavigationAvoidHeavyWorkOnTheUiThread()
    {
        var main=File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App","MainWindow.xaml.cs"));
        var window=File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App","ConsoleShellWindow.xaml.cs"));
        var audio=File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App","Services","ConsoleAmbientSound.cs"));
        Assert.Contains("controllerMonitor=new(gamepad)",main);Assert.DoesNotContain("FromMilliseconds(750)",main);
        Assert.Contains("Gamepad_ActionPressed",window);Assert.Contains("Dispatcher.BeginInvoke",window);
        Assert.Contains("if(sound!=ConsoleUiSound.Move)WriteDiagnostic",audio);
    }

    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
