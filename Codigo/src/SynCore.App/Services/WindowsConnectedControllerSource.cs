using System.Runtime.InteropServices;
using System.Text;
using Windows.Gaming.Input;
using Windows.System.Power;

namespace SynCore.App.Services;

// Only the live Windows controller inventory is authoritative. XInput slots may
// also contain the forwarding helper's virtual controller and are not identities.
internal sealed class WindowsConnectedControllerSource : IControllerBatterySource,IControllerConnectionMetadata,IDisposable
{
    private readonly GameInputPhysicalPresence physical=new(xboxOnly:false);
    private readonly Dictionary<string,(string Name,string Connection)> metadata=[];
    public IReadOnlyList<(string Identity,ControllerBatteryLevel Level,bool? IsCharging)> Read()
    {
        var next=new List<(string,ControllerBatteryLevel,bool?)>();metadata.Clear();
        var controllers=RawGameController.RawGameControllers.ToArray();
        var controllerIdentities=controllers.Select(value=>(Controller:value,Identity:physical.FindControllerIdentity(value.NonRoamableId))).ToArray();
        var devices=physical.ConnectedControllers.DistinctBy(value=>value.Identity).ToArray();
        foreach(var device in devices)
        {
            var id=device.Identity;
            var ancestry=ReadAncestry(device.Path);
            if(IsVirtual(ancestry))continue;
            if(next.Any(value=>value.Item1==id))continue;
            metadata[id]=(device.Vendor==0x045E?"Mando Xbox":"Mando",ConnectionFromAncestry(ancestry));
            var level=ControllerBatteryLevel.Unknown;bool? charging=null;
            try
            {
                var exact=controllerIdentities.Where(value=>value.Identity==id).ToArray();
                var matches=controllers.Where(value=>value.HardwareVendorId==device.Vendor&&value.HardwareProductId==device.Product).ToArray();
                // A model-only fallback is safe only when unique in both inventories.
                var controller=exact.Length==1?exact[0].Controller:matches.Length==1&&devices.Count(value=>value.Vendor==device.Vendor&&value.Product==device.Product)==1?matches[0]:null;
                var battery=controller?.TryGetBatteryReport();
                if(battery is not null)
                {
                    charging=battery.Status==BatteryStatus.Charging;
                    if(battery.FullChargeCapacityInMilliwattHours is >0&&battery.RemainingCapacityInMilliwattHours is int remaining)
                    {
                        var fraction=remaining/(double)battery.FullChargeCapacityInMilliwattHours.Value;
                        level=fraction<=.1?ControllerBatteryLevel.Critical:fraction<=.3?ControllerBatteryLevel.Low:fraction<=.7?ControllerBatteryLevel.Medium:ControllerBatteryLevel.High;
                    }
                }
            }
            catch { /* Battery availability never determines presence. */ }
            next.Add((id,level,charging));
        }
        return next;
    }
    public (string Name,string Connection) Describe(string identity)=>metadata.GetValueOrDefault(identity,("Mando",""));
    public void Dispose()=>physical.Dispose();
    internal static bool IsVirtual(IEnumerable<string> ancestry)=>ancestry.Any(value=>value.Contains("VIGEM",StringComparison.OrdinalIgnoreCase)||value.Contains("HIDMAESTRO",StringComparison.OrdinalIgnoreCase));
    internal static string ConnectionFromAncestry(IEnumerable<string> ancestry)
    {
        var paths=ancestry.ToArray();
        if(paths.Any(value=>value.StartsWith("BTH",StringComparison.OrdinalIgnoreCase)))return "Bluetooth";
        // The adapter must be an ancestor of THIS controller, not merely installed.
        if(paths.Any(value=>value.StartsWith("USB\\VID_045E&PID_02E6",StringComparison.OrdinalIgnoreCase)||value.StartsWith("USB\\VID_045E&PID_02FE",StringComparison.OrdinalIgnoreCase)))return "Xbox Wireless";
        if(paths.Any(value=>value.StartsWith("USB\\",StringComparison.OrdinalIgnoreCase)))return "USB";
        return "";
    }
    internal static IReadOnlyList<string> ReadAncestry(string identity)
    {
        var result=new List<string>();var key=new PropertyKey{Format=new Guid("78c34fc8-104a-4aca-9ea4-524d52996e57"),Id=256};
        var buffer=new byte[4096];uint size=(uint)buffer.Length;
        var id=identity;
        if(CM_Get_Device_Interface_Property(identity,ref key,out _,buffer,ref size,0)==0)id=Encoding.Unicode.GetString(buffer,0,(int)size).TrimEnd('\0');
        if(CM_Locate_DevNode(out var node,id,0)!=0)return result;
        for(var depth=0;depth<32;depth++)
        {
            var path=new StringBuilder(1024);
            if(CM_Get_Device_ID(node,path,(uint)path.Capacity,0)!=0)break;
            result.Add(path.ToString());
            if(CM_Get_Parent(out var parent,node,0)!=0)break;node=parent;
        }
        return result;
    }
    [StructLayout(LayoutKind.Sequential)]private struct PropertyKey{public Guid Format;public uint Id;}
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,EntryPoint="CM_Get_Device_Interface_PropertyW")]private static extern uint CM_Get_Device_Interface_Property(string path,ref PropertyKey key,out uint type,byte[] buffer,ref uint size,uint flags);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,EntryPoint="CM_Locate_DevNodeW")]private static extern uint CM_Locate_DevNode(out uint node,string id,uint flags);
    [DllImport("cfgmgr32.dll",CharSet=CharSet.Unicode,EntryPoint="CM_Get_Device_IDW")]private static extern uint CM_Get_Device_ID(uint node,StringBuilder id,uint size,uint flags);
    [DllImport("cfgmgr32.dll")]private static extern uint CM_Get_Parent(out uint parent,uint node,uint flags);
}
