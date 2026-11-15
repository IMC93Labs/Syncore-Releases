# Perfil T2 canónico — 2026-09-15

## Alcance y seguridad

Medición exclusiva de pruebas contra Drive real, en una raíz sintética aislada. CAS (`582820c`), historial validado paralelo (`361ee8`), snapshot, SHA-256, paquete inmutable, commit, Current/Previous, offline, journal, conflictos y recuperación no se han modificado. La sonda interrumpida se recuperó mediante su journal: `RecoveredAndCleaned`, `PendingIds: []`.

T2 se mide desde el sellado local terminado hasta Current/Previous publicados con CAS; el paquete se descarga y valida antes de registrar la muestra para comprobar que otro PC podría restaurarlo.

## Resultados Drive real

Dataset: 13 archivos, paquete canónico completo de aproximadamente 20 MiB. El formato actual vuelve a transportar el paquete completo aunque solo cambie un archivo pequeño.

| Caso | Cambio | T1 | T2 | T3 | Round-trips T2 | Bytes request | Nota |
|---|---|---:|---:|---:|---:|---:|---|
| D | 12 archivos / 20,06 MiB | 1,12 s | 20,97 s | 59,51 s | 49 | 42,09 MB | muestra estable |
| A | 1 archivo / 32 KiB | 1,07 s | 20,25 s | 52,78 s | 50 | 21,11 MB | muestra estable |
| A | 1 archivo / 32 KiB | 1,07 s | 19,51 s | 51,05 s | 51 | 21,15 MB | bajo objetivo |
| C | 1 archivo / 2 MiB | 1,07 s | 19,86 s | 48,36 s | 52 | 25,28 MB | bajo objetivo |
| C | 1 archivo / 2 MiB | 1,03 s | 20,24 s | 49,63 s | 53 | 27,34 MB | muestra estable |
| B | 2 archivos / 64 KiB | 0,99 s | 39,61 s | 69,65 s | 54 | 23,28 MB | latencia aislada de Drive: una llamada de 19,31 s |
| B | 2 archivos / 64 KiB | 1,00 s | 20,33 s | 50,10 s | 55 | 21,25 MB | muestra estable |

Las seis muestras no anómalas quedan entre 19,51 y 20,97 s. Por tanto, 10–20 s es casi alcanzable para cambios normales, pero aún no está demostrado como umbral estable por la variabilidad propia de Drive.

## Desglose T2 representativo: 1 archivo / 32 KiB

50 round-trips; 28,80 s de suma de latencias HTTP; máximo individual 1,65 s y mediana 0,58 s. La suma supera T2 porque existen lecturas concurrentes.

| Fase lógica | Llamadas | Suma HTTP | Observación |
|---|---:|---:|---|
| Resolver y verificar paquete | 6 | 4,41 s | búsqueda, carga y descarga/validación completa |
| Publicar y confirmar commit | 4 | 2,53 s | incluye búsqueda y espera de identidad |
| Historial validado | 28 | 16,48 s | listado + descargas de 24 commits, máximo cuatro a la vez |
| Lecturas de estado | 4 | 1,27 s | base y comprobaciones de publicación |
| CAS Current/Previous | 8 | 4,11 s | resolución, lectura ETag, PUT condicional y confirmación |

## Verificación actual del paquete

`PutPackageAsync` primero busca por identidad; tras subir, valida tamaño, propiedades `gshPackage/gshSha256/gshOperation`, descarga íntegramente el paquete, valida manifest y compara SHA-256 del paquete. Detecta truncado, bytes alterados, manifiesto inválido, contenido de otro paquete, metadatos inconsistentes y respuesta de subida perdida/reintentada.

Drive expone tamaño, metadata y checksum del contenido en ciertos ficheros, pero no sustituye en el código actual la validación del contenedor ni del manifest. Usar solo respuesta de upload, tamaño o metadata eliminaría detección de corrupción remota posterior o de contenido que conserve tamaño. No se propone esa reducción de garantía.

## Candidatos y dependencias

- No redundantes: descarga/validación de paquete, commit inmutable, lectura de estado antes de CAS, PUT condicional y confirmación post-CAS.
- Candidato a investigar: las 24 descargas de commit se hacen tras `ListCommits`; son válidas y ya limitadas a cuatro, pero un contexto por operación puede reutilizar commits previamente verificados sin saltarse la comprobación de identidad/hash. Requiere prueba de cache con invalidez por revisión y chaos.
- Candidato a investigar: reutilizar IDs obtenidos de `UploadAsync`/`EnsureStateSlotAsync` dentro de una operación. No persistir IDs de estado entre operaciones para CAS: ETag/estado deben releerse antes de publicar.
- Paralelizable con límite: preparación local del commit y el upload canónico solo respecto de trabajo que no vea Current; no se puede adelantar CAS ni publicar Current antes de paquete, commit, genealogía y estado previo.
- Sin recomendación actual: eliminar `WaitForSingleAsync`, confirmar solo por Create, o descargar menos el paquete. Reducirían robustez frente a consistencia eventual, respuesta perdida o corrupción.

## Conclusión

No se hizo cambio productivo ni se probó una optimización experimental del runtime: primero hace falta un fixture de contexto de inventario/commit que pruebe que ningún valor cacheado puede invalidar CAS, conflicto, offline, restart o respuesta perdida. El formato actual es preferible al incremental por ahora: ya está en el borde de 20 s con mayor simplicidad y seguridad. El incremental queda separado y sin recomendación definitiva hasta completar una comparación equivalente tras optimizar el camino actual.

## Evidencias

- `Codigo/artifacts/cloud-t2-profile-20260915-v2/measurements.json`
- `Codigo/artifacts/cloud-t2-profile-20260915-v2/runtime/Operations/GoogleDriveProbes/dd19ebff-33dc-41dc-aed7-6c43ea6e1da4.json`
- `Codigo/tests/SynCore.Infrastructure.Tests/TestResults/t2-profiler-local-v2.trx`: 4 PASS.
- `Codigo/tests/SynCore.Infrastructure.Tests/TestResults/t2-profile-recover.trx`: 1 PASS.
