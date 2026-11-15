# Retention/GC productivo — checkpoint

- Estado G1/G2: PASS en Google Drive real con recursos sintéticos, según `G1=PASS`, `G2=PASS`, `G=PASS`, `FINAL_SCAN_COUNT=0` y `LAUNCHER_EXIT_CODE=0` del resultado local de la sonda ejecutada fuera de Codex.
- Política vigente: todos los commits y packages referenciados, Current y Previous permanecen protegidos. Solo un package huérfano verificable pasa de Data a Recovery tras 30 días y puede eliminarse tras otros 30 días.
- GC automático: agente propietario, en tarea independiente; primer ciclo tras 10 minutos, siguientes cada 24 horas. No hay llamadas añadidas a T2/T3. Juegos activos, cambios locales y operaciones pendientes quedan excluidos.
- Antes de DELETE se exigen auditoría completa, watermark vigente, elegibilidad remota, retiro por CAS y coincidencia de FileId/parent/metadata/ETag. El journal durable permite reconciliar reinicio y respuesta perdida. Solo una ejecución local por juego puede entrar simultáneamente; el CAS remoto protege la concurrencia entre equipos.
- No se incluyen resultados, TRX, logs ni JSON generado en el commit.
