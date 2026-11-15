# SYNCORE 2.0 compatibility contract

## Current identity

The current product identity is **SYNCORE** (`SynCore` for internal identifiers). Window titles, About, notifications, diagnostics shown to users, installer labels, and shortcuts must not present “Game Sync Hub” as the current brand.

## Legacy Game Sync Hub 1.x boundary

`LegacyGameSyncHubCompatibility` is the source of truth for frozen 1.x identifiers used by AppPaths/SQLite, DPAPI, Google Drive, and installer/updater compatibility. They remain only to read existing state and perform a safe 1.x → 2.0 upgrade. They may be removed only by a dedicated, reversible migration release after 1.x upgrade support is retired.

- Inno `AppId` `{8B37C3E4-0A92-4D3A-AE8D-8DA8DC0BB127}`: installer upgrade identity.
- `%LocalAppData%\GameSyncHub`, `%ProgramData%\GameSyncHub.ControllerDeviceBroker`, and `gamesynchub.db`: existing user and broker state.
- Drive root `Game Sync Hub Server`, existing FileIds, and `gsh*` private properties: cloud interoperability.
- DPAPI entropy `GameSyncHub|<purpose>|v1`: decrypt existing credentials.
- Service, pipe, mutex, event, scheduled-task, updater, and executable names containing `GameSyncHub`: installed 1.x interoperability.
- Existing `GameId`, deterministic `SaveSetId`, `DeviceId`, journals, recovery records, commits, packages, and operations: data identity.

`ControllerVirtualizationPrivilegePolicy` remains the protocol-specific compatibility boundary because it is source-linked into the helper and broker without a Core dependency.

## M2 — structural rename (deferred before RC)

The initial inventory found 4,218 matches in 676 versioned files. Renaming namespaces, projects, assemblies, pack URIs, and `GameSyncHub.exe` affects more than 25 production files and crosses updater/controller contracts, so M1 deliberately does not perform it. M2 must cover, in separate commits:

1. namespaces, project/assembly names, solution paths, and WPF pack URIs;
2. `GameSyncHub.exe` → `SynCore.exe` with 1.x upgrade/shim handling;
3. updater assets, self-update transactions, official install-path detection, and release repository contracts;
4. controller helper/broker binary names while retaining compatible service/pipe/protocol IDs;
5. repository physical names after runtime compatibility is proven.
