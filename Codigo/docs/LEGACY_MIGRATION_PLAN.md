# Plan de migración Legacy

1. Seleccionar manualmente la carpeta que contiene `profiles.json`/`settings.json`.
2. Abrir exclusivamente en lectura; registrar hashes de entrada y nunca ejecutar `SaveSyncGUI.py/.exe`.
3. Parsear formatos array/objeto y conservar errores por registro.
4. Expandir variables solo para análisis; convertir a plantilla portable antes de persistir.
5. Validar cada ruta como Allowed/Suspicious/Blocked y detectar reparse points sin modificarlos.
6. Mostrar nombre, fuente, plantilla, icono/shortcut, razones y estado.
7. Exigir selección y confirmación explícitas; Blocked nunca se importa.
8. Crear `Game`/`SaveProfile` en una transacción futura y registrar evento de auditoría.
9. No importar junctions como válidos, no copiar backups, no crear carpetas ni accesos directos.
10. Mantener Legacy intacto para comparación y permitir reintento idempotente mediante deduplicación futura.

0.1.0 implementa los pasos 1-8: la UI presenta selección por registro, deshabilita los Blocked y exige una confirmación explícita antes de persistir. La transacción conjunta/deduplicación se endurecerá en 0.1.x.
