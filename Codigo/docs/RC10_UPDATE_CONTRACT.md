# RC10 — A01 / A08

Baseline protegido: `caa8b1f469b43f14b5e7353e52e31c834597e3d1` (RC9).

## Distribución y migración

La RC se entrega como carpeta portable autocontenida win-x64. Hay que conservar
todos sus archivos. La actualización transporta esa misma carpeta en
`GameSyncHub-win-x64.zip`, acompañada de `update.json` schema 2. Dentro del ZIP,
`package.json` declara versión, release, commit, ProductVersion y tamaño/SHA-256
de cada archivo. El ZIP no contiene carpetas envolventes ni datos de usuario.

RC9 y versiones anteriores requieren una primera migración manual por carpeta
completa o mediante el futuro Setup: su updater antiguo no puede instalar este
contrato. RC10 rechaza el EXE único/schema 1. Las RC usan canal `rc`, que no se
ofrece como actualización pública estable. La release pública podrá utilizar
`GameSyncHub-Setup-v1.1.0.exe`; el instalador debe consumir el mismo payload y
contrato de procedencia. No se construye un instalador en RC10.

## Transacción

Se conserva el check background, coordinadores y presentación RC6. La operación
de preparación se ejecuta fuera del hilo UI y respeta la decisión existente de
cierre seguro. Primero se verifica SHA del ZIP, versión/commit, inventario
completo, dependencias declaradas en deps.json y ProductVersion de los binarios.
Se rechazan rutas que escapen, duplicados, enlaces y contenido no inventariado.

Se crea una carpeta hermana `.gsh-update-<id>` con `stage`, `worker`, plan y
diario. `worker` contiene una copia completa autocontenida del paquete validado;
su EXE mantiene el nombre GameSyncHub.exe. No es una copia aislada del apphost.
El helper se inicia sin elevación, desde su propia carpeta, y espera el cierre
del PID anterior. Un timeout aborta sin sustituir nada.

Con un bloqueo exclusivo por instalación y tras repetir la validación, el helper
renombra la carpeta actual a `backup` y `stage` a la ubicación de instalación.
Nunca superpone archivos ni actualiza solamente el EXE. Las dos generaciones se
conservan completas. El nuevo proceso debe devolver un nonce de este arranque;
no basta con encontrar un handshake anterior. El arranque ya existente escribe
la confirmación; no se modifica su UX ni se programa borrado de carpetas.

Si falla la aplicación o su arranque, se detiene el proceso nuevo antes de mover
su carpeta a `failed-<id>`, se restaura `backup` mediante rename y se abre V1.
Si Windows impide detener/mover, se conservan ambas generaciones para recuperar;
no se borra ni se mezcla contenido. Un corte entre renames puede dejar
temporalmente ausente la ruta de instalación, pero no una carpeta híbrida.

El diario se escribe con Flush(true). Para recuperar una interrupción del propio
helper se vuelve a ejecutar, una vez cerrada GSH:

```powershell
& '<carpeta hermana>\worker\GameSyncHub.exe' --gsh-update-helper --plan '<carpeta hermana>\update-plan.json'
```

La recuperación reconoce el backup existente y restaura V1; una transacción ya
confirmada no se vuelve a aplicar. La identidad PID/fecha/ruta evita detener un
PID reutilizado. Si un proceso mantiene archivos abiertos y no se puede recuperar,
cierre ese proceso antes de reintentar. No hay recuperación mediante tareas
programadas, servicios adicionales ni cambios al startup.

No se eliminan automáticamente backup, staging, worker ni intentos fallidos.
Los datos externos (biblioteca, saves, credenciales, configuración y Server) no
son destinos de la transacción. Cualquier archivo local añadido dentro de la
instalación anterior permanece en su backup íntegro; no se importa al payload
nuevo. El usuario puede recuperar esos archivos antes de retirar manualmente el
backup. La carpeta de instalación debe estar dedicada a los binarios.

## Broker RC9

El broker, su cliente protegido y runtime se distribuyen byte a byte desde RC9.
El manifiesto principal declara el commit RC10 de la aplicación y un
`BrokerSourceCommit` separado, RC9, para el componente reutilizado. Cada versión
embebida se contrasta con su propio commit declarado; nunca se atribuye a RC10 un
binario compilado en RC9. El inventario del broker está fijado por SHA-256 en la
configuración de release y todos sus archivos se verifican antes de copiar.

La actualización portable compara el inventario del componente actual con el
nuevo y, si existe el directorio protegido instalado, verifica sus hashes en
lectura. Cualquier cambio/incompatibilidad aplaza la actualización completa y
remite al instalador administrativo. Nunca escribe, detiene, configura ni
reemplaza el servicio real. Sin broker instalado, la instalación portable sigue
siendo válida; su instalación opcional conserva el flujo explícito RC9.

El futuro Setup debe adquirir exclusión de mantenimiento, cerrar/deferir sesiones
según las reglas existentes, finalizar sus dispositivos, detener el servicio,
respaldar íntegramente binarios/configuración protegidos, sustituir el conjunto
broker/cliente/runtime, mantener ACL e identidad de cliente RC9, iniciar y validar
el servicio y restaurar el conjunto anterior ante fallo. La modificación
administrativa puede pedir UAC una vez. El uninstaller deberá cerrar sesiones,
limpiar exclusivamente dispositivos registrados por GSH y retirar el servicio y
sus archivos propios, conservando datos de usuario salvo elección explícita.
Ninguno debe elevar GameSyncHub/helper, añadir comandos al IPC ni pedir UAC al
abrir un juego. RC10 no ejecuta ninguna de estas operaciones administrativas.

## Procedencia y publicación

A08 nacía de compilar con HEAD anterior y escribir después un SourceCommit nuevo.
El nuevo flujo es editar código/configuración/documentación → tests → commit
cerrado → publicar → verificar. `publish_portable.py` exige que la configuración
de release se cierre en ese mismo HEAD, rechaza cambios tracked (staged o no),
archivos fuente untracked y commits/versiones distintos. El único documento
untracked preexistente excluido, `Codigo/docs/RC7_FULL_APP_AUDIT.md`, se declara
explícitamente en el manifiesto y no forma parte de los inputs de compilación.

Con Python 3.11+ y SDK .NET 8.0.424, tras cerrar el commit:

```powershell
python Codigo/scripts/test_publish_portable.py
python Codigo/scripts/publish_portable.py --release v1.1.0-rc10 --source-commit <HEAD completo>
```

El build usa SourceRevisionId explícito, compilación determinista, PathMap y
warnings como errores. Comprueba ProductVersion de apphost y DLL propias antes
de generar manifiestos. Verifica de nuevo el árbol al terminar. La fecha procede
del commit; inventario/JSON se ordenan y el ZIP fija timestamps. La reproducibilidad
se define para iguales fuentes, SDK, dependencias restauradas y componente RC9.
No se ejecutan los binarios publicados para inspeccionar su procedencia.

`Versiones/v1.1.0-rc10` contiene la carpeta ejecutable y `package.json`.
`Codigo/artifacts/releases/v1.1.0-rc10` contiene ZIP, update.json y build log.
Resultados TRX/logs van a `Codigo/artifacts/rc10-tests`. Todos son outputs ya
ignorados por Git; no necesitan otro commit. Los scripts históricos de otras
releases se conservan como baseline y no son vías de publicación RC10.

## Validación aislada

`PortableUpdateRc10Tests` usa carpetas temporales, procesos fake y checkpoints
deterministas: carpeta completa/worker, fallos antes y después de renames,
arranque fallido, recuperación interrumpida, repetición, proceso imposible de
detener, hashes, dependencias omitidas, paquete incompleto, procedencia y broker.
`test_publish_portable.py` utiliza repositorios Git temporales y comprueba cierre,
árbol sucio, commits/versiones incorrectos y reproducibilidad de manifiesto/ZIP.
Se conserva y ejecuta la suite de presentación RC6. No se actualiza una
instalación real, no se modifica el servicio y no se usan cuentas/Drive reales.
