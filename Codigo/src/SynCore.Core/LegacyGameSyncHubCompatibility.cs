namespace SynCore.Core;

/// <summary>
/// Frozen identifiers consumed only to read, upgrade, or interoperate with legacy
/// Game Sync Hub 1.x installations. Keep until 1.x upgrade support is retired by
/// a dedicated, reversible migration release.
/// </summary>
public static class LegacyGameSyncHubCompatibility
{
    // AppPaths/SQLite/DPAPI: existing user state and encrypted credentials.
    public const string DataDirectoryName="GameSyncHub";
    public const string DatabaseFileName="gamesynchub.db";
    public const string DpapiEntropyPrefix="GameSyncHub";

    // Google Drive: existing roots, FileIds and private appProperties.
    public const string DriveManagedRootName="Game Sync Hub Server";
    public const string DriveCurrentRootName="SynCore Server";
    public const string DriveAppMarker="game-sync-hub";

    // Installer/updater: Inno upgrade identity and installed 1.x layout.
    public const string InnoAppId="{8B37C3E4-0A92-4D3A-AE8D-8DA8DC0BB127}";
    public const string InstallDirectoryName="Game Sync Hub";
    public const string LegacyExecutableFileName="GameSyncHub.exe";
    public const string LegacyAssemblyFileName="GameSyncHub.dll";
    public const string LegacyDepsFileName="GameSyncHub.deps.json";
    public const string LegacyRuntimeConfigFileName="GameSyncHub.runtimeconfig.json";
    public const string LegacyControllerHelperFileName="GameSyncHub.ControllerVirtualization.exe";
    public const string LegacyControllerBrokerFileName="GameSyncHub.ControllerDeviceBroker.dll";
    public const string SetupUpdateAssetPrefix="GameSyncHub-Setup-v";

    // Controller service/IPC: installed 1.x registrations and active clients.
    public const string ControllerBrokerServiceName="GameSyncHub.ControllerDeviceBroker";
    public const string ControllerBrokerPipeName="GameSyncHub.ControllerDeviceBroker.v1";
    public const int ControllerProtocolMagic=0x47534839;
}
