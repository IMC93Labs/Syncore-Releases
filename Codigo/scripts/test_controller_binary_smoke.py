import os
from pathlib import Path
import subprocess
import unittest

import publish_portable


ROOT = Path(__file__).resolve().parents[2]
DOTNET = Path(os.environ["GSH_DOTNET10"])
HIDMAESTRO = Path(os.environ["GSH_HIDMAESTRO_SDK"])
VERSION = "2.0.0"
COMMIT = "b" * 40


class ControllerProductionBinarySmokeTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        if not DOTNET.is_file() or not HIDMAESTRO.is_file():
            raise RuntimeError("PHYSICAL/PRIVILEGED TEST NOT RUN; binary smoke inputs are required")
        cls.outputs = {}
        for folder, project_name, binary_name in [
            ("SynCore.ControllerVirtualization", "SynCore.ControllerVirtualization", "SynCore.ControllerVirtualization"),
            ("SynCore.ControllerBroker", "SynCore.ControllerBroker", "SynCore.ControllerBroker")]:
            project = ROOT / "Codigo/src" / folder / (project_name + ".csproj")
            subprocess.run([str(DOTNET), "build", str(project), "-c", "Release", "--no-restore", "--nologo",
                            "-p:HIDMaestroSdkPath=" + str(HIDMAESTRO), "-p:Version=" + VERSION + ".0",
                            "-p:InformationalVersion=" + VERSION, "-p:SourceRevisionId=" + COMMIT], check=True)
            cls.outputs[binary_name] = project.parent / "bin/Release/net10.0-windows/win-x64" / (binary_name + ".exe")

    def run_binary(self, name, *args):
        env = os.environ.copy()
        env["DOTNET_ROOT"] = str(DOTNET.parent)
        return subprocess.run([str(self.outputs[name]), *args], env=env, capture_output=True, timeout=15)

    def test_helper_real_binary_loads_and_rejects_invalid_cli(self):
        binary = self.outputs["SynCore.ControllerVirtualization"]
        self.assertTrue(binary.is_file())
        self.assertEqual(1, self.run_binary("SynCore.ControllerVirtualization", "--invalid-safe-smoke").returncode)
        self.assertEqual(VERSION + "+" + COMMIT, publish_portable.product_version(binary))

    def test_broker_real_binary_loads_dependency_and_validates_contract_without_devices(self):
        binary = self.outputs["SynCore.ControllerBroker"]
        self.assertTrue(binary.is_file())
        self.assertEqual(0, self.run_binary("SynCore.ControllerBroker", "--contract-smoke").returncode)
        self.assertEqual(2, self.run_binary("SynCore.ControllerBroker", "--invalid-safe-smoke").returncode)
        self.assertEqual(VERSION + "+" + COMMIT, publish_portable.product_version(binary))


if __name__ == "__main__":
    unittest.main(verbosity=2)
