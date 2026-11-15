# Pendientes no resueltos

### Mostrar escritorio desde esquina de la barra

Estado: pendiente / no bloqueante.

PASS:

- Alt+Tab.
- Win+D.

FAIL:

- El botón «Mostrar escritorio» de la esquina de la barra mientras ConsoleShell está fullscreen.

Intentos descartados:

- WindowChrome.
- WM_NCCALCSIZE.
- WS_OVERLAPPEDWINDOW experimental.
- Foreground / GetForegroundWindow.
- DWM cloak.
- NonRudeHWND.
- ITaskbarList2 / MarkFullscreenWindow.
- Políticas Topmost adicionales.

Decisión: conservar fullscreen, autoentrada, barra oculta, Alt+Tab y Win+D. No volver a investigar hasta que v1.1.0 esté terminada y estable.
