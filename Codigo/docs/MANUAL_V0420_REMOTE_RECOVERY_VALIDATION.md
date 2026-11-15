# Validación manual v0.4.20 — recuperación remota

Esta validación es deliberadamente de solo lectura hasta pulsar **Recuperar biblioteca**. No limpiar, mover ni renombrar recursos reales.

## Escenario A — Biblioteca sin índice

1. Iniciar con un `--data-root` nuevo y conectar Google Drive.
2. Confirmar que se reutiliza `Game Sync Hub Server`.
3. Verificar el mensaje «Hemos encontrado 1 juego recuperable».
4. Abrir **Revisar detalles** y comprobar `Juego de prueba GameSync`.
5. Pulsar **Recuperar biblioteca**.
6. Verificar `GameId e44f0754-d4a3-4671-b61e-b416e6c783c2`, ausencia de duplicados y estado «No instalado en este equipo».
7. Reiniciar: no debe solicitar otra reconstrucción.

## Escenario B — Historial incompleto

Verificar que la copia actual aparece disponible y que el `PreviousPackageId` ausente se informa como «Parte del historial anterior no está disponible», sin bloquear ni inventar archivos.

## Escenario C — Datos residuales

En **Ajustes > Opciones avanzadas > Revisar datos remotos**, confirmar la clasificación de juegos válidos, carpetas incompletas, sondas confirmadas y desconocidas. No ejecutar limpieza.

## Escenario D — Sesión antigua

La sesión del 24 de julio debe figurar como obsoleta/interrumpida y no bloquear la recuperación ni una nueva sesión.

Resultado esperado: raíz existente intacta, paquetes y commits intactos, catálogo canónico único y biblioteca local recuperada sin rutas locales activas.
