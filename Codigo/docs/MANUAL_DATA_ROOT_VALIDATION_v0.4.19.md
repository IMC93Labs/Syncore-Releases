# Validación manual de `--data-root` — Game Sync Hub v0.4.19

1. Cerrar todas las instancias.
2. Borrar únicamente:
   `C:\GameSyncHub_Test\v0.4.19\PerfilLimpio`
3. Ejecutar:
   `GameSyncHub_v0.4.19_DataRootFix_win-x64.exe --data-root "C:\GameSyncHub_Test\v0.4.19\PerfilLimpio"`
4. Comprobar `CommandLine` con `Win32_Process`.
5. Comprobar contenido del perfil.
6. Confirmar que aparece onboarding.
7. Confirmar que no aparece la biblioteca normal.
8. Confirmar en Diagnóstico la ruta efectiva.
9. Cerrar y volver a abrir el mismo perfil.
10. Confirmar persistencia exclusiva.

Resultado esperado: la carpeta contiene `Config`, `Database`, `Cache`, `Logs`, `OAuth`, `Operations`, `Temp` y `Media`; SQLite, MachineId, onboarding y preferencias pertenecen exclusivamente a ese perfil.

