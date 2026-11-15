# Validación física de SYNCORE — 10 de noviembre de 2026

Estado: **2.2.7 instalada y comprobada en ambos equipos, incluida la revisión 2 del instalador; intercambio A1/B2 verificado por SHA-256 y última sesión sincronizada**. Publicada como [última versión estable](https://github.com/IMC93Labs/Syncore-Releases/releases/tag/v2.2.7) el 10 de noviembre de 2026, a las 18:33:28 UTC. Los cuatro adjuntos publicados coinciden con su descarga completa y los digests del servidor; los adjuntos de la 2.2.6 permanecen intactos.

## Alcance y protección de datos

Se observaron dos equipos físicos con SYNCORE 2.2.6 y la misma cuenta de Google Drive, accediendo al segundo mediante TeamViewer. Se creó exclusivamente la ficha sintética `SYNCORE VALIDACION REAL 20261110`, GameId `c20c205c-a626-4765-a1cd-eb7bc4f08547`, con WinRAR ya instalado como proceso de prueba y una carpeta nueva en Documentos. No se iniciaron juegos reales.

Se registraron SHA-256 de 467 archivos de partidas reales del primer equipo (781.437.690 bytes). Las comprobaciones intermedia, posterior a las 1.122 regresiones y posterior al intercambio físico A1/B2 confirmaron cero modificaciones. No existe inventario de hashes previo de todas las partidas del segundo equipo; allí solo se abrió el proceso sintético.

## Hallazgos y correcciones

| Hallazgo | Corrección localizada |
|---|---|
| Segundo PC: indicador gris con 0 incidencias y 0 operaciones pendientes, debido a 12 juegos no instalados | El resumen general considera los juegos configurados; conserva los avisos individuales y la prioridad de errores reales. |
| Primer lanzamiento mientras terminaba la protección inicial: `PackagePending → PreflightChecking` inválido | Utiliza el inicio local existente únicamente después de sellar una generación durable y verificada, con revalidación de las guardas locales. |
| Una publicación antigua podía alterar el estado o la sesión nueva al fallar o detectar un conflicto | Los checkpoints remotos y los fallos releen el estado bajo el bloqueo local, conservando la nueva sesión y sus generaciones. |
| Restauración del segundo PC detenida si no existían las carpetas padre | Crea los padres después de verificar el paquete; rechaza archivos y puntos de reanálisis en los antepasados. |
| Aviso de reparación auxiliar para una ficha remota aún no configurada | Omite la reconstrucción automática de metadatos sin copia ni fuentes locales. Las copias configuradas conservan sus verificaciones estrictas. |
| Abrir SYNCORE directamente desde el instalador podía heredar RedirectionGuard y rechazar la verificación de una unión con error Windows 448 | Revisión 2 con Inno Setup 6.7.4, protección conservada y apertura desde el acceso directo después de cerrar Setup. El actualizador mantiene su ruta independiente. |

El fallo de restauración se detuvo de forma segura. Con 2.2.7 se reutilizó la operación pendiente y se completó la configuración sin crear manualmente los padres. El primer instalador requirió cerrar su proceso hijo y abrir SYNCORE desde el acceso directo por la herencia de RedirectionGuard; esta causa motivó la revisión 2 del empaquetado, sin cambiar los binarios del motor.

## Comprobación física completada

- A1: PC principal → Drive → segundo PC, 85 bytes, SHA-256 `BA3FE56B6F17BE6147C40ED0F86949556586ACE95A20243E05C35C8C48DC6F1D`.
- B2: modificación desde el segundo PC durante una sesión sintética; cierre del proceso, publicación y descarga por SYNCORE al principal. SHA-256 del archivo recibido independientemente mediante TeamViewer y de las rutas original y activa del principal: `FD0737BA3E2CE3A5C7EC899E6ACE94F4EDB3A21CA35AEF7410DFD4E6BE49D339` (85 bytes).
- Ambos equipos conservaron Drive conectado y mostraron «Comprobación correcta». Los juegos no instalados dejaron de producir el indicador gris incorrecto.
- La sesión local de retorno B2, `1c9e1a53-34c7-4d5a-8436-d8b5c9491e91`, terminó a las 17:33:13 UTC y consta como `Synced`. La comprobación posterior conservó el hash de B2 y confirmó otra vez los 467 archivos reales intactos.
- Los cuatro archivos protegidos de credenciales permanecieron idénticos durante la instalación local. Tras arrancar, tres continuaron idénticos; `account.dat` se volvió a guardar al actualizar `LastVerifiedUtc`, comportamiento existente de `ResolveExistingRootAsync`. La descarga real de B2 confirmó acceso a la cuenta anterior sin volver a autenticar.
- La desconexión temporal de TeamViewer ocurrió después de guardar B2; no se cortó la red de Drive ni se simuló un apagado físico. No se presenta esa desconexión como prueba de caída de red o de alimentación del motor.
- La revisión 2 terminó correctamente en los dos equipos: Inno Setup 6.7.4, RedirectionGuard activo, provisión del broker con salida 0 y sin reinicio de Windows. Se omitió reprovisionar componentes opcionales ya existentes mediante `/TASKS=""`.
- Antes de abrir el acceso normal no había ningún proceso SYNCORE instalado en el principal; el segundo PC tampoco abrió automáticamente su ventana. Ambos arrancaron desde sus accesos normales y completaron la comprobación de salud con Drive conectado y «Comprobación correcta».
- Los dos primeros intentos automáticos de elevación local se cancelaron antes de iniciar la instalación. No se modificó la seguridad de Windows: el usuario abrió los accesos preparados y aceptó los permisos personalmente. Los registros finales de ambos equipos están cerrados y acreditan instalación completa.

## Candidata preparada

- Instalador revisado: `artifacts/publication-2.2.7-20261110-installer-fix/output/SynCore-Setup-v2.2.7.exe`.
- Tamaño: 354.449.074 bytes.
- SHA-256: `1225B82553DEE706D4F890FABD1FB3B63F85EEB10D8BB91EAFE333C72687A4B8`.
- Inno Setup 6.7.4 portable oficial verificado; compilador del sistema y registro conservados. El instalador anterior se conserva como evidencia.
- Binarios probados idénticos por SHA-256 a los incluidos en el payload.
- 1.122/1.122 pruebas de regresión final correctas.
- 94/94 pruebas de actualización, credenciales y bloqueos durante restauración/reparación correctas.
- 48/48 pruebas visuales y de estados correctas.
- 48 comprobaciones de empaquetado, versión, broker y componentes de vídeo correctas.
- Revisión del instalador: 28/28 contratos Python y 2/2 contratos C# correctos. El primer intento C# se anuló por conexión del testhost en el aislamiento; el reintento autorizado fuera del aislamiento pasó los dos casos.
- Cuatro contratos de entrada del helper/broker correctos, sin sesiones ni cambios de dispositivos.
- Conexión real de solo lectura a Drive comprobada con los binarios 2.2.6 y 2.2.7; cuatro archivos estables de credenciales conservados antes de instalar.
- Comparación CIL de seis componentes: Core, Legacy, helper y broker sin cambios funcionales; App e Infrastructure limitados a los deltas revisados y vinculados a hashes exactos. La correspondencia de métodos generados no descarta métodos.

Evidencias: `artifacts/physical-two-pc-validation-20261110`, `artifacts/publication-2.2.7-20261110` y `artifacts/publication-2.2.7-20261110-installer-fix`. El inventario original de fuentes del binario se conserva; la revisión 2 registra por separado los tres cambios de empaquetado y pruebas. El árbol de fuentes privado contiene cambios anteriores; no se ha publicado su contenido ni se ha alterado el release 2.2.6.

## Publicación y alcance final

El release estable es `v2.2.7`, ID `440750038`, con cuatro adjuntos y el instalador SHA-256 `1225B82553DEE706D4F890FABD1FB3B63F85EEB10D8BB91EAFE333C72687A4B8`. La documentación pública se publicó en el commit `b25b36219d89c0030d28b85e47b725b244803e37`. No se publicó código privado ni registros del usuario.

El actualizador del binario congelado 2.2.6 detectó la 2.2.7 publicada y validó el tamaño y SHA-256 del manifiesto real. Esta comprobación no descargó ni ejecutó Setup, no utilizó perfiles de producción y no escribió credenciales.

El usuario autorizó retirar la ficha sintética de ambos equipos y su contenido en Drive, conservando las copias locales y las evidencias A1/B2. Drive rechazó el DELETE de su carpeta con HTTP 403 `appNotAuthorizedToChild`; SynCore conservó el borrado pendiente y no lo dio por completado. Un único reintento con la DLL de producción y sus validaciones completas confirmó ese motivo. Los 32 descendientes visibles, incluida la consulta de papelera, declaran autorización y capacidad de borrado: no se pudo identificar el hijo que provoca el rechazo y no se amplió el acceso de la aplicación.

Tras el reinicio de ambos PCs realizado por el usuario, TeamViewer recuperó el escritorio del segundo equipo. Se retiró también allí la ficha mediante las confirmaciones de SynCore. Para resolver el rechazo de Drive, se movió exclusivamente la carpeta sintética de su espejo de Drive Desktop a `artifacts/cleanup-c20c205c/drive-copy`, después de validar el GameId, la ruta, la ausencia de puntos de reanálisis y los hashes de sus 32 entradas y 14 archivos (319.619 bytes). Todos los bytes se conservaron y Drive confirmó la raíz en papelera, recuperable. Esta alternativa operativa no corrige automáticamente la limitación de permisos `appNotAuthorizedToChild`.

El reintento normal de SynCore terminó correctamente en ambos equipos, sin editar sus bases de datos: las dos interfaces mostraron «Datos eliminados de Google Drive» y «Comprobación correcta». En el principal, SQLite de solo lectura confirmó `RemoteDeletePending=false`, error nulo, `RemoteContentDeletedUtc=2026-11-10T20:17:10.8172751Z` y ningún otro borrado pendiente. La finalización del segundo PC se comprobó por su interfaz; no se afirma haber inspeccionado su base de datos. La comprobación remota de solo lectura de las 20:15:10 UTC confirmó cero entradas de la prueba en el catálogo canónico y cero raíces activas asociadas. No queda pendiente la retirada de esta prueba.

La comprobación posterior conserva por SHA-256 los 467 archivos reales (781.437.690 bytes), las pruebas A1/B2, la unión original y la copia activa B2 del principal, y el archivo íntegro de Drive. La copia B2 del segundo equipo se recibió de nuevo mediante TeamViewer a las 20:13:40 UTC: 85 bytes y SHA-256 idéntico al validado. Quitar una ficha no desenlaza ni elimina sus copias locales.

Las comprobaciones realizadas no garantizan la ausencia absoluta de fallos futuros. Las interrupciones de proceso y fallos de red ensayados no equivalen a un apagado eléctrico físico, que no se realizó.
