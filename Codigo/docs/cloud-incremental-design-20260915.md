# Sincronización incremental: evaluación, no migración

Fecha: 15/09/2026. Objetivo deseado: 5–20 s para 1–2 archivos modificados; no es un SLA ni una condición para reducir seguridad.

## Alcance productivo

Únicamente `GoogleDriveImmutableCloudStore.ListCommitsAsync`: hasta cuatro descargas simultáneas, resultado en el orden del listado, mismas comprobaciones GameId/CommitId y JSON, propagación de errores/cancelación y espera de todas las lecturas antes de devolver el historial. No cambia el formato remoto, las escrituras, la recuperación ni los bloqueos. No se genera instalador en esta tarea.

El benchmark conserva una reproducción secuencial del método anterior exclusivamente en pruebas. La variante concurrente llama al método productivo, no a una segunda implementación experimental.

## Hallazgo de seguridad previo: CAS incompleto

No se puede certificar CAS efectivo en la publicación actual basándose en los tests del adaptador falso:

- `GoogleDriveServices.ListAsync` construye cada resultado con `ParseItem(value, null)`: los resultados no tienen ETag.
- `GoogleDriveImmutableCloudStore.SingleAsync` devuelve ese resultado del listado.
- `WriteStateAsync` lo pasa a `UpdateManagedFileInPlaceAsync`, que utiliza `current.ETag`.
- `GoogleDriveApiClient.UpdateContentAsync` solo añade `If-Match` si ese argumento no está vacío.

Por tanto, esta ruta puede actualizar el estado sin precondición HTTP. La comprobación previa del grafo ayuda a detectar conflictos, pero no elimina una carrera entre lectura y escritura. No lo introduce el paralelismo del historial y no se modifica aquí a escondidas.

Antes de implementar incremental: diseñar lectura de HEAD con revisión verificable, publicar condicionado a ESA revisión/base y demostrar que dos escritores que parten de la misma base no pueden confirmar ambos como sucesor único. No basta con pedir un ETag nuevo justo antes de escribir: debe corresponder a la base cuyos datos se comprobaron. También hay que resolver creación concurrente inicial, respuesta perdida y confirmación posterior. Si el proveedor no permite demostrar esa exclusión, el diseño debe fallar de forma conservadora o usar un protocolo de publicación que preserve ambas ramas; nunca fingir CAS con fecha/versión sin una escritura condicional real.

## Formato propuesto

Conservar paquete local completo, snapshot consistente, journal durable y cola actual. Remotamente, separar:

1. Objetos inmutables por SHA-256 y tamaño, limitados al juego/conjunto de guardados. Una modificación sube el archivo completo modificado; no se supone deduplicación por bloques.
2. Manifiesto inmutable de versión COMPLETA: esquema, juego/save-set, generación, padre/base, operación/dispositivo, rutas relativas normalizadas, directorios vacíos, tamaños, hashes y IDs de objetos. Hash canónico del manifiesto y límites de entradas/tamaño/rutas.
3. Publicación verificable de Current/Previous, referida a manifiestos completos; no cadena de deltas a reproducir.
4. Checkpoints completos independientes, periódicos y verificados, y versiones anteriores retenidas. Periodicidad por decidir con tamaño, frecuencia y coste medidos; no inventar un intervalo universal.

La reutilización necesita identidad y contenido verificados. Una coincidencia de nombre, fecha, tamaño o propiedad SHA no prueba por sí sola integridad. Los objetos reutilizados deben satisfacer una política de verificación no inferior a la actual; revalidarlos todos remotamente en cada subida puede anular la mejora. Medir y decidir esa política es un requisito abierto, NO un permiso para omitirla.

## Orden de publicación y restauración

Sellado local durable → comparación por hash → objetos nuevos subidos y verificados → manifiesto completo subido y verificado → comprobación de cierre de referencias → publicación condicionada a la base → confirmación → recuperación/limpieza segura.

Una respuesta perdida se resuelve consultando identidades y comprobando contenido; no se genera otra operación ni se sobrescribe otra rama. La cola persiste IDs, hashes y recibos de verificación; no depende de un diccionario en memoria. La subida utiliza exclusivamente la generación sellada, aunque el juego ya esté creando la siguiente.

En B: resolver una generación completa → descargar objetos a staging → verificar TODOS los contenidos y manifiesto → preservar la partida local anterior → sustituir mediante el protocolo local recuperable → confirmar. Una partida local divergente no se descarta: conflicto y conservación de ambas. Para A → B → A, cada cambio de equipo exige que el anterior publique y el siguiente prepare la generación correcta. El modo sin conexión no puede transportar cambios aún no publicados.

## Recuperación manual y equivalencia funcional

La carpeta manual actual ya hace transferencias selectivas, pero el `.gshpack` sigue siendo completo. No se puede contar únicamente el ahorro del paquete y olvidar el coste de mantener la carpeta manual, Previous, metadatos y verificaciones.

No retirar esta función. Medir por separado «versión disponible en otro PC» y «recuperación manual actualizada y ciclo terminado». Si se pospone la segunda, comunicarlo como estado separado y conservar siempre una recuperación anterior válida; no declarar el ciclo completo antes. La decisión de diferir esa función necesita aprobación, no es parte de esta optimización.

## GC y riesgos nuevos

- Marcar desde todos los manifiestos recuperables: Current, Previous, versiones retenidas, conflictos, checkpoints y operaciones pendientes con protección de sus referencias.
- Si falta/corrompe un manifiesto, falla un listado o no puede demostrarse el conjunto completo de raíces, NO borrar.
- Candidatos sin referencias pasan por cuarentena; revalidar raíces antes del barrido. Resolver la carrera entre GC y un publicador mediante un protocolo probado, no solo un tiempo de gracia. Un cliente desconectado debe volver a validar/recrear sus objetos antes de publicar.
- Nunca confiar únicamente en contadores de referencias actualizados por clientes: una caída podría desajustarlos.
- Deduplicación amplifica el impacto de un objeto corrupto compartido. Reparación desde paquete local válido u otro checkpoint independiente; no sobrescribir silenciosamente un objeto cuya identidad no coincide.
- Muchos archivos pequeños pueden empeorar latencia/cuotas. Una modificación pequeña dentro de un archivo de 500 MiB sigue subiendo 500 MiB en este diseño por archivo. Agrupar o fragmentar objetos sería otra fase, con pruebas propias.
- Compatibilidad: lectores antiguos no deben interpretar el nuevo formato ni publicar encima. Migración versionada, reversible y probada, conservando formatos antiguos recuperables.

## Matriz de fallos y aceptación

Los tests existentes ejercitan el formato actual. NO constituyen pruebas de un formato incremental todavía no implementado. La siguiente tabla es contrato de aceptación pendiente para ese formato:

| Fallo/escenario | Resultado obligatorio |
|---|---|
| Corte de conexión durante subida | Snapshot/paquete local y cola durables; Current anterior sigue válido |
| Vuelve la conexión | Reanudar/verificar objetos y publicar solo al completar |
| Cierre de aplicación/reinicio/apagado | Releer journal, no depender de RAM, converger idempotentemente |
| Respuesta perdida tras subir/publicar | Consultar identidad y contenido; reconocer éxito o conservar conflicto |
| Objeto existente | Verificar identidad/contenido; no asumir válido por nombre |
| Objeto corrupto remoto | Rechazar generación dañada; restaurar otra válida o reparar desde copia verificada |
| Manifiesto incompleto/corrupto | No publicar ni sustituir partida local |
| Versión parcialmente subida | No visible como Current; reanudable, objetos protegidos de GC |
| A → B → A | Mismos hashes de la generación elegida después de cada preparación |
| Conflicto / local más nueva divergente | Preservar ambas ramas, sin elegir por fecha |
| Local descendiente de remota | Publicar únicamente si la base sigue siendo válida |
| Remota más nueva sin progreso local | Preparar y verificar antes del cambio local |
| Rollback / fallo durante cambio local | Conservar al menos una copia validada y reparar con journal |
| GC concurrente / referencias antiguas | Ningún objeto necesario eliminado; abortar ante incertidumbre |
| Jugar con nube pendiente | Solo bloquear tramo local crítico o conflicto real; nunca usar archivos vivos para subir |

La simulación de caída no equivale a cortar físicamente la alimentación. Verificar recuperación tras reinicio de proceso es evidencia útil, no garantía frente a fallo de hardware o pérdida de ambos soportes.

## Criterio de decisión

Recomendar una implementación por etapas si las mediciones muestran que domina transferir datos repetidos y se resuelven CAS, verificación de objetos reutilizados y GC. No aprobar aún producción incremental ni prometer 5–20 s. Para dar esa cifra como tiempo real hace falta medir el protocolo completo, incluida recuperación, no solo `upload` de uno o dos archivos.

Los resultados numéricos y límites de la medición se recogen en el informe de benchmark de esta fecha.
