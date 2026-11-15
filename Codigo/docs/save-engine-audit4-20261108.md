# Cuarta auditoría del motor de partidas — 8 de noviembre de 2026

Base exacta: `artifacts/test-release-20261108-cloud-issues-save-audit3`, motor SHA-256 `D2DD39631246593D988D36C80E9238227ABB67399F815208334EE15B77369E74`. No se modifica la candidata de base, la instalación habitual ni partidas o Drive reales.

## Correcciones reproducidas

- **Decisiones antiguas frente a una sesión nueva.** Resolución, reconciliación sintética y restauración de conflictos comprueban de nuevo sesión, estado y migración tras adquirir el bloqueo. La resolución vuelve a leer el conflicto; una restauración no usa una rama descartada que cambió durante la espera. Se distingue una referencia residual a una sesión terminal cerrada de una sesión viva, incierta o con identidad ajena. Los controles comprueban que las decisiones válidas siguen completándose.
- **Diarios concurrentes.** Las escrituras y el borrado de promociones se coordinan por archivo, tanto entre instancias como entre procesos; el sistema operativo libera el bloqueo al morir el escritor. Las lecturas permiten sustitución atómica del archivo abierto. Dos escrituras antiguas ya no pueden rotar y perder un checkpoint terminal.
- **Corrupción que conserva JSON válido.** Los nuevos checkpoints de operación y promoción añaden un checksum canónico; una alteración de estado o ruta no autoriza reconciliación o limpieza. Los formatos antiguos siguen siendo legibles. Si existe una copia anterior verificada, se usa sin borrar la evidencia dañada; una escritura posterior conserva ese último backup sano.
- **Archivo sustituido entre validación y extracción.** SHA, manifiesto, validación de entradas y extracción usan el mismo handle, abierto sin compartir escritura o borrado. Se evita validar un ZIP y extraer otro.
- **Staging redirigido.** Se rechazan junctions en la raíz y en los componentes internos de extracción. Las pruebas conservan los archivos de los destinos externos y permiten una junction legítima por encima del staging.
- **Revisiones remotas incoherentes.** La revisión fuerte rodea la lectura de metadata y bytes de paquetes y commits históricos. Se valida también su carpeta gestionada. Los recursos reasignados o movidos no reciben una reparación autorizada por datos antiguos; una carrera repetida se detiene de forma acotada.
- **Fuente local cambiada antes de CAS.** Se comprueban tamaño y hash del buffer que realmente se enviará. Un cambio posterior del archivo no cambia ese buffer; una fuente ya alterada no alcanza la escritura condicional.
- **Identificadores remotos usados como rutas.** Se rechazan nombres absolutos, componentes de directorio y otras rutas inseguras antes de crear descargas, staging o extracción auxiliar. Se exige además que el PackageId del manifiesto coincida con el commit. Un commit corrupto no puede escribir un paquete en otra ubicación ni registrar una identidad distinta de la validada.

## Evidencias y cierre

Evidencias en `artifacts/save-engine-audit4-20261108/`. Se guardan las reproducciones y los resultados iniciales, incluidos los fallos de prueba corregidos, separados de la validación final.

- 61 casos nuevos dirigidos correctos, también en su repetición independiente; 64 dirigidos correctos al incluir tres regresiones antiguas de compatibilidad. Reproducción con el DLL exacto de audit3: 51 casos, 41 fallos y 10 controles correctos; los fallos de pruebas no equivalen a 41 defectos independientes. Los casos de extracción que necesitan un checkpoint interno se reprodujeron aparte antes de corregir el codec.
- Validación final: 940 pruebas generales, 30 de Core y 329 del paquete combinado correctas; cero fallos, abortadas u omitidas. La repetición dirigida de los 61 casos nuevos también termina sin fallos.
- Completadas dos rondas independientes de 35 cierres de procesos en subida, descarga y escritura de diarios, más cuatro grupos de cuatro escritores simultáneos terminados durante la escritura del mismo diario: 86 terminaciones recuperadas correctamente. Cada caso confirma que alcanzó el checkpoint y recupera desde otro proceso. Se verifica que worker, paquete y código compilado tienen el mismo DLL del motor.
- Se excluyen de la regresión las clases opcionales de Drive real. Las baterías se solapan y sus cantidades no se suman. Los cierres de procesos no equivalen a un corte físico de alimentación ni a una garantía frente a fallos de hardware.

Se hizo una segunda pasada adversarial de los cambios, con controles de archivado legítimo, respuesta de reparación perdida, ganador de CAS, duplicados y compatibilidad con diarios antiguos. Tras las correcciones se repiten las baterías; no se afirma que las pruebas puedan demostrar la ausencia de todo defecto posible.

La primera regresión amplia registró un fallo de compatibilidad del nuevo bloqueo de sesiones residuales: se corrigió y se añadieron controles de sesión cerrada e identidad inconsistente. Una ejecución intermedia se interrumpió deliberadamente para incorporar esta última comprobación antes de repetir la batería completa. Esos resultados iniciales se conservan y no forman parte de la validación final.

## Entrega y límites

Candidata local: `artifacts/test-release-20261108-cloud-issues-save-audit4/SynCore.exe`, conservando los 2497 archivos restantes de la aplicación y dependencias de audit3 por hash y sustituyendo solo `SynCore.Infrastructure.dll`; se actualizan los tres documentos de validación e integridad. SHA-256 del motor: `289A809A18FB5AE7902B60775413D99260666C5ED64F7036C6BE01E0145A5EAD`. No se publica una release oficial ni se cambia la versión de producto.

Pendiente: validación en dos PCs con Drive real y cortes físicos controlados. Se mantiene el límite documentado en audit3: una identidad remota ya retirada tras un largo periodo sin conexión requiere recuperación revisada, conservando la copia local. Las variantes ambiguas no se eligen automáticamente.

## Archivos

Motor: `src/SynCore.Infrastructure/ResilientCloudEngine.cs`, `DurableCloudJournalStore.cs`, `SavePackageCodec.cs` y `GoogleDriveImmutableCloudStore.cs`.

Pruebas: `tests/SynCore.Infrastructure.Tests/Audit4DecisionConcurrencyTests.cs`, `Audit4DurableIntegrityTests.cs`, `Audit4ApplyIntegrityTests.cs` y `Audit4RemoteRepairTests.cs`.

Informe: `docs/save-engine-audit4-20261108.md`. Inventarios, scripts y resultados se conservan en el directorio de evidencias.
