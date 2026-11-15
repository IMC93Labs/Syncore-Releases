using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace SynCore.App.Services;

internal sealed record PairableController(string Id,string Name,string Transport);
internal sealed record PairingOutcome(bool Paired,string Message);

internal interface IControllerPairingPlatform
{
    Task<(bool Available,string Message,bool IsOff)> BluetoothAvailabilityAsync();
    Task<(bool Available,string Message,bool IsOff)> EnableBluetoothAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<PairableController>> SearchBluetoothAsync(CancellationToken cancellationToken);
    Task<PairingOutcome> PairBluetoothAsync(string id,CancellationToken cancellationToken);
    Task<bool> XboxAdapterPresentAsync();
    Task<IReadOnlyList<PairableController>> SearchXboxWirelessAsync(CancellationToken cancellationToken);
    Task<PairingOutcome> PairXboxWirelessAsync(string id,CancellationToken cancellationToken);
}

internal sealed class WindowsControllerPairingPlatform:IControllerPairingPlatform
{
    private readonly Dictionary<string,DeviceInformation> discovered=new(StringComparer.Ordinal);
    private static readonly string[] ControllerNames=["controller","mando","gamepad","xbox","dualsense","dualshock","joy-con","pro controller","8bitdo","gamesir","gulikit"];
    private const string XboxWirelessSelector="System.Devices.Aep.ProtocolId:=\"{1f731912-550d-4404-8684-fa695f88486b}\"";

    public async Task<(bool Available,string Message,bool IsOff)> BluetoothAvailabilityAsync()
    {
        var adapter=await BluetoothAdapter.GetDefaultAsync();
        if(adapter is null)return(false,"No se ha detectado un adaptador Bluetooth en este PC.",false);
        var radio=await adapter.GetRadioAsync();
        if(radio is null)return(false,"Windows no permite acceder a la radio Bluetooth.",false);
        if(radio.State!=RadioState.On)return(false,radio.State==RadioState.Off?"Bluetooth está apagado.":"Bluetooth está deshabilitado por Windows o por el hardware.",radio.State==RadioState.Off);
        if(!adapter.IsClassicSupported&&!adapter.IsLowEnergySupported)return(false,"Este adaptador no admite la búsqueda Bluetooth necesaria.",false);
        return(true,"Pon el mando en modo de emparejamiento para buscarlo.",false);
    }

    public async Task<(bool Available,string Message,bool IsOff)> EnableBluetoothAsync(CancellationToken cancellationToken)
    {
        var adapter=await BluetoothAdapter.GetDefaultAsync();
        var radio=adapter is null?null:await adapter.GetRadioAsync();
        if(radio is null)return(false,"Windows no permite acceder a la radio Bluetooth.",false);
        if(radio.State==RadioState.On)return await BluetoothAvailabilityAsync();
        var access=await Radio.RequestAccessAsync().AsTask(cancellationToken);
        if(access!=RadioAccessStatus.Allowed)return(false,RadioDeniedMessage(access),true);
        access=await radio.SetStateAsync(RadioState.On).AsTask(cancellationToken);
        if(access!=RadioAccessStatus.Allowed)return(false,RadioDeniedMessage(access),true);
        for(var attempt=0;attempt<50&&radio.State!=RadioState.On;attempt++)await Task.Delay(100,cancellationToken);
        if(radio.State!=RadioState.On)return(false,"Windows aceptó la solicitud, pero Bluetooth sigue apagado. Comprueba el interruptor físico o las restricciones del equipo.",true);
        return await BluetoothAvailabilityAsync();
    }

    private static string RadioDeniedMessage(RadioAccessStatus access)=>access switch
    {
        RadioAccessStatus.DeniedByUser=>"No se ha concedido permiso para encender Bluetooth.",
        RadioAccessStatus.DeniedBySystem=>"Windows impide encender Bluetooth por permisos o restricciones del sistema.",
        _=>"Windows no ha autorizado el encendido de Bluetooth."
    };

    public async Task<IReadOnlyList<PairableController>> SearchBluetoothAsync(CancellationToken cancellationToken)
    {
        var availability=await BluetoothAvailabilityAsync();
        if(!availability.Available)throw new InvalidOperationException(availability.Message);
        lock(discovered)discovered.Clear();
        var result=new Dictionary<string,PairableController>(StringComparer.Ordinal);
        var watchers=new List<DeviceWatcher>();
        void Watch(string selector,string transport)
        {
            var watcher=DeviceInformation.CreateWatcher(selector,null,DeviceInformationKind.AssociationEndpoint);
            watcher.Added+=(_,device)=>
            {
                if(string.IsNullOrWhiteSpace(device.Name)||!ControllerNames.Any(name=>device.Name.Contains(name,StringComparison.OrdinalIgnoreCase))||device.Pairing.IsPaired||!device.Pairing.CanPair)return;
                lock(discovered){result[device.Id]=new(device.Id,device.Name,transport);discovered[device.Id]=device;}
            };
            watchers.Add(watcher);watcher.Start();
        }
        try
        {
            var adapter=await BluetoothAdapter.GetDefaultAsync();
            if(adapter?.IsClassicSupported==true)Watch(BluetoothDevice.GetDeviceSelectorFromPairingState(false),"Bluetooth");
            if(adapter?.IsLowEnergySupported==true)Watch(BluetoothLEDevice.GetDeviceSelectorFromPairingState(false),"Bluetooth LE");
            await Task.Delay(TimeSpan.FromSeconds(10),cancellationToken);
            lock(discovered)return result.Values.OrderBy(value=>value.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
        finally{foreach(var watcher in watchers)if(watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)watcher.Stop();}
    }

    public async Task<PairingOutcome> PairBluetoothAsync(string id,CancellationToken cancellationToken)
    {
        DeviceInformation? device;lock(discovered)discovered.TryGetValue(id,out device);
        if(device is null)return new(false,"El mando ya no está disponible. Vuelve a buscarlo.");
        if(device.Pairing.IsPaired)return new(true,"El mando ya está emparejado en Windows.");
        if(!device.Pairing.CanPair)return new(false,"Windows no permite emparejar este dispositivo ahora. Activa el modo de emparejamiento y reintenta.");
        var result=await device.Pairing.PairAsync().AsTask(cancellationToken);
        return result.Status switch
        {
            DevicePairingResultStatus.Paired or DevicePairingResultStatus.AlreadyPaired=>new(true,"Emparejado en Windows. Esperando a que el mando se conecte."),
            DevicePairingResultStatus.AuthenticationTimeout or DevicePairingResultStatus.NotReadyToPair=>new(false,"Se agotó el tiempo. Activa de nuevo el modo de emparejamiento del mando."),
            DevicePairingResultStatus.AccessDenied=>new(false,"Windows ha denegado el emparejamiento. Comprueba los permisos de Bluetooth."),
            DevicePairingResultStatus.PairingCanceled=>new(false,"Emparejamiento cancelado."),
            DevicePairingResultStatus.AuthenticationFailure or DevicePairingResultStatus.ConnectionRejected=>new(false,"El mando rechazó la conexión. Reintenta con el mando en modo de emparejamiento."),
            _=>new(false,$"Windows no ha podido emparejar el mando ({result.Status}).")
        };
    }

    public async Task<bool> XboxAdapterPresentAsync()
    {
        var devices=await DeviceInformation.FindAllAsync(null,["System.Devices.DeviceInstanceId"],DeviceInformationKind.Device);
        return devices.Any(device=>
        {
            var instanceId=device.Properties.TryGetValue("System.Devices.DeviceInstanceId",out var value)?value?.ToString()??"":device.Id;
            return device.Name.Contains("Xbox Wireless Adapter",StringComparison.OrdinalIgnoreCase)
                ||device.Name.Contains("Adaptador inalámbrico Xbox",StringComparison.OrdinalIgnoreCase)
                ||instanceId.Contains("VID_045E&PID_02E6",StringComparison.OrdinalIgnoreCase)
                ||instanceId.Contains("VID_045E&PID_02FE",StringComparison.OrdinalIgnoreCase);
        });
    }

    public async Task<IReadOnlyList<PairableController>> SearchXboxWirelessAsync(CancellationToken cancellationToken)
    {
        lock(discovered)discovered.Clear();
        var result=new Dictionary<string,PairableController>(StringComparer.Ordinal);
        var seen=new Dictionary<string,DeviceInformation>(StringComparer.Ordinal);
        var found=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var watcher=DeviceInformation.CreateWatcher(XboxWirelessSelector,["System.Devices.Aep.IsPresent"],DeviceInformationKind.AssociationEndpoint);
        void AddIfAvailable(DeviceInformation device)
        {
            if(device.Pairing.IsPaired||!device.Pairing.CanPair||string.IsNullOrWhiteSpace(device.Name)||device.Properties.TryGetValue("System.Devices.Aep.IsPresent",out var present)&&present is false)return;
            lock(discovered){result[device.Id]=new(device.Id,device.Name,"Xbox Wireless");discovered[device.Id]=device;}
            found.TrySetResult();
        }
        watcher.Added+=(_,device)=>{lock(seen)seen[device.Id]=device;AddIfAvailable(device);};
        watcher.Updated+=(_,update)=>{DeviceInformation? device;lock(seen){if(!seen.TryGetValue(update.Id,out device))return;device.Update(update);}AddIfAvailable(device);};
        try
        {
            watcher.Start();
            await Task.WhenAny(found.Task,Task.Delay(TimeSpan.FromSeconds(20),cancellationToken));
            cancellationToken.ThrowIfCancellationRequested();
            lock(discovered)return result.Values.OrderBy(value=>value.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
        }
        finally{if(watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted)watcher.Stop();}
    }

    public async Task<PairingOutcome> PairXboxWirelessAsync(string id,CancellationToken cancellationToken)
    {
        DeviceInformation? device;lock(discovered)discovered.TryGetValue(id,out device);
        if(device is null)return new(false,"El mando Xbox Wireless ya no está disponible. Vuelve a buscarlo.");
        if(device.Pairing.IsPaired)return new(true,"El mando ya está emparejado en Windows.");
        if(!device.Pairing.CanPair)return new(false,"Windows no permite emparejar este mando ahora. Activa de nuevo su modo de emparejamiento.");
        var result=await device.Pairing.PairAsync().AsTask(cancellationToken);
        return result.Status is DevicePairingResultStatus.Paired or DevicePairingResultStatus.AlreadyPaired
            ?new(true,"Emparejado por Xbox Wireless. Esperando a que el mando se conecte.")
            :new(false,$"Windows no ha podido emparejar el mando Xbox Wireless ({result.Status}).");
    }
}
