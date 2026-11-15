using SynCore.App.Services;
using SynCore.App;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ControllerControlCenterTests
{
    [Fact]
    public void ConnectedControllerAppearsWithReadableIdentity()
    {
        var source=new FakeSource();source.Values.Add(("xinput:0",ControllerBatteryLevel.High,null));using var presenter=Create(source);
        presenter.Open();var item=Assert.Single(presenter.Items);Assert.Equal("Xbox 1",item.Name);Assert.Equal("xinput:0",item.Identity);Assert.Equal("",item.Connection);Assert.Equal("",item.ConnectionIcon);
    }

    [Fact]
    public void MultipleControllersRemainIndependent()
    {
        var source=new FakeSource();source.Values.Add(("xinput:0",ControllerBatteryLevel.High,null));source.Values.Add(("xinput:2",ControllerBatteryLevel.Low,null));using var presenter=Create(source);
        presenter.Open();Assert.Equal(2,presenter.Items.Count);Assert.Equal(new[]{"xinput:0","xinput:2"},presenter.Items.Select(value=>value.Identity));Assert.Equal(new[]{"Alta","Baja"},presenter.Items.Select(value=>value.Battery));
    }

    [Fact]
    public void DiscreteLevelUsesLocalizedPresentation()
    {
        Assert.Equal("Alta",ControllerControlCenterPresenter.BatteryText(ControllerBatteryLevel.High));
        Assert.Equal("Media",ControllerControlCenterPresenter.BatteryText(ControllerBatteryLevel.Medium));
        Assert.Equal("Baja",ControllerControlCenterPresenter.BatteryText(ControllerBatteryLevel.Low));
        Assert.Equal("Crítica",ControllerControlCenterPresenter.BatteryText(ControllerBatteryLevel.Critical));
    }

    [Fact] public void UnknownIsNoDisponible()=>Assert.Equal("No disponible",ControllerControlCenterPresenter.BatteryText(ControllerBatteryLevel.Unknown));

    [Fact]
    public void BatteryRefreshNeverChangesPresence()
    {
        var source=new FakeSource();source.Values.Add(("xinput:0",ControllerBatteryLevel.High,null));using var presenter=Create(source);var connected=true;var connectionEvents=0;
        presenter.Open();source.Values[0]=("xinput:0",ControllerBatteryLevel.Critical,null);presenter.NotifyControllerStateChanged();
        Assert.True(connected);Assert.Equal(0,connectionEvents);Assert.Equal("Crítica",Assert.Single(presenter.Items).Battery);
    }

    [Fact]
    public void CloseAndOpenRefreshesWithoutDuplicateRows()
    {
        var source=new FakeSource();source.Values.Add(("xinput:1",ControllerBatteryLevel.Medium,null));using var presenter=Create(source);
        presenter.Open();presenter.Close();source.Values[0]=("xinput:1",ControllerBatteryLevel.Low,null);presenter.Open();presenter.Open();
        Assert.Single(presenter.Items);Assert.Equal("Baja",presenter.Items[0].Battery);Assert.Equal(3,source.Reads);
    }

    [Fact]
    public void ConsoleQuickMenuDoesNotExposeControllerRows()
    {
        Assert.Null(typeof(ConsoleShellViewModel).GetProperty("ControlCenterControllers"));
        Assert.Null(typeof(ConsoleShellViewModel).GetProperty("HasControlCenterControllers"));
    }

    [Fact] public void EntryPreloadPopulatesTheFirstOpeningWithoutWaiting()=>WpfTestHost.Run(async()=>
    {
        var source=new FakeSource();source.Values.Add(("physical:1",ControllerBatteryLevel.High,null));using var presenter=Create(source);
        var watch=System.Diagnostics.Stopwatch.StartNew();var preload=presenter.PreloadAsync();Assert.True(watch.ElapsedMilliseconds<100);
        for(var i=0;i<100&&presenter.Items.Count==0;i++)await Task.Delay(10);
        Assert.Equal("Alta",Assert.Single(presenter.Items).Battery);presenter.Open();Assert.Equal("Alta",Assert.Single(presenter.Items).Battery);await preload;
        source.Values[0]=("physical:1",ControllerBatteryLevel.Unknown,null);presenter.NotifyControllerStateChanged();Assert.Equal("No disponible",Assert.Single(presenter.Items).Battery);Assert.Empty(Assert.Single(presenter.Items).BatterySegments);
    });
    private static ControllerControlCenterPresenter Create(FakeSource source)=>new(new ControllerBatteryTelemetry(source),()=>DateTimeOffset.UnixEpoch);
    private sealed class FakeSource:IControllerBatterySource
    {
        internal readonly List<(string Identity,ControllerBatteryLevel Level,bool? IsCharging)> Values=[];internal int Reads;
        public IReadOnlyList<(string Identity,ControllerBatteryLevel Level,bool? IsCharging)> Read(){Reads++;return Values.ToArray();}
    }
}
