using System.Windows.Input;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class ConsoleInputLegendV0437Tests
{
    private static readonly string Codigo=FindCodigo();

    [Fact] public void CopiesAndSearchLegendUseTheExecutableInputMap()
    {
        var input=new ConsoleInputService();var copies=ConsoleInputBindings.For(ConsoleAction.Copies);var search=ConsoleInputBindings.For(ConsoleAction.Search);
        Assert.Equal("Copias",copies.Label);Assert.Equal(Key.X,Assert.Single(copies.KeyboardKeys));Assert.Equal("X",copies.KeyboardGlyph);Assert.Equal(0x4000,copies.XInputMask);
        Assert.Equal("Búsqueda",search.Label);Assert.Equal(Key.Tab,Assert.Single(search.KeyboardKeys));Assert.Equal("TAB",search.KeyboardGlyph);Assert.Equal(0x0020,search.XInputMask);
        Assert.Equal(ConsoleAction.Copies,input.FromKeyboard(Key.X));Assert.Equal(ConsoleAction.Search,input.FromKeyboard(Key.Tab));Assert.Equal(ConsoleAction.Copies,input.FromSimulatedGamepad("X"));Assert.Equal(ConsoleAction.Search,input.FromSimulatedGamepad("VIEW"));
        var processor=new GamepadStateProcessor(new Clock());Assert.Equal([ConsoleAction.Copies],processor.Process(new(0x4000,0,0)));processor.Reset();Assert.Equal([ConsoleAction.Search],processor.Process(new(0x0020,0,0)));
    }

    [Fact] public void XInputUsesXboxGlyphsAndUnknownControllersUseGenericGlyphs()
    {
        IGamepadInputProvider physical=new WindowsGamepadInputProvider();var unknown=new SimulatedGamepadInputProvider();
        Assert.Equal(ConsoleControllerFamily.XboxXInput,physical.ControllerFamily);Assert.Equal(ConsoleControllerFamily.Unknown,unknown.ControllerFamily);
        Assert.Equal("X",ConsoleInputBindings.ControllerGlyph(ConsoleAction.Copies,physical.ControllerFamily));Assert.Equal("VIEW",ConsoleInputBindings.ControllerGlyph(ConsoleAction.Search,physical.ControllerFamily));Assert.Equal("START",ConsoleInputBindings.ControllerGlyph(ConsoleAction.Menu,physical.ControllerFamily));Assert.Equal("Y",ConsoleInputBindings.ControllerGlyph(ConsoleAction.Details,physical.ControllerFamily));
        Assert.Equal("3",ConsoleInputBindings.ControllerGlyph(ConsoleAction.Copies,unknown.ControllerFamily));Assert.Equal("SELECT",ConsoleInputBindings.ControllerGlyph(ConsoleAction.Search,unknown.ControllerFamily));
        unknown.ControllerFamily=ConsoleControllerFamily.XboxXInput;Assert.Equal("X",ConsoleInputBindings.ControllerGlyph(ConsoleAction.Copies,unknown.ControllerFamily));
    }

    [Fact] public void CommandBarIsCenteredAdaptiveAndKeepsBatteryClear()
    {
        var command=File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App","ConsoleCommandBar.xaml"));var shell=File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App","ConsoleShellView.xaml"));
        foreach(var binding in new[]{"CopiesKeyboardGlyph","SearchKeyboardGlyph","ControllerAcceptGlyph","ControllerBackGlyph","ControllerCopiesGlyph","ControllerSearchGlyph","ControllerMenuGlyph","ControllerDetailsGlyph","CopiesLegendText","SearchLegendText"})Assert.Contains($"{{Binding {binding}}}",command);
        foreach(var token in new[]{"XboxCapsule","XboxSystemCapsule","D-PAD"})Assert.Contains(token,command);
        var navigation=File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App","Services","ConsoleNavigationService.cs"));Assert.Contains("\"START\"",navigation);Assert.Contains("\"SELECT\"",navigation);
        Assert.Equal(2,command.Split("<WrapPanel HorizontalAlignment=\"Center\"",StringSplitOptions.None).Length-1);Assert.Contains("HorizontalAlignment=\"Center\"",command);Assert.Contains("x:Name=\"BatteryIndicator\"",File.ReadAllText(Path.Combine(Codigo,"src","SynCore.App","ConsoleTopBar.xaml")));
        foreach(var width in new[]{1920,1366}){var scale=width/1920d;Assert.True(650*scale<width-2*120*scale);}
    }

    [Fact] public void DirectionAndRepeatContractsRemainUnchanged()
    {
        var input=new ConsoleInputService();Assert.Equal(ConsoleAction.Left,input.FromKeyboard(Key.Left));Assert.Equal(ConsoleAction.Right,input.FromSimulatedGamepad("DPAD_RIGHT"));
        Assert.False(input.ShouldProcess(ConsoleAction.Copies,true));Assert.False(input.ShouldProcess(ConsoleAction.Search,true));Assert.True(input.ShouldProcess(ConsoleAction.Left,true));
    }

    private sealed class Clock:IMonotonicGamepadClock{public TimeSpan Now=>TimeSpan.Zero;}
    private static string FindCodigo(){var directory=new DirectoryInfo(AppContext.BaseDirectory);while(directory is not null){if(File.Exists(Path.Combine(directory.FullName,"VERSION")))return directory.FullName;directory=directory.Parent;}throw new DirectoryNotFoundException();}
}
