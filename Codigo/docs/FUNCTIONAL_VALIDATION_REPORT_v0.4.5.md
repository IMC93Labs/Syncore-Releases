# Game Sync Hub v0.4.5 — Validación funcional

## Causa raíz

v0.4.4 utilizaba la selección del `ListBox` como foco visual permanente y mezclaba navegación explícita con el recorrido automático de WPF. Enter dependía de `Keyboard.FocusedElement`, por lo que el estado mostrado y el control activado podían divergir.

## Reparación

Se añadió `ConsoleFocusNavigator`, con estados separados para nube, ajustes, carrusel y las tres acciones. `SelectedItem` conserva el juego y `FocusedConsoleElement` decide la activación y el único foco visual.

Matriz validada:

- Carrusel → arriba → nube.
- Nube → derecha → ajustes.
- Ajustes → abajo → carrusel.
- Carrusel → abajo → Jugar.
- Jugar → derecha → Detalles → derecha → Copias.
- Copias → izquierda → Detalles.
- Enter/A resuelve una única activación según el estado.
- Escape cierra primero una vista secundaria y desde Biblioteca vuelve al escritorio.
- Las repeticiones de Enter, Escape y accesos directos se descartan.

## Audio, batería y leyendas

- `ambient-aurora.wav`, `focus.wav`, `accept.wav`, `back.wav`, `error.wav` y `notification.wav` se precargan desde recursos del EXE.
- Música activada por defecto al 24 % y sonidos de interfaz activados.
- Fade out al lanzar y fade in al regresar.
- El portátil de validación informó batería real al 93 % y cargando mediante `GetSystemPowerStatus`.
- Sin batería o porcentaje desconocido, la sección se oculta.
- La leyenda cambia en caliente entre cápsulas de teclado y vectores estilo Xbox.

## Composición

El panel inferior único se sustituyó por dos tarjetas independientes de 41 % y 32 %, separadas por un hueco del 7 % y limitadas a 210 px en el lienzo 1080p.

## Validación del EXE

El ejecutable single-file publicado se ejecutó con un perfil limpio en `C:\GameSyncHub_Test\v0.4.5-final2`. La ruta real de entrada por teclado comprobó arriba, derecha, abajo, Enter y Escape; el proceso terminó con código 0 y generó 66 capturas.

- Enter abrió el panel de nube.
- Escape cerró el panel y, desde raíz, volvió al escritorio.
- La tarjeta perdió ampliación fuera del carrusel.
- Jugar, Detalles y Copias recibieron un único foco visual.
- Batería, carga, música predeterminada, recursos de audio y leyenda de teclado quedaron disponibles sin archivos externos.

## Pruebas

- 330/330 pruebas correctas: Core 18, LegacyImport 6, Infrastructure 306.
- `validate-v045-console-navigation.ps1`: PASS.
- `validate-v045-console-audio.ps1`: PASS.
- `validate-motor-stable.ps1`: PASS.
- Validadores conservados v0.4.3/v0.4.4: PASS.

## Pendientes manuales

- Recorrido con mando físico.
- OAuth real de Google Drive.

El motor de sincronización y Google Drive no recibieron cambios funcionales.
