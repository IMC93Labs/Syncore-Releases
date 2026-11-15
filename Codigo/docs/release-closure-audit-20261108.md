# Auditoría de cierre de SynCore — 8 de noviembre de 2026

Base exacta: `artifacts/test-release-20261108-cloud-issues-save-audit4`. El motor de base tiene SHA-256 `289A809A18FB5AE7902B60775413D99260666C5ED64F7036C6BE01E0145A5EAD` y la aplicación `11B6815007330BC48318A55F84F705A59A57E40BDB98E40D171FF412593BBE78`. Se conserva esa candidata, la instalación habitual y las partidas reales.

## Alcance

Revisión acotada de recuperación, coordinación con sesiones abiertas, agente residente, diagnóstico de inicio/cierre, seguridad del actualizador y estados visibles de partidas. Se comprueban también recursos WPF y disposición del panel de nube, sin rediseñar la interfaz ni cambiar dependencias o versión de producto.

## Correcciones

- **Reparación frente a una sesión nueva o viva.** Se verifica de nuevo el estado después de adquirir el bloqueo. Una reparación no normaliza ni sustituye una sesión que sigue ejecutándose, aunque SQLite conserve un estado antiguo. La compatibilidad con migraciones antiguas se limita a sesiones con fin registrado y sin proceso vivo; las sesiones inciertas se conservan.
- **Un diario inaccesible no detiene otros juegos.** La reconciliación aísla fallos de lectura/escritura por operación o sesión, preservando la evidencia y propagando la cancelación. Otro juego puede completar su recuperación. Tampoco se elimina una referencia terminal si su proceso sigue vivo.
- **Revisión de conflictos y rutas.** Se aplica la validación existente de identificadores antes de construir el archivo temporal de lectura canónica. Una identidad remota absoluta no puede crear un paquete fuera del staging.
- **Agente que pierde el canal de órdenes.** Una excepción de un comando o su cancelación no cierra permanentemente la escucha IPC; los siguientes Ping y comandos siguen respondiendo. La cancelación del agente termina su escucha.
- **Diagnóstico de solo lectura.** Un `instance-status.json` o su temporal sin permiso de escritura no aborta el inicio o cierre del agente. El estado en memoria sigue actualizándose y el archivo converge cuando se recupera la escritura. Se preserva el archivo inaccesible.
- **Actualización durante una restauración.** La evaluación previa y final del actualizador incluye la recuperación local en curso y las operaciones de reparación pendientes. No se considera seguro instalar mientras se ejecuta una restauración, aunque no exista una transferencia cloud visible. Una tarea completada o cancelada deja de bloquear sin depender de cuándo se limpie su registro.
- **Estados visibles coherentes.** Un bloqueo de la generación local pendiente muestra revisión y su causa. Los bloqueos históricos ya integrados no reaparecen. Una recuperación pendiente no se anuncia como juego en ejecución ni como sincronización terminada. La marca de paquete verificado exige identidad coherente de juego, conjunto y paquete.

## Validación

Evidencias en `artifacts/release-closure-audit-20261108/`.

- Reproducción contra los DLL exactos de audit4: 29 casos, 23 fallos y 6 controles correctos. Son fallos de pruebas, no 23 defectos independientes. Se añadieron controles de sesión antigua incierta y de sesión terminal con proceso vivo y sin fecha de cierre, hasta 31 casos nuevos.
- Validación dirigida final: 161 casos correctos, incluyendo el ajuste de compatibilidad. Repetición independiente de los 31 casos nuevos: correcta. La primera batería de 141 casos y la repetición de los 30 casos iniciales se conservan como evidencia anterior al ajuste.
- Core: 30 pruebas correctas. Importador antiguo: 6 correctas.
- Validación final: 1013 pruebas de regresión amplia y 384 del paquete combinado correctas; cero fallos, abortadas u omitidas. Los tres casos de disposición WPF y sus capturas finales también son correctos y están revisados.
- Completadas dos matrices de 35 terminaciones de procesos, más 16 escritores concurrentes: 86 cierres recuperados correctamente, con checkpoint confirmado y recuperación desde otro proceso. Candidata, compilación, pruebas y worker usan el mismo hash del motor.

El primer intento de validación tras activar el entorno restringido no consiguió conectar vstest con testhost y fue anulado antes de ejecutar casos. Se conserva separado de la ejecución posterior autorizada con perfiles sintéticos; no se cuenta como fallo del producto. No se usan partidas ni Drive reales. Las baterías se solapan y sus cantidades no se suman.

La primera regresión amplia registró 1012 casos, con un único fallo: la normalización de una sesión antigua ya sincronizada sin fecha de cierre. Se limita la compatibilidad a retirar referencias terminales durante reconciliación; las decisiones normales siguen exigiendo cierre, y cualquier PID vivo o identidad incierta sigue protegido. Se conserva esa reproducción; la batería final de 1013 casos sobre el ajuste termina sin fallos.

## Identidad del binario y aspecto

Se compararon los binarios administrados mediante lectura offline de PE y CIL, sin ejecutar sus servicios. La herramienta local normaliza firmas y referencias de metadata, y registra los alias de clases generadas cuya numeración cambia al recompilar. El único método común de código propio que cambia es `MainViewModel.get_UpdateSafety`; se añaden el getter de operaciones activas y sus helpers previstos. Dos métodos adicionales modificados pertenecen a WinRT generado. No hay métodos eliminados. Referencias de ensamblados, recursos de manifiesto, bytes de recursos administrados y recursos nativos coinciden. El autocontrol de la herramienta contra el mismo PE no produce diferencias. Este resultado no equivale a una prueba formal de equivalencia de todo el programa.

REA no estaba conectado ni disponible en el entorno. Los informes `app-cil-normalized.json` y `app-cil-normalized-selfcheck.json` proceden de la herramienta offline local, no de evidencia REA. No se instaló software ni se cambió la configuración de herramientas.

Se revisaron tres capturas WPF con datos simulados a escalas solicitadas del 100 %, 125 % y 150 %, junto con las comprobaciones de accesibilidad de botones y desplazamiento del panel. Los tamaños efectivos fueron 960×640, 1440×900 y 1724×977; WPF ajustó la ventana mayor al escritorio disponible. No se detectó un defecto visual que justificase cambiar el diseño. Estas capturas no arrancan los servicios de producción.

## Candidata y límites

Candidata preparada: `artifacts/test-release-20261108-production-closure/SynCore.exe`, sustituyendo solo `SynCore.dll` y `SynCore.Infrastructure.dll` respecto de audit4. Los 2496 archivos restantes de aplicación, runtime, ejecutable, ayudas y dependencias se conservan por hash; se actualizan los tres documentos de validación e integridad. SHA-256 de la aplicación: `748E8327858BA8CDE54975E1BB432BDE4EB2CAA7FE172F3B19EE72CD48764E22`. SHA-256 del motor: `5FE355B8E666C6BF2B901AFD9E5874961017E7088EEEDD6CCEB6007097B90919`. No hay instalador, publicación oficial ni cambios en la instalación habitual.

Pendiente de aceptación antes de producción: uso en dos PCs con Drive real y cortes físicos controlados. La terminación de procesos no simula todos los fallos de hardware. Se conserva el límite de seguridad de audit3/audit4: una identidad remota ya retirada tras un periodo prolongado sin conexión requiere recuperación revisada, manteniendo la copia local. Las variantes ambiguas no se eligen automáticamente. Una batería sin fallos no garantiza la ausencia de todo defecto posible.

## Archivos

Motor e integración: `ResilientCloudEngine.cs`, `CloudAgentHost.cs`, `ApplicationInstanceCoordinator.cs` y `GameCloudStatusService.cs` de `src/SynCore.Infrastructure/`.

Aplicación: `src/SynCore.App/MainViewModel.cs` y `src/SynCore.App/Services/SaveRepairOperationCoordinator.cs`.

Pruebas: `ClosureRecoveryTests.cs`, `ClosureLifecycleTests.cs`, `ClosureStatusTests.cs` y `ClosureUpdateSafetyTests.cs` de `tests/SynCore.Infrastructure.Tests/`.

Informe: `docs/release-closure-audit-20261108.md`. Scripts, inventarios, comparación offline y resultados quedan en el directorio de evidencias.
