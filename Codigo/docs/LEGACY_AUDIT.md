# Auditoría de SaveSyncGUI 2.6.52

## Evidencia y alcance

Fuente original: `BackUp/Originales/SaveSyncGUI_v2.6.52.zip`, SHA-256 `711F436BA737A3A658C94C15880B10AF6E8729B39DEC221684399A40B1860A60`. Copia extraída sin ejecutar en `Codigo/Legacy/SaveSyncGUI_v2.6.52/`. El ZIP contiene 9 entradas: `SaveSyncGUI.py`, build batch y seis assets. Hash del Python: `D3C33B44923F289B418BD409936BC1DB29F1F754A7BC70E1FA0F4F7DEC040ED1`; build: `2235C93DE3324456358112C035B2D9F80738F3884B0A86A3CBA571E10C8ECC0A`.

## Estructura, entrada y dependencias

Aplicación monolítica Tkinter de 3.166 líneas. `main()` (3154) ejecuta primero `_admin_link_mode`, crea `Tk`, instancia `SaveSyncGUI` y entra en `mainloop`. Dependencias estándar: `json`, `pathlib`, `shutil`, `subprocess`, `ctypes`, threading; Pillow es opcional para iconos/fondos. No hay gestor de paquetes ni lockfile. El batch instala/actualiza `pip`, PyInstaller y Pillow desde Internet, borra `build`, `dist` y `.spec`, y produce un `--onefile --windowed` con assets.

## Configuración y datos

`GameProfile` (812-817) contiene `name`, `original_save_path`, `drive_rel_path`, `game_exe_path`, `custom_icon_path`. `CloudConfig` (820-964) guarda `profiles.json` y `settings.json` bajo `<repo>\_SaveSync`; settings conserva `last_backup_parent`. El bootstrap local `%APPDATA%\SaveSyncGUI\bootstrap.json` guarda `last_repo` y `window_geometry` (693-708, 1098-1103, 1681-1684, 2521-2524).

El código tolera formato raíz array o `{profiles:[...]}` y filtra claves desconocidas (928-936). Escritura usa `.tmp` + `replace` (945-963), una buena idea local, pero no hay schema version, bloqueo entre procesos, backup del JSON ni recuperación de un tmp huérfano. Errores de lectura se silencian y pueden convertirse en lista vacía (910-938).

## Variables y resolución de rutas

`_expand_path` (165-175) trata `%DOCUMENTS%`, variables del entorno y `~`. `_norm_path` usa `realpath`, `abspath` y `normcase` (159-163). `_to_portable_local_path` (1886-1962) convierte AppData, LocalAppData, LocalLow, Documents y OneDrive a plantillas. Son conceptos reutilizables, pero el orden de patrones pone `Local` antes de `LocalLow`, no valida variables desconocidas y la portabilidad se mezcla con UI/escritura.

## Junctions y estados

Detección primaria por `FILE_ATTRIBUTE_REPARSE_POINT` (587-610) y fallback comparando `realpath` (613-625). No comprueba el tag del reparse point, por lo que junction/symlink/mount point se agrupan. La validación de destino usa `samefile` y fallback normalizado (2058-2097, 2148-2172).

El semáforo `_profile_health_state` (2104-2185) devuelve `incomplete`, `warn`, `error` u `ok`: verde requiere junction al destino esperado y datos en Drive; amarillo significa datos remotos sin junction; conflicto, enlace incorrecto o datos locales sin enlace son rojo. Es útil como modelo conceptual, pero agrupa estados distintos y captura toda excepción como `error` sin diagnóstico.

Creación `_mklink_junction` (647-667): crea destino, elimina cualquier `link_path` existente mediante `_remove_dir_force`, crea el padre y llama `cmd /c mklink /J`. Si falla, `_link_profile` puede elevar con `ShellExecuteW runas` (738-790). El modo admin recibe rutas en argumentos sin un token de autorización ni revalidación completa.

## Activar/reparar

`_link_profile` (2614-2777) maneja cuatro casos:

1. Junction existente: lo elimina/recrea.
2. Solo Drive: crea junction.
3. Solo PC: copia merge a Drive, intenta renombrar local a `_old_...`, crea junction.
4. Ambos: copia backup local, intenta renombrar local y usa Drive.
5. Ambos vacíos: crea junction.

No existe journal transaccional. Los renombrados de 2713-2715 y 2752-2754 silencian el fallo y continúan; después `_mklink_junction` puede borrar recursivamente la carpeta original. Si `mklink` falla tras copia/renombrado, no hay rollback automático. La copia merge sobrescribe archivos homónimos (197-219) y no verifica hashes, recuento o espacio.

## Guardarraíles

`_dangerous_local_base_reason` (1750-1798) bloquea coincidencias exactas con raíz, perfil, AppData, LocalLow, Documents, Desktop, Downloads, Pictures, Videos, Windows y Program Files. `_risky_container_reason` (1986-2001) señala My Games/Saved Games/Save Games. La UI propone anexar la hoja de `drive_rel_path` (1801-1880, 2003-2056).

Limitaciones: no bloquea ProgramData, temp, rutas UNC, padres de carpetas críticas, comodines, rutas que contienen ubicaciones críticas, bucles, volumen o anchura; se basa mucho en nombres; la corrección automática deriva de una ruta Drive no confiable; al guardar puede permitir continuar tras rechazar una corrección. La nueva base reemplaza este código.

## Backups, shortcuts e iconos

Backup manual (2578-2603) hace merge copy sin manifest/hash. Conflicto hace backup automático, pero solo comprueba que la copia no lanzó error. Accesos directos (2782-2848) usan PowerShell COM `WScript.Shell`; el launcher del juego pasa por `cmd.exe` con string interpolado, susceptible a quoting/nombres especiales. Iconos se extraen mediante `ctypes`/PowerShell/Pillow y se materializan bajo `_SaveSync\Icons` (2392-2483); varias excepciones se silencian.

## Migraciones y fallos parciales

`ensure_structure` mueve JSON/TXT desde `_SaveSync\App\Config` a la raíz con `replace` (878-907). No hay versión, preflight, copia, log ni rollback; excepciones se ignoran. `_migrate_profile_paths` reescribe configuración al detectar cambios (1964-1983), también con errores silenciados. No hay registro auditable permanente.

## Elementos reutilizables

Conceptos: plantillas portables, datos bajo `_SaveSync`, separación de backups auto/manual, estados de salud, detección Read Only de reparse points, atomic replace de JSON e iconos en repo. No se copia código.

## Elementos a reescribir

Toda modificación de filesystem/junction, migraciones, backup/snapshot, rollback, logging, persistencia, ejecución/elevación, shortcuts, validación de rutas y manejo de errores. Deben pasar por contratos, preflight, audit trail, transacciones/journal y pruebas de fallo.
