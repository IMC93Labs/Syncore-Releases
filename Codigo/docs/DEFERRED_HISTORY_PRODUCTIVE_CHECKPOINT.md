# Deferred History productivo — checkpoint

- Estado: PASS en Google Drive real (sonda sintética aislada, ejecución externa al entorno Codex).
- HEAD base: `c4a47e2e44d9590baf70001daef5f2b53064fcc0`.
- Evidencia observada: `PDH_T2_PENDING_SAFE`, `PDH_B_INDEPENDENT_RESTORE`, `PDH_HEALTHY_WATERMARK`, `PDH_HISTORICAL_CORRUPTION`, `PDH_REJECTED_WATERMARK_GC`, `PDH_OFFLINE_RETRY`, `PDH_EXACT_AUTOREPAIR_READBACK`, `PDH_RESTART_REAUDIT_IDEMPOTENT` y `PDH_CLEANUP_ZERO`, todos `PASS`; `PDH=PASS`; launcher exit 0.
- La sonda usa `GoogleDriveImmutableCloudStore` y `DeferredHistoryAuditService` productivos. El corte offline es una barrera determinista local; la restauración de B, la corrupción, el read-back, la reparación y la limpieza se comprobaron en Drive real.
- Recursos sintéticos pendientes: 0 según cleanup de la sonda. No se han incluido logs ni resultados generados en el repositorio.
- T3/ManualRecovery permanece congelado. Retención, DELETE y GC final permanecen fuera de alcance; `CanRunGc` solo expone la barrera.
