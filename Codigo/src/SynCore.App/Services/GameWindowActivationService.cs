using System.Runtime.InteropServices;
using System.IO;
using SynCore.Core;

namespace SynCore.App.Services;

internal sealed record GameWindowCandidate(nint Handle,int ProcessId,bool IsMinimized,long Area);

internal interface IGameWindowPlatform
{
    bool IsForegroundProcess(int processId);
    bool IsForegroundWindow(nint handle)=>false;
    IReadOnlyList<GameWindowCandidate> FindWindows(int processId);
    Task<IReadOnlyList<GameWindowCandidate>> FindWindowsAsync(int processId,CancellationToken ct)=>Task.FromResult(FindWindows(processId));
    void Activate(GameWindowCandidate window);
    bool WindowExists(nint handle)=>true;
    bool PlaceWindowBehind(nint window,nint renderer)=>false;
}

public interface IGameWindowActivationService
{
    Task<bool> ActivateAsync(Func<int?> trackedProcessId,CancellationToken ct=default,Func<bool>? launchChainAlive=null,IProgress<bool>? slowLaunch=null,bool activateWindow=true);
    Task<bool> ActivateOnceWhenReadyAsync(Func<int?> trackedProcessId,Func<bool> mayTakeFocus,CancellationToken ct=default);
    Task FollowStartupWindowsAsync(Func<int?> trackedProcessId,Func<bool> mayTakeFocus,CancellationToken ct=default);
    bool PlaceConsoleBehindGame(nint window,Func<int?> trackedProcessId)=>false;
}

internal static class GameWindowProcessSelector
{
    public static bool IsAlive(GameSession? session,Guid gameId,Guid? sessionId)=>session is not null&&session.GameId==gameId&&!session.EndUtc.HasValue&&(!sessionId.HasValue||session.Id==sessionId);
    public static int? Select(GameSession? session,Guid gameId,Guid? sessionId,string? expectedProcess)
    {
        if(session is null||session.GameId!=gameId||session.EndUtc.HasValue||sessionId.HasValue&&session.Id!=sessionId||session.TrackedProcessId is not >0)return null;
        return session.TrackedProcessId;
    }
}

internal sealed class GameWindowActivationService(IGameWindowPlatform platform,int maximumAttempts=160,TimeSpan? retryDelay=null):IGameWindowActivationService
{
    private readonly TimeSpan delay=retryDelay??TimeSpan.FromMilliseconds(125);
    internal event Action? StartupWindowReady;
    public bool PlaceConsoleBehindGame(nint window,Func<int?> trackedProcessId)
    {
        var processId=trackedProcessId();if(processId is not >0)return false;
        var renderer=platform.FindWindows(processId.Value).OrderByDescending(value=>value.Area).FirstOrDefault();
        return renderer is not null&&trackedProcessId()==processId&&platform.WindowExists(renderer.Handle)&&platform.PlaceWindowBehind(window,renderer.Handle);
    }
    public async Task<bool> ActivateOnceWhenReadyAsync(Func<int?> trackedProcessId,Func<bool> mayTakeFocus,CancellationToken ct=default)
    {
        for(var attempt=0;attempt<maximumAttempts;attempt++)
        {
            ct.ThrowIfCancellationRequested();var processId=trackedProcessId();
            if(processId is >0&&platform.IsForegroundProcess(processId.Value))return true;
            if(!mayTakeFocus())return false;
            if(processId is >0&&(await platform.FindWindowsAsync(processId.Value,ct)).OrderByDescending(value=>value.Area).FirstOrDefault() is{} window)
            {if(!mayTakeFocus())return false;platform.Activate(window);return platform.IsForegroundProcess(processId.Value);}
            await Task.Delay(delay,ct);
        }
        return false;
    }
    public async Task FollowStartupWindowsAsync(Func<int?> trackedProcessId,Func<bool> mayTakeFocus,CancellationToken ct=default)
    {
        nint lastHandle=0;var lastProcess=0;var handedOff=false;var readyNotified=false;
        for(var attempt=0;attempt<maximumAttempts;attempt++)
        {
            ct.ThrowIfCancellationRequested();var processId=trackedProcessId();
            if(handedOff)
            {
                if(!platform.IsForegroundProcess(lastProcess)&&!(processId is >0&&platform.IsForegroundProcess(processId.Value)))return;
            }
            else if(!mayTakeFocus()&&!(processId is >0&&platform.IsForegroundProcess(processId.Value)))return;
            if(processId is >0)
            {
                var windows=(await platform.FindWindowsAsync(processId.Value,ct)).OrderByDescending(value=>value.Area).ToArray();
                var previous=windows.FirstOrDefault(value=>value.Handle==lastHandle);
                var candidate=windows.FirstOrDefault(value=>value.Handle!=lastHandle&&(previous is null||value.Area>=previous.Area/2))??previous;
                if(candidate is not null&&candidate.Handle!=lastHandle)
                {
                    if(!platform.IsForegroundWindow(candidate.Handle))platform.Activate(candidate);
                    if(platform.IsForegroundWindow(candidate.Handle))
                    {
                        lastHandle=candidate.Handle;lastProcess=processId.Value;handedOff=true;
                        if(!readyNotified){readyNotified=true;try{StartupWindowReady?.Invoke();}catch(Exception ex)when(ex is not OutOfMemoryException){/* Presentation failure must not interrupt the existing handoff. */}}
                    }
                }
            }
            await Task.Delay(delay,ct);
        }
    }
    public async Task<bool> ActivateAsync(Func<int?> trackedProcessId,CancellationToken ct=default,Func<bool>? launchChainAlive=null,IProgress<bool>? slowLaunch=null,bool activateWindow=true)
    {
        var attempt=0;var reportedSlow=false;
        while(true)
        {
            ct.ThrowIfCancellationRequested();var processId=trackedProcessId();
            if(processId is >0)
            {
                if(platform.IsForegroundProcess(processId.Value))return true;
                var window=(await platform.FindWindowsAsync(processId.Value,ct)).OrderByDescending(value=>value.Area).FirstOrDefault();
                if(window is not null){if(!activateWindow)return true;platform.Activate(window);}
            }
            attempt++;
            if(attempt>=maximumAttempts)
            {
                if(launchChainAlive?.Invoke()!=true)return processId is >0&&platform.IsForegroundProcess(processId.Value);
                if(!reportedSlow){reportedSlow=true;slowLaunch?.Report(true);}
            }
            await Task.Delay(delay,ct);
        }
    }
}

internal sealed class WindowsGameWindowPlatform:IGameWindowPlatform
{
    public Task<IReadOnlyList<GameWindowCandidate>> FindWindowsAsync(int processId,CancellationToken ct)=>Task.Run(()=>FindWindows(processId),ct);
    public bool IsForegroundProcess(int processId){var window=GetForegroundWindow();return window!=0&&ProcessId(window)==processId;}
    public bool IsForegroundWindow(nint handle)=>GetForegroundWindow()==handle;
    public bool WindowExists(nint handle)=>IsWindow(handle);
    public bool PlaceWindowBehind(nint window,nint renderer)=>SetWindowPos(window,renderer,0,0,0,0,0x0001|0x0002|0x0010);
    public IReadOnlyList<GameWindowCandidate> FindWindows(int processId)
    {
        var values=new List<GameWindowCandidate>();EnumWindows((handle,_)=>
        {
            if(ProcessId(handle)!=processId||!IsWindowVisible(handle)||GetWindow(handle,4)!=0||!GetWindowRect(handle,out var rect))return true;
            var width=Math.Max(0,rect.Right-rect.Left);var height=Math.Max(0,rect.Bottom-rect.Top);if(width<160||height<90)return true;
            values.Add(new(handle,processId,IsIconic(handle),width*(long)height));return true;
        },0);return values;
    }
    public void Activate(GameWindowCandidate window)
    {
        AllowSetForegroundWindow((uint)window.ProcessId);if(window.IsMinimized)ShowWindowAsync(window.Handle,9);
        BringWindowToTop(window.Handle);SetForegroundWindow(window.Handle);
    }
    private static int ProcessId(nint window){GetWindowThreadProcessId(window,out var process);return unchecked((int)process);}
    private delegate bool EnumWindowsProc(nint handle,nint parameter);
    [StructLayout(LayoutKind.Sequential)]private struct Rect{public int Left,Top,Right,Bottom;}
    [DllImport("user32.dll")]private static extern bool EnumWindows(EnumWindowsProc callback,nint parameter);
    [DllImport("user32.dll")]private static extern bool IsWindowVisible(nint handle);
    [DllImport("user32.dll")]private static extern bool IsWindow(nint handle);
    [DllImport("user32.dll")]private static extern bool IsIconic(nint handle);
    [DllImport("user32.dll")]private static extern nint GetWindow(nint handle,uint command);
    [DllImport("user32.dll")]private static extern bool GetWindowRect(nint handle,out Rect rect);
    [DllImport("user32.dll")]private static extern uint GetWindowThreadProcessId(nint handle,out uint processId);
    [DllImport("user32.dll")]private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]private static extern bool ShowWindowAsync(nint handle,int command);
    [DllImport("user32.dll")]private static extern bool BringWindowToTop(nint handle);
    [DllImport("user32.dll")]private static extern bool SetForegroundWindow(nint handle);
    [DllImport("user32.dll")]private static extern bool AllowSetForegroundWindow(uint processId);
    [DllImport("user32.dll",SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]private static extern bool SetWindowPos(nint window,nint insertAfter,int x,int y,int width,int height,uint flags);
}
