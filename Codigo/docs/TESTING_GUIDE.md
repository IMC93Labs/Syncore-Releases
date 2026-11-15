# Guía de pruebas

Ejecutar `scripts/test.ps1` después de `scripts/build.ps1` o `dotnet test -c Release`. Los 32 casos actuales cubren: esquema/migración, repositorios, separación Demo, rutas críticas/sospechosas/portables, formatos Legacy, selección explícita, rechazo peligroso, no escritura Legacy, audit append/hash/tamper/redacción, first run, Dry Run, hashes de branding e ICO.

Cada test crea una subcarpeta única bajo `%TEMP%\GameSyncHub*Tests` y la elimina al terminar. No usar rutas reales de saves, junctions, datos personales o red. No desactivar casos ni relajar aserciones para obtener verde. Para el futuro motor de saves se requieren tests de inyección de fallo en cada transición y junctions solo dentro de temporales aislados.
