# Arquitectura de activación v0.3.13

## Causas corregidas

- v0.3.12 mostraba `Todo sincronizado` desde `SaveProfile.SyncStatus=Synced`, un estado del protocolo de generaciones, sin exigir paquete, commit, `CurrentPackage` ni activación resiliente.
- Los dos juegos procedían de importaciones independientes: el registro remoto conservaba el save y otro `GameId`, creado desde LNK, conservaba la instalación.
- La bandeja iniciaba otro EXE. Como la UI carecía de mutex y coordinador, el proceso nuevo creaba otra `MainWindow` aunque el agente existente siguiera activo.

## Modelo canónico

El `GameId` que ya contiene el `GameSaveSet` es la identidad autoritativa. `GameBindingService` resuelve EXE/LNK, compara EXE final, SHA-256, directorio, nombre normalizado y relación histórica. El nombre por sí solo nunca fusiona. Tras confirmación copia la instalación al `GameId` autoritativo, conserva argumentos, directorio, icono, categorías y favorito, y archiva reversiblemente el registro duplicado. Saves y Drive quedan fuera de la transacción.

## Estado y migración

SQLite 9 añade `RemoteProtocolVersion`, `LegacyMigrationState` y `ResilientActivationVerified`. Un save procedente de perfiles antiguos entra en `LegacyDetected`; `Synced` legacy no lo promociona. `Todo sincronizado` requiere instalación válida o solo almacenamiento, fuente y junction verificados, ausencia de sesión/operación/cambios pendientes, commit, paquete local verificado, protocolo `ResilientPackageV2`, estado `ResilientActive` y activación verificada.

La vista previa no escribe. La preparación crea snapshot y `.gshpack` solo en almacenamiento local controlado. La ejecución confirmada publica paquete inmutable, lo vuelve a leer, publica commit, activa `CurrentPackage`, lo vuelve a leer y solo entonces activa SQLite. El journal usa un `OperationId` estable; los reintentos reutilizan paquete y commit. `Partida principal/` nunca se elimina.

## Instancia única

Agente y UI comparten un proceso residente. Cerrar la UI no cierra el agente; la UI puede recrearse una sola vez. La identidad combina SID, `SessionId`, modo y raíz local y se publica únicamente como hash. Existen mutex locales separados para agente y UI, y un named pipe `CurrentUserOnly` con protocolo versionado y payload máximo de 4096 bytes.

`MainWindowCoordinator` es la única clase que crea, muestra, restaura, oculta, minimiza o cierra `MainWindow`. La bandeja no usa `Process.Start`; un único `MouseUp` serializado llama a `ShowOrActivateMainWindow`. Los procesos secundarios solo envían IPC y terminan. `NotifyIcon`, pipe y mutex se liberan durante la salida completa.
