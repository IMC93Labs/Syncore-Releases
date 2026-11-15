# Análisis de riesgos Legacy

| Nivel | Evidencia | Riesgo | Tratamiento |
|---|---|---|---|
| Crítico | `_remove_dir_force` 628-645 + `_mklink_junction` 647-667 | Borrado recursivo del link path antes de conocer con certeza el tipo/destino | No reutilizar; motor transaccional futuro con tag de reparse, snapshot y allowlist |
| Crítico | `_link_profile` 2703-2725 y 2752-2763 | Renombrado puede fallar en silencio y luego continuar; pérdida/estado partido si mklink falla | Journal, abortar ante fallo, rollback verificado |
| Alto | `DEFAULT_REPO_PATH` 54 | Ruta personal y correo codificados | Eliminado; configuración por usuario sin secretos |
| Alto | `_copy_dir_merge` 197-219 | Sobrescribe por nombre sin hashes ni detección de conflictos | Snapshots inmutables, manifest y ramas |
| Alto | `--admin-link` 760-790 | Proceso elevado revalida poco y ejecuta rutas de argumentos | Helper firmado, protocolo autenticado y mínimo privilegio |
| Alto | guardarraíles 1750-2056 | Solo coincidencias exactas y tres nombres de contenedor | Validador central por contención/canonicalización |
| Alto | migración 878-907 | Mueve configuración sin backup/versión/rollback | Migraciones versionadas y auditadas |
| Medio | `load` 910-938 | Excepciones silenciadas aparentan cero perfiles | Errores visibles, copia corrupta y recuperación explícita |
| Medio | estado 2104-2185 | Muchos fallos se reducen a rojo; poca trazabilidad | Resultado estructurado con razones |
| Medio | shortcuts 2782-2848 | Strings PowerShell/cmd y rutas especiales | API ShellLink tipada y preview |
| Medio | backups 2578-2603 | Copia sin verificación o atomicidad | Manifest, hash, fsync y retención |
| Bajo | PyInstaller batch | Actualiza dependencias sin pin y borra outputs | Build reproducible .NET con lock/versiones |

No se observó rollback real, cadena de auditoría, bloqueo multi-instancia, control de espacio, checksum de contenido o recuperación tras corte de energía. La clasificación no afirma explotación; mide impacto potencial sobre partidas.
