using SynCore.ControllerVirtualization;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class GuidePhysicalRoutingTests
{
    [Fact] public void BluetoothFirstPressMissingFromGameInputUsesRealSdlWithoutDuplicateLaterEvents()
    {
        var events=new List<bool>();var routing=new GuideInputRouting(()=>true,(down,_)=>events.Add(down),()=>{});
        // Hardware trace: registration succeeds, but only SDL observes the first DOWN/UP.
        routing.Observe(GuideInputSource.Sdl,true,1);routing.Observe(GuideInputSource.Sdl,false,2);
        Assert.Equal(new[]{true,false},events);
        routing.Observe(GuideInputSource.GameInput,true,3);routing.Observe(GuideInputSource.Sdl,true,4);
        routing.Observe(GuideInputSource.GameInput,false,5);routing.Observe(GuideInputSource.Sdl,false,6);
        Assert.Equal(new[]{true,false,true,false},events);
        routing.Reset();routing.Observe(GuideInputSource.Sdl,true,7);routing.Observe(GuideInputSource.Sdl,false,8);
        Assert.Equal(new[]{true,false,true,false,true,false},events);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FirstRealProducerOwnsPressAndReleaseWithoutDuplicates(bool firstIsSdl)
    {
        var first=firstIsSdl?GuideInputSource.Sdl:GuideInputSource.GameInput;
        var events=new List<bool>();var routing=new GuideInputRouting(()=>true,(down,_)=>events.Add(down),()=>{});
        var other=first==GuideInputSource.Sdl?GuideInputSource.GameInput:GuideInputSource.Sdl;
        routing.Observe(first,true,1);routing.Observe(other,true,2);routing.Observe(first,true,3);
        routing.Observe(other,false,4);Assert.Equal(new[]{true},events);
        routing.Observe(first,false,5);routing.Observe(first,false,6);
        routing.Observe(other,true,7);routing.Observe(other,false,8);
        Assert.Equal(new[]{true,false},events);Assert.Equal(first,routing.Selected);
        routing.Observe(first,true,9);routing.Observe(first,false,10);Assert.Equal(new[]{true,false,true,false},events);
    }
    [Fact] public void HidHideLossCancelsHeldGestureAndRetainsGameInput()
    {
        bool sdl=true;int cancelled=0;var events=new List<bool>();
        var routing=new GuideInputRouting(()=>sdl,(down,_)=>events.Add(down),()=>cancelled++);
        routing.Observe(GuideInputSource.Sdl,true,1);sdl=false;
        routing.Observe(GuideInputSource.GameInput,false,2);
        Assert.Equal(1,cancelled);Assert.Equal(new[]{true},events);Assert.Null(routing.Selected);
        routing.Observe(GuideInputSource.GameInput,true,3);routing.Observe(GuideInputSource.GameInput,false,4);
        Assert.Equal(new[]{true,true,false},events);Assert.Equal(GuideInputSource.GameInput,routing.Selected);
    }
    [Fact] public void MissingSdlDoesNotBlockRealGameInputGuide()
    {
        var events=new List<bool>();var routing=new GuideInputRouting(()=>false,(down,_)=>events.Add(down),()=>{});
        routing.Observe(GuideInputSource.Sdl,true,1);routing.Observe(GuideInputSource.GameInput,false,2);
        Assert.Empty(events);routing.Observe(GuideInputSource.GameInput,true,3);routing.Observe(GuideInputSource.GameInput,false,4);
        Assert.Equal(new[]{true,false},events);
    }
    [Fact] public void DisconnectResetCancelsAndReconnectSelectsTheNewProducer()
    {
        int cancelled=0;var events=new List<bool>();var routing=new GuideInputRouting(()=>true,(down,_)=>events.Add(down),()=>cancelled++);
        routing.Observe(GuideInputSource.GameInput,true,1);routing.Reset();routing.Observe(GuideInputSource.GameInput,false,2);
        Assert.Equal(1,cancelled);Assert.Equal(new[]{true},events);
        routing.Observe(GuideInputSource.Sdl,true,3);routing.Observe(GuideInputSource.Sdl,false,4);
        Assert.Equal(GuideInputSource.Sdl,routing.Selected);Assert.Equal(new[]{true,true,false},events);
    }
}
