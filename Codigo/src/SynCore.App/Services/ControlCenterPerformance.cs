using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
namespace SynCore.App.Services;

internal interface IControlCenterPerformanceBackend
{
    Guid PowerScheme();
    void PowerScheme(Guid scheme);
    string? PowerName(Guid scheme)=>null;
    bool Alive(int pid,DateTimeOffset started)=>Priority(pid,started) is not null;
    bool CanSetPriority(int pid,DateTimeOffset started)=>true;
    ProcessPriorityClass? Priority(int pid,DateTimeOffset started);
    void Priority(int pid,DateTimeOffset started,ProcessPriorityClass priority);
}
internal sealed class WindowsControlCenterPerformance:IControlCenterPerformanceBackend
{
    [DllImport("powrprof.dll")]private static extern uint PowerGetActiveScheme(nint root,out nint scheme);
    [DllImport("powrprof.dll")]private static extern uint PowerSetActiveScheme(nint root,ref Guid scheme);
    [DllImport("powrprof.dll")]private static extern uint PowerReadFriendlyName(nint root,ref Guid scheme,nint subgroup,nint setting,byte[]? buffer,ref uint size);
    [DllImport("kernel32.dll")]private static extern nint LocalFree(nint memory);
    public Guid PowerScheme(){var error=PowerGetActiveScheme(0,out var pointer);if(error!=0)throw new Win32Exception((int)error);try{return Marshal.PtrToStructure<Guid>(pointer);}finally{LocalFree(pointer);}}
    public void PowerScheme(Guid scheme){var error=PowerSetActiveScheme(0,ref scheme);if(error!=0)throw new Win32Exception((int)error);if(PowerScheme()!=scheme)throw new InvalidOperationException("Windows no ha aplicado el perfil de energía.");}
    public string? PowerName(Guid scheme){uint size=0;PowerReadFriendlyName(0,ref scheme,0,0,null,ref size);if(size==0||size>65536)return null;var buffer=new byte[size];return PowerReadFriendlyName(0,ref scheme,0,0,buffer,ref size)==0?System.Text.Encoding.Unicode.GetString(buffer).TrimEnd('\0'):null;}
    [DllImport("kernel32.dll",SetLastError=true)]private static extern Microsoft.Win32.SafeHandles.SafeProcessHandle OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool GetProcessTimes(Microsoft.Win32.SafeHandles.SafeProcessHandle process,out long creation,out long exit,out long kernel,out long user);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern uint GetPriorityClass(Microsoft.Win32.SafeHandles.SafeProcessHandle process);
    [DllImport("kernel32.dll",SetLastError=true)]private static extern bool SetPriorityClass(Microsoft.Win32.SafeHandles.SafeProcessHandle process,uint priority);
    private static Microsoft.Win32.SafeHandles.SafeProcessHandle? Open(int pid,DateTimeOffset started,bool write=false)
    {
        var handle=OpenProcess(write?0x1200u:0x1000u,false,pid);
        if(handle.IsInvalid){var error=Marshal.GetLastWin32Error();handle.Dispose();if(error==87)return null;throw new Win32Exception(error);}
        if(!GetProcessTimes(handle,out var creation,out var exit,out _,out _)){var error=Marshal.GetLastWin32Error();handle.Dispose();throw new Win32Exception(error);}
        if(exit!=0||Math.Abs((DateTime.FromFileTimeUtc(creation)-started.UtcDateTime).TotalMilliseconds)>=1){handle.Dispose();return null;}return handle;
    }
    public bool Alive(int pid,DateTimeOffset started){using var handle=Open(pid,started);return handle is not null;}
    public bool CanSetPriority(int pid,DateTimeOffset started){try{using var handle=Open(pid,started,true);return handle is not null;}catch(Win32Exception ex)when(ex.NativeErrorCode==5){return false;}}
    public ProcessPriorityClass? Priority(int pid,DateTimeOffset started){using var handle=Open(pid,started);if(handle is null)return null;var value=GetPriorityClass(handle);if(value==0)throw new Win32Exception(Marshal.GetLastWin32Error());return (ProcessPriorityClass)value;}
    public void Priority(int pid,DateTimeOffset started,ProcessPriorityClass priority){if(priority is not (ProcessPriorityClass.Normal or ProcessPriorityClass.AboveNormal or ProcessPriorityClass.BelowNormal or ProcessPriorityClass.High or ProcessPriorityClass.Idle))throw new InvalidOperationException("Prioridad no permitida.");using var handle=Open(pid,started,true)??throw new InvalidOperationException("El proceso del juego ya no está activo.");if(!SetPriorityClass(handle,(uint)priority))throw new Win32Exception(Marshal.GetLastWin32Error());if(GetPriorityClass(handle)!=(uint)priority)throw new InvalidOperationException("Windows no ha aplicado la prioridad.");}
}
internal sealed record ControlCenterPerformanceLease(int Pid,DateTimeOffset Started,Guid? OriginalPower=null,Guid? AppliedPower=null,ProcessPriorityClass? OriginalPriority=null,ProcessPriorityClass? AppliedPriority=null);
internal sealed class ControlCenterPerformance
{
    internal static ControlCenterPerformance Shared {get;private set;}=new();
    internal static void ConfigureJournal(string path)=>Shared=new(journal:path);
    internal static readonly Guid Balanced=new("381b4222-f694-41f0-9685-ff5bb260df2e"),Performance=new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private readonly IControlCenterPerformanceBackend backend;private readonly string journal;private readonly SemaphoreSlim gate=new(1,1);private ControlCenterPerformanceLease? lease;private bool loaded;
    internal ControlCenterPerformance(IControlCenterPerformanceBackend? backend=null,string? journal=null){this.backend=backend??new WindowsControlCenterPerformance();this.journal=journal??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SynCore","Recovery","control-center-performance.json");}
    internal async Task ApplyAsync(string key,int choice,int pid,DateTimeOffset started)=>await RunAsync(()=>
    {
        Load();if(lease is not null&&(lease.Pid!=pid||lease.Started!=started))Restore();
        if(!backend.Alive(pid,started))throw new InvalidOperationException("No hay un proceso del juego confirmado.");
        if(key=="game-priority"&&(!backend.CanSetPriority(pid,started)||backend.Priority(pid,started)==ProcessPriorityClass.RealTime))throw new InvalidOperationException("Windows no permite cambiar la prioridad de este proceso elevado o protegido.");
        lease??=new(pid,started);
        try{if(key=="system-profile")
        {var target=choice switch{0=>Balanced,1=>Performance,_=>throw new InvalidOperationException("Perfil no permitido.")};lease=lease with{OriginalPower=lease.OriginalPower??backend.PowerScheme(),AppliedPower=target};Save();backend.PowerScheme(target);}
        else if(key=="game-priority")
        {var target=choice switch{0=>ProcessPriorityClass.Normal,1=>ProcessPriorityClass.AboveNormal,2=>ProcessPriorityClass.BelowNormal,3=>ProcessPriorityClass.High,4=>ProcessPriorityClass.Idle,_=>throw new InvalidOperationException("Prioridad no permitida.")};lease=lease with{OriginalPriority=lease.OriginalPriority??backend.Priority(pid,started),AppliedPriority=target};Save();backend.Priority(pid,started,target);}Read(pid,started);}
        catch{Restore();throw;}
    });
    private sealed record Reading(int? Pid,DateTimeOffset? Started,int Power,int Priority,string PowerText,string PriorityText,bool Writable=false);
    private Reading reading=new(null,null,-1,-1,"Sin lectura disponible","Sin juego activo");
    private void Read(int? pid,DateTimeOffset? started)
    {
        var power=backend.PowerScheme();var priority=pid is {} id&&started is {} at?backend.Priority(id,at):null;
        var p=power==Balanced?0:power==Performance?1:power==new Guid("a1841308-3541-4fab-bc81-f71556f20b4a")?2:-1;
        var q=priority switch{ProcessPriorityClass.Normal=>0,ProcessPriorityClass.AboveNormal=>1,ProcessPriorityClass.BelowNormal=>2,ProcessPriorityClass.High=>3,ProcessPriorityClass.Idle=>4,ProcessPriorityClass.RealTime=>5,_=>-1};
        reading=new(pid,started,p,q,p<0?backend.PowerName(power)??$"Personalizado · {power}":new[]{"Equilibrado","Rendimiento","Economizador"}[p],q<0?(pid is null?"Sin juego activo":"Sin lectura disponible"):new[]{"Normal","Por encima de normal","Por debajo de normal","Alta","Baja","Tiempo real"}[q],pid is {} processId&&started is {} start&&q!=5&&backend.CanSetPriority(processId,start));
    }
    internal async Task RefreshAsync(int? pid,DateTimeOffset? started,bool force=false)=>await RunAsync(()=>{Load();if(lease is not null&&(force||pid!=lease.Pid||started!=lease.Started||backend.Priority(lease.Pid,lease.Started) is null))Restore();Read(pid,started);});
    internal (int Power,int Priority) Selection(int? pid,DateTimeOffset? started){var value=reading;return(value.Power is 0 or 1?value.Power:-1,value.Pid==pid&&value.Started==started&&value.Priority is >=0 and <=4?value.Priority:-1);}
    internal (string Power,string Priority) Labels(int? pid,DateTimeOffset? started){var value=reading;return(value.PowerText,value.Pid==pid&&value.Started==started?value.PriorityText:"Sin juego activo");}
    internal bool PriorityWritable(int? pid,DateTimeOffset? started){var value=reading;return value.Pid==pid&&value.Started==started&&value.Writable;}
    private async Task RunAsync(Action action){await gate.WaitAsync();try{await Task.Run(action);}finally{gate.Release();}}
    private void Load(){if(loaded)return;if(File.Exists(journal))lease=JsonSerializer.Deserialize<ControlCenterPerformanceLease>(File.ReadAllText(journal))??throw new InvalidOperationException("Registro de restauración inválido.");loaded=true;}
    private void Save(){Directory.CreateDirectory(Path.GetDirectoryName(journal)!);File.WriteAllText(journal+".tmp",JsonSerializer.Serialize(lease));File.Move(journal+".tmp",journal,true);}
    private void Restore()
    {
        var value=lease!;
        if(value.OriginalPower is {} original&&backend.PowerScheme()==value.AppliedPower)backend.PowerScheme(original);
        if(value.OriginalPriority is {} priority&&backend.Priority(value.Pid,value.Started)==value.AppliedPriority)backend.Priority(value.Pid,value.Started,priority);
        File.Delete(journal);lease=null;
    }
}
