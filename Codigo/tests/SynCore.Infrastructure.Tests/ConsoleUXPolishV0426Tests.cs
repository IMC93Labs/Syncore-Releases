using System.Windows;
using SynCore.App;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleUXPolishV0426Tests
{
    [Fact]
    public void NativePowerFlagsDistinguishChargingFullUnknownAndAbsent()
    {
        Assert.Equal(new SystemPowerStatus(SystemBatteryState.Discharging,55),WindowsSystemPowerStatusProvider.FromNative(0,0,55));
        Assert.Equal(new SystemPowerStatus(SystemBatteryState.Charging,55),WindowsSystemPowerStatusProvider.FromNative(1,1,55,new(true,true,true,true,false)));
        Assert.Equal(new SystemPowerStatus(SystemBatteryState.PluggedInNotCharging,100),WindowsSystemPowerStatusProvider.FromNative(1,1,100,new(true,true,true,false,false)));
        Assert.Equal(new SystemPowerStatus(SystemBatteryState.NoBattery,null){ExternalPowerConfirmed=true},WindowsSystemPowerStatusProvider.FromNative(1,128,255,new(true,true,false,false,false)));
        Assert.Equal(new SystemPowerStatus(SystemBatteryState.Unknown,null),WindowsSystemPowerStatusProvider.FromNative(255,255,255,new(true,false,true,false,false)));
    }

    [Fact]
    public void PowerPresentationTransitionsHotWithoutInventingBatteryData()
    {
        var discharging=ConsolePowerPresentation.From(new(SystemBatteryState.Discharging,55));var charging=ConsolePowerPresentation.From(new(SystemBatteryState.Charging,54));var plugged=ConsolePowerPresentation.From(new(SystemBatteryState.PluggedInNotCharging,100));var absent=ConsolePowerPresentation.From(new(SystemBatteryState.NoBattery,null));
        Assert.True(discharging.IsVisible);Assert.False(discharging.IsCharging);Assert.False(discharging.ShowPowerGlyph);Assert.True(charging.IsVisible);Assert.True(charging.IsCharging);Assert.True(charging.ShowPowerGlyph);Assert.True(plugged.IsVisible);Assert.False(plugged.IsCharging);Assert.True(plugged.ShowPowerGlyph);Assert.False(absent.IsVisible);Assert.False(absent.IsCharging);Assert.False(absent.ShowPowerGlyph);
    }

    [Fact]
    public void CursorFollowsTheLastRealInputAndAlwaysRestores()
    {
        var cursor=new ConsoleCursorVisibilityController();Assert.False(cursor.IsHidden);cursor.SetPointerPosition(new Point(20,20));cursor.RegisterKeyboardInput(true);Assert.False(cursor.IsHidden);cursor.RegisterKeyboardInput();Assert.True(cursor.IsHidden);Assert.False(cursor.RegisterPointerMove(new Point(20,20)));Assert.True(cursor.IsHidden);Assert.True(cursor.RegisterPointerMove(new Point(24,20)));Assert.False(cursor.IsHidden);cursor.RegisterControllerInput();Assert.True(cursor.IsHidden);cursor.RegisterPointerAction();Assert.False(cursor.IsHidden);cursor.RegisterControllerInput();cursor.Restore();Assert.False(cursor.IsHidden);
        var window=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App","ConsoleShellWindow.xaml"));var code=File.ReadAllText(Path.Combine(FindCodigo(),"src","SynCore.App","ConsoleShellWindow.xaml.cs"));foreach(var routedEvent in new[]{"PreviewMouseMove","PreviewMouseDown","PreviewMouseWheel","Deactivated","Closed"})Assert.Contains(routedEvent,window);Assert.Contains("Cursors.None",code);Assert.Contains("RestoreCursor()",code);
    }

    private static string FindCodigo(){var current=new DirectoryInfo(AppContext.BaseDirectory);while(current is not null){if(File.Exists(Path.Combine(current.FullName,"SynCore.sln")))return current.FullName;current=current.Parent;}throw new DirectoryNotFoundException();}
}
