using System.Windows.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Xml.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SynCore.App;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleControllerPairingTests
{
    private readonly Xunit.Abstractions.ITestOutputHelper output;
    public ConsoleControllerPairingTests(Xunit.Abstractions.ITestOutputHelper output)=>this.output=output;
    [Fact] public void ActualAssistantLayoutShowsOnlyApplicableControlsAtTvSizes()=>WpfTestHost.Run(() =>
    {
        var root=AppContext.BaseDirectory;while(!File.Exists(Path.Combine(root,"src","SynCore.App","ConsoleShellWindow.xaml")))root=Directory.GetParent(root)!.FullName;
        var document=XDocument.Load(Path.Combine(root,"src","SynCore.App","ConsoleShellWindow.xaml"));XNamespace x="http://schemas.microsoft.com/winfx/2006/xaml";
        var element=document.Descendants().Single(e=>(string?)e.Attribute(x+"Name")=="ControllerPairingOverlay");
        foreach(var attribute in element.Descendants().Attributes("Click").ToArray())attribute.Remove();
        element.SetAttributeValue(XNamespace.Xmlns+"x",x.NamespaceName);
        var overlay=(Grid)XamlReader.Parse(element.ToString());overlay.Visibility=Visibility.Visible;
        var platform=new FakePlatform();var gamepad=new SimulatedGamepadInputProvider{IsPhysicalDevice=true};using var session=new ControllerPairingSession(platform,gamepad);overlay.DataContext=session;
        var host=new Window{Content=overlay,Left=-10000,Top=-10000,ShowInTaskbar=false,ShowActivated=false};host.Show();
        var output=Path.Combine(root,"artifacts","console-pairing-polish-validation");Directory.CreateDirectory(output);
        void Check(string state,int expectedButtons)
        {
            foreach(var size in new[]{new Size(1280,720),new Size(1920,1080)})
            {
                host.Width=size.Width;host.Height=size.Height;Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.DataBind);host.UpdateLayout();
                var buttons=new[]{"PairingPairButton","PairingRetryButton","PairingCancelButton"}.Select(name=>(Button)overlay.FindName(name)).Where(b=>b.IsVisible).ToArray();Assert.Equal(expectedButtons,buttons.Length);
                foreach(var button in buttons){var position=button.TranslatePoint(new Point(),overlay);Assert.True(position.X>=0&&position.Y>=0);Assert.True(position.X+button.ActualWidth<=overlay.ActualWidth&&position.Y+button.ActualHeight<=overlay.ActualHeight);}
                var bitmap=new RenderTargetBitmap((int)host.ActualWidth,(int)host.ActualHeight,96,96,PixelFormats.Pbgra32);bitmap.Render(overlay);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(Path.Combine(output,$"{state}-{size.Width}.png"));encoder.Save(file);
            }
        }
        session.StartAsync(ControllerPairingMode.XboxAdapter).GetAwaiter().GetResult();Check("error",2);
        platform.AdapterPresent=true;platform.BlockXboxSearch=true;var search=session.RetryAsync();Check("searching",1);
        gamepad.SetConnected(true);Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.Background);Check("connected",1);
        Assert.Equal("SALIR",((Button)overlay.FindName("PairingCancelButton")).Content);Assert.Equal("Mando conectado correctamente",session.Status);host.Close();
    });
    [Fact] public void BluetoothOffRequestsEnableAndContinuesOnlyAfterConfirmation()=>WpfTestHost.Run(() =>
    {
        var platform=new FakePlatform{EnableAllowed=true};using var session=new ControllerPairingSession(platform,new SimulatedGamepadInputProvider());
        session.StartAsync(ControllerPairingMode.Bluetooth).GetAwaiter().GetResult();
        Assert.Equal(1,platform.EnableCalls);Assert.True(platform.BluetoothAvailable);Assert.Equal(ControllerPairingStage.SelectDevice,session.Stage);
        Assert.True(session.CanPair);Assert.Equal("CANCELAR",session.CloseLabel);
        session.Close();platform.BluetoothAvailable=false;platform.EnableAllowed=false;
        session.StartAsync(ControllerPairingMode.Bluetooth).GetAwaiter().GetResult();
        Assert.Equal(ControllerPairingStage.Error,session.Stage);Assert.True(session.CanRetry);Assert.False(session.IsSearching);Assert.False(session.CanPair);
        Assert.Contains("Windows impide",session.Status);
    });
    [Fact] public void WindowsPairingProbesCanReadCurrentBluetoothAndXboxAdapterState()=>WpfTestHost.Run(async() =>
    {
        var platform=new WindowsControllerPairingPlatform();
        var bluetooth=await platform.BluetoothAvailabilityAsync();Assert.False(string.IsNullOrWhiteSpace(bluetooth.Message));
        output.WriteLine($"Bluetooth inicial: disponible={bluetooth.Available}, apagado={bluetooth.IsOff}, {bluetooth.Message}");
        if(bluetooth.IsOff)
        {
            var enabled=await platform.EnableBluetoothAsync(CancellationToken.None);
            var actual=await platform.BluetoothAvailabilityAsync();
            Assert.Equal(enabled.Available,actual.Available);
            output.WriteLine($"Encendido solicitado: disponible={enabled.Available}; estado real={actual.Available}; {enabled.Message}");
        }
        _=await platform.XboxAdapterPresentAsync();
    });

    [Fact] public void BluetoothAvailabilitySearchPairingCancellationAndRetryHaveRealStates()=>WpfTestHost.Run(() =>
    {
        var platform=new FakePlatform{BluetoothAvailable=false};var gamepad=new SimulatedGamepadInputProvider{IsPhysicalDevice=true};using var session=new ControllerPairingSession(platform,gamepad);
        session.StartAsync(ControllerPairingMode.Bluetooth).GetAwaiter().GetResult();
        Assert.Equal(ControllerPairingStage.Error,session.Stage);Assert.Contains("Bluetooth",session.Status);
        platform.BluetoothAvailable=true;session.RetryAsync().GetAwaiter().GetResult();
        Assert.Equal(ControllerPairingStage.SelectDevice,session.Stage);Assert.Equal(2,session.Devices.Count);Assert.True(session.CanPair);
        session.SelectedDevice=session.Devices[1];var pairing=session.PairSelectedAsync();Assert.Equal(ControllerPairingStage.WaitingForConnection,session.Stage);
        gamepad.SetConnected(true);Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.Background);
        Assert.Equal(ControllerPairingStage.Connected,session.Stage);Assert.Equal("Mando conectado correctamente",session.Status);
        session.Close();Assert.False(session.IsOpen);
        platform.BlockSearch=true;var searching=session.StartAsync(ControllerPairingMode.Bluetooth);Assert.Equal(ControllerPairingStage.Searching,session.Stage);
        session.Close();Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.Background);Assert.False(session.IsOpen);Assert.True(searching.IsCompleted||searching.IsCanceled);
    });

    [Fact] public void XboxAdapterSearchesGipAndPairsOnlySelectedNewController()=>WpfTestHost.Run(() =>
    {
        var platform=new FakePlatform{AdapterPresent=false};var gamepad=new SimulatedGamepadInputProvider{IsPhysicalDevice=true};using var session=new ControllerPairingSession(platform,gamepad);
        session.StartAsync(ControllerPairingMode.XboxAdapter).GetAwaiter().GetResult();
        Assert.Equal(ControllerPairingStage.Error,session.Stage);Assert.Contains("No se ha detectado",session.Status);
        platform.AdapterPresent=true;session.RetryAsync().GetAwaiter().GetResult();Assert.Equal(ControllerPairingStage.SelectDevice,session.Stage);
        Assert.Equal(1,platform.XboxSearches);Assert.True(session.CanPair);
        var pairing=session.PairSelectedAsync();Assert.Equal("gip-one",platform.PairedXboxId);
        Assert.Equal(ControllerPairingStage.WaitingForConnection,session.Stage);
        gamepad.SetConnected(true);Dispatcher.CurrentDispatcher.Invoke(()=>{},DispatcherPriority.Background);
        Assert.Equal(ControllerPairingStage.Connected,session.Stage);Assert.Equal("SALIR",session.CloseLabel);Assert.False(session.CanRetry);Assert.False(session.CanPair);session.Close();
    });

    [Fact] public void XboxKnownControllerDoesNotMasqueradeAsNewPairing()=>WpfTestHost.Run(() =>
    {
        var platform=new FakePlatform{AdapterPresent=true,XboxDevices=[]};var gamepad=new SimulatedGamepadInputProvider{IsPhysicalDevice=true};gamepad.SetConnected(true);
        using var session=new ControllerPairingSession(platform,gamepad);
        session.StartAsync(ControllerPairingMode.XboxAdapter).GetAwaiter().GetResult();
        Assert.Equal(ControllerPairingStage.Error,session.Stage);Assert.False(session.CanPair);
        Assert.Contains("Ya había un mando conectado",session.Status);
    });

    [Fact] public void PairingFailureAndConnectionTimeoutNeverClaimConnected()=>WpfTestHost.Run(() =>
    {
        var platform=new FakePlatform{BluetoothAvailable=true,PairSuccess=false};var gamepad=new SimulatedGamepadInputProvider{IsPhysicalDevice=true};
        using var session=new ControllerPairingSession(platform,gamepad,(_,_)=>Task.CompletedTask);
        session.StartAsync(ControllerPairingMode.Bluetooth).GetAwaiter().GetResult();
        session.PairSelectedAsync().GetAwaiter().GetResult();Assert.Equal(ControllerPairingStage.Error,session.Stage);Assert.Contains("rechazó",session.Status);
        platform.PairSuccess=true;session.RetryAsync().GetAwaiter().GetResult();session.PairSelectedAsync().GetAwaiter().GetResult();
        Assert.Equal(ControllerPairingStage.Error,session.Stage);Assert.Contains("Aún no se detecta",session.Status);
        session.Close();
    });

    [Fact] public async Task AutoExitIsSuspendedOnlyWhilePairingAssistantIsOpen()
    {
        var open=true;var exits=0;using var coordinator=new ControllerAutoModeCoordinator(()=>true,()=>open,()=>{},()=>{exits++;open=false;});
        coordinator.HandleConnectionChanged(true);coordinator.SetPairingActive(true);coordinator.HandleConnectionChanged(false);
        await Task.Delay(ControllerAutoModeCoordinator.DisconnectDebounce+TimeSpan.FromMilliseconds(70));Assert.Equal(0,exits);
        coordinator.SetPairingActive(false);await Task.Delay(ControllerAutoModeCoordinator.DisconnectDebounce+TimeSpan.FromMilliseconds(70));Assert.Equal(1,exits);
    }

    private sealed class FakePlatform:IControllerPairingPlatform
    {
        public bool BluetoothAvailable,AdapterPresent,BlockSearch,BlockXboxSearch,EnableAllowed,PairSuccess=true; public int EnableCalls;
        public int XboxSearches;public string? PairedXboxId;public IReadOnlyList<PairableController> XboxDevices=[new("gip-one","Nuevo mando Xbox","Xbox Wireless")];
        public Task<(bool Available,string Message,bool IsOff)> BluetoothAvailabilityAsync()=>Task.FromResult((BluetoothAvailable,BluetoothAvailable?"Disponible":"Bluetooth apagado",!BluetoothAvailable));
        public Task<(bool Available,string Message,bool IsOff)> EnableBluetoothAsync(CancellationToken cancellationToken){EnableCalls++;if(EnableAllowed)BluetoothAvailable=true;return Task.FromResult((BluetoothAvailable,BluetoothAvailable?"Disponible":"Windows impide encender Bluetooth.",!BluetoothAvailable));}
        public async Task<IReadOnlyList<PairableController>> SearchBluetoothAsync(CancellationToken cancellationToken)
        {
            if(BlockSearch)await Task.Delay(Timeout.Infinite,cancellationToken);
            return[new("one","Mando uno","Bluetooth"),new("two","Mando dos","Bluetooth LE")];
        }
        public Task<PairingOutcome> PairBluetoothAsync(string id,CancellationToken cancellationToken)=>Task.FromResult(new PairingOutcome(PairSuccess,PairSuccess?$"Emparejado {id}":"El mando rechazó la conexión."));
        public Task<bool> XboxAdapterPresentAsync()=>Task.FromResult(AdapterPresent);
        public async Task<IReadOnlyList<PairableController>> SearchXboxWirelessAsync(CancellationToken cancellationToken){XboxSearches++;if(BlockXboxSearch)await Task.Delay(Timeout.Infinite,cancellationToken);return XboxDevices;}
        public Task<PairingOutcome> PairXboxWirelessAsync(string id,CancellationToken cancellationToken){PairedXboxId=id;return Task.FromResult(new PairingOutcome(true,"Emparejado por Xbox Wireless."));}
    }
}
