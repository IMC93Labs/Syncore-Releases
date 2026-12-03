#ifndef PayloadDir
  #error PayloadDir is required
#endif
#ifndef OutputDir
  #error OutputDir is required
#endif
#ifndef AppVersion
  #error AppVersion is required
#endif
#ifndef SourceCommit
  #error SourceCommit is required
#endif
#ifndef VisibleAppName
  #define VisibleAppName "SYNCORE " + AppVersion
#endif
#ifndef SetupBaseName
  #define SetupBaseName "SynCore-Setup-v" + AppVersion
#endif

#define GshAppId "{{8B37C3E4-0A92-4D3A-AE8D-8DA8DC0BB127}"

[Setup]
AppId={#GshAppId}
AppName=SYNCORE
AppPublisher=IMC93Labs
AppVersion={#AppVersion}
AppVerName={#VisibleAppName}
DefaultDirName={autopf}\SYNCORE
DefaultGroupName=SYNCORE
OutputDir={#OutputDir}
OutputBaseFilename={#SetupBaseName}
SetupIconFile=..\Assets\Branding\SynCore\syncore-app.ico
WizardImageFile=..\Assets\Branding\SynCore\syncore-installer-wizard.png
WizardSmallImageFile=..\Assets\Branding\SynCore\syncore-installer-wizard-small.png
UninstallDisplayIcon={app}\SynCore.exe
UninstallDisplayName=SYNCORE
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
RedirectionGuard=yes
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
WizardSizePercent=135,120
LanguageDetectionMethod=uilanguage
UsePreviousLanguage=no
DisableProgramGroupPage=yes
DisableDirPage=yes
VersionInfoVersion={#AppVersion}.0
VersionInfoProductName=SYNCORE
VersionInfoCompany=IMC93Labs
VersionInfoDescription=SYNCORE Setup
VersionInfoProductVersion={#AppVersion}.0
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"; LicenseFile: "..\assets\Licenses\InstallerTerms-en.txt"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"; LicenseFile: "..\assets\Licenses\InstallerTerms-es.txt"

[Messages]
en.FinishedLabel=SYNCORE has been installed successfully.%n%nClick Finish to close this installer. Then open SYNCORE from its shortcut in the Windows Start menu.
es.FinishedLabel=SYNCORE se ha instalado correctamente.%n%nPulsa Finalizar para cerrar este instalador. Después, abre SYNCORE desde su acceso directo en el menú Inicio de Windows.
en.FinishedLabelNoIcons=SYNCORE has been installed successfully.%n%nClick Finish to close this installer. Then open SYNCORE from the installation folder.
es.FinishedLabelNoIcons=SYNCORE se ha instalado correctamente.%n%nPulsa Finalizar para cerrar este instalador. Después, abre SYNCORE desde la carpeta de instalación.

[CustomMessages]
en.DesktopIcon=Create a desktop shortcut
es.DesktopIcon=Crear un acceso directo en el escritorio
en.ControllerFeatures=Controller features (recommended)
es.ControllerFeatures=Funciones de mando (recomendado)
en.ControllerDescription=Prepares virtual controller support and the official HidHide driver when needed.
es.ControllerDescription=Prepara el mando virtual y el controlador oficial HidHide cuando sea necesario.
en.ControllerGroup=Optional features:
es.ControllerGroup=Funciones opcionales:
en.HidHideFailed=The official HidHide installer could not be started.
es.HidHideFailed=No se pudo iniciar el instalador oficial de HidHide.
en.GameInputFailed=Microsoft GameInput could not be installed (code %1). The Xbox button will not work until it is installed. See the installer log: %2
es.GameInputFailed=No se pudo instalar Microsoft GameInput (código %1). El botón Xbox no funcionará hasta instalarlo. Consulta el registro del instalador: %2
en.HidHideExit=HidHide could not be installed (exit code %1). See the installer log: %2
es.HidHideExit=HidHide no se instaló correctamente (código %1). Consulta el registro del instalador: %2
en.HidHideUnverified=HidHide reported success, but its installation could not be verified. See the installer log: %1
es.HidHideUnverified=HidHide indicó éxito, pero no se pudo verificar su instalación. Consulta el registro del instalador: %1
en.BrokerFailed=The controller broker could not be prepared. Check setup-controller-device-broker.log.
es.BrokerFailed=No se pudo preparar el broker del mando. Consulta setup-controller-device-broker.log.
en.HidHideReboot=HidHide requires a Windows restart. Run this installer again after restarting to finish controller setup.
es.HidHideReboot=HidHide requiere reiniciar Windows. Después del reinicio, ejecuta de nuevo este instalador para terminar la preparación del mando.
en.HidHideMissing=The main installation succeeded, but HidHide is not yet available. Restart Windows and run this installer again.
es.HidHideMissing=La instalación principal terminó, pero HidHide todavía no está disponible. Reinicia Windows y ejecuta de nuevo este instalador.
en.UninstallBlocked=Uninstall cannot continue while the controller broker has an active session or pending recovery.
es.UninstallBlocked=No se puede desinstalar mientras el broker tenga una sesión o recuperación pendiente.
en.DeleteDataQuestion=Delete SYNCORE data on this PC (%1)? Normal uninstall keeps it. If you delete it, you will need to recover the protection on this PC later. Game saves outside SYNCORE and Google Drive will not be touched.
es.DeleteDataQuestion=¿Eliminar datos de SYNCORE de este PC (%1)? La desinstalación normal los conserva. Si los eliminas, después tendrás que recuperar la protección en este PC. No se tocarán partidas externas ni Google Drive.
en.DeleteDataFailed=Local data could not be removed safely. It has been preserved.
es.DeleteDataFailed=No se pudieron retirar los datos locales de forma segura. Se han conservado.
en.RunSynCore=Run SYNCORE
es.RunSynCore=Ejecutar SYNCORE
en.MissingRuntime=The package does not contain SynCore.exe. The previous runtime will be kept.
es.MissingRuntime=El paquete no contiene SynCore.exe. Se conservará el runtime anterior.
en.LegacyRelayFailed=The temporary update relay for version 1.x could not be prepared.
es.LegacyRelayFailed=No se pudo preparar el relé temporal de actualización 1.x.
en.LegacyRuntimeFailed=GameSyncHub.exe could not be removed after verifying SynCore.exe.
es.LegacyRuntimeFailed=No se pudo retirar GameSyncHub.exe después de validar SynCore.exe.

en.CpuTemperature=CPU temperature (requires the signed PawnIO hardware-access driver)
es.CpuTemperature=Temperatura CPU (requiere el controlador firmado PawnIO de acceso al hardware)
en.CpuConsent=Optional hardware monitoring: authorize once during setup; no UAC prompts per game. Some PCs or anti-cheat policies may not support it.
es.CpuConsent=Monitorización opcional: autorizar una vez al instalar, sin UAC por juego. Depende del hardware y las políticas de antitrampas.
en.CpuFailed=CPU temperature could not be prepared. Other features remain available. See setup-cpu-temperature.log.
es.CpuFailed=No se pudo preparar la temperatura CPU. Las demás funciones siguen disponibles. Consulta setup-cpu-temperature.log.
en.CpuRestart=The CPU sensor provider requires a Windows restart; SYNCORE will not restart Windows automatically.
es.CpuRestart=El proveedor de temperatura CPU requiere reiniciar Windows; SYNCORE no lo hará automáticamente.

en.EtwPermission=Own FPS/frametime: authorize ETW for this local user
en.EtwConsent=Optional: adds this user to Performance Log Users. Reversible; may require sign-out. No UAC per game.
es.EtwPermission=FPS/frametime Own: autorizar ETW para este usuario local
es.EtwConsent=Opcional: añade este usuario a Usuarios del registro de rendimiento. Reversible; puede requerir cerrar sesión. Sin UAC por juego.
en.EtwFailed=ETW permission could not be configured. SYNCORE remains available; see PresentMon/PERMISOS.md.
es.EtwFailed=No se pudo configurar ETW. SYNCORE continúa disponible; consulta PresentMon/PERMISOS.md.
en.EtwSession=ETW permission checked. A new Windows sign-in may be needed; SYNCORE will not sign you out automatically.
es.EtwSession=Permiso ETW comprobado. Puede requerir volver a iniciar sesión en Windows; SYNCORE no cerrará tu sesión.

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; Flags: unchecked
Name: "virtualcontroller"; Description: "{cm:ControllerFeatures}"; GroupDescription: "{cm:ControllerDescription}"

Name: "owntel"; Description: "{cm:EtwPermission}"; GroupDescription: "{cm:EtwConsent}"; Flags: unchecked
Name: "cputemperature"; Description: "{cm:CpuTemperature}"; GroupDescription: "{cm:CpuConsent}"; Flags: unchecked

[Files]
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\Assets\Branding\SynCore\syncore-app.ico"; DestDir: "{app}\Assets\Branding\SynCore"; DestName: "syncore-app.ico"; Flags: ignoreversion
Source: "..\scripts\remove-local-data.ps1"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\SYNCORE"; Filename: "{app}\SynCore.exe"; WorkingDir: "{app}"; IconFilename: "{app}\Assets\Branding\SynCore\syncore-app.ico"; Flags: createonlyiffileexists
Name: "{autodesktop}\SYNCORE"; Filename: "{app}\SynCore.exe"; WorkingDir: "{app}"; IconFilename: "{app}\Assets\Branding\SynCore\syncore-app.ico"; Tasks: desktopicon; Flags: createonlyiffileexists

[InstallDelete]
Type: files; Name: "{autoprograms}\Game Sync Hub.lnk"
Type: files; Name: "{autodesktop}\Game Sync Hub.lnk"

[Code]
const
  BrokerServiceName = 'GameSyncHub.ControllerDeviceBroker';

var
  LegacyRuntimeWasPresent: Boolean;
  LegacyUpdaterInvocation: Boolean;
  HidHideOptionalMissing: Boolean;
  HidHideRestartRequired: Boolean;
  CpuRestartRequired: Boolean;
  GameInputRestartRequired: Boolean;
  HidHideInstallerFailed: Boolean;
  HidHideFailureCode: Integer;
  HidHideInstallLog: String;
  RemoveLocalData: Boolean;
  LocalDataPath: String;

function HasCommandLineParameter(const Expected: String): Boolean;
var
  Index: Integer;
begin
  Result := False;
  for Index := 1 to ParamCount do
    if CompareText(ParamStr(Index), Expected) = 0 then begin
      Result := True;
      Exit;
    end;
end;

function ShouldLaunchSynCore: Boolean;
begin
  Result := not HasCommandLineParameter('/NOLAUNCH') and not HidHideRestartRequired and not CpuRestartRequired and
    not GameInputRestartRequired;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  SourcePath: String;
begin
  LegacyRuntimeWasPresent := FileExists(ExpandConstant('{app}\GameSyncHub.exe'));
  SourcePath := Lowercase(ExpandConstant('{srcexe}'));
  LegacyUpdaterInvocation := Pos('\gamesynchub\updates\', SourcePath) > 0;
  Result := '';
end;

function RunElevatedScript(const ScriptName, Arguments: String): Boolean;
var
  ResultCode: Integer;
  Command: String;
begin
  Command := '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' +
    ExpandConstant('{app}\' + ScriptName) + '" ' + Arguments;
  Log('Executing: powershell.exe ' + Command);
  Result := Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    Command, ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode) and
    (ResultCode = 0);
  Log('PowerShell exit code: ' + IntToStr(ResultCode));
end;

function BrokerIsInstalled: Boolean;
var
  ResultCode: Integer;
begin
  Result := Exec(ExpandConstant('{sys}\sc.exe'), 'query "' + BrokerServiceName + '"',
    '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
end;

function HidHideIsInstalled: Boolean;
var
  Subkeys: TArrayOfString;
  Index: Integer;
  Key: String;
  Name: String;
  Version: String;
  Location: String;
  Cli: String;
  ResultCode: Integer;
begin
  Result := False;
  if not RegGetSubkeyNames(HKLM64, 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall', Subkeys) then
    Exit;
  for Index := 0 to GetArrayLength(Subkeys) - 1 do begin
    Key := 'SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\' + Subkeys[Index];
    if RegQueryStringValue(HKLM64, Key, 'DisplayName', Name) and
      (CompareText(Name, 'HidHide') = 0) and
      RegQueryStringValue(HKLM64, Key, 'DisplayVersion', Version) and
      (Version <> '') and
      RegQueryStringValue(HKLM64, Key, 'InstallLocation', Location) then begin
      Cli := AddBackslash(Location) + 'x64\HidHideCLI.exe';
      if FileExists(Cli) and Exec(Cli, '--app-list', '', SW_HIDE,
        ewWaitUntilTerminated, ResultCode) and (ResultCode = 0) then begin
        Result := True;
        Exit;
      end;
    end;
  end;
end;

function GameInputIsInstalled: Boolean;
begin
  Result := FileExists(ExpandConstant('{commonpf64}\Microsoft GameInput\x64\GameInputRedist.dll'));
end;

{ SYNCORE reads the Xbox button through the GameInput redistributable, which Windows does not always include. }
procedure ProvisionGameInput;
var
  InstallLog: String;
  ResultCode: Integer;
begin
  if GameInputIsInstalled then Exit;
  InstallLog := ExpandConstant('{app}\InstallerLogs\GameInput-msi.log');
  ForceDirectories(ExtractFileDir(InstallLog));
  ResultCode := -1;
  if Exec(ExpandConstant('{sys}\msiexec.exe'),
    '/i "' + ExpandConstant('{app}\Dependencies\GameInputRedist.msi') + '" /qn /norestart /L*V "' + InstallLog + '"',
    ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode) then begin
    if (ResultCode = 3010) or (ResultCode = 1641) then begin
      GameInputRestartRequired := True;
      Exit;
    end;
  end;
  Log('GameInput installer exit code: ' + IntToStr(ResultCode) + '; log: ' + InstallLog);
  if (ResultCode <> 0) or not GameInputIsInstalled then
    SuppressibleMsgBox(FmtMessage(CustomMessage('GameInputFailed'), [IntToStr(ResultCode), InstallLog]), mbError, MB_OK, IDOK);
end;

procedure ProvisionInstalledComponents;
var
  UserSid: String;
  Status: AnsiString;
  StatusFile: String;
  VirtualControllerArgs: String;
  ResultCode: Integer;
begin
  HidHideInstallLog := ExpandConstant('{app}\InstallerLogs\HidHide-v1.5.230.log');
  if WizardIsTaskSelected('virtualcontroller') and not HidHideIsInstalled then begin
    ForceDirectories(ExtractFileDir(HidHideInstallLog));
    ResultCode := -1;
    { HidHide 1.5.230 is an Advanced Installer EXE, not an Inno Setup package. }
    if not Exec(ExpandConstant('{app}\Dependencies\HidHide_1.5.230_x64.exe'),
      '/exenoui /exelog "' + HidHideInstallLog + '" /qn /norestart /L*V "' +
      ExpandConstant('{app}\InstallerLogs\HidHide-v1.5.230-msi.log') + '"',
      ExpandConstant('{app}'), SW_HIDE, ewWaitUntilTerminated, ResultCode) then
      HidHideInstallerFailed := True
    else if (ResultCode = 3010) or (ResultCode = 1641) then
      HidHideRestartRequired := True
    else if (ResultCode <> 0) then
      HidHideInstallerFailed := True
    else if not HidHideIsInstalled then
      HidHideInstallerFailed := True;
    HidHideFailureCode := ResultCode;
    Log('HidHide installer exit code: ' + IntToStr(ResultCode) + '; log: ' + HidHideInstallLog);
  end;
  UserSid := GetUserNameString;
  StatusFile := ExpandConstant('{tmp}\syncore-controller-status.txt');
  DeleteFile(StatusFile);
  VirtualControllerArgs := '';
  if WizardIsTaskSelected('virtualcontroller') and not HidHideRestartRequired and
    not HidHideInstallerFailed then
    VirtualControllerArgs := ' -PrepareVirtualController';
  if not RunElevatedScript('setup-controller-device-broker.ps1',
    '-ReleaseDirectory "' + ExpandConstant('{app}') + '" -InteractiveUser "' + UserSid +
    '" -LogFile "' + ExpandConstant('{app}\setup-controller-device-broker.log') +
    '" -StatusFile "' + StatusFile + '"' + VirtualControllerArgs) then
    RaiseException(CustomMessage('BrokerFailed'));
  HidHideOptionalMissing := LoadStringFromFile(StatusFile, Status) and
    (Pos('HidHideMissing', Status) > 0);
end;

procedure ProvisionCpuTemperature;
var
  StatusFile: String;
  Status: AnsiString;
begin
  if not WizardIsTaskSelected('cputemperature') then Exit;
  StatusFile := ExpandConstant('{tmp}\syncore-cpu-status.txt');
  DeleteFile(StatusFile);
  if not RunElevatedScript('setup-cpu-temperature.ps1', '-StatusFile "' + StatusFile + '"') then begin
    MsgBox(CustomMessage('CpuFailed'), mbInformation, MB_OK);
    Exit;
  end;
  CpuRestartRequired := LoadStringFromFile(StatusFile, Status) and (Pos('RestartRequired', Status) > 0);
  if CpuRestartRequired then MsgBox(CustomMessage('CpuRestart'), mbInformation, MB_OK);
end;

procedure ProvisionOwnTelemetry;
begin
  if not WizardIsTaskSelected('owntel') then Exit;
  if RunElevatedScript('setup-own-telemetry.ps1', '-InteractiveUser "' + GetUserNameString + '"') then
    MsgBox(CustomMessage('EtwSession'), mbInformation, MB_OK)
  else
    MsgBox(CustomMessage('EtwFailed'), mbInformation, MB_OK);
end;

procedure FinalizeRuntimeBinaryMigration;
var
  CurrentExe: String;
  LegacyExe: String;
begin
  CurrentExe := ExpandConstant('{app}\SynCore.exe');
  LegacyExe := ExpandConstant('{app}\GameSyncHub.exe');
  if not FileExists(CurrentExe) then
    RaiseException(CustomMessage('MissingRuntime'));

  { The 1.1 isolated updater relaunches its frozen installed path after Setup exits. }
  { Only that route receives a temporary copy; SynCore deletes it after relaying once. }
  if LegacyRuntimeWasPresent and LegacyUpdaterInvocation then begin
    if not CopyFile(CurrentExe, LegacyExe, False) then
      RaiseException(CustomMessage('LegacyRelayFailed'));
  end else if FileExists(LegacyExe) and not DeleteFile(LegacyExe) then
    RaiseException(CustomMessage('LegacyRuntimeFailed'));

  DeleteFile(ExpandConstant('{app}\GameSyncHub.dll'));
  DeleteFile(ExpandConstant('{app}\GameSyncHub.deps.json'));
  DeleteFile(ExpandConstant('{app}\GameSyncHub.runtimeconfig.json'));
  DeleteFile(ExpandConstant('{app}\GameSyncHub.ControllerVirtualization.exe'));
  DeleteFile(ExpandConstant('{app}\GameSyncHub.ControllerVirtualization.dll'));
  DeleteFile(ExpandConstant('{app}\GameSyncHub.ControllerVirtualization.deps.json'));
  DeleteFile(ExpandConstant('{app}\GameSyncHub.ControllerVirtualization.runtimeconfig.json'));
  DeleteFile(ExpandConstant('{app}\BrokerPackage\GameSyncHub.ControllerDeviceBroker.dll'));
  DeleteFile(ExpandConstant('{app}\BrokerPackage\Client\GameSyncHub.ControllerVirtualization.dll'));
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    ProvisionGameInput;
    ProvisionInstalledComponents;
    ProvisionCpuTemperature;
    ProvisionOwnTelemetry;
    FinalizeRuntimeBinaryMigration;
    if HidHideRestartRequired then
      MsgBox(CustomMessage('HidHideReboot'), mbInformation, MB_OK);
    if HidHideInstallerFailed then
      if HidHideFailureCode = 0 then
        MsgBox(FmtMessage(CustomMessage('HidHideUnverified'), [HidHideInstallLog]), mbError, MB_OK)
      else
        MsgBox(FmtMessage(CustomMessage('HidHideExit'), [IntToStr(HidHideFailureCode), HidHideInstallLog]), mbError, MB_OK);
    if WizardIsTaskSelected('virtualcontroller') and HidHideOptionalMissing and not HidHideRestartRequired then
      MsgBox(CustomMessage('HidHideMissing'), mbInformation, MB_OK);
  end;
end;

function NeedRestart: Boolean;
begin
  Result := HidHideRestartRequired or CpuRestartRequired or GameInputRestartRequired;
end;

function InitializeUninstall(): Boolean;
begin
  Result := RunElevatedScript('remove-controller-device-broker.ps1', '');
  if not Result then
    MsgBox(CustomMessage('UninstallBlocked'), mbError, MB_OK)
  else begin
    LocalDataPath := ExpandConstant('{localappdata}\SynCore');
    RemoveLocalData := MsgBox(FmtMessage(CustomMessage('DeleteDataQuestion'), [LocalDataPath]), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
    if RemoveLocalData and not CopyFile(ExpandConstant('{app}\remove-local-data.ps1'),
      ExpandConstant('{tmp}\remove-local-data.ps1'), False) then begin
      RemoveLocalData := False;
      MsgBox(CustomMessage('DeleteDataFailed'), mbError, MB_OK);
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ExitCode: Integer;
  Command: String;
begin
  if (CurUninstallStep <> usPostUninstall) or not RemoveLocalData then Exit;
  Command := '-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' +
    ExpandConstant('{tmp}\remove-local-data.ps1') + '" -DataRoot "' + LocalDataPath +
    '" -LocalAppDataRoot "' + ExpandConstant('{localappdata}') + '"';
  if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), Command,
    '', SW_HIDE, ewWaitUntilTerminated, ExitCode) or (ExitCode <> 0) then
    MsgBox(CustomMessage('DeleteDataFailed'), mbError, MB_OK);
end;
