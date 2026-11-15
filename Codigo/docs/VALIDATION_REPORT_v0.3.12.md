# Informe de implementación y validación v0.3.12

Fecha: 2026-07-21. Versión: Game Sync Hub v0.3.12, Fase 3.12 — Nube automática resiliente.

## Resultado

1. **Arquitectura:** motor local-first con `GameSaveSet`, snapshot estable, `.gshpack`, commits inmutables, grafo por `ParentCommitId`, estado remoto reconstruible y diario durable.
2. **Archivos:** se modificaron versión, aplicación WPF, dominio, infraestructura SQLite/Drive, pruebas, scripts, documentación y publicación; no se creó `BackUp/`.
3. **Reutilización v0.3.11:** OAuth/DPAPI, cliente Drive reanudable, junction seguro, launcher y seguimiento de procesos, SQLite, auditoría y FakeDrive.
4. **Perfiles:** dejan de mostrarse como selección o slot; un perfil heredado se convierte en `SaveSource` del SaveSet único.
5. **Migración:** schema 8 transaccional; un perfil migra, varios quedan `NeedsAttention` sin mezclarse ni borrarse. La migración Drive legacy se prepara sin borrar la generación original.
6. **Máquina de estados:** 22 estados explícitos y transiciones validadas; una transición destructiva durante `Playing` falla.
7. **`.gshpack`:** ZIP determinista, completo, restaurable, hashes por archivo/manifest/paquete, directorios vacíos y defensas de rutas.
8. **Publicación:** paquete nuevo, verificación remota, commit nuevo, relectura del grafo, puntero caché y limpieza posterior.
9. **Concurrencia Drive:** no se depende de un CAS no documentado para la corrección; commits inmutables y detección de hijos hermanos son autoritativos. ETag solo protege la actualización del puntero caché.
10. **Retención:** actual más tres antecesores, ramas de conflicto y recuperación; los no alcanzables pasan a `Recuperación` tras publicar.
11. **Journal:** archivos durables con secuencia, checksum, temporal y copia anterior, además de SQLite.
12. **Apagado:** una sesión `Playing` reaparece como interrumpida y se protege antes de cualquier descarga.
13. **Crash:** fallo inyectado después de subir no publica estado; el reinicio converge y conserva el progreso local.
14. **Offline:** con copia local verificada se juega y queda una sesión recuperable; sin copia local se bloquea.
15. **Dos/tres PC:** pull A→B, DAG compartido, avance remoto, offline y bifurcaciones comprobados; ninguna rama gana por reloj.
16. **Apertura protegida:** GUI y `--launch-game <GameId>` usan preflight, junction verificado y coordinador de nube antes del launcher.
17. **EXE directo:** el agente compara ruta completa/proceso/inicio, registra best-effort y nunca descarga después de detectar el juego activo.
18. **Lease:** se crea/renueva como aviso de sesión; no decide contenido y su caducidad no borra datos.
19. **Ventana inferior:** aviso WPF no activable, inferior derecho, bandeja y progreso; se oculta al terminar.
20. **Apagado Windows:** el agente conserva journals y no marca operaciones incompletas como completas; el cierre forzado aislado no dejó procesos.
21. **Snapshots:** previo por sesión protegida, posterior tras tres observaciones estables y recuperación antes de swaps.
22. **Limpieza:** posterior a publicación verificada, nunca invalida la partida; Drive mueve huérfanos a recuperación en vez de elegir por nombre.
23. **Invariantes:** 24 documentadas y cubiertas por unitarias, modelo, corrupción, fault injection y multi-PC.
24. **Pruebas:** 210 superadas (18 Core, 6 LegacyImport y 186 Infrastructure), 0 omitidas y 0 fallidas.
25. **Randomized:** 500 semillas deterministas × 80 eventos × 3 dispositivos.
26. **Fallos hallados:** contador de estabilidad reiniciable, sesión offline sin journal, interrupción de subida no recuperable, SaveSet no estable entre dispositivos, duplicación sin cambios y verificador UI sensible a codificación.
27. **Correcciones:** contador consecutivo y timeout, diario offline/interrumpido, identidad determinista por GameId, detección de contenido sin cambios y contratos ASCII-tolerantes en scripts.
28. **Regresiones:** tests específicos de cada fallo, incluido crash después de upload antes de publish.
29. **Rendimiento:** 5.000 archivos pequeños más archivo sparse de 500 MiB empaquetados/verificados en 8,7 s en la máquina de prueba; streaming evita cargar el paquete completo en memoria.
30. **Llamadas remotas del motor:** preflight estable 3 operaciones lógicas; publicación 7; pull 4. La primera resolución de estructura Drive añade búsquedas/creaciones cacheables y la verificación de subida añade una descarga completa deliberada.
31. **Validadores:** los cuatro v0.3.12 PASS; tema PASS; restore/build/test Release PASS; publicación PASS.
32. **Informes:** `C:\GameSyncHub_Test\TestReports\v0.3.12-resilient-cloud-engine.txt`, `v0.3.12-chaos.txt`, `v0.3.12-two-pc.txt`, `v0.3.12-ui-agent.txt`.
33. **SavesDummy:** no se modificó; queda reservado para la prueba manual real.
34. **Junction:** pruebas existentes verdes; no se creó, reparó ni eliminó ningún junction real.
35. **SQLite:** schema 8 idempotente, 11 tablas nuevas, foreign keys y migración no destructiva.
36. **Auditoría:** pruebas de cadena, manipulación y redacción verdes; los validadores no generaron una auditoría externa persistente.
37. **Secret scan:** limpio para claves privadas, tokens y credenciales de alta confianza; fixtures permanecen identificados como falsos.
38. **Procesos/locks:** agente real aislado iniciado, segundo agente bloqueado por mutex, cierre forzado comprobado; 0 procesos y 0 `.tmp`/`.lock` residuales.
39. **EXE:** `GameSyncHub_v0.3.12_Fase3.12_win-x64.exe`, SHA-256 `FE3CA8653DEA9AA31A2CB5F55AD15BB365A69C578F7454A90C3BF1D1114E1EB3`.
40. **ZIP:** contiene solo EXE y `RELEASE_NOTES.txt`; SHA-256 `A2D9C8970E3621ACC347F5F4BF4DD88DB7B1F92861F0CBD1C5C83A6C8B9408D1`.
41. **BackUp:** no existe ni se recreó; los cuatro artefactos están únicamente en `Compilados`.
42. **Drive real:** no se accedió, listó, subió, movió ni modificó ningún recurso real.
43. **Limitaciones:** la apertura directa sigue siendo best-effort; SHA-256 no equivale a firma; la disponibilidad y semántica reales de Drive requieren la prueba manual; no se afirma infalibilidad.
44. **Pendiente:** ejecutar `MANUAL_REAL_DRIVE_TEST_v0.3.12.md` únicamente con `C:\GameSyncHub_Test\SavesDummy` antes de autorizar partidas importantes.

## Intentos realizados para corromper o perder una partida

- Paquete truncado, byte/entrada adicional, hash o identidad de otro juego/SaveSet, path traversal, ruta absoluta, nombre reservado y journal manipulado: rechazados antes de aplicar.
- Crash después de upload y antes de publish: estado remoto no promovido; progreso local recuperado.
- Offline antes de jugar y durante subida: copia local jugable y operación pendiente durable.
- Dos hijos de la misma base con relojes extremos: conflicto preservado; ningún ganador temporal.
- Reinicios aleatorios, cierre de sesión, descarga fallida, upload fallido, avance remoto, tres dispositivos y resolución explícita: invariantes verdes.
- Segundo agente y cierre forzado del agente: mutex efectivo y sin proceso residual.
- FakeGame real: escritura lenta, varios archivos, Unicode y renombrado verificados dentro de la raíz de prueba.

Las pruebas automáticas no han encontrado una secuencia de uso normal, desconexión, cierre forzado o reinicio simulado que provoque pérdida silenciosa de la última partida válida.
