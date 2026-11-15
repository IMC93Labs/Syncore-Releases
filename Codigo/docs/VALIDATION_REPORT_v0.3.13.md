# Informe de implementación y validación v0.3.13

Fecha: 2026-07-21. Versión: Game Sync Hub v0.3.13, Fase 3.13 — Activación, migración e instancia única.

## Problemas reproducidos

### A. Estado de juego y migración

- juego sincronizado sin instalación;
- segundo registro instalado;
- save asociado al primero;
- ruta legacy con “Partida principal”;
- estado heredado Synced;
- tarjeta incorrecta “Todo sincronizado”.

### B. Instancia única

- ventana principal abierta;
- icono del agente en bandeja;
- pulsar el icono;
- aparición de dos instancias o dos ventanas.

## Resultado

1. **Causa de “Todo sincronizado”:** v0.3.12 proyectaba directamente `SaveProfile.SyncStatus=Synced` en la UI; no exigía pruebas del protocolo resiliente, paquete, commit ni activación verificada.
2. **Causa de los dos registros:** las importaciones de EXE/LNK y la importación del save crearon GameId independientes; no existía una operación canónica que mantuviera el GameId dueño del SaveSet y adoptara la instalación local.
3. **Modelo canónico:** un GameId lógico conserva SaveSet, estado remoto y configuración; las instalaciones son relaciones por dispositivo y `IsStorageOnly` cubre el caso explícito sin ejecutable.
4. **Vinculación:** acepta EXE o LNK resuelto, valida existencia y evita el propio Game Sync Hub; prepara un plan, requiere confirmación y copia ejecutable, argumentos, directorio, icono y metadatos al GameId con SaveSet.
5. **Posibles duplicados:** se usan ruta final, hash del EXE, directorio, nombre normalizado, SaveSet y relación histórica. El nombre por sí solo nunca fusiona; el duplicado solo se archiva tras confirmar y la operación se puede deshacer.
6. **UI:** “Partidas” presenta la protección por juego y relega perfiles/ruta legacy a detalles técnicos; “Nube automática” separa instalación, protección local, nube y motor, con acciones de vinculación y migración.
7. **Estados:** se muestran falta de instalación, local preparado, sistema anterior, migración pendiente/preparada/en curso, nube resiliente activa, sincronizado o revisión; un `Synced` legacy nunca produce “Todo sincronizado”.
8. **Detección legacy:** SQLite persiste `LegacyUnknown`, `LegacyDetected`, `LegacyVerified`, `MigrationPrepared`, `MigrationInProgress`, `ResilientActive` y `MigrationFailedRecoverable`, junto con `RemoteProtocolVersion`.
9. **Protocolo de migración:** vista previa sin escritura, snapshot local estable, `.gshpack` verificado, subida inmutable, relectura/hash, commit inicial, publicación de estado/CurrentPackage, relectura final y activación SQLite.
10. **Idempotencia:** cada migración usa OperationId y journal durable; preparar o ejecutar de nuevo reutiliza paquete/commit y no crea un segundo commit.
11. **Recuperación:** se inyectaron fallos antes/durante/después de snapshot, paquete, subida, verificación, commit, publicación, activación y limpieza. El reintento converge sin activar paquetes incompletos.
12. **Preservación legacy:** `Partida principal/Generaciones/generation-00000002` y la fuente local permanecen intactas en todas las pruebas; no hay borrado ni movimiento automático.
13. **Activación `.gshpack`:** solo se establece `ResilientPackageV2` y `ResilientActivationVerified=true` tras verificar el paquete remoto y releer el estado publicado.
14. **CurrentPackage/commit:** el commit inicial es inmutable y referencia hashes de paquete/manifest; el estado remoto schema 2 se relee antes de promover SQLite.
15. **SQLite:** schema 9 añade protocolo, estado de migración, prueba de activación, OperationId y tablas de vinculación/migración; `Synced` antiguo migra a estado local, no a sincronización resiliente.
16. **Causa de la doble apertura:** el icono ejecutaba otro EXE normal sin un coordinador de UI; cada ruta podía crear su propia `MainWindow`.
17. **Arquitectura final:** agente y UI comparten un único proceso residente. Cerrar la UI conserva el agente; abrir el EXE o pulsar bandeja envía una orden idempotente al proceso dueño.
18. **Mutex:** nombres `Local` derivados mediante SHA-256 de SID, SessionId, modo y raíz; existen mutex separados de agente y UI sin exponer el SID.
19. **IPC:** named pipe `CurrentUserOnly`, payload JSON limitado a 4096 bytes, protocolo versionado, timeout, confirmación y comandos cerrados. El acuse de apagado se envía aunque el token del agente ya esté cancelándose.
20. **MainWindow:** `IMainWindowCoordinator` es el único creador; serializa en Dispatcher, adquiere el mutex UI y centraliza mostrar, restaurar, activar, ocultar, minimizar y cerrar.
21. **Clic/doble clic:** existe un único `MouseUp`, debounce de 250 ms y `SemaphoreSlim`; clic simple, doble clic y ráfagas convergen en `ShowOrActivateMainWindow`.
22. **EXE repetido:** 20 aperturas simultáneas terminaron como clientes IPC temporales; quedó un único proceso funcional, agente, UI y bandeja.
23. **Cerrar/reabrir UI:** cerrar libera la ventana y el mutex UI sin terminar el agente; la reapertura crea exactamente una ventana. Minimizar u ocultar restaura la misma instancia.
24. **Salir completamente:** cancela el agente, responde al cliente IPC, dispone NotifyIcon, cierra UI/progreso, libera pipe y mutex y deja el diagnóstico en cero.
25. **Concurrencia:** se probaron 20 aperturas, doble apertura, normal/`--agent` concurrentes, agente previo, mutex abandonado, ocultar, minimizar, cerrar, reabrir, crash y reinicio.
26. **Máximo de agentes observado:** 1.
27. **Máximo de UI observado:** 1; PID UI igual al PID del agente en la arquitectura unificada y HWND real distinto de cero.
28. **Máximo de iconos observado:** 1, instrumentado desde el único `NotifyIcon` real.
29. **Tests añadidos:** schema/estados honestos, umbral estricto de “Todo sincronizado”, vinculación/undo, LNK, cancelación, no fusión por nombre, migración idempotente, 18 puntos de fallo y ámbitos simulados de usuario/sesión.
30. **Total de tests:** 236 superados (18 Core, 6 LegacyImport y 212 Infrastructure), 0 omitidos, 0 fallidos; build Release con 0 advertencias y 0 errores.
31. **Validadores:** PASS en tema, auditoría, los cuatro v0.3.12 y los tres v0.3.13. Restore, build, test, branding y publicación también PASS.
32. **Informes:** `C:\GameSyncHub_Test\TestReports\v0.3.12-resilient-cloud-engine.txt`, `v0.3.12-chaos.txt`, `v0.3.12-two-pc.txt`, `v0.3.12-ui-agent.txt`, `v0.3.13-activation-migration.txt`, `v0.3.13-game-binding.txt` y `v0.3.13-single-instance-agent.txt`.
33. **EXE:** `Compilados\GameSyncHub_v0.3.13_Fase3.13_win-x64.exe`, SHA-256 `9B1C06CFEA8AF855CE87A0466305CDA8908BF9B30AEFFCB014BE73898BD041A2`.
34. **ZIP:** `Compilados\GameSyncHub_v0.3.13_Fase3.13_win-x64.zip`, SHA-256 `92D0241897DC93F41FDD5D135218E803CB86BB0704873A6CCB63764D7098050D`; contiene únicamente EXE y `RELEASE_NOTES.txt`.
35. **Google Drive real:** no se accedió, listó, migró, escribió, movió ni eliminó contenido real. Toda migración usó FakeDrive aislado.
36. **BackUp:** no se recreó `BackUp/` ni `Backups/` en el proyecto; los artefactos están únicamente en `Compilados/`.
37. **Procesos:** 0 procesos Game Sync Hub residuales tras los validadores.
38. **Locks/pipes:** 0 `.lock`, 0 named pipes y 0 mutex retenidos en la prueba final; auditoría válida con 208 entradas y secret scan limpio.
39. **Pendiente:** únicamente la prueba manual de `MANUAL_REAL_DRIVE_TEST_v0.3.13.md`; no se declara validada la migración con Google Drive real.

## Pruebas de instancia única realizadas

- Aperturas simultáneas: 20 procesos cliente en paralelo, resultado `Agent=1`, `MainWindow=1`, `Tray=1`.
- Clics rápidos: ráfaga equivalente de 20 solicitudes de apertura, una sola UI.
- Doble clic: dos aperturas consecutivas y menú Abrir repetido, una sola UI.
- UI minimizada: restaurada sobre el mismo PID/HWND.
- UI oculta: reabierta sin crear otra ventana.
- UI cerrada: agente vivo con `Agent=1`, `MainWindow=0`, `Tray=1`; reapertura posterior única.
- Agente ya activo: aperturas normales actuaron como clientes IPC y terminaron.
- Crash de UI: cierre forzado simulado de la UI mantuvo el agente y permitió recrearla.
- Crash de agente: proceso aislado terminado, mutex abandonado recuperado y nuevo agente iniciado.
- Inicio de Windows simulado: `--agent` produjo bandeja única y ninguna ventana.
- Ejecución repetida del EXE: normal, dos terminales/acceso directo simulados y `--agent` concurrente sin procesos funcionales duplicados.
- Resultado final: máximo `Agent=1`, `UI=1`, `Tray=1`; al salir, 0 procesos, 0 ventanas, 0 iconos, 0 pipes, 0 mutex y 0 locks residuales.

La prueba automática no ejecutó la migración real. Su autorización sigue condicionada a completar primero las fases y puntos de parada del documento manual.
