# Publicación estable SYNCORE Games 2.2.6 — 9 de noviembre de 2026

Publicada como estable y Latest: https://github.com/IMC93Labs/Syncore-Releases/releases/tag/v2.2.6

## Drive al actualizar

Se conserva `%LOCALAPPDATA%/SynCore/Credentials`, el AppId y la identidad de cifrado DPAPI CurrentUser. El instalador escribe en la carpeta de programa; el borrado de datos pertenece exclusivamente a la desinstalación con confirmación. El helper mantiene el usuario habitual y eleva solo Setup.

Nueve pruebas nuevas comprueban credenciales cifradas sintéticas, estados Prepared/Cancelled/Failed/Completed, nueva instancia del almacén, renovación con refresh token y estado Connected sin abrir navegador. La selección de actualizador y autorización pasa 94/94. Con las DLL anteriores y las finales, Drive real autentica y lee la raíz correctamente; los archivos cifrados conservan todos sus hashes. No se ejecutó el instalador contra el perfil habitual. Revocación externa de Google o cambio de usuario Windows pueden exigir autorizar de nuevo.

## Paquete y comprobaciones

- 991/991 casos contra las DLL exactas de 2.2.6; incluye saves, recuperación, Drive, actualización e interfaz. Selecciones solapadas, no sumables.
- 30/30 Core y 6/6 Legacy sobre los binarios finales; 48 comprobaciones de empaquetado/runtime.
- Cuatro contratos seguros de entrada de helper/broker correctos, incluido EXE Client con el runtime privado usado en producción. Un intento inicial ejecutó indebidamente el helper raíz junto al hostfxr .NET 8: abrió el diálogo de framework faltante y agotó el tiempo. Se conserva el fallo diagnóstico; la aplicación usa BrokerPackage/Client con el runtime .NET 10 y esa ruta sí está comprobada. No se inició sesión de dispositivo ni servicio.
- Comparación CIL con la candidata `test-release-20261109-drive-mime-fix`: sin cambios en métodos de negocio. Se normalizan únicamente hashes de ruta generados de RegexGenerator; App conserva dos diferencias de orden en búsquedas generadas WinRT. Sin nuevas referencias ni recursos gestionados diferentes. Se conservan assets y dependencias de la candidata.
- Compilación: la restauración inicial necesitó incluir ReadyToRun. El target existente de VLC duplica rutas equivalentes; la publicación de empaquetado toleró esa duplicación sin cambiar producción. El paquete usa las dependencias originales verificadas por hash y los tres controles de runtime VLC pasan. Intentos previos no se contabilizan como éxito.
- Instalador 2.2.6.0, 354443347 bytes; SHA-256 `B5859134A21AB3BBB7BA82435781419ACE46CF015AFC24566B1F78FAB25D7EBB`. 2.481 archivos de inventario verificados.
- Los cuatro adjuntos se descargaron completos del borrador de GitHub y coinciden con los originales y los digests del servidor. Publicación final estable/Latest confirmada. Los IDs, tamaños y digests de los adjuntos 2.2.5 permanecen iguales.
- El actualizador de la instalación 2.2.3 y el de los binarios publicados 2.2.5 detectan 2.2.6 con URL, notas y manifiesto correctos; sondas sin App.OnStartup, instalación ni caché habitual.

## Procedencia y pendientes

El árbol fuente local conserva trabajo anterior sin cerrar; no se ha hecho commit ni push global del código privado. SourceBaseCommit `df28998a8f55e08cde2a4463cd1eba59079cd86a`, SourceWorkingTreeDirty=true y los hashes de 530 entradas se declaran en SOURCE-INVENTORY/PUBLIC-PROVENANCE. El commit público `fb9d58e` contiene solo README y documentación. La recompilación de App/Core/Infrastructure/Legacy/helper/broker cambia metadatos de versión a 2.2.6; no incorpora cambios funcionales posteriores a la candidata validada.

La candidata anterior superó Drive real con dos perfiles aislados y recuperación tras cierre abrupto. Queda pendiente la validación física entre los dos PC cuando el usuario los actualice. No se certifica ausencia absoluta de errores. Instalador sin firma digital; se mantiene el contrato de hash del actualizador.

Archivos fuente de esta publicación: VERSION, Directory.Build.props, installer-release.json y UpdateDriveCredentialPreservationTests.cs. Documentación pública: README.md, docs/guides/features.md y docs/releases/v2.2.6.md. Evidencia: `artifacts/publication-2.2.6-20261109/`.
