# SYNCORE 2.0.0 — clean Windows VM validation

Use a disposable Windows 10/11 x64 VM with a local NTFS disk, a standard user account that can approve UAC, and a snapshot before installation. Do not install Visual Studio, .NET SDK, Inno Setup, Game Sync Hub, HidHide, or SYNCORE beforehand. Keep the VM disconnected from real game saves and real Google accounts.

1. Transfer only `SynCore-Setup-v2.0.0.exe`, `SynCore-Setup-v2.0.0.exe.sha256`, `update.json`, `package.json`, and a separate synthetic game/save fixture. Verify the Setup SHA-256 against the supplied release hash. Check that the installer identifies SYNCORE 2.0.0 and installs under `Program Files\SYNCORE`.
2. Leave **Controller features (recommended)** selected. Complete installation as administrator. The bundled official HidHide installer runs only when needed; restart if Windows requests it, then rerun Setup to complete controller preparation.
3. Start `SynCore.exe` from the Start menu without any SDK or development directory. Check first run, Library, version 2.0.0, `%LOCALAPPDATA%\SynCore`, and the controller broker service. Open the Google Drive setup and inspect the connection steps without signing into a real account. Check that console mode and ordinary gamepad navigation work with a connected physical gamepad. They must remain usable without HidHide.
4. Add the synthetic game executable and an exclusive save folder under the VM's test directory. Create test-only save files. Verify local protection, NTFS junction behavior, read-only comparison, recovery choices, and launch without using a real game. Interrupt one synthetic operation, restart SYNCORE, and verify journal recovery. Do not use any real save or Drive account.
5. Check **Updates**. Before the 2.0 release exists publicly, SYNCORE must not offer an older version or download an unverified installer. The 2.1 detection and Setup-to-Setup contract are covered by the local synthetic updater tests; a real 2.1 update requires a later release.
6. Confirm the bundled HidHide installer is signed by Nefarius Software Solutions. Check the broker service, HidHide application registration, a physical controller, virtual controller activation, launch fallback, and cleanup after exit. If driver preparation fails, capture the installer and broker logs; core features must remain intact. Normal uninstall must preserve `%LOCALAPPDATA%\SynCore`; test the explicit local-data removal only in the disposable VM. Restore the VM snapshot after testing.

Record Windows build, VM snapshot, installer SHA-256, setup exit result, installed file version/ProductVersion, `package.json` file inventory, broker and driver status, each pass/fail observation, and any required reboot. Publication remains blocked until the complete installer passes this VM procedure.

---

# Validación en VM Windows limpia

Usa una VM desechable Windows 10/11 x64 con disco NTFS local, cuenta normal que pueda aprobar UAC y snapshot previo. No instales Visual Studio, SDK de .NET, Inno Setup, Game Sync Hub, HidHide ni SYNCORE. Mantén la VM aislada de partidas y cuentas de Google reales.

1. Transfiere únicamente `SynCore-Setup-v2.0.0.exe`, `SynCore-Setup-v2.0.0.exe.sha256`, `update.json`, `package.json` y un juego con partidas **sintéticos** aparte. Comprueba el SHA-256 del Setup. Confirma SYNCORE 2.0.0 y la instalación en `Program Files\SYNCORE`.
2. Deja marcada **Funciones de mando (recomendado)**. Completa la instalación. El instalador oficial de HidHide incluido solo se ejecuta si hace falta; reinicia si Windows lo solicita y vuelve a ejecutar el instalador para completar la preparación.
3. Inicia SYNCORE desde el menú Inicio, sin usar carpetas de desarrollo. Comprueba primer arranque, Biblioteca, versión 2.0.0, `%LOCALAPPDATA%\SynCore` y servicio del broker. Revisa la configuración de Drive **sin conectar una cuenta real**. Comprueba el modo consola y la navegación normal con un mando físico; deben funcionar sin HidHide.
4. Añade el ejecutable sintético y una carpeta exclusiva de partidas bajo el directorio de pruebas de la VM. Verifica protección local, junction NTFS, comparación, decisiones de recuperación y lanzamiento. Interrumpe una operación sintética, reinicia y verifica la reanudación desde el journal.
5. Abre **Actualizaciones**. Antes de publicar 2.0, no debe ofrecer una versión anterior ni descargar un Setup no verificado. La detección de 2.1 se prueba mediante los tests sintéticos del actualizador; su prueba real requerirá publicar 2.1 posteriormente.
6. Comprueba que el instalador de HidHide incluido está firmado por Nefarius Software Solutions. Verifica broker, registro en HidHide, mando físico, activación virtual, lanzamiento normal ante fallos y limpieza al salir. Si falla la preparación, guarda los logs; Biblioteca y partidas deben seguir funcionando. La desinstalación normal debe conservar `%LOCALAPPDATA%\SynCore`; prueba la retirada explícita de datos solo en la VM desechable. Restaura el snapshot al terminar.

Anota versión de Windows, snapshot, SHA-256 del instalador, resultado del Setup, FileVersion/ProductVersion, inventario de `package.json`, estado del broker y drivers, cada comprobación y los reinicios. La publicación queda pendiente hasta superar esta validación completa.
