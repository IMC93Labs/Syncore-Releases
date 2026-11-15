# Deferred History — comparación Drive real experimental, 2026-09-15

## Alcance

Solo código de tests. No se modificó runtime, CAS, historial productivo, OAuth, DPAPI, formato remoto, Current/Previous, ManualRecovery ni GC productivo. Las dos sondas usaron raíces sintéticas separadas; baseline y Deferred terminaron con `PendingIds: []`.

En Deferred, antes de CAS se verifica el paquete, commit N+1 y su parent inmediato. Tras CAS, un segundo perfil independiente lee Current, descarga y valida N+1 antes de la auditoría completa. El watermark no hace ninguna llamada dentro de T2. GC es bloqueado por el wrapper experimental hasta terminar auditoría.

## Resultados T2

| Caso | Cambio | Baseline (mediana / rango) | Deferred (mediana / rango) | Mejora mediana | Llamadas T2 baseline → Deferred |
|---|---|---:|---:|---:|---:|
| A | 1 archivo / 32 KiB | 22,00 s / 20,56–22,00 | 16,57 s / 15,47–16,57 | 5,43 s (24,7 %) | 50 → 24 |
| B | 2 archivos / 64 KiB | 21,73 s / 21,36–21,73 | 17,98 s / 15,78–17,98 | 3,75 s (17,3 %) | 54 → 24 |
| C | 1 archivo / 2 MiB | 34,42 s / 22,97–34,42 | 16,56 s / 15,71–16,56 | 17,86 s (51,9 %) | 52 → 24 |
| D | 2 archivos / 4 MiB | 25,13 s / 23,68–25,13 | 17,46 s / 17,03–17,46 | 7,67 s (30,5 %) | 56 → 24 |
| D grande | 12 archivos / 20,06 MiB | 24,23 s | 18,76 s | 5,47 s (22,6 %) | 49 → 24 |

T1 Deferred: 1,06–1,11 s. T3 registrado por el motor (incluye publicación y recuperación manual, no la auditoría post-T2 del arnés): 44,33–55,99 s. La auditoría histórica posterior tarda 4,57–5,28 s y usa 27–35 GET, aumentando conforme crece el historial.

La reducción crítica es 25–32 round-trips: el baseline descarga/lista el historial completo; Deferred hace 2 GET de parent inmediato, conserva las lecturas CAS y desplaza la auditoría completa después de T2.

## Seguridad observada

- PC B experimental restaura y valida Current=N+1 antes de iniciar auditoría: PASS en las 9 muestras.
- Current/Previous y CAS productivos no se alteraron.
- Watermark: 0 llamadas añadidas a T2.
- GC experimental: bloqueado hasta auditoría completa.
- Sonda Deferred: `Success: true`, limpieza confirmada, cero recursos pendientes.

## Límite de aceptación

Los 20 escenarios de chaos real solicitados aún no están implementados para este flujo experimental. Los modelos locales de journal/watermark pasan 6 escenarios, pero eso no sustituye crash real antes/después de CAS, response-lost, A→B→A, corrupción remota, restart/offline, retención real y recuperación PC B completa. Por ello el resultado demuestra el beneficio de rendimiento, pero **no autoriza producción todavía**.

## Evidencias

- `Codigo/artifacts/cloud-baseline-compare-20260915/measurements.json`
- `Codigo/artifacts/cloud-deferred-compare-20260915-v2/measurements.json`
- `Codigo/artifacts/cloud-baseline-compare-20260915/probe-result.json`
- `Codigo/artifacts/cloud-deferred-compare-20260915-v2/probe-result.json`
