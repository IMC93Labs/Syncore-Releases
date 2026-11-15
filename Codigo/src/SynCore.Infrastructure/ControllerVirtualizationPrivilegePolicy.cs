using System.Diagnostics;
using SynCore.Core;

namespace SynCore.ControllerVirtualization.Shared;

public enum ControllerPrivilegeOperation{Presence,Forwarding,Rumble,HidHideConfiguration,CreateVirtualDevice,RemoveVirtualDevice,PnpRecovery}
public static class ControllerVirtualizationPrivilegePolicy
{
    public const string HelperExecutable="SynCore.ControllerVirtualization.exe";
    public const string HelperAssembly="SynCore.ControllerVirtualization.dll";
    public const string BrokerAssembly="SynCore.ControllerBroker.dll";
    // Frozen SCM/IPC identifiers: changing these would break 1.x upgrades.
    public const string BrokerService=LegacyGameSyncHubCompatibility.ControllerBrokerServiceName;
    public const string BrokerPipe=LegacyGameSyncHubCompatibility.ControllerBrokerPipeName;
    public const int ProtocolMagic=LegacyGameSyncHubCompatibility.ControllerProtocolMagic;
    public static bool IsFixedXbox360Instance(string instance)=>
        instance.StartsWith(@"ROOT\VID_045E&PID_028E&IG_00\",StringComparison.OrdinalIgnoreCase)||
        instance.StartsWith(@"SWD\HIDMAESTRO\",StringComparison.OrdinalIgnoreCase)||
        instance.StartsWith(@"HID\VID_045E&PID_028E&IG_00\",StringComparison.OrdinalIgnoreCase);
    public static bool RequiresAdministrator(ControllerPrivilegeOperation operation)=>operation switch
    {
        ControllerPrivilegeOperation.Presence or ControllerPrivilegeOperation.Forwarding or ControllerPrivilegeOperation.Rumble or ControllerPrivilegeOperation.HidHideConfiguration=>false,
        ControllerPrivilegeOperation.CreateVirtualDevice or ControllerPrivilegeOperation.RemoveVirtualDevice or ControllerPrivilegeOperation.PnpRecovery=>true,
        _=>throw new ArgumentOutOfRangeException(nameof(operation))
    };
    public static ProcessStartInfo RuntimeStart(string executable,string directory)=>new(executable){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=directory};
}
