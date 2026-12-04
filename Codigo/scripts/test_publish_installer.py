import json
import re
import shutil
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest import mock

sys.path.insert(0, str(Path(__file__).parent))
import publish_installer as publisher


ROOT = Path(__file__).resolve().parents[2]
ISS_TEXT = (ROOT / publisher.ISS).read_text(encoding="utf-8")
APP_MANIFEST = (ROOT / "Codigo/src/SynCore.App/app.manifest").read_text(encoding="utf-8")


class InstallerInfrastructureTests(unittest.TestCase):
    def test_manual_setup_never_spawns_the_application_from_the_installer(self):
        sections = re.split(r'(?m)^\[([^\]\r\n]+)\]\s*$', ISS_TEXT)
        by_name = dict(zip(sections[1::2], sections[2::2]))
        for section in ('Run', 'UninstallRun'):
            entries = [line.strip() for line in by_name.get(section, '').splitlines()
                       if line.strip() and not line.lstrip().startswith(';')]
            self.assertEqual([], entries, 'Setup must leave application launch to its Windows shortcut')
        code = by_name['Code']
        self.assertNotRegex(code, r"(?is)\b(?:Exec|ShellExec|ExecAsOriginalUser|ShellExecAsOriginalUser)\s*\(\s*(?:'[^']*',\s*)?ExpandConstant\('\{app\}\\SynCore\.exe'\)")
        self.assertIn('RestartApplications=no', by_name['Setup'])

    def test_manual_setup_keeps_windows_redirection_protection_enabled(self):
        self.assertRegex(ISS_TEXT, r'(?m)^RedirectionGuard=yes\s*$')
        self.assertNotIn('/NOREDIRECTIONGUARD', ISS_TEXT.upper())
        self.assertNotIn('SetProcessMitigationPolicy', ISS_TEXT)

    def test_finish_instructions_explain_the_user_launch_in_both_languages(self):
        self.assertIn('[Messages]', ISS_TEXT)
        section = ISS_TEXT.split('[Messages]', 1)[1].split('[CustomMessages]', 1)[0]
        messages = dict(line.split('=', 1) for line in section.splitlines() if '=' in line)
        self.assertIn('shortcut in the Windows Start menu', messages['en.FinishedLabel'])
        self.assertIn('acceso directo en el menú Inicio de Windows', messages['es.FinishedLabel'])
        self.assertIn('installation folder', messages['en.FinishedLabelNoIcons'])
        self.assertIn('carpeta de instalación', messages['es.FinishedLabelNoIcons'])

    def test_cpu_provider_is_install_time_opt_in_and_pinned(self):
        self.assertIn('Name: "cputemperature"', ISS_TEXT)
        self.assertIn('GroupDescription: "{cm:CpuConsent}"; Flags: unchecked', ISS_TEXT)
        self.assertIn("WizardIsTaskSelected('cputemperature')", ISS_TEXT)
        self.assertIn('ProvisionCpuTemperature;', ISS_TEXT)
        source = (ROOT / 'Codigo/scripts/setup-cpu-temperature.ps1').read_text(encoding='utf-8-sig')
        self.assertIn('-install', source)
        self.assertIn('-silent', source)
        self.assertIn('1F519A22E47187F70A1379A48CA604981C4FCF694F4E65B734AAA74A9FBA3032', source)
        self.assertIn('Get-AuthenticodeSignature', source)
        self.assertIn('3010', source)
        self.assertNotIn('Set-Acl', source)
        self.assertNotIn('Restart-Computer', source)
        self.assertIn('if($VerifyOnly)', source)

    def test_own_permission_is_explicit_reversible_install_time_configuration(self):
        self.assertIn('Name: "owntel"', ISS_TEXT)
        self.assertIn('GroupDescription: "{cm:EtwConsent}"; Flags: unchecked', ISS_TEXT)
        self.assertIn("WizardIsTaskSelected('owntel')", ISS_TEXT)
        self.assertIn('ProvisionOwnTelemetry;', ISS_TEXT)
        wrapper = (ROOT / 'Codigo/scripts/setup-own-telemetry.ps1').read_text(encoding='utf-8')
        self.assertIn('Configure-Permissions.ps1', wrapper)
        self.assertIn('-Mode Enable -UserSid $sid -Confirm:$false', wrapper)
        self.assertNotIn('Set-Acl', wrapper)
        source = (ROOT / 'Codigo/tools/PresentMon/Configure-Permissions.ps1').read_text(encoding='utf-8-sig')
        self.assertIn('S-1-5-32-559', source)
        self.assertIn("if($present)", source)
        self.assertIn('WasMember=$false', source)
        self.assertIn('Remove-LocalGroupMember', source)
        self.assertIn("'Undo'", source)

    def test_stable_app_id_and_program_files_path(self):
        self.assertIn('AppId={#GshAppId}', ISS_TEXT)
        self.assertIn(publisher.APP_ID, ISS_TEXT)
        self.assertIn(r'DefaultDirName={autopf}\SYNCORE', ISS_TEXT)
        self.assertIn('DisableDirPage=yes', ISS_TEXT)

    def test_application_runs_without_elevation(self):
        self.assertIn('requestedExecutionLevel level="asInvoker"', APP_MANIFEST)
        self.assertNotIn('requireAdministrator', APP_MANIFEST)

    def test_installed_directory_is_used_by_all_installed_components(self):
        self.assertIn('DisableDirPage=yes', ISS_TEXT)
        self.assertEqual(2, ISS_TEXT.count('Filename: "{app}\\SynCore.exe"'))
        self.assertIn('UninstallDisplayIcon={app}\\SynCore.exe', ISS_TEXT)
        self.assertIn("ExpandConstant('{app}')", ISS_TEXT)
        self.assertIn("ExpandConstant('{app}\\SynCore.exe')", ISS_TEXT)
        updater = (ROOT / 'Codigo/src/SynCore.App/Services/PublicReleaseUpdater.cs').read_text(encoding='utf-8')
        self.assertIn('Environment.ProcessPath', updater)
        self.assertNotIn(r'C:\Program Files\SYNCORE', updater)
        self.assertNotIn(r'C:\Program Files\Game Sync Hub', updater)

    def test_uninstall_preserves_data_unless_explicitly_selected(self):
        self.assertIn("RemoveLocalData := MsgBox", ISS_TEXT)
        self.assertIn("CurUninstallStep <> usPostUninstall", ISS_TEXT)
        self.assertIn("remove-local-data.ps1", ISS_TEXT)
        self.assertNotIn('[UninstallDelete]', ISS_TEXT)

    def test_hidhide_receives_exact_installed_executable_directory(self):
        setup = (ROOT / "Codigo/scripts/setup-controller-device-broker.ps1").read_text(encoding="utf-8")
        self.assertIn("-Operation Provision -ReleaseDirectory $release", setup)
        provision = (ROOT / "Codigo/scripts/provision-syncore-hidhide.ps1").read_text(encoding="utf-8")
        self.assertIn("Join-Path $release 'SynCore.exe'", provision)
        self.assertNotIn('*SynCore.exe', provision)

    def test_repeated_setup_runs_idempotent_broker_provisioning(self):
        self.assertIn("setup-controller-device-broker.ps1", ISS_TEXT)
        self.assertNotIn("if BrokerIsInstalled then\n  begin", ISS_TEXT)
        self.assertIn("setup-controller-device-broker.log", ISS_TEXT)

    def test_optional_controller_dependencies_do_not_block_core_setup(self):
        setup = (ROOT / "Codigo/scripts/setup-controller-device-broker.ps1").read_text(encoding="utf-8")
        self.assertIn('Name: "virtualcontroller"', ISS_TEXT)
        self.assertNotIn('Name: "virtualcontroller"; Description: "{cm:ControllerFeatures}"; GroupDescription: "{cm:ControllerDescription}"; Flags: unchecked', ISS_TEXT)
        self.assertIn('WizardSizePercent=135,120', ISS_TEXT)
        self.assertIn('LanguageDetectionMethod=uilanguage', ISS_TEXT)
        self.assertIn('compiler:Languages\\Spanish.isl', ISS_TEXT)
        self.assertIn('HidHideRestartRequired', ISS_TEXT)
        self.assertIn('Dependencies\\HidHide_1.5.230_x64.exe', ISS_TEXT)
        self.assertIn("Set-Content -LiteralPath $StatusFile -Value 'HidHideMissing'", setup)
        self.assertIn('[switch]$PrepareVirtualController', setup)
        self.assertIn('& $runtime $broker --install-driver', setup)
        self.assertIn('HIDMaestro-LICENSE.txt', (ROOT / "Codigo/scripts/publish_installer.py").read_text(encoding="utf-8"))

    def test_hidhide_uses_official_bootstrapper_contract_and_preserves_diagnostics(self):
        self.assertIn('/exenoui /exelog', ISS_TEXT)
        self.assertIn('/qn /norestart /L*V', ISS_TEXT)
        self.assertNotIn('/VERYSILENT /SUPPRESSMSGBOXES', ISS_TEXT)
        self.assertIn('HidHide-v1.5.230-msi.log', ISS_TEXT)
        self.assertIn("RegGetSubkeyNames(HKLM64, 'SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall'", ISS_TEXT)
        self.assertIn("RegQueryStringValue(HKLM64, Key, 'DisplayName'", ISS_TEXT)
        self.assertIn("RegQueryStringValue(HKLM64, Key, 'InstallLocation'", ISS_TEXT)
        self.assertIn("Cli := AddBackslash(Location) + 'x64\\HidHideCLI.exe'", ISS_TEXT)
        self.assertIn("Exec(Cli, '--app-list'", ISS_TEXT)
        self.assertIn('ResultCode = 3010', ISS_TEXT)
        self.assertIn('ResultCode = 1641', ISS_TEXT)
        self.assertIn('HidHideInstallerFailed', ISS_TEXT)

    def test_setup_name_is_exactly_derived_from_version(self):
        self.assertEqual('SynCore-Setup-v2.0.0.exe', publisher.setup_name('2.0.0'))
        with self.assertRaises(ValueError):
            publisher.setup_name('1.1.0-rc1')

    def test_manifest_contains_version_hash_commit_and_product_version(self):
        with tempfile.TemporaryDirectory() as directory:
            setup = Path(directory) / publisher.setup_name('1.1.0')
            setup.write_bytes(b'setup')
            config = {'SchemaVersion': 1, 'Channel': 'stable', 'MinimumUpdaterVersion': '1.1.0'}
            result = publisher.update_manifest('1.1.0', setup, 'a' * 40, '1.1.0+' + 'a' * 40, config)
            self.assertEqual({'schema', 'channel', 'version', 'assetName', 'size', 'sha256',
                              'sourceCommit', 'productVersion', 'minimumUpdaterVersion'}, set(result))
            self.assertEqual('a' * 40, result['sourceCommit'])

    def test_publisher_exports_payload_inventory_with_setup_metadata(self):
        source = (ROOT / "Codigo/scripts/publish_installer.py").read_text(encoding="utf-8")
        self.assertIn('shutil.copy2(payload / "package.json", output / "package.json")', source)
        self.assertIn('build_controller_payload(root, payload, version, head', source)

    def test_installer_builds_controller_components_from_release_head(self):
        config = json.loads((ROOT / publisher.CONFIG).read_bytes())
        source = (ROOT / 'Codigo/scripts/publish_installer.py').read_text(encoding='utf-8')
        self.assertNotIn('v1.1.0-rc13', source)
        self.assertNotIn('Codigo/artifacts/releases', source)
        self.assertNotIn('BrokerSourceCommit', config)
        self.assertRegex(config['HidMaestroSdkSha256'], r'^[0-9A-F]{64}$')
        self.assertRegex(config['GameInputRedistSha256'], r'^[0-9A-F]{64}$')
        self.assertIn('Dependencies\GameInputRedist.msi', ISS_TEXT)
        self.assertIn('ProvisionGameInput;', ISS_TEXT)

        # Redistributing GameInput requires end users to accept terms that include Microsoft's.
        original = (ROOT / 'Codigo/assets/Licenses/GameInput-LICENSE.txt').read_bytes().decode('cp1252')
        for language in ('en', 'es'):
            self.assertIn(f'InstallerTerms-{language}.txt', ISS_TEXT)
            terms = (ROOT / f'Codigo/assets/Licenses/InstallerTerms-{language}.txt').read_text(encoding='utf-8-sig')
            self.assertIn(chr(10).join(original.strip().splitlines()), chr(10).join(terms.splitlines()))
        helper = (ROOT / 'Codigo/src/SynCore.ControllerVirtualization/ControllerForwarding.cs').read_text(encoding='utf-8-sig')
        loaded = helper.split('RedistPath=@"C:\\Program Files')[1].split('"')[0]
        self.assertIn("FileExists(ExpandConstant('{commonpf64}" + loaded + "'))", ISS_TEXT)
        self.assertIn('portable.verify_versions(payload, version, head, head)', source)

    def test_controller_projects_require_explicit_hidmaestro_sdk(self):
        for relative in ['Codigo/src/SynCore.ControllerVirtualization/SynCore.ControllerVirtualization.csproj',
                         'Codigo/src/SynCore.ControllerBroker/SynCore.ControllerBroker.csproj']:
            project = (ROOT / relative).read_text(encoding='utf-8')
            self.assertNotIn('ControllerVirtualizationSpike', project)
            self.assertIn('HIDMaestroSdkPath must explicitly identify', project)

    def test_controller_build_uses_head_and_inventory_hashes_fresh_output(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            payload = root / 'stage' / 'payload'; payload.mkdir(parents=True)
            sdk = root / 'HIDMaestro.Core.dll'; sdk.write_bytes(b'sdk')
            runtime = root / 'dotnet10'; runtime.mkdir()
            dotnet = runtime / 'dotnet.exe'; dotnet.write_bytes(b'host')
            (runtime / 'host/fxr/10.0.1').mkdir(parents=True); (runtime / 'host/fxr/10.0.1/h').write_bytes(b'h')
            (runtime / 'shared/Microsoft.NETCore.App/10.0.1').mkdir(parents=True)
            (runtime / 'shared/Microsoft.NETCore.App/10.0.1/s').write_bytes(b's')
            config = {'ControllerDotnetSdk': '10.0.400', 'HidMaestroSdkSha256': publisher.sha256(sdk)}
            cpu_vendor = root / 'Codigo/tools/CpuTelemetry'
            cpu_vendor.mkdir(parents=True)
            vendor_files = {'LibreHardwareMonitorLib.dll': b'cpu-library', 'CpuTelemetry.version': b'1'}
            for name, data in vendor_files.items(): (cpu_vendor / name).write_bytes(data)
            (cpu_vendor / 'VENDOR.json').write_text(json.dumps({'Files': {name: publisher.sha256(cpu_vendor / name) for name in vendor_files}}))
            commit = 'b' * 40
            def fake_run(command, **_):
                output = Path(command[command.index('-o') + 1]); output.mkdir(parents=True, exist_ok=True)
                names = publisher.portable.HELPER if output.name == 'helper' else [
                    'SynCore.ControllerBroker.dll', 'SynCore.ControllerBroker.deps.json',
                    'SynCore.ControllerBroker.runtimeconfig.json', 'HIDMaestro.Core.dll']
                for name in names: (output / name).write_bytes((name + commit).encode())
                if output.name == 'helper':
                    (output / 'NAudio.Wasapi.dll').write_bytes(b'audio')
                    (output / 'SynCore.ControllerVirtualization.deps.json').write_text(json.dumps({'commit': commit, 'targets': {'net': {
                        'helper': {'runtime': {'SynCore.ControllerVirtualization.dll': {}}},
                        'NAudio.Wasapi/2.2.1': {'runtime': {'lib/netstandard2.0/NAudio.Wasapi.dll': {}}}}}}))
                if output.name == 'broker': (output / 'LibreHardwareMonitorLib.dll').write_bytes(b'cpu-library')
            with mock.patch.object(publisher.subprocess, 'check_output', return_value='10.0.400\n'), \
                 mock.patch.object(publisher.subprocess, 'run', side_effect=fake_run):
                package = publisher.build_controller_payload(root, payload, '1.1.0', commit, dotnet, sdk, config)
            manifest = json.loads((package / 'BROKER-PACKAGE.json').read_bytes())
            helper = payload / 'SynCore.ControllerVirtualization.dll'
            packaged = package / 'Client/SynCore.ControllerVirtualization.dll'
            self.assertEqual(helper.read_bytes(), packaged.read_bytes())
            self.assertEqual(publisher.sha256(package / 'Client/NAudio.Wasapi.dll'), manifest['Files']['Client/NAudio.Wasapi.dll'])
            (root / 'incomplete').mkdir()
            shutil.copy2(root / 'stage/controller-build/helper/SynCore.ControllerVirtualization.deps.json', root / 'incomplete')
            with self.assertRaisesRegex(ValueError, 'dependency missing'):
                publisher.copy_helper_dependencies(root / 'incomplete', root / 'incomplete')
            self.assertEqual(publisher.sha256(packaged), manifest['Files']['Client/SynCore.ControllerVirtualization.dll'])
            self.assertTrue(all(commit.encode() in (payload / name).read_bytes() for name in publisher.portable.HELPER))

    def test_stale_staging_is_replaced_by_fresh_output(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory); staging = root / 'payload'; staging.mkdir()
            (staging / 'SynCore.dll').write_bytes(b'old')
            fresh = root / 'fresh'; fresh.mkdir(); (fresh / 'SynCore.dll').write_bytes(b'new')
            publisher.prepare_fresh_directory(staging)
            publisher.copy_tree_contents(fresh, staging)
            self.assertEqual(b'new', (staging / 'SynCore.dll').read_bytes())

    def test_missing_fresh_output_fails_instead_of_reusing_old(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory); old = root / 'old'; old.mkdir(); (old / 'SynCore.dll').write_bytes(b'old')
            with self.assertRaisesRegex(ValueError, 'missing'):
                publisher.copy_tree_contents(root / 'missing', root / 'payload')

    def test_nested_broker_package_is_rejected(self):
        with tempfile.TemporaryDirectory() as directory:
            payload = Path(directory); nested = payload / 'BrokerPackage/BrokerPackage'
            nested.mkdir(parents=True); (nested / 'stale.dll').write_bytes(b'x')
            with self.assertRaisesRegex(ValueError, 'Nested BrokerPackage'):
                publisher.validate_payload_shape(payload, 0)

    def test_copy_rejects_overlapping_or_nonempty_trees(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory); source = root / 'source'; source.mkdir(); (source / 'a').write_bytes(b'a')
            with self.assertRaisesRegex(ValueError, 'overlapping'):
                publisher.copy_tree_contents(source, source / 'nested')
            destination = root / 'destination'; destination.mkdir(); (destination / 'old').write_bytes(b'old')
            with self.assertRaisesRegex(ValueError, 'non-empty'):
                publisher.copy_tree_contents(source, destination)

    def test_dirty_source_is_rejected(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            subprocess.run(['git', '-C', str(root), 'init', '--quiet'], check=True)
            subprocess.run(['git', '-C', str(root), 'config', 'user.email', 'test@example.invalid'], check=True)
            subprocess.run(['git', '-C', str(root), 'config', 'user.name', 'Installer test'], check=True)
            (root / 'tracked').write_text('clean')
            subprocess.run(['git', '-C', str(root), 'add', '.'], check=True)
            subprocess.run(['git', '-C', str(root), 'commit', '--quiet', '-m', 'baseline'], check=True)
            head = publisher.git(root, 'rev-parse', 'HEAD')
            (root / 'tracked').write_text('dirty')
            with self.assertRaisesRegex(ValueError, 'dirty'):
                publisher.validate_source(root, head)

    def test_uninstall_uses_controlled_broker_removal_and_preserves_data(self):
        self.assertIn("remove-controller-device-broker.ps1", ISS_TEXT)
        self.assertIn('InitializeUninstall', ISS_TEXT)
        self.assertNotIn('del /s', ISS_TEXT.lower())

    def test_local_data_removal_is_confined_to_a_synthetic_profile(self):
        script = ROOT / 'Codigo/scripts/remove-local-data.ps1'
        with tempfile.TemporaryDirectory() as directory:
            profile = Path(directory)
            target = profile / 'SynCore'; target.mkdir()
            (target / 'Data').mkdir(); (target / 'Data' / 'identity.txt').write_text('test')
            (profile / 'OtherGame').mkdir(); (profile / 'OtherGame' / 'save.txt').write_text('keep')
            subprocess.run(['powershell.exe', '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', str(script),
                            '-DataRoot', str(target), '-LocalAppDataRoot', str(profile)], check=True)
            self.assertFalse(target.exists())
            self.assertEqual('keep', (profile / 'OtherGame' / 'save.txt').read_text())
            result = subprocess.run(['powershell.exe', '-NoProfile', '-NonInteractive', '-ExecutionPolicy', 'Bypass', '-File', str(script),
                                     '-DataRoot', str(profile / 'OtherGame'), '-LocalAppDataRoot', str(profile)],
                                    capture_output=True)
            self.assertNotEqual(0, result.returncode)
            self.assertTrue((profile / 'OtherGame' / 'save.txt').exists())


if __name__ == '__main__':
    unittest.main(verbosity=2)
