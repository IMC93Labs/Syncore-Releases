# Pendiente para la próxima tanda · biblioteca recuperada

Reportado por el usuario el 29/10/2026 en test-release-20261029-console-wizard-fit. No corregir en esta intervención; incluir con las siguientes correcciones.

Evidencia visual: tras iniciar sesión y recuperar la biblioteca, aparecen cinco fichas de juegos y permanece superpuesto «Tu biblioteca está vacía», su descripción y el botón «Añadir juego». Posible estado vacío sin actualizar; causa todavía no diagnosticada. No se ha demostrado un fallo de recuperación de datos.

Revisar en la próxima tanda: transición biblioteca vacía → biblioteca recuperada, notificaciones/bindings de visibilidad y consistencia con búsqueda/filtros. Retirar el aviso solo cuando el estado real corresponda. Probar recuperación asíncrona, reinicio y biblioteca realmente vacía sin modificar partidas.

La candidata se abrió con --data-root en un perfil aislado sin copiar credenciales ni biblioteca habitual; por ello requerir iniciar sesión en ese perfil no demuestra por sí solo pérdida de vinculación del perfil habitual. Verificar qué perfil se está usando antes de atribuir la reconexión a una regresión.

Captura de referencia proporcionada: C:/Users/VECTOR~1/AppData/Local/Temp/codex-clipboard-aa31ddba-63a5-4274-823d-fff24456ab1e.png. La ruta temporal puede dejar de existir; la descripción anterior conserva la incidencia.

## Corrección incorporada · 31/10/2026

Se ha demostrado que PublishLibraryItems actualizaba la colección sin notificar IsLibraryEmpty y los demás estados de carga. Se añade NotifyLibraryLoadState tras publicar los elementos. Prueba aislada: vacío → elementos recuperados → vacío, con comprobación de notificaciones. Validación visual real pendiente en la candidata del asistente de 31/10; no se han modificado datos ni sincronización.
