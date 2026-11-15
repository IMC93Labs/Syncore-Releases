import json
import subprocess
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


class BuildVersionTests(unittest.TestCase):
    def test_version_overrides_propagate_without_changing_binding(self):
        for version in ('1.1.0', '1.1.1', '1.1.2', '1.2.0', '2.0.0', '2.1.1', '2.2.0', '2.2.1'):
            with self.subTest(version=version):
                result = subprocess.check_output([
                    'dotnet', 'msbuild', str(ROOT / 'Codigo/src/SynCore.App/SynCore.App.csproj'),
                    '-p:Version=' + version + '.0', '-p:InformationalVersion=' + version,
                    '-getProperty:FileVersion,AssemblyVersion,InformationalVersion'], text=True)
                props = json.loads(result)['Properties']
                self.assertEqual(version + '.0', props['FileVersion'])
                self.assertEqual(version, props['InformationalVersion'])
                # Preserve the binding identity shipped in the approved 2.1.0 binaries.
                self.assertEqual('2.0.0.0', props['AssemblyVersion'])


if __name__ == '__main__':
    unittest.main()
