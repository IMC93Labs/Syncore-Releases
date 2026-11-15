import json
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).parent))
import publish_installer as publisher


class InternalInstallerManifestTests(unittest.TestCase):
    def test_inventory_matches_productive_hidhide_parser_contract(self):
        with tempfile.TemporaryDirectory() as directory:
            payload = Path(directory)
            executable = payload / "SynCore.exe"
            executable.write_bytes(b"syncore")
            manifest = {"Files": publisher.portable.inventory(payload)}
            (payload / "package.json").write_bytes(publisher.canonical(manifest))
            parsed = json.loads((payload / "package.json").read_bytes())
            self.assertTrue(parsed["Files"])
            self.assertTrue(all(set(item) >= {"Path", "Sha256"} for item in parsed["Files"]))
            for item in parsed["Files"]:
                path = payload / item["Path"]
                self.assertTrue(path.is_file())
                self.assertEqual(publisher.sha256(path), item["Sha256"])
            entry = [item for item in parsed["Files"] if item["Path"] == "SynCore.exe"]
            self.assertEqual(1, len(entry))
            self.assertEqual(publisher.sha256(executable), entry[0]["Sha256"])

    def test_shortcuts_install_and_use_explicit_syncore_icon(self):
        text = (Path(__file__).resolve().parents[2] / "Codigo/installer/SynCore.iss").read_text(encoding="utf-8")
        icon = r"{app}\Assets\Branding\SynCore\syncore-app.ico"
        self.assertIn('DestName: "syncore-app.ico"', text)
        self.assertEqual(2, text.count('IconFilename: "' + icon + '"'))
        self.assertNotIn('IconFilename: "{app}\\Assets\\Generated\\GameSyncHub.ico"', text)


if __name__ == "__main__":
    unittest.main(verbosity=2)
