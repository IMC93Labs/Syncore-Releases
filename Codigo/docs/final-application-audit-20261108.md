# Auditoría final de aplicación — 2026-11-08

Base: candidata `test-release-20261108-auto-recovery-flow`, versión 2.2.5. Nueva candidata: [`test-release-20261108-final-application-audit`](../artifacts/test-release-20261108-final-application-audit/). La candidata base se conserva.

Alcance cerrado: 12 archivos de producción, 7 archivos nuevos `FinalAudit*Tests.cs` y un ajuste del fixture `AutoRecoveryFlowSchedulerTests.cs`. Las rutas y SHA-256 constan en [SOURCE-FILES.json](../artifacts/final-application-audit-20261108/SOURCE-FILES.json); el estado anterior y sus copias, en [BASELINE-SOURCE.json](../artifacts/final-application-audit-20261108/BASELINE-SOURCE.json) y `baseline-source/`.

## Correcciones verificadas

| Área | Archivos de producción | Resultado |
|---|---|---|
| Drive | `GoogleDriveCas.cs`, `GoogleDriveImmutableCloudStore.cs` | CAS valida MIME y ETag fuerte, admite la normalización exacta de JSON legado y vuelve a verificar la identidad al listar commits. |
| Autorreparación | `RecoverableCorruptionAutoRepair.cs`, `CloudPackageAutoRepairBackend.cs` | La sonda durable de dos minutos recupera una fuente local exacta reaparecida tras `NoGoodSource`; admite alias lógicos con `ContentCommitId`, preserva el target físico y los presupuestos de autorización. |
| Lanzamiento y agente | `GameLauncherService.cs`, `ProtectedGameLaunchCoordinator.cs`, `ResilientCloudEngine.cs`, `CloudAgentHost.cs` | La cancelación anterior al arranque cierra la preparación; después del arranque se conserva el seguimiento. PID, inicio y ruta se registran desde `Starting` y se actualizan al pasar de wrapper a proceso hijo. La detección se serializa antes de cada recuperación; un fallo transitorio o un registro fallido de una sesión activa difiere su recuperación. |
| Interfaz | `VisualCandidatePickerWindow.xaml.cs`, `MainWindowCoordinator.cs`, `MainViewModel.cs`, `MainWindow.xaml` | El selector controla respuestas tardías, errores y contadores. Un error al persistir el cierre conserva el comportamiento de bandeja; la biblioteca resuelve la carga y su error, y las acciones de Drive se ajustan al ancho disponible. |

## Evidencia y estado

| Comprobación | Resultado consolidado | Evidencia |
|---|---|---|
| Baseline con pruebas nuevas | 52 casos únicos: 21 pasan y 31 fallan antes de corregir; 49 iniciales + 1 alias + 2 controles adicionales. Siete repeticiones no se suman. | `baseline-core.trx`, `baseline-alias.trx`, `baseline-startup-edges-confirmed.trx` |
| Dirigida final | **270 PASS**: 54 casos nuevos + 216 anteriores. | [targeted-confirmed.trx](../artifacts/final-application-audit-20261108/targeted-confirmed.trx) |
| Core | **30 PASS** | [core-release.trx](../artifacts/final-application-audit-20261108/core-release.trx) |
| Legacy | **6 PASS** | [legacy-release.trx](../artifacts/final-application-audit-20261108/legacy-release.trx) |
| Regresión ampliada | **1.482 PASS** | [full-release.trx](../artifacts/final-application-audit-20261108/full-release.trx) |
| Pruebas contra el paquete candidato | **882 PASS** | [combined-release.trx](../artifacts/final-application-audit-20261108/combined-release.trx) |
| Cortes de procesos y journals concurrentes | **51 PASS**: 35 interrupciones + 16 escritores terminados. | [35 cortes](../artifacts/final-application-audit-20261108/process-crashes-release/RESULTADO.json), [16 escritores](../artifacts/final-application-audit-20261108/concurrent-journal-release/RESULTADO.json) |
| QA visual final | **6/6 PASS**: 24 vistas inspeccionadas; 960×640 y 1440×900, escalas simuladas 1, 1.25 y 1.5. | [visual-review.json](../artifacts/final-application-audit-20261108/visual-review.json), [capturas](../artifacts/final-application-audit-20261108/visual-final/) |

Las selecciones se solapan y no deben sumarse. Los controles optativos de Drive real permanecieron desactivados y no acreditan integración real. El render aplica transformaciones de escala sin cambiar el DPI del escritorio.

Los siete archivos nuevos cubren recuperación, Drive, lanzamiento, arranque del agente, flujos visuales, biblioteca y renderizado. El fixture anterior conserva todas sus aserciones y espera el estado real de recuperación antes de comprobarlo.

## Integridad del paquete

La [comparación CIL normalizada](../artifacts/final-application-audit-20261108/app-cil-normalized.json) identifica cuatro métodos de aplicación cambiados en tres tipos y dos métodos WinRT generados; añade dos auxiliares del selector, sin retirar métodos ni añadir referencias de ensamblado. De 73 entradas de recursos, 72 permanecen idénticas; solo cambia `mainwindow.baml`. El PDB de Infrastructure corresponde a su DLL: [prueba de recursos y símbolos](../artifacts/final-application-audit-20261108/ResourceProof/resource-pdb-proof.json).

La [comparación CIL de Infrastructure](../artifacts/final-application-audit-20261108/infrastructure-cil-normalized.json) limita los cambios a los ocho tipos previstos, con referencias y recursos gestionados iguales; su comparación nativa cruda incluye direcciones RVA y no acredita identidad semántica.

Se conservan 2.495 archivos de la base, incluidos Core y Legacy. Las sustituciones y sus hashes se registran en [candidate-result.json](../artifacts/final-application-audit-20261108/candidate-result.json).

## Límites y pendientes externos

No se ha instalado ni publicado la candidata, ni se ha accedido a Drive real o partidas reales. Queda pendiente validar Drive entre dos PC y las condiciones físicas de red, suspensión y apagado. Las comprobaciones locales están cerradas. Esta auditoría no acredita ausencia absoluta de errores ni sustituye la validación física pendiente.
