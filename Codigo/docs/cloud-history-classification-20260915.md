# Clasificación del historial dentro de T2 — 2026-09-15

## Evidencia directa

Muestra Drive real, 1 archivo modificado de 32 KiB: 28 GET de fase `ListCommits`, 16,48 s de suma y 4,47 s de wall-clock (`09,336 → 13,803` del trazado). Hay una consulta de listado al directorio de commits y **27 descargas `alt=media` de FileId diferentes**. No existe ningún FileId repetido en esas 28 lecturas: 28 objetos/operaciones únicas y 0 GET duplicados.

La concurrencia está limitada a cuatro descargas; por eso 16,48 s acumulados ocupan 4,47 s de reloj. Los 27 commits contienen identidad, padre, packageId, hash, saveSet, dispositivo y operación; cada uno se valida contra la identidad `gshCommit` devuelta por el listado.

## Por qué ocurre

`GoogleDriveImmutableCloudStore.ListCommitsAsync` lista todos los commits del juego y descarga/valida cada JSON antes de construir `RemoteGraphResult`. En el flujo de publicación ese grafo alimenta:

- `IsDescendantOrSame(candidate, prior.CurrentCommitId, commits)`: comprueba genealogía y evita presentar como lineal una revisión que no desciende del Current observado.
- `RetainedPackages(...)`: define la retención posterior a la publicación.
- Auditoría de la consistencia de cada objeto de historial remoto incluido en el resultado.

No hay búsqueda por nombre repetida ni descarga duplicada dentro de una sincronización. El `FileId` ya se conoce tras el listado, pero cada descarga corresponde a un commit inmutable diferente, no a una resolución repetida.

## Clasificación de seguridad

| Grupo | Lecturas | Uso actual | Necesidad antes de CAS |
|---|---:|---|---|
| A: estado mutable | lecturas de Current/ETag, fuera de estas 28 | CAS, conflicto y confirmación | Sí; no cacheable entre operaciones |
| A: commit N+1 | ya creado/validado localmente y publicado | identidad, padre, paquete | Sí |
| A: Current N y parentesco inmediato | subconjunto del historial | decidir si N+1 desciende de N | Sí para conservar la política de línea/genealogía actual |
| B: ancestros antiguos | resto de commits descargados | auditoría de integridad del histórico y retención | No son necesarios para que CAS evite sobrescribir Current más nuevo |
| B: retención/limpieza | grafo completo | decidir qué paquetes conservar | No antes de hacer N+1 disponible; no se mueve en esta fase |

CAS por sí solo evita que un escritor basado en N sobrescriba un Current más nuevo: publica condicionalmente contra el ETag/revisión leído. El historial completo **no** es la condición que impide esa sobrescritura. La revalidación completa añade una auditoría fuerte: descubre commits remotos antiguos corruptos antes de publicar una generación nueva. Si se aplazara, una corrupción histórica seguiría detectable con una auditoría posterior, pero el sistema necesitaría un journal explícito de esa auditoría y una regla de reparación antes de reducir la barrera actual. Eso no está implementado.

## Caché temporal experimental

El benchmark incorpora una caché por operación que solo retiene una lista de commits ya descargados y validados, se vacía en `BeginOperation` y nunca retiene ETag ni estado CAS. El flujo actual llama a `ListCommitsAsync` una sola vez por operación, de modo que no hay segundo consumidor y la caché tiene **0 aciertos, 0 GET eliminados y 0 s de ahorro medible**. Es un resultado útil: cachear IDs no ataca este cuello.

No se ejecuta una nueva sonda Drive con caché porque, por construcción, produciría el mismo único llamado y el mismo conjunto de 28 GET; el trazado real ya demuestra la ausencia de repetición. La variante permanece experimental y no se integra en producción.

## Camino mínimo teórico seguro

Para disponibilidad canónica y protección contra escritor obsoleto, el mínimo sería: paquete N+1 completamente validado, commit N+1, lectura de Current/ETag, comprobación de padre inmediato/política de conflicto, CAS y confirmación post-CAS. No debe usarse aún como diseño productivo porque desplaza la auditoría de ancestros antiguos y exige probar: corrupción histórica, retención, reparación, A→B→A, restart, respuesta perdida y offline.

Conservar la auditoría completa actual es la decisión segura. Sin ella, el ahorro teórico de wall-clock es aproximadamente la fase de historial: 4–5 s en el dataset actual; T2 podría situarse aproximadamente en 15–16 s, pero es una estimación, no una medición ni una recomendación de cambio.

## Resultado

No recomiendo cambiar el flujo productivo del historial todavía. El cambio mínimo que algún día podría evaluarse es separar la auditoría completa y la retención de la barrera T2 mediante un journal duradero, manteniendo el subconjunto de parentesco inmediato y CAS antes de Current. Antes exige el conjunto completo de chaos solicitado; no se ha implementado.

## Evidencias

- `Codigo/artifacts/cloud-t2-profile-20260915-v2/measurements.json`
- `Codigo/tests/SynCore.Infrastructure.Tests/TestResults/history-classifier-local.trx`: 4 PASS.
- `Codigo/tests/SynCore.Infrastructure.Tests/TestResults/t2-profile-recover.trx`: 1 PASS, recuperación de la sonda con cero residuos.
