using System.Diagnostics;
using System.Globalization;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
namespace SynCore.App.Services;
internal sealed record GameRateSnapshot(bool FpsAvailable=false,int Fps=0,string FpsStatus="Sin juego activo",int[]? Frequencies=null,int Hz=0,string HzStatus="Sin juego activo",bool ConfirmHz=false);
internal sealed record ControlCenterQuickCommand(string Key,string Value,string? RequestId=null);
internal static class ControlCenterQuickCommandLimits
{
    // Turning DLSS 5 on waits for the game to confirm it, which takes well over a minute when it fails.
    internal static TimeSpan Acknowledgment(string key)=>key=="dlss-enable"?TimeSpan.FromMinutes(3):TimeSpan.FromSeconds(10);
}
internal enum ControlCenterDlssState{NotPrepared,Compatible,Experimental,Active,Incompatible}
internal sealed record ControlCenterQuickSnapshot(bool OsdEnabled,bool Fps,bool FrameTime,bool Cpu,bool Gpu,bool Ram,bool Vram,bool OwnMetrics,int? GameProcessId,DateTimeOffset? GameProcessStart,string GameName,string DisplayFrequency,ControlCenterDlssState DlssState=ControlCenterDlssState.NotPrepared,int OsdPosition=1,int OsdSize=100,string Theme="Predeterminado",bool ConsoleExiting=false,int SystemProfile=-1,int GamePriority=-1,string? PerformanceError=null,bool ShowGpuTemperature=false,bool ShowCpuTemperature=false,double? GpuTemperature=null,double? CpuTemperature=null,bool DlssAvailable=false,string? DlssStatus=null,GameRateSnapshot? Rates=null,double? FramesPerSecond=null,double? FrameTimeMilliseconds=null,double? CpuUsagePercent=null,double? GpuUsagePercent=null,ulong? RamUsageBytes=null,ulong? GpuVramUsageBytes=null,string? CompletedCommandId=null,int CommandProtocolVersion=0,string? SystemProfileText=null,string? GamePriorityText=null,bool GamePriorityWritable=true);
internal sealed record ControlCenterAudioSnapshot(int? WindowsVolume,bool? WindowsMuted,int? GameVolume,bool? GameMuted,string? Error=null);
internal interface IControlCenterAudio
{
    ControlCenterAudioSnapshot Read(int? processId,DateTimeOffset? started);
    void Set(string key,string value,int? processId,DateTimeOffset? started);
}
internal sealed class WindowsControlCenterAudio:IControlCenterAudio
{
    public ControlCenterAudioSnapshot Read(int? processId,DateTimeOffset? started)
    {
        try
        {
            using var enumerator=new MMDeviceEnumerator();using var device=enumerator.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia);
            int volume=(int)Math.Round(device.AudioEndpointVolume.MasterVolumeLevelScalar*100);bool mute=device.AudioEndpointVolume.Mute;
            int? gameVolume=null;bool? gameMute=null;
            if(IsSameProcess(processId,started))
            {
                var values=new List<float>();var mutes=new List<bool>();
                foreach(var endpoint in enumerator.EnumerateAudioEndPoints(DataFlow.Render,DeviceState.Active))using(endpoint)
                {
                    var sessions=endpoint.AudioSessionManager.Sessions;
                    for(int i=0;i<sessions.Count;i++)using(var session=sessions[i])if(session.GetProcessID==processId&&session.State!=AudioSessionState.AudioSessionStateExpired){values.Add(session.SimpleAudioVolume.Volume);mutes.Add(session.SimpleAudioVolume.Mute);}
                }
                // Mixed session values have no single truthful aggregate; no invented slider value.
                if(values.Count>0&&values.All(v=>Math.Abs(v-values[0])<.005f))gameVolume=(int)Math.Round(values[0]*100);if(mutes.Count>0&&mutes.All(v=>v==mutes[0]))gameMute=mutes[0];
            }
            return new(volume,mute,gameVolume,gameMute);
        }
        catch(Exception ex)when(ex is System.Runtime.InteropServices.COMException or InvalidOperationException){return new(null,null,null,null,"Audio no disponible");}
    }
    public void Set(string key,string value,int? processId,DateTimeOffset? started)
    {
        using var enumerator=new MMDeviceEnumerator();
        if(key is "windows-volume" or "windows-mute")
        {
            using var endpoint=enumerator.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia);
            if(key=="windows-volume")endpoint.AudioEndpointVolume.MasterVolumeLevelScalar=ParseVolume(value);else endpoint.AudioEndpointVolume.Mute=bool.Parse(value);return;
        }
        if(key is not ("game-volume" or "game-mute")||!IsSameProcess(processId,started))throw new InvalidOperationException("No hay una sesión de audio del juego actual.");
        bool changed=false;
        foreach(var endpoint in enumerator.EnumerateAudioEndPoints(DataFlow.Render,DeviceState.Active))using(endpoint)
        {
            var sessions=endpoint.AudioSessionManager.Sessions;
            for(int i=0;i<sessions.Count;i++)using(var session=sessions[i])if(session.GetProcessID==processId&&session.State!=AudioSessionState.AudioSessionStateExpired)
            {if(key=="game-volume")session.SimpleAudioVolume.Volume=ParseVolume(value);else session.SimpleAudioVolume.Mute=bool.Parse(value);changed=true;}
        }
        if(!changed)throw new InvalidOperationException("No hay una sesión de audio del juego actual.");
    }
    private static float ParseVolume(string value)=>Math.Clamp(float.Parse(value,CultureInfo.InvariantCulture),0,100)/100;
    private static bool IsSameProcess(int? pid,DateTimeOffset? started)
    {
        if(pid is null||started is null)return false;
        try{using var process=Process.GetProcessById(pid.Value);return !process.HasExited&&Math.Abs((process.StartTime.ToUniversalTime()-started.Value.UtcDateTime).TotalSeconds)<1;}catch(Exception ex)when(ex is ArgumentException or System.ComponentModel.Win32Exception or InvalidOperationException){return false;}
    }
}
