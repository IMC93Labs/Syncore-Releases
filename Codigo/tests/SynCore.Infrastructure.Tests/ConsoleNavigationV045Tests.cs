using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleNavigationV045Tests
{
    [Fact]
    public void RequiredLibraryFocusMatrixIsExplicitAndKeepsSelectionSeparate()
    {
        var navigator=new ConsoleFocusNavigator();
        Assert.True(navigator.IsGameCardExpanded);
        Assert.True(navigator.Move(ConsoleAction.Up));
        Assert.Equal(FocusedConsoleElement.TopCloud,navigator.FocusedElement);
        Assert.False(navigator.IsGameCardExpanded);
        Assert.True(navigator.Move(ConsoleAction.Right));
        Assert.Equal(FocusedConsoleElement.TopControllers,navigator.FocusedElement);
        Assert.True(navigator.Move(ConsoleAction.Right));
        Assert.Equal(FocusedConsoleElement.TopSettings,navigator.FocusedElement);
        Assert.True(navigator.Move(ConsoleAction.Down));
        Assert.Equal(FocusedConsoleElement.GameCarousel,navigator.FocusedElement);
        Assert.True(navigator.Move(ConsoleAction.Down));
        Assert.Equal(FocusedConsoleElement.ActionPlay,navigator.FocusedElement);
        Assert.True(navigator.Move(ConsoleAction.Right));
        Assert.Equal(FocusedConsoleElement.ActionMore,navigator.FocusedElement);
        Assert.True(navigator.Move(ConsoleAction.Right));
        Assert.Equal(FocusedConsoleElement.ActionPlay,navigator.FocusedElement);
        Assert.True(navigator.Move(ConsoleAction.Left));
        Assert.Equal(FocusedConsoleElement.ActionMore,navigator.FocusedElement);
    }

    [Theory]
    [InlineData(FocusedConsoleElement.TopCloud,ConsoleActivation.OpenCloud)]
    [InlineData(FocusedConsoleElement.TopControllers,ConsoleActivation.OpenControlCenter)]
    [InlineData(FocusedConsoleElement.TopSettings,ConsoleActivation.OpenSettings)]
    [InlineData(FocusedConsoleElement.GameCarousel,ConsoleActivation.Play)]
    [InlineData(FocusedConsoleElement.ActionPlay,ConsoleActivation.Play)]
    [InlineData(FocusedConsoleElement.ActionMore,ConsoleActivation.OpenGameActions)]
    public void EnterActivatesExactlyTheFocusedElement(FocusedConsoleElement element,ConsoleActivation expected)
    {
        var navigator=new ConsoleFocusNavigator();navigator.Set(element);
        Assert.Equal(expected,navigator.Activate());
    }

    [Fact]
    public void OneRealFocusChangeRaisesOneAudioEventAndNoOpRaisesNone()
    {
        var navigator=new ConsoleFocusNavigator();var events=0;navigator.FocusChanged+=(_,_)=>events++;
        Assert.True(navigator.Move(ConsoleAction.Up));
        Assert.False(navigator.Move(ConsoleAction.Up));
        Assert.Equal(1,events);
    }

    [Fact]
    public void RepeatedActivationKeysAreRejectedButNavigationCanRepeat()
    {
        var input=new ConsoleInputService();
        Assert.True(input.ShouldProcess(ConsoleAction.Accept,false));
        Assert.False(input.ShouldProcess(ConsoleAction.Accept,true));
        Assert.False(input.ShouldProcess(ConsoleAction.Back,true));
        Assert.True(input.ShouldProcess(ConsoleAction.Right,true));
    }

    [Fact]
    public void BackAtLibraryIsSafeAfterClosingAnyOverlay()
    {
        Assert.Equal(ConsoleBackTarget.CloseOverlay,ConsoleBackPolicy.Resolve(ConsoleView.Library,true));
        Assert.Equal(ConsoleBackTarget.PreviousView,ConsoleBackPolicy.Resolve(ConsoleView.Settings,false));
        Assert.Equal(ConsoleBackTarget.None,ConsoleBackPolicy.Resolve(ConsoleView.Library,false));
    }

    [Fact]
    public void LegendStateChangesBetweenKeyboardAndConnectedController()
    {
        var tracker=new ConsoleInputDeviceTracker();
        Assert.True(tracker.IsKeyboard);Assert.False(tracker.IsController);
        Assert.True(tracker.UseController(true));Assert.True(tracker.IsController);
        Assert.True(tracker.UseKeyboard());Assert.True(tracker.IsKeyboard);
        Assert.False(tracker.UseController(false));Assert.True(tracker.IsKeyboard);
    }

    [Fact]
    public void BatteryProviderRepresentsAbsentAvailableAndChargingWithoutInventingValues()
    {
        var provider=new SimulatedSystemPowerStatusProvider(new(false,null,false));
        Assert.False(provider.Read().HasBattery);Assert.Null(provider.Read().Percent);
        provider.Value=new(true,67,true);
        Assert.True(provider.Read().HasBattery);Assert.Equal(67,provider.Read().Percent);Assert.True(provider.Read().IsCharging);
    }
}
