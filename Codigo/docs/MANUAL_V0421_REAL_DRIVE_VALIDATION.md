# Validación manual v0.4.21 — recuperación remota real

Esta comprobación es deliberadamente manual. No borra ni modifica las seis carpetas históricas.

1. Iniciar el EXE publicado con un `--data-root` nuevo y aislado.
2. Abrir el onboarding y comprobar el logo en el paso 2 a 100 %, 125 % y 150 % de escala.
3. Cancelar OAuth y comprobar que **Conectar con Google Drive** vuelve a estar habilitado.
4. Reintentar, autorizar y confirmar que el listener se cierra, la pestaña intenta cerrarse y la aplicación recupera el foco.
5. Confirmar el resumen: **1 juego recuperable · 6 posibles residuos de prueba · 1 historial incompleto**.
6. Revisar los detalles e IDs. Los seis `Juego <hex>` deben indicar **No se importará**.
7. Recuperar únicamente **Juego de prueba GameSync**.
8. Confirmar `GameId e44f0754-d4a3-4671-b61e-b416e6c783c2` y `SaveSetId 0e7932be-95db-ca16-6c7c-29377c2a5247`.
9. Confirmar que la partida actual está disponible y que la ausencia de `PreviousPackage` solo genera el aviso de historial parcial.
10. Repetir la recuperación y comprobar que no hay duplicados y que el juego queda **No instalado en este equipo / Configurar en este equipo**.
11. Confirmar en Drive que no se ha creado, movido ni eliminado ningún recurso.

Resultado pendiente: validación visual y OAuth contra la cuenta real del usuario.
