# Rendimiento y seguridad de nube — 15/09/2026

## Alcance y método

Se incorpora al código productivo únicamente la lectura concurrente limitada a cuatro commits. No se cambia el formato remoto ni se genera versión/instalador. El diseño incremental permanece fuera del producto.

Drive real, credencial habitual protegida por Windows, carpetas sintéticas aisladas gestionadas por `GoogleDriveProbeService`; ninguna partida real se modifica. El primer intento restringido falló al abrir DPAPI antes de operar en Drive; la ejecución autorizada usa el mismo proveedor de credenciales, sin exportarlas ni imprimirlas.

Partida: 13 archivos, 21.037.066 bytes: dos de 32 KiB, diez de 2 MiB y un archivo de 10 bytes. Contenido pseudoaleatorio determinista poco compresible. Primero se publica completa, después se modifican uno o dos archivos pequeños o grandes. Historial inicial de 25 generaciones, creciente; caché de carpetas precargada solo con IDs de la sonda.

La medición del motor empieza antes del sellado y termina al finalizar `ProcessRemoteQueueAsync`, incluida recuperación manual. La verificación adicional independiente posterior descarga y valida el paquete publicado y contrasta todos sus hashes con la fuente sintética. No se cuentan generación de datos, preparación del historial ni limpieza. Se comprueba `CanLaunchGameAsync` durante la subida; no se lanza un juego real.

Son pasadas exploratorias, no percentiles ni SLA: la latencia de Drive, el historial creciente y el contenido de Previous varían. La primera actualización pequeña secuencial también completa la transición de Previous desde la inicialización; tiene más llamadas y no debe utilizarse como comparación causal exacta. La batería local general se ejecutó concurrentemente durante parte del benchmark; no se pretende un laboratorio sin carga del equipo.

## Resultados del motor completo

Las medidas completas están en `Codigo/artifacts/cloud-benchmark/20260915/realistic-01/measurements.json`.

| Cambio lógico | Historial | Ciclo completo (s) | Fase historial (s) | Cuerpos enviados contabilizados (bytes) | Llamadas HTTP |
|---|---|---:|---:|---:|---:|
| Primera carga, 20 MiB | Concurrente | 61,30 | 5,04 | 42.092.094 | 152 |
| 1 × 32 KiB (*) | Secuencial | 71,52 | 17,43 | 21.114.603 | 132 |
| 1 × 32 KiB | Concurrente | 50,61 | 4,85 | 21.147.373 | 102 |
| 1 × 2 MiB | Concurrente | 55,19 | 5,06 | 25.276.143 | 103 |
| 1 × 2 MiB | Secuencial | 74,60 | 18,71 | 27.340.529 | 104 |
| 2 × 32 KiB | Secuencial | 79,35 | 18,26 | 23.277.754 | 112 |
| 2 × 32 KiB | Concurrente | 56,95 | 5,78 | 21.246.130 | 118 |
| 2 × 2 MiB | Concurrente | 56,93 | 5,60 | 29.503.673 | 119 |
| 2 × 2 MiB | Secuencial | 66,82 | 19,74 | 33.632.442 | 121 |

(*) Transición de Previous descrita arriba. Las filas están en orden de ejecución; no son clones idénticos del estado remoto. Incluso la variante secuencial de 4 MiB terminó más rápido que otra de 64 KiB: la variación de servicio y recuperación impide explicar el tiempo solo por bytes.

Resultado práctico de esta muestra: **50,6–57,0 s con historial concurrente** para 1–2 archivos modificados; **66,8–79,3 s secuencial**. No se promete que esos rangos cubran otras partidas o conexiones. La fase historial bajó de 17,4–19,7 a 4,8–5,8 s. No atribuir toda la diferencia del ciclo a ese cambio.

La recuperación manual concurrente tardó 23,9–28,8 s en esas actualizaciones, y paquete+verificación 6,7–8,5 s. No basta con dejar de enviar el paquete completo para llegar a 5–20 s conservando todo el resto intacto.

Las nueve pasadas terminaron y la sonda confirmó `Success=true`, `PendingIds=[]`, limpieza verificada e inventario de Juegos sin cambios. Se eliminaron solo los recursos sintéticos de esa sonda; las medidas y datos sintéticos locales se conservan.

## Qué miden los bytes y llamadas

`network.calls` cuenta solicitudes HTTP reales del cliente, incluidos reintentos si los hay; no métodos abstractos del adaptador. `requestBodyBytes` suma longitudes conocidas de cuerpos enviados: incluye datos y parte de metadatos, pero no cabeceras/TLS ni contenido JSON de longitud inicialmente desconocida. Por tanto es un mínimo contabilizado, NO un contador exacto de tráfico de red. No se capturan URLs, tokens ni cuerpos.

Aunque cambien 32 KiB, el motor actual sigue subiendo el paquete completo de unos 20 MiB. La carpeta manual es selectiva y además mantiene Previous. Esta combinación explica que los bytes transmitidos sean mucho mayores que el cambio lógico.

## Laboratorio incremental real: solo viabilidad de transporte

Se ejecutaron cinco pasadas adicionales contra Drive real con la misma distribución de archivos. Se conservó snapshot local consistente y paquete local completo verificado. Se subieron solo objetos nuevos y un manifiesto completo de 2.182 bytes. **Se descargaron y verificaron los 13 objetos en cada pasada, también los reutilizados**; no se tomó una propiedad hash como prueba de contenido.

| Cambio | Local + transporte + verificación (s) | Cuerpos contabilizados (bytes) | Llamadas HTTP |
|---|---:|---:|---:|
| Primera versión completa | 14,52 | 21.041.439 | 42 |
| 1 × 32 KiB | 8,20 | 35.221 | 18 |
| 2 × 32 KiB | 9,90 | 68.149 | 20 |
| 1 × 2 MiB | 10,99 | 2.099.605 | 18 |
| 2 × 2 MiB | 8,40 | 4.196.917 | 20 |

**No es una sincronización completa ni una implementación segura terminada.** Excluye cola remota durable, publicación HEAD/CAS, historial, recuperación manual, GC y recuperación del propio protocolo tras caída. La primera carga de 14,52 s no se compara directamente con los 61,30 s del motor completo por esa diferencia de alcance. Los IDs deduplicados viven en memoria en este laboratorio y los objetos no son un formato productivo.

El total descargado para comprobar referencias sigue siendo unos 20 MiB por ciclo: ahorrar subida no elimina el coste de verificación. Las 18/20 llamadas se descomponen en 2/3 inicios de upload, 2/3 PUT y 14 GET (13 objetos + manifiesto). No incluyen el protocolo productivo faltante. El manifiesto describe la versión entera sin reproducir deltas anteriores.

Desglose de actualizaciones:

| Fase de laboratorio | Rango observado (s) |
|---|---:|
| Snapshot consistente, con sus hashes internos | 0,45–2,48 |
| Paquete local completo + validación | 0,47–0,48 |
| Hashing adicional explícito de archivos | 0,019–0,024 |
| Comparación contra índice en memoria | 0,000005–0,000008 |
| Subida de objetos nuevos | 1,60–3,78 |
| Descarga/verificación de todas las referencias | 2,98–3,84 |
| Subida/verificación del manifiesto | 2,19–2,41 |

La comparación de hashes en RAM no representa el coste de resolver/revalidar un índice durable remoto tras reinicio. Que 4 MiB hayan tardado menos que 2 MiB muestra variación de servicio, no una propiedad del diseño.

Sonda terminada con `Success=true`, `PendingIds=[]` y limpieza verificada. El primer arranque del laboratorio fue rechazado por el guardián de aislamiento antes de operar en Drive; se corrigió el parámetro explícito de data-root y se repitió sin desactivar el guardián. Datos: `Codigo/artifacts/cloud-benchmark/20260915/incremental-transport-01/transport-measurements.json`.

## Desglose de fases y límites

- `sealSeconds`: sellado real combinado; incluye snapshot, hashes, paquete, validación y persistencia local. No se han inventado tiempos separados dentro de ese intervalo.
- `PutPackageAsync`: subida y verificación del paquete combinadas.
- `historySeconds`: listado y lectura íntegra de commits.
- `PutCommitAsync`, `WriteStateAsync`, `WriteLeaseAsync`: tiempos respectivos, incluidas sus validaciones internas.
- `PublishManualRecoveryAsync`: recuperación manual, comparación y verificaciones asociadas.
- Diferencia hasta total remoto: lecturas de estado/paquetes, repositorio, preparación y demás trabajo no interceptado. Las fases no deben sumarse sin tener en cuenta alcance y posible solapamiento.

El laboratorio de transporte incremental mide separadamente snapshot (con su hashing interno), creación/validación del paquete local, hashing adicional de archivos, comparación/dedupe, uploads, verificación de TODAS las referencias y subida/verificación de manifiesto. Ese desglose no es un perfil del motor productivo ni separa el hashing interno del snapshot. Queda pendiente instrumentación interna fina si se necesita atribuir cada milisegundo del motor real.

## Seguridad, pruebas y pendientes

La ejecución general de infraestructura declaró 1.880 casos correctos, 12 fallidos y 1 omitido. Hay sondas opcionales que retornan sin operar al no estar habilitadas: no se cuentan como pruebas reales de Drive. Entre las pruebas cuyos nombres corresponden a nube/recuperación/seguridad/chaos/snapshots/paquetes, excluyendo `OptionalRealDrive`, 229 pasaron. Core: 30/30.

Los 12 fallos son expectativas de interfaz/multimedia no modificadas por esta tarea: ThemeResource (3), SynCoreLibraryV3B3, Rc5PcPhysicalPolishR4 (2), SynCoreGameEditorV3B4, FullscreenBackgroundPresentationV1014Rc8, RemoteDeleteBackgroundV058d (texto XAML), GameMultimediaRefreshV1014Rc11, SynCoreVisualPolishP12 y DeterministicIdentityAndLaunchPathFixV056i (texto XAML). No se han retocado para ocultarlos. La suite completa NO está verde.

Compilación: advertencia NU1900 al no poder consultar la auditoría de vulnerabilidades de NuGet. No se actualizaron dependencias.

La prueba específica de historial usa el método productivo y comprueba identidad errónea, JSON truncado, desconexión/cancelación y recuperación. La de cola comprueba offline, respuesta perdida tras paquete verificado, reinicio de motor y A → B → A. Los tests generales incluyen interrupciones en fases durables, corrupción de paquetes/journals, ramas divergentes, rollback y protección del guardado local. Los fallos se inyectan/simulan: no se apagó físicamente el PC ni se cortó la conexión del usuario.

Reejecución específica final: 3/3, incluyendo una prueba con nueve commits que verifica concurrencia entre dos y cuatro lecturas, orden estable y rechazo de CommitId incoherente sin devolver un historial parcial.

**CAS:** se encontró un hueco previo en la ruta de publicación, documentado en el diseño. El listado pierde ETag y la actualización puede no enviar `If-Match`. El paralelismo no lo introduce ni lo resuelve. No se certifican «todas las garantías», especialmente CAS, por el mero hecho de pasar los tests falsos.

El formato incremental aún no tiene motor durable, GC, protocolo CAS ni batería chaos propia; sus escenarios son requisitos pendientes. Ver `cloud-incremental-design-20260915.md` para los riesgos y la respuesta exigida ante cada fallo.

## Respuestas y recomendación

1. **Actual, 1 archivo:** 71,52 s para 32 KiB (con transición de Previous) y 74,60 s para 2 MiB.
2. **Actual, 2 archivos:** 79,35 s para 64 KiB y 66,82 s para 4 MiB.
3. **Historial concurrente productivo:** 50,61/55,19 s con un archivo; 56,95/56,93 s con dos.
4. **Incremental:** núcleo local/transporte medido en 8,20–10,99 s. Tiempo completo NO medido porque aún no existe el protocolo integrado.
5. **Bytes:** tablas anteriores; distinguir cambio lógico, cuerpos contabilizados y tráfico total. El núcleo incremental envía aproximadamente el cambio más 2,4–2,6 KiB, pero aún faltan metadatos y recuperación productivos.
6. **Drive:** ciclo actual 102–132 llamadas en actualizaciones; núcleo incremental 18–20, sin los componentes faltantes. No prometer ese número para el producto final.
7. **Garantías conservadas por el cambio productivo:** mismas validaciones de historial y resto del motor intacto; snapshot, hashes, paquete, offline/cola y recuperación se ejercitan con los tests citados. No certificar CAS efectivo: existe el hueco previo descrito.
8. **Riesgos nuevos del incremental:** objetos compartidos amplifican corrupción, carreras de GC/publicación, índice durable obsoleto, compatibilidad de lectores antiguos y pérdida de equivalencia con recuperación manual. No existen en el producto por esta tarea porque no se migra el formato.
9. **Recuperación por fallo:** matriz del diseño; todo requisito nuevo pendiente de implementación y chaos. La sonda de transporte no prueba reinicio, GC ni A → B → A incremental.
10. **Recomendación:** sí avanzar en un prototipo integral aislado por el ahorro claro de subida; NO desplegarlo definitivamente todavía. Resolver y probar CAS real primero, cerrar el diseño de GC y mantener una recuperación manual equivalente. Conservar checkpoints independientes para limitar el impacto de corrupción compartida.
11. **Tiempo típico esperable:** hoy la evidencia de esta carga es 51–57 s. Un presupuesto orientativo de 40–55 s para un incremental que mantenga los costes actuales de historial, publicación y recuperación es más defendible que prometer 10 s; es una estimación de planificación, NO un resultado integrado ni un límite. El coste de recuperación manual debe optimizarse también para bajar claramente de ahí.
12. **¿5–20 s seguros?:** viable para el núcleo de transferencia demostrado, NO demostrado para el ciclo completo con todas las funciones. La meta sigue abierta; no se ha encontrado una razón para quitar verificaciones, y no se recomienda hacerlo. Llegar a ese rango completo exigiría reducir operaciones de historial/recuperación/publicación con pruebas propias, no simplemente subir deltas.

El sello local real tardó 1,04–1,13 s; durante la nube, la consulta de permiso de lanzamiento respondió en 3,53–5,59 ms y permitió jugar en todas las pasadas. Esto no mide arranque de ejecutable ni autoriza a continuar en otro PC antes de que reciba la generación correcta.

## Archivos y evidencias

- Producción: `Codigo/src/SynCore.Infrastructure/GoogleDriveImmutableCloudStore.cs`.
- Tests: `CloudUploadBenchmarkTests.cs`, `CloudHistoryConcurrencyTests.cs`, `CloudIncrementalTransportBenchmarkTests.cs`, en `Codigo/tests/SynCore.Infrastructure.Tests/`.
- Diseño: `Codigo/docs/cloud-incremental-design-20260915.md`.
- Evidencias locales: `Codigo/artifacts/cloud-benchmark/20260915/`, incluidos TRX, medidas JSON y resultados de limpieza. Los artefactos están ignorados por Git; estos documentos conservan los resultados esenciales.

No se borraron partidas, snapshots reales ni versiones remotas del usuario. Se limpiaron los datos remotos sintéticos de ambas sondas; los informes y datos de prueba locales permanecen disponibles.
