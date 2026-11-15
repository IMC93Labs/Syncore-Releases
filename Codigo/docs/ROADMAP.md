# Roadmap

1. **0.1.x Base segura:** endurecer validador, reconciliación audit/SQLite y UX de importación confirmada.
2. **0.2 Biblioteca:** detección limitada por carpetas autorizadas, accesos directos y edición de juegos.
3. **0.3 Launcher:** sesiones, horas, mando y Fullscreen con controles WPF reales.
4. **0.4 Saves:** journal transaccional, snapshots verificados, junctions con rollback e inyección de fallos.
5. **0.5 Nube:** OAuth, cola offline, conflictos y catálogo comunitario opt-in.
6. **1.0 Distribución:** instalador, actualizaciones firmadas, accesibilidad y auditoría de seguridad.
7. **Closed — Controller Host Decoupling / Control Center available from Console Home:** host desacoplado y Control Center disponible desde Home sin activar virtualización por mera presencia.
8. **Future — Native ETW Frame Telemetry Source:** pospuesto después de 2.0; requiere correlación PresentMon-compatible y un contrato de permisos no elevados verificable.

## Cierre técnico 2.0

- **Cerrados:** F01–F05, F07–F09 y F11–F18.
- **Deferred — F06 Multi-user broker:** requiere un bloque arquitectónico propio y no condiciona el release 2.0.
- **Deferred — F10 Drive streaming:** requiere un bloque de producto propio y no condiciona el release 2.0.
- Se mantiene como futuro Native ETW Frame Telemetry Source; el OSD 2.0 usa el contrato RTSS ya cerrado.
