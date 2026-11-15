# Intento de sonda Deferred T2 Drive — 2026-09-15

La sonda experimental no pudo iniciar porque Google rechazó el refresh token con `Credenciales OAuth inválidas o acceso revocado` antes de la primera llamada de fingerprint. No llegó a crear ningún recurso de prueba, por lo que no hay residuos ni es necesaria recuperación del journal.

No existen valores Deferred T2/T3, auditoría ni round-trips que puedan compararse de forma válida. Los únicos valores baseline siguen siendo los ya documentados: T2 estable 19,51–20,97 s y 49–55 round-trips.

El arnés experimental ya está preparado para medir: parent inmediato antes de CAS, GC bloqueado hasta auditoría, auditoría completa posterior, watermark fuera de T2 y comprobación desde un segundo perfil de que Current N+1 se descarga y valida antes de auditoría. Todo permanece bajo `Codigo/tests`; no se modificó runtime.

Para continuar hace falta volver a autorizar/reconectar Google Drive y repetir la sonda aislada con aprobación explícita. No se debe inferir rendimiento del flujo Deferred a partir del modelo local.
