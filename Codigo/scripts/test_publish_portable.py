import json
from pathlib import Path
import subprocess
import tempfile
import unittest
import publish_portable as publisher


class ProvenanceRc10Tests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix="GSH-RC10-provenance-")
        self.root = Path(self.temp.name)
        self.config = {"Release": "v1.1.0-rc10", "Version": "1.1.0", "BrokerSourceCommit": "a" * 40, "ExcludedUntracked": ["Codigo/docs/RC7_FULL_APP_AUDIT.md"]}
        config = self.root / publisher.CONFIG
        config.parent.mkdir(parents=True)
        config.write_bytes(publisher.canonical(self.config))
        self.run_git("init", "--quiet")
        self.run_git("config", "user.name", "RC10 isolated test")
        self.run_git("config", "user.email", "test@example.invalid")
        self.run_git("add", ".")
        self.run_git("commit", "--quiet", "-m", "close release")
        self.head = publisher.git(self.root, "rev-parse", "HEAD")

    def tearDown(self):
        # Git objects can be readonly on Windows.
        import os
        for entry in self.root.rglob("*"):
            if entry.is_file():
                os.chmod(entry, 0o666)
        self.temp.cleanup()

    def run_git(self, *args):
        subprocess.run(["git", "-C", str(self.root), *args], check=True, capture_output=True)

    def check(self, release="v1.1.0-rc10", expected=None):
        return publisher.check_source(self.root, release, expected or self.head, self.config)

    def test_closed_source_is_accepted(self):
        self.assertEqual(self.head, self.check())

    def test_dirty_tracked_source_fails(self):
        with (self.root / publisher.CONFIG).open("a") as stream:
            stream.write(" ")
        with self.assertRaisesRegex(ValueError, "dirty"):
            self.check()

    def test_staged_source_fails(self):
        (self.root / "new.cs").write_text("changed")
        self.run_git("add", "new.cs")
        with self.assertRaisesRegex(ValueError, "dirty"):
            self.check()

    def test_untracked_build_input_fails(self):
        (self.root / "new.cs").write_text("changed")
        with self.assertRaisesRegex(ValueError, "Untracked"):
            self.check()

    def test_prior_unrelated_audit_is_explicitly_excluded(self):
        path = self.root / self.config["ExcludedUntracked"][0]
        path.parent.mkdir(parents=True)
        path.write_text("unrelated prior user document")
        self.assertEqual(self.head, self.check())

    def test_wrong_release_fails(self):
        with self.assertRaisesRegex(ValueError, "Release"):
            self.check(release="v1.1.1-rc10")

    def test_old_commit_cannot_be_labeled_rc10(self):
        with self.assertRaisesRegex(ValueError, "SourceCommit"):
            self.check(expected="b" * 40)

    def test_commit_after_release_closure_requires_new_release_configuration(self):
        (self.root / "readme").write_text("new commit")
        self.run_git("add", "readme")
        self.run_git("commit", "--quiet", "-m", "later")
        with self.assertRaisesRegex(ValueError, "configuration"):
            self.check(expected=publisher.git(self.root, "rev-parse", "HEAD"))

    def test_embedded_source_must_match_declared_source(self):
        reader = lambda path: "1.1.0+" + (self.config["BrokerSourceCommit"] if "Controller" in str(path) else self.head)
        publisher.verify_versions(self.root, "1.1.0", self.head, self.config["BrokerSourceCommit"], reader)
        with self.assertRaisesRegex(ValueError, "mismatch"):
            publisher.verify_versions(self.root, "1.1.0", "b" * 40, self.config["BrokerSourceCommit"], reader)

    def test_synthetic_2_0_0_release_uses_release_version_for_broker(self):
        reader = lambda path: "2.0.0+" + (self.config["BrokerSourceCommit"] if "Controller" in str(path) else self.head)
        publisher.verify_versions(self.root, "2.0.0", self.head, self.config["BrokerSourceCommit"], reader)

    def test_wrong_embedded_version_fails(self):
        with self.assertRaisesRegex(ValueError, "mismatch"):
            publisher.verify_versions(self.root, "1.1.0", self.head, self.config["BrokerSourceCommit"], lambda _: "1.0.0+" + self.head)

    def test_manifest_hashes_and_zip_are_reproducible_despite_mtime(self):
        import os
        folder = self.root / "payload"
        folder.mkdir()
        (folder / "app.dll").write_bytes(b"content")
        first = publisher.inventory(folder)
        publisher.deterministic_zip(folder, self.root / "one.zip")
        os.utime(folder / "app.dll", (100000, 100000))
        publisher.deterministic_zip(folder, self.root / "two.zip")
        self.assertEqual(first, publisher.inventory(folder))
        self.assertEqual(publisher.canonical({"Files": first}), publisher.canonical({"Files": publisher.inventory(folder)}))
        self.assertEqual(publisher.sha(self.root / "one.zip"), publisher.sha(self.root / "two.zip"))

    def test_postpublish_inventory_detects_changed_binary(self):
        folder = self.root / "payload"
        folder.mkdir()
        (folder / "app.dll").write_bytes(b"content")
        (folder / "package.json").write_bytes(publisher.canonical({"Files": publisher.inventory(folder)}))
        (folder / "app.dll").write_bytes(b"different")
        with self.assertRaisesRegex(ValueError, "inventory"):
            publisher.verify_folder(folder)


if __name__ == "__main__":
    unittest.main(verbosity=2)
