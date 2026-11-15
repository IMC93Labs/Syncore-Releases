using System.Net.NetworkInformation;

namespace SynCore.App.Services;

internal readonly record struct ConsoleNetworkAdapter(NetworkInterfaceType Type,bool Active);

internal static class ConsoleNetworkStatus
{
    internal static string Classify(IEnumerable<ConsoleNetworkAdapter> adapters)
    {
        var active=adapters.Where(value=>value.Active).Select(value=>value.Type).ToArray();
        if(active.Any(value=>value is NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.FastEthernetT))return "Ethernet";
        return active.Contains(NetworkInterfaceType.Wireless80211)?"Wi-Fi":"Sin conexión";
    }

    internal static string Read()
    {
        try
        {
            var adapters=new List<ConsoleNetworkAdapter>();
            foreach(var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                try
                {
                    var active=adapter.OperationalStatus==OperationalStatus.Up&&adapter.GetIPProperties().GatewayAddresses.Any(address=>address.Address is not null&&!address.Address.Equals(System.Net.IPAddress.Any)&&!address.Address.Equals(System.Net.IPAddress.IPv6Any));
                    adapters.Add(new(adapter.NetworkInterfaceType,active));
                }
                catch(NetworkInformationException){}
            }
            return Classify(adapters);
        }
        catch(NetworkInformationException){return "Sin conexión";}
    }
}
