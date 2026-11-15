using Microsoft.Win32;
using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed record BackgroundPreferences(bool StartWithWindows=false,bool StartMinimized=true,bool MinimizeToTray=true,bool ShowTrayNotice=true);
public sealed record AutoStartStatus(bool Registered,bool NeedsRepair,string Message,string? RegisteredCommand=null);

public interface IAutoStartManager
{
    Task<AutoStartStatus> GetStatusAsync(string executable,bool startMinimized,CancellationToken ct=default);
    Task<AutoStartStatus> EnableAsync(string executable,bool startMinimized,CancellationToken ct=default);
    Task<AutoStartStatus> DisableAsync(CancellationToken ct=default);
}

public sealed class WindowsUserAutoStartManager(AppPaths paths):IAutoStartManager
{
    private const string RunPath=@"Software\Microsoft\Windows\CurrentVersion\Run";
    public string EntryName=>paths.IsDemo?"GameSyncHubAgent.Demo":"GameSyncHubAgent";
    public Task<AutoStartStatus> GetStatusAsync(string executable,bool startMinimized,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();if(paths.IsIsolatedTestMode||!OperatingSystem.IsWindows())return Task.FromResult(new AutoStartStatus(false,false,"Inicio real deshabilitado en pruebas aisladas."));using var key=Registry.CurrentUser.OpenSubKey(RunPath,false);var current=key?.GetValue(EntryName) as string;if(string.IsNullOrWhiteSpace(current))return Task.FromResult(new AutoStartStatus(false,false,"Inicio con Windows desactivado."));var expected=BuildCommand(executable,startMinimized);var repair=!current.Equals(expected,StringComparison.Ordinal);return Task.FromResult(new AutoStartStatus(true,repair,repair?"El inicio con Windows necesita repararse.":"Inicio con Windows configurado.",current));
    }
    public Task<AutoStartStatus> EnableAsync(string executable,bool startMinimized,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();var full=Path.GetFullPath(executable);if(!File.Exists(full))throw new FileNotFoundException("No se puede registrar un EXE que no existe.",full);if(paths.IsIsolatedTestMode)return Task.FromResult(new AutoStartStatus(true,false,"Inicio simulado configurado.",BuildCommand(full,startMinimized)));if(!OperatingSystem.IsWindows())throw new PlatformNotSupportedException("El inicio automático solo está disponible en Windows.");using var key=Registry.CurrentUser.CreateSubKey(RunPath,true)??throw new InvalidOperationException("No se pudo abrir el inicio del usuario.");var command=BuildCommand(full,startMinimized);key.SetValue(EntryName,command,RegistryValueKind.String);return Task.FromResult(new AutoStartStatus(true,false,"Inicio con Windows configurado.",command));
    }
    public Task<AutoStartStatus> DisableAsync(CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();if(!paths.IsIsolatedTestMode&&OperatingSystem.IsWindows()){using var key=Registry.CurrentUser.CreateSubKey(RunPath,true);key?.DeleteValue(EntryName,false);}return Task.FromResult(new AutoStartStatus(false,false,"Inicio con Windows desactivado."));
    }
    public string BuildCommand(string executable,bool startMinimized){var mode=paths.IsDemo?" --demo":"";var visibility=startMinimized?" --start-minimized":" --start-visible";return $"\"{Path.GetFullPath(executable)}\" --agent{visibility}{mode}";}
}

public sealed class FakeAutoStartManager(AppPaths paths):IAutoStartManager
{
    private string? command;public IDictionary<string,string> OtherEntries{get;}=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);public string? CurrentCommand{get=>command;set=>command=value;}
    public Task<AutoStartStatus> GetStatusAsync(string executable,bool startMinimized,CancellationToken ct=default){ct.ThrowIfCancellationRequested();if(string.IsNullOrWhiteSpace(command))return Task.FromResult(new AutoStartStatus(false,false,"Inicio simulado desactivado."));var expected=BuildCommand(executable,startMinimized);var repair=!command.Equals(expected,StringComparison.Ordinal);return Task.FromResult(new AutoStartStatus(true,repair,repair?"El inicio con Windows necesita repararse.":"Inicio simulado configurado.",command));}
    public Task<AutoStartStatus> EnableAsync(string executable,bool startMinimized,CancellationToken ct=default){ct.ThrowIfCancellationRequested();var full=Path.GetFullPath(executable);if(!File.Exists(full))throw new FileNotFoundException("No se puede registrar un EXE que no existe.",full);command=BuildCommand(full,startMinimized);return Task.FromResult(new AutoStartStatus(true,false,"Inicio simulado configurado.",command));}
    public Task<AutoStartStatus> DisableAsync(CancellationToken ct=default){ct.ThrowIfCancellationRequested();command=null;return Task.FromResult(new AutoStartStatus(false,false,"Inicio simulado desactivado."));}
    private string BuildCommand(string executable,bool startMinimized){var mode=paths.IsDemo?" --demo":"";return $"\"{Path.GetFullPath(executable)}\" --agent {(startMinimized?"--start-minimized":"--start-visible")}{mode}";}
}

public sealed class BackgroundPreferencesService(ISettingsRepository settings,IAutoStartManager autoStart)
{
    private const string SchemaKey="background.schema";private readonly SemaphoreSlim gate=new(1,1);private string? executable;
    public BackgroundPreferences Current{get;private set;}=new();public AutoStartStatus AutoStartStatus{get;private set;}=new(false,false,"Inicio con Windows desactivado.");
    public async Task<BackgroundPreferences> InitializeAsync(string currentExecutable,CancellationToken ct=default)
    {
        executable=Path.GetFullPath(currentExecutable);await gate.WaitAsync(ct);try{var schema=await settings.GetAsync(SchemaKey,ct);if(schema is null){Current=new();await PersistAsync(Current,ct);await autoStart.DisableAsync(ct);await settings.SetAsync(SchemaKey,"1",ct);}else Current=await LoadAsync(ct);AutoStartStatus=await autoStart.GetStatusAsync(executable,Current.StartMinimized,ct);if(!Current.StartWithWindows&&AutoStartStatus.Registered)AutoStartStatus=await autoStart.DisableAsync(ct);else if(Current.StartWithWindows&&(!AutoStartStatus.Registered||AutoStartStatus.NeedsRepair))try{AutoStartStatus=await autoStart.EnableAsync(executable,Current.StartMinimized,ct);}catch(Exception ex){AutoStartStatus=new AutoStartStatus(AutoStartStatus.Registered,true,"No se pudo reparar automáticamente el inicio: "+ex.Message,AutoStartStatus.RegisteredCommand);}return Current;}finally{gate.Release();}
    }
    public async Task<BackgroundPreferences> SaveAsync(BackgroundPreferences value,CancellationToken ct=default)
    {
        if(executable is null)throw new InvalidOperationException("Las preferencias de segundo plano no están inicializadas.");await gate.WaitAsync(ct);try{AutoStartStatus=value.StartWithWindows?await autoStart.EnableAsync(executable,value.StartMinimized,ct):await autoStart.DisableAsync(ct);Current=value;await PersistAsync(value,ct);return value;}finally{gate.Release();}
    }
    public async Task<AutoStartStatus> RepairAsync(CancellationToken ct=default)
    {
        if(executable is null)throw new InvalidOperationException("Las preferencias de segundo plano no están inicializadas.");await gate.WaitAsync(ct);try{AutoStartStatus=Current.StartWithWindows?await autoStart.EnableAsync(executable,Current.StartMinimized,ct):await autoStart.DisableAsync(ct);return AutoStartStatus;}finally{gate.Release();}
    }
    public async Task MarkTrayNoticeShownAsync(CancellationToken ct=default){if(!Current.ShowTrayNotice)return;await SaveWithoutAutoStartAsync(Current with{ShowTrayNotice=false},ct);}
    private async Task SaveWithoutAutoStartAsync(BackgroundPreferences value,CancellationToken ct){await gate.WaitAsync(ct);try{Current=value;await PersistAsync(value,ct);}finally{gate.Release();}}
    private async Task<BackgroundPreferences> LoadAsync(CancellationToken ct)=>new(Parse(await settings.GetAsync("background.startWithWindows",ct),false),Parse(await settings.GetAsync("background.startMinimized",ct),true),Parse(await settings.GetAsync("background.minimizeToTray",ct),true),Parse(await settings.GetAsync("background.showTrayNotice",ct),true));
    private async Task PersistAsync(BackgroundPreferences value,CancellationToken ct){await settings.SetAsync("background.startWithWindows",value.StartWithWindows.ToString(),ct);await settings.SetAsync("background.startMinimized",value.StartMinimized.ToString(),ct);await settings.SetAsync("background.minimizeToTray",value.MinimizeToTray.ToString(),ct);await settings.SetAsync("background.showTrayNotice",value.ShowTrayNotice.ToString(),ct);}
    private static bool Parse(string? value,bool fallback)=>bool.TryParse(value,out var parsed)?parsed:fallback;
}
