using System.Reflection;

namespace SynCore.Core;

public static class AppVersionInfo
{
    private static readonly Assembly Assembly = typeof(AppVersionInfo).Assembly;
    private static readonly IReadOnlyDictionary<string, string> Metadata = Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().ToDictionary(value => value.Key, value => value.Value ?? "");

    public static string ProductVersion => Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    public static string Version => ProductVersion.Split('+')[0];
    public static string SourceCommit => ProductVersion.Contains('+') ? ProductVersion[(ProductVersion.IndexOf('+') + 1)..] : string.Empty;
    public static string Phase => Metadata.GetValueOrDefault("GameSyncHubPhase", "4.0");
    public static string PhaseTitle => Metadata.GetValueOrDefault("GameSyncHubPhaseTitle", "Ciclo automático validado");
    public static string HeaderLabel => $"v{Version}";
    public static string FooterLabel => $"v{Version}";
    public static string AboutTitle => $"{ProductIdentity.DisplayName} {Version}";
    public static string AboutDescription => "";
}
