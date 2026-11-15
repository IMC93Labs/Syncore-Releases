# Prueba manual de sesión real — Game Sync Hub v0.3.15

Esta prueba es la única que usa `C:\GameSyncHub_Test\SavesDummy` y puede acceder a la cuenta real ya configurada. No debe ejecutarse desde Codex. No borrar ni renombrar `Partida principal/`.

## Preparación

1. Confirmar `FASE 3.15 · v0.3.15` y `v0.3.15 · Fase 3.15`.
2. Copiar la herramienta publicada desde `C:\GameSyncHub_Test\v0.3.15\FakeGame\GameSyncHub.FakeGame.exe` a una ubicación estable de prueba si fuese necesario.
3. Anotar `CurrentPackage`, `PreviousPackage`, número de commits y hash/contenido de `SavesDummy`.

**PARADA A:** no continuar si el estado no es `Todo sincronizado`, la nube segura no está activa o aparece `Activar nuevo sistema`.

## A–C. Estado y vinculación

1. Confirmar que solo aparecen acciones coherentes con nube activa y que `Activar nuevo sistema`, `Preparar migración` y `Revisar migración` no están disponibles.
2. Vincular el FakeGame real al juego canónico conservando el GameId y el SaveSet de `SavesDummy`.
3. Usar como argumentos `--save-root "C:\GameSyncHub_Test\SavesDummy" --session-id "manual-v0315"`.

**PARADA B:** verificar la vista previa de vinculación. Debe resolver al FakeGame real y no proponer cambios en saves ni Drive.

## D–K. Lanzamiento protegido

1. Abrir desde `Jugar`, no modificar nada y cerrar con `Cerrar sin guardar`.
2. Esperar el estado final. Deben mantenerse exactamente `CurrentPackage`, `PreviousPackage` y el número de commits anotados.
3. Abrir otra vez, pulsar `Guardar avance` una vez y cerrar normalmente.
4. Observar la ventana inferior: protección local, preparación, subida/verificación y final `Partida protegida`.
5. Confirmar un nuevo `CurrentPackage`, el anterior en `PreviousPackage` y exactamente un commit nuevo.

**PARADA C:** no continuar si la sesión sin cambios publicó algo, si se modificó ActiveSave durante el juego o si Current/Previous no rotaron correctamente.

## L–O. Apertura directa

1. Cerrar la ventana principal de Game Sync Hub a la bandeja, manteniendo el agente activo.
2. Abrir directamente `GameSyncHub.FakeGame.exe` con el mismo `--save-root`.
3. Pulsar `Guardar avance`, cerrar y esperar la sincronización automática.
4. Confirmar que no se creó otro GameId ni otra interfaz y que existe un único commit nuevo.

**PARADA D:** si el agente no detecta por ruta completa o intenta descargar sobre el juego abierto, detener la prueba y conservar logs/journals.

## P–R. Crash y recuperación

1. Abrir FakeGame, guardar avance y pulsar `Simular crash`.
2. Cuando la copia local sea durable, finalizar el agente desde `Salir completamente` durante una fase pendiente; no apagar Windows.
3. Reiniciar Game Sync Hub y esperar la recuperación del mismo OperationId.
4. Confirmar que el avance sigue presente, no existen paquetes/commits duplicados y el estado converge a `Todo sincronizado` o a una revisión explícita sin pérdida.

**PARADA FINAL:** guardar capturas, logs, IDs abreviados y hashes. No borrar copias de conflicto ni `Partida principal/`.

## Criterio de validación

La sesión real con Google Drive solo queda validada si A–R se completan sin sobrescritura silenciosa, con Current/Previous correctos, un commit por cambio lógico y recuperación tras crash. Hasta entonces permanece pendiente.
