using System.Diagnostics;
using Xunit;

namespace SynCore.Infrastructure.Tests;

// Tests that need machine prerequisites are skipped (visibly) instead of failing when the prerequisite is absent.
internal static class EnvironmentProbe
{
    private static readonly Lazy<string?> dlss5=new(()=>
    {
        var directory=new DirectoryInfo(AppContext.BaseDirectory);
        while(directory is not null&&!Directory.Exists(Path.Combine(directory.FullName,"tools","Dlss5SwapperBackend")))directory=directory.Parent;
        if(directory is null)return "No se encontró tools/Dlss5SwapperBackend.";
        var backend=Path.Combine(directory.FullName,"tools","Dlss5SwapperBackend");
        return Directory.Exists(Path.Combine(backend,"node_modules","extract-zip"))?null:"Faltan las dependencias de Node del backend DLSS5: ejecuta `npm ci` en tools/Dlss5SwapperBackend.";
    });
    private static readonly Lazy<string?> junction=new(()=>
    {
        try
        {
            var root=Path.Combine(Path.GetTempPath(),"syncore-junction-probe-"+Guid.NewGuid().ToString("N"));var physical=Directory.CreateDirectory(Path.Combine(root,"physical")).FullName;var link=Path.Combine(root,"link");
            try
            {
                var info=new ProcessStartInfo("cmd.exe",$"/d /c mklink /J \"{link}\" \"{physical}\""){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
                using var process=Process.Start(info)!;process.StandardOutput.ReadToEnd();process.StandardError.ReadToEnd();if(!process.WaitForExit(5000)||process.ExitCode!=0)return "Este entorno no permite crear junctions.";
                Directory.CreateDirectory(Path.Combine(link,"child"));
                return Directory.Exists(Path.Combine(physical,"child"))?null:"En este entorno un junction no materializa los directorios creados a través de él.";
            }
            finally{try{Directory.Delete(link);}catch{}try{Directory.Delete(root,true);}catch{}}
        }
        catch(Exception ex){return "No se pudo comprobar el soporte de junctions: "+ex.Message;}
    });
    private static readonly Lazy<string?> releaseApp=new(()=>
    {
        var directory=new DirectoryInfo(AppContext.BaseDirectory);
        while(directory is not null&&!Directory.Exists(Path.Combine(directory.FullName,"src","SynCore.App")))directory=directory.Parent;
        return directory is not null&&File.Exists(Path.Combine(directory.FullName,"src/SynCore.App/bin/Release/net8.0-windows10.0.26100.0/win-x64/SynCore.exe"))?null:"Falta compilar SynCore.App en Release (win-x64).";
    });
    internal static string? ReleaseAppMissing=>releaseApp.Value;
    internal static string? Dlss5Missing=>dlss5.Value;
    internal static string? JunctionUnsupported=>junction.Value;
}

public sealed class Dlss5BackendFactAttribute:FactAttribute{public Dlss5BackendFactAttribute(){Skip=EnvironmentProbe.Dlss5Missing;}}
public sealed class Dlss5BackendTheoryAttribute:TheoryAttribute{public Dlss5BackendTheoryAttribute(){Skip=EnvironmentProbe.Dlss5Missing;}}
public sealed class JunctionFactAttribute:FactAttribute{public JunctionFactAttribute(){Skip=EnvironmentProbe.JunctionUnsupported;}}
public sealed class ReleaseAppFactAttribute:FactAttribute{public ReleaseAppFactAttribute(){Skip=EnvironmentProbe.ReleaseAppMissing;}}
