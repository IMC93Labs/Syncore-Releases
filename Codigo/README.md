# SYNCORE 2.0.0

SYNCORE is a Windows game library and save protection application. It launches configured games, keeps verified local save copies, and supports Google Drive recovery on another PC or after reinstalling Windows.

## Features

- Game library, executable configuration, launch and play-session tracking.
- Console mode with gamepad navigation and optional controller features. Controller virtualization uses the bundled device broker and requires compatible Windows device support.
- Per-game save folder configuration. On supported local NTFS volumes, SYNCORE uses a protected cache and a junction at the game's save location.
- Google Drive `Current`, `Previous`, and recoverable history; manual recovery and imported saves.
- Read-only comparison before resolving local and remote differences, with an option to preserve both versions.
- Verified recovery from `Current` for eligible broken legacy junctions, with explicit confirmation and resumable operations.
- Hash and identity checks before promotion or cleanup. Redundant technical backups are removed only after verification; unique or uncertain data is kept.
- Stable setup updates from [Syncore-Releases](https://github.com/IMC93Labs/Syncore-Releases), with manifest and installer verification.

## Requirements and setup

Windows 10/11 x64 is required. Junction protection requires a local NTFS volume and suitable permissions. The official setup asset is `SynCore-Setup-v2.0.0.exe`; existing 1.x installations and data remain compatible with manual upgrade. The installer bundles the app runtime and controller broker components. The optional HidHide installer is bundled from its [official release](https://github.com/nefarius/HidHide/releases/latest); installing it may require a restart. The installer offers an optional HIDMaestro driver preparation task. Both drivers are needed for controller virtualization; Library, Drive, console navigation, and save protection do not require HidHide.

Internal data is stored under `%LOCALAPPDATA%\SynCore`. Existing Game Sync Hub profiles are migrated without changing legitimate game save paths. To connect Drive, import a Google OAuth Desktop App JSON in SYNCORE and authorize in the browser. The requested scope is `drive.file`.

Review the executable and actual save folder on this PC before enabling protection. Recovery and conflict choices require confirmation. If ownership or integrity cannot be proven, SYNCORE preserves the data and explains why.

See [Security and data safety](docs/SECURITY_AND_DATA_SAFETY.md). Older Game Sync Hub downloads remain in the release history.

---

# SYNCORE 2.0.0 — Español

SYNCORE es una biblioteca de juegos y una aplicación de protección de partidas para Windows. Inicia los juegos configurados, conserva copias locales verificadas y permite recuperarlas desde Google Drive en otro PC o tras reinstalar Windows.

## Funciones

- Biblioteca, configuración del ejecutable, lanzamiento y seguimiento de sesiones.
- Modo consola con navegación mediante mando y funciones opcionales de mando. La virtualización usa el servicio de dispositivos incluido y requiere compatibilidad con Windows.
- Configuración de la carpeta de partidas por juego. En volúmenes NTFS locales compatibles, SYNCORE utiliza una caché protegida y un junction en la ubicación de guardado.
- `Current`, `Previous` e historial recuperable en Google Drive; recuperación manual e importación de partidas.
- Comparación en modo lectura antes de resolver diferencias entre partidas locales y remotas, con opción de conservar ambas versiones.
- Recuperación verificada desde `Current` para enlaces antiguos rotos que puedan acreditarse, con confirmación explícita y operaciones reanudables.
- Verificación de hashes e identidad antes de promover o limpiar datos. Los respaldos técnicos redundantes solo se retiran tras comprobarlos; los datos únicos o dudosos se conservan.
- Actualizaciones estables desde [Syncore-Releases](https://github.com/IMC93Labs/Syncore-Releases), con comprobación del manifiesto y del instalador.

## Requisitos e instalación

Se requiere Windows 10/11 x64. La protección mediante junctions requiere un volumen NTFS local y permisos adecuados. El asset del instalador oficial es `SynCore-Setup-v2.0.0.exe`; las instalaciones y datos 1.x siguen siendo compatibles mediante actualización manual. El instalador incluye el runtime y los componentes del servicio de mandos. El instalador opcional de HidHide se incluye desde su [publicación oficial](https://github.com/nefarius/HidHide/releases/latest); instalarlo puede requerir reiniciar. El instalador ofrece una tarea opcional para preparar el driver HIDMaestro. Ambos drivers son necesarios para la virtualización del mando; Biblioteca, Drive, navegación del modo consola y protección de partidas no requieren HidHide.

Los datos internos se guardan en `%LOCALAPPDATA%\SynCore`. Los perfiles anteriores de Game Sync Hub se migran sin cambiar las rutas legítimas de los juegos. Para conectar Drive, importa un JSON OAuth de tipo Desktop App en SYNCORE y autoriza la cuenta en el navegador. Se solicita el ámbito `drive.file`.

Revisa el ejecutable y la carpeta real de guardado en este equipo antes de activar la protección. Las decisiones de recuperación y conflicto requieren confirmación. Si no se puede acreditar la propiedad o la integridad, SYNCORE conserva los datos y explica el motivo.

Consulta [Seguridad y protección de datos](docs/SECURITY_AND_DATA_SAFETY.md). Las descargas anteriores de Game Sync Hub permanecen en el historial de releases.
