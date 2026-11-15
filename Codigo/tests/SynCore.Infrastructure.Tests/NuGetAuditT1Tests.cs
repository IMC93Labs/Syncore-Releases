using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class NuGetAuditT1Tests
{
    [Fact]
    public void NormalBuildAndRepositoryScriptsKeepNuGetAuditEnabled()
    {
        var codigo=CodigoRoot();
        Assert.Contains("<NuGetAudit>true</NuGetAudit>",File.ReadAllText(Path.Combine(codigo,"Directory.Build.props")));
        var disabled=new[]{Path.Combine(codigo,"Directory.Build.props")}
            .Concat(Directory.EnumerateFiles(Path.Combine(codigo,"scripts"),"*.ps1",SearchOption.AllDirectories))
            .Concat(Directory.EnumerateFiles(Path.Combine(codigo,"src"),"*.csproj",SearchOption.AllDirectories))
            .Concat(Directory.EnumerateFiles(Path.Combine(codigo,"tests"),"*.csproj",SearchOption.AllDirectories))
            .Concat(Directory.EnumerateFiles(Path.Combine(codigo,"tools"),"*.csproj",SearchOption.AllDirectories))
            .Where(path=>File.ReadAllText(path).Contains("NuGetAudit=false",StringComparison.OrdinalIgnoreCase)||File.ReadAllText(path).Contains("<NuGetAudit>false</NuGetAudit>",StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.Empty(disabled);
    }

    private static string CodigoRoot()
    {
        var current=new DirectoryInfo(AppContext.BaseDirectory);
        while(current is not null&&!File.Exists(Path.Combine(current.FullName,"SynCore.sln")))current=current.Parent;
        return current?.FullName??throw new DirectoryNotFoundException("No se encontró Codigo.");
    }
}
