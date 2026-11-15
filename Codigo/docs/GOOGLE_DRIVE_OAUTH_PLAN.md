# Plan de Google Drive OAuth

No implementado en 0.1.1.

Se usará OAuth 2.0 para aplicación de escritorio con PKCE y login en el navegador del sistema. El retorno será una URI loopback `http://127.0.0.1:<puerto>/` efímera; no WebView ni secreto de cliente tratable como confidencial. Scopes mínimos: preferentemente `drive.file`, ampliando solo tras revisión funcional y de Google.

Access/refresh tokens se almacenarán con DPAPI o Windows Credential Manager por usuario, nunca en SQLite, logs o audit trail. Renovación silenciosa solo cuando sea necesaria; revocación borra el material local y llama al endpoint oficial si hay red. Cambio de cuenta separa el namespace remoto y requiere confirmación para vincular datos.

Offline mantiene caché y cola local sin bloquear el juego; sincroniza al recuperar red con idempotencia, backoff y ramas de conflicto. La distribución a terceros exige proyecto Google Cloud propio, pantalla de consentimiento, política de privacidad, dominios verificados y posiblemente verificación/revisión según scopes y número de usuarios.

Alternativa siempre disponible: Google Drive para escritorio como carpeta local. No se asumirá que copiar equivale a upload confirmado; se mostrará estado local/pendiente.
