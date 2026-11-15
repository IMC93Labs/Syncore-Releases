# Informe de implementación — Fase 3.10

Game Sync Hub v0.3.10 completa el ciclo local-first: primera copia explícita con snapshot, subida verificada a generación inmutable y HEAD al final; comparación base/local/remoto; pull por staging con snapshot, intercambio y rollback; conflictos con ambas ramas; offline y operaciones reanudables.

Al pulsar **Jugar**, el motor comprueba la caché y el remoto, descarga cambios remotos, intenta subir cambios locales, permite jugar offline solo con copia utilizable y detiene el lanzamiento ante conflicto o corrupción. Tras cerrar el juego espera estabilidad, inventaría, crea snapshot y sincroniza sin bloquear la finalización. El progreso por etapas llega a WPF y el cierre permite esperar o continuar más tarde.

Resultado: restore y build Release limpios (0 advertencias/0 errores), 194/194 pruebas y 51/51 controles externos. EXE `2100FA111FCF28E81F6EBB2CFC7C96BDFD6F182F2DA4F47BADEE91AF0CB1E47B`; ZIP `D6D58A4DD7D167C837A57D2254165F427ACA47274B63A65B434E9C870A06E119`. `SavesDummy` permaneció intacta, no quedaron procesos ni locks y la auditoría Demo validó 6 entradas. Las pruebas usan exclusivamente DeviceA/DeviceB y Drive falso bajo `C:\GameSyncHub_Test`; Google Drive real no se declara validado.

---

## Historial — Fase 3.9

Game Sync Hub v0.3.9 generaliza el preflight mediante un grafo inmutable de la raíz completa. Los candidatos se clasifican por ascendencia, identidad, parent, FileId, journal y appProperties; los recursos archivados o situados en Recuperación no vuelven a competir.

`metadata` entra en el mismo motor de canónicos, inventario, unión, colisiones y archivado que generaciones, conflictos, estado e índices. Los hijos diferentes conservan FileId, los equivalentes se preservan fuera del canónico y los contenedores vacíos quedan marcados con inventario verificado. `profiles` se mueve a Legacy y la raíz termina solo con Juegos y Sistema.

MainWindow ya no envuelve todas las secciones en un único `ScrollViewer`. La cabecera se compacta, Ajustes fija el título y distribuye lanzamiento/Drive y Demo/herramientas en dos filas, evitando el offset heredado al navegar. Las listas extensas mantienen su responsabilidad de desplazamiento interno.

Resultado final: restore offline correcto, build Release con 0 advertencias/0 errores, 191/191 pruebas y validador externo de 38 controles PASS. `SavesDummy` permaneció intacta, el audit trail Demo validó 6 entradas y no quedaron procesos ni locks. Se utilizó exclusivamente Drive falso; Google real no fue accedido. Informe: `C:\GameSyncHub_Test\TestReports\v0.3.9-recovery-layout-validation.txt`.

Publicación verificada: EXE `0FCD34CDFC8FB1B8F74392BC1BF6938A74CC3A72F7955E5DEE97296949A44626`; ZIP `7E37B3B431F2AC9D231073D9E884F57D7661339E72B8D18593CDD372C3C2034B`, con solo EXE y `RELEASE_NOTES.txt` UTF-8 estricto.

---

## Historial — Fase 3.8

Game Sync Hub v0.3.8 sustituye la selección única de contenedores por una consolidación segura. El preflight construye el grafo canónico y legacy, clasifica candidatos por parent, FileId, IDs de dominio, esquema, OperationId y MigrationId, e inventaría todos los hijos antes de escribir.

Cuando existen varios `conflicts`, `generations`, `state` o `indices`, se resuelve o crea un destino canónico marcado, se trasladan hijos por FileId sin reexportarlos y se verifican inventarios. Los contenedores sobrantes se archivan sin borrar bajo `Sistema - no modificar/Recuperación/Recursos duplicados/<rol>`. Colisiones de GenerationId y hash nunca eligen ganador automáticamente.

El journal conserva candidatos, clasificación, FileIds movidos/archivados, inventarios y etapas hasta `MigrationCommitted`. SQLite y la tarjeta se actualizan solo después de verificar Drive; reparar no inicia la primera subida.

Resultado final: restore correcto, build Release con 0 advertencias/0 errores, 187/187 pruebas y validador externo de 27 controles PASS. `SavesDummy` quedó intacta, el audit trail es válido y no quedaron procesos, servidores ni locks. Solo se utilizó Drive falso; Google real no fue accedido. Informe: `C:\GameSyncHub_Test\TestReports\v0.3.8-drive-consolidation-validation.txt`.

Publicación verificada: EXE `6E6557C8BC8A8E70703D707472BE85CF5CDADACC182EF00CD6B4AF4A90AAA7BE`; ZIP `094779CC083BF1F8D6B94674F3B1D2202BA341310A514873041292E842FC4474`, con solo EXE y `RELEASE_NOTES.txt` UTF-8 estricto.

---

## Historial — Fase 3.7

Game Sync Hub v0.3.7 corrige la recuperación del estado parcial `Game Sync Hub Server/Juegos + profiles + Sistema`. Un preflight de solo lectura resuelve recursos por FileId persistido o journal, OperationId, appProperties, parent e IDs de dominio antes de cualquier escritura. Las ambigüedades reales se bloquean con diagnóstico accionable y sin elegir por nombre, fecha u orden.

La aplicación reanuda etapas verificadas, mueve el perfil legacy conservando su FileId y archiva el contenedor como `Sistema - no modificar/Legacy - profiles v1`. Generaciones, manifests y conflictos se mantienen; la raíz termina únicamente con `Juegos` y `Sistema - no modificar`. SQLite se actualiza tras la verificación remota y el journal termina en `MigrationCommitted`.

La regresión exacta y ocho interrupciones se ejecutan solo con Drive falso. Configurar o reparar no inicia la primera subida.

Resultado final: restore correcto, build Release con 0 advertencias/0 errores, 176/176 pruebas y validador externo de 24 controles PASS. `SavesDummy` quedó intacta, el audit trail es válido y no quedaron procesos, servidores ni locks. Informe: `C:\GameSyncHub_Test\TestReports\v0.3.7-drive-recovery-validation.txt`.

---

## Historial — Fase 3.6

Game Sync Hub v0.3.6 organiza Drive como `Game Sync Hub Server/Juegos/<juego>/<perfil>`, con `Generaciones`, `Conflictos` y `Estado`, y separa los datos globales en `Sistema - no modificar`. Los nombres son presentación; FileId, GameId, SaveProfileId, GenerationId, appProperties y hashes mantienen la identidad.

La migración desde `Game Sync Hub/app-info/profiles` mueve recursos sin reexportarlos, conserva FileIds y datos existentes, registra journal persistente y puede reanudarse de forma idempotente. La configuración expone progreso y resultado, recarga la tarjeta al completar, bloquea concurrencia y no realiza la primera subida hasta una confirmación independiente.

Las pruebas obligatorias usan exclusivamente el servidor Drive falso. OAuth real, tokens y archivos ajenos quedan fuera de la automatización.

Resultado final: restore correcto, build Release con 0 advertencias/0 errores, 162/162 pruebas y validación externa de 24 controles PASS. `SavesDummy` permaneció intacta y no quedaron procesos ni locks. Informe: `C:\GameSyncHub_Test\TestReports\v0.3.6-drive-layout-validation.txt`.

---

## Historial — Fase 3.4

Game Sync Hub v0.3.4 amplía el contrato real `ISaveSyncProvider` con `GoogleDriveSyncProvider` sin reescribir la comparación de tres vías, snapshots, journals, locks ni conflictos de v0.3.3. Implementa OAuth Desktop con navegador externo, PKCE S256, `state`, loopback restringido, scope `drive.file`, DPAPI CurrentUser, una cuenta activa y UI funcional Normal/Demo.

Drive usa FileId y appProperties, estructura raíz/perfiles/HEAD/generaciones/conflictos/metadata, cargas reanudables, verificación remota SHA-256 y HEAD como commit lógico final protegido por ETag. Descargas van a staging local; offline conserva caché y pendientes. La migración SQLite 7 solo guarda metadata no secreta. Las pruebas obligatorias usan infraestructura falsa aislada; la autorización real con Google queda como única prueba manual opcional y no se declara validada.

El flujo histórico v0.3.3 `ruta del juego → junction → caché local → snapshots/manifests → proveedor` se conserva. `LocalFolderSyncProvider` mantiene su comportamiento y Google Drive se añade como proveedor remoto compatible.

El manifest contiene esquema, IDs estables, dispositivo, generación, fechas UTC, sesión, padre, hash de contenido y manifest, archivos, directorios vacíos, recuentos, proveedor y versión de la aplicación. La comparación de tres vías usa el contenido de la base, local y remoto: push/pull solo si una rama cambió; cambios idénticos se alinean; divergencias se bloquean y preservan.

Antes de pull o resolución remota se crea snapshot local verificable. Subida y descarga nunca escriben directamente sobre la versión activa. SQLite migración 6 persiste configuraciones, operaciones y conflictos después de backup preventivo; journal JSON, locks y recuperación idempotente completan la tolerancia a interrupciones. El launcher comprueba sync antes de jugar y, tras la sesión y estabilidad de escritura, crea snapshot e intenta subir. Offline permite jugar con caché íntegra y persiste `PushPending`.

La validación v0.3.3 de 129 pruebas se conserva como regresión. v0.3.4 añade OAuth/DPAPI/Drive falso, primera subida/descarga, reanudación, HEAD concurrente, offline/reconexión, refresh/revocación, cuota/errores, auditoría, Normal/Demo y `SavesDummy`, mediante `scripts/validate-v034-google-drive.ps1` e informe `C:\GameSyncHub_Test\TestReports\v0.3.4-google-drive-validation.txt`.

Resultado final: restore correcto, build Release con 0 warnings/0 errores, 150/150 pruebas y validación externa PASS. El EXE y ZIP OneFile se verifican mediante sus archivos `.sha256`. No se ejecutó OAuth contra Google real; esa autorización del usuario queda como única prueba manual opcional.

Publicación verificada: EXE `3DA5155797292F1E965DF04F72B59E051EC295339F0997CC538AD2858B76AE73`; ZIP `EDDEBFC70C16E2BB175C9C86C8A494CC827DE26236A16427103C56EC33460D06`, con solo EXE y `RELEASE_NOTES.txt` UTF-8.

Limitaciones: el proveedor real es una carpeta del sistema de archivos; no hay OAuth, Google Drive API, HTTP, cuentas, tokens, fusión binaria, poda automática, mando ni modo consola funcional definitivo.

---

## Historial — Fase 3.2

Game Sync Hub v0.3.2 implementa junctions de directorio NTFS mediante APIs nativas de reparse points, sin `cmd.exe`, PowerShell externo, `mklink` ni nueva dependencia. Valida `IO_REPARSE_TAG_MOUNT_POINT` (`0xA0000003`) y el destino exacto antes de verificar o retirar el enlace.

El flujo persistente usa los estados Planned → Validated → SnapshotCreated → CopyStarted → CopyVerified → SourceRenamed → JunctionCreated → JunctionVerified → Active. Inventaría rutas, tamaños, fechas, SHA-256 y directorios vacíos; crea snapshot local con `manifest.json`; copia a staging; verifica; conserva el origen como `.gsh-backup-<OperationId>` y activa el junction. SQLite migración 5 y un journal JSON permiten recuperación idempotente. Locks en memoria/archivo y comprobación de procesos bloquean concurrencia y juego abierto.

Desvincular conservando progreso crea snapshot posterior, copia/verifica el destino, retira solo el reparse point y restaura una carpeta normal. Restaurar estado anterior también preserva antes el progreso nuevo en destino/snapshot y verifica el backup contra el snapshot inicial. El lanzamiento comprueba enlace, destino, snapshot y ausencia de operaciones pendientes; al terminar puede crear un snapshot local posterior.

La validación histórica de junctions usa exclusivamente `C:\GameSyncHub_Test` y conserva sus regresiones de progreso, manipulación, locks, rollback, recuperación, auditoría, Normal/Demo y `SavesDummy`. v0.3.4 añade el proveedor Drive sin cambiar esas garantías; mando y modo consola funcional no se implementan.

Validación final: build Release limpio, 106/106 pruebas, 12 puntos de fallo controlado, OneFile reiniciado con operación persistente, migración 5 y backup preventivo verificados, audit trail válido, `SavesDummy` intacta y cero junctions/procesos residuales. Informe: `C:\GameSyncHub_Test\TestReports\v0.3.2-junction-validation.txt`. EXE SHA-256 `7ED34CB82D81E05953B51335620FC40F751457535DA22218E5842451700E13EB`; ZIP SHA-256 `2101F74333F5E63C411772E755774A954D4B8BF3A1A5353D967B3DC42D00FD7B`.

Game Sync Hub v0.3.1 estabiliza el launcher local controlado de Fase 3A. Valida EXE y resuelve LNK absolutos o relativos de forma conservadora, solicita confianza por instalación, inicia sin shell ni elevación, detecta el proceso principal, transfiere el seguimiento cuando existe wrapper y devuelve errores estructurados. La protección de servicio y UI evita dobles lanzamientos.

`GameSession` persiste estado, instalación/dispositivo, PID y hora real del proceso, heartbeat UTC, duración monotónica y motivo de cierre. La recuperación verifica PID y hora para evitar reutilización y ahora es idempotente ante llamadas repetidas; el cierre de sesión y las horas rastreadas se aplican una sola vez en transacción SQLite. No hay cambios de esquema respecto a la migración 4.

El shell principal queda orientado a Inicio, Juegos, Partidas, Sincronizar y Ajustes. Inicio muestra sesión activa, tiempo, favoritos, recientes y últimas sesiones sin inventar contenido. Detección e importación pasan a Juegos; auditoría, diagnóstico, Demo, Acerca de y vista previa de consola pasan a Ajustes o acciones secundarias. La vista de consola continúa siendo únicamente una vista previa.

Seguridad conservada: no se crean junctions/snapshots, no se copian o mueven saves, no se sincroniza, no se usa nube y no se implementa mando. Demo no inicia procesos reales y usa datos aislados.

Validación final: build Release limpio, 102 pruebas automatizadas, tema/branding y audit trail válidos, auxiliares reproducibles y OneFile Normal/Demo bajo `C:\GameSyncHub_Test`; `SavesDummy` permanece intacta y no quedan procesos residuales. El acceso original `Accesos\JuegoPrueba.lnk` era válido: contenía `..\JuegoPrueba\JuegoPrueba.exe`, cuyo destino existente no era devuelto por la lectura COM inicial. Informe externo: `C:\GameSyncHub_Test\TestReports\v0.3.1-launcher-validation.txt`. Artefactos: EXE `3732F899E9BAF1A616255D56F523F7B4E51A254970D344828D8C44784FCF0B03` y ZIP `960DF923604C790F7ECCAEE38ABF66601F8BE89D51D7B86E72BF0A7B9B2A6412`.

La revisión funcional de navegación, minimizar/restaurar y cierre está cubierta; quedan para revisión humana estética tamaños, alineaciones y colores. El siguiente alcance recomendado es v0.4.0: mando y primer modo consola funcional.
