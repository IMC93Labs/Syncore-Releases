using System;
using System.IO;
using System.Text.Json;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
namespace SynCore.App.Services;
// Compiled only into the explicitly requested diagnostic Release.
internal sealed record DiagnosticOsdState(int Pid,DateTimeOffset Utc,string State,DateTimeOffset? MetricsUtc,double? Fps,double? FrameMs,double? WindowSeconds,int? LaunchPid=null,string? Configuration=null)
{
    internal static DiagnosticOsdState? Read(string path,int? pid,DateTimeOffset now)
    {
        try
        {
            using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            var value=JsonSerializer.Deserialize<DiagnosticOsdState>(stream,new JsonSerializerOptions{PropertyNameCaseInsensitive=true});
            if(value is null||pid is not >0||(value.Pid!=pid&&value.LaunchPid!=pid)||value.Utc>now.AddSeconds(1)||now-value.Utc>TimeSpan.FromSeconds(3)||value.State is not ("OFF" or "ACTIVANDO" or "ON" or "DESACTIVANDO" or "ERROR"))return null;
            if(value.Configuration is not (null or "ORIGINAL" or "CALIDAD MÁXIMA"))return null;
            var fresh=value.MetricsUtc is {} at&&at<=now.AddSeconds(1)&&now-at<=TimeSpan.FromSeconds(35)&&value.WindowSeconds is >0 and <=35;
            return value with {Fps=fresh&&value.Fps is >0 and <=2000?value.Fps:null,FrameMs=fresh&&value.FrameMs is >0 and <=1000?value.FrameMs:null};
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException){return null;}
    }
}
internal sealed class DiagnosticFrameSource(IOsdFrameTelemetrySource source,string path):IOsdFrameTelemetrySource
{
    private int[] targets=[];
    public Task StartAsync(IReadOnlyList<int> processIds,CancellationToken ct=default){targets=processIds.ToArray();return source.StartAsync(targets,ct);}
    public Task StopAsync(CancellationToken ct=default){targets=[];return source.StopAsync(ct);}
    public OsdFrameTelemetrySample Read(DateTimeOffset timestamp)
    {
        var state=targets.Select(pid=>DiagnosticOsdState.Read(path,pid,timestamp)).FirstOrDefault(value=>value is not null);
        var selected=state is not null?new[]{state.Pid}.Concat(targets).Distinct().ToArray():targets;
        source.StartAsync(selected).GetAwaiter().GetResult();
        return source.Read(timestamp);
    }
    public void Dispose()=>source.Dispose();
}
