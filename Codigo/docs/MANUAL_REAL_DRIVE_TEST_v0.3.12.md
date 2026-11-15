# Prueba manual real de Google Drive — v0.3.12

Esta prueba queda pendiente y no debe realizarse con partidas importantes. Codex no ha accedido ni modificado Google Drive real.

## Alcance autorizado

- Usar únicamente `C:\GameSyncHub_Test\SavesDummy`.
- Usar un juego falso o ejecutable de prueba, nunca un juego real con progreso importante.
- Confirmar antes que la copia local de `SavesDummy` puede restaurarse sin Google Drive.

## Secuencia

1. Conectar la cuenta de prueba y verificar la raíz gestionada existente.
2. Preparar la migración legacy sin borrar `Partida principal/Generaciones`.
3. Comprobar que se crean `Datos`, `Estado/Commits` y `Conflictos` bajo el juego, sin carpeta visible de perfil.
4. Abrir el FakeGame mediante `GameSyncHub.exe --launch-game <GameId>`, modificar dos archivos y cerrarlo.
5. Verificar paquete, commit y estado; descargar en un segundo entorno aislado y comparar SHA-256.
6. Mantener ambos equipos offline desde la misma base, producir avances distintos y confirmar que aparecen dos ramas preservadas.
7. Restaurar cada rama en carpetas temporales separadas y verificar su contenido.
8. Confirmar que la estructura legacy sigue intacta y que no se modificó ninguna ruta fuera de `C:\GameSyncHub_Test`.

## Criterio

La prueba solo se valida si las copias local y remota son restaurables, el conflicto conserva ambos avances, la migración no elimina legacy y no aparecen secretos ni rutas personales en logs. Hasta entonces, la migración real permanece pendiente.
