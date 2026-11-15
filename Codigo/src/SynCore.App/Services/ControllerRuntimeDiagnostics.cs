using System.IO;
using System.Text;

namespace SynCore.App.Services;

// Compact support trace for controller transitions and RTSS toggle outcomes.
// It never records paths, account names, window titles, save data, or input polling details.
internal static class ControllerRuntimeDiagnostics
{
    private static readonly object Gate=new();
    internal static string LogPath=>Environment.GetEnvironmentVariable("GSH_CONTROLLER_TIMING_LOG")??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"SynCore","Logs","controller-runtime-diagnostics.log");

    internal static void Write(string area,string message)
    {
        try
        {
            lock(Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                File.AppendAllText(LogPath,$"{DateTimeOffset.UtcNow:O}|{area}|{Sanitize(message)}{Environment.NewLine}",Encoding.UTF8);
            }
        }
        catch { }
    }

    private static string Sanitize(string value)=>value.Replace(Environment.UserName,"[USER]",StringComparison.OrdinalIgnoreCase).Replace('\r',' ').Replace('\n',' ');
}
