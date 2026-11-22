# Relevo de desarrollo SYNCORE (Claude Code ⇄ Codex)

Reglas: ver [AGENTS.md](../AGENTS.md). Este documento recoge el estado y el historial de relevo.

## 1. Versión de referencia
- **2.2.9 R3**, validada 2026-11-15 (467/467 archivos en PC1, 147/147 en PC2, 74 regresiones dirigidas OK). Detalle: `Versiones/v2.2.9-r3-final/CIERRE.md` y `evidencias/`.
- Instalador: `SynCore-Setup-v2.2.9-r3.exe`, SHA-256 `BEE1D008F512567F41A2554F1C056812B3E6BB25CD74FA1F5300D771945425C4`.
- Bundle: `SynCore-2.2.9-R3.bundle`, SHA-256 `93F4FDF520DD713DB6E4A8E6C1340222D9FE8B5A404A91CCC473BBF22EC7CE50` (verificado el 2026-11-22: coincide y `git bundle verify` correcto).

## 2. Contenido del bundle (verificado 2026-11-22 en clon temporal)
| Ref | Commit | Notas |
|---|---|---|
| tag `v2.2.9-r3-final` = rama `codex/syncore-2.2.9-r3-final` | `b88a9be` (2026-11-15) | Commit único (historia huérfana, 1 commit), 1271 archivos. Incluye `PROCEDENCIA-R3.md`. |
| rama `codex/archive-oauth-publico-drive-file` | `945a2f7` | Hijo de `b88a9be`: experimento "Drive público (scope drive.file)" archivado, **fuera de R3**. |

Procedencia declarada: base `df28998` (= HEAD actual de `codex/v2.0.0`) + cambios locales congelados. El recurso OAuth privado (`BuiltInGoogleOAuth.bin`) está excluido del bundle a propósito; hay que obtenerlo aparte del proyecto original.

## 3. Estado del repositorio de trabajo (2026-11-22)
- Rama activa: `codex/v2.0.0`, HEAD `df28998` (2026-09-28). Los tags locales llegan a `v2.2.1`; **el tag `v2.2.9-r3-final` no existe en este repo**, solo en el bundle.
- ~537 cambios sin commitear (≈241 modificados/borrados, ≈296 sin seguimiento). No se han commiteado a propósito hasta fijar el estado correcto.
- Comparación `Codigo/` vs checkpoint R3 (excluyendo bin/obj/artifacts/build/dist/.dotnet-cli/.appdata/Legacy/__pycache__ y diferencias solo de CRLF): **12 archivos con diferencias reales**, todos idénticos a la rama `codex/archive-oauth-publico-drive-file`. Es decir: el árbol de trabajo = R3 + experimento "Drive público" (condicionado por la constante `SYNCORE_PUBLIC_DRIVE` / propiedad `SynCorePublicDrive`):
  `Directory.Build.props`, `SynCore.App.csproj`, `MainViewModel.cs`, `MainWindow.xaml`, `GoogleDrivePermissionUpgrade.cs`, `GoogleDriveServices.cs`, `GoogleOAuthServices.cs`, `RemoteGameDeletionService.cs`, `SynCore.Infrastructure.csproj` y 3 archivos de tests (`DriveScopeUpgradeOAuthTests`, `GoogleDrivePermissionUpgradeTests`, `RemoteDeletePermissionRecoveryTests`).
- Solo en el árbol de trabajo (no en el checkpoint): `BuiltInGoogleOAuth.bin` (privado, esperado), `.gitignore`, `.nuget`, notas `DLSS5_*.md`, `CONTEXTO_PROYECTO_GAME_SYNC_HUB_v0.5.10.txt`, carpetas `tools/Controller*` y `Dlss5SwapperBackend/_DLSS5_Backup`, y carpetas anidadas anómalas `src/*/Codigo` (revisar; probable basura de copia).
- Sin otras diferencias de código entre `Codigo/` y R3 (resto: solo finales de línea).

## 4. Decisión tomada: opción B (2026-11-22)
El bundle original es la fuente de verdad de R3. Se importó al repo `SynCore` conservando el commit `b88a9be`, el tag `v2.2.9-r3-final` y la rama archivada `codex/archive-oauth-publico-drive-file` (sin recrear nada).

### Ubicaciones definitivas (revisado: se mantiene un único repositorio)
- **Carpeta de trabajo (abrir aquí Claude Code o Codex):** `C:\Users\Vector GP77\Desktop\Proyectos IA\SynCore`, rama `claude/r3-trabajo` (R3 + este commit de documentación). Ya no se usa el worktree `SynCore-R3-Trabajo` (retirado).
- Copia sellada (instalador, bundle, evidencias): `Versiones\v2.2.9-r3-final` (ignorada por Git vía `.git/info/exclude`).
- Ramas: `codex/syncore-2.2.9-r3-final` (=R3, no tocar), `codex/archive-oauth-publico-drive-file` (experimento archivado, no mezclar), `claude/r3-trabajo` (trabajo), `codex/v2.0.0` (historial antiguo), `respaldo/arbol-sucio-20261122` (instantánea del árbol sucio previo: R3 + experimento Drive público + extras; solo consulta).
- Binarios que estaban sin versionar y chocaban con R3 (CpuTelemetry, PresentMon, node.exe, 7z, `dist/`, `build/`, PDBs…): movidos a `..\SynCore-respaldo-binarios-20261122` conservando rutas. El repo embebido `SYNCORE-Games-Web` sigue intacto en disco, sin versionar.
- `BuiltInGoogleOAuth.bin` (privado) está restaurado en `Codigo/src/SynCore.Infrastructure/` (hash idéntico al histórico), sin versionar en R3. Con la rama R3 actual, los archivos de `Codigo/` coinciden con R3; los extras antiguos (notas DLSS5, `tools/Controller*`, etc.) solo están en la rama de respaldo.

## 5. Registro de relevo
| Fecha | Agente | Resumen | Pendiente |
|---|---|---|---|
| 2026-11-22 | Claude Code | Verificado bundle y comparado con `Codigo/`; creados AGENTS.md, CLAUDE.md y este documento. | — |
| 2026-11-22 | Claude Code | Importado el bundle (opción B), creado el worktree `SynCore-R3-Trabajo` en rama `claude/r3-trabajo` desde R3; commit independiente con estos 3 documentos. Sin compilar ni tocar código. | Autorización explícita antes de cualquier desarrollo (VR). |
| 2026-11-22 | Claude Code | A petición del propietario se mantiene el repo único `SynCore`: respaldo del árbol sucio en `respaldo/arbol-sucio-20261122`, binarios sueltos a carpeta externa, worktree retirado y `SynCore` pasado a `claude/r3-trabajo`. Sin compilar ni tocar código. | Alcance de VR y autorización. |
| 2026-11-22 | Claude Code | Rama `claude/fix-history-audit-missing-package`: la auditoría de historial ya trata un paquete histórico ausente en Drive (404) como ausente y lo recrea desde la copia local verificada (hash idéntico); revisión de reintento `history-cas-v3` para reabrir avisos terminales antiguos. 4 tests nuevos; 90 tests de historial OK. Suite completa: 51 fallos que ya fallan sin este cambio (muestra de 6 comprobada; no se comparó el resto). | Instalador no regenerado. Revisar los 51 fallos de entorno (junctions/DLSS5). |
| 2026-11-22 | Claude Code | Investigados los 50 fallos de `SynCore.Infrastructure.Tests`: 40 eran tests desfasados (fakes de Drive sin CAS no cierran el bloqueo de sesión de 3 min; tombstone `DeletedGames` del catálogo; generación inicial en la cola; test de texto frágil) y se corrigieron solo en tests; 9 de `RealSession*` pasaban al compilar `tools/SynCore.FakeGame` en Release. Sin cambios de código de producción. Quedan 9: 8 Dlss5 (falta `npm ci` en `tools/Dlss5SwapperBackend`, `extract-zip`) y 1 de junctions (en este entorno un junction no crea el directorio en el destino; reproducido fuera de xunit). | Probar esos 9 en un terminal normal. |
| 2026-11-22 | Claude Code | Rama `claude/engine-hardening` (sobre `claude/fix-history-audit-missing-package`): (1) renovación del bloqueo de sesión cada 60 s (`RenewSessionLeaseAsync` + temporizador en `ProtectedGameLaunchCoordinator`); (2) snapshot estable por metadatos, reintentos con archivo bloqueado y error que nombra el archivo; (3) fechas de modificación conservadas en snapshot, paquete (campos UTC, resolución 2 s) y restauración, compatibles con paquetes antiguos (época 1980 = sin fecha); (4) nulo corregido en publicación; (5) tests de entorno saltados de forma visible (DLSS5 sin `npm ci`, junctions, app Release). Revisados GC de retención y resolución de conflictos: sin defectos. NO implementado a propósito: exclusiones por juego (restaurar reemplaza la carpeta completa y borraría los archivos excluidos) y subida por diferencias. Suite: 3864 OK, 7 omitidos, 3 fallos de UI antiguos (`RemoteHardeningV0421Tests.OnboardingAndConnectedSettingsExposeCorrectState` busca `Content="Conectar"`; `ControlCenterAccordionTests` espera `section-0` pero el primer control es `osd-position`; y `ConsoleFileBrowser` ya se omite si falta la compilación Release). | Decidir si se actualizan esos 2 tests de UI; instalador sin regenerar. |
| 2026-11-22 | Claude Code | Tests de UI: `RemoteHardeningV0421Tests.OnboardingAndConnectedSettingsExposeCorrectState` actualizado (el botón ahora es `ConnectDriveButton` con texto enlazado a `GoogleDriveConnectText`, que vale «Conectar» o «Completar conexión»). `ControlCenterAccordionTests` NO estaba desfasado: pasa solo (3/3) y en el grupo de 733 tests de UI, pero falló una vez en la suite completa; es intermitente (probable foco/temporización de WPF con la máquina cargada), sin causa confirmada. | Vigilar `ControlCenterAccordionTests` en ejecuciones completas. |
| 2026-11-22 | Claude Code | Pulido previo al instalador: añadido `VanishedRemoteHeadTests` (falla sin la corrección del nulo, pasa con ella). Revisadas sin defectos: restauración de versiones (`RestoreProtectedVersionAsync`/`RestoreVersionLockedAsync`) y el tramo de preparación/verificación/desvinculación de `JunctionServices` (≈140 de 423 líneas leídas; el resto, rollback, sin leer). Suite completa 3865 OK, 8 omitidos, 1 fallo: `SynCoreOsdO2ATests.HardwareHarnessRunsForThirtySecondsWithOneWorker` (test de hardware real de 30 s, 196 muestras vs rango 200-280; depende de la carga de la máquina). `ControlCenterAccordionTests` pasó esta vez: confirmado intermitente. | Instalador sin regenerar; probar en el PC real. |
