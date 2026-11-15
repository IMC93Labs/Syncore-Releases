using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace SynCore.App.Services;

internal enum Dlss5RuntimeStatus { Prepared, Off, Activating, Active, Deactivating, Failed }
internal interface IDlss5SessionInspector
{
    bool Running(Dlss5Session session);
    bool ComponentsLoaded(Dlss5Session session,Dlss5Recipe recipe);
    bool ControlLoaded(Dlss5Session session,Dlss5Recipe recipe)=>ComponentsLoaded(session,recipe);
    (string Consumer,string Feeder)? Logs(Dlss5Session session)=>null;
    string? ConsumerExecutable(Dlss5Session session)=>null;
}
// Evidence is supplied by the hash-pinned addon inside the renderer, validated
// by the existing backend's nonce/session/component contract. No foreign VM access.
internal sealed class BridgeDlss5SessionInspector:IDlss5SessionInspector
{
    private Dlss5Session? bound;private DateTimeOffset received;private JsonElement report;
    internal bool Update(Dlss5Session session,JsonElement live)
    {
        bound=null;
        if(!live.TryGetProperty("sessionVerified",out var verified)||!verified.GetBoolean()||!live.TryGetProperty("session",out var value)||value.ValueKind!=JsonValueKind.Object)return false;
        if(value.GetProperty("pid").GetInt32()!=session.Pid||Math.Abs(value.GetProperty("startedUnixMs").GetInt64()-session.Started.ToUnixTimeMilliseconds())>1000||
            !string.Equals(value.GetProperty("executable").GetString(),session.Executable,StringComparison.OrdinalIgnoreCase))return false;
        if(value.TryGetProperty("transport",out var host)&&
           (host.GetProperty("parentPid").GetInt32()!=session.Pid||host.GetProperty("pid").GetInt32()==session.Pid||
            host.GetProperty("startedUnixMs").GetInt64()<session.Started.ToUnixTimeMilliseconds()-1000||
            !string.Equals(host.GetProperty("executable").GetString(),Path.Combine(Path.GetDirectoryName(session.Executable)!,"host64","dlss5-feed-host64.exe"),StringComparison.OrdinalIgnoreCase)))return false;
        report=value.Clone();received=DateTimeOffset.UtcNow;bound=session;return true;
    }
    public bool Running(Dlss5Session session)=>bound==session&&DateTimeOffset.UtcNow-received<TimeSpan.FromSeconds(3);
    private bool Loaded(Dlss5Session session,Dlss5Recipe recipe,bool runtime)
    {
        if(!Running(session))return false;
        var control=recipe.Components.SelectMany(c=>c.Files).SingleOrDefault(f=>f.Target=="dlss5-feed.addon64"||f.Target=="syncore-renodx-control.addon64");
        if(control is null)return false;
        var required=new[]{("renodx-dlss5.addon64",recipe.ConsumerHash),(control.Target,control.Sha256),("nvngx_dlssnr.dll",recipe.RuntimeHash)};
        return required.Where(r=>runtime||r.Item1!="nvngx_dlssnr.dll").All(r=>report.GetProperty("components").EnumerateArray().Any(c=>c.GetProperty("name").GetString()==r.Item1&&
            string.Equals(c.GetProperty("sha256").GetString(),r.Item2,StringComparison.OrdinalIgnoreCase)&&
            string.Equals(c.GetProperty("path").GetString(),Path.Combine(Path.GetDirectoryName(ConsumerExecutable(session)??session.Executable)!,r.Item1),StringComparison.OrdinalIgnoreCase)));
    }
    public bool ComponentsLoaded(Dlss5Session session,Dlss5Recipe recipe)=>Loaded(session,recipe,true);
    public bool ControlLoaded(Dlss5Session session,Dlss5Recipe recipe)=>Loaded(session,recipe,false);
    public (string Consumer,string Feeder)? Logs(Dlss5Session session)=>Running(session)?(report.GetProperty("consumerLog").GetString()!,report.GetProperty("feederLog").GetString()!):null;
    public string? ConsumerExecutable(Dlss5Session session)=>Running(session)&&report.TryGetProperty("transport",out var host)?host.GetProperty("executable").GetString():null;
}
internal sealed class WindowsDlss5SessionInspector:IDlss5SessionInspector
{
    public bool Running(Dlss5Session session)
    {
        try{using var p=Process.GetProcessById(session.Pid);return !p.HasExited&&Math.Abs((p.StartTime.ToUniversalTime()-session.Started.UtcDateTime).TotalSeconds)<1&&
            string.Equals(p.MainModule?.FileName,session.Executable,StringComparison.OrdinalIgnoreCase);}catch{return false;}
    }
    public bool ComponentsLoaded(Dlss5Session session,Dlss5Recipe recipe)
        =>ComponentsLoaded(session,recipe,true);
    public bool ControlLoaded(Dlss5Session session,Dlss5Recipe recipe)=>ComponentsLoaded(session,recipe,false);
    private bool ComponentsLoaded(Dlss5Session session,Dlss5Recipe recipe,bool requireRuntime)
    {
        if(!Running(session))return false;
        try
        {
            var root=Path.GetDirectoryName(session.Executable)!;
            using var p=Process.GetProcessById(session.Pid);
            var feeder=recipe.Components.SelectMany(c=>c.Files).SingleOrDefault(f=>f.Target=="dlss5-feed.addon64");var bridge=recipe.Components.SelectMany(c=>c.Files).SingleOrDefault(f=>f.Target=="syncore-renodx-control.addon64");if(feeder is null&&bridge is null)return false;
            var required=new[]{("nvngx_dlssnr.dll",recipe.RuntimeHash),("renodx-dlss5.addon64",recipe.ConsumerHash),(feeder?.Target??bridge!.Target,feeder?.Sha256??bridge!.Sha256)};
            return required.Where(r=>requireRuntime||r.Item1!="nvngx_dlssnr.dll").All(r=>p.Modules.Cast<ProcessModule>().Any(m=>m.FileName.Equals(Path.Combine(root,r.Item1),StringComparison.OrdinalIgnoreCase)&&
                (r.Item2 is null||Dlss5GameAnalyzer.Hash(m.FileName).Equals(r.Item2,StringComparison.OrdinalIgnoreCase))));
        }catch{return false;}
    }
}
internal sealed class Dlss5RuntimeMonitor(Dlss5Session session,Dlss5Gpu gpu,Dlss5Recipe recipe,string api,IDlss5SessionInspector inspector,bool native=false,bool companion=false)
{
    private DateTimeOffset commandAt=session.Started;private bool requested;private long evaluations,submitted,frames;private bool created,ready,engaged,failed;
    private DateTimeOffset nrAt,framesAt,ackAt,createdAt,lastOffAt,nativeZeroWindowAt;private int acknowledged=-1;private long inlineCount,offControlSerial;private DateTimeOffset nativeOffControlAt;private bool inlineEvidence;
    internal Dlss5RuntimeStatus Status{get;private set;}=Dlss5RuntimeStatus.Prepared;
    internal void Command(bool enabled){offControlSerial=0;nativeOffControlAt=default;requested=enabled;commandAt=DateTimeOffset.UtcNow;inlineEvidence=false;engaged=false;failed=false;Status=enabled?Dlss5RuntimeStatus.Activating:Dlss5RuntimeStatus.Deactivating;}
    internal void ControlReadback(bool enabled,long serial=0)
    {
        if(!(native||companion))return;
        // Two distinct authenticated renderer reports of the original callback
        // confirm scheduling is OFF, without waiting for a 30-second statistics
        // window. This does not claim that already submitted GPU work is idle.
        if(!enabled&&native&&!requested&&serial>0)
        {
            if(offControlSerial>0&&serial>offControlSerial&&nativeOffControlAt==default)nativeOffControlAt=DateTimeOffset.UtcNow;
            else if(offControlSerial==0)offControlSerial=serial;
        }
        if(enabled){offControlSerial=0;nativeOffControlAt=default;}
        acknowledged=enabled?2:0;ackAt=DateTimeOffset.UtcNow;if(!enabled)lastOffAt=ackAt;
    }
    internal Dlss5Evidence? Read()
    {
        if(!(requested?inspector.ComponentsLoaded(session,recipe):inspector.ControlLoaded(session,recipe))){Status=inspector.Running(session)?Dlss5RuntimeStatus.Prepared:Dlss5RuntimeStatus.Failed;return null;}
        if(inspector.Logs(session) is {} relayed)
        {
            var header=relayed.Consumer.Split('\n')[0];
            if(Time(header)<session.Started||!header.Contains("into '"+(inspector.ConsumerExecutable(session)??session.Executable)+"'",StringComparison.OrdinalIgnoreCase))return null;
            var feed=relayed.Feeder.Split('\n');
            if(!native&&(feed.Length<2||Time(feed[0])<session.Started||!feed[1].Trim().EndsWith("host: "+session.Executable,StringComparison.OrdinalIgnoreCase)))return null;
            Consume(relayed.Consumer,native?"":relayed.Feeder);
        }
        else
        {
        var root=Path.GetDirectoryName(session.Executable)!;
        var consumer=Directory.EnumerateFiles(root,"ReShade.log*").Where(f=>Regex.IsMatch(Path.GetFileName(f),@"^ReShade\.log\d*$")&&OwnLog(f)).SingleOrDefault();
        var feeder=Path.Combine(root,"dlss5-feed.log");if(consumer is null||(!native&&!OwnFeederLog(feeder)))return null;
        Consume(ReadBounded(consumer),native?"":ReadBounded(feeder));
        }
        if(failed){Status=Dlss5RuntimeStatus.Failed;return null;}
        bool off=acknowledged==0&&ackAt>=commandAt&&(!native||!created||nativeZeroWindowAt>=commandAt||(nativeOffControlAt>=commandAt&&nrAt<=nativeOffControlAt));
        bool on=requested&&acknowledged==2&&ackAt>=commandAt&&created&&ready&&engaged&&evaluations>0&&
            (native?inlineEvidence||submitted>0:submitted>0&&frames>0&&framesAt>=createdAt)&&nrAt>=createdAt&&nrAt>=commandAt;
        Status=off?Dlss5RuntimeStatus.Off:on?Dlss5RuntimeStatus.Active:requested?Dlss5RuntimeStatus.Activating:Dlss5RuntimeStatus.Deactivating;
        // Evidence counters describe the active run, not an earlier activation.
        return new(session.Pid,session.Started,gpu.Luid,recipe.RuntimeHash,api,created,ready,on?evaluations:0,on?submitted:0,on,off,
            off?(native&&created?(nativeOffControlAt>=commandAt?nativeOffControlAt:nativeZeroWindowAt):ackAt):nrAt);
    }
    private bool OwnLog(string file)
    {
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);using var reader=new StreamReader(stream);
        var header=reader.ReadLine()??"";
        return Time(header)>=session.Started&&header.Contains("into '"+session.Executable+"'",StringComparison.OrdinalIgnoreCase);
    }
    private bool OwnFeederLog(string file)
    {
        if(!File.Exists(file))return false;
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);using var reader=new StreamReader(stream);
        var header=reader.ReadLine()??"";var host=reader.ReadLine()??"";
        return Time(header)>=session.Started&&host.Trim().EndsWith("host: "+session.Executable,StringComparison.OrdinalIgnoreCase);
    }
    private static string ReadBounded(string path)
    {
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);using var reader=new StreamReader(stream);
        char[] head=new char[32768];int count=reader.ReadBlock(head,0,head.Length);var text=new string(head,0,count);
        if(stream.Length>65536){stream.Position=Math.Max(0,stream.Length-65536);reader.DiscardBufferedData();text+="\n"+reader.ReadToEnd();}
        else text+=reader.ReadToEnd();return text;
    }
    private void Consume(string consumer,string feeder)
    {
        foreach(var line in consumer.Split('\n'))
        {
            var at=Time(line);if(at<session.Started)continue;
            if(line.Contains("feature 18 created via the signed snippet",StringComparison.Ordinal)&&at>createdAt)
            {created=true;createdAt=at;engaged=false;evaluations=0;submitted=0;inlineCount=0;if(native)ready=false;}
            var inline=Regex.Match(line,@"inline feature 18 evaluation succeeded \(count=(\d+),");
            if(inline.Success&&created&&at>=createdAt)
            {
                var count=long.Parse(inline.Groups[1].Value,CultureInfo.InvariantCulture);
                if(count>inlineCount){inlineCount=count;if(at>=commandAt){inlineEvidence=true;engaged=true;evaluations=count;nrAt=at;if(native)ready=true;}}
            }
            var window=Regex.Match(line,@"telemetry .*?win=([\d.]+)s.*?nr\[evals=(\d+)");
            // A window may span the command if its entire earlier portion was
            // confirmed OFF in this session. Otherwise it could contain old ON frames.
            var windowStart=window.Success?at.AddSeconds(-double.Parse(window.Groups[1].Value,CultureInfo.InvariantCulture)):DateTimeOffset.MinValue;
            if(native&&window.Success&&acknowledged==0&&at>=ackAt&&windowStart>=commandAt&&double.Parse(window.Groups[1].Value,CultureInfo.InvariantCulture)>0&&window.Groups[2].Value=="0")nativeZeroWindowAt=at;
            // Inline success messages are sparse across feature recreation. A
            // fresh window with real NR evaluations and a live feature also proves readiness.
            if(window.Success&&created&&(!native||ready||Regex.IsMatch(line,@"\bfeatures=[1-9]\d*\b"))&&at>=createdAt&&at>=commandAt&&at>=nrAt&&
               (windowStart>=commandAt || (lastOffAt>=session.Started&&lastOffAt<commandAt&&windowStart>=lastOffAt))&&
               long.Parse(window.Groups[2].Value,CultureInfo.InvariantCulture)>0)
            {inlineEvidence=true;engaged=true;evaluations=Math.Max(evaluations,long.Parse(window.Groups[2].Value,CultureInfo.InvariantCulture));nrAt=at;if(native)ready=true;}
            if(line.Contains("NR-VERDICT",StringComparison.Ordinal)&&at>=nrAt)
            {
                var m=Regex.Match(line,@"state=(\S+).*? evals=(\d+).*? submitted=(\d+)");
                if(m.Success){nrAt=at;engaged=m.Groups[1].Value=="ENGAGED";evaluations=long.Parse(m.Groups[2].Value,CultureInfo.InvariantCulture);submitted=long.Parse(m.Groups[3].Value,CultureInfo.InvariantCulture);if(native&&engaged){ready=true;frames=submitted;framesAt=at;}}
            }
            if(at>=commandAt&&Regex.IsMatch(line,@"(?:feature 18|NR-VERDICT|inline NR).*?(?:FAILED|exception|fault|failed)",RegexOptions.IgnoreCase))failed=true;
        }
        foreach(var line in feeder.Split('\n'))
        {
            var at=Time(line);if(at<session.Started)continue;
            var ack=Regex.Match(line,companion?@"config: enabled=1 mode=([012])\b":@"config: enabled=1 mode=([02])\b");if(ack.Success&&at>=ackAt){var next=int.Parse(ack.Groups[1].Value);if(companion&&next==1)next=0;if(next==0&&acknowledged!=0)lastOffAt=at;acknowledged=next;ackAt=at;}
            if(line.Contains("feature ready:",StringComparison.Ordinal))ready=true;
            var delivered=Regex.Match(line,companion?@"\[feed32\] frame (\d+) delivered":@"\[feed\] frame (\d+) delivered");if(delivered.Success&&at>=framesAt){frames=long.Parse(delivered.Groups[1].Value,CultureInfo.InvariantCulture);framesAt=at;}
            if(at>=commandAt&&Regex.IsMatch(line,@"(?:evaluate|CreateFeature).*?(?:failed|exception|crashed)",RegexOptions.IgnoreCase))failed=true;
        }
        // Current pinned consumer reports successful NR evaluations, not NR-VERDICT.
        // Count only actual feeder deliveries after this command and feature creation.
        if(inlineEvidence&&framesAt>=commandAt&&framesAt>=createdAt)submitted=frames;
        if(companion&&inlineEvidence&&submitted>0)ready=true;
        // Native has no Feeder delivery counter. Successful inline evaluation is
        // real processing, but is deliberately not reported as a presented frame.
        if(native&&inlineEvidence)ready=true;
    }
    private static DateTimeOffset Time(string line)
    {
        var m=Regex.Match(line,@"^(\d{2}):(\d{2}):(\d{2})[:.](\d{3})");
        if(!m.Success)return DateTimeOffset.MinValue;
        var local=DateTime.Today.AddHours(int.Parse(m.Groups[1].Value)).AddMinutes(int.Parse(m.Groups[2].Value)).AddSeconds(int.Parse(m.Groups[3].Value)).AddMilliseconds(int.Parse(m.Groups[4].Value));
        if(local>DateTime.Now.AddSeconds(1))local=local.AddDays(-1);return new DateTimeOffset(local);
    }
}
