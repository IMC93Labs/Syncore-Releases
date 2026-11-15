# Informe de implementación y validación v0.3.15

Fecha: 2026-07-22. Versión: Game Sync Hub v0.3.15, Fase 3.15 — Ciclo automático validado.

## Resultado

1. **Causa del EXE anterior:** `JuegoPrueba.exe` era un placeholder/señuelo de 2.048 bytes, sin ProductVersion/FileVersion, que terminaba antes de que el launcher pudiese asociar un proceso principal. No era un juego ejecutable funcional.
2. **Arquitectura FakeGame:** herramienta WPF .NET 8 independiente, con ventana real, modo headless determinista, escrituras `WriteThrough` + `Flush(true)`, helper como proceso hijo y logs aislados. No forma parte del ZIP comercial.
3. **Ruta publicada de prueba:** `C:\GameSyncHub_Test\v0.3.15\FakeGame\GameSyncHub.FakeGame.exe` (151.552 bytes; SHA-256 `C4D41FF74458F3E050458363400F5FA64275CE97418F83EE397462CC2ABAB5A8`). Copia autocontenida opcional: `Compilados\Testing\GameSyncHub_FakeGame_v0.3.15.exe`.
4. **Funciones:** avance, configuración, autoguardado, cierre normal/sin guardar, crash, helper, escritura lenta, bloqueo, crear/eliminar slot y archivo grande por streaming.
5. **Códigos de salida:** `0` correcto/helper, `2` argumentos o error controlado, `3` ruta no autorizada y `70` crash abrupto solicitado.
6. **Detección de procesos:** PID, hora de inicio y ruta completa. Un proceso homónimo de otra instalación fue arrancado realmente y rechazado.
7. **LNK/EXE:** ambos conservan la resolución canónica y GameId; la regresión de binding/shortcut permanece verde.
8. **Auxiliares:** un helper configurado puede sobrevivir al principal, escribir después y prolongar la sesión; procesos de otra ruta no se asocian.
9. **Ciclo protegido:** preflight, snapshot previo, journal durable, lanzamiento, tracking, estabilidad, snapshot posterior, paquete, verificación, commit, publicación y limpieza.
10. **Apertura directa:** crea journal con origen `DirectExe`, captura base por contenido sin sustituir ActiveSave, registra ruta/PID/inicio y protege al finalizar.
11. **Sin cambios:** no crea `.gshpack`, commit ni subida; timestamps y acceso no forman parte del hash lógico.
12. **Con cambios:** crea exactamente un paquete/commit y converge a `Todo sincronizado`.
13. **Snapshots:** previo y posterior estables, con varios escaneos, hash de contenido y rechazo de reparse points/bloqueos incompatibles.
14. **CurrentPackage:** actualizado solo después de verificación y publicación.
15. **PreviousPackage:** persiste el Current anterior tanto en estado remoto como SQLite.
16. **Commits:** DAG inmutable; hermanos desde la misma base crean conflicto sin decidir por fecha.
17. **Ventana inferior:** no activa, fuera de Alt+Tab, situada en el área de trabajo de la pantalla activa; muestra fase, progreso cuando existe, protección local y aviso de apagado.
18. **Estabilidad:** helper, escritura lenta, bloqueo, save grande, subcarpetas y reintentos cubiertos.
19. **Crash del juego:** salida real 70; el save y snapshot previo permanecen, y el cierre se procesa como protección local.
20. **Offline:** nunca descarga primero sobre progreso local; conserva journal/OperationId y reanuda.
21. **Reinicio/cierre del agente:** fault injection en subida/publicación y recuperación desde journal convergen sin duplicados.
22. **Conflictos:** dos hijos de la misma base conservan ambas variantes.
23. **Restauración:** la variante descartada queda marcada como copia de recuperación y se restaura mediante aplicación verificada y un commit nuevo; la partida sustituida sigue inmutable.
24. **Retención:** Current, Previous, pendientes y ramas de conflicto quedan fuera de una eliminación silenciosa; no se implementó borrado definitivo.
25. **Acciones de migración:** vincular/revisar/activar se ocultan cuando no corresponden. El texto heredado principal fue sustituido por un detalle de copia anterior disponible.
26. **Idempotencia:** doble/reintento, reinicio y 20 llamadas concurrentes publican un único paquete, commit y estado; respuesta: `La nube segura ya está activa.`
27. **Tests:** 266 verdes: Core 18, Legacy 6 e Infrastructure 242. Build Release: 0 errores y 0 advertencias.
28. **Chaos:** 500 semillas deterministas × 100 eventos, dos dispositivos y 100 reinicios adicionales.
29. **Fallos encontrados al romperlo:** apertura directa sin hash base, asociación por nombre demasiado permisiva, transición inicial inválida al restaurar conflicto, carrera de activación y validadores incompatibles con Windows PowerShell 5.
30. **Correcciones:** snapshot base directo, ruta exacta, restauración desde estado permitido, gate concurrente, seguimiento de helper, argumentos compatibles con PowerShell 5 y espera de convergencia del validador heredado.
31. **Validadores v0.3.15:** los seis PASS. Tema, cuatro v0.3.12, activación/binding v0.3.13 y dos v0.3.14 PASS; el validador binario v0.3.13 no es ejecutable porque su artefacto histórico ya no está en `Compilados`, reemplazado por smoke real v0.3.15 PASS.
32. **Informes:** `C:\GameSyncHub_Test\TestReports\v0.3.15-real-fakegame.txt`, `v0.3.15-session-lifecycle.txt`, `v0.3.15-direct-launch.txt`, `v0.3.15-recovery-offline.txt`, `v0.3.15-conflict-restore.txt` y `v0.3.15-state-ui.txt`; UTF-8 estricto validado.
33. **Entorno aislado:** contiene `FakeGame`, `Saves`, `LocalAppData`, `FakeDrive`, `Reports`, `Logs` y `Shortcuts`; 0 procesos y 0 locks/tmp/partial al finalizar.
34. **SavesDummy:** no fue usado por automatización ni modificado; huella final de solo lectura `6AAA345A31D65E29A4B8D86B5FC6D08E3A35FE3D3DB3E90870E6B08C8325A2DC`.
35. **Drive real:** no fue consultado ni escrito. Todas las operaciones remotas automáticas usaron FakeDrive/FakeGoogleDrive.
36. **EXE:** `Compilados\GameSyncHub_v0.3.15_Fase3.15_win-x64.exe`; SHA-256 `E9479B63144D7CCA0EDAB79DE68FEC4CFCE0D961F43F9D2FCCD0E39BC54D165F`.
37. **ZIP:** `Compilados\GameSyncHub_v0.3.15_Fase3.15_win-x64.zip`; SHA-256 `F16215D5E16A5CFA2A98C429E03CCF1B9C791A17A0F5165D3C7DCD93813EAB0B`; contiene solo EXE y `RELEASE_NOTES.txt`.
38. **FakeGame autocontenido:** SHA-256 `BE70E7A5ECD2824B7DAFBBD45D4E56587A6B6E631AD61457AF9734D0AC741B8A`.
39. **BackUp:** no existe y no fue recreado. Secret scan: 0 patrones. HKCU Run real: sin cambios. Smoke del EXE definitivo: Agent=1, Tray=1, MainWindow≤1 y cierre final=0.
40. **Pendiente:** ejecutar manualmente `MANUAL_REAL_SESSION_TEST_v0.3.15.md`. La sesión real con Google Drive no se declara validada todavía.

## Intentos de pérdida o corrupción realizados con el FakeGame real

- **Cierre normal:** snapshot posterior verificable y publicación única.
- **Cierre sin guardar:** contenido idéntico; ningún paquete ni commit.
- **Crash:** salida abrupta 70; save y snapshot previo conservados.
- **Agente terminado:** journal interrumpido y reanudación con el mismo OperationId.
- **Red caída:** copia durable local; ninguna descarga sobre progreso.
- **Subida interrumpida:** estado remoto anterior conserva autoridad hasta verificación; reintento idempotente.
- **Helper activo:** la sesión espera al proceso configurado y su escritura posterior.
- **Escritura lenta:** varios escaneos impiden capturar contenido en movimiento.
- **Archivo bloqueado:** reintento/timeout seguro; no se publica contenido no verificable.
- **Apertura directa:** detección exacta, journal y protección posterior sin UI adicional.
- **Dos PC:** dos hijos de C10 se conservan como conflicto; no gana fecha ni orden de subida.
- **Conflicto:** ambas ramas permanecen restaurables.
- **Restauración posterior:** crea una versión nueva y conserva la sustituida.

Las pruebas con un proceso de juego real no han encontrado una secuencia de uso normal, cierre inesperado, desconexión o reinicio que elimine silenciosamente la última partida válida.
