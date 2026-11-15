using SynCore.ControllerVirtualization.Shared;
using SynCore.App.Services;
using System.Diagnostics;
namespace SynCore.ControllerVirtualization;
// Resident Guide subscription only: no cloak, virtual device or forwarding.
internal sealed class ResidentGuideObserver:IDisposable
{
    private readonly GameInputController physical;private readonly ControllerRumbleService? sdl;
    private readonly GuideInputRouting routing;
    internal bool Connected=>physical.IsConnected;
    internal ResidentGuideObserver(Action<GuideButtonState> guide,Action<string> log)
    {
        physical=GameInputController.Open(log);
        try
        {
            var identity=new HidHideClient(ControllerVirtualizationHost.HidHideCliPath,log).ResolvePhysicalController(physical.VendorId,physical.ProductId);
            var source=GuideInputSourcePolicy.Select(identity);
            if(source==GuideInputSource.Sdl)try{sdl=ControllerRumbleService.CreateResidentGuide(identity,log);}catch(Exception ex){log("RESIDENT SDL unavailable; physical GameInput retained: "+ex.Message);}
            routing=new(()=>sdl?.IsGuideAvailable==true,(down,_)=>guide(new(down,physical.Identity,Stopwatch.GetTimestamp())),()=>{},log);
            physical.GuideChanged+=(down,time)=>routing.Observe(GuideInputSource.GameInput,down,time);
            if(sdl is not null)sdl.GuideChanged+=(down,time)=>routing.Observe(GuideInputSource.Sdl,down,time);
            physical.Start(_=>{});log($"RESIDENT GUIDE READY Source={source} Physical={identity.InstancePath}");
        }
        catch{physical.Dispose();sdl?.Dispose();throw;}
    }
    public void Dispose(){sdl?.Dispose();physical.Dispose();routing.Reset();}
}
