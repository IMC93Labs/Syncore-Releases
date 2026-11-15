# Guía de desarrollo

Requisitos: Windows 10/11 x64 y SDK .NET 8. Desde `Codigo`:

```powershell
dotnet restore
dotnet build -c Release
dotnet test
```

Los scripts resuelven rutas desde `$PSScriptRoot`; si la política bloquea `.ps1`, usar `powershell -NoProfile -ExecutionPolicy Bypass -File scripts/<script>.ps1`.

Para añadir funcionalidad: definir contrato/modelo en Core, implementación en Infrastructure/LegacyImport, registrar en `App.xaml.cs`, exponer mediante ViewModel y cubrir con test temporal. Toda función peligrosa devuelve un estado explícito; no elevar, escanear ni escribir fuera de las raíces autorizadas. Las migraciones se agregan con número monotónico y transacción. Nunca editar `Assets/Branding` o `Legacy`.

Logs normales: `%LOCALAPPDATA%\GameSyncHub\Logs`; Demo bajo `Demo`. No registrar secretos, correos, nombres de usuario ni contenido de saves.
