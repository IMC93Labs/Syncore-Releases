using System.Globalization;
using System.Text.RegularExpressions;
using Windows.Devices.Bluetooth;

namespace SynCore.App.Services;

// A missing/denied link query is unknown, never evidence of a disconnect.
internal sealed class BluetoothLinkPresence
{
    private readonly HashSet<string> observedConnected=[],disconnected=[];
    internal bool IsPresent(string identity)=>!disconnected.Contains(identity);
    internal void Observe(string identity,bool connected)
    {
        if(connected){observedConnected.Add(identity);disconnected.Remove(identity);}
        else if(observedConnected.Contains(identity))disconnected.Add(identity);
    }
    internal void Remove(string identity){observedConnected.Remove(identity);disconnected.Remove(identity);}
}

internal sealed class BluetoothControllerLink:IDisposable
{
    private readonly BluetoothDevice? classic;
    private readonly BluetoothLEDevice? lowEnergy;
    public bool IsConnected=>(classic?.ConnectionStatus??lowEnergy!.ConnectionStatus)==BluetoothConnectionStatus.Connected;
    public event EventHandler? Changed;
    private BluetoothControllerLink(BluetoothDevice device){classic=device;device.ConnectionStatusChanged+=ClassicChanged;}
    private BluetoothControllerLink(BluetoothLEDevice device){lowEnergy=device;device.ConnectionStatusChanged+=LowEnergyChanged;}
    private void ClassicChanged(BluetoothDevice sender,object args)=>Changed?.Invoke(this,EventArgs.Empty);
    private void LowEnergyChanged(BluetoothLEDevice sender,object args)=>Changed?.Invoke(this,EventArgs.Empty);
    internal static (ulong Address,bool LowEnergy)? AddressFromAncestry(IEnumerable<string> ancestry)
    {
        foreach(var path in ancestry.Where(value=>value.StartsWith("BTH",StringComparison.OrdinalIgnoreCase)))
        {
            var match=Regex.Match(path,@"(?:DEV_|BLUETOOTHDEVICE_)([0-9A-F]{12})(?:[^0-9A-F]|$)",RegexOptions.IgnoreCase);
            if(match.Success&&ulong.TryParse(match.Groups[1].Value,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out var address))return(address,path.StartsWith("BTHLE",StringComparison.OrdinalIgnoreCase));
        }
        return null;
    }
    internal static async Task<BluetoothControllerLink?> OpenAsync(string path)
    {
        var address=AddressFromAncestry(WindowsConnectedControllerSource.ReadAncestry(path));if(address is null)return null;
        if(address.Value.LowEnergy){var device=await BluetoothLEDevice.FromBluetoothAddressAsync(address.Value.Address);return device is null?null:new(device);}
        var classic=await BluetoothDevice.FromBluetoothAddressAsync(address.Value.Address);return classic is null?null:new(classic);
    }
    public void Dispose()
    {
        if(classic is not null){classic.ConnectionStatusChanged-=ClassicChanged;classic.Dispose();}
        if(lowEnergy is not null){lowEnergy.ConnectionStatusChanged-=LowEnergyChanged;lowEnergy.Dispose();}
    }
}
