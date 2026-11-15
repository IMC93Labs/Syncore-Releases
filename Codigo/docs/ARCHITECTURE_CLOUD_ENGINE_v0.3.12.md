# Arquitectura del motor de nube v0.3.12

## Objetivo

El juego trabaja siempre sobre una carpeta local. Game Sync Hub protege esa carpeta mediante snapshots inmutables y sincroniza paquetes completos verificados. Ninguna operación remota actúa directamente sobre la carpeta activa mientras el juego está abierto.

## Modelo

- `GameSaveSet`: conjunto lógico único por juego y dispositivo.
- `SaveSource`: una o varias rutas locales que forman el conjunto. Los antiguos perfiles se preservan como fuentes internas y dejan de ser un concepto visible.
- `SavePackage`: archivo `.gshpack` completo, inmutable y restaurable.
- `RemoteCommit`: nodo inmutable con `CommitId`, `ParentCommitId`, `PackageId`, hashes, dispositivo y operación.
- `RemoteState`: índice reconstruible y no autoritativo. La autoridad es el grafo de commits y paquetes verificados.
- `SessionJournal`: base durable de una sesión y de cualquier progreso local no publicado.

## Flujo local

`ActiveSave` es el destino local del junction. Antes de jugar se verifica el enlace, se resuelven operaciones incompletas y se conserva una base. Tras el cierre se esperan varias observaciones estables, se crea un snapshot, se verifica, y el paquete se genera únicamente desde ese snapshot.

La aplicación nunca aplica una descarga sobre cambios locales, una sesión interrumpida o un juego activo. Una aplicación remota se extrae en staging, se valida por completo y se intercambia en el mismo volumen conservando la versión anterior.

## Protocolo remoto

Los paquetes y commits se crean como objetos nuevos. Los IDs pregenerados permiten repetir una creación incierta sin duplicarla. Un puntero de estado acelera lecturas, pero no decide la historia: si aparecen dos hijos verificados del mismo padre se crea un conflicto y ambas ramas se conservan.

No se basa la seguridad en nombres, fechas ni en una precondición HTTP no documentada. La identidad usa FileId y appProperties. La limpieza es por alcance y periodo de gracia; conserva los commits actuales, anteriores, pendientes, conflictos y las copias dentro de la ventana de recuperación.

## Retención

Por defecto se conservan el commit actual, tres antecesores verificados, todos los conflictos y cualquier recurso con menos de siete días. La limpieza solo elimina objetos inalcanzables después de verificar nuevamente el grafo. Un fallo de limpieza no invalida una sincronización.

## Automatización

La apertura protegida (`--launch-game <GameId>`) realiza preflight y ofrece la garantía completa. El agente (`--agent`) recupera operaciones, detecta procesos y protege el cierre. La apertura directa de un EXE es best-effort: nunca sustituye archivos después de detectar el proceso.

GUI y agente se coordinan mediante mensajes que contienen únicamente comandos conocidos y `GameId`. Las rutas se resuelven desde SQLite. Un mutex por modo y un bloqueo por juego impiden operaciones simultáneas.

## Recuperación

El orden de arranque es: SQLite y journals, escrituras locales, sesiones interrumpidas, paquetes pendientes, junctions, progreso local, remoto. SQLite no es la única fuente: se contrasta con journals, snapshots, paquetes y commits. Cada operación mantiene `OperationId`, secuencia y checksum.

## Límites honestos

La integridad SHA-256 detecta corrupción accidental, pero no constituye firma criptográfica frente a un atacante con control total de la cuenta. Un lease reduce concurrencia accidental, pero no reemplaza la detección de ramas. La apertura directa no puede garantizar una descarga previa.
