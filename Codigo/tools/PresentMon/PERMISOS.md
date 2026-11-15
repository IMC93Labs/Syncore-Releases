# Own / PresentMon — permisos opcionales

PresentMon portátil 2.6.0, MIT; SHA-256 B2A706BC6AD475749E3B7E3409263AA1E6906D45BDCF993F6DBC0F660188F1AF.
SYNCORE ejecuta el colector sin administrador, sin hotkeys ni captura de entradas. Solo recoge el PID del renderer. CPU/GPU siguen usando los sensores existentes. FPS significa frecuencia de Present observada, no necesariamente fotogramas mostrados/generados.

Si Windows deniega ETW, FPS/frametime permanecen no disponibles: no se solicita UAC por juego ni se usa RTSS como fuente de Own. El error del colector se registra mediante Debug.

## Configuración oficial, con autorización expresa

Windows permite controlar sesiones ETW a los miembros del grupo local **Performance Log Users**, SID S-1-5-32-559. Es un permiso persistente de diagnóstico para el usuario y sus aplicaciones, no limitado exclusivamente a SYNCORE; no concede administrador. Algunos proveedores pueden requerir permisos adicionales: la pertenencia al grupo no constituye por sí sola una validación de PresentMon en cada equipo.

El instalador ofrece una tarea opcional, desmarcada por defecto, para autorizar este permiso mediante el mismo script reversible. Solo se ejecuta si se selecciona expresamente; nunca al abrir juegos. También puede ejecutarse manualmente en PowerShell x64 elevado después de revisar y autorizar el cambio:

```powershell
.\Configure-Permissions.ps1 -Mode Enable -UserSid '<SID del usuario local>'
```

Solicita confirmación y guarda un journal antes de añadir la pertenencia. No cambia servicios, registro, grupos de administrador, ACL de juegos ni credenciales. Puede ser necesario cerrar sesión y volver a entrar; no lo fuerza. SYNCORE debe continuar con permisos normales.

Rollback, desde la misma carpeta y con su journal:

```powershell
.\Configure-Permissions.ps1 -Mode Undo -UserSid '<mismo SID>'
```

Solo retira la pertenencia añadida por este procedimiento. No retira una pertenencia anterior. Conserva el journal de rollback. Cerrar sesión actualiza también la retirada del token.

Este procedimiento nunca se aplica automáticamente. Own/PresentMon se ha validado en YAZS con token normal. No se garantiza la disponibilidad de todos los proveedores ETW en cualquier equipo.

Fuentes: [Microsoft StartTrace / permisos ETW](https://learn.microsoft.com/en-us/windows/win32/api/evntrace/nf-evntrace-starttracew), [PresentMon consola](https://github.com/GameTechDev/PresentMon/blob/main/README-ConsoleApplication.md).
