using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace SynCore.Infrastructure;

public sealed class ApplicationInstanceCoordinator : IDisposable
{
    private readonly Mutex agentMutex;private Mutex? uiMutex;private bool ownsAgent;private bool ownsUi;
    public ApplicationInstanceCoordinator(AppPaths paths,string? userIdentityOverride=null,int? sessionIdOverride=null,string? identityRootOverride=null)
    {
        var user=userIdentityOverride??(OperatingSystem.IsWindows()?WindowsIdentity.GetCurrent().User?.Value??Environment.UserName:Environment.UserName);var session=sessionIdOverride??(OperatingSystem.IsWindows()?Process.GetCurrentProcess().SessionId:0);var scope=$"{user}|{session}|{identityRootOverride??paths.IdentityRoot}|{(paths.IsDemo?"demo":"normal")}";Identity=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)))[..24];AgentMutexName=@"Local\SynCore.Agent."+Identity;UiMutexName=@"Local\SynCore.UI."+Identity;PipeName="SynCore.Agent."+Identity;Diagnostics=new InstanceDiagnostics(paths,Identity,PipeName,AgentMutexName,UiMutexName);agentMutex=new Mutex(false,AgentMutexName);
    }
    public string Identity{get;}public string AgentMutexName{get;}public string UiMutexName{get;}public string PipeName{get;}public bool OwnsAgent=>ownsAgent;public bool OwnsUi=>ownsUi;public InstanceDiagnostics Diagnostics{get;}
    public bool TryAcquireAgent(){if(ownsAgent)return true;try{ownsAgent=agentMutex.WaitOne(0);}catch(AbandonedMutexException){ownsAgent=true;}return ownsAgent;}
    public bool TryAcquireUi(){if(ownsUi)return true;uiMutex??=new Mutex(false,UiMutexName);try{ownsUi=uiMutex.WaitOne(0);}catch(AbandonedMutexException){ownsUi=true;}return ownsUi;}
    public void ReleaseUi(){if(!ownsUi)return;ownsUi=false;try{uiMutex?.ReleaseMutex();}catch(ApplicationException){}}
    public async Task<bool> SendAsync(AgentMessage message,TimeSpan? timeout=null,CancellationToken ct=default)
    {
        try
        {
            await using var client=new NamedPipeClientStream(".",PipeName,PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);using var linked=CancellationTokenSource.CreateLinkedTokenSource(ct);linked.CancelAfter(timeout??TimeSpan.FromSeconds(2));await client.ConnectAsync(linked.Token);var bytes=JsonSerializer.SerializeToUtf8Bytes(message);if(bytes.Length is <=0 or >4096)return false;await client.WriteAsync(BitConverter.GetBytes(bytes.Length),linked.Token);await client.WriteAsync(bytes,linked.Token);await client.FlushAsync(linked.Token);var response=new byte[1];await client.ReadExactlyAsync(response,linked.Token);return response[0]==1;
        }
        catch(Exception ex)when(ex is IOException or TimeoutException or OperationCanceledException){return false;}
    }
    public void Dispose(){ReleaseUi();if(ownsAgent){ownsAgent=false;try{agentMutex.ReleaseMutex();}catch(ApplicationException){}}uiMutex?.Dispose();agentMutex.Dispose();}
}

public sealed class InstanceDiagnostics
{
    private readonly object gate=new();private readonly string path;private InstanceStatus status;
    public InstanceDiagnostics(AppPaths paths,string identity,string pipe,string agentMutex,string uiMutex){path=System.IO.Path.Combine(paths.Root,"instance-status.json");status=new(1,identity,Environment.ProcessId,0,0,0,pipe,agentMutex,uiMutex,DateTimeOffset.UtcNow);}
    public string Path=>path;
    public void AgentStarted()=>Update(value=>value with{AgentCount=1,AgentProcessId=Environment.ProcessId});
    public void AgentStopped()=>Update(value=>value with{AgentCount=0,MainWindowCount=0,TrayIconCount=0,WindowVisible=false,ShowInTaskbar=false,UiProcessId=null,MainWindowHandle=0});
    public void WindowChanged(int count,long handle=0)=>Update(value=>value with{MainWindowCount=Math.Clamp(count,0,1),UiProcessId=count>0?Environment.ProcessId:null,MainWindowHandle=count>0?handle:0,WindowVisible=count>0&&value.WindowVisible,ShowInTaskbar=count>0&&value.ShowInTaskbar});
    public void WindowPresentationChanged(bool visible,bool showInTaskbar,string state)=>Update(value=>value with{WindowVisible=visible,ShowInTaskbar=showInTaskbar,WindowState=state});
    public void TrayChanged(int count)=>Update(value=>value with{TrayIconCount=Math.Clamp(count,0,1)});
    public InstanceStatus Current{get{lock(gate)return status;}}
    private void Update(Func<InstanceStatus,InstanceStatus> change){lock(gate){status=change(status) with{UpdatedUtc=DateTimeOffset.UtcNow};try{Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);var temp=path+".tmp";File.WriteAllText(temp,JsonSerializer.Serialize(status,new JsonSerializerOptions{WriteIndented=true}),new UTF8Encoding(false));File.Move(temp,path,true);}catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){}}}
}

public sealed record InstanceStatus(int ProtocolVersion,string Identity,int AgentProcessId,int AgentCount,int MainWindowCount,int TrayIconCount,string PipeName,string AgentMutexName,string UiMutexName,DateTimeOffset UpdatedUtc,int? UiProcessId=null,long MainWindowHandle=0,bool WindowVisible=false,bool ShowInTaskbar=false,string WindowState="Closed");
