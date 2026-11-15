# Game Sync Hub v0.4.6 — ConsolePolish

## Resultado

`v0.4.6 LISTA PARA VALIDACIÓN MANUAL.`

## Audio

- Causa real del silencio reproducida en el EXE: `MediaPlayer` dependía del componente heredado Windows Media Player, ausente en el equipo de validación (`Se requiere Windows Media Player versión 10 o posterior`).
- Solución: WAV PCM embebidos, extracción a caché aislada, verificación de tamaño y SHA-256, reproductores persistentes y fallback automático mediante `SoundPlayer`.
- Música: bucle persistente; `MediaPlayer` conserva volumen y fades cuando está disponible, y el fallback WAV evita el silencio cuando WMP falta.
- Interfaz: `focus.wav`, `accept.wav`, `back.wav`, `error.wav` y `notification.wav` se precargan una sola vez y se reproducen mediante instancias persistentes.
- Pipeline técnico del EXE single-file: PASS. Caché, hashes, apertura, fallback, música y clic quedaron registrados.
- Audición física: pendiente; no se afirma como realizada desde la automatización.

## Interfaz

- Barra superior: logo y modo a la izquierda; nube, batería horizontal, Ajustes y hora a la derecha.
- Batería: porcentaje, relleno proporcional, tres niveles visuales y rayo dentro del cuerpo; sección oculta cuando no existe batería.
- Entrada: aviso temporal centrado para teclado/mando, sin estado permanente en la barra.
- Ajustes: icono vectorial con margen seguro, validado por capturas a 1280×720, 1920×1080 y 2560×1440.
- Carrusel: título redundante eliminado y portada fallback embebida con identidad Game Sync Hub.
- Zona inferior: paneles simétricos 35/30/35, altura reducida, `DESCRIPCIÓN` a la derecha y hueco central libre.
- Leyenda: compacta, centrada y adaptada a teclado o mando.

## Navegación

- Biblioteca: carrusel, nube, Ajustes, Jugar, Detalles y Copias.
- Detalles: foco inicial y activación explícita de Jugar, Copias y Volver.
- Copias: lista, retorno y scroll asociado al foco.
- Nube: comprobar, copias, conflictos, modo sin conexión y cerrar.
- Búsqueda: escritura física, teclado virtual, resultados y retorno.
- Ajustes: pestañas, opciones, Toggle, Slider, ComboBox, botones laterales y scroll.
- Menú rápido: botones, sliders, toggles, retorno y restauración del foco.
- Actividad: lista navegable.
- Diálogos: flechas, Enter/A, Escape/B y cancelación segura enfocada por defecto.

## Validación

- `dotnet restore`: PASS.
- `dotnet build -c Release`: PASS, 0 errores y 0 advertencias.
- `dotnet test`: PASS, 344/344 pruebas.
- `validate-motor-stable.ps1`: PASS; motor estable y Drive aislado sin cambios funcionales.
- `validate-v046-full-console-navigation.ps1`: PASS.
- `validate-v046-audio-runtime.ps1`: PASS sobre el EXE single-file publicado.
- `validate-v046-console-layout.ps1`: PASS.
- Runtime aislado: `C:\GameSyncHub_Test\v0.4.6\AudioRuntime`.
- Evidencias: 78 capturas PNG y `v046-runtime-validation.txt`.

## Fallos encontrados y corregidos

1. Dependencia de Windows Media Player: añadida reproducción WAV nativa de respaldo.
2. Activación visual Detalles → Copias dependiente del árbol WPF: sustituida por activación explícita.
3. Carrera del host WPF al lanzar tres proyectos de tests simultáneamente: el validador del motor los ejecuta secuencialmente.

## Publicación

- EXE: `GameSyncHub_v0.4.6_ConsolePolish_win-x64.exe`
- SHA-256 EXE: `EAF1665C231A1D47E422A7113686122A8D48E20B4BDD62BBA05791B214F2DCDD`
- ZIP: `GameSyncHub_v0.4.6_ConsolePolish_win-x64.zip`
- SHA-256 ZIP: `6CB148EB48C9D507998016C3DF4F1392944860EC950A2649FB0C3722424CB16A`
- ZIP verificado: contiene únicamente el EXE y `RELEASE_NOTES.txt`.
- No se creó `BackUp/` ni `backups/`.

## Pendientes manuales

- Audición física.
- Recorrido con mando físico.
- OAuth real de Google Drive.

`v0.4.6 LISTA PARA VALIDACIÓN MANUAL.`
