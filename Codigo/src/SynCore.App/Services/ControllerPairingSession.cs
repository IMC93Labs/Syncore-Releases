using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace SynCore.App.Services;

internal enum ControllerPairingMode{Bluetooth,XboxAdapter}
internal enum ControllerPairingStage{Checking,Searching,SelectDevice,Connecting,WaitingForConnection,Connected,Error}

internal sealed class ControllerPairingSession:INotifyPropertyChanged,IDisposable
{
    private readonly IControllerPairingPlatform platform;
    private readonly IGamepadInputProvider gamepad;
    private readonly Func<TimeSpan,CancellationToken,Task> delay;
    private CancellationTokenSource? operation;
    private bool isOpen;
    private string status="";
    private PairableController? selectedDevice;
    private ControllerPairingStage stage;
    private bool wasConnected;
    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action<bool>? OpenChanged;
    public event Action? StageChanged;
    public ObservableCollection<PairableController> Devices{get;}=[];
    public bool IsOpen{get=>isOpen;private set{if(isOpen==value)return;isOpen=value;Changed();OpenChanged?.Invoke(value);}}
    public ControllerPairingMode Mode{get;private set;}
    public ControllerPairingStage Stage{get=>stage;private set{stage=value;Changed();Changed(nameof(CanPair));Changed(nameof(CanRetry));Changed(nameof(IsSearching));Changed(nameof(ShowDevices));Changed(nameof(CloseLabel));StageChanged?.Invoke();}}
    public string Title=>Mode==ControllerPairingMode.Bluetooth?"EMPAREJAR POR BLUETOOTH":"EMPAREJAR CON ADAPTADOR XBOX";
    public string Status{get=>status;private set{status=value;Changed();}}
    public PairableController? SelectedDevice{get=>selectedDevice;set{selectedDevice=value;Changed();Changed(nameof(CanPair));}}
    public bool CanPair=>Stage==ControllerPairingStage.SelectDevice&&SelectedDevice is not null;
    public bool CanRetry=>Stage is ControllerPairingStage.Error or ControllerPairingStage.SelectDevice;
    public bool IsSearching=>Stage is ControllerPairingStage.Checking or ControllerPairingStage.Searching or ControllerPairingStage.Connecting or ControllerPairingStage.WaitingForConnection;
    public bool ShowDevices=>Stage==ControllerPairingStage.SelectDevice;
    public string CloseLabel=>Stage==ControllerPairingStage.Connected?"SALIR":"CANCELAR";

    public ControllerPairingSession(IControllerPairingPlatform platform,IGamepadInputProvider gamepad,Func<TimeSpan,CancellationToken,Task>? delay=null)
    {this.platform=platform;this.gamepad=gamepad;this.delay=delay??Task.Delay;gamepad.ConnectionChanged+=Gamepad_ConnectionChanged;}

    public Task StartAsync(ControllerPairingMode mode)
    {
        operation?.Cancel();operation?.Dispose();operation=new CancellationTokenSource();
        Mode=mode;Changed(nameof(Title));Devices.Clear();SelectedDevice=null;wasConnected=gamepad.IsConnected;IsOpen=true;
        return mode==ControllerPairingMode.Bluetooth?SearchAsync(operation.Token):CheckXboxAsync(operation.Token);
    }

    public Task RetryAsync()=>StartAsync(Mode);

    private async Task SearchAsync(CancellationToken token)
    {
        try
        {
            Stage=ControllerPairingStage.Checking;Status="Comprobando Bluetooth...";
            var availability=await platform.BluetoothAvailabilityAsync();token.ThrowIfCancellationRequested();
            if(availability.IsOff){Status="Bluetooth está apagado. Vamos a activarlo para buscar mandos";availability=await platform.EnableBluetoothAsync(token);token.ThrowIfCancellationRequested();}
            if(!availability.Available){Stage=ControllerPairingStage.Error;Status=availability.Message;return;}
            Stage=ControllerPairingStage.Searching;Status="Buscando mandos. Activa el modo de emparejamiento del mando...";
            var devices=await platform.SearchBluetoothAsync(token);token.ThrowIfCancellationRequested();
            foreach(var device in devices)Devices.Add(device);
            Stage=Devices.Count==0?ControllerPairingStage.Error:ControllerPairingStage.SelectDevice;
            Status=Devices.Count==0?"No se detectaron mandos Bluetooth. Acércalo, activa el modo de emparejamiento y pulsa Reintentar.":"Selecciona el mando que quieres emparejar.";
            SelectedDevice=Devices.FirstOrDefault();
        }
        catch(OperationCanceledException){}
        catch(Exception ex){if(!token.IsCancellationRequested){Stage=ControllerPairingStage.Error;Status=$"No se pudo buscar por Bluetooth: {ex.Message}";}}
    }

    public async Task PairSelectedAsync()
    {
        if(!CanPair||operation is null)return;
        var id=SelectedDevice!.Id;var token=operation.Token;
        try
        {
            Stage=ControllerPairingStage.Connecting;Status=$"Conectando {SelectedDevice.Name} con Windows...";
            var result=Mode==ControllerPairingMode.Bluetooth?await platform.PairBluetoothAsync(id,token):await platform.PairXboxWirelessAsync(id,token);token.ThrowIfCancellationRequested();
            if(!result.Paired){Stage=ControllerPairingStage.Error;Status=result.Message;return;}
            Stage=ControllerPairingStage.WaitingForConnection;Status=result.Message;
            if(wasConnected)
            {
                Status="Mando emparejado. Esperando la confirmación de su conexión.";
                await delay(TimeSpan.FromSeconds(25),token);
                if(Stage==ControllerPairingStage.WaitingForConnection){Stage=ControllerPairingStage.Error;Status="Mando emparejado, pero no se ha podido confirmar una nueva conexión porque ya había otro mando conectado.";}
            }
            else await WaitForControllerAsync(token);
        }
        catch(OperationCanceledException){}
        catch(Exception ex){if(!token.IsCancellationRequested){Stage=ControllerPairingStage.Error;Status=$"No se pudo emparejar: {ex.Message}";}}
    }

    private async Task CheckXboxAsync(CancellationToken token)
    {
        try
        {
            Stage=ControllerPairingStage.Checking;Status="Buscando el adaptador Xbox Wireless...";
            var found=await platform.XboxAdapterPresentAsync();token.ThrowIfCancellationRequested();
            if(!found){Stage=ControllerPairingStage.Error;Status="No se ha detectado un adaptador Xbox Wireless conectado. Conéctalo y pulsa Reintentar.";return;}
            Stage=ControllerPairingStage.Searching;Status="Buscando mandos Xbox Wireless. Pon el mando en modo de emparejamiento.";
            var devices=await platform.SearchXboxWirelessAsync(token);token.ThrowIfCancellationRequested();
            foreach(var device in devices)Devices.Add(device);
            if(gamepad.IsConnected&&!wasConnected&&gamepad.IsPhysicalDevice){Stage=ControllerPairingStage.Connected;Status="Mando conectado correctamente";return;}
            Stage=Devices.Count>0?ControllerPairingStage.SelectDevice:ControllerPairingStage.Error;SelectedDevice=Devices.FirstOrDefault();
            Status=Devices.Count>0?"Selecciona el mando Xbox Wireless que quieres emparejar.":"Se agotó el tiempo sin detectar un mando nuevo. Pon el mando en modo de emparejamiento y pulsa Reintentar.";
            if(wasConnected)Status+=" Ya había un mando conectado; su presencia no confirma otro emparejamiento.";
        }
        catch(OperationCanceledException){}
        catch(Exception ex){if(!token.IsCancellationRequested){Stage=ControllerPairingStage.Error;Status=$"No se pudo buscar por Xbox Wireless: {ex.Message}";}}
    }

    private async Task WaitForControllerAsync(CancellationToken token)
    {
        if(gamepad.IsConnected&&gamepad.IsPhysicalDevice){Stage=ControllerPairingStage.Connected;Status="Mando conectado correctamente";return;}
        await delay(TimeSpan.FromSeconds(25),token);
        if(Stage==ControllerPairingStage.WaitingForConnection){Stage=ControllerPairingStage.Error;Status="Aún no se detecta la conexión del mando. Comprueba sus luces y pulsa Reintentar para volver a comprobar.";}
    }

    private void Gamepad_ConnectionChanged(object? sender,bool connected)
    {
        if(!IsOpen||Stage is not (ControllerPairingStage.WaitingForConnection or ControllerPairingStage.Searching)||wasConnected||!connected||!gamepad.IsPhysicalDevice)return;
        System.Windows.Application.Current.Dispatcher.BeginInvoke(()=>{if(IsOpen&&Stage is ControllerPairingStage.WaitingForConnection or ControllerPairingStage.Searching){Stage=ControllerPairingStage.Connected;Status="Mando conectado correctamente";operation?.Cancel();}});
    }

    public void Close(){operation?.Cancel();operation?.Dispose();operation=null;IsOpen=false;}
    public void Dispose(){Close();gamepad.ConnectionChanged-=Gamepad_ConnectionChanged;}
    private void Changed([CallerMemberName]string? name=null)=>PropertyChanged?.Invoke(this,new(name));
}
