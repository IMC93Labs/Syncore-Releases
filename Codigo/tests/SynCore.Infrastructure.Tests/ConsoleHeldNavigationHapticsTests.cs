using SynCore.App.Services;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleHeldNavigationHapticsTests
{
    [Theory]
    [InlineData(35)]
    [InlineData(50)]
    [InlineData(90)]
    public async Task HeldNavigationDoesNotCancelOrQueueBehindAnUnfinishedNavigationPulse(int interval)
    {
        var now=DateTimeOffset.UtcNow;
        var provider=new ControlledHaptics();
        using var feedback=new ConsoleSystemFeedback(_=>true,provider,()=>new ConsolePreferences{InterfaceVibration=true},()=>true,new ConsoleFeedbackGate(()=>now));
        using(feedback.BeginUserInteraction(ConsoleAction.Right)){}
        var running=feedback.PendingHaptics;
        for(var i=0;i<20;i++)
        {
            now+=TimeSpan.FromMilliseconds(interval);
            using(feedback.BeginUserInteraction(ConsoleAction.Right)){}
            Assert.False(provider.Token.IsCancellationRequested);
            Assert.Same(running,feedback.PendingHaptics);
        }
        provider.Finish.TrySetResult();await running.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(1,provider.Count);
        now+=TimeSpan.FromMilliseconds(interval);
        using(feedback.BeginUserInteraction(ConsoleAction.Left)){}
        await feedback.PendingHaptics.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal(2,provider.Count);
    }

    [Fact]
    public async Task ConfirmationStillPreemptsNavigationAndDisconnectStillStopsMotors()
    {
        var provider=new ControlledHaptics();
        using var feedback=new ConsoleSystemFeedback(_=>true,provider,()=>new ConsolePreferences{InterfaceVibration=true},()=>true);
        using(feedback.BeginUserInteraction(ConsoleAction.Right)){}
        var navigationToken=provider.Token;
        using(feedback.BeginUserInteraction(ConsoleAction.Accept)){}
        Assert.True(navigationToken.IsCancellationRequested);
        feedback.ControllerConnectionChanged(false);
        provider.Finish.TrySetResult();await feedback.PendingHaptics.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.True(provider.Stopped);
    }

    private sealed class ControlledHaptics:IConsoleFeedbackVibrationProvider
    {
        internal TaskCompletionSource Finish=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal CancellationToken Token;
        internal int Count;
        internal bool Stopped;
        public async Task PlayConsoleFeedbackVibrationAsync(ConsoleHapticCue cue,int intensity,CancellationToken ct=default)
        {Token=ct;Count++;await Finish.Task.WaitAsync(ct);}
        public void StopConsoleVibration()=>Stopped=true;
    }
}
