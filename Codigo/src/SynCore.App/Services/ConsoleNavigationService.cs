namespace SynCore.App.Services;

public enum ConsoleAction { None, Left, Right, Up, Down, Accept, Back, Copies, Search, Details, Menu, NextPage, PreviousPage, Home, End, PerformanceOverlay }
public enum ConsoleControllerFamily { Unknown, XboxXInput, PlayStation, Nintendo, GenericHid }

public sealed record ConsoleInputBinding(ConsoleAction Action,string Label,System.Windows.Input.Key[] KeyboardKeys,string KeyboardGlyph,string[] SimulatedButtons,ushort XInputMask,string XboxGlyph,string GenericGlyph);

public static class ConsoleInputBindings
{
    private static readonly ConsoleInputBinding[] Commands=
    [
        new(ConsoleAction.Accept,"Seleccionar",[System.Windows.Input.Key.Enter,System.Windows.Input.Key.Space],"ENTER",["A"],0x1000,"A","1"),
        new(ConsoleAction.Back,"Volver",[System.Windows.Input.Key.Escape],"ESC",["B"],0x2000,"B","2"),
        new(ConsoleAction.Copies,"Copias",[System.Windows.Input.Key.X],"X",["X"],0x4000,"X","3"),
        new(ConsoleAction.Details,"Detalles",[System.Windows.Input.Key.Y],"Y",["Y"],0x8000,"Y","4"),
        new(ConsoleAction.Search,"Búsqueda",[System.Windows.Input.Key.Tab],"TAB",["VIEW","SELECT"],0x0020,"VIEW","SELECT"),
        new(ConsoleAction.Menu,"Menú",[System.Windows.Input.Key.M],"M",["MENU","START"],0x0010,"START","MENÚ"),
        new(ConsoleAction.NextPage,"Página siguiente",[System.Windows.Input.Key.PageDown],"PGDN",["RB"],0x0200,"RB","R1"),
        new(ConsoleAction.PreviousPage,"Página anterior",[System.Windows.Input.Key.PageUp],"PGUP",["LB"],0x0100,"LB","L1"),
        new(ConsoleAction.Home,"Inicio",[System.Windows.Input.Key.Home],"HOME",[],0,"HOME","INICIO"),
        new(ConsoleAction.End,"Fin",[System.Windows.Input.Key.End],"END",[],0,"END","FIN"),
        new(ConsoleAction.PerformanceOverlay,"Overlay de rendimiento",[],"",["PERFORMANCE_OVERLAY"],0,"MENU+VIEW","MENÚ+VISTA")
    ];

    public static IReadOnlyList<ConsoleInputBinding> CommandBindings=>Commands;
    public static ConsoleInputBinding For(ConsoleAction action)=>Commands.Single(value=>value.Action==action);
    public static ConsoleAction FromKeyboard(System.Windows.Input.Key key)=>Commands.FirstOrDefault(value=>value.KeyboardKeys.Contains(key))?.Action??ConsoleAction.None;
    public static ConsoleAction FromSimulatedButton(string button)=>Commands.FirstOrDefault(value=>value.SimulatedButtons.Contains(button,StringComparer.OrdinalIgnoreCase))?.Action??ConsoleAction.None;
    public static string ControllerGlyph(ConsoleAction action,ConsoleControllerFamily family)
    {
        var binding=For(action);return family switch
        {
            ConsoleControllerFamily.XboxXInput=>binding.XboxGlyph,
            ConsoleControllerFamily.PlayStation=>action switch{ConsoleAction.Accept=>"✕",ConsoleAction.Back=>"○",ConsoleAction.Copies=>"□",ConsoleAction.Details=>"△",ConsoleAction.Search=>"CREATE",ConsoleAction.Menu=>"OPTIONS",ConsoleAction.NextPage=>"R1",ConsoleAction.PreviousPage=>"L1",_=>binding.GenericGlyph},
            ConsoleControllerFamily.Nintendo=>action switch{ConsoleAction.Accept=>"A",ConsoleAction.Back=>"B",ConsoleAction.Copies=>"Y",ConsoleAction.Details=>"X",ConsoleAction.Search=>"−",ConsoleAction.Menu=>"+",ConsoleAction.NextPage=>"R",ConsoleAction.PreviousPage=>"L",_=>binding.GenericGlyph},
            _=>binding.GenericGlyph
        };
    }
    public static string ControllerName(ConsoleControllerFamily family)=>family switch{ConsoleControllerFamily.XboxXInput=>"Xbox / XInput",ConsoleControllerFamily.PlayStation=>"PlayStation",ConsoleControllerFamily.Nintendo=>"Nintendo",ConsoleControllerFamily.GenericHid=>"Mando genérico",_=>"Mando"};
}

public interface IConsoleNavigationService
{
    int Move(int current, int count, ConsoleAction action, int columns = 5);
}

public sealed class ConsoleNavigationService : IConsoleNavigationService
{
    public int Move(int current, int count, ConsoleAction action, int columns = 5)
    {
        if (count <= 0) return -1;
        current = Math.Clamp(current, 0, count - 1);
        return action switch
        {
            ConsoleAction.Left => (current - 1 + count) % count,
            ConsoleAction.Right => (current + 1) % count,
            ConsoleAction.Up => Math.Max(0, current - Math.Max(1, columns)),
            ConsoleAction.Down => Math.Min(count - 1, current + Math.Max(1, columns)),
            ConsoleAction.NextPage => Math.Min(count - 1, current + Math.Max(1, columns) * 2),
            ConsoleAction.PreviousPage => Math.Max(0, current - Math.Max(1, columns) * 2),
            ConsoleAction.Home => 0,
            ConsoleAction.End => count - 1,
            _ => current
        };
    }
}

public interface IConsoleInputService
{
    ConsoleAction FromKeyboard(System.Windows.Input.Key key);
    ConsoleAction FromSimulatedGamepad(string button);
    bool ShouldProcess(ConsoleAction action,bool isRepeat);
}

public sealed class ConsoleInputService : IConsoleInputService
{
    public bool ShouldProcess(ConsoleAction action,bool isRepeat)=>!isRepeat||action is not (ConsoleAction.Accept or ConsoleAction.Back or ConsoleAction.Copies or ConsoleAction.Search or ConsoleAction.Details or ConsoleAction.Menu);
    public ConsoleAction FromKeyboard(System.Windows.Input.Key key)
    {
        var command=ConsoleInputBindings.FromKeyboard(key);if(command!=ConsoleAction.None)return command;
        return key switch{System.Windows.Input.Key.Left=>ConsoleAction.Left,System.Windows.Input.Key.Right=>ConsoleAction.Right,System.Windows.Input.Key.Up=>ConsoleAction.Up,System.Windows.Input.Key.Down=>ConsoleAction.Down,_=>ConsoleAction.None};
    }
    public ConsoleAction FromSimulatedGamepad(string button)
    {
        var command=ConsoleInputBindings.FromSimulatedButton(button);if(command!=ConsoleAction.None)return command;
        return button.ToUpperInvariant() switch{"DPAD_LEFT" or "LEFT_STICK_LEFT"=>ConsoleAction.Left,"DPAD_RIGHT" or "LEFT_STICK_RIGHT"=>ConsoleAction.Right,"DPAD_UP" or "LEFT_STICK_UP"=>ConsoleAction.Up,"DPAD_DOWN" or "LEFT_STICK_DOWN"=>ConsoleAction.Down,_=>ConsoleAction.None};
    }
}
