using SynCore.Core;
using System.Runtime.InteropServices;
namespace SynCore.App.Services;
internal sealed class ControlCenterQuickCoordinator(IConsoleShellService shell,Func<GameSession?> current,Func<string> gameName,Func<OsdTelemetrySnapshot?>? telemetry=null,Dlss5Service? dlss5=null)
{
    private readonly ControlCenterPerformance performance=ControlCenterPerformance.Shared;
    private string? completedCommandId;
    private string? performanceError;internal void ReportPerformanceError(string message)=>performanceError=message;
    private readonly Dlss5Service neuralService=dlss5??Dlss5Service.Shared;
    internal async Task RefreshPerformanceAsync(bool force=false){await GameRateService.Shared.RefreshAsync(current(),force);var state=Capture();await performance.RefreshAsync(state.GameProcessId,state.GameProcessStart,force);await neuralService.RefreshAsync(state.GameProcessId,state.GameProcessStart);}
    internal ControlCenterQuickSnapshot Capture()
    {
        var settings=shell.Preferences.Osd;var session=current();bool running=session is {EndUtc:null,Status:GameSessionStatus.Running or GameSessionStatus.Recovered or GameSessionStatus.Starting};
        var sample=telemetry?.Invoke()??(System.Windows.Application.Current as App)?.CurrentOsdTelemetry;var fresh=sample is not null&&DateTimeOffset.UtcNow-sample.Timestamp is var age&&age>=TimeSpan.FromSeconds(-1)&&age<TimeSpan.FromSeconds(3);var framesFresh=fresh&&running&&sample!.SessionId==session!.Id;
        var selection=performance.Selection(running?session!.TrackedProcessId:null,running?session!.TrackedProcessStartUtc:null);
        var labels=performance.Labels(running?session!.TrackedProcessId:null,running?session!.TrackedProcessStartUtc:null);var dlss=neuralService;dlss.Observe(running?session!.TrackedProcessId:null,running?session!.TrackedProcessStartUtc:null);var neural=dlss.Capture(running?session!.TrackedProcessId:null,running?session!.TrackedProcessStartUtc:null);
        if(framesFresh&&session!.TrackedProcessId is {} pid&&session.TrackedProcessStartUtc is {} start)dlss.RecordTelemetry(pid,start,sample!);
        return new(settings.Mode!=OsdMode.Disabled,settings.ShowFps,settings.ShowFrameTime,settings.ShowCpu,settings.ShowGpu,settings.ShowRam,settings.ShowVram,settings.Mode!=OsdMode.Rtss,running?session!.TrackedProcessId:null,running?session!.TrackedProcessStartUtc:null,running?gameName():"",ControlCenterDisplayFrequency.Read(),DlssState:neural.Active?ControlCenterDlssState.Active:ControlCenterDlssState.NotPrepared,OsdPosition:(int)settings.Position,OsdSize:settings.SizePercent,Theme:shell.Preferences.ConsoleTheme,SystemProfile:selection.Power,GamePriority:selection.Priority,PerformanceError:performanceError,ShowGpuTemperature:settings.ShowGpuTemperature,ShowCpuTemperature:settings.ShowCpuTemperature,GpuTemperature:fresh?sample!.GpuTemperatureCelsius:null,CpuTemperature:fresh?sample!.CpuTemperatureCelsius:null,DlssAvailable:neural.Available,DlssStatus:dlss.Describe(running?session!.TrackedProcessId:null,running?session!.TrackedProcessStartUtc:null),Rates:GameRateService.Shared.Capture(running?session!.TrackedProcessId:null),FramesPerSecond:framesFresh?sample!.FramesPerSecond:null,FrameTimeMilliseconds:framesFresh?sample!.FrameTimeMilliseconds:null,CpuUsagePercent:fresh?sample!.CpuUsagePercent:null,GpuUsagePercent:fresh?sample!.GpuUsagePercent:null,RamUsageBytes:fresh?sample!.RamUsageBytes:null,GpuVramUsageBytes:fresh?sample!.GpuVramUsageBytes:null,CompletedCommandId:completedCommandId,CommandProtocolVersion:1,SystemProfileText:labels.Power,GamePriorityText:labels.Priority,GamePriorityWritable:performance.PriorityWritable(running?session!.TrackedProcessId:null,running?session!.TrackedProcessStartUtc:null));
    }
    internal async Task<PerformanceOverlayToggleResult> ToggleOverlayAsync(IPerformanceOverlayService rtss,bool gameRunning)
    {
        if(!shell.Preferences.PerformanceOverlayShortcut||!gameRunning)return new(false,"Atajo desactivado o sin juego activo.");
        if(shell.Preferences.Osd.Mode==OsdMode.Rtss)return await rtss.ToggleAsync(true,true,shell.Preferences.PerformanceOverlayHotkey);
        await ApplyAsync(new("osd",(shell.Preferences.Osd.Mode==OsdMode.Disabled).ToString()));
        return new(true,"Overlay SYNCORE alternado.");
    }
    internal async Task ApplyAsync(ControlCenterQuickCommand command)
    {
        try{performanceError=null;await ApplyCoreAsync(command);}
        finally{completedCommandId=command.RequestId;}
    }
    private async Task ApplyCoreAsync(ControlCenterQuickCommand command)
    {
        var settings=shell.Preferences.Osd;
        if(command.Key is "fps-limit" or "frequency" or "frequency-confirm" or "frequency-revert")
        {
            if(!int.TryParse(command.Value,out var rate))throw new InvalidOperationException("Valor de rendimiento inválido.");
            try{await GameRateService.Shared.ApplyAsync(command.Key,rate);await GameRateService.Shared.RefreshAsync(current());performanceError=null;}
            catch(TimeoutException ex){throw new InvalidOperationException(ex.Message,ex);}return;
        }
        if(command.Key=="dlss-enable"){var state=Capture();if(!state.DlssAvailable)return;if(state.GameProcessId is not {} pid||state.GameProcessStart is not {} started||!bool.TryParse(command.Value,out var enabled))return;await neuralService.SetEnabledAsync(pid,started,enabled);return;}
        if(command.Key is "system-profile" or "game-priority"){var state=Capture();if(state.GameProcessId is not {} pid||state.GameProcessStart is not {} started||!int.TryParse(command.Value,out var choice)||choice<0||choice>(command.Key=="system-profile"?1:4))throw new InvalidOperationException("No hay un proceso de juego confirmado.");await performance.ApplyAsync(command.Key,choice,pid,started);performanceError=null;return;}
        if(command.Key=="osd-position"&&int.TryParse(command.Value,out var position)&&Enum.IsDefined((OsdPosition)position)){settings.Position=(OsdPosition)position;await shell.SavePreferencesAsync();return;}
        if(command.Key=="osd-size"&&int.TryParse(command.Value,out var size)){settings.SizePercent=Math.Clamp(size,75,150);await shell.SavePreferencesAsync();return;}
        if(!bool.TryParse(command.Value,out var value))return;
        switch(command.Key)
        {
            case "gpu-temperature":settings.ShowGpuTemperature=value;break;case "cpu-temperature":settings.ShowCpuTemperature=value;break;
            case "osd":settings.Mode=value?(settings.Mode==OsdMode.Disabled?OsdMode.Own:settings.Mode):OsdMode.Disabled;break;
            case "fps":settings.ShowFps=value;break;case "frametime":settings.ShowFrameTime=value;break;case "cpu":settings.ShowCpu=value;break;case "gpu":settings.ShowGpu=value;break;case "ram":settings.ShowRam=value;break;case "vram":settings.ShowVram=value;break;default:return;
        }
        await shell.SavePreferencesAsync();
    }
}
internal static class ControlCenterDisplayFrequency
{
    [StructLayout(LayoutKind.Explicit,Size=220)]private struct DisplayMode{[FieldOffset(68)]public ushort Size;[FieldOffset(184)]public uint Frequency;}
    [DllImport("user32.dll",EntryPoint="EnumDisplaySettingsW",CharSet=CharSet.Unicode)]private static extern bool EnumDisplaySettings(string? device,int mode,ref DisplayMode settings);
    internal static string Read(){var mode=new DisplayMode{Size=220};return EnumDisplaySettings(null,-1,ref mode)&&mode.Frequency>1?$"{mode.Frequency} Hz · Principal":"No disponible";}
}
