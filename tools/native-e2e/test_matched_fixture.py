"""Real Windows fixture-only contract tests. Explicitly designated disposable pair.

Run with -B and MUNINN_MATCHED_FIXTURE_TEST_RUN pointing to a freshly staged
qual-* run ID. TEMP must be a new root-contained scratch directory. Tests
temporarily alter only that pair; restore it and revalidate the receipt.
"""
import contextlib
import hashlib
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

import stage_matched_fixture as s

class MatchedFixtureTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.run_id = os.environ.get("MUNINN_MATCHED_FIXTURE_TEST_RUN")
        if not cls.run_id:
            raise unittest.SkipTest("Explicit disposable fixture test run required")
        if not cls.run_id.startswith("qual-"):
            raise ValueError("Tests require explicitly disposable qual-* ID")
        cls.pair = s.run_path(cls.run_id)
        cls.baseline = s.validate(cls.run_id)
        cls.receipt = cls.pair / s.RECEIPT
        cls.receipt_bytes = cls.receipt.read_bytes()
        scratch_parent = Path(os.environ["TEMP"])
        if not scratch_parent.is_relative_to(s.FIXTURES) or scratch_parent.is_relative_to(s.BASE):
            raise ValueError("Test TEMP must be an independent root-contained fixture")
        with contextlib.ExitStack() as stack:
            s.Guard(stack).directory(scratch_parent)
        cls.scratch = Path(tempfile.mkdtemp(prefix="matched-test-", dir=scratch_parent))
        cls.sample = cls.pair / "native/media/fixture-a.mp4"

    @classmethod
    def tearDownClass(cls):
        if s.validate(cls.run_id) != cls.baseline or cls.receipt.read_bytes() != cls.receipt_bytes:
            raise AssertionError("Test pair not restored")
        cls.scratch.rmdir()  # only the test's own now-empty scratch directory

    def reject(self, message):
        with self.assertRaisesRegex((ValueError, OSError), message):
            s.validate(self.run_id)

    def test_real_pair_exact_identity_and_read_only_validation(self):
        actual = s.validate(self.run_id)
        self.assertEqual(self.baseline, actual)
        self.assertEqual(self.receipt_bytes, self.receipt.read_bytes())
        identities = {tuple(x["identity"]) for x in actual["sourceFiles"].values()}
        self.assertEqual(135, len(identities))
        for variant in s.VARIANTS:
            files = actual["arms"][variant]["files"]
            self.assertEqual(s.EXPECTED, set(files))
            self.assertEqual(s.TOTAL, sum(x["bytes"] for x in files.values()))
            for rel, x in files.items():
                self.assertEqual(actual["sourceFiles"][rel]["sha256"], x["sha256"])
                self.assertNotIn(tuple(x["identity"]), identities)
                identities.add(tuple(x["identity"]))
        self.assertEqual(405, len(identities))

    def test_invalid_run_ids(self):
        for value in ("", "..", "../escape", "x/y", "x\\y", "C:foo", "x.", "x ", "CON", "con", "lpt1", "a"*49):
            with self.subTest(value=value), self.assertRaises(ValueError):
                s.run_path(value)

    def test_existing_run_refused_without_overwrite(self):
        with self.assertRaises(FileExistsError):
            s.stage(self.run_id)
        self.assertEqual(self.receipt_bytes, self.receipt.read_bytes())
        self.assertEqual(self.baseline, s.validate(self.run_id))

    def test_existing_file_create_new_refused(self):
        with contextlib.ExitStack() as stack:
            guard = s.Guard(stack)
            with self.assertRaises(OSError):
                with s.file(guard, self.sample, create=True):
                    self.fail("Existing media file opened for overwrite")
        self.assertEqual(self.baseline, s.validate(self.run_id))

    def test_extra_file_refused(self):
        extra = self.pair / "original/media/extra-fixture.mp4"
        with extra.open("xb") as f:
            f.write(b"disposable negative test")
        try:
            self.reject("Unexpected or missing entries")
        finally:
            extra.unlink()

    def test_missing_file_refused(self):
        backup = self.scratch / "missing-backup.mp4"
        self.sample.rename(backup)
        try:
            self.reject("Unexpected or missing entries")
        finally:
            backup.rename(self.sample)

    def test_timestamp_drift_refused(self):
        expected = self.baseline["arms"]["native"]["files"]["fixture-a.mp4"]
        def change(delta):
            h = s.open_handle(self.sample, s.READ | s.WRITE, 0)
            try:
                s.set_times(h, expected["creationTicks"], expected["lastWriteTicks"] + delta)
            finally:
                s.K.CloseHandle(h)
        change(10_000_000)
        try:
            self.reject("Timestamp mismatch")
        finally:
            change(0)

    def test_hardlink_refused_even_outside_media_tree(self):
        alias = self.scratch / "hardlink.mp4"
        os.link(self.sample, alias)
        try:
            self.reject("Hardlinked file refused")
        finally:
            alias.unlink()

    def test_identical_bytes_new_identity_refused(self):
        backup = self.scratch / "identity-backup.mp4"
        expected = self.baseline["arms"]["native"]["files"]["fixture-a.mp4"]
        self.sample.rename(backup)
        try:
            with contextlib.ExitStack() as stack:
                guard = s.Guard(stack)
                with s.file(guard, backup) as (_, src), s.file(guard, self.sample, create=True) as (h, dest):
                    shutil.copyfileobj(src, dest)
                    dest.flush()
                    os.fsync(dest.fileno())
                    s.set_times(h, expected["creationTicks"], expected["lastWriteTicks"])
                with s.file(guard, self.sample) as (h, src):
                    self.assertNotEqual(expected["identity"], s.stamp(h)["identity"])
                    self.assertEqual(expected["sha256"], hashlib.file_digest(src, "sha256").hexdigest().upper())
            self.reject("Fixture receipt identity or metadata drift")
        finally:
            if self.sample.exists():
                self.sample.unlink()
            backup.rename(self.sample)

    def test_expected_directory_junction_refused(self):
        temp = self.pair / "original/temp"
        backup = self.scratch / "temp-backup"
        temp.rename(backup)
        try:
            result = subprocess.run(["cmd.exe", "/d", "/c", "mklink", "/J", str(temp), str(backup)],
                                    capture_output=True, text=True, timeout=10)
            self.assertEqual(0, result.returncode, result.stdout + result.stderr)
            self.assertTrue(temp.is_junction())
            self.reject("Reparse or unexpected file type")
        finally:
            if temp.is_junction():
                temp.rmdir()  # unlink the test junction; never recurse through it
            backup.rename(temp)

    def test_expected_profile_not_empty_refused(self):
        marker = self.pair / "native/profile/negative.txt"
        with marker.open("xb") as f:
            f.write(b"not a fresh profile")
        try:
            self.reject("Unexpected or missing entries")
        finally:
            marker.unlink()

    def test_missing_receipt_refused(self):
        backup = self.scratch / "receipt-backup.json"
        self.receipt.rename(backup)
        try:
            with self.assertRaises(OSError):
                s.validate(self.run_id)
        finally:
            backup.rename(self.receipt)

    def test_tampered_manifest_refused_before_source_access(self):
        from unittest.mock import patch
        fake = self.scratch / "tampered-manifest.json"
        with fake.open("xb") as f:
            f.write(b'{"schema":1,"entries":[]}')
        try:
            with patch.object(s, "MANIFEST", fake), contextlib.ExitStack() as stack:
                with self.assertRaisesRegex(ValueError, "Reviewed manifest hash mismatch"):
                    s.load_manifest(s.Guard(stack))
        finally:
            fake.unlink()

    def test_equal_length_content_change_refused(self):
        expected = self.baseline["arms"]["native"]["files"]["fixture-a.mp4"]
        def write_first(value):
            h = s.open_handle(self.sample, s.READ | s.WRITE, 0)
            fd = __import__("msvcrt").open_osfhandle(h, os.O_BINARY | os.O_RDWR)
            with os.fdopen(fd, "r+b") as f:
                f.write(value)
                f.flush()
                os.fsync(f.fileno())
                s.set_times(h, expected["creationTicks"], expected["lastWriteTicks"])
        with self.sample.open("rb") as f:
            old = f.read(1)
        write_first(bytes([old[0] ^ 1]))
        try:
            self.reject("File hash mismatch")
        finally:
            write_first(old)

if __name__ == "__main__":
    unittest.main(verbosity=2)
