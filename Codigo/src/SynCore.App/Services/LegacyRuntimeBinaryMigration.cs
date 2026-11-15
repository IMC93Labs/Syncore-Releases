using System.Diagnostics;
using System.IO;
using SynCore.Core;

namespace SynCore.App.Services;

internal static class LegacyRuntimeBinaryMigration
{
    internal const string CleanupArgument="--legacy-binary-cleanup";
    internal const string RelayPidArgument="--legacy-relay-pid";

    internal static bool IsLegacyRelay(string executable,string currentExecutable)
    {
        var legacy=Path.GetFullPath(executable);var current=Path.GetFullPath(currentExecutable);
        return Path.GetFileName(legacy).Equals(LegacyGameSyncHubCompatibility.LegacyExecutableFileName,StringComparison.OrdinalIgnoreCase)&&
            Path.GetFileName(current).Equals(ProductIdentity.ExecutableFileName,StringComparison.OrdinalIgnoreCase)&&
            string.Equals(Path.GetDirectoryName(legacy),Path.GetDirectoryName(current),StringComparison.OrdinalIgnoreCase);
    }

    internal static bool TryRelay(IReadOnlyList<string> args)
    {
        var legacy=Environment.ProcessPath;if(string.IsNullOrWhiteSpace(legacy))return false;
        var current=Path.Combine(Path.GetDirectoryName(legacy)!,ProductIdentity.ExecutableFileName);
        if(!IsLegacyRelay(legacy,current)||!File.Exists(current))return false;
        var start=new ProcessStartInfo(current){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(current)!};
        foreach(var arg in args)start.ArgumentList.Add(arg);
        start.ArgumentList.Add(CleanupArgument);start.ArgumentList.Add(legacy);
        start.ArgumentList.Add(RelayPidArgument);start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Process.Start(start)?.Dispose();return true;
    }

    internal static void Cleanup(IReadOnlyList<string> args)
    {
        var cleanup=ValueAfter(args,CleanupArgument);if(string.IsNullOrWhiteSpace(cleanup))return;
        var current=Environment.ProcessPath??string.Empty;
        if(!IsLegacyRelay(cleanup,current))throw new InvalidDataException("Ruta de relé legacy inválida.");
        var pidText=ValueAfter(args,RelayPidArgument);
        if(int.TryParse(pidText,out var pid)&&pid>0&&pid!=Environment.ProcessId)
            try{using var relay=Process.GetProcessById(pid);relay.WaitForExit(15000);}catch(ArgumentException){}
        for(var attempt=0;attempt<20&&File.Exists(cleanup);attempt++)
            try{File.Delete(cleanup);}catch(IOException)when(attempt<19){Thread.Sleep(100);}
        if(File.Exists(cleanup))throw new IOException("No se pudo retirar el relé temporal de la versión 1.x.");
    }

    private static string? ValueAfter(IReadOnlyList<string> args,string name)
    {for(var index=0;index+1<args.Count;index++)if(args[index].Equals(name,StringComparison.OrdinalIgnoreCase))return args[index+1];return null;}
}
