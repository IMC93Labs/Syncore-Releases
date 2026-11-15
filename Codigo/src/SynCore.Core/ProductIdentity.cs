namespace SynCore.Core;

public static class ProductIdentity
{
    // Display/brand: may change without renaming persistent state.
    public const string DisplayName="SYNCORE";
    public const string Claim="ALL YOUR GAMES / SYNC";
    public const string Publisher="IMC93Labs";

    // Current internal/runtime identity. Structural namespaces remain deferred to M2-B.
    public const string InternalProductKey="SynCore";
    public const string ExecutableFileName="SynCore.exe";
    public const string AssemblyFileName="SynCore.dll";
    public const string DepsFileName="SynCore.deps.json";
    public const string RuntimeConfigFileName="SynCore.runtimeconfig.json";
}
