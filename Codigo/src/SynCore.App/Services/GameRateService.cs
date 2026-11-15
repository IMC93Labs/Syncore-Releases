using System.Diagnostics;
using System.IO;
using System.Text.Json;
using SynCore.Core;

namespace SynCore.App.Services;

internal sealed record GameRatePreference(int? Fps=null,int? Hz=null,GameDisplayMode? Display=null);


internal sealed class GameRateService
{
    internal static GameRateService Shared {get;private set;}=new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SynCore"));
    internal static void Configure(string root)=>Shared=new(root);
    private readonly WindowsGameRateBackend backend=new();
    private readonly SemaphoreSlim gate=new(1,1);
    private readonly string journal,preferences,ready;
    private readonly GameRateTransaction transaction;
    private GameRateSnapshot snapshot=new();
    private RateTarget? target;
    private Guid? gameId;
    private Process? watchdog;
    private bool reapplied;
    private GameDisplayMode? enumeratedDisplay;
    private DateTimeOffset enumerationTime;
    private int[] cachedModes=[];
    internal static string RecoveryPath(string? executable,string assemblyDirectory)=>Path.Combine(executable is null?assemblyDirectory:Path.GetDirectoryName(executable)!,"GameRateRecovery","SynCore.GameRateRecovery.exe");
    private static string RecoveryExecutable=>RecoveryPath(Environment.ProcessPath,AppContext.BaseDirectory);
    internal GameRateService(string root)
    {
        journal=Path.Combine(root,"Recovery","game-rates.json");preferences=Path.Combine(root,"Settings","game-rates.json");ready=journal+".ready";transaction=new(journal,backend);
    }
    internal GameRateSnapshot Capture(int? pid)=>target?.Pid==pid?snapshot:new();
    private Dictionary<Guid,GameRatePreference> ReadPreferences()=>File.Exists(preferences)?JsonSerializer.Deserialize<Dictionary<Guid,GameRatePreference>>(File.ReadAllText(preferences))??[]:[];
    private void Remember(Func<GameRatePreference,GameRatePreference> update)
    {
        if(gameId is not {} id)return;var values=ReadPreferences();values[id]=update(values.GetValueOrDefault(id)??new());Directory.CreateDirectory(Path.GetDirectoryName(preferences)!);File.WriteAllText(preferences+".tmp",JsonSerializer.Serialize(values));File.Move(preferences+".tmp",preferences,true);
    }
    private void EnsureWatchdog()
    {
        if(watchdog is {HasExited:false}&&File.Exists(ready)&&File.Exists(journal))return;
        if(watchdog is {HasExited:false}&&!watchdog.WaitForExit(1000))throw new InvalidOperationException("La recuperación anterior todavía está terminando.");
        var exe=RecoveryExecutable;
        if(!File.Exists(exe))throw new InvalidOperationException("Componente de recuperación de FPS/Hz no disponible.");
        Directory.CreateDirectory(Path.GetDirectoryName(journal)!);File.Delete(ready);
        var start=new ProcessStartInfo(exe){UseShellExecute=false,CreateNoWindow=true};start.ArgumentList.Add(journal);watchdog=Process.Start(start)??throw new InvalidOperationException("No se pudo iniciar la recuperación.");
        var wait=Stopwatch.StartNew();while(wait.Elapsed<TimeSpan.FromSeconds(4)&&!watchdog.HasExited&&!File.Exists(ready))Thread.Sleep(25);
        if(watchdog.HasExited||!File.Exists(ready))throw new InvalidOperationException("La recuperación no confirmó su inicio.");
    }
    private GameRateLease Seed()
    {
        if(target is null)throw new InvalidOperationException("No hay renderer confirmado.");using var owner=Process.GetCurrentProcess();return new(target,owner.Id,owner.StartTime.ToUniversalTime().Ticks);
    }
    internal async Task RefreshAsync(GameSession? session,bool force=false)
    {
        await gate.WaitAsync();try{await Task.Run(()=>
        {
            if(force||session is not {EndUtc:null,TrackedProcessId:{} pid,TrackedProcessStartUtc:{} started})
            {transaction.Restore();target=null;gameId=null;snapshot=new();reapplied=false;return;}
            var resolved=WindowsGameRateBackend.Resolve(pid,started);
            if(resolved!=target){transaction.Restore();target=resolved;gameId=session.GameId;reapplied=false;}
            if(target is null){snapshot=new(FpsStatus:"No se puede verificar la identidad del renderer",HzStatus:"No se puede verificar la identidad del renderer");return;}
            transaction.RecoverIfNeeded(DateTimeOffset.UtcNow);
            bool available=false;int fps=0;const string fpsStatus="No disponible · sin backend seguro validado para este juego";
            var display=backend.Display(target);var recoveryAvailable=File.Exists(RecoveryExecutable);
            if(display!=enumeratedDisplay||DateTimeOffset.UtcNow-enumerationTime>TimeSpan.FromSeconds(5)){cachedModes=display is null?[]:backend.Frequencies(display);enumeratedDisplay=display;enumerationTime=DateTimeOffset.UtcNow;}
            var modes=recoveryAvailable?cachedModes:[];var lease=transaction.Locked(transaction.Read);
            var remaining=lease?.ConfirmBefore is {} deadline?Math.Max(0,(int)Math.Ceiling((deadline-DateTimeOffset.UtcNow).TotalSeconds)):0;
            snapshot=new(available,fps,fpsStatus,modes,display?.Hz??0,display is null?"Monitor del juego no disponible":remaining>0?$"Revertir o confirmar · {remaining} s":$"{display.Hz} Hz · {display.Device}",remaining>0);
            if(!reapplied&&display is not null&&recoveryAvailable)
            {
                reapplied=true;var preference=ReadPreferences().GetValueOrDefault(session.GameId);
                if(available&&preference?.Fps is {} saved&&saved!=fps){EnsureWatchdog();transaction.ApplyFps(Seed(),saved);}
                if(preference?.Hz is {} savedHz&&savedHz!=display.Hz&&preference.Display is {} previous&&WindowsGameRateBackend.SameGeometry(previous,display)&&modes.Contains(savedHz)){EnsureWatchdog();transaction.ApplyHz(Seed(),savedHz);}
            }
        });}finally{gate.Release();}
    }
    internal async Task ApplyAsync(string key,int value)
    {
        await gate.WaitAsync();try{await Task.Run(()=>
        {
            if(target is null||!backend.Alive(target))throw new InvalidOperationException("El renderer ha terminado.");
            if(key=="fps-limit")
            {
                if(!snapshot.FpsAvailable||value is <0 or >1000)throw new InvalidOperationException("Limitador no disponible para este juego.");
                EnsureWatchdog();transaction.ApplyFps(Seed(),value);Remember(old=>old with{Fps=value});
            }
            else if(key=="frequency")
            {
                if(snapshot.Frequencies?.Contains(value)!=true)throw new InvalidOperationException("Frecuencia no disponible.");EnsureWatchdog();transaction.ApplyHz(Seed(),value);
            }
            else if(key=="frequency-revert")transaction.RevertHz();
            else if(key=="frequency-confirm")
            {
                transaction.ConfirmHz();var confirmed=transaction.Locked(transaction.Read)?.AppliedDisplay?.Hz;
                if(confirmed is {} hz){var mode=backend.Display(target);Remember(old=>old with{Hz=hz,Display=mode});}
            }
        });}finally{gate.Release();}
    }
}
