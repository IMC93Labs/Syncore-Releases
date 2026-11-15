namespace SynCore.App.Services;

public enum ConsoleOverlayKind { ControlCenter,ModalDialog,Notification,Osd }
public enum ConsoleOverlayInteraction { Interactive,Passive }
public enum ConsoleFocusOwner { None,Console,InteractiveOverlay }
public sealed record ConsoleOverlayRegistration(string Id,ConsoleOverlayKind Kind,ConsoleOverlayInteraction Interaction);

public sealed class ConsoleOverlayOwnershipCoordinator
{
    private readonly object sync=new();private readonly Dictionary<string,ConsoleOverlayRegistration> active=new(StringComparer.Ordinal);private bool consoleActive;
    public bool IsConsoleActive{get{lock(sync)return consoleActive;}}
    public ConsoleFocusOwner FocusOwner{get{lock(sync)return !consoleActive?ConsoleFocusOwner.None:active.Values.Any(value=>value.Interaction==ConsoleOverlayInteraction.Interactive)?ConsoleFocusOwner.InteractiveOverlay:ConsoleFocusOwner.Console;}}
    public IReadOnlyCollection<ConsoleOverlayRegistration> Active{get{lock(sync)return active.Values.ToArray();}}
    public event EventHandler? ConsoleActiveChanged;
    public void EnterConsole(){lock(sync){if(consoleActive)return;consoleActive=true;}ConsoleActiveChanged?.Invoke(this,EventArgs.Empty);}
    public void ExitConsole(){bool changed;lock(sync){changed=consoleActive;consoleActive=false;active.Clear();}if(changed)ConsoleActiveChanged?.Invoke(this,EventArgs.Empty);}
    public bool TryOpen(ConsoleOverlayRegistration overlay)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(overlay.Id);lock(sync){if(!consoleActive)return false;if(active.ContainsKey(overlay.Id))return true;if(overlay.Interaction==ConsoleOverlayInteraction.Interactive&&active.Values.Any(value=>value.Interaction==ConsoleOverlayInteraction.Interactive))return false;active.Add(overlay.Id,overlay);return true;}
    }
    public bool Close(string id){lock(sync)return active.Remove(id);}
}
