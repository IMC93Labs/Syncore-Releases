# Prueba manual controlada de Google Drive — v0.3.10

Usar exclusivamente `C:\GameSyncHub_Test\SavesDummy`. No seleccionar saves reales, no borrar ni mover elementos en Drive y detenerse ante cualquier ruta distinta, conflicto inesperado o mensaje de integridad.

## A. Estado inicial

Registrar nombres, tamaños y SHA-256 de todos los archivos de `SavesDummy`; anotar el estado de la tarjeta y confirmar la ruta remota `Game Sync Hub Server/Juegos/<Juego>/Partida principal`.

## B. Primera copia

Pulsar **Crear primera copia segura**, confirmar el texto de protección, observar las etapas de progreso y comprobar **Todo sincronizado**. En Drive, revisar sin modificar que existen `Generaciones`, `Conflictos` y `Estado`, una primera generación y HEAD.

## C. Simular avance

Guardar el contenido anterior de `partida-prueba.sav`, añadir una línea identificable y sincronizar. Comprobar una segunda generación y que la primera continúa presente. Detenerse si desaparece cualquier versión.

## D. Reinicio

Cerrar y abrir la aplicación. Confirmar que recuerda proveedor, ruta y estado, y que no crea otra primera generación.

## E. Sin cambios

Sin modificar archivos, sincronizar otra vez y confirmar que no aparece una generación innecesaria.

## F. Launcher automático

Abrir `JuegoPrueba` desde Game Sync Hub. Modificar `SavesDummy` solo mediante el juego/simulador controlado, cerrarlo y comprobar snapshot y sincronización posterior automática.

## G. Seguridad final

Verificar archivos locales accesibles, junction dirigido a la caché local, snapshots verificados y ausencia de ZIP, `_old` o staging dentro de `SavesDummy`. Confirmar que ninguna versión fue borrada. No declarar Google Drive real validado hasta completar todas las fases.
