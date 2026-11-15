# Game Sync Hub v0.4.4 — Informe de validación funcional

## Resultado

- `dotnet restore`: correcto.
- `dotnet build -c Release`: correcto, sin advertencias ni errores.
- Pruebas: 318/318 correctas (Core 18, LegacyImport 6, Infrastructure 294).
- `validate-v044-console-ux.ps1`: correcto.
- `validate-v043-simplified-flow.ps1`: correcto.
- `validate-v043-console-input.ps1`: correcto.
- `validate-motor-stable.ps1`: correcto.
- Captura visual: 42 escenarios/resoluciones generados y revisados.

## Entrada y experiencia de consola

- Teclado: navegación horizontal/vertical, aceptar, volver, acceso a copias, búsqueda, menú rápido y salida con Escape verificados.
- Mando simulado: conexión, desconexión y once acciones de navegación verificadas.
- Mando físico: pendiente de recorrido manual con hardware disponible.
- Audio: dos pistas ambientales originales y cinco sonidos de interfaz verificados como recursos.
- Preferencias de música, sonidos, volumen, pista, fondo, logotipo y desenfoque verificadas mediante persistencia aislada.

## Google Drive

Se intentó la comprobación real usando una copia temporal y aislada de las credenciales existentes bajo `C:\GameSyncHub_Test\v044-drive`. Windows DPAPI impidió descifrarlas desde la cuenta aislada de ejecución, por lo que la aplicación informó correctamente que era necesario iniciar sesión.

- No se enumeraron saves.
- No se realizaron escrituras remotas.
- No se modificaron credenciales originales.
- La copia temporal fue eliminada.
- La validación real queda pendiente desde la sesión interactiva del usuario; no se debilitó la protección DPAPI.

## Integridad

No se reescribió el motor de sincronización. El validador estable completó sus escenarios sintéticos y dejó el informe en `C:\GameSyncHub_Test\TestReports\v0.4.4-motor-stable.txt`.
