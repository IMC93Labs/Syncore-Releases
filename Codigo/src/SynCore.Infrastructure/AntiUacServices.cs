using System.ComponentModel;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using System.Xml.Linq;
using SynCore.Core;

namespace SynCore.Infrastructure;

public sealed record AntiUacTaskDefinition(Guid GameId,string TaskName,string Command,string? Arguments,string WorkingDirectory,string RuleSignature)
{
    public string Description=>$"SYNCORE Anti-UAC | {GameId:D} | {RuleSignature}";
}
public sealed record AntiUacPreparation(bool UseRule,bool RequiresSetup,bool UseNormalUac=false,string? Error=null);

public interface IAntiUacTaskPlatform
{
    Task<bool> MatchesAsync(AntiUacTaskDefinition definition,CancellationToken ct=default);
    Task<OperationResult> CreateAsync(AntiUacTaskDefinition definition,CancellationToken ct=default);
    Task<ProcessSnapshot> RunAsync(AntiUacTaskDefinition definition,CancellationToken ct=default);
    Task<ProcessSnapshot> RunWithUacAsync(AntiUacTaskDefinition definition,CancellationToken ct=default);
    Task DeleteAsync(string taskName,CancellationToken ct=default);
}

public interface IAntiUacElevationDetector { bool RequiresElevation(string executable); }

public sealed class AntiUacService(ISettingsRepository settings,IGameInstallationRepository installations,IAntiUacTaskPlatform platform,IAntiUacElevationDetector elevation)
{
    private const string EnabledKey="launcher.antiUac.enabled";
    private readonly ConcurrentDictionary<Guid,byte> bypassOnce=[];
    public async Task<bool> IsEnabledAsync(CancellationToken ct=default)
    {
        var stored=await settings.GetAsync(EnabledKey,ct);return bool.TryParse(stored,out var value)?value:await InitializeAsync(ct);
    }
    public async Task<bool> InitializeAsync(CancellationToken ct=default)
    {
        var stored=await settings.GetAsync(EnabledKey,ct);if(bool.TryParse(stored,out var configured))return configured;
        var enabled=(await installations.GetAllAsync(ct)).Any(value=>value.IsInstalled);await settings.SetAsync(EnabledKey,enabled.ToString(),ct);return enabled;
    }
    public Task SetEnabledAsync(bool enabled,CancellationToken ct=default)=>settings.SetAsync(EnabledKey,enabled.ToString(),ct);

    public async Task<AntiUacPreparation> PrepareAsync(GameInstallation installation,GameLaunchPreparation launch,CancellationToken ct=default)
    {
        if(bypassOnce.TryRemove(installation.GameId,out _))return new(false,false,true);
        if(!await IsEnabledAsync(ct))return installation.ForceAntiUac?new(false,true):new(false,false);
        var definition=CreateDefinition(installation.GameId,launch);
        if(!RequiresRule(installation,launch))
        {
            if(!string.IsNullOrWhiteSpace(installation.AntiUacRuleSignature))await ClearRuleAsync(installation,ct);
            return new(false,false);
        }
        var selectedIsExecutable=Path.GetExtension(launch.SourcePath!).Equals(".exe",StringComparison.OrdinalIgnoreCase);
        if(!selectedIsExecutable&&!installation.ForceAntiUac)
        {
            if(!string.IsNullOrWhiteSpace(installation.AntiUacRuleSignature))await ClearRuleAsync(installation,ct);
            return new(false,false);
        }
        if(!string.IsNullOrWhiteSpace(installation.AntiUacRuleSignature))
        {
            if(installation.AntiUacRuleSignature==definition.RuleSignature&&installation.AntiUacTaskName==definition.TaskName&&await platform.MatchesAsync(definition,ct))return new(true,false);
            await ClearRuleAsync(installation,ct);
        }
        return RequiresRule(installation,launch)?new(false,true):new(false,false);
    }
    public void BypassOnce(Guid gameId)=>bypassOnce[gameId]=0;

    public bool RequiresRule(GameInstallation installation,GameLaunchPreparation launch)
    {
        if(!launch.Success)return false;
        var source=launch.SourcePath!;
        return installation.ForceAntiUac||Path.GetExtension(source).Equals(".exe",StringComparison.OrdinalIgnoreCase)&&elevation.RequiresElevation(source);
    }

    public async Task<OperationResult?> ConfigureRequiredAsync(GameInstallation installation,GameLaunchPreparation launch,CancellationToken ct=default)
    {
        if(!RequiresRule(installation,launch))
        {
            if(!string.IsNullOrWhiteSpace(installation.AntiUacRuleSignature))await ClearRuleAsync(installation,ct);
            return null;
        }
        var definition=CreateDefinition(installation.GameId,launch);
        if(installation.AntiUacRuleSignature==definition.RuleSignature&&installation.AntiUacTaskName==definition.TaskName&&await platform.MatchesAsync(definition,ct))return new(true,FeatureState.Real,"La regla Anti-UAC ya está preparada.");
        if(!await IsEnabledAsync(ct))await SetEnabledAsync(true,ct);
        return await ConfigureAsync(installation,launch,ct);
    }

    public async Task<OperationResult> ConfigureAsync(GameInstallation installation,GameLaunchPreparation launch,CancellationToken ct=default)
    {
        if(!await IsEnabledAsync(ct))await SetEnabledAsync(true,ct);
        var definition=CreateDefinition(installation.GameId,launch);if(installation.AntiUacRuleSignature==definition.RuleSignature&&installation.AntiUacTaskName==definition.TaskName&&await platform.MatchesAsync(definition,ct))return new(true,FeatureState.Real,"La regla Anti-UAC ya está preparada.");await ClearRuleAsync(installation,ct);var result=await platform.CreateAsync(definition,ct);if(!result.Success)return result;
        if(!await platform.MatchesAsync(definition,ct)){await platform.DeleteAsync(definition.TaskName,ct);return new(false,FeatureState.Real,"Windows creó una regla que no coincide con el launcher autorizado.");}
        installation.AntiUacTaskName=definition.TaskName;installation.AntiUacRuleSignature=definition.RuleSignature;installation.AntiUacConfiguredUtc=DateTimeOffset.UtcNow;await installations.UpsertAsync(installation,ct);return new(true,FeatureState.Real,"Anti-UAC configurado para este juego.");
    }

    public async Task<ProcessSnapshot> LaunchAsync(GameInstallation installation,GameLaunchPreparation launch,CancellationToken ct=default)
    {
        var definition=CreateDefinition(installation.GameId,launch);if(installation.AntiUacTaskName!=definition.TaskName||installation.AntiUacRuleSignature!=definition.RuleSignature||!await platform.MatchesAsync(definition,ct))throw new InvalidOperationException("La regla Anti-UAC ya no coincide con el launcher autorizado.");return await platform.RunAsync(definition,ct);
    }

    public Task<ProcessSnapshot> LaunchNormallyWithUacAsync(GameInstallation installation,GameLaunchPreparation launch,CancellationToken ct=default)=>platform.RunWithUacAsync(CreateDefinition(installation.GameId,launch),ct);

    public async Task RemoveAsync(Guid gameId,CancellationToken ct=default)
    {
        var installation=await installations.GetAllAsync(ct);foreach(var value in installation.Where(value=>value.GameId==gameId))await ClearRuleAsync(value,ct);await platform.DeleteAsync(TaskName(gameId),ct);await platform.DeleteAsync(LegacyTaskName(gameId),ct);
    }

    public async Task InvalidateIfChangedAsync(GameInstallation installation,GameLaunchPreparation launch,CancellationToken ct=default)
    {
        if(string.IsNullOrWhiteSpace(installation.AntiUacRuleSignature))return;var definition=CreateDefinition(installation.GameId,launch);if(installation.AntiUacRuleSignature!=definition.RuleSignature||installation.AntiUacTaskName!=definition.TaskName||!await platform.MatchesAsync(definition,ct))await ClearRuleAsync(installation,ct);
    }

    private async Task ClearRuleAsync(GameInstallation installation,CancellationToken ct)
    {
        if(!string.IsNullOrWhiteSpace(installation.AntiUacTaskName))await platform.DeleteAsync(installation.AntiUacTaskName,ct);installation.AntiUacTaskName=null;installation.AntiUacRuleSignature=null;installation.AntiUacConfiguredUtc=null;await installations.UpsertAsync(installation,ct);
    }
    internal static string TaskName(Guid gameId)=>$@"\GameSyncHub_AntiUAC_{gameId:N}";
    internal static string LegacyTaskName(Guid gameId)=>$@"\GameSyncHub\AntiUAC\{gameId:N}";
    internal static AntiUacTaskDefinition CreateDefinition(Guid gameId,GameLaunchPreparation launch)
    {
        if(!launch.Success||string.IsNullOrWhiteSpace(launch.SourcePath)||string.IsNullOrWhiteSpace(launch.ResolvedExecutable)||string.IsNullOrWhiteSpace(launch.WorkingDirectory))throw new InvalidOperationException("El launcher debe estar validado antes de configurar Anti-UAC.");
        var extension=Path.GetExtension(launch.SourcePath);string command;string? arguments;
        if(extension.Equals(".bat",StringComparison.OrdinalIgnoreCase)||extension.Equals(".cmd",StringComparison.OrdinalIgnoreCase))
        {
            if((launch.Arguments??"").IndexOfAny(['&','|','<','>','^','\r','\n','\0'])>=0)throw new InvalidDataException("Los argumentos del script no son seguros para una regla Anti-UAC.");command=Environment.GetEnvironmentVariable("ComSpec")??Path.Combine(Environment.SystemDirectory,"cmd.exe");arguments=$"/d /s /c \"\"{launch.SourcePath}\"{(string.IsNullOrWhiteSpace(launch.Arguments)?"":" "+launch.Arguments)}\"";
        }
        else if(extension.Equals(".lnk",StringComparison.OrdinalIgnoreCase))
        {
            command=launch.ResolvedExecutable;arguments=launch.Arguments;
        }
        else{command=launch.SourcePath;arguments=launch.Arguments;}
        return new(gameId,TaskName(gameId),Path.GetFullPath(command),arguments,Path.GetFullPath(launch.WorkingDirectory),launch.TrustSignature);
    }
}

public sealed class WindowsAntiUacElevationDetector:IAntiUacElevationDetector
{
    public bool RequiresElevation(string executable)
    {
        if(!OperatingSystem.IsWindows()||string.IsNullOrWhiteSpace(executable)||!File.Exists(executable))return false;var module=LoadLibraryEx(executable,IntPtr.Zero,0x00000002|0x00000020);if(module==IntPtr.Zero)return false;
        try
        {
            var resource=FindResource(module,(IntPtr)1,(IntPtr)24);if(resource==IntPtr.Zero)resource=FindResource(module,(IntPtr)2,(IntPtr)24);if(resource==IntPtr.Zero)return false;var loaded=LoadResource(module,resource);var pointer=LockResource(loaded);var size=SizeofResource(module,resource);if(pointer==IntPtr.Zero||size==0)return false;var bytes=new byte[size];Marshal.Copy(pointer,bytes,0,(int)size);var text=bytes.Length>1&&bytes[0]==0xff&&bytes[1]==0xfe?Encoding.Unicode.GetString(bytes):Encoding.UTF8.GetString(bytes);return text.Contains("requireAdministrator",StringComparison.OrdinalIgnoreCase)||text.Contains("highestAvailable",StringComparison.OrdinalIgnoreCase);
        }
        finally{FreeLibrary(module);}
    }
    [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)]private static extern IntPtr LoadLibraryEx(string file,IntPtr fileHandle,uint flags);
    [DllImport("kernel32",SetLastError=true)]private static extern IntPtr FindResource(IntPtr module,IntPtr name,IntPtr type);
    [DllImport("kernel32",SetLastError=true)]private static extern IntPtr LoadResource(IntPtr module,IntPtr resource);
    [DllImport("kernel32",SetLastError=true)]private static extern IntPtr LockResource(IntPtr resource);
    [DllImport("kernel32",SetLastError=true)]private static extern uint SizeofResource(IntPtr module,IntPtr resource);
    [DllImport("kernel32",SetLastError=true)]private static extern bool FreeLibrary(IntPtr module);
}

[SupportedOSPlatform("windows")]
public sealed class WindowsAntiUacTaskPlatform(AppPaths paths):IAntiUacTaskPlatform
{
    public async Task<bool> MatchesAsync(AntiUacTaskDefinition definition,CancellationToken ct=default)
    {
        var result=await RunSchtasksAsync(["/Query","/TN",definition.TaskName,"/XML"],false,ct);if(result.ExitCode!=0)return false;
        try{var document=XDocument.Parse(result.Output);XNamespace ns=document.Root?.Name.Namespace??XNamespace.None;var command=document.Descendants(ns+"Command").SingleOrDefault()?.Value;var arguments=document.Descendants(ns+"Arguments").SingleOrDefault()?.Value;var working=document.Descendants(ns+"WorkingDirectory").SingleOrDefault()?.Value;var description=document.Descendants(ns+"Description").SingleOrDefault()?.Value;return Same(command,definition.Command)&&string.Equals(arguments??"",definition.Arguments??"",StringComparison.Ordinal)&&Same(working,definition.WorkingDirectory)&&description==definition.Description;}catch{return false;}
    }
    public async Task<OperationResult> CreateAsync(AntiUacTaskDefinition definition,CancellationToken ct=default)
    {
        Directory.CreateDirectory(paths.TempDirectory);var xmlPath=Path.Combine(paths.TempDirectory,$"anti-uac-{definition.GameId:N}-{Guid.NewGuid():N}.xml");try{await File.WriteAllTextAsync(xmlPath,BuildXml(definition),Encoding.Unicode,ct);var result=await RunSchtasksAsync(["/Create","/TN",definition.TaskName,"/XML",xmlPath,"/F"],true,ct);return result.ExitCode==0?new(true,FeatureState.Real,"Regla Anti-UAC creada."):new(false,FeatureState.Real,string.IsNullOrWhiteSpace(result.Output)?"Windows no permitió crear la regla Anti-UAC.":result.Output.Trim());}catch(Win32Exception ex)when(ex.NativeErrorCode==1223){return new(false,FeatureState.Real,"La configuración Anti-UAC fue cancelada.");}finally{if(File.Exists(xmlPath))File.Delete(xmlPath);}
    }
    public async Task<ProcessSnapshot> RunAsync(AntiUacTaskDefinition definition,CancellationToken ct=default)
    {
        if(!await MatchesAsync(definition,ct))throw new InvalidOperationException("La tarea programada no coincide con la regla autorizada.");var scheduler=Path.Combine(Environment.SystemDirectory,"schtasks.exe");var info=new ProcessStartInfo(scheduler){UseShellExecute=false,CreateNoWindow=true};info.ArgumentList.Add("/Run");info.ArgumentList.Add("/TN");info.ArgumentList.Add(definition.TaskName);var process=Process.Start(info)??throw new InvalidOperationException("Windows no inició la regla Anti-UAC.");return new(process.Id,"schtasks",DateTimeOffset.UtcNow,scheduler);
    }
    public Task<ProcessSnapshot> RunWithUacAsync(AntiUacTaskDefinition definition,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();var info=new ProcessStartInfo(definition.Command){UseShellExecute=true,Verb="runas",WorkingDirectory=definition.WorkingDirectory};if(!string.IsNullOrWhiteSpace(definition.Arguments))info.Arguments=definition.Arguments;var process=Process.Start(info)??throw new InvalidOperationException("Windows no inició el launcher con elevación.");return Task.FromResult(new ProcessSnapshot(process.Id,Path.GetFileNameWithoutExtension(definition.Command),DateTimeOffset.UtcNow,definition.Command));
    }
    public async Task DeleteAsync(string taskName,CancellationToken ct=default)
    {
        if(string.IsNullOrWhiteSpace(taskName))return;var existing=await RunSchtasksAsync(["/Query","/TN",taskName],false,ct);if(existing.ExitCode!=0)return;var deleted=await RunSchtasksAsync(["/Delete","/TN",taskName,"/F"],false,ct);if(deleted.ExitCode==0)return;try{deleted=await RunSchtasksAsync(["/Delete","/TN",taskName,"/F"],true,ct);}catch(Win32Exception ex)when(ex.NativeErrorCode==1223){throw new IOException("La eliminación de la regla Anti-UAC fue cancelada.",ex);}if(deleted.ExitCode!=0)throw new IOException(string.IsNullOrWhiteSpace(deleted.Output)?"Windows no pudo eliminar la regla Anti-UAC.":deleted.Output.Trim());
    }
    private static string BuildXml(AntiUacTaskDefinition value)
    {
        XNamespace ns="http://schemas.microsoft.com/windows/2004/02/mit/task";var sid=WindowsIdentity.GetCurrent().User?.Value??throw new InvalidOperationException("No se pudo identificar al usuario de Windows.");var action=new XElement(ns+"Exec",new XElement(ns+"Command",value.Command));if(!string.IsNullOrWhiteSpace(value.Arguments))action.Add(new XElement(ns+"Arguments",value.Arguments));action.Add(new XElement(ns+"WorkingDirectory",value.WorkingDirectory));var document=new XDocument(new XElement(ns+"Task",new XAttribute("version","1.4"),new XElement(ns+"RegistrationInfo",new XElement(ns+"Description",value.Description)),new XElement(ns+"Principals",new XElement(ns+"Principal",new XAttribute("id","Author"),new XElement(ns+"UserId",sid),new XElement(ns+"LogonType","InteractiveToken"),new XElement(ns+"RunLevel","HighestAvailable"))),new XElement(ns+"Settings",new XElement(ns+"MultipleInstancesPolicy","IgnoreNew"),new XElement(ns+"DisallowStartIfOnBatteries","false"),new XElement(ns+"StopIfGoingOnBatteries","false"),new XElement(ns+"ExecutionTimeLimit","PT0S"),new XElement(ns+"AllowStartOnDemand","true"),new XElement(ns+"Enabled","true")),new XElement(ns+"Actions",new XAttribute("Context","Author"),action)));return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>"+document.ToString(SaveOptions.DisableFormatting);
    }
    private static async Task<(int ExitCode,string Output)> RunSchtasksAsync(IReadOnlyList<string> arguments,bool elevate,CancellationToken ct)
    {
        var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"schtasks.exe")){UseShellExecute=elevate,CreateNoWindow=!elevate,Verb=elevate?"runas":""};if(!elevate){info.RedirectStandardOutput=true;info.RedirectStandardError=true;}foreach(var argument in arguments)info.ArgumentList.Add(argument);using var process=Process.Start(info)??throw new InvalidOperationException("No se pudo iniciar el Programador de tareas.");var output=elevate?"":await process.StandardOutput.ReadToEndAsync(ct)+await process.StandardError.ReadToEndAsync(ct);await process.WaitForExitAsync(ct);return(process.ExitCode,output);
    }
    private static bool Same(string? one,string? two)=>!string.IsNullOrWhiteSpace(one)&&!string.IsNullOrWhiteSpace(two)&&Path.GetFullPath(one).Equals(Path.GetFullPath(two),StringComparison.OrdinalIgnoreCase);
}

public sealed class FakeAntiUacTaskPlatform:IAntiUacTaskPlatform
{
    private readonly Dictionary<string,AntiUacTaskDefinition> tasks=new(StringComparer.OrdinalIgnoreCase);private int processId=50000;
    public IReadOnlyCollection<AntiUacTaskDefinition> Tasks=>tasks.Values;public int CreateCalls{get;private set;}public int RunCalls{get;private set;}public int UacRunCalls{get;private set;}
    public Task<bool> MatchesAsync(AntiUacTaskDefinition definition,CancellationToken ct=default)=>Task.FromResult(tasks.TryGetValue(definition.TaskName,out var current)&&current==definition);
    public Task<OperationResult> CreateAsync(AntiUacTaskDefinition definition,CancellationToken ct=default){CreateCalls++;tasks[definition.TaskName]=definition;return Task.FromResult(new OperationResult(true,FeatureState.Mock,"Regla ficticia creada."));}
    public Task<ProcessSnapshot> RunAsync(AntiUacTaskDefinition definition,CancellationToken ct=default){if(!tasks.TryGetValue(definition.TaskName,out var current)||current!=definition)throw new InvalidOperationException("Regla ficticia no autorizada.");RunCalls++;return Task.FromResult(new ProcessSnapshot(Interlocked.Increment(ref processId),Path.GetFileNameWithoutExtension(definition.Command),DateTimeOffset.UtcNow,definition.Command));}
    public Task<ProcessSnapshot> RunWithUacAsync(AntiUacTaskDefinition definition,CancellationToken ct=default){UacRunCalls++;return Task.FromResult(new ProcessSnapshot(Interlocked.Increment(ref processId),Path.GetFileNameWithoutExtension(definition.Command),DateTimeOffset.UtcNow,definition.Command));}
    public Task DeleteAsync(string taskName,CancellationToken ct=default){tasks.Remove(taskName);return Task.CompletedTask;}
}

public sealed class NoElevationDetector:IAntiUacElevationDetector { public bool RequiresElevation(string executable)=>false; }
