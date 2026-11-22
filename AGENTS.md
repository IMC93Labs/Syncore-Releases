# AGENTS.md — SYNCORE (instrucciones compartidas Claude Code / Codex)

Este archivo es la fuente única de reglas para ambos agentes. `CLAUDE.md` solo remite aquí.
Contexto e historial de relevo: `docs/RELEVO-DESARROLLO.md` (léelo antes de tocar nada).

## Estado del proyecto
- Versión final validada: **2.2.9 R3** (validada el 2026-11-15 en portátil y segundo PC). Uso privado.
- Copia sellada: `Versiones/v2.2.9-r3-final/` (instalador, bundle Git, SHA256SUMS, CIERRE.md, evidencias). Esa carpeta es **solo lectura**; no se edita ni se regenera.
- Checkpoint Git de R3: tag `v2.2.9-r3-final` (commit `b88a9be`), dentro de `SynCore-2.2.9-R3.bundle`.
- SYNCORE está técnicamente terminado en R3. Cualquier desarrollo nuevo (p. ej. integración VR) requiere **autorización explícita del propietario**.

**Abrir el agente en:** `C:\Users\Vector GP77\Desktop\Proyectos IA\SynCore` (repositorio principal, único). Rama de trabajo actual: `claude/r3-trabajo`, basada exactamente en R3. Las versiones nuevas salen de ramas hijas de esta rama (p. ej. `claude/v2.3.0-...`), nunca de `codex/v2.0.0`.

## Estructura
- `Codigo/` — solución .NET (`Codigo/SynCore.sln`): `src/` (App WPF, Core, Infrastructure, LegacyImport), `tests/`, `tools/`, `installer/`, `scripts/`, `assets/`.
- `Versiones/` — releases archivadas (ignorada por Git).
- `Codigo/artifacts/`, `bin/`, `obj/`, `build/`, `dist/`, `.dotnet-cli/`, `.appdata/` — generados; no versionar ni tomar como fuente.

## Reglas obligatorias
1. **Nunca** tocar credenciales, tokens, `BuiltInGoogleOAuth.bin`, perfiles de usuario (`%LOCALAPPDATA%\SynCore`), ni partidas de juegos. No imprimirlos ni copiarlos a logs, commits o chat.
2. No compilar, publicar, generar instaladores ni ejecutar SYNCORE contra Google Drive real salvo petición explícita del propietario.
3. No cambiar de rama, restaurar versiones, hacer `reset --hard`, `clean`, `checkout -- .` ni commits masivos sin confirmación. Antes de cualquier operación destructiva, comprobar el objetivo.
4. No modificar la versión (`Codigo/VERSION`, `Directory.Build.props`) ni el instalador sin orden expresa.
5. Cambios mínimos y localizados; no mezclar refactors con funciones. Los archivos de texto del proyecto usan CRLF en Windows: no reescribir finales de línea.
6. Comunicación con el propietario en español, breve y factual. Informar fielmente de lo no verificado.

## Relevo entre agentes
- Al terminar una sesión, el agente actualiza la sección "Registro de relevo" de `docs/RELEVO-DESARROLLO.md` (qué hizo, qué dejó sin commitear, qué falta).
- No trabajar a la vez con dos agentes sobre los mismos archivos. Quien empiece comprueba `git status` y el último registro.
- Antes de pasar el turno: working tree explicado (commit propio o listado de pendientes).

## Verificación
- Pruebas: `dotnet test Codigo/SynCore.sln` (solo cuando el propietario lo autorice).
- Integridad de R3: comparar SHA-256 con `Versiones/v2.2.9-r3-final/SHA256SUMS.txt`.
