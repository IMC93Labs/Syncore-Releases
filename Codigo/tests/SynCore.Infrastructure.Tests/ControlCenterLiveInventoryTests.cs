using SynCore.App;
using SynCore.App.Services;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ControlCenterLiveInventoryTests
{
    [Fact]
    public void HardwareReconnectTraceWhenRequested()
    {
        if(Environment.GetEnvironmentVariable("SYNCORE_TRACE_RECONNECT")!="1")return;
        WpfTestHost.Run(async ()=>
        {
            var directory=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../artifacts/control-center-live-validation"));Directory.CreateDirectory(directory);
            var source=new WindowsConnectedControllerSource();using var presenter=new ControllerControlCenterPresenter(new(source));
            var view=new ControlCenterView();presenter.Changed+=(_,_)=>view.SetItems(presenter.Items);
            var window=new Window{Title="SYNCORE — prueba de reconexión",Content=view,Width=760,SizeToContent=SizeToContent.Height,ShowActivated=false};
            var trace=new List<string>();
            try
            {
                window.Show();presenter.Open();
                for(var i=0;i<120;i++)
                {
                    trace.Add($"{DateTimeOffset.UtcNow:O} | rows={view.ItemCount} | "+string.Join("; ",presenter.Items.Select(item=>$"{item.Identity}:{item.Connection}:{item.Battery}"))+" | slots="+string.Join(",",new XInputControllerBatterySource(new WindowsXInputControllerBatteryApi()).Read().Select(item=>item.Identity)));
                    await Task.Delay(250);
                }
            }
            finally{File.WriteAllLines(Path.Combine(directory,"hardware-reconnect-trace.txt"),trace);window.Close();}
        });
    }
    [Fact]
    public void RepeatedReconnectsReplaceSnapshotsWithoutLosingSecondController()
    {
        var source=new Source();var now=DateTimeOffset.UnixEpoch;
        using var presenter=new ControllerControlCenterPresenter(new(source),()=>now);presenter.Open();
        for(var i=0;i<12;i++)
        {
            source.Values=[("second",ControllerBatteryLevel.Unknown,null),($"reconnected:{i}",ControllerBatteryLevel.High,null)];source.Transport=i%2==0?"Bluetooth":"USB";
            now=now.AddSeconds(1);presenter.Tick();Assert.Equal(2,presenter.Items.Count);
            Assert.Contains(presenter.Items,item=>item.Identity=="second"&&item.Battery=="No disponible");
            Assert.Equal(source.Transport,presenter.Items.Single(item=>item.Identity!="second").Connection);
            source.Values=[("second",ControllerBatteryLevel.Unknown,null)];now=now.AddSeconds(1);presenter.Tick();Assert.Equal("second",Assert.Single(presenter.Items).Identity);
        }
    }
    [Theory]
    [InlineData("BTHLE\\DEV_123","Bluetooth")]
    [InlineData("USB\\VID_045E&PID_02E6\\123","Xbox Wireless")]
    [InlineData("USB\\VID_045E&PID_0B12\\123","USB")]
    [InlineData("ROOT\\UNKNOWN","")]
    public void TransportRequiresTheControllersOwnAncestry(string ancestor,string expected)=>Assert.Equal(expected,WindowsConnectedControllerSource.ConnectionFromAncestry(["HID\\controller",ancestor]));

    [Fact]
    public void OpenViewUpdatesThroughItsRealDispatcherTimer()=>WpfTestHost.Run(async ()=>
    {
        var source=new Source{Values=[("old-slot",ControllerBatteryLevel.High,null),("second",ControllerBatteryLevel.Unknown,null)],Transport="Bluetooth"};
        using var presenter=new ControllerControlCenterPresenter(new(source));var view=new ControlCenterView();
        presenter.Changed+=(_,_)=>view.SetItems(presenter.Items);
        var window=new Window{Content=view,Width=760,SizeToContent=SizeToContent.Height,ShowActivated=false};
        try
        {
            window.Show();presenter.Open();Assert.Equal(2,view.ItemCount);
            source.Values=[("new-slot",ControllerBatteryLevel.Low,null),("second",ControllerBatteryLevel.Unknown,null)];source.Transport="USB";
            await Task.Delay(1300);window.UpdateLayout();
            Assert.Equal(2,view.ItemCount);Assert.DoesNotContain(presenter.Items,item=>item.Identity=="old-slot");
            Assert.All(presenter.Items,item=>Assert.Equal("USB",item.Connection));
            source.Values=[];await Task.Delay(1300);Assert.Equal(0,view.ItemCount);
        }
        finally{window.Close();}
    });

    [Fact]
    public void LiveWindowsInventoryAndActualViewCanBeInspected()=>WpfTestHost.Run(async ()=>
    {
        var directory=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../artifacts/control-center-live-validation"));Directory.CreateDirectory(directory);
        using var source=new WindowsConnectedControllerSource();source.Read();await Task.Delay(2000);var states=source.Read();
        File.WriteAllText(Path.Combine(directory,"windows-inventory.txt"),$"Live Windows controllers: {states.Count}; XInput slots: {new XInputControllerBatterySource(new WindowsXInputControllerBatteryApi()).Read().Count}"+Environment.NewLine+string.Join(Environment.NewLine,states.Select(item=>$"{item.Identity} | {source.Describe(item.Identity)} | {item.Level}")));
        using var presenter=new ControllerControlCenterPresenter(new(source));presenter.Open();
        var view=new ControlCenterView();view.SetItems([new("Mando 1","hidden","Bluetooth","No disponible",""),new("Mando 2","hidden2","Xbox Wireless","Alta","▰▰▰▰")]);
        var window=new Window{Width=760,SizeToContent=SizeToContent.Height,Content=view,ShowActivated=false,WindowStyle=WindowStyle.None};
        try
        {
            window.Show();await Task.Delay(100);window.UpdateLayout();
            foreach(var scale in new[]{1d,1.5d,3d})
            {
                var image=new RenderTargetBitmap((int)(view.ActualWidth*scale),(int)(view.ActualHeight*scale),96*scale,96*scale,PixelFormats.Pbgra32);image.Render(view);
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));using var file=File.Create(Path.Combine(directory,$"control-center-{scale}.png"));encoder.Save(file);
            }
            Assert.Equal(2,view.ItemCount);
            var rows=(System.Windows.Controls.ItemsControl)view.FindName("ControllerRows");Assert.InRange(rows.ActualWidth,300,380);
            view.SetItems(presenter.Items);window.UpdateLayout();
            var liveImage=new RenderTargetBitmap((int)view.ActualWidth,(int)view.ActualHeight,96,96,PixelFormats.Pbgra32);liveImage.Render(view);
            var liveEncoder=new PngBitmapEncoder();liveEncoder.Frames.Add(BitmapFrame.Create(liveImage));using var liveFile=File.Create(Path.Combine(directory,"control-center-hardware.png"));liveEncoder.Save(liveFile);
        }
        finally{window.Close();}
    });
    private sealed class Source:IControllerBatterySource,IControllerConnectionMetadata
    {
        public (string Identity,ControllerBatteryLevel Level,bool? IsCharging)[] Values=[];
        public string Transport="";
        public IReadOnlyList<(string Identity,ControllerBatteryLevel Level,bool? IsCharging)> Read()=>Values;
        public (string Name,string Connection) Describe(string identity)=>("Mando",Transport);
    }
}
