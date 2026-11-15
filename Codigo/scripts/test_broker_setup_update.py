from pathlib import Path
import unittest


ROOT = Path(__file__).resolve().parents[2]
INSTALL = (ROOT / "Codigo/scripts/install-controller-device-broker.ps1").read_text(encoding="utf-8")
SETUP = (ROOT / "Codigo/scripts/setup-controller-device-broker.ps1").read_text(encoding="utf-8")


class BrokerSetupUpdateTests(unittest.TestCase):
    def test_first_install_creates_and_starts_service(self):
        self.assertIn("if(-not $serviceExisted)", INSTALL)
        self.assertIn("New-BrokerService $binary", INSTALL)
        self.assertIn("New-Service -Name $service -BinaryPathName $binary", INSTALL)
        self.assertIn("Start-Service -Name $service", INSTALL)

    def test_existing_service_is_not_deleted_or_recreated(self):
        self.assertNotIn("sc.exe delete", INSTALL)
        self.assertIn("if(-not $serviceExisted)", INSTALL)

    def test_update_orders_stop_copy_start(self):
        self.assertLess(INSTALL.index("Stop-BrokerService}"), INSTALL.index("Write-SetupLog 'Copy'"))
        self.assertLess(INSTALL.index("Write-SetupLog 'Copy'"), INSTALL.index("Write-SetupLog 'Start'"))

    def test_same_files_do_not_stop_service(self):
        self.assertIn("$serviceExisted-and $changed.Count-gt 0", INSTALL)

    def test_active_lease_blocks_before_mutation(self):
        self.assertLess(INSTALL.index("existe un lease activo"), INSTALL.index("Stop-BrokerService}"))
        self.assertLess(INSTALL.index("existe un lease activo"), INSTALL.index("New-Item -ItemType Directory -Path $install"))

    def test_update_stop_uses_scm_and_logs_exact_result(self):
        self.assertIn("@(& sc.exe stop $service 2>&1)", INSTALL)
        self.assertIn('"exit=$code output=', INSTALL)
        self.assertIn("Wait-BrokerStopped", INSTALL)
        self.assertIn("$code-ne 1061", INSTALL)

    def test_stop_never_kills_broker(self):
        self.assertNotIn('Stop-Process', INSTALL)

    def test_hybrid_state_creates_missing_service_without_requiring_empty_directories(self):
        self.assertNotIn("Existe una instalación previa", INSTALL)
        self.assertIn("New-Item -ItemType Directory -Path $install -Force", INSTALL)

    def test_create_waits_for_scm_absence(self):
        self.assertLess(INSTALL.index("Wait-ServiceAbsent ([TimeSpan]::FromSeconds(30))"), INSTALL.index("New-BrokerService $binary"))

    def test_intermediate_failure_restores_files_and_running_state(self):
        self.assertIn("Write-SetupLog 'Rollback'", INSTALL)
        self.assertIn("$serviceWasRunning", INSTALL)

    def test_hidhide_runs_only_after_broker_installer_succeeds(self):
        self.assertLess(SETUP.index("& $installer"), SETUP.index("& $provision"))

    def test_hybrid_state_is_recoverable(self):
        self.assertIn("ServiceExists=$serviceExisted", INSTALL)
        self.assertIn("Get-Service -Name $service -ErrorAction SilentlyContinue", INSTALL)

    def test_local_app_data_is_never_touched(self):
        self.assertNotIn("LOCALAPPDATA", INSTALL.upper())
        self.assertNotIn("LOCALAPPDATA", SETUP.upper())

    def test_create_uses_new_service_for_binary_path(self):
        self.assertIn("New-Service -Name $service -BinaryPathName $binary", INSTALL)
        self.assertNotIn("sc.exe create", INSTALL)

    def test_create_preserves_validated_image_path_as_one_argument(self):
        self.assertIn("$binary='\"'+(Join-Path $install 'runtime\\dotnet.exe')+'\"", INSTALL)
        self.assertIn("'runtime\\dotnet.exe'", INSTALL)
        self.assertIn("'SynCore.ControllerBroker.dll'", INSTALL)

    def test_display_name_with_spaces_is_a_single_variable_argument(self):
        self.assertIn("$displayName='SYNCORE Controller Device Broker'", INSTALL)
        self.assertIn("-DisplayName $displayName", INSTALL)

    def test_existing_changed_image_path_uses_cim_change(self):
        self.assertIn("Invoke-CimMethod -InputObject $instance -MethodName Change", INSTALL)
        self.assertIn("PathName=$binary", INSTALL)
        self.assertNotIn("sc.exe config", INSTALL)

    def test_change_nonzero_return_value_is_propagated(self):
        self.assertIn("if([uint32]$result.ReturnValue-ne 0)", INSTALL)

    def test_registered_image_path_must_match_exactly(self):
        self.assertIn("VerifyImagePath", INSTALL)
        self.assertIn("if($registered-ne $binary)", INSTALL)

    def test_running_is_required_before_success(self):
        self.assertIn("if($current.Status-ne 'Running'){throw", INSTALL)
        self.assertLess(INSTALL.index("Write-SetupLog 'Start'"), INSTALL.index("Write-SetupLog 'Healthy'"))

    def test_missing_service_with_existing_files_still_uses_repair_create(self):
        self.assertIn("$changed=@($entries|Where-Object", INSTALL)
        self.assertIn("if(-not $serviceExisted)", INSTALL)


if __name__ == "__main__":
    unittest.main(verbosity=2)
