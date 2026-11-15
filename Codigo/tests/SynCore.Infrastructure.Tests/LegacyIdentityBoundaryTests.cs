using System.Text.RegularExpressions;
using SynCore.Core;
using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class LegacyIdentityBoundaryTests
{
    private static readonly string[] StructuralOrCompatibilityAllowlist=
    [
        "SynCore.App", "SynCore.Core", "SynCore.Infrastructure", "SynCore.LegacyImport",
        "GameSyncHub.Controller", "SynCore.Core.dll", "SynCore.Infrastructure.dll", "SynCore.LegacyImport.dll",
        "SynCoreTheme.xaml", "GameSyncHub_Test", "GameSyncHub.Agent",
        "GameSyncHub.UI", "GameSyncHub.SDK.", "GameSyncHubAgent", "GameSyncHub_AntiUAC", @"GameSyncHub\",
        "GameSyncHub-Releases", "GameSyncHub/", "GameSyncHub;V", "GameSyncHub_",
        "GameSyncHub-Demo-Device", "GameSyncHub-Setup-", "GameSyncHub-win-", "GameSyncHubPhase",
        "GameSyncHubVersion", "GameSyncHubCompatibility", "GameSyncHub", "gamesynchub.db", "gamesynchub-",
        "gamesynchub_pre_", ".gamesynchub-profile"
    ];

    [Fact]
    public void CurrentProductAndVisibleSourceContainNoLegacyBrand()
    {
        Assert.Equal("SYNCORE",ProductIdentity.DisplayName);
        Assert.Equal("SynCore",ProductIdentity.InternalProductKey);
        Assert.Equal("SynCore.exe",ProductIdentity.ExecutableFileName);
        var source=Path.Combine(RepositoryRoot(),"Codigo","src");
        var boundary=Path.GetFullPath(Path.Combine(source,"SynCore.Core","LegacyGameSyncHubCompatibility.cs"));
        foreach(var file in Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories).Where(IsSourceText))
        {
            if(Path.GetFullPath(file)==boundary)continue;
            var sourceText=File.ReadAllText(file);
            Assert.DoesNotContain("Game Sync Hub",sourceText);
            foreach(Match match in Regex.Matches(sourceText,"(?:GameSyncHub|gamesynchub)[^\\\"'\\r\\n< ]*"))
                Assert.True(StructuralOrCompatibilityAllowlist.Any(value=>value=="GameSyncHub"
                    ? match.Value.Equals(value,StringComparison.Ordinal)
                    : match.Value.StartsWith(value,StringComparison.Ordinal)),
                    $"Legacy identity outside allowlist: {Path.GetRelativePath(source,file)} => {match.Value}");
        }
    }

    [Fact]
    public void CurrentCodeIdentityContainsNoLegacyNamespaceOrAssemblyContract()
    {
        var codigo=Path.Combine(RepositoryRoot(),"Codigo");
        var roots=new[]{Path.Combine(codigo,"src"),Path.Combine(codigo,"tests"),Path.Combine(codigo,"tools")};
        var thisFile=Path.GetFullPath(Path.Combine(codigo,"tests","SynCore.Infrastructure.Tests",nameof(LegacyIdentityBoundaryTests)+".cs"));
        var forbidden=new[]{@"\bnamespace\s+GameSyncHub(?:\.|\b)",@"\busing\s+GameSyncHub\.","x:Class=\"GameSyncHub.","clr-namespace:GameSyncHub.","<AssemblyName>GameSyncHub.","<RootNamespace>GameSyncHub."};
        foreach(var file in roots.SelectMany(root=>Directory.EnumerateFiles(root,"*",SearchOption.AllDirectories)).Where(IsIdentitySource))
        {
            if(Path.GetFullPath(file)==thisFile)continue;
            var text=File.ReadAllText(file);
            Assert.False(forbidden.Any(pattern=>Regex.IsMatch(text,pattern)),$"Legacy code identity: {Path.GetRelativePath(codigo,file)}");
        }
    }

    [Fact]
    public void CurrentRepositoryPathsContainNoLegacyProductIdentity()
    {
        var codigo=Path.Combine(RepositoryRoot(),"Codigo");
        Assert.False(Directory.EnumerateDirectories(Path.Combine(codigo,"src"),"GameSyncHub.*",SearchOption.TopDirectoryOnly).Any());
        Assert.False(Directory.EnumerateDirectories(Path.Combine(codigo,"tests"),"GameSyncHub.*",SearchOption.TopDirectoryOnly).Any());
        Assert.DoesNotContain(new[]{"src","tests","tools"}.SelectMany(root=>Directory.EnumerateFiles(Path.Combine(codigo,root),"GameSyncHub.*.csproj",SearchOption.AllDirectories)),
            path=>!path.Contains($"{Path.DirectorySeparatorChar}Legacy{Path.DirectorySeparatorChar}",StringComparison.OrdinalIgnoreCase));
        Assert.False(File.Exists(Path.Combine(codigo,"GameSyncHub.sln")));
        Assert.False(File.Exists(Path.Combine(codigo,"installer","GameSyncHub.iss")));
    }

    [Fact]
    public void InstallerPresentsSynCoreAndKeepsOnlyUpgradeCompatibility()
    {
        var installer=File.ReadAllText(Path.Combine(RepositoryRoot(),"Codigo","installer","SynCore.iss"));
        Assert.Contains("AppName=SYNCORE",installer);
        Assert.Contains("Name: \"{autodesktop}\\SYNCORE\"",installer);
        Assert.Contains("Name: \"{autoprograms}\\SYNCORE\"",installer);
        Assert.Contains("Filename: \"{app}\\SynCore.exe\"",installer);
        Assert.Contains(LegacyGameSyncHubCompatibility.InnoAppId.Trim('{','}'),installer);
    }

    private static bool IsSourceText(string path)=>path.EndsWith(".cs",StringComparison.OrdinalIgnoreCase)||path.EndsWith(".xaml",StringComparison.OrdinalIgnoreCase);
    private static bool IsIdentitySource(string path)=>IsSourceText(path)||path.EndsWith(".csproj",StringComparison.OrdinalIgnoreCase);
    private static string RepositoryRoot()=>Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../.."));
}
