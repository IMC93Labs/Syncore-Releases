"""Validate the actual portable payload, including a publish performed without Build."""
import argparse
import hashlib
from pathlib import Path
import unittest


def sha(path):
    return hashlib.sha256(path.read_bytes()).digest()


class ConsoleRuntimePayload(unittest.TestCase):
    def test_native_engines_and_decoder_plugins_are_present(self):
        for arch in ("win-x64", "win-x86"):
            folder = payload / "libvlc" / arch
            for name in ("libvlc.dll", "libvlccore.dll", "plugins/codec/libavcodec_plugin.dll",
                         "plugins/demux/libmp4_plugin.dll", "plugins/video_output/libdirect3d11_plugin.dll"):
                with self.subTest(arch=arch, file=name):
                    self.assertTrue((folder / name).is_file(), str(folder / name))

    def test_all_selected_vendor_files_match_restored_dependency(self):
        vendor = root / "Codigo/.nuget/packages/videolan.libvlc.windows/3.0.21/build"
        for arch, target in (("x64", "win-x64"), ("x86", "win-x86")):
            source = vendor / arch
            files = [p for p in source.rglob("*") if p.is_file() and
                     (p.relative_to(source).parts[0] in ("plugins", "lua", "hrtfs") or
                      (p.parent == source and p.name.startswith(("libvlc.", "libvlccore."))))]
            self.assertGreater(len(files), 100)
            for file in files:
                destination = payload / "libvlc" / target / file.relative_to(source)
                with self.subTest(file=str(destination)):
                    self.assertTrue(destination.is_file())
                    self.assertEqual(sha(file), sha(destination))

    def test_application_binary_is_unchanged(self):
        for name in ("SynCore.exe", "SynCore.dll", "SynCore.Core.dll", "SynCore.Infrastructure.dll"):
            with self.subTest(file=name):
                self.assertEqual(sha(reference / name), sha(payload / name))


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("payload", type=Path)
    parser.add_argument("reference", type=Path)
    args = parser.parse_args()
    root = Path(__file__).resolve().parents[2]
    payload, reference = args.payload.resolve(), args.reference.resolve()
    unittest.main(argv=[__file__], verbosity=2)
