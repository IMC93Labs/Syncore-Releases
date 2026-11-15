# Formato de datos Legacy

## Ubicaciones

- Repo elegido: `<repo>\_SaveSync\profiles.json` y `settings.json`.
- Formato antiguo migrado: `<repo>\_SaveSync\App\Config\...`.
- Bootstrap local: `%APPDATA%\SaveSyncGUI\bootstrap.json`.
- Iconos: `<repo>\_SaveSync\Icons`.
- Backups: `Backups_Auto` y `Backups_Manual`.

## profiles.json

Formato principal:

```json
{
  "profiles": [
    {
      "name": "Juego",
      "original_save_path": "%APPDATA%\\Vendor\\Juego",
      "drive_rel_path": "Juego\\Save",
      "game_exe_path": "C:\\Games\\Juego.exe",
      "custom_icon_path": "Icons\\Juego.png"
    }
  ]
}
```

También acepta un array raíz. Campos desconocidos se ignoran. No hay `schemaVersion`, IDs estables, tipos de plataforma, confirmación, confianza, dispositivo ni estado persistente. `drive_rel_path` es relativa al repo; el destino puede añadir el basename de `original_save_path` salvo que ya coincida.

## settings.json

Objeto JSON extensible; el código solo lee/escribe `last_backup_parent` y preserva otras claves al guardar. Puede contener una ruta personal absoluta, por lo que el importador no la persiste como configuración normal.

## bootstrap.json

Contiene `last_repo` (ruta absoluta personal) y `window_geometry`. No forma parte del importador de perfiles; solo se puede presentar redactado en diagnóstico.

## Conversión 0.1.0

`name → Game.Name`; ruta original → `SaveProfile.OriginalPathTemplate`; ejecutable/icono/shortcut si existen → campos informativos. La ruta se expande para validar y se vuelve a convertir a plantilla portable. Un perfil Blocked no se importa; Suspicious exige revisión explícita. No se usa `drive_rel_path` para crear carpetas.
