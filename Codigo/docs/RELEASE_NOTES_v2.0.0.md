# SYNCORE v2.0.0 — Stable Release

SYNCORE 2.0 replaces Game Sync Hub 1.1 with a game library and verified save protection for Windows 10/11 x64. Existing releases remain available in the release history.

- Configure and launch games from the Library; use console mode and gamepad navigation. Optional controller virtualization includes the official HidHide installer and may require a restart.
- Protect each game's selected save folder through a verified local cache and NTFS junction. Review local and remote differences before choosing which version to use or preserving both.
- Keep Google Drive `Current`, `Previous`, recoverable history, imported saves, and manual recovery. Recover a library on another PC or after reinstalling Windows.
- Repair eligible broken legacy junctions from a verified `Current` package after explicit confirmation. Operations are journaled and resumable; technical backups are removed only when verified redundant.
- Receive stable updates from the official Syncore-Releases repository. Setup and update metadata are checked by version, size, SHA-256, and source commit.

Install with `SynCore-Setup-v2.0.0.exe`. Windows 10/11 x64 and a local NTFS volume are required for junction protection. The app runtime and broker are included. Controller virtualization is optional and uses the bundled HidHide installer plus HIDMaestro preparation. Existing 1.x installations can be upgraded manually while retaining compatible data. Google Drive requires the user's own OAuth Desktop App configuration; no account is bundled.

---

# SYNCORE v2.0.0 — Versión estable

SYNCORE 2.0 sustituye a Game Sync Hub 1.1 con una biblioteca de juegos y protección verificada de partidas para Windows 10/11 x64. Las versiones anteriores permanecen en el historial de publicaciones.

- Configura e inicia juegos desde Biblioteca; utiliza el modo consola y la navegación con mando. La virtualización opcional incluye el instalador oficial de HidHide y puede requerir reiniciar.
- Protege la carpeta de partidas elegida mediante una caché local verificada y un junction NTFS. Compara las versiones locales y remotas antes de elegir una o conservar ambas.
- Conserva `Current`, `Previous`, historial recuperable, partidas importadas y recuperación manual en Google Drive. Recupera la biblioteca en otro PC o tras reinstalar Windows.
- Repara enlaces antiguos rotos acreditados desde un paquete `Current` verificado y con confirmación explícita. Las operaciones tienen journal y pueden reanudarse; los respaldos técnicos solo se retiran cuando se demuestra que son redundantes.
- Recibe actualizaciones estables del repositorio oficial Syncore-Releases. Se verifican versión, tamaño, SHA-256 y commit de origen del instalador y sus metadatos.

Instala con `SynCore-Setup-v2.0.0.exe`. Se requieren Windows 10/11 x64 y un volumen NTFS local para proteger mediante junctions. Se incluyen el runtime y el broker. La virtualización del mando es opcional y utiliza el instalador de HidHide incluido y la preparación de HIDMaestro. Las instalaciones 1.x pueden actualizarse manualmente conservando los datos compatibles. Google Drive requiere la configuración OAuth Desktop App del usuario; no se incluye ninguna cuenta.
