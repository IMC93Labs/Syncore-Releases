# Watermark derivable para auditoría histórica diferida — prototipo 2026-09-15

## Mecanismo

El mecanismo elegido es doble y no depende únicamente de un journal local:

1. Intent local previo a CAS (`PreparedForPublish`, target, parent, `AuditRequired`) para reanudación rápida del publicador.
2. Watermark remoto conceptual `HistoryAuditedThrough`, que solo avanza tras validar íntegramente el alcance correspondiente.

La obligación se deriva de `Current != HistoryAuditedThrough`. Por tanto, un crash después de CAS antes de escribir/transicionar el journal no puede borrar la obligación: cualquier PC actualizado compara ambos valores y reconstruye un job pendiente. El intent pre-CAS ayuda, pero no es la fuente única de verdad.

## Políticas

- **PC B tras desaparición de A:** lee Current N+1 y watermark N; deriva `Pending(N+1)`, puede restaurar Current N+1 y adopta la auditoría.
- **N+1/N+2/N+3:** existe un único objetivo coalescente, el Current más nuevo. El watermark no avanza hasta que el alcance objetivo esté completo.
- **GC/retention:** prohibidos mientras `Current != AuditedThrough`; no se decide limpieza usando historia no auditada.
- **Corrupción posterior:** watermark acredita auditoría de publicación, no inmortalidad. Se necesita auditoría rotativa/periódica y auditoría al restaurar histórico para detectar desaparición/corrupción posterior.

## Prototype tests

Se añadió un modelo puro de watermark e intent, aislado en tests. Cubre:

- Current igual/distinto al watermark;
- crash posterior a CAS y publicador que nunca vuelve;
- PC B que deriva trabajo pendiente;
- coalescencia N→N3;
- GC bloqueado mientras existe diferencia;
- watermark que no avanza con validación incompleta;
- journal local durable que permanece pendiente ante corrupción y se reanuda.

Resultado: `deferred-audit-watermark.trx`, 6 PASS. No hay integración con Drive, `ResilientCloudEngine`, CAS, GC ni runtime.

## Límite deliberado

Todavía no hay Deferred T2 medido ni prueba Drive real. Antes se requieren chaos con CAS real: crash antes/después de CAS, CAS perdido, respuesta perdida, offline, A→B→A, N+2 concurrente, parent/ancestro/paquete corrupto, PC B restaurando Current/Previous y GC real bloqueado. Solo después tendría sentido medir el flujo experimental de Drive.
