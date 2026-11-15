namespace SynCore.ControllerVirtualization.Shared;

public sealed record HidHideSnapshot(bool PriorCloak,bool MainApplicationRegistered,bool HelperApplicationRegistered,bool PhysicalHidden,string MainApplication,string HelperApplication,string PhysicalInstancePath);
public sealed record HidHideMutationPlan(bool EnableCloak,IReadOnlyList<string> ApplicationsToAdd,bool HidePhysical,string? PhysicalInstancePath)
{
    public static HidHideMutationPlan From(HidHideSnapshot snapshot)=>new(!snapshot.PriorCloak,[..new[]{snapshot.MainApplicationRegistered?null:snapshot.MainApplication,snapshot.HelperApplicationRegistered?null:snapshot.HelperApplication}.Where(value=>value is not null).Select(value=>value!)],!snapshot.PhysicalHidden,snapshot.PhysicalInstancePath);
}
public sealed record RollbackJournal(string SessionId,string PhysicalInstancePath,string[] VirtualInstanceIds,bool PriorCloak,string[] ApplicationsAdded,bool HidePhysical,bool Completed)
{
    public bool RequiresRollback=>!Completed;
}

public sealed record ControllerVirtualizationPreflightResult(bool Available,string Message);
public static class ControllerVirtualizationPreflight
{
    public static ControllerVirtualizationPreflightResult Evaluate(bool hidHide,bool gameInput,bool hidMaestro,int physicalControllers,bool virtualIdentityAvailable=true)
    {
        if(!hidHide)return new(false,"HidHide ausente.");if(!gameInput)return new(false,"GameInput ausente.");if(!hidMaestro)return new(false,"HIDMaestro ausente o no utilizable.");
        if(physicalControllers==0)return new(false,"No hay mando físico.");if(physicalControllers>1)return new(false,"Selección multi-controller todavía no disponible.");if(!virtualIdentityAvailable)return new(false,"No se identificó el virtual creado.");return new(true,"Preflight correcto.");
    }
}

public readonly record struct ControllerProxyState(uint Buttons,float LeftTrigger,float RightTrigger,float LeftX,float LeftY,float RightX,float RightY)
{
    public static ControllerProxyState Neutral=>default;
    public bool IsNeutral=>this==Neutral;
}

public static class ControllerVirtualizationInputPolicy
{
    public const float HidMaestroExactXCenter=32768.5f/65535f;
    public const float HidMaestroExactYCenter=.5f;
    public static ControllerProxyState ForGame(ControllerProxyState physical,bool overlayVisible)=>overlayVisible?ControllerProxyState.Neutral:physical;
    public static uint ForwardGameplayButtons(uint gamepadButtons,uint systemButtons)=>gamepadButtons;
}

public readonly record struct GameInputGuideRegistration(int HResult,ulong Token,string PhysicalControllerId,string VirtualControllerId)
{
    public bool IsValid=>HResult>=0&&Token!=0&&!string.IsNullOrWhiteSpace(PhysicalControllerId)&&!string.Equals(PhysicalControllerId,VirtualControllerId,StringComparison.OrdinalIgnoreCase);
}

public sealed class GuideOverlayToggleState(int debounceMilliseconds=250)
{
    private readonly object gate=new();private long lastAcceptedTimestamp;private bool isOpen;
    public bool IsOpen{get{lock(gate)return isOpen;}}
    public bool TryAcceptPress(long timestamp,long frequency)
    {
        if(frequency<=0)throw new ArgumentOutOfRangeException(nameof(frequency));lock(gate){if(lastAcceptedTimestamp!=0&&(timestamp-lastAcceptedTimestamp)*1000d/frequency<debounceMilliseconds)return false;lastAcceptedTimestamp=timestamp;isOpen=!isOpen;return true;}
    }
    public void ForceClosed(){lock(gate)isOpen=false;}
}
