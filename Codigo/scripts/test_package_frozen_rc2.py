import json
from pathlib import Path
import tempfile
import unittest
from unittest import mock

import package_frozen_rc2 as frozen


class FrozenInstallerTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        self.source = Path(self.temp.name) / 'rc2'
        self.source.mkdir()
        (self.source / 'SynCore.exe').write_bytes(b'approved executable')
        self.entries = [{'Path': 'SynCore.exe', 'Bytes': 19,
                         'SHA256': frozen.installer.sha256(self.source / 'SynCore.exe')}]
        self.write_manifest()

    def write_manifest(self):
        (self.source / 'SHA256.json').write_text(json.dumps(self.entries), encoding='utf-8')
        self.hash = frozen.installer.sha256(self.source / 'SHA256.json')

    def verify(self):
        return frozen.verify_frozen(self.source, self.hash)

    def test_approved_bytes_are_accepted(self):
        self.assertEqual(self.entries, self.verify())

    def test_wrong_approval_is_rejected(self):
        with self.assertRaisesRegex(ValueError, 'manifest differs'):
            frozen.verify_frozen(self.source, '0' * 64)

    def test_modified_bytes_are_rejected(self):
        (self.source / 'SynCore.exe').write_bytes(b'changed executable!')
        with self.assertRaisesRegex(ValueError, 'file mismatch'):
            self.verify()

    def test_added_file_is_rejected(self):
        (self.source / 'unexpected.dll').write_bytes(b'not approved')
        with self.assertRaisesRegex(ValueError, 'Unexpected'):
            self.verify()

    def test_missing_file_is_rejected(self):
        (self.source / 'SynCore.exe').unlink()
        with self.assertRaises(FileNotFoundError):
            self.verify()

    def test_path_escape_is_rejected(self):
        self.entries[0]['Path'] = '../outside.exe'
        self.write_manifest()
        with self.assertRaisesRegex(ValueError, 'Invalid'):
            self.verify()

    def test_windows_duplicate_is_rejected(self):
        self.entries.append({**self.entries[0], 'Path': 'syncore.exe'})
        self.write_manifest()
        with self.assertRaisesRegex(ValueError, 'duplicate'):
            self.verify()

    def test_output_cannot_overwrite_rc2(self):
        with self.assertRaisesRegex(ValueError, 'new and independent'):
            frozen.package(Path(self.temp.name), self.source, self.source)

    def test_no_compile_when_manifest_is_not_approved(self):
        with mock.patch.object(frozen.installer, 'find_iscc', return_value=Path('ISCC.exe')):
            with mock.patch.object(frozen.subprocess, 'run') as run:
                with self.assertRaisesRegex(ValueError, 'manifest differs'):
                    frozen.package(Path(self.temp.name), self.source, Path(self.temp.name) / 'output')
                run.assert_not_called()

    def test_explicit_version_rejects_invalid_setup_version_before_compiling(self):
        with mock.patch.object(frozen.subprocess, 'run') as run:
            with self.assertRaisesRegex(ValueError, 'stable semantic version'):
                frozen.package(Path(self.temp.name), self.source,
                               Path(self.temp.name) / 'invalid', self.hash, '2.1.1-rc1')
            run.assert_not_called()

    def test_211_uses_frozen_payload_and_explicit_setup_version(self):
        output = Path(self.temp.name) / 'candidate211'
        metadata = {'SourceProvenance': {'head': 'a' * 40, 'publishedVersion': 'test-only'}}
        def compile_setup(command, **kwargs):
            self.assertIn('/DAppVersion=2.1.1', command)
            (output / 'SynCore-Setup-v2.1.1.exe').write_bytes(b'isolated setup fixture')
        with mock.patch.object(frozen.installer, 'find_iscc', return_value=Path('ISCC.exe')), \
             mock.patch.object(frozen, 'stage_payload', return_value=metadata) as stage, \
             mock.patch.object(frozen.installer.portable, 'inventory', return_value=[]), \
             mock.patch.object(frozen.subprocess, 'run', side_effect=compile_setup):
            frozen.package(Path(self.temp.name), self.source, output, self.hash, '2.1.1')
            self.assertEqual('2.1.1', stage.call_args.args[-1])
            receipt = json.loads((output / 'INTEGRIDAD.json').read_bytes())
            self.assertFalse(receipt['Rebuilt'])
            self.assertFalse(receipt['Published'])


if __name__ == '__main__':
    unittest.main()
