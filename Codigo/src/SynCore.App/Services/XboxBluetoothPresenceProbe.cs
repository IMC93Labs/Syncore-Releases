using System.Runtime.InteropServices;

namespace SynCore.App.Services;

internal enum XboxBluetoothPresence { Unavailable, NotConnected, ConnectedUnique, Ambiguous }

internal interface IXboxBluetoothPresenceProbe
{
    XboxBluetoothPresence Current { get; }
    void RefreshIfNeeded();
}

// XInput has no stable link to a Bluetooth address. The early path is therefore
// deliberately narrower than the battery fallback: exactly one current,
// authenticated and remembered Xbox controller must be reported by Windows.
internal sealed class WindowsXboxBluetoothPresenceProbe : IXboxBluetoothPresenceProbe
{
    private int refreshing;
    private long nextRefreshTick;
    private int current=(int)XboxBluetoothPresence.Unavailable;

    public XboxBluetoothPresence Current=>(XboxBluetoothPresence)Volatile.Read(ref current);

    public void RefreshIfNeeded()
    {
        var now=Environment.TickCount64;
        if(now<Volatile.Read(ref nextRefreshTick)||Interlocked.Exchange(ref refreshing,1)!=0)return;
        Volatile.Write(ref nextRefreshTick,now+400);
        _=Task.Run(Refresh);
    }

    private void Refresh()
    {
        try
        {
            var search=new BluetoothDeviceSearchParams
            {
                Size=Marshal.SizeOf<BluetoothDeviceSearchParams>(),ReturnAuthenticated=true,
                ReturnRemembered=true,ReturnUnknown=false,ReturnConnected=true,IssueInquiry=false
            };
            var device=new BluetoothDeviceInfo{Size=Marshal.SizeOf<BluetoothDeviceInfo>()};
            var searchHandle=BluetoothFindFirstDevice(ref search,ref device);
            if(searchHandle==IntPtr.Zero){Volatile.Write(ref current,(int)XboxBluetoothPresence.NotConnected);return;}
            try
            {
                var xbox=0;
                do { if(IsConnectedXboxController(device))xbox++;device=new BluetoothDeviceInfo{Size=Marshal.SizeOf<BluetoothDeviceInfo>()}; }
                while(BluetoothFindNextDevice(searchHandle,ref device));
                Volatile.Write(ref current,(int)(xbox switch {0=>XboxBluetoothPresence.NotConnected,1=>XboxBluetoothPresence.ConnectedUnique,_=>XboxBluetoothPresence.Ambiguous}));
            }
            finally { BluetoothFindDeviceClose(searchHandle); }
        }
        catch(Exception ex) when(ex is DllNotFoundException or EntryPointNotFoundException or UnauthorizedAccessException)
        {
            Volatile.Write(ref current,(int)XboxBluetoothPresence.Unavailable);
        }
        finally { Volatile.Write(ref refreshing,0); }
    }

    private static bool IsConnectedXboxController(BluetoothDeviceInfo device)
        =>device.Connected&&device.Authenticated&&device.Remembered&&device.Name.Contains("Xbox",StringComparison.OrdinalIgnoreCase)&&device.Name.Contains("Controller",StringComparison.OrdinalIgnoreCase);

    [StructLayout(LayoutKind.Sequential)]
    private struct BluetoothDeviceSearchParams
    {
        public int Size;[MarshalAs(UnmanagedType.Bool)]public bool ReturnAuthenticated,ReturnRemembered,ReturnUnknown,ReturnConnected,IssueInquiry;public byte TimeoutMultiplier;public IntPtr RadioHandle;
    }

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    private struct BluetoothDeviceInfo
    {
        public int Size;public ulong Address;public uint ClassOfDevice;[MarshalAs(UnmanagedType.Bool)]public bool Connected,Remembered,Authenticated;public SystemTime LastSeen,LastUsed;[MarshalAs(UnmanagedType.ByValTStr,SizeConst=248)]public string Name;
    }

    [StructLayout(LayoutKind.Sequential)] private struct SystemTime { public ushort Year,Month,DayOfWeek,Day,Hour,Minute,Second,Milliseconds; }
    [DllImport("bthprops.cpl",SetLastError=true)] private static extern IntPtr BluetoothFindFirstDevice(ref BluetoothDeviceSearchParams search,ref BluetoothDeviceInfo device);
    [DllImport("bthprops.cpl",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool BluetoothFindNextDevice(IntPtr handle,ref BluetoothDeviceInfo device);
    [DllImport("bthprops.cpl",SetLastError=true)] [return:MarshalAs(UnmanagedType.Bool)] private static extern bool BluetoothFindDeviceClose(IntPtr handle);
}

internal sealed class FixedXboxBluetoothPresenceProbe(XboxBluetoothPresence value) : IXboxBluetoothPresenceProbe
{
    public XboxBluetoothPresence Current=>value;
    public void RefreshIfNeeded() { }
}
