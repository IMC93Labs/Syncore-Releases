# Guía de usuario — Fase 1

GameSync Hub 0.1.1 es una base segura con interfaz oscura coherente y entrega OneFile autocontenida. Al iniciar se muestra el asistente: elige almacenamiento, marca opciones y pulsa **Analizar**; hasta ese botón no comienza nada. Las detecciones generales son simuladas.

Pantallas: Dashboard muestra estado; Biblioteca y Perfiles muestran datos locales; Importar lee una carpeta Legacy; Auditoría consulta el historial permanente; Ajustes reabre el asistente; Modo consola es una vista previa que se cierra con `Esc`; Acerca de muestra versión y branding.

Estados: `READ ONLY` solo lee; `DRY RUN` simula sin cambiar; `MOCK` devuelve datos ficticios; `NOT IMPLEMENTED` no está disponible. Esta versión no mueve/restaura saves, no crea junctions, no lanza juegos, no cambia Windows y no conecta con Google Drive.

Modo normal: abre `GameSyncHub_v0.1.1_Fase1.1_win-x64.exe`. Demo: ejecuta `GameSyncHub_v0.1.1_Fase1.1_win-x64.exe --demo`. Sus datos están aislados de la aplicación normal y no es necesario instalar .NET.
