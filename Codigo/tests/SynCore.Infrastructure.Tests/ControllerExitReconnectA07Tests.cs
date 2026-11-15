using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ControllerExitReconnectA07Tests
{
    [Fact]
    public async Task ReconnectDuringExitReconcilesConsoleAfterTransitionCompletes()
    {
        using var f=new Fixture();await f.BeginExit();
        f.Connect();Assert.Equal(0,f.Entries);Assert.True(f.ConsoleOpen);
        f.FinishExit();Assert.True(f.ConsoleOpen);Assert.Equal(1,f.Entries);Assert.Equal(1,f.Exits);
    }

    [Fact]
    public async Task ReconnectImmediatelyBeforeCompletionUsesCurrentPresenceEvenBeforeCallback()
    {
        using var f=new Fixture();await f.BeginExit();
        f.ConsoleOpen=false;f.Connected=true;
        f.Auto.CompleteExit(f.Connected);f.Connect();
        Assert.True(f.ConsoleOpen);Assert.Equal(1,f.Entries);Assert.Equal(0,f.ActiveDelays);
    }

    [Fact]
    public async Task DuplicateCallbacksAndCompletionNeverRequestTwoEntriesOrIntros()
    {
        using var f=new Fixture();await f.BeginExit();
        for(var i=0;i<10;i++)f.Connect();
        f.ConsoleOpen=false;
        for(var i=0;i<10;i++)f.Connect();
        Assert.Equal(0,f.Entries);f.FinishExit();
        for(var i=0;i<10;i++){f.Auto.CompleteExit(true);f.Connect();}
        Assert.Equal(1,f.Entries);Assert.Equal(1,f.Exits);Assert.True(f.ConsoleOpen);
    }

    [Fact]
    public async Task RepeatedDisconnectReconnectKeepsOneTransitionAndNoPendingTimers()
    {
        using var f=new Fixture();
        for(var cycle=0;cycle<100;cycle++)
        {
            await f.BeginExit();
            for(var duplicate=0;duplicate<5;duplicate++){f.Disconnect();f.Connect();}
            Assert.Equal(cycle+1,f.DelayCount);Assert.Equal(cycle+1,f.Exits);
            f.FinishExit();Assert.True(f.ConsoleOpen);Assert.Equal(cycle+1,f.Entries);Assert.Equal(0,f.ActiveDelays);
        }
        Assert.Equal(1,f.MaximumActiveDelays);
    }

    private sealed class Fixture:IDisposable
    {
        internal readonly ControllerAutoModeCoordinator Auto;
        internal bool ConsoleOpen=true,Connected=true;
        internal int Entries,Exits,DelayCount,ActiveDelays,MaximumActiveDelays;
        private TaskCompletionSource delay=new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource exit=new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal Fixture()=>Auto=new(()=>true,()=>ConsoleOpen,()=>{Entries++;ConsoleOpen=true;},()=>{Exits++;exit.TrySetResult();},Delay);
        private async Task Delay(TimeSpan _,CancellationToken ct)
        {
            DelayCount++;ActiveDelays++;MaximumActiveDelays=Math.Max(MaximumActiveDelays,ActiveDelays);
            try{await delay.Task.WaitAsync(ct);}finally{ActiveDelays--;}
        }
        internal async Task BeginExit()
        {
            delay=new(TaskCreationOptions.RunContinuationsAsynchronously);exit=new(TaskCreationOptions.RunContinuationsAsynchronously);
            Disconnect();Disconnect();delay.SetResult();await exit.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        internal void Connect(){Connected=true;Auto.HandleConnectionChanged(true);}
        internal void Disconnect(){Connected=false;Auto.HandleConnectionChanged(false);}
        internal void FinishExit(){ConsoleOpen=false;Auto.CompleteExit(Connected);}
        public void Dispose()=>Auto.Dispose();
    }
}
