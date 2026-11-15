# Guía de usuario — Fase 3.10

La tarjeta muestra **Crear primera copia segura**, **Sincronizar ahora**, **Reintentar sincronización** o **Revisar conflicto** según corresponda. La primera copia nunca se inicia al abrir la aplicación: confirma que se conservará un snapshot local y observa el progreso hasta **Todo sincronizado**.

Al pulsar **Jugar**, Game Sync Hub prepara automáticamente la partida. Si no hay conexión permite usar una caché íntegra y sincroniza después; si falta una copia local segura o existe conflicto, no lanza hasta informar. Al cerrar el juego espera que los archivos se estabilicen, crea snapshot y guarda los cambios. En conflicto, **Conservar ambas y decidir más tarde** es la salida segura.

La prueba real controlada está en `docs/MANUAL_REAL_DRIVE_TEST_v0.3.10.md` y solo puede usar `C:\GameSyncHub_Test\SavesDummy`.

## Historial — Fase 3.9

**Consolidar y reparar** recupera de forma genérica recursos de migraciones anteriores, incluida la metadata. Los identifica por ascendencia y FileId, une sus contenidos sin elegir por nombre o fecha, conserva los contenedores anteriores en Recuperación y mueve `profiles` a Legacy. Solo al verificar toda la estructura la tarjeta pasa a `LocalOnly` o `PushPending`; la primera subida sigue pendiente.

La navegación ya no comparte un scroll entre pantallas. Ajustes siempre abre arriba con el título visible; sus bloques de lanzamiento, Google Drive, Demo y herramientas avanzadas se adaptan al espacio disponible. Las listas largas pueden desplazarse dentro de su propia zona.

## Historial — Fase 3.8

**Consolidar y reparar** une de forma segura los contenidos de contenedores Drive duplicados en una única estructura canónica. No elige por nombre ni fecha, conserva FileIds y mantiene los contenedores anteriores en **Sistema - no modificar/Recuperación/Recursos duplicados**. La primera subida continúa siendo una acción posterior y confirmada.

Si una migración anterior quedó incompleta, **Configurar o reparar Google Drive** realiza primero un preflight sin escrituras. La reparación conserva partidas y FileIds, traslada el contenedor antiguo a **Sistema - no modificar/Legacy - profiles v1** y permite reintentar tras una interrupción. Una ambigüedad real se detiene con diagnóstico; nunca se elige por nombre o fecha. Reparar tampoco realiza la primera subida.

## Configurar Google Drive

1. En Google Cloud crea un cliente OAuth de tipo **Desktop App** y descarga su JSON. No publiques ni compartas ese archivo.
2. Abre **Ajustes → Sincronización → Google Drive → Importar configuración OAuth de escritorio** y selecciónalo.
3. Pulsa **Conectar cuenta**. Game Sync Hub abre el navegador del sistema y solicita únicamente `https://www.googleapis.com/auth/drive.file`.
4. Tras autorizar, se crea o recupera **Game Sync Hub Server**, identificada internamente por FileId y metadata aunque la renombres. La configuración y el refresh token quedan protegidos para tu usuario de Windows.
5. En **Sincronizar**, elige **Google Drive directo** para el perfil. Se mostrará `Game Sync Hub Server/Juegos/<juego>/<perfil>` y el resultado de la configuración inmediatamente.
6. Configurar no sube partidas. Pulsa **Sincronizar ahora** y confirma por separado la primera subida.

Las subidas crean generaciones y cambian HEAD únicamente tras verificar todos los archivos y el manifest. Las descargas pasan por staging y SHA-256. Offline permite jugar con una caché válida y deja cambios pendientes; al reconectar se detectan conflictos y se conservan ambas versiones. **Desconectar** retira la credencial local sin borrar datos; **Revocar acceso** además revoca el permiso, pero tampoco borra archivos locales o remotos.

Limitaciones de v0.3.4: una cuenta activa, Mi unidad, sin Picker ni Shared Drives. Demo simula Google y no abre OAuth. La suite automatizada usa un proveedor falso; una autorización real del usuario es opcional y debe hacerse con una cuenta/raíz de prueba.

El smoke real opcional solo se habilita con `GSH_GOOGLE_REAL_TEST=1`, `GSH_GOOGLE_OAUTH_CLIENT_JSON=<ruta autorizada>`, `GAMESYNCHUB_TEST_MODE=1` y `GAMESYNCHUB_DATA_ROOT=C:\GameSyncHub_Test\RuntimeData\GoogleReal`. El script solicita escribir `AUTORIZAR` antes de abrir el navegador, crea únicamente una raíz marcada `v0.3.4-real-smoke`, la conserva por seguridad y elimina la credencial local al terminar. Sin esas variables no accede a Google real.

## Flujo local-first

En **Partidas**, prepara la caché controlada. Game Sync Hub crea snapshot, copia y verifica el contenido, conserva el origen anterior y hace que la ruta del juego apunte por junction a `%LOCALAPPDATA%\GameSyncHub\SaveCache\<GameId>\<ProfileId>`. El junction nunca apunta al remoto.

En **Sincronizar**, configura una carpeta local o selecciona **Google Drive directo**. La carpeta local conserva todas las comprobaciones de ruta/capacidad; Drive usa la cuenta y raíz previamente verificadas en Ajustes.

**Comprobar cambios** calcula base/local/remoto por contenido. **Sincronizar ahora** solicita confirmación en la primera subida o descarga. Las transferencias usan staging y SHA-256; las versiones previas y snapshots no se eliminan automáticamente.

Sin conexión, la caché válida sigue siendo jugable y el estado queda `PushPending`. Al reconectar se vuelve a comparar el remoto. Si ambas ramas cambiaron, se conservan separadas y puedes **conservar local**, **conservar remoto**, **mantener ambas** o decidir después. No existe fusión automática ni elección por fecha.

**Desconectar proveedor** solo retira su configuración. No borra caché, remoto, snapshots, junction ni partidas.

## Preparar una carpeta

En **Partidas**, usa **Preparar carpeta para sincronización** y elige un destino local vacío. La previsualización muestra juego, rutas, archivos, tamaño, seguridad, sistema de archivos, snapshot y pasos reales. Tras confirmar, Game Sync Hub crea y verifica snapshot/copia, conserva la carpeta original como backup y activa el junction. El proveedor remoto se configura después en Sincronizar.

Con un junction activo se muestran origen, destino, última verificación, snapshot, backup y OperationId. **Verificar integridad** comprueba tag, destino y contenido.

## Desvincular y recuperar

**Desvincular conservando progreso** es la opción predeterminada: guarda snapshot actual, retira solo el enlace, restaura una carpeta normal con el progreso reciente y mantiene destino/backup. **Restaurar estado anterior** es avanzada: devuelve la carpeta original al estado previo, pero conserva el progreso nuevo en destino y snapshot posterior.

Una interrupción se revisa al iniciar. Solo se recuperan estados demostrablemente seguros; la ambigüedad bloquea la operación sin borrar copias. Antes de jugar, un junction ausente, manipulado, sin destino/snapshot o con operación pendiente bloquea el lanzamiento.

## Navegación

- **Inicio**: sesión actual, contador, favoritos, juegos recientes y últimas sesiones.
- **Juegos**: biblioteca, detectar juegos, añadir EXE/LNK, alta manual e importar SaveSyncGUI.
- **Partidas**: asociaciones de carpetas y estados de seguridad; no crea junctions ni snapshots.
- **Sincronizar**: proveedor de carpeta local o Google Drive directo, estado, pendientes, conflictos y acciones de sincronización.
- **Ajustes**: preferencia de lanzamiento, Demo, auditoría, diagnóstico, Legacy, Acerca de y vista previa de consola.

## Jugar

El botón **Jugar** solo está disponible para una instalación válida. Los accesos directos relativos se resuelven desde la carpeta del propio `.lnk`; si el destino no existe o no es EXE, no se inicia nada. En el primer lanzamiento se muestran origen, destino resuelto, argumentos, directorio y proceso esperado. **Cancelar** no inicia nada; **Jugar** confía en esa configuración para el dispositivo. Un cambio elimina la confianza anterior y vuelve a solicitar confirmación, aunque se revierta después.

Game Sync Hub puede permanecer visible o minimizarse, según **Ajustes → Al iniciar un juego**. Mientras el juego está activo muestra **Ejecutándose** y el tiempo transcurrido. Al terminar restaura la ventana si la minimizó, guarda la sesión y actualiza las horas rastreadas.

Si se intenta cerrar durante una sesión se puede seguir abierto, minimizar o cerrar el Hub. El juego nunca se cierra; la sesión queda recuperable. En el siguiente inicio se verifica PID y hora real antes de reanudar.

## Demo y límites

Demo se activa en Ajustes, usa datos separados y simula sesiones, junctions, OAuth/Drive, estados offline, pendientes y conflictos sin iniciar procesos, abrir navegador, crear enlaces ni escribir en remotos reales. Mando y modo consola definitivo continúan deshabilitados; la vista de consola es solo una referencia visual.
