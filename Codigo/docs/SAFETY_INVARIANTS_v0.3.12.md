# Invariantes de seguridad v0.3.12

1. Antes de borrar una copia existe otra copia verificada local o remota.
2. Un paquete remoto activo está completamente subido y verificado.
3. Una subida incompleta nunca se convierte en activa.
4. `Synced` implica igualdad lógica entre el snapshot local y el commit remoto.
5. Nunca se descarga sobre cambios locales pendientes.
6. Durante `Playing`, `ActiveSave` no se sustituye.
7. Una sesión interrumpida se protege localmente antes de consultar una descarga.
8. Dos hijos del mismo commit se tratan como ramas, nunca como ganador silencioso.
9. Un conflicto conserva ambas versiones verificables.
10. La limpieza no borra el commit actual, sus antecesores retenidos ni conflictos.
11. Repetir un `OperationId` no crea otra publicación lógica.
12. Reiniciar cualquier transición converge a un estado seguro o `NeedsAttention`.
13. Ninguna decisión de contenido usa solo timestamps.
14. Los nombres visibles no determinan identidad.
15. Un paquete con hash incorrecto nunca se aplica.
16. Una ruta absoluta, duplicada o con traversal nunca se extrae.
17. Un reparse point inesperado no permite tocar datos externos.
18. Una operación incompleta nunca se marca como completada al cerrar el proceso.
19. No hay trabajo destructivo mientras el juego está activo.
20. Una sesión offline es jugable cuando existe una copia local válida.
21. Un snapshot se considera estable solo si el origen coincide antes y después de copiarlo.
22. El índice remoto puede reconstruirse desde commits y paquetes inmutables.
23. La caducidad de un lease no elimina ni decide contenido.
24. La migración legacy no elimina ni modifica la generación original.

Estas invariantes deben comprobarse en pruebas unitarias, escenarios de dos y tres dispositivos, corrupción, fallos inyectados y secuencias aleatorias deterministas.
