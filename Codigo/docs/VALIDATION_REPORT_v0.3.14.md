# Informe de implementación y validación v0.3.14

Fecha: 2026-07-22. Versión: Game Sync Hub v0.3.14, Fase 3.14 — Bandeja e inicio en segundo plano.

## Resultado

1. **Causa anterior:** v0.3.13 conectaba `NotifyIcon.MouseUp` a una acción que solo ejecutaba `ShowOrActivate`; no existía una operación Toggle ni un camino para ocultar una ventana ya visible.
2. **Eventos NotifyIcon:** se usa exclusivamente `MouseDoubleClick` izquierdo para alternar. El clic simple no ejecuta acciones y los comandos del menú son independientes.
3. **Clic/doble clic:** no existen manejadores `MouseUp` ni `MouseClick`; debounce de 250 ms, `SemaphoreSlim` y coordinador central impiden carreras y aperturas duplicadas.
4. **Toggle:** `ToggleVisibilityAsync` crea una sola MainWindow si falta, muestra/restaura la existente si está oculta o minimizada y oculta/quita de la barra la visible.
5. **Minimizar:** con el ajuste activo, `WindowState.Minimized` conserva la ventana, la oculta y establece `ShowInTaskbar=false`; al restaurar mantiene PID, HWND, tamaño, posición y estado Normal/Maximized. Desactivado usa la minimización normal.
6. **Cerrar:** la X se intercepta en el coordinador y oculta a bandeja sin destruir UI ni agente. El primer uso muestra un aviso de bandeja; su preferencia queda persistida. El cierre real solo usa `Salir completamente`.
7. **Ajustes:** nueva sección `Inicio y segundo plano` con inicio con Windows, inicio minimizado, minimizar a bandeja, aviso de ocultación, reparación y salida completa.
8. **Inicio con Windows:** `IAutoStartManager` tiene implementaciones `WindowsUserAutoStartManager` y `FakeAutoStartManager`; Windows usa únicamente HKCU Run y solo el valor propiedad de Game Sync Hub.
9. **Ruta/argumentos:** ruta absoluta entre comillas y `--agent --start-minimized`, o `--agent --start-visible`; Demo añade `--demo`. No se registran rutas de compilación durante las pruebas.
10. **Ruta movida:** una orden distinta/corrupta se marca `El inicio con Windows necesita repararse`; no se sustituye hasta reactivar el ajuste o pulsar reparación.
11. **Coordinación:** agente/UI continúan en un proceso único con mutex por SID/sesión, named pipe CurrentUserOnly, un `IMainWindowCoordinator` y un único NotifyIcon.
12. **Persistencia:** SQLite separa Normal/Demo y guarda los tres ajustes, aviso y geometría de ventana. Nunca persiste Minimized; una posición fuera de pantallas se corrige al área visible.
13. **Pantallas:** se guarda monitor y escala DPI; se probó desconexión simulada de monitor y corrección de posición. La ventana de progreso usa el monitor del cursor. La prueba física multipantalla queda incluida en el manual.
14. **Concurrencia:** 20 alternancias reales, 20 actualizaciones simultáneas de autoarranque simulado y 100 toggles de modelo convergieron sin duplicados.
15. **Tests:** 250 superados: 18 Core, 6 LegacyImport y 226 Infrastructure; 0 omitidos, 0 fallidos, 0 advertencias y 0 errores de compilación.
16. **Validadores:** PASS en tema, auditoría, cuatro validadores v0.3.12, tres v0.3.13 y los dos v0.3.14.
17. **Informes:** `C:\GameSyncHub_Test\TestReports\v0.3.14-tray-behavior.txt` y `C:\GameSyncHub_Test\TestReports\v0.3.14-autostart.txt`; los siete informes heredados también fueron regenerados en `TestReports`.
18. **EXE:** `Compilados\GameSyncHub_v0.3.14_Fase3.14_win-x64.exe`, SHA-256 `EDB8FA1D69C4D19D6356C6F6ED28E0FC048E5BED55495C3CB2FFF113538DAB9D`.
19. **ZIP:** `Compilados\GameSyncHub_v0.3.14_Fase3.14_win-x64.zip`, SHA-256 `842F3E2C097A6E8E90F1CF0443D660224DDE156DB35D81A3294B41DA511627F4`; contiene únicamente EXE y `RELEASE_NOTES.txt` UTF-8.
20. **Drive real:** no se accedió, listó, migró ni modificó Google Drive real; el protocolo remoto y los controles de migración no cambiaron.
21. **Inicio real:** el fingerprint completo de HKCU Run fue idéntico antes y después del validador. No se declara validado el inicio real con Windows.
22. **BackUp/residuos:** no se recreó `BackUp/` ni `Backups/`; quedaron 0 procesos, 0 `.lock`, 0 `.tmp`, 0 pipes y 0 mutex residuales. Secret scan limpio y auditoría válida con 210 entradas.
23. **Pendiente:** ejecutar `MANUAL_TRAY_AUTOSTART_TEST_v0.3.14.md`, deteniéndose antes de escribir HKCU real hasta obtener autorización expresa.

La prueba externa utilizó el EXE publicado y verificó PID/HWND reales, alternancia visible/oculta, barra de tareas, minimizar, cierre por X simulado a través del evento real, restauración, proceso único e icono único.
