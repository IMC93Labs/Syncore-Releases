# Integridad del motor para v0.4.3

## Alcance revisado

- `GameSyncHub.Core`: dominio, contratos, estados y reglas del motor.
- `GameSyncHub.Infrastructure`: snapshots estables, paquetes, commits, Current/Previous, Google Drive, conflictos, restauración, journals, junctions, agente, procesos y recuperación.
- `GameSyncHub.LegacyImport`: lectura e importación conservadora del formato anterior.
- `GameSyncHub.App`: únicamente composición e integración de los servicios anteriores; no decide el contenido ganador ni publica estados remotos.

## Continuidad desde v0.3.17

La documentación de v0.4.0, v0.4.1 y v0.4.2 declara que las fases posteriores conservaron el motor estable y limitaron sus cambios al shell WPF y a integración. El repositorio disponible no conserva una referencia histórica de código fuente v0.3.17 con la que generar un diff binario completo; por ello la comprobación se basa en inspección del código actual, contratos, pruebas de regresión heredadas y el validador `validate-motor-stable.ps1`.

No se encontró un fallo reproducible que justifique reescribir el motor. Los cambios de v0.4.x revisados son de interfaz, preferencias, estado presentado al usuario y conexión con coordinadores existentes.

## Invariantes verificadas

- Un paquete incompleto o con hash incorrecto no se publica como Current.
- `Synced` requiere contenido local y commit remoto lógicamente equivalentes.
- Previous y variantes de conflicto permanecen recuperables.
- Una restauración conserva la versión sustituida.
- Un mismo OperationId es idempotente.
- Los conflictos conservan ambas ramas y no eligen un ganador silencioso.
- No se reemplaza ActiveSave mientras el juego está activo.
- Offline mantiene una copia local válida y una operación pendiente recuperable.
- Los journals convergen tras reinicio o dejan el estado en NeedsAttention.
- Las rutas con traversal, absolutas o reparse points inesperados se rechazan.
- El junction solo se confirma después de verificar origen, destino y operación.
- El agente y la detección de procesos no ejecutan trabajo destructivo durante una sesión.
- La migración legacy conserva la generación original.

## Validación previa

- `dotnet restore`: PASS.
- `dotnet build -c Release`: PASS, cero errores y cero advertencias.
- Suite completa: 299 pruebas disponibles; la primera ejecución paralela sufrió un cierre transitorio del host WPF después de 267 pruebas, sin fallo de aserción.
- Repetición aislada de infraestructura: 275/275 PASS.
- `validate-motor-stable.ps1`: PASS, incluyendo validación aislada de Drive.

## Riesgo

No se detectó riesgo funcional en el motor. El único incidente previo fue una terminación no determinista del host de pruebas WPF; no se reprodujo en las validaciones posteriores.

## Validación posterior

- `dotnet restore`: PASS.
- `dotnet build -c Release`: PASS, cero errores y cero advertencias.
- Suite completa: 310/310 PASS (Core 18, Legacy 6, Infrastructure 286).
- `validate-motor-stable.ps1`: PASS; su prueba externa aislada adicional también pasó.
- `validate-v043-simplified-flow.ps1`: PASS.
- `validate-v043-console-input.ps1`: PASS.
- Ejecución real del EXE publicado en modo Demo aislado: PASS.
- Capturas: 33/33, once escenarios en 1280×720, 1920×1080 y 2560×1440.

No se modificó el motor estable durante la implementación v0.4.3.
