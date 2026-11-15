# Prototipo experimental de auditoría histórica diferida — 2026-09-15

## Contrato mínimo de T2

Antes de Current=N+1 deben existir: snapshot sellado, hash completo, paquete inmutable subido y descargado/validado, commit N+1 inmutable, parent inmediato N válido, lectura de Current y ETag, CAS N→N+1, Previous=N y journal local durable. Con esos invariantes, otro PC puede descargar el paquete indicado por Current, verificar su manifest/hash y continuar N+1. CAS impide que un escritor basado en N sobrescriba un Current más nuevo.

Los ancestros N-1 y anteriores no intervienen directamente en ese CAS ni en restaurar Current/Previous. Sí intervienen en la auditoría de integridad histórica, diagnóstico de corrupción y retención.

## Journal experimental

`DeferredHistoryAuditPrototype.Job` contiene GameId, SaveSetId, commit publicado, parent inmediato, Current/Previous packageId, estado, intentos, error, fecha y commits ya validados. Se escribe mediante fichero temporal y reemplazo atómico. Estados: `Pending` y `Completed`.

- Tras publicar N+1, la obligación `Pending` debe quedar durable antes de permitir limpieza.
- En reinicio/offline/error, `Pending` se conserva y `AuditAsync` lo reintenta.
- La auditoría llama al validador completo existente de commits inmutables; corrupción o ausencia deja el job pendiente con error.
- `MayCollectGarbageAsync` es falso hasta `Completed`; por tanto el prototipo no autoriza GC con historial sin auditar.
- N+2 coalesce: avanza el objetivo del mismo journal sin borrar la obligación pendiente ni los commits ya validados.

## Política propuesta de corrupción posterior

Un objeto inmutable validado hoy puede desaparecer o corromperse mañana. Una auditoría diferida segura requiere además una política periódica/rotativa: auditoría completa tras un número limitado de publicaciones, al recuperar/abrir una revisión histórica y ante señales de inconsistencia. El journal debe conservar el último alcance comprobado y volver a marcar `Pending` al vencer ese alcance. No se puede confiar indefinidamente en una validación antigua.

## Estado del prototipo

El código existe solo en tests. La prueba local demuestra coalescencia N+1→N+2, fallo de auditoría que permanece durable, bloqueo de GC y reanudación hasta completar. No está integrado con `ResilientCloudEngine`, no cambia CAS, Current/Previous, ManualRecovery, GC, formato ni el runtime.

La comparación Drive real `baseline vs deferred` no se ha ejecutado todavía: conectarla antes de cubrir cortes alrededor de CAS crearía una medición de un flujo que aún no tiene garantía demostrada. Por ello no hay T2 deferred ni recomendación productiva.

## Riesgos que faltan por probar

- corte antes/después de crear el journal respecto a CAS;
- respuesta perdida de CAS;
- writer A→B→A y dos dispositivos;
- corrupción de parent inmediato, ancestro, paquete y metadata;
- restauración de Current/Previous en PC B mientras audit está pendiente;
- impedir todo GC real mientras exista el job;
- auditoría offline, reinicio y rotación de confianza.

## Evidencia

- `Codigo/tests/SynCore.Infrastructure.Tests/DeferredHistoryAuditPrototypeTests.cs`
- `Codigo/tests/SynCore.Infrastructure.Tests/TestResults/deferred-audit-prototype.trx`: 1 PASS.
