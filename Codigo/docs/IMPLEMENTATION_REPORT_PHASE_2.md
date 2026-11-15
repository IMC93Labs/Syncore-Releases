# Informe de implementación — Fase 2

Game Sync Hub v0.2.0 incorpora biblioteca persistente, instalaciones por dispositivo, alta EXE/LNK/URI/manual, detección local autorizada y cancelable, clasificación/revisión de candidatos, resolución de duplicados, favoritos, categorías, archivado, asociación segura de perfiles y revisión Legacy conjunta.

La migración SQLite 2 añade `GameInstallations` y `Categories` dentro de la transacción de inicialización y conserva la migración 1. EXE se inspecciona mediante `FileVersionInfo` y extracción controlada de icono; LNK se lee mediante `IShellLinkW`/`IPersistFile`, sin ejecutar destinos.

Fuentes habilitadas: escritorios de usuario/público, menús Inicio de usuario/común y carpetas elegidas expresamente. Se excluyen discos completos, Windows, red, extraíbles y ubicaciones no autorizadas. Demo usa base, audit, assets, dispositivo y candidatos ficticios independientes.

Validación automatizada: 56 pruebas, incluidas migración sin pérdida, CRUD, filtros, categorías, favoritos, archivo/restauración, instalaciones, EXE, LNK/argumentos/rotos, duplicados/ediciones, transacciones parciales, cancelación, confianza, exclusiones, autorización, saves, audit, assets y separación Demo.

Validación final: restore correcto, build Release con 0 advertencias/0 errores, 56/56 pruebas, tema y branding válidos, audit trail válido y smoke OneFile normal/Demo respondiendo. Las pruebas funcionales controladas cubren EXE, LNK con argumentos y roto, carpeta autorizada, revisión/importación, edición CRUD, favorito, categoría, archivo/restauración, retirada local, ruta de save, persistencia, aislamiento Demo y ausencia de ejecución/modificación externa.

Entrega: `Compilados/GameSyncHub_v0.2.0_Fase2_win-x64.exe`, SHA-256 `DCB4015C153E27158C28F0244465174270E0BCDA2C2AFA2E9CE73CF15A6DA0BD`; ZIP `Compilados/GameSyncHub_v0.2.0_Fase2_win-x64.zip`, SHA-256 `8010F281380C322E65C748B8EA44E8EE3B8A29AA3A58A0FF1929D6B3D43DE335`, con solo EXE y `RELEASE_NOTES.txt`.

Backup fuente: `BackUp/Versiones/GameSyncHub_v0.2.0_Fase2_Codigo_2026-07-17_2241.zip`, SHA-256 `4E5CE6217B731627297CF280CA4C0256D73CDF9AC47AB60072C9BC5FED5FC0CB`.

Junctions y snapshots siguen en Dry Run; nube, sincronización y launcher no se implementan. Ningún flujo ejecuta candidatos ni modifica saves. La próxima fase recomendada es seguimiento seguro de sesiones y diseño de snapshots con rollback verificado.

## Corrección v0.2.1 — Fase 2.1

La ventana principal abre maximizada sin modo kiosk y conserva el marco nativo. El hero usa el icono cuadrado oficial junto a un wordmark y subtítulo WPF; Biblioteca incorpora inputs, labels y desplegables oscuros explícitos; Añadir/Editar juego aplica fondo, tipografía, labels, campos y acciones del tema global. Juegos detectados cambia las tarjetas altas por filas compactas sin perder selección, origen, tipo, confianza, advertencias, duplicados ni revisión.

Se añade una advertencia visible que recomienda Demo o datos temporales y evitar saves importantes. No se modifican servicios, esquema SQLite ni capacidades: launcher, junctions, snapshots y nube continúan deshabilitados. La regresión automatizada queda en 60 pruebas, incluidas comprobaciones de layout/recursos sin coordenadas de píxel.

Validación final v0.2.1: restore correcto, build Release con 0 advertencias/0 errores, 60/60 pruebas, branding y tema válidos, cadenas de auditoría normal (13 entradas) y Demo (7 entradas) válidas. Se abrieron realmente la ventana principal maximizada, Biblioteca, su desplegable, Añadir/Editar juego y Juegos detectados; el OneFile normal y `--demo` mostró `GameSync Hub`, respondió y cerró correctamente con raíces SQLite separadas.

Entrega: `Compilados/GameSyncHub_v0.2.1_Fase2.1_win-x64.exe`, SHA-256 `6A33FD788FEA05D1466CE0FD4A9548EE550CC65504262AAAD46D886A5938BFD3`; ZIP `Compilados/GameSyncHub_v0.2.1_Fase2.1_win-x64.zip`, SHA-256 `E4F47B13DCE8D07E4AF78FA5D91809F17AEC36FC43AE210B95C0E48C3B61F476`, con solo EXE y `RELEASE_NOTES.txt`.

Backup fuente: `BackUp/Versiones/GameSyncHub_v0.2.1_Fase2.1_Codigo_2026-07-17_2328.zip`, SHA-256 `DD978946B5724724AF124D0855FBEDB3E9C9A721B96F214BD92F70EDA627892C` (95 entradas, versión y `PROYECTO.md` verificados).

## Corrección v0.2.2 — Fase 2.2

Se recupera `logo-horizontal-principal.png` en los heroes sin modificar los originales, con `Stretch=Uniform`, escalado de alta calidad y tamaños inferiores a su resolución nativa. Labels, rutas, botones y columnas relevantes usan Auto/Star, wrap, mínimos o tooltip según corresponda.

La detección separa **Carpeta seleccionada** de **Ubicaciones habituales**. La primera usa exclusivamente la carpeta autorizada y recursividad visible, desactivada por defecto; la segunda usa únicamente las fuentes mostradas. Cada análisis sustituye candidatos, Reanalizar repite el alcance actual, Limpiar resultados vacía solo el conjunto temporal y registra auditoría, y Nueva búsqueda restablece el estado. El diagnóstico informa archivos, tipos y duplicados descartados, revisables y errores.

La identidad combina ruta final normalizada case-insensitive, destino/argumentos LNK y URI; también resuelve rutas Windows cortas/largas. BAT/CMD y tipos no admitidos quedan descartados, instaladores/helpers se ignoran y herramientas como Arduino/Fusion reciben confianza baja. Tras importar, los procesados desaparecen, quedan pendientes/fallidos, Biblioteca se refresca y los duplicados pendientes se recalculan.

Ajustes incorpora reinicio con el mismo EXE entre normal y `--demo`. Demo queda indicado por texto en título, sidebar, Dashboard y Ajustes. El restablecimiento requiere confirmación fuerte, espera el cierre del proceso anterior y elimina únicamente la raíz controlada `%LOCALAPPDATA%\GameSyncHub\Demo\` antes de regenerar Demo; no existe reset normal.

Validación automatizada: restore correcto, build Release con 0 advertencias/0 errores y 71/71 pruebas. Branding/tema y audit trail normal (36 entradas) y Demo recreado (6 entradas) válidos. La prueba OneFile controlada obtuvo 3 candidatos sin recursividad y 4 con ella, excluyó BAT/fuentes ajenas, reemplazó sin acumular, limpió a cero sin alterar Biblioteca, retiró el importado de pendientes y lo marcó duplicado al reanalizar; el registro de prueba se eliminó después. El ciclo normal → Demo → reset Demo → normal conservó el hash de la base normal, recreó la base Demo y terminó sin procesos residuales.

Entrega: `Compilados/GameSyncHub_v0.2.2_Fase2.2_win-x64.exe`, SHA-256 `081A83F9E0A5DDC6CE7CA5481E3506303149E4498C7B80A0A988571262052AC8`; ZIP `Compilados/GameSyncHub_v0.2.2_Fase2.2_win-x64.zip`, SHA-256 `8A9DAB3BFDAE5B04FE26FC959F04D8C33DE8C7FAFF17598D183E3469343ED1BD`, con solo EXE y `RELEASE_NOTES.txt`.

Backup fuente: `BackUp/Versiones/GameSyncHub_v0.2.2_Fase2.2_Codigo_2026-07-18_1422.zip`, SHA-256 `3A341E63E4218EDE55CA030A6767A3A2D856EEC1EA7846F39D773787998B316F` (95 entradas, versión, `PROYECTO.md` y servicio de detección verificados).

No se modificó SQLite ni se añadieron funciones de Fase 3: launcher, seguimiento, mando, consola funcional, junctions, snapshots, saves reales, nube y metadatos online permanecen deshabilitados.

## Ajuste v0.2.3 — Fase 2.3

El hero conserva el logo horizontal oficial y superpone el subtítulo en texto WPF a 15 pt, semibold, con contraste alto y glow sutil. La lista compacta amplía el área de icono, mantiene escalado de alta calidad y usa un placeholder único cuando EXE/LNK no ofrece icono. Durante la detección, el servicio existente extrae el icono del ejecutable o del destino del acceso directo sin ejecutar archivos.

El análisis manual admite como revisables exclusivamente `.exe` y `.lnk`. Los demás tipos se contabilizan como descartados, nunca como candidatos; además se excluyen instaladores, desinstaladores, actualizadores, crash handlers, redistribuibles, soporte y herramientas auxiliares evidentes. Los candidatos restantes se ordenan por confianza y similitud con el nombre de la carpeta para priorizar el ejecutable principal sin introducir un clasificador complejo.

Validación: build Release con 0 advertencias/0 errores y 74/74 pruebas automatizadas, incluidas importación y persistencia. El OneFile real abrió Dashboard, detectados y Ajustes Demo; sobre 15 archivos controlados produjo 3 revisables, 7 tipos descartados, 1 duplicado descartado y 0 errores, con iconos visibles y sin incluir auxiliares ni el EXE anidado. La activación automatizada del diálogo de importación no fue posible con el escritorio bloqueado, por lo que esa confirmación manual queda pendiente en una sesión interactiva desbloqueada. No se modificó SQLite ni se añadieron launcher, ejecución, seguimiento, mando, junctions, snapshots, saves, nube o metadatos online.

Entrega: `Compilados/GameSyncHub_v0.2.3_Fase2.3_win-x64.exe`, SHA-256 `FC950C0B7A4271AF3CD5734B90BA3DC2245F38E1A5CE484F5676B0A6CE5F540B`; ZIP `Compilados/GameSyncHub_v0.2.3_Fase2.3_win-x64.zip`, SHA-256 `591A5603F1EA7D7E296B5BC2BF358CED9400214167473641B81A85D94F46E903`, con solo EXE y `RELEASE_NOTES.txt`.

Backup fuente: `BackUp/Versiones/GameSyncHub_v0.2.3_Fase2.3_Codigo_2026-07-18_1539.zip`, SHA-256 `DC42563E715DD19EFFFABE5BC0E03079FF56D9D95AD23C00469953AC8F222574`.

## Ajuste v0.2.4 — Fase 2.4

El hero usa el logo horizontal oficial sin modificar el PNG y recorta visualmente la zona de su subtítulo incrustado; la cabecera muestra una sola versión WPF del lema. Juegos detectados conserva únicamente **Analizar carpeta** como acción principal, reemplaza automáticamente los candidatos temporales en cada pulsación y muestra Cancelar análisis solo durante una operación activa.

Las acciones Revisar, Usar existente, Otra edición e Ignorar usan una fila horizontal sin wrap y exponen una explicación breve. Los comandos internos anteriores se conservan como soporte, pero Buscar en ubicaciones habituales, Reanalizar, Limpiar resultados y Nueva búsqueda ya no aparecen en la interfaz. No se modificaron detección, importación, persistencia, duplicados, archivo/restauración, retirada de instalación, SQLite ni capacidades de Fase 3.

Validación: build Release con 0 advertencias/0 errores, 75/75 pruebas y validador de tema correcto. El OneFile real se abrió en modo normal y Demo; una carpeta controlada produjo 1 revisable sin recursividad y 2 al activarla, sustituyendo el conjunto anterior. Las capturas verificaron el subtítulo único, los controles retirados ausentes y las cuatro acciones alineadas; la ayuda accesible de las cuatro acciones también fue comprobada.

Entrega: `Compilados/GameSyncHub_v0.2.4_Fase2.4_win-x64.exe`, SHA-256 `D3DE84C7A8823282D0FF9D546A6053401BDA37F43B69A06E69A3724F2E737798`; ZIP `Compilados/GameSyncHub_v0.2.4_Fase2.4_win-x64.zip`, SHA-256 `0049C859082E26F3DA9B8F431D7758D6B5A3B70437AC0B01BEE41F58E6DA9780`, con solo EXE y `RELEASE_NOTES.txt`.

Backup fuente: `BackUp/Versiones/GameSyncHub_v0.2.4_Fase2.4_Codigo_2026-07-18_1740.zip`, SHA-256 `02FEC16A4AE170259E39BCF9E903D0D5A59362C7B2B86BE73F8534CDBF81FC6B` (95 entradas; hash, versión y `PROYECTO.md` verificados).

## Hotfix v0.2.5 — Fase 2.5

El cierre de v0.2.4 quedó identificado en Windows/.NET Runtime: `LibraryService.AssociateSavePathAsync` lanzaba `InvalidOperationException` al recibir una ruta `Blocked`; el controlador WPF `MainWindow.AssociateSave_Click`, de tipo `async void`, solo trataba el caso sospechoso y la excepción escapaba por `Task.ThrowAsync` hasta el Dispatcher, terminando el proceso. El flujo devuelve ahora estados controlados `Blocked`, `ConfirmationRequired`, `Duplicate`, `Busy` o `Associated`, y el controlador registra y presenta cualquier fallo sin cerrar la aplicación.

SQLite migra a esquema 3. Antes de abrir en escritura una base anterior se crea una copia verificada; si falla, no empieza la migración. Se añaden dispositivo, ruta normalizada y fechas, se consolidan duplicados exactos conservando los campos válidos y se crea `UX_SaveProfiles_GameDevicePath`. La aplicación serializa la asociación y la base mantiene la garantía única ante concurrencia. Los intentos repetidos quedan como `SaveProfileAssociationSkippedDuplicate`, no como éxito.

Validación final: build Release 0 advertencias/0 errores y 89/89 pruebas. El OneFile publicado se ejecutó en normal y Demo con `GAMESYNCHUB_TEST_MODE=1` y raíz aislada `C:\GameSyncHub_Test\RuntimeData`; consolidó dos perfiles en uno, creó backup previo, rechazó rutas equivalentes y críticas, clasificó `Documents\My Games` como sospechosa, conservó persistencia y aislamiento, verificó ambas cadenas de auditoría y cerró sin procesos residuales. Los dos archivos de `SavesDummy` conservaron nombre, tamaño y SHA-256, sin ZIP, `_old`, junction o snapshot. Queda únicamente la revisión estética de diálogos por el usuario.

Entrega: `Compilados/GameSyncHub_v0.2.5_Fase2.5_win-x64.exe`, SHA-256 `E33B6A2761C3A6340AA5E567B5F212CDDE80C06473F25C878E662BAD1373603E`; ZIP SHA-256 `D4BD5D3FA66D28B9CE74F54F9A9D995E24741B6CACBAC3B459191364E8FB7B5D`, con solo EXE y notas UTF-8.
