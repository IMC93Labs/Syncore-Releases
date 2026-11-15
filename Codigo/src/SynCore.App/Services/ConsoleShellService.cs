using SynCore.Core;

namespace SynCore.App.Services;

public enum ConsoleView { Library, Details, Copies, Search, QuickSettings, QuickMenu, Settings, Activity, Idle }

public sealed record ConsoleNotification(string Message,DateTimeOffset CreatedUtc,string Kind="Info",Guid? GameId=null);

public interface IConsoleShellService
{
    event EventHandler? PreferencesChanged;
    ConsoleView View { get; }
    Guid? SelectedGameId { get; }
    ConsolePreferences Preferences { get; }
    IReadOnlyList<ConsoleNotification> Notifications { get; }
    Task InitializeAsync(CancellationToken ct=default);
    Task EnterAsync(CancellationToken ct=default);
    Task SelectGameAsync(Guid gameId,CancellationToken ct=default);
    Task SavePreferencesAsync(CancellationToken ct=default);
    Task ResetPreferencesAsync(CancellationToken ct=default);
    void Open(ConsoleView view);
    void Back();
    void Notify(string message,string kind="Info",Guid? gameId=null);
}

public sealed class ConsoleShellService(ISettingsRepository settings,IConsolePreferencesService preferences) : IConsoleShellService
{
    private const string SelectedGameKey="console.selected-game-id";
    private readonly List<ConsoleNotification> notifications=[];
    private readonly SemaphoreSlim initializationGate=new(1,1);
    private ConsoleView previousView=ConsoleView.Library;
    private bool initialized;

    public ConsoleView View { get; private set; }=ConsoleView.Library;
    public Guid? SelectedGameId { get; private set; }
    public ConsolePreferences Preferences { get; private set; }=new();
    public IReadOnlyList<ConsoleNotification> Notifications=>notifications;
    public event EventHandler? PreferencesChanged;

    public async Task InitializeAsync(CancellationToken ct=default)
    {
        if(initialized)return;await initializationGate.WaitAsync(ct);try{if(initialized)return;Preferences=await preferences.LoadAsync(ct);initialized=true;PreferencesChanged?.Invoke(this,EventArgs.Empty);}finally{initializationGate.Release();}
    }

    public async Task EnterAsync(CancellationToken ct=default)
    {
        await InitializeAsync(ct);
        var persisted=await settings.GetAsync(SelectedGameKey,ct);
        SelectedGameId=Preferences.RememberLastGame&&Guid.TryParse(persisted,out var gameId)?gameId:null;
        // Entrar siempre en la biblioteca: recordar pantalla nunca debe abrir
        // detalles, diálogos o menús de una sesión anterior.
        View=ConsoleView.Library;
        notifications.Clear();
    }

    public async Task SelectGameAsync(Guid gameId,CancellationToken ct=default)
    {
        SelectedGameId=gameId;if(Preferences.RememberLastGame)await settings.SetAsync(SelectedGameKey,gameId.ToString("D"),ct);
    }

    public async Task SavePreferencesAsync(CancellationToken ct=default){await preferences.SaveAsync(Preferences,ct);PreferencesChanged?.Invoke(this,EventArgs.Empty);}
    public async Task ResetPreferencesAsync(CancellationToken ct=default){Preferences=await preferences.ResetAsync(ct);PreferencesChanged?.Invoke(this,EventArgs.Empty);}

    public void Open(ConsoleView view)
    {
        if(view!=ConsoleView.QuickMenu&&view!=ConsoleView.Idle)previousView=View;
        View=view;if(view is not ConsoleView.QuickMenu and not ConsoleView.Idle){Preferences.LastScreen=view.ToString();_ = SavePreferencesAsync();}
    }

    public void Back(){View=View is ConsoleView.QuickMenu or ConsoleView.Idle?previousView:ConsoleView.Library;}

    public void Notify(string message,string kind="Info",Guid? gameId=null)
    {
        if(string.IsNullOrWhiteSpace(message))return;
        notifications.Insert(0,new ConsoleNotification(message,DateTimeOffset.UtcNow,kind,gameId));
        if(notifications.Count>24)notifications.RemoveAt(notifications.Count-1);
    }
}
