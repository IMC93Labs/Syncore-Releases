using SynCore.App;
using SynCore.App.Services;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ControllerBatteryWarningTests
{
    [Fact] public void CriticalHasFourEmptySegmentsAndUnknownHasNoReading()
    {
        var source=new Source();using var presenter=new ControllerControlCenterPresenter(new(source));
        presenter.Open();var item=Assert.Single(presenter.Items);
        Assert.True(item.IsBatteryCritical);Assert.Equal(4,item.BatterySegments.Count);Assert.All(item.BatterySegments,filled=>Assert.False(filled));
        source.Level=ControllerBatteryLevel.Unknown;presenter.RefreshInventory();item=Assert.Single(presenter.Items);
        Assert.False(item.IsBatteryCritical);Assert.Empty(item.BatterySegments);
        source.Level=ControllerBatteryLevel.Low;presenter.RefreshInventory();item=Assert.Single(presenter.Items);
        Assert.False(item.IsBatteryCritical);Assert.Equal(2,item.BatterySegments.Count(filled=>filled));
    }

    [Fact] public void LowThenCriticalWarnOnceEachWithoutRepeatingOnReconnectOrVoltageRecovery()
    {
        var f=new Fixture();f.Read(67);f.Read(33);f.Read(33);f.Read(null,false);f.Read(33);
        Assert.Equal(new[]{"Batería baja · Xbox 1"},f.Messages);
        f.Read(0);f.Read(33);f.Read(0);Assert.Equal(2,f.Messages.Count);Assert.Equal("Batería crítica · Xbox 1",f.Visible);
        f.Time=3000;f.Notice.Tick();Assert.Null(f.Visible);f.Read(0);Assert.Equal(2,f.Messages.Count);
    }

    [Fact] public void IdleDoesNotConsumeTheWarningAndGameEntryReportsAnAlreadyLowBattery()
    {
        var f=new Fixture{Active=false};f.Read(0);Assert.Empty(f.Messages);
        f.Active=true;f.Read(0);Assert.Single(f.Messages);
        f.Active=false;f.Notice.Tick();Assert.Null(f.Visible);
    }

    [Fact] public void FullBatteryMustRemainStableForOneMinuteToRearm()
    {
        var f=new Fixture();f.Read(0);f.Read(100);f.Time=59000;f.Read(0);Assert.Single(f.Messages);
        f.Read(100);f.Time=119000;f.Read(100);f.Read(0);Assert.Equal(2,f.Messages.Count);
    }

    [Fact] public void MissingDisconnectedAndOtherControllersRemainIndependent()
    {
        var f=new Fixture();f.Read(null);f.Read(0,false);Assert.Empty(f.Messages);
        f.Read(0);f.Notice.BatteryChanged("xinput:1","Xbox 2",33,true);Assert.Equal("Batería baja · Xbox 2",f.Visible);
        f.Notice.BatteryChanged("xinput:1","Xbox 2",33,true);Assert.Equal(2,f.Messages.Count);
    }

    [Fact] public void PhysicalInventoryWarnsEvenWithoutAnInputBatteryAndSkipsChargingOrUnknownControllers()
    {
        var input=new SimulatedGamepadInputProvider();Assert.Null(input.BatteryPercent);
        var f=new Fixture();f.Notice.BatteryInventoryChanged([
            new("physical:xbox",ControllerBatteryLevel.Critical,false,DateTimeOffset.UtcNow,"Mando Xbox","Xbox Wireless"),
            new("physical:unknown",ControllerBatteryLevel.Unknown,null,DateTimeOffset.UtcNow),
            new("physical:charging",ControllerBatteryLevel.Low,true,DateTimeOffset.UtcNow)]);
        Assert.Equal(new[]{"Batería crítica · Xbox 1"},f.Messages);
        f.Notice.BatteryInventoryChanged([]);
        f.Notice.BatteryInventoryChanged([new("physical:xbox",ControllerBatteryLevel.Critical,false,DateTimeOffset.UtcNow,"Mando Xbox","Xbox Wireless")]);
        Assert.Single(f.Messages);
    }

    [Fact] public void ClosingABorrowingPresenterDoesNotDisposeTheSharedBatteryProvider()
    {
        var source=new Source();using var telemetry=new ControllerBatteryTelemetry(source);
        using(var presenter=new ControllerControlCenterPresenter(telemetry,ownsTelemetry:false))presenter.Open();
        Assert.False(source.Disposed);Assert.True(telemetry.Refresh());
        var f=new Fixture();f.Notice.BatteryInventoryChanged(telemetry.Current);Assert.Single(f.Messages);
        telemetry.Dispose();Assert.True(source.Disposed);
    }

    [Fact] public void BatteryNoticeUsesTheExistingPassiveClickThroughWindow()=>WpfTestHost.Run(()=>
    {
        using var window=new GameControllerNoticeWindow(new SimulatedGamepadInputProvider(),()=>false);
        Assert.False(window.ShowActivated);Assert.False(window.ShowInTaskbar);Assert.False(window.Focusable);Assert.False(window.IsHitTestVisible);
        return Task.CompletedTask;
    });

    [Fact] public void CriticalBatteryRendersFourRedOutlinesAndRestoresNormalAppearance()=>WpfTestHost.Run(async()=>
    {
        var view=new ControlCenterView();var stage=new Grid{Width=760,Height=840};stage.Children.Add(view);
        var host=new Window{Content=stage,Left=-32000,Top=-32000,Width=760,Height=840,ShowActivated=false,ShowInTaskbar=false};
        try
        {
        view.SetItems([new("Xbox 1","physical:test","Xbox Wireless","Crítica","▱▱▱▱")]);
        host.Show();await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
        stage.Measure(new Size(760,840));stage.Arrange(new Rect(0,0,760,840));stage.UpdateLayout();
        var cells=Descendants<Border>(view).Where(border=>border.Width==10&&border.Height==14).ToArray();
        Assert.Equal(4,cells.Length);Assert.All(cells,cell=>Assert.Equal(Color.FromRgb(255,100,100),Assert.IsType<SolidColorBrush>(cell.BorderBrush).Color));
        var battery=Assert.Single(Descendants<ItemsControl>(view),control=>control.Width==48);
        Assert.True(battery.HasAnimatedProperties);
        var folder=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../artifacts/controller-battery-warning-20261102/layout"));Directory.CreateDirectory(folder);
        var bitmap=new RenderTargetBitmap(760,840,96,96,PixelFormats.Pbgra32);bitmap.Render(stage);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using(var output=File.Create(Path.Combine(folder,"critical-battery.png")))encoder.Save(output);
        view.SetItems([new("Xbox 1","physical:test","Xbox Wireless","Alta","▰▰▰▰")]);
        stage.UpdateLayout();await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
        battery=Assert.Single(Descendants<ItemsControl>(view),control=>control.Width==48);
        Assert.False(battery.HasAnimatedProperties);Assert.Equal(1,battery.Opacity);
        }
        finally{host.Close();}
    });

    private static IEnumerable<T> Descendants<T>(DependencyObject parent)where T:DependencyObject
    {
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {
            var child=VisualTreeHelper.GetChild(parent,i);if(child is T match)yield return match;
            foreach(var descendant in Descendants<T>(child))yield return descendant;
        }
    }

    private sealed class Source:IControllerBatterySource,IDisposable
    {
        internal ControllerBatteryLevel Level=ControllerBatteryLevel.Critical;
        internal bool Disposed;
        public void Dispose()=>Disposed=true;
        public IReadOnlyList<(string Identity,ControllerBatteryLevel Level,bool? IsCharging)> Read()=>[("xinput:0",Level,null)];
    }
    private sealed class Fixture
    {
        internal bool Active=true;
        internal long Time;
        internal string? Visible;
        internal List<string> Messages=[];
        internal GameControllerNotice Notice;
        internal Fixture()=>Notice=new(true,()=>Active,message=>{Visible=message;if(message is not null)Messages.Add(message);},()=>Time);
        internal void Read(int? level,bool connected=true)=>Notice.BatteryChanged("xinput:0","Xbox 1",level,connected);
    }
}
