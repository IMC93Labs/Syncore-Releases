using System.Diagnostics;
using System.IO;
using System.Text.Json;
using SynCore.ControllerVirtualization.Shared;
namespace SynCore.App.Services;
// Uses only the installed, protected helper. Never requests elevation or installs drivers.
internal sealed class CpuTemperatureBrokerSource:IDisposable
{
    private Process? helper;private DateTimeOffset retryAfter;
    internal double? Read()
    {
        if(DateTimeOffset.UtcNow<retryAfter)return null;
        try
        {
            if(helper is null)
            {
                var directory=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),ControllerVirtualizationPrivilegePolicy.BrokerService);
                var executable=Path.Combine(directory,"Client",ControllerVirtualizationPrivilegePolicy.HelperExecutable);
                if(!File.Exists(Path.Combine(directory,"Client","CpuTelemetry.version")))return null;
                var start=ControllerVirtualizationPrivilegePolicy.RuntimeStart(executable,Path.GetDirectoryName(executable)!);
                start.ArgumentList.Add("--cpu-telemetry");start.RedirectStandardInput=true;start.RedirectStandardOutput=true;
                start.Environment["DOTNET_ROOT_X64"]=Path.Combine(directory,"runtime");start.Environment["DOTNET_ROOT"]=Path.Combine(directory,"runtime");
                helper=Process.Start(start)??throw new IOException("CPU helper unavailable");
            }
            helper.StandardInput.WriteLine("read");helper.StandardInput.Flush();
            var line=helper.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(3)).GetAwaiter().GetResult();
            if(line is null||line.Length>2048)throw new IOException("CPU sample unavailable");
            return JsonSerializer.Deserialize<CpuTemperatureReading>(line)?.FreshValue(DateTimeOffset.UtcNow);
        }
        catch(Exception ex)when(ex is IOException or TimeoutException or InvalidOperationException or System.ComponentModel.Win32Exception or JsonException or UnauthorizedAccessException)
        {Stop();retryAfter=DateTimeOffset.UtcNow.AddSeconds(30);return null;}
    }
    internal void Stop()
    {
        var process=helper;helper=null;if(process is null)return;
        try{process.StandardInput.Close();if(!process.WaitForExit(750))process.Kill();}
        catch(Exception ex)when(ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException){}
        finally{process.Dispose();}
    }
    public void Dispose()=>Stop();
}
