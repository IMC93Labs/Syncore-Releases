# Changelog

## 0.3.15 — Fase 3.15: Ciclo automático validado

- FakeGame WPF real y observable con guardado durable, autoguardado, helper, escritura lenta, bloqueo, slots, archivo grande y crash controlado.
- Apertura directa con snapshot base por contenido y seguimiento por ruta completa; un proceso homónimo de otra instalación queda excluido.
- Sesiones enriquecidas, no-op sin paquete/commit, rotación Current/Previous y recuperación de variantes descartadas como commits nuevos.
- Acciones de migración ocultas tras activación verificada y guard interno idempotente.
- 500 semillas de chaos con 100 eventos y dos dispositivos, seis validadores aislados y prueba manual real documentada.

## 0.3.12 — Fase 3.12: Nube automática resiliente

- Un único `GameSaveSet` lógico por juego; los perfiles heredados se migran como fuentes internas sin mezclar configuraciones múltiples.
- Snapshots estables, paquetes `.gshpack` completos e inmutables, commits con padre y publicación reconstruible sin elegir por fecha o nombre.
- Agente residente en el mismo EXE, lanzamiento protegido por `GameId`, IPC limitado al usuario, detección best-effort del EXE directo y recuperación tras cierre inesperado.
- Google Drive y FakeDrive comparten la abstracción inmutable; el estado rápido es caché y cualquier bifurcación conserva ambos avances.
- Fault injection, corrupción, dos/tres equipos, 500 semillas aleatorias y 100 reinicios simulados forman parte de la validación aislada.

## 0.3.11 — Fase 3.11: Persistencia de raíz Drive y versión correcta

- Versión de producto, ensamblado, cabecera, lateral y Acerca de derivados de `Directory.Build.props`.
- La raíz Drive se verifica al arrancar y su `FileId` se reconstruye mediante identidad y `appProperties`; la comprobación nunca crea duplicados.
- Abrir carpeta espera una resolución segura y muestra el diagnóstico concreto si la raíz está ausente, ambigua, offline o revocada.
- Backups de código deshabilitados; los entregables se publican únicamente en `Compilados`.

## 0.3.10 — Fase 3.10: Sincronización segura de extremo a extremo

- Formaliza estados persistentes desde `FirstPushPending` hasta `FailedSafe`, con texto sencillo y una acción principal contextual.
- La primera subida exige confirmación, crea snapshot local, generación inmutable y publica HEAD solo tras verificar manifest, recuentos, tamaños y SHA-256.
- El launcher ejecuta pre-sync (pull/push/offline/conflicto) y post-sync tras estabilizar archivos; nunca lanza con caché no utilizable ni resuelve conflictos automáticamente.
- Progreso real por etapas llega del motor a WPF, bloquea doble clic y permite cerrar dejando una operación recuperable en un punto seguro.
- Validación aislada DeviceA/DeviceB y Fake Drive de 51 controles; Google Drive real queda pendiente de la guía manual con `SavesDummy`.

## 0.3.9 — Fase 3.9: Recuperación genérica y layout adaptable

- El preflight construye el grafo remoto completo y consolida contenedores gestionados por identidad, ascendencia, FileId y parent final; `metadata` usa el mismo motor que generaciones, conflictos, estado e índices.
- Los recursos diferentes se mueven conservando FileId; equivalentes y contenedores duplicados vacíos se preservan bajo Recuperación, marcados para no volver a competir.
- `profiles` termina en `Sistema - no modificar/Legacy - profiles v1`, SQLite y la tarjeta se actualizan tras verificar el inventario y la primera subida continúa separada.
- MainWindow elimina el `ScrollViewer` compartido que heredaba offsets; la cabecera es más compacta y Ajustes distribuye sus cuatro bloques en un grid adaptable con título fijo.

## 0.3.8 — Fase 3.8: Consolidación segura Drive

- El preflight clasifica candidatos legacy, canónicos, interrumpidos y duplicados por grafo, parent, IDs y appProperties; los nombres y fechas no intervienen en la identidad.
- Los hijos se unen en un contenedor canónico explícito conservando FileIds; GenerationId iguales con hashes distintos se preservan y auditan como conflicto.
- Los contenedores sobrantes se conservan bajo `Sistema - no modificar/Recuperación/Recursos duplicados/<rol>` con metadata de origen y reemplazo, sin borrado automático.
- Journal ampliado con inventarios, candidatos, movimientos, archivados y etapas de consolidación; recuperación idempotente, UI explícita y primera subida separada.

## 0.3.7 — Fase 3.7: Recuperación de migración Drive

- El preflight resuelve RootFolderId, cuenta, journal, OperationId, roles, parents e identidades antes de modificar Drive; nunca desempata por nombre, fecha u orden.
- Recuperación específica e idempotente del estado parcial v0.3.6, conservando FileIds, generaciones, manifests y conflictos, y archivando `profiles` como `Sistema - no modificar/Legacy - profiles v1`.
- Journal por etapas verificadas hasta `MigrationCommitted`; SQLite se persiste después de verificar Drive y los fallos se presentan como migración incompleta recuperable.
- Regresiones con ocho interrupciones, concurrencia, ambigüedad real, legacy vacío, UI, primera subida separada y toda la suite histórica sin Google real.

## 0.3.6 — Fase 3.6: Organización remota y configuración Drive

- Nueva estructura legible `Game Sync Hub Server/Juegos/<juego>/<perfil>` y datos globales separados en `Sistema - no modificar`, manteniendo identidad por FileId, IDs y appProperties.
- Migración idempotente y reanudable desde `Game Sync Hub/app-info/profiles`, con journal persistente y conservación de FileIds, generaciones, conflictos y estado.
- La configuración muestra progreso y resultado, recarga la tarjeta inmediatamente, bloquea dobles configuraciones y mantiene separada la primera subida confirmada.
- Regresiones con Drive falso para nombres duplicados/renombrados, fallos, recuperación, ausencia de secretos, proveedor local, Normal/Demo y auditoría; Google real no se usa automáticamente.

## 0.3.5 — Fase 3.5: Hotfix de arranque WPF

- Corregidos los bindings informativos getter-only de cuenta y scope de Google Drive con `Mode=OneWay`; no se añadieron setters ficticios.
- URI pack de recursos calificadas con el ensamblado para carga estable desde la aplicación y el host STA de pruebas.
- Añadida regresión WPF que carga recursos, `MainViewModel`, `MainWindow` y todas las secciones, más smoke aislado del OneFile Normal/Demo sin OAuth real.

## 0.3.4 — Fase 3.4: Google Drive directo y OAuth seguro

- OAuth 2.0 Desktop mediante navegador externo, Authorization Code, PKCE S256, `state`, callback aleatorio en `127.0.0.1` y scope exclusivo `drive.file`.
- Importación validada del JSON Desktop y almacenamiento de configuración/refresh token con DPAPI `CurrentUser`; access tokens solo en memoria.
- `GoogleDriveSyncProvider` reutiliza el motor local-first: raíz por FileId/appProperties, generaciones inmutables, subida reanudable, SHA-256, HEAD como commit final con control concurrente, descargas a staging, offline y conflictos.
- Migración SQLite 7 con metadata remota, transferencias y mapeos no secretos; UI funcional en Sincronizar/Ajustes y Demo totalmente simulada.
- Pruebas automáticas y validación aislada en `C:\GameSyncHub_Test`; no se usó una cuenta Google real. Mando, modo consola funcional y diseño visual final siguen pendientes.

## 0.3.3 — Fase 3.3: Sincronización local-first y conflictos

- Caché local controlada como destino estable del junction; el juego no trabaja directamente sobre la carpeta remota.
- `ISaveSyncProvider` y `LocalFolderSyncProvider` con disponibilidad/capacidad, manifests versionados, staging, SHA-256 completo, promoción recuperable y compare-and-swap de generación.
- Comparación de tres vías base/local/remoto, primera subida/descarga confirmadas, cambios idénticos sin duplicación, offline persistente y reconexión con detección de conflictos.
- Conflictos preservan ambas ramas y admiten conservar local, conservar remoto o mantener ambas sin fusión binaria ni elección automática por fecha.
- Migración SQLite 6 con backup preventivo, configuraciones, operaciones y conflictos; journals JSON, locks entre procesos, snapshots y recuperación idempotente.
- Integración funcional antes de lanzar y después de cada sesión, UI mínima en Sincronizar, Demo simulada y validación aislada mediante `scripts/validate-v033-sync.ps1`.
- No se implementan OAuth/API de Google Drive, mando ni modo consola funcional definitivo.

## 0.3.2 — Fase 3.2: Junctions locales seguros y rollback

- Junctions NTFS reales mediante `FSCTL_SET_REPARSE_POINT`, lectura/validación de `IO_REPARSE_TAG_MOUNT_POINT` (`0xA0000003`) y retirada exclusiva del enlace sin borrado recursivo del destino.
- Preparación transaccional persistente: validación conservadora, inventario SHA-256, snapshot local, staging verificado, backup del origen, journal SQLite/JSON, locks entre procesos y recuperación idempotente.
- Desvinculación predeterminada conservando progreso y restauración avanzada del estado previo; ambas conservan el destino y crean snapshot posterior.
- Migración SQLite 5 con backup preventivo y tabla `JunctionOperations`; auditoría encadenada ampliada a creación, verificación, manipulación, retirada, rollback y recuperación.
- Partidas integra preparación, verificación y las dos formas de desvinculación; lanzamiento bloquea junctions pendientes, ausentes o manipulados. Demo sigue simulada y Google Drive no se conecta.
- Validación NTFS real aislada en `C:\GameSyncHub_Test` mediante `scripts/validate-v032-junctions.ps1`.

## 0.3.1 — Fase 3.1: Estabilización del launcher y sesiones

- Corregida la resolución conservadora de accesos directos `.lnk` relativos sin búsqueda, escritura ni ejecución del acceso; destinos inexistentes o no EXE siguen bloqueados.
- La confianza se elimina al cambiar ejecutable, origen, argumentos, directorio, proceso esperado o tipo, y no reaparece al revertir hasta una nueva confirmación.
- Recuperación de sesiones idempotente: llamadas repetidas reutilizan un único seguimiento y una única auditoría, sin duplicar duración ni horas.
- Validación real aislada ampliada a EXE, LNK válido/roto/prohibido, cancelación, doble lanzamiento, wrappers, heartbeat, cierre/recuperación, Normal/Demo, OneFile y ausencia de residuos.
- Sin cambios de esquema ni operaciones sobre saves, junctions, snapshots, nube o sincronización.

## 0.3.0 — Fase 3A: Launcher, sesiones, horas jugadas y evolución del shell

- Launcher local real para EXE y destinos EXE resueltos desde LNK, sin shell, elevación, scripts ni comandos concatenados; primer uso confirmado por instalación y firma revocable al cambiar el destino.
- Detección del PID iniciado y proceso principal, handoff controlado, prevención concurrente de doble lanzamiento y errores estructurados sin cerrar la aplicación.
- Sesiones SQLite con estados, PID/hora de proceso, heartbeat, recuperación, duración monotónica y actualización transaccional e idempotente de horas rastreadas.
- Cierre con sesión activa, preferencia visible/minimizar, restauración al finalizar y launcher Demo simulado con datos separados.
- Navegación principal reducida a Inicio, Juegos, Partidas, Sincronizar y Ajustes; auditoría, Legacy, Demo, Acerca de y vista previa de consola siguen accesibles como herramientas secundarias.
- Migración SQLite 4 con backup preventivo, columnas e índices de sesión; saves, junctions, snapshots, nube y sincronización permanecen sin operaciones reales.

## 0.2.5 — Fase 2.5: Hotfix de seguridad de perfiles de partidas

- El cierre se debía a una `InvalidOperationException` de ruta bloqueada que escapaba del controlador WPF `async void` al seleccionar una raíz crítica.
- Las rutas bloqueadas devuelven ahora un resultado controlado; las sospechosas requieren confirmación y cancelar no persiste nada.
- La migración SQLite 3 crea y verifica un backup previo, consolida duplicados equivalentes y añade un índice único por juego, dispositivo y ruta normalizada.
- La asociación se serializa, rechaza barra final/capitalización equivalentes y registra duplicados como omitidos; no copia ni modifica saves.
- Publicación OneFile normal/Demo validada sobre datos aislados, audit trail válido, `SavesDummy` intacta y 89 pruebas superadas.

## 0.2.4 — Fase 2.4: Pulido final de interfaz y flujo de detección

- El hero conserva el logo horizontal original, oculta visualmente su subtítulo incrustado mediante recorte WPF y muestra una única versión independiente y legible.
- Juegos detectados expone un solo flujo principal, **Analizar carpeta**; se retiran de la interfaz las ubicaciones habituales, Reanalizar, Limpiar resultados y Nueva búsqueda.
- Cada análisis sustituye automáticamente los candidatos temporales anteriores; Cancelar análisis solo aparece mientras el proceso está activo.
- Revisar, Usar existente, Otra edición e Ignorar permanecen en una única línea y explican su efecto mediante tooltips accesibles.
- Build Release sin advertencias ni errores, 75 pruebas y validación OneFile real normal/Demo completadas; recursividad desactivada produjo 1 candidato y activada produjo 2 sin acumulación.

## 0.2.3 — Fase 2.3: Ajuste final de branding y detección

- El subtítulo del hero se presenta a 15 pt, semibold, con contraste alto y realce sutil sobre el logo horizontal original sin modificar el branding fuente.
- Los candidatos muestran iconos EXE/LNK extraídos mediante el servicio existente, con placeholder consistente, escalado de alta calidad y un tamaño más legible en la lista compacta.
- El análisis de carpeta conserva únicamente `.exe` y `.lnk` como candidatos revisables; BAT, CMD, URL, INI, DLL, JSON, TXT y demás tipos se descartan antes de revisión.
- Se amplía la exclusión de instaladores, actualizadores, desinstaladores, crash handlers, redistribuibles, soporte y herramientas auxiliares; el ejecutable más probable se ordena primero dentro de una carpeta.
- Build Release, 74 pruebas automatizadas y validación visual OneFile normal/detección/Demo completados sin cambios de SQLite ni funciones de Fase 3; la confirmación manual de importación queda pendiente en un escritorio desbloqueado.

## 0.2.2 — Fase 2.2: Corrección de branding, layout, Demo y detección

- Recuperado el logo horizontal en los heroes con escalado WPF de alta calidad; corregidos labels, rutas y acciones que podían quedar ajustados o truncados.
- La carpeta seleccionada y las ubicaciones habituales son alcances separados y explícitos; la recursividad manual está visible y desactivada por defecto.
- Cada análisis sustituye candidatos anteriores; se añaden Reanalizar, Limpiar resultados, Nueva búsqueda y diagnóstico de archivos, tipos, duplicados y errores.
- Deduplicación de rutas equivalentes y LNK/destino, exclusión segura de BAT/CMD y confianza más conservadora para herramientas y aplicaciones generales.
- Tras importar, los procesados desaparecen, la Biblioteca se refresca y permanecen únicamente los pendientes o fallidos.
- Ajustes permite reiniciar normal/Demo y restablecer exclusivamente `%LOCALAPPDATA%\GameSyncHub\Demo\` con confirmación fuerte.
- 71 pruebas automatizadas superadas sin modificar SQLite ni activar funciones de Fase 3.

## 0.2.1 — Fase 2.1: Corrección de usabilidad y contraste

- La ventana principal abre maximizada con barra nativa y conserva minimizar, restaurar, maximizar y cerrar.
- El hero usa el icono cuadrado oficial y un wordmark WPF legible, sin depender del texto integrado en el logo horizontal.
- Biblioteca incorpora filtros oscuros con labels y estados legibles; Añadir/Editar juego queda completamente tematizada y con labels visibles.
- Juegos detectados usa filas compactas que conservan nombre, tipo, origen, confianza, advertencias, duplicados, selección y revisión.
- Se añade una recomendación visible para probar con Demo o datos temporales; launcher, junctions, snapshots y nube permanecen deshabilitados.
- Validaciones de layout no dependientes de píxeles; 60 pruebas superadas.

## 0.2.0 — Fase 2: Biblioteca local y detección segura de juegos

- Biblioteca SQLite persistente con instalaciones por dispositivo, búsqueda, ordenación, filtros, favoritos, categorías, archivado y retirada local no destructiva.
- Alta y edición manual desde EXE, LNK, URI o ficha vacía; inspección local de metadatos e iconos y lectura de accesos directos mediante Windows Shell COM sin ejecución.
- Detección cancelable limitada a escritorios, menús Inicio y carpetas autorizadas, con confianza, advertencias, revisión, duplicados y resolución explícita.
- Asociación segura de perfiles de saves sin mover datos ni crear junctions; importación conjunta SaveSyncGUI en modo de solo lectura respecto al origen.
- Migración SQLite 2 transaccional, audit trail ampliado, Demo aislado y 56 pruebas superadas.

## 0.1.2 — Fase 1.2: Pulido visual inicial

- Asistente más compacto con botones persistentes y bienvenida distribuida en dos columnas, sin scroll vertical forzado.
- Cabecera única con logo horizontal, insignia de fase segura y stepper compacto con estados actual, completado y pendiente.
- Splash decorativo integrado mediante `ImageBrush`, bordes redondeados, overlay oscuro y sombra tenue, sin modificar el PNG.
- Hero superior del shell integrado y sidebar equilibrado; se elimina la repetición del logo horizontal en el contenido.
- Validaciones de versión, cinco pasos, scroll fallback y hashes del branding original; 42 pruebas superadas.
- Publicación OneFile autocontenida v0.1.2 para win-x64.

## 0.1.1 — Fase 1.1: Corrección visual y publicación OneFile

- Tema oscuro global dividido en colores, pinceles, tipografía y controles.
- MainWindow, asistente, diálogos, navegación, tarjetas y estados rediseñados con contraste consistente.
- Barra de título nativa oscura mediante `DwmSetWindowAttribute`, con fallback Windows 10/11 y logging no bloqueante.
- Ajuste al área de trabajo para escalas 100 %, 125 % y 150 %.
- Eliminada la referencia innecesaria a `Microsoft.AspNetCore.App`; se usan paquetes `Microsoft.Extensions.*` específicos.
- Publicación Windows x64 autocontenida OneFile, sin trimming, DLL, PDB o runtime JSON sueltos.
- Añadidas validaciones de tema; 40 pruebas superadas.

## 0.1.0 — Fase 1: Base segura

- Nueva solución .NET 8 WPF con MVVM e inyección de dependencias.
- SQLite local, migración inicial, repositorios y separación normal/Demo.
- Audit trail JSONL append-only con cadena SHA-256, índice SQLite y exportación redactada.
- Validador central de rutas e importador SaveSyncGUI exclusivamente de lectura.
- Asistente de primer arranque, Dashboard y pantallas base con branding oficial.
- Servicios futuros marcados como Read Only, Dry Run, Mock o Not Implemented.
- Auditoría de SaveSyncGUI 2.6.52, documentación, scripts, pruebas y publicación win-x64.
