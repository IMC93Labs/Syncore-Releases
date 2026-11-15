# Diseño del audit trail

Ruta normal: `%LOCALAPPDATA%\GameSyncHub\Audit\audit-trail.jsonl`; Demo bajo su raíz independiente. Cada línea es un `AuditEntry` JSON. La primera usa `PreviousHash=GENESIS`; las siguientes referencian el hash anterior. `CurrentHash = SHA256(PreviousHash + LF + JSON canónico con CurrentHash vacío)`.

Append usa exclusión en proceso, valida la cadena existente antes de escribir, asigna secuencia monotónica, abre en append con `WriteThrough`, fuerza flush y después indexa SQLite. Si el índice falla, JSONL sigue siendo la fuente permanente y la reconciliación futura debe reparar solo el índice. Una línea parcial invalida la cadena: nunca se ignora silenciosamente.

La exportación completa conserva la cadena original; la redactada reemplaza `LocalPath` y es una vista, por lo que sus hashes ya no sirven como prueba del original. No existe borrado desde UI. El script `verify-audit-trail.ps1` verifica secuencia, enlaces y hashes.
