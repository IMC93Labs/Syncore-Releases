using System.IO;
using System.Text;
using System.Diagnostics;

namespace SynCore.App.Services;

// Sparse process-lifecycle evidence for native-crash diagnosis. It intentionally
// records transitions only; controller polling and user data are never logged.
internal static class RuntimeLifecycleDiagnostics
{
    private static readonly object Gate=new();
    private static readonly string SessionId=Guid.NewGuid().ToString("N");
    internal static string LogPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SynCore","Logs","runtime-lifecycle-diagnostics.log");
    internal static bool CandidateDiagnosticsEnabled { get; set; }
    internal static string CandidateLogPath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SynCore","Logs","candidate-crash-diagnostics.log");

    internal static void Candidate(string stage)
    {
        if(!CandidateDiagnosticsEnabled)return;
        Append(CandidateLogPath,stage);
    }

    internal static void Fatal(string area,object? error)
    {
        var current=error as Exception;
        var parts=new List<string>();
        for(var depth=0;current is not null&&depth<4;depth++,current=current.InnerException)
        {
            var method=new StackTrace(current,false).GetFrame(0)?.GetMethod();
            parts.Add($"{current.GetType().FullName}:0x{current.HResult:X8}:{method?.DeclaringType?.FullName}.{method?.Name}");
        }
        var detail=parts.Count==0?error?.GetType().FullName??"unknown":string.Join(" <- ",parts);
        Write(area,detail);
        if(CandidateDiagnosticsEnabled)Append(CandidateLogPath,area+"|"+detail);
    }

    internal static void Write(string area,string message)
    {
        Append(LogPath,area+"|"+Sanitize(message));
    }

    private static void Append(string path,string message)
    {
        try
        {
            lock(Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.AppendAllText(path,$"{DateTimeOffset.UtcNow:O}|pid={Environment.ProcessId}|session={SessionId}|{message}{Environment.NewLine}",Encoding.UTF8);
            }
        }
        catch { }
    }

    private static string Sanitize(string value)=>value.Replace(Environment.UserName,"[USER]",StringComparison.OrdinalIgnoreCase).Replace('\r',' ').Replace('\n',' ');
}
