using System.IO;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SynCore.FakeGame;

internal static class Program
{
    public const int ExitOk=0,ExitArguments=2,ExitUnsafePath=3,ExitCrash=70;

    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            var options=Options.Parse(args);
            if(options.Helper)return RunHelper(options);
            options.ValidateRoot();Directory.CreateDirectory(options.SaveRoot);Directory.CreateDirectory(options.LogRoot);SaveActions.EnsureInitial(options.SaveRoot);
            if(options.Headless)return RunHeadless(options);
            var app=new Application{ShutdownMode=ShutdownMode.OnMainWindowClose};return app.Run(new GameWindow(options));
        }
        catch(UnauthorizedAccessException ex){WriteEmergency(ex);return ExitUnsafePath;}
        catch(Exception ex){WriteEmergency(ex);return ExitArguments;}
    }

    private static int RunHeadless(Options value)
    {
        value.Log("HEADLESS_START");
        if(value.SpawnHelper)SaveActions.SpawnHelper(value);
        switch(value.Action.ToLowerInvariant())
        {
            case "save": SaveActions.SaveProgress(value);break;
            case "config": SaveActions.SaveConfiguration(value);break;
            case "slow": SaveActions.SlowWriteAsync(value).GetAwaiter().GetResult();break;
            case "lock": SaveActions.LockAsync(value).GetAwaiter().GetResult();break;
            case "slot": SaveActions.CreateSlot(value);break;
            case "delete": SaveActions.DeleteSlot(value);break;
            case "large": SaveActions.Large(value);break;
            case "autosave":
                var until=DateTime.UtcNow.AddSeconds(Math.Max(1,value.ExitAfterSeconds));while(DateTime.UtcNow<until){SaveActions.SaveProgress(value);Thread.Sleep(TimeSpan.FromSeconds(Math.Max(1,value.AutoSaveSeconds)));}break;
            case "crash": value.Log("CRASH");Environment.Exit(ExitCrash);break;
            case "none": break;
            default: throw new ArgumentException("Acción de prueba no reconocida.");
        }
        if(value.CrashAfterSeconds>0){Thread.Sleep(TimeSpan.FromSeconds(value.CrashAfterSeconds));value.Log("CRASH_TIMER");Environment.Exit(ExitCrash);}
        if(value.ExitAfterSeconds>0&&value.Action!="autosave")Thread.Sleep(TimeSpan.FromSeconds(value.ExitAfterSeconds));
        value.Log("HEADLESS_END");return ExitOk;
    }

    private static int RunHelper(Options value)
    {
        Thread.Sleep(TimeSpan.FromSeconds(Math.Max(1,value.HelperSeconds)));if(value.WriteAfterMainExit){value.ValidateRoot();Directory.CreateDirectory(value.SaveRoot);SaveActions.DurableAppend(Path.Combine(value.SaveRoot,"partida-prueba.sav"),$"helper={DateTimeOffset.UtcNow:O}");}return ExitOk;
    }

    private static void WriteEmergency(Exception ex){try{File.AppendAllText(Path.Combine(Path.GetTempPath(),"SynCore.FakeGame.error.log"),ex+Environment.NewLine,Encoding.UTF8);}catch{}}
}

internal sealed class GameWindow:Window
{
    private readonly Options options;private readonly TextBlock content;private readonly TextBlock advance;private readonly TextBlock autoState;private readonly TextBlock helperState;private readonly TextBlock status;private readonly DispatcherTimer autoSave=new();private int progress;
    public GameWindow(Options options)
    {
        this.options=options;Title="Game Sync Hub FakeGame";Width=760;Height=620;MinWidth=640;MinHeight=520;WindowStartupLocation=WindowStartupLocation.CenterScreen;Background=new SolidColorBrush(Color.FromRgb(18,24,34));Foreground=Brushes.White;
        var root=new StackPanel{Margin=new Thickness(24)};root.Children.Add(new TextBlock{Text="Game Sync Hub FakeGame",FontSize=28,FontWeight=FontWeights.Bold,Foreground=new SolidColorBrush(Color.FromRgb(48,210,220))});
        root.Children.Add(Label("Ruta del save",options.SaveRoot));root.Children.Add(Label("Identificador de sesión",options.SessionId));root.Children.Add(Label("Hora de apertura",DateTimeOffset.Now.ToString("G")));content=Label("Contenido actual","");advance=Label("Número de avance","0");autoState=Label("Autoguardado","Desactivado");helperState=Label("Proceso auxiliar","Inactivo");status=Label("Estado","Listo");foreach(var item in new[]{content,advance,autoState,helperState,status})root.Children.Add(item);
        var buttons=new WrapPanel{Margin=new Thickness(0,18,0,0)};Add(buttons,"Guardar avance",(_,_)=>Run(SaveProgress));Add(buttons,"Guardar configuración",(_,_)=>Run(()=>SaveActions.SaveConfiguration(options)));Add(buttons,"Autoguardado",(_,_)=>ToggleAutoSave());Add(buttons,"Cerrar normalmente",(_,_)=>Close());Add(buttons,"Cerrar sin guardar",(_,_)=>{autoSave.Stop();Close();});Add(buttons,"Simular crash",(_,_)=>{options.Log("CRASH_BUTTON");Environment.Exit(Program.ExitCrash);});Add(buttons,"Proceso auxiliar",(_,_)=>Run(SpawnHelper));Add(buttons,"Escritura lenta",async(_,_)=>await RunAsync(()=>SaveActions.SlowWriteAsync(options)));Add(buttons,"Bloquear archivo",async(_,_)=>await RunAsync(()=>SaveActions.LockAsync(options)));Add(buttons,"Crear slot",(_,_)=>Run(()=>SaveActions.CreateSlot(options)));Add(buttons,"Eliminar slot",(_,_)=>Run(()=>SaveActions.DeleteSlot(options)));Add(buttons,"Guardar archivo grande",(_,_)=>Run(()=>SaveActions.Large(options)));root.Children.Add(buttons);Content=new ScrollViewer{Content=root,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        autoSave.Interval=TimeSpan.FromSeconds(Math.Max(1,options.AutoSaveSeconds));autoSave.Tick+=(_,_)=>Run(SaveProgress);Loaded+=(_,_)=>{options.Log("WINDOW_OPEN");Refresh();if(options.SpawnHelper)SpawnHelper();if(options.AutoSaveSecondsExplicit)ToggleAutoSave();if(options.CrashAfterSeconds>0)ScheduleExit(options.CrashAfterSeconds,true);if(options.ExitAfterSeconds>0)ScheduleExit(options.ExitAfterSeconds,false);};Closed+=(_,_)=>{autoSave.Stop();options.Log("WINDOW_CLOSE_NORMAL");};
    }
    private static TextBlock Label(string name,string value)=>new(){Text=$"{name}: {value}",Margin=new Thickness(0,8,0,0),FontSize=14,TextWrapping=TextWrapping.Wrap};
    private static void Add(Panel panel,string text,RoutedEventHandler action){var button=new Button{Content=text,Margin=new Thickness(0,0,10,10),Padding=new Thickness(12,7,12,7)};button.Click+=action;panel.Children.Add(button);}
    private void SaveProgress(){SaveActions.SaveProgress(options);progress++;Refresh();}
    private void ToggleAutoSave(){if(autoSave.IsEnabled){autoSave.Stop();autoState.Text="Autoguardado: Desactivado";}else{autoSave.Start();autoState.Text=$"Autoguardado: Cada {Math.Max(1,options.AutoSaveSeconds)} s";}}
    private void SpawnHelper(){SaveActions.SpawnHelper(options);helperState.Text=$"Proceso auxiliar: Activo durante {options.HelperSeconds} s";}
    private void Run(Action action){try{action();status.Text="Estado: Operación completada";Refresh();}catch(Exception ex){status.Text="Estado: Error controlado: "+ex.Message;options.Log("ERROR "+ex.Message);}}
    private async Task RunAsync(Func<Task> action){try{status.Text="Estado: Operación en curso";await action();status.Text="Estado: Operación completada";Refresh();}catch(Exception ex){status.Text="Estado: Error controlado: "+ex.Message;options.Log("ERROR "+ex.Message);}}
    private void Refresh(){var save=Path.Combine(options.SaveRoot,"partida-prueba.sav");content.Text="Contenido actual: "+(File.Exists(save)?File.ReadAllText(save,Encoding.UTF8):"(vacío)");advance.Text=$"Número de avance: {progress}";}
    private void ScheduleExit(int seconds,bool crash){var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(seconds)};timer.Tick+=(_,_)=>{timer.Stop();if(crash)Environment.Exit(Program.ExitCrash);else Close();};timer.Start();}
}

internal static class SaveActions
{
    public static void EnsureInitial(string root){var save=Path.Combine(root,"partida-prueba.sav");var config=Path.Combine(root,"configuracion.ini");if(!File.Exists(save))DurableWrite(save,"avance=0\n");if(!File.Exists(config))DurableWrite(config,"calidad=alta\n");}
    public static void SaveProgress(Options value)=>DurableAppend(Path.Combine(value.SaveRoot,"partida-prueba.sav"),$"avance={DateTimeOffset.UtcNow:O}|session={value.SessionId}");
    public static void SaveConfiguration(Options value)=>DurableAppend(Path.Combine(value.SaveRoot,"configuracion.ini"),$"actualizada={DateTimeOffset.UtcNow:O}");
    public static async Task SlowWriteAsync(Options value){var path=Path.Combine(value.SaveRoot,"escritura-lenta.sav");await using var stream=new FileStream(path,FileMode.Create,FileAccess.Write,FileShare.Read,4096,FileOptions.WriteThrough|FileOptions.Asynchronous);for(var index=0;index<8;index++){var data=Encoding.UTF8.GetBytes($"fragmento-{index}|{value.SessionId}\n");await stream.WriteAsync(data);await stream.FlushAsync();stream.Flush(true);await Task.Delay(value.DelayMilliseconds);}}
    public static async Task LockAsync(Options value){var path=Path.Combine(value.SaveRoot,"archivo-bloqueado.sav");DurableWrite(path,"bloqueado\n");await using var stream=new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None);await Task.Delay(Math.Max(250,value.LockMilliseconds));}
    public static void CreateSlot(Options value){var dir=Path.Combine(value.SaveRoot,"slots");Directory.CreateDirectory(dir);DurableWrite(Path.Combine(dir,$"slot-{DateTime.UtcNow:yyyyMMddHHmmssfff}.sav"),value.SessionId);}
    public static void DeleteSlot(Options value){var dir=Path.Combine(value.SaveRoot,"slots");var file=Directory.Exists(dir)?Directory.EnumerateFiles(dir,"*.sav").Order().FirstOrDefault():null;if(file is not null)File.Delete(file);}
    public static void Large(Options value){var path=Path.Combine(value.SaveRoot,"partida-grande.sav");var block=Encoding.UTF8.GetBytes(new string('G',64*1024));using var stream=new FileStream(path,FileMode.Create,FileAccess.Write,FileShare.None,block.Length,FileOptions.WriteThrough);long written=0;while(written<value.LargeBytes){var count=(int)Math.Min(block.Length,value.LargeBytes-written);stream.Write(block,0,count);written+=count;}stream.Flush(true);}
    public static void SpawnHelper(Options value){var info=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false};foreach(var item in new[]{"--helper","--save-root",value.SaveRoot,"--helper-seconds",value.HelperSeconds.ToString(),"--session-id",value.SessionId})info.ArgumentList.Add(item);if(value.WriteAfterMainExit)info.ArgumentList.Add("--write-after-main-exit");Process.Start(info);}
    public static void DurableAppend(string path,string text){Directory.CreateDirectory(Path.GetDirectoryName(path)!);using var stream=new FileStream(path,FileMode.Append,FileAccess.Write,FileShare.Read,4096,FileOptions.WriteThrough);var bytes=Encoding.UTF8.GetBytes(text+Environment.NewLine);stream.Write(bytes);stream.Flush(true);}
    public static void DurableWrite(string path,string text){Directory.CreateDirectory(Path.GetDirectoryName(path)!);using var stream=new FileStream(path,FileMode.Create,FileAccess.Write,FileShare.Read,4096,FileOptions.WriteThrough);var bytes=Encoding.UTF8.GetBytes(text);stream.Write(bytes);stream.Flush(true);}
}

internal sealed class Options
{
    private readonly Dictionary<string,string?> values;private readonly HashSet<string> flags;
    private Options(Dictionary<string,string?> values,HashSet<string> flags){this.values=values;this.flags=flags;}
    public string SaveRoot=>Path.GetFullPath(Get("--save-root")??throw new ArgumentException("Falta --save-root."));public string LogRoot=>Path.GetFullPath(Get("--log-root")??Path.Combine(SaveRoot,"Logs"));public string SessionId=>Get("--session-id")??Guid.NewGuid().ToString("N");public string Action=>Get("--test-action")??Get("--mode")??"none";public bool Headless=>Has("--headless-test");public bool Helper=>Has("--helper")||Has("--aux");public bool SpawnHelper=>Has("--spawn-helper");public bool WriteAfterMainExit=>Has("--write-after-main-exit");public int AutoSaveSeconds=>Number("--auto-save-seconds",5,1,3600);public bool AutoSaveSecondsExplicit=>values.ContainsKey("--auto-save-seconds");public int HelperSeconds=>Number("--helper-seconds",Number("--milliseconds",2000,250,600000)/1000,1,600);public int CrashAfterSeconds=>Number("--crash-after-seconds",0,0,86400);public int ExitAfterSeconds=>Number("--exit-after-seconds",0,0,86400);public int DelayMilliseconds=>Number("--delay-ms",150,1,60000);public int LockMilliseconds=>Number("--lock-ms",Number("--milliseconds",1500,250,600000),250,600000);public long LargeBytes=>Long("--large-bytes",16L*1024*1024,1,512L*1024*1024);
    public static Options Parse(string[] args){var values=new Dictionary<string,string?>(StringComparer.OrdinalIgnoreCase);var flags=new HashSet<string>(StringComparer.OrdinalIgnoreCase);for(var i=0;i<args.Length;i++){if(!args[i].StartsWith("--",StringComparison.Ordinal))throw new ArgumentException("Argumento no reconocido: "+args[i]);if(i+1<args.Length&&!args[i+1].StartsWith("--",StringComparison.Ordinal))values[args[i]]=args[++i];else flags.Add(args[i]);}return new(values,flags);}
    public void ValidateRoot(){var root=Path.TrimEndingDirectorySeparator(SaveRoot);var allowed=new[]{Path.GetFullPath(@"C:\GameSyncHub_Test\v0.3.15"),Path.GetFullPath(@"C:\GameSyncHub_Test\SavesDummy"),Path.GetFullPath(Path.GetTempPath())};if(!allowed.Any(parent=>root.Equals(Path.TrimEndingDirectorySeparator(parent),StringComparison.OrdinalIgnoreCase)||root.StartsWith(Path.TrimEndingDirectorySeparator(parent)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)))throw new UnauthorizedAccessException("FakeGame solo escribe en raíces de prueba autorizadas.");}
    public void Log(string text){Directory.CreateDirectory(LogRoot);File.AppendAllText(Path.Combine(LogRoot,"fakegame.log"),$"{DateTimeOffset.UtcNow:O}|{SessionId}|{text}{Environment.NewLine}",new UTF8Encoding(false));}
    private bool Has(string name)=>flags.Contains(name);private string? Get(string name)=>values.GetValueOrDefault(name);private int Number(string name,int fallback,int min,int max)=>int.TryParse(Get(name),out var value)?Math.Clamp(value,min,max):fallback;private long Long(string name,long fallback,long min,long max)=>long.TryParse(Get(name),out var value)?Math.Clamp(value,min,max):fallback;
}
