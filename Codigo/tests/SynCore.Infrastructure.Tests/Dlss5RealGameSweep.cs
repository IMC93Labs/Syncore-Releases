using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using SynCore.App.Services;
using Xunit;

namespace SynCore.Infrastructure.Tests;

// Manual harness: runs the real production path (prepare, launch, ON/OFF, restore) against one real game.
// SYNCORE_DLSS5_ATTACH=1 skips preparing/launching/killing: it attaches to a game the player already has running (in gameplay) and only toggles ON/OFF.
// It does nothing unless SYNCORE_DLSS5_REAL_GAME names an executable; SYNCORE_DLSS5_LOG names the report file.
public sealed class Dlss5RealGameSweep
{
    private static string Inventory(string dir)
    {
        var sb=new StringBuilder();
        foreach(var file in Directory.EnumerateFiles(dir,"*",SearchOption.AllDirectories).Where(f=>!f.EndsWith(".log",StringComparison.OrdinalIgnoreCase)&&!f.Contains("_DLSS5_Backup")).Order(StringComparer.OrdinalIgnoreCase))
        { var info=new FileInfo(file);sb.AppendLine(Path.GetRelativePath(dir,file)+"|"+info.Length); }
        return sb.ToString();
    }
    [Fact]
    public async Task RealGame()
    {
        var exe=Environment.GetEnvironmentVariable("SYNCORE_DLSS5_REAL_GAME");if(string.IsNullOrWhiteSpace(exe))return;
        var log=Environment.GetEnvironmentVariable("SYNCORE_DLSS5_LOG")!;void L(string m){File.AppendAllText(log,DateTime.Now.ToString("HH:mm:ss.fff")+" "+m+Environment.NewLine);}
        var dir=Path.GetDirectoryName(exe)!;L("exe="+exe);
        var attach=Environment.GetEnvironmentVariable("SYNCORE_DLSS5_ATTACH")=="1";
        var before=Inventory(dir);
        var backend=Dlss5SwapperBackend.Shared;
        if(!attach){
        var prepared=await backend.PrepareForLaunchAsync(exe);L("PrepareForLaunch="+prepared+" fase="+backend.PreparationPhase);
        if(backend.PreparationPhase!=Dlss5PreparationPhase.Ready){L("NO Ready -> abortado");return;}
        }
        using var game=attach?null:Process.Start(new ProcessStartInfo(exe){WorkingDirectory=dir,UseShellExecute=true});
        var name=Path.GetFileNameWithoutExtension(exe);
        try
        {
            if(!attach)await Task.Delay(TimeSpan.FromSeconds(8));
            Process? live=null;
            for(var i=0;i<90&&live is null;i++){live=Process.GetProcessesByName(name).FirstOrDefault(p=>!p.HasExited);if(live is null)await Task.Delay(1000);}
            if(live is null){L("el proceso no se encontró");return;}
            var pid=live.Id;var started=new DateTimeOffset(live.StartTime);L("pid="+pid);
            var service=Dlss5Service.Shared;Dlss5Status s=default!;var last="";
            for(var i=0;i<120;i++)
            {
                if(live.HasExited){L("el juego terminó solo (código "+live.ExitCode+")");return;}
                await service.RefreshAsync(pid,started);s=service.Capture(pid,started);
                var now=$"fase={s.Phase} '{s.Text}' disponible={s.Available}";if(now!=last){L($"t+{i*2}s {now}");last=now;}
                if(s.Available||s.Phase is Dlss5Phase.Error)break;await Task.Delay(2000);
            }
            L($"antes de activar: {s.Phase} '{s.Text}' disponible={s.Available}");
            if(s.Available)
            {
                await service.SetEnabledAsync(pid,started,true);
                for(var i=0;i<10;i++){await Task.Delay(3000);await service.RefreshAsync(pid,started);var c=service.Capture(pid,started);L($"ON +{(i+1)*3}s fase={c.Phase} activo={c.Active} describe='{service.Describe(pid,started)}'");if(c.Active||c.Phase==Dlss5Phase.Error)break;}
                await Task.Delay(TimeSpan.FromSeconds(20));await service.RefreshAsync(pid,started);var on=service.Capture(pid,started);L($"tras 20 s: fase={on.Phase} activo={on.Active} vivo={!live.HasExited} describe='{service.Describe(pid,started)}'");
                await service.SetEnabledAsync(pid,started,false);await service.RefreshAsync(pid,started);var off=service.Capture(pid,started);L($"OFF: fase={off.Phase} '{off.Text}' activo={off.Active}");
            }
            foreach(var feed in Directory.EnumerateFiles(dir,"dlss5-feed.log",SearchOption.AllDirectories).Take(1))
                try{using var fs=new FileStream(feed,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);using var sr=new StreamReader(fs);
                    foreach(var line in sr.ReadToEnd().Split('\n').Where(x=>Regex.IsMatch(x,"WARNING|ERROR|MISSING|failed|unsupported|multisampl",RegexOptions.IgnoreCase)).Distinct().Take(12))L("feeder: "+line.Trim()[..Math.Min(300,line.Trim().Length)]);}catch(Exception ex){L("log feeder ilegible: "+ex.Message);}
        }
        finally
        {
            if(!attach)try{foreach(var p in Process.GetProcessesByName(name))p.Kill(true);}catch{}
            if(!attach){
            await Task.Delay(4000);
            Dlss5Service.Shared.Observe(null,null);await Task.Delay(8000);await Dlss5Service.Shared.RefreshAsync(null,null);await Task.Delay(8000);
            var after=Inventory(dir);L("restaurado idéntico al original: "+(after==before));
            if(after!=before)L("diferencias: "+string.Join(", ",after.Split('\n').Except(before.Split('\n')).Concat(before.Split('\n').Except(after.Split('\n'))).Take(12)));
            }
        }
    }
}
