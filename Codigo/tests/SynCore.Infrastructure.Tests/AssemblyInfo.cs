using Xunit;
using System.Runtime.CompilerServices;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

internal static class TestProfileIsolation
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        // A fresh process-local root prevents accidental default AppPaths from
        // opening the real profile, even when dotnet test is invoked directly.
        var root=Path.Combine(@"C:\GameSyncHub_Test", "Infrastructure", Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("GAMESYNCHUB_TEST_MODE", "1");
        Environment.SetEnvironmentVariable("GAMESYNCHUB_DATA_ROOT", root);
        Environment.SetEnvironmentVariable("GSH_GOOGLE_CREDENTIALS_DIR", Path.Combine(root,"Credentials"));
    }
}
